using Microsoft.AspNetCore.Mvc;
using System.Linq;
using System.Threading.Tasks;
using Web_Backend.Areas.Admin.Data;
using Web_Backend.Areas.Admin.Models;
using Web_Backend.Classes;

namespace Web_Backend.Areas.Admin.Controllers
{
    // Admin-side grading queue for submitted exam attempts with ungraded
    // Written answers, PLUS (Phase 3) the second-stage admin review queue
    // of the teacher-then-admin approval gate, and the violation trail for
    // terminated/flagged attempts. Reuses PermissionCode.Exams (not a new
    // permission code) for all of the above -- grading/review/violation
    // oversight are all operational extensions of exam management already
    // governed by that grid entry.
    [Area("Admin")]
    public class ExamGradingController : Controller
    {
        private readonly IExamAttemptData attemptRep;
        private readonly IEmailSender emailSender;
        private readonly IStudentData studentRep;
        private readonly IExamData examRep;

        private readonly CourseScope courseScope;

        public ExamGradingController(IExamAttemptData attemptRep, IEmailSender emailSender, IStudentData studentRep, IExamData examRep, CourseScope courseScope)
        {
            this.examRep = examRep;
            this.attemptRep = attemptRep;
            this.emailSender = emailSender;
            this.studentRep = studentRep;
            this.courseScope = courseScope;
        }

        // Exam id -> course id, for course-restricted staff (0136).
        private async Task<HashSet<string>?> AllowedExamIdsAsync()
        {
            var scope = await courseScope.ResolveAsync();
            if (!scope.Restricted) return null;
            return (await examRep.GetList(new ExamSearchView()))
                .Where(e => scope.AllowsCourse(e.CourseID))
                .Select(e => e.ExamID)
                .ToHashSet();
        }

        private async Task EnsureAttemptAllowedAsync(string attemptId)
        {
            var allowed = await AllowedExamIdsAsync();
            if (allowed == null) return;
            var attempt = await attemptRep.Get(attemptId);
            if (attempt == null || !allowed.Contains(attempt.ExamID))
                throw new PermissionDeniedException("This attempt is outside your assigned courses.");
        }

        // Combined "Exam Grading + Review" screen -- one page, two client-
        // side tabs. Grading = read-only oversight of Written-answer marking
        // (the lecturer actually grades, see Lecturer/ExamReview). Review =
        // the admin-approval step of the two-stage grading gate. `tab` picks
        // which one shows first (defaults to "grading") so old Index/
        // AdminReview links/bookmarks still land on the right tab.
        [HttpGet]
        public async Task<IActionResult> Index([FromQuery] ExamQueueFilter filter, string tab = "grading")
        {
            Auth.CheckPermission(PermissionCode.Exams, 'V');
            ViewBag.CurrentUser = Auth.GetUser();
            ViewBag.InitialTab = tab == "review" ? "review" : "grading";
            // Online assignments are marked from Assignment review, not here.
            var assignmentIds = (await examRep.GetList(new ExamSearchView())).Where(e => e.IsAssignment).Select(e => e.ExamID).ToHashSet();
            var grading = (await attemptRep.ListPendingGrading()).Where(a => !assignmentIds.Contains(a.ExamID)).ToList();
            var review = (await attemptRep.ListAdminReviewQueue()).Where(a => !assignmentIds.Contains(a.ExamID)).ToList();
            // Fully graded but the lecturer hasn't approved yet: admin can release these directly.
            var inReview = review.Select(a => a.AttemptID).ToHashSet();
            review.AddRange((await attemptRep.ListTeacherReviewQueue())
                .Where(a => !assignmentIds.Contains(a.ExamID) && !inReview.Contains(a.AttemptID)));

            // Course-restricted staff see only attempts for their courses' exams (0136).
            var allowedExams = await AllowedExamIdsAsync();
            if (allowedExams != null)
            {
                grading = grading.Where(a => allowedExams.Contains(a.ExamID)).ToList();
                review = review.Where(a => allowedExams.Contains(a.ExamID)).ToList();
            }

            var services = HttpContext.RequestServices;
            var batches = (await services.GetRequiredService<ICourseScheduleData>().GetList(new CourseScheduleSearchView { IsActive = "A" }))
                .Select(b => (b.ScheduleID, Name: string.IsNullOrEmpty(b.CourseTitle) ? b.ScheduleName : $"{b.CourseTitle} — {b.ScheduleName}"))
                .ToList();
            var resolver = new AttemptBatchResolver(examRep, services.GetRequiredService<ICourseRegistrationData>());
            await ExamQueueView.Prepare(ViewBag, filter, grading, review, batches, resolver);
            var shownGrading = await resolver.Apply(grading, filter);
            var shownReview = await resolver.Apply(review, filter);
            ViewBag.FilteredGrading = shownGrading.Count;
            ViewBag.FilteredReview = shownReview.Count;
            return View((shownGrading, shownReview));
        }

        // Read-only: Written-answer grading itself now belongs to the
        // Lecturer area (Lecturer/ExamReview/Grade + SaveGrade) so the
        // lecturer who set the exam marks it, not the school admin. Admin
        // keeps this page purely for oversight/visibility -- no SaveGrade
        // action exists here anymore.
        [HttpGet]
        public async Task<IActionResult> Grade(string attemptId)
        {
            Auth.CheckPermission(PermissionCode.Exams, 'V');
            await EnsureAttemptAllowedAsync(attemptId);
            var attempt = await attemptRep.Get(attemptId);
            if (attempt == null)
                return RedirectToAction("Index");

            var answers = await attemptRep.ListAnswers(attemptId);

            ViewBag.CurrentUser = Auth.GetUser();
            ViewBag.Attempt = attempt;
            ViewBag.Answers = answers;
            ViewBag.OptionsByQuestion = await ExamAnswerOptions.ForMcq(answers, examRep);
            ViewBag.Violations = await attemptRep.ListViolations(attemptId);
            return View();
        }

        // ---------- Phase 3: admin review queue (2nd stage of the approval gate) ----------

        // Admin override (lecturer unavailable): mark a written answer.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveGrade(string attemptId, string questionId, decimal marksAwarded)
        {
            Auth.CheckPermission(PermissionCode.Exams, 'E');
            await EnsureAttemptAllowedAsync(attemptId);
            try
            {
                await attemptRep.GradeWritten(attemptId, questionId, marksAwarded);
                TempData["SuccessMessage"] = "Grade saved.";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Could not save grade: " + CleanSql(ex.Message);
            }
            return RedirectToAction("Grade", new { attemptId });
        }

        // Admin override for attempts stuck in grading (blank answers can't
        // be marked, so they'd never become fully graded): unanswered = 0.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> FinishGrading(string attemptId)
        {
            Auth.CheckPermission(PermissionCode.Exams, 'E');
            await EnsureAttemptAllowedAsync(attemptId);
            try
            {
                await attemptRep.FinishGrading(attemptId, Auth.GetUserId());
                TempData["SuccessMessage"] = "Grading finished. Unanswered questions were given 0 marks. You can release the result now.";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Could not finish grading: " + CleanSql(ex.Message);
            }
            return RedirectToAction("Grade", new { attemptId });
        }

        // Admin override: approve on the lecturer's behalf (if they haven't)
        // and release at once. One or many attempts (checkbox list). Each
        // still goes through the normal procs, so an attempt that isn't
        // fully graded is refused, never released half-marked.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ReleaseNow(List<string> attemptIds, string? returnTo)
        {
            Auth.CheckPermission(PermissionCode.Exams, 'E');
            var user = Auth.GetUser();
            attemptIds = (attemptIds ?? new()).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
            if (attemptIds.Count == 0)
            {
                TempData["ErrorMessage"] = "No attempts selected.";
                return RedirectToAction("Index", new { tab = "review" });
            }

            int released = 0, emailFails = 0;
            var failures = new List<string>();
            var exAllowed = await AllowedExamIdsAsync(); // null = unrestricted
            foreach (var id in attemptIds)
            {
                var attempt = await attemptRep.Get(id);
                if (exAllowed != null && (attempt == null || !exAllowed.Contains(attempt.ExamID))) { failures.Add($"{id} (outside your courses)"); continue; }
                if (attempt == null) { failures.Add($"{id} (not found)"); continue; }
                try
                {
                    if (attempt.TeacherReviewStatus != "Approved")
                        await attemptRep.TeacherApprove(id, user!.Id);
                    var row = await attemptRep.AdminApprove(id, user!.Id);
                    if (row != null && !await NotifyReleased(row, attempt.StudentID)) emailFails++;
                    released++;
                }
                catch (Exception ex)
                {
                    failures.Add($"{attempt.StudentName} – {attempt.ExamTitle} ({CleanSql(ex.Message)})");
                }
            }

            var msg = $"{released} result{(released == 1 ? "" : "s")} released.";
            if (emailFails > 0) msg += $" {emailFails} notification email{(emailFails == 1 ? "" : "s")} could not be sent — check Email Settings.";
            if (failures.Count > 0) TempData["ErrorMessage"] = msg + $" Not released: {string.Join("; ", failures)}";
            else TempData["SuccessMessage"] = msg;

            return returnTo == "grade" && attemptIds.Count == 1
                ? RedirectToAction("Grade", new { attemptId = attemptIds[0] })
                : RedirectToAction("Index", new { tab = "review" });
        }

        // Email + in-app notification for a released exam result. Returns
        // whether the email went out (the release itself never rolls back).
        private async Task<bool> NotifyReleased(ExamAttempt released, string studentId)
        {
            var verdict = released.Passed == true ? "Pass" : "Fail";
            var sent = await emailSender.SendTemplateEmailAsync(
                toEmail: released.StudentEmail,
                toName: released.StudentName,
                templateCode: "RESULT_RELEASED",
                description: $"Your result for \"{released.ExamTitle}\" has been released. Result: {verdict}. " +
                             "Log in to your student dashboard for more details.");
            var student = await HttpContext.RequestServices.GetRequiredService<IStudentData>().Get(studentId);
            await HttpContext.RequestServices.GetRequiredService<NotificationService>().NotifyUser(student?.UserID, "GradeReleased", "Exam result released",
                $"Your result for \"{released.ExamTitle}\" is available.",
                $"/Student/ExamAttempt/Result?attemptId={Uri.EscapeDataString(released.AttemptID)}", released.AttemptID);
            return sent;
        }

        private static string CleanSql(string m)
        {
            var i = m.IndexOf(". Script:", StringComparison.Ordinal);
            return i > 0 ? m[..i] : m;
        }

        // Back-compat alias for the old separate AdminReview page/links.
        [HttpGet]
        public IActionResult AdminReview() => RedirectToAction("Index", new { tab = "review" });

        // Force-stop a running attempt (Student Exam History): submits it with
        // the answers saved so far, so it goes to review; closes the exam on
        // the student's page/app if it's still open. Same as the lecturer's
        // Live Exam Viewing "End exam".
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> EndAttempt(string attemptId, string? returnUrl,
            [FromServices] Microsoft.AspNetCore.SignalR.IHubContext<Web_Backend.Hubs.ExamWatchHub> watchHub)
        {
            Auth.CheckPermission(PermissionCode.Exams, 'E');
            await EnsureAttemptAllowedAsync(attemptId);
            var attempt = await attemptRep.Get(attemptId);
            if (attempt == null)
                TempData["ErrorMessage"] = "Attempt not found.";
            else if (attempt.Status != "InProgress")
                TempData["SuccessMessage"] = "This exam had already ended.";
            else
            {
                try
                {
                    await attemptRep.Submit(attemptId, isForced: true);
                    var connectionId = Web_Backend.Hubs.ExamWatchHub.StudentConnectionFor(attemptId);
                    if (connectionId != null)
                        await Microsoft.AspNetCore.SignalR.ClientProxyExtensions.SendAsync(
                            watchHub.Clients.Client(connectionId), "ExamEndedByLecturer", attemptId);
                    TempData["SuccessMessage"] = "Exam ended. It's now in review with the answers saved so far.";
                }
                catch (Exception ex)
                {
                    TempData["ErrorMessage"] = "Could not end the exam: " + ex.Message;
                }
            }
            return !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl)
                ? LocalRedirect(returnUrl)
                : RedirectToAction("Index");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AdminApprove(string attemptId)
        {
            Auth.CheckPermission(PermissionCode.Exams, 'E');
            await EnsureAttemptAllowedAsync(attemptId);
            var user = Auth.GetUser();
            try
            {
                // edu.ExamAttempt_AdminApprove still requires the lecturer's
                // approval first (ReleaseNow is the override that doesn't).
                var attempt = await attemptRep.Get(attemptId);
                if (attempt == null) throw new InvalidOperationException("Attempt not found");
                var released = await attemptRep.AdminApprove(attemptId, user!.Id);
                // The proc's result row has no StudentID -- take it from the attempt.
                var emailSent = released == null || await NotifyReleased(released, attempt.StudentID);
                TempData["SuccessMessage"] = emailSent
                    ? "Approved and released. The student has been notified."
                    : "Approved and released, but the notification email could not be sent. Check Email Settings and notify the student manually if needed.";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Could not approve: " + CleanSql(ex.Message);
            }
            return RedirectToAction("Index", new { tab = "review" });
        }

        // Single-attempt reject with a required remark. Sends the attempt
        // back into the TEACHER's queue (TeacherReviewStatus reset to
        // 'Pending' by edu.ExamAttempt_AdminReject) rather than back into
        // grading, since an admin rejection is about the approval decision
        // itself, not necessarily the marks -- the teacher sees the remark
        // and re-approves (or re-grades first if the remark calls for it).
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AdminReject(string attemptId, string remark)
        {
            Auth.CheckPermission(PermissionCode.Exams, 'E');
            await EnsureAttemptAllowedAsync(attemptId);
            var user = Auth.GetUser();

            if (string.IsNullOrWhiteSpace(remark))
            {
                TempData["ErrorMessage"] = "A remark is required to reject an attempt.";
                return RedirectToAction("Index", new { tab = "review" });
            }

            try
            {
                await attemptRep.AdminReject(attemptId, user!.Id, remark);
                TempData["SuccessMessage"] = "Attempt rejected and sent back to the teacher for re-approval.";
            }
            catch (System.Exception ex)
            {
                TempData["ErrorMessage"] = "Could not reject: " + ex.Message;
            }

            return RedirectToAction("Index", new { tab = "review" });
        }

        // ---------- Exam Results History: pick a student, then see their full exam history ----------
        // Mirrors the Lecturer area's History (student picker) ->
        // StudentHistory (that student's attempts) drill-down, except Admin
        // sees every student in the system (no batch/roster ownership
        // restriction -- an admin isn't scoped to any particular lecturer's
        // batches), reusing the same student list the existing Admin/Student
        // management page already lists via IStudentData.GetList.

        [HttpGet]
        public async Task<IActionResult> History()
        {
            Auth.CheckPermission(PermissionCode.Exams, 'V');
            ViewBag.CurrentUser = Auth.GetUser();
            var students = await studentRep.GetList(new StudentSearchView());
            var allowedIds = await courseScope.AllowedStudentIdsAsync();
            if (allowedIds != null) students = students.Where(x => allowedIds.Contains(x.StudentID)).ToList();
            return View(students.OrderBy(s => s.FullName).ToList());
        }

        [HttpGet]
        public async Task<IActionResult> StudentHistory(string studentId)
        {
            Auth.CheckPermission(PermissionCode.Exams, 'V');
            await courseScope.EnsureStudentAsync(studentId);
            var student = await studentRep.Get(studentId);
            if (student == null)
            {
                TempData["ErrorMessage"] = "Student not found.";
                return RedirectToAction("History");
            }

            var history = await attemptRep.ListForStudent(studentId);
            var examIds = await AllowedExamIdsAsync();
            if (examIds != null) history = history.Where(h => examIds.Contains(h.ExamID)).ToList();

            ViewBag.CurrentUser = Auth.GetUser();
            ViewBag.Student = student;
            return View(history);
        }

        // ---------- Phase 3: violation trail for a terminated/flagged attempt ----------

        [HttpGet]
        public async Task<IActionResult> ViolationTrail(string attemptId)
        {
            Auth.CheckPermission(PermissionCode.Exams, 'V');
            await EnsureAttemptAllowedAsync(attemptId);
            var attempt = await attemptRep.Get(attemptId);
            if (attempt == null)
                return RedirectToAction("Index");

            var violations = await attemptRep.ListViolations(attemptId);

            ViewBag.CurrentUser = Auth.GetUser();
            ViewBag.Attempt = attempt;
            return View(violations);
        }
    }
}
