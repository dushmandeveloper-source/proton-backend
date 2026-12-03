using Microsoft.AspNetCore.Mvc;
using Web_Backend.Areas.Admin.Data;
using Web_Backend.Areas.Admin.Models;
using Web_Backend.Classes;

namespace Web_Backend.Areas.StudentPortal.Controllers
{
    // Online assignments (0117), opened from the student's Classroom. Same
    // attempt engine as exams (edu.ExamAttempt + answers), but none of the
    // exam proctoring: no email confirmation, fullscreen, camera, screen
    // share or strikes. The student can leave and come back until the due
    // date -- reopening resumes the same InProgress attempt. Answers are
    // saved and submitted through ExamAttemptController.SaveAnswer/Submit.
    [Area("Student")]
    public class OnlineAssignmentController : Controller
    {
        private readonly IStudentData studentRep;
        private readonly IExamData examRep;
        private readonly IExamAttemptData attemptRep;
        private readonly ICourseRegistrationData registrationRep;
        private readonly ICourseScheduleData scheduleRep;

        public OnlineAssignmentController(IStudentData studentRep, IExamData examRep, IExamAttemptData attemptRep,
            ICourseRegistrationData registrationRep, ICourseScheduleData scheduleRep)
        {
            this.studentRep = studentRep;
            this.examRep = examRep;
            this.attemptRep = attemptRep;
            this.registrationRep = registrationRep;
            this.scheduleRep = scheduleRep;
        }

        // Back to the student's own classroom of this assignment (0131: it may
        // be in several batches, or none -- then the assignments list).
        private IActionResult BackToClass(Exam? exam) => string.IsNullOrEmpty(exam?.AssignmentScheduleID)
            ? RedirectToAction("Index")
            : RedirectToAction("Batch", "Classroom", new { id = exam.AssignmentScheduleID });

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Open(string examId)
        {
            Auth.CheckUser();
            var student = await studentRep.GetByUserID(Auth.GetUserId());
            if (student == null)
                return RedirectToAction("Index", "Dashboard", new { area = "Admin" });

            var exam = await examRep.Get(examId);
            if (exam == null || !exam.IsAssignment)
            {
                TempData["ErrorMessage"] = "Assignment not found.";
                return RedirectToAction("Index", "Classroom");
            }
            await OnlineAssignmentRules.PointAtStudentBatch(exam, student.StudentID, examRep, registrationRep, scheduleRep);

            // Resume an attempt already in progress (it expires at the due date).
            var inProgress = (await attemptRep.ListForStudent(student.StudentID))
                .FirstOrDefault(a => a.ExamID == examId && a.IsInProgress);
            if (inProgress != null && inProgress.SecondsRemaining > 0)
                return RedirectToAction("Take", new { attemptId = inProgress.AttemptID });

            var blocked = await OnlineAssignmentRules.WhyCannotStart(exam, student, examRep, registrationRep, scheduleRep, attemptRep);
            if (blocked != null)
            {
                TempData["ErrorMessage"] = blocked;
                return BackToClass(exam);
            }

            try
            {
                var attemptId = await attemptRep.Start(examId, student.StudentID);
                return RedirectToAction("Take", new { attemptId });
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Could not open the assignment: " + ex.Message;
                return BackToClass(exam);
            }
        }

        // 0127: "I'm done -- send for marking": the latest submitted attempt
        // becomes final (no more tries) and goes to the lecturer to mark.
        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Finish(string examId)
        {
            Auth.CheckUser();
            var student = await studentRep.GetByUserID(Auth.GetUserId());
            if (student == null)
                return RedirectToAction("Index", "Dashboard", new { area = "Admin" });

            var exam = await examRep.Get(examId);
            if (exam == null || !exam.IsAssignment)
            {
                TempData["ErrorMessage"] = "Assignment not found.";
                return RedirectToAction("Index", "Classroom");
            }
            await OnlineAssignmentRules.PointAtStudentBatch(exam, student.StudentID, examRep, registrationRep, scheduleRep);
            var p = (await OnlineAssignmentRules.ProgressFor(student.StudentID, new[] { exam }, attemptRep, examRep)).GetValueOrDefault(examId);
            if (p?.Latest == null || !p.Finished)
            {
                TempData["ErrorMessage"] = "Submit the assignment first.";
                return BackToClass(exam);
            }
            if (p.CanRetry)
            {
                try
                {
                    await examRep.SetAssignmentDone(p.Latest.AttemptID);
                    TempData["SuccessMessage"] = "Sent for marking. You'll be notified when your lecturer releases the marks.";
                }
                catch (Exception ex)
                {
                    TempData["ErrorMessage"] = "Could not send it for marking: " + System.Text.RegularExpressions.Regex.Replace(ex.Message, @"\. Script: .*$", "");
                }
            }
            return RedirectToAction("Result", "ExamAttempt", new { attemptId = p.Latest.AttemptID });
        }

        // Sidebar "Assignment marks": every online assignment set for this
        // student (all time), with status, marks and a link to the answers.
        [HttpGet]
        public async Task<IActionResult> Index()
        {
            Auth.CheckUser();
            var student = await studentRep.GetByUserID(Auth.GetUserId());
            if (student == null)
                return RedirectToAction("Index", "Dashboard", new { area = "Admin" });

            var (list, attempts) = await OnlineAssignmentRules.ForStudent(student, examRep, attemptRep, registrationRep, scheduleRep, recentDays: 36500);
            if (await AutoReleaseAll(student.StudentID, list)) // MCQ-only, final -> released
                (list, attempts) = await OnlineAssignmentRules.ForStudent(student, examRep, attemptRep, registrationRep, scheduleRep, recentDays: 36500);
            var batches = (await scheduleRep.GetList(new CourseScheduleSearchView { IsActive = "A" })).ToDictionary(b => b.ScheduleID, b => b.ScheduleName);
            ViewBag.CurrentUser = Auth.GetUser();
            ViewBag.Attempts = attempts;
            ViewBag.Progress = await OnlineAssignmentRules.ProgressFor(student.StudentID, list, attemptRep, examRep); // 0127
            ViewBag.Redos = await OnlineAssignmentRules.RedosFor(student.StudentID, examRep);
            ViewBag.Batches = batches;
            return View(list.OrderByDescending(e => e.DueDate).ToList());
        }

        // Any submitted attempt: the student's own answers. After release
        // (by the lecturer, or automatically for MCQ-only assignments) also
        // marks per question and, for MCQs, the correct option. Assignments
        // only -- exam results stay Pass/Fail only.
        [HttpGet]
        public async Task<IActionResult> Review(string attemptId)
        {
            Auth.CheckUser();
            var student = await studentRep.GetByUserID(Auth.GetUserId());
            if (student == null)
                return RedirectToAction("Index", "Dashboard", new { area = "Admin" });

            var attempt = await attemptRep.Get(attemptId);
            if (attempt == null || attempt.StudentID != student.StudentID)
                return RedirectToAction("Index", "Classroom");

            var exam = await examRep.Get(attempt.ExamID);
            if (exam == null || !exam.IsAssignment)
                return RedirectToAction("Result", "ExamAttempt", new { attemptId });
            await OnlineAssignmentRules.PointAtStudentBatch(exam, student.StudentID, examRep, registrationRep, scheduleRep);
            if (attempt.IsInProgress)
                return RedirectToAction("Take", new { attemptId });

            // Every submitted attempt can be opened. Marks, right/wrong and the
            // correct options only show once the assignment's counting attempt
            // is released -- before that a retry would just copy the key.
            if (await OnlineAssignmentRules.TryAutoReleaseMcq(exam, student.StudentID, attemptRep, examRep, HttpContext.RequestServices))
                attempt = await attemptRep.Get(attemptId) ?? attempt;
            var history = (await attemptRep.ListForStudent(student.StudentID))
                .Where(a => a.ExamID == exam.ExamID && a.Status != "Voided" && !a.IsInProgress)
                .OrderBy(a => a.AttemptNumber).ToList();
            var showKey = history.Any(a => a.ResultReleasedDate.HasValue);

            var answers = (await attemptRep.ListAnswers(attemptId)).OrderBy(a => a.SortOrder).ToList();
            ViewBag.CurrentUser = Auth.GetUser();
            ViewBag.Attempt = attempt;
            ViewBag.Exam = exam;
            ViewBag.History = history;
            ViewBag.ShowKey = showKey;
            ViewBag.OptionsByQuestion = await ExamAnswerOptions.ForMcq(answers, examRep);
            return View(answers);
        }

        private async Task<bool> AutoReleaseAll(string studentId, List<Exam> list)
        {
            var any = false;
            var progress = await OnlineAssignmentRules.ProgressFor(studentId, list, attemptRep, examRep);
            foreach (var e in list)
            {
                var p = progress.GetValueOrDefault(e.ExamID);
                if (p != null && p.IsFinal && !p.Released &&
                    await OnlineAssignmentRules.TryAutoReleaseMcq(e, studentId, attemptRep, examRep, HttpContext.RequestServices, p))
                    any = true;
            }
            return any;
        }

        // 0125: the open assignment page pings every few seconds; one not seen
        // for about a minute is auto-submitted by ExamAttemptSweeper.
        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Ping(string attemptId)
        {
            Auth.CheckUser();
            var student = await studentRep.GetByUserID(Auth.GetUserId());
            var attempt = await attemptRep.Get(attemptId);
            if (student == null || attempt == null || attempt.StudentID != student.StudentID)
                return Json(new { status = "" });
            return Json(new { status = await attemptRep.Touch(attemptId) });
        }

        [HttpGet]
        public async Task<IActionResult> Take(string attemptId)
        {
            Auth.CheckUser();
            var student = await studentRep.GetByUserID(Auth.GetUserId());
            if (student == null)
                return RedirectToAction("Index", "Dashboard", new { area = "Admin" });

            var attempt = await attemptRep.Get(attemptId);
            if (attempt == null || attempt.StudentID != student.StudentID)
                return RedirectToAction("Index", "Classroom");

            var exam = await examRep.Get(attempt.ExamID);
            if (exam == null || !exam.IsAssignment)
                return RedirectToAction("Take", "ExamAttempt", new { attemptId });
            await OnlineAssignmentRules.PointAtStudentBatch(exam, student.StudentID, examRep, registrationRep, scheduleRep);

            if (!attempt.IsInProgress)
                return RedirectToAction("Result", "ExamAttempt", new { attemptId });

            await attemptRep.Touch(attemptId); // 0125: opening counts as "seen"
            var answers = await attemptRep.ListAnswers(attemptId);
            ViewBag.CurrentUser = Auth.GetUser();
            ViewBag.Attempt = attempt;
            ViewBag.Exam = exam;
            ViewBag.Answers = answers;
            ViewBag.OptionsByQuestion = await ExamAnswerOptions.ForMcq(answers, examRep);
            return View();
        }
    }
}
