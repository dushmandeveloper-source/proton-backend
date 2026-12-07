using Microsoft.AspNetCore.Mvc;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Web_Backend.Areas.Admin.Data;
using Web_Backend.Areas.Admin.Models;
using Web_Backend.Classes;

namespace Web_Backend.Areas.StudentPortal.Controllers
{
    [Area("Student")]
    public class ExamAttemptController : Controller
    {
        private readonly IStudentData studentRep;
        private readonly IExamAttemptData attemptRep;
        private readonly IExamData examRep;
        private readonly ICourseRegistrationData registrationRep;
        private readonly IExamScheduleData examScheduleRep;

        public ExamAttemptController(IStudentData studentRep, IExamAttemptData attemptRep, IExamData examRep, ICourseRegistrationData registrationRep, IExamScheduleData examScheduleRep)
        {
            this.examScheduleRep = examScheduleRep;
            this.studentRep = studentRep;
            this.attemptRep = attemptRep;
            this.examRep = examRep;
            this.registrationRep = registrationRep;
        }

        // The question must be one of this attempt's own, and an MCQ choice
        // one of that question's options -- the save proc only checks the
        // attempt, so without this an answer could be written against any
        // question/option id.
        private async Task<bool> IsValidAnswerTarget(string attemptId, string questionId, string? selectedOptionId)
        {
            var question = (await attemptRep.ListAnswers(attemptId)).FirstOrDefault(a => a.QuestionID == questionId);
            if (question == null) return false;
            if (string.IsNullOrEmpty(selectedOptionId)) return true;
            if (!question.IsMCQ) return false;
            return (await examRep.GetOptions(questionId)).Any(o => o.OptionID == selectedOptionId);
        }

        // Rules + email-confirmation gate, shown BEFORE edu.ExamAttempt_Start
        // is ever called -- the timer/attempt only begins once the student
        // confirms on this page, not the moment they click "Join Exam" on
        // the dashboard.
        [HttpGet]
        public async Task<IActionResult> Start(string examId)
        {
            Auth.CheckUser();
            var userId = Auth.GetUserId();
            var student = await studentRep.GetByUserID(userId);
            if (student == null)
                return RedirectToAction("Index", "Dashboard", new { area = "Admin" });

            var exam = await examRep.Get(examId);
            if (exam == null)
                return RedirectToAction("Index", "Dashboard");

            var blocked = await ExamJoinRules.WhyCannotStart(exam, student.StudentID, examScheduleRep, registrationRep);
            if (blocked != null)
            {
                TempData["ErrorMessage"] = blocked;
                return RedirectToAction("Index", "Dashboard");
            }

            ViewBag.CurrentUser = Auth.GetUser();
            ViewBag.Exam = exam;
            return View();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ConfirmStart(string examId, string confirmEmail)
        {
            Auth.CheckUser();
            var user = Auth.GetUser();
            var student = await studentRep.GetByUserID(Auth.GetUserId());
            if (student == null)
                return RedirectToAction("Index", "Dashboard", new { area = "Admin" });

            if (user == null || !string.Equals(confirmEmail?.Trim(), user.Email, System.StringComparison.OrdinalIgnoreCase))
            {
                TempData["ErrorMessage"] = "The email you entered doesn't match your account email.";
                return RedirectToAction("Start", new { examId });
            }

            var exam = await examRep.Get(examId);
            var blocked = exam == null
                ? "Exam not found."
                : await ExamJoinRules.WhyCannotStart(exam, student.StudentID, examScheduleRep, registrationRep);
            if (blocked != null)
            {
                TempData["ErrorMessage"] = blocked;
                return RedirectToAction("Index", "Dashboard");
            }

            string attemptId;
            try
            {
                attemptId = await attemptRep.Start(examId, student.StudentID);
            }
            catch (System.Exception ex)
            {
                TempData["ErrorMessage"] = "Could not start exam: " + ex.Message;
                return RedirectToAction("Index", "Dashboard");
            }

            return RedirectToAction("Take", new { attemptId });
        }

        [HttpGet]
        public async Task<IActionResult> Take(string attemptId)
        {
            Auth.CheckUser();
            var userId = Auth.GetUserId();
            var student = await studentRep.GetByUserID(userId);
            if (student == null)
                return RedirectToAction("Index", "Dashboard", new { area = "Admin" });

            var attempt = await attemptRep.Get(attemptId);
            if (attempt == null || attempt.StudentID != student.StudentID)
                return RedirectToAction("Index", "Dashboard");

            if (!attempt.IsInProgress)
                return RedirectToAction("Result", new { attemptId });

            // Online assignments (0117) use their own, unproctored page.
            if ((await examRep.Get(attempt.ExamID))?.IsAssignment == true)
                return RedirectToAction("Take", "OnlineAssignment", new { attemptId });

            var answers = await attemptRep.ListAnswers(attemptId);

            // MCQ options aren't part of ExamAttemptAnswer_List's own result
            // (that proc returns question/answer state, not the option catalog)
            // -- fetched here, one call per MCQ question, so Take.cshtml can
            // render real selectable choices instead of a raw OptionID input.
            var optionsByQuestion = new Dictionary<string, List<ExamQuestionOption>>();
            foreach (var ans in answers.Where(a => a.IsMCQ))
                optionsByQuestion[ans.QuestionID] = await examRep.GetOptions(ans.QuestionID);

            ViewBag.CurrentUser = Auth.GetUser();
            ViewBag.Attempt = attempt;
            ViewBag.Answers = answers;
            ViewBag.OptionsByQuestion = optionsByQuestion;
            return View();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveAnswer(string attemptId, string questionId, string? selectedOptionId, string? writtenAnswerText)
        {
            Auth.CheckUser();
            var userId = Auth.GetUserId();
            var student = await studentRep.GetByUserID(userId);
            if (student == null)
                return Json(new { success = false, message = "Not authenticated" });

            var attempt = await attemptRep.Get(attemptId);
            if (attempt == null || attempt.StudentID != student.StudentID)
                return Json(new { success = false, message = "Attempt not found" });

            if (!await IsValidAnswerTarget(attemptId, questionId, selectedOptionId))
                return Json(new { success = false, message = "Question not part of this exam" });

            try
            {
                await attemptRep.SaveAnswer(attemptId, questionId, selectedOptionId, writtenAnswerText);
                await attemptRep.Touch(attemptId); // 0125
                return Json(new { success = true });
            }
            catch (System.Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        // Phase 3: the single write path every client-side violation
        // listener in Take.cshtml calls. The SERVER inserts the row and
        // computes the running strike count -- the client never keeps its
        // own count as truth, it only reacts to what this endpoint returns.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ReportViolation(string attemptId, string violationType)
        {
            Auth.CheckUser();
            var userId = Auth.GetUserId();
            var student = await studentRep.GetByUserID(userId);
            if (student == null)
                return Json(new { success = false, message = "Not authenticated" });

            var attempt = await attemptRep.Get(attemptId);
            if (attempt == null || attempt.StudentID != student.StudentID)
                return Json(new { success = false, message = "Attempt not found" });

            // Online assignments (0117) are unproctored: never count strikes.
            if ((await examRep.Get(attempt.ExamID))?.IsAssignment == true)
                return Json(new { success = true, strikeCount = 0, status = attempt.Status });

            try
            {
                var (strikeCount, status) = await attemptRep.ReportViolation(attemptId, violationType);
                return Json(new { success = true, strikeCount, status });
            }
            catch (System.Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        // See Classes/ExamGraderNotifier (shared with the mobile app API).
        private Task NotifyGraders(ExamAttempt attempt, Student student) =>
            ExamGraderNotifier.NotifyAsync(attempt, student, examRep, registrationRep,
                HttpContext.RequestServices.GetRequiredService<NotificationService>());

        // POST + antiforgery: these attributes had drifted onto the private
        // helper above, leaving Submit reachable by a plain GET link.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Submit(string attemptId, bool isForced = false)
        {
            Auth.CheckUser();
            var userId = Auth.GetUserId();
            var student = await studentRep.GetByUserID(userId);
            if (student == null)
                return RedirectToAction("Index", "Dashboard", new { area = "Admin" });

            var attempt = await attemptRep.Get(attemptId);
            if (attempt == null || attempt.StudentID != student.StudentID)
                return RedirectToAction("Index", "Dashboard");

            try
            {
                // isForced=true is the exam UI's own auto-submit when camera/
                // screen-share was lost and never restored within the grace
                // window -- it skips the "answer every question" completeness
                // check server-side (see edu.ExamAttempt_Submit's @IsForced),
                // since that student no longer has working proctoring and
                // trapping them behind an unmet completeness rule defeats the
                // point of ending the attempt.
                await attemptRep.Submit(attemptId, isForced);
                await NotifyGraders(attempt, student);
            }
            catch (System.Exception ex)
            {
                TempData["ErrorMessage"] = "Could not submit: " + ex.Message;
                return RedirectToAction("Take", new { attemptId });
            }

            return RedirectToAction("Result", new { attemptId });
        }

        [HttpGet]
        public async Task<IActionResult> Result(string attemptId)
        {
            Auth.CheckUser();
            var userId = Auth.GetUserId();
            var student = await studentRep.GetByUserID(userId);
            if (student == null)
                return RedirectToAction("Index", "Dashboard", new { area = "Admin" });

            var attempt = await attemptRep.Get(attemptId);
            if (attempt == null || attempt.StudentID != student.StudentID)
                return RedirectToAction("Index", "Dashboard");

            // Online assignments (0117): released -> straight to the answers;
            // otherwise the same page, worded "assignment".
            var exam = await examRep.Get(attempt.ExamID);
            // MCQ-only assignment whose attempt is now final: release at once.
            if (exam?.IsAssignment == true && !attempt.ResultReleasedDate.HasValue &&
                await OnlineAssignmentRules.TryAutoReleaseMcq(exam, student.StudentID, attemptRep, examRep, HttpContext.RequestServices))
                attempt = await attemptRep.Get(attemptId) ?? attempt;
            if (exam?.IsAssignment == true && attempt.ResultReleasedDate.HasValue)
                return RedirectToAction("Review", "OnlineAssignment", new { attemptId });
            ViewBag.IsAssignment = exam?.IsAssignment == true;
            ViewBag.Exam = exam;
            if (exam?.IsAssignment == true) // 0127: Try again / I'm done
                ViewBag.AssignmentProgress = (await OnlineAssignmentRules.ProgressFor(student.StudentID, new[] { exam }, attemptRep, examRep)).GetValueOrDefault(exam.ExamID);

            // Proctored exams: strikes always; once the result is released the
            // full review too (score, each answer right/wrong, correct option).
            if (exam?.IsAssignment != true && !attempt.IsInProgress)
            {
                ViewBag.Violations = await attemptRep.ListViolations(attemptId);
                if (attempt.ResultReleasedDate.HasValue)
                {
                    var answers = (await attemptRep.ListAnswers(attemptId)).OrderBy(a => a.SortOrder).ToList();
                    ViewBag.Answers = answers;
                    ViewBag.OptionsByQuestion = await ExamAnswerOptions.ForMcq(answers, examRep);
                }
            }

            ViewBag.CurrentUser = Auth.GetUser();
            return View(attempt);
        }
    }
}
