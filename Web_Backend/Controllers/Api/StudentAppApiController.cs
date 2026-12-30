using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Web_Backend.Areas.Admin.Data;
using Web_Backend.Areas.StudentPortal;
using Web_Backend.Classes;

namespace Web_Backend.Controllers.Api
{
    // JSON API for the Proton student mobile app (proton-student-app,
    // MOBILE_APP_PLAN.md). Same student cookie as the portal; every call
    // must also carry X-Proton-App, a custom header a cross-site form or
    // <img> can't send, so these cookie-authenticated writes can't be
    // triggered from another website (no antiforgery token in an app).
    [ApiController]
    [Route("api/student-app")]
    [RequireAppHeader]
    public partial class StudentAppApiController : ControllerBase
    {
        private readonly IStudentData studentRep;
        private readonly INotificationData notificationRep;
        private readonly ICourseScheduleData scheduleRep;
        private readonly IExamScheduleData examScheduleRep;
        private readonly IExamAttemptData attemptRep;
        private readonly IExamData examRep;
        private readonly ICourseRegistrationData registrationRep;
        private readonly StudentLoginSummaryService loginSummary;

        public StudentAppApiController(IStudentData studentRep, INotificationData notificationRep,
            ICourseScheduleData scheduleRep, IExamScheduleData examScheduleRep, IExamAttemptData attemptRep,
            IExamData examRep, ICourseRegistrationData registrationRep, StudentLoginSummaryService loginSummary)
        {
            this.studentRep = studentRep;
            this.notificationRep = notificationRep;
            this.scheduleRep = scheduleRep;
            this.examScheduleRep = examScheduleRep;
            this.attemptRep = attemptRep;
            this.examRep = examRep;
            this.registrationRep = registrationRep;
            this.loginSummary = loginSummary;
        }

        // Lectures and exam sittings for each day in [from, to], expanded the
        // same way as the portal dashboard (ScheduleExpansion), with the
        // Join rules already applied: a meeting link only when the student may
        // use it, and an exam's state from ExamJoinRules' inputs.
        [HttpGet("agenda")]
        public async Task<IActionResult> Agenda(DateTime? from, DateTime? to)
        {
            var student = await CurrentStudent();
            if (student == null) return Unauthorized();

            var now = SriLankaTime.Now;
            var fromDate = (from ?? now.Date).Date;
            var toDate = (to ?? fromDate.AddDays(6)).Date;
            if (toDate < fromDate || (toDate - fromDate).TotalDays > 62)
                return BadRequest(new { message = "Choose a range of up to two months." });

            var registrations = await registrationRep.GetByStudent(student.StudentID);
            bool CourseLocked(string courseId) =>
                registrations.Any(r => r.CourseID == courseId && r.IsActive == "A" && !r.FullAccess);

            var lectures = await scheduleRep.GetSegmentsForStudent(student.StudentID, fromDate, toDate);
            var examSegments = await examScheduleRep.GetSegmentsForStudent(student.StudentID, fromDate, toDate);
            var segments = lectures.Concat(examSegments.Select(Areas.StudentPortal.ExamJoinRules.ToStudentScheduleSegment)).ToList();

            // Exam state, once per exam (same inputs as the dashboard's Join row).
            var attempts = await attemptRep.ListForStudent(student.StudentID);
            var examInfo = new Dictionary<string, (Areas.Admin.Models.Exam Exam, int Used, bool Pending, bool FullAccess)>();
            foreach (var examId in examSegments.Select(s => s.ExamID).Distinct())
            {
                var exam = await examRep.Get(examId);
                if (exam == null) continue;
                var used = await attemptRep.CountByExamAndStudent(examId, student.StudentID);
                var pending = attempts.Any(a => a.ExamID == examId && a.Status != "InProgress" && a.Status != "Voided" && !a.ResultReleasedDate.HasValue);
                var fullAccess = string.IsNullOrEmpty(exam.CourseID) || !CourseLocked(exam.CourseID);
                examInfo[examId] = (exam, used, pending, fullAccess);
            }

            var days = new List<object>();
            for (var d = fromDate; d <= toDate; d = d.AddDays(1))
            {
                var code = Areas.StudentPortal.ScheduleExpansion.CodeFor(d.DayOfWeek);
                var items = Areas.StudentPortal.ScheduleExpansion.ForDay(segments, d, code)
                    .OrderBy(s => s.StartTime)
                    .Select(s =>
                    {
                        // Times are written in the schedule's zone (0119). `start`/`end` stay

                        // Sri Lanka wall-clock (timeZone "+05:30") so older app builds keep

                        // working; china* and *Utc are for app 1.10+.

                        var zone = s.TimeZone;

                        var segNow = ScheduleTime.Now(zone);

                        var start = ScheduleTime.Convert(d + s.StartTime, zone, ScheduleTime.SriLanka);

                        var end = ScheduleTime.Convert(d + s.EndTime, zone, ScheduleTime.SriLanka);

                        var chinaStart = ScheduleTime.Convert(d + s.StartTime, zone, ScheduleTime.China);

                        var chinaEnd = ScheduleTime.Convert(d + s.EndTime, zone, ScheduleTime.China);

                        var startUtc = DateTime.SpecifyKind(ScheduleTime.ToUtc(d + s.StartTime, zone), DateTimeKind.Utc);

                        var endUtc = DateTime.SpecifyKind(ScheduleTime.ToUtc(d + s.EndTime, zone), DateTimeKind.Utc);
                        if (s.Kind == "Exam")
                        {
                            examInfo.TryGetValue(s.CourseID, out var info);
                            var withinWindow = info.Exam != null && segNow >= s.StartDate.Date + s.StartTime && segNow <= s.EndDate.Date + (s.EndTime == TimeSpan.Zero ? new TimeSpan(23, 59, 59) : s.EndTime);
                            var state = info.Exam == null ? "unavailable"
                                : !info.FullAccess ? "locked"
                                : info.Used >= info.Exam.MaxAttempts ? (info.Pending ? "pendingReview" : "done")
                                : d != segNow.Date ? (d > segNow.Date ? "upcoming" : "missed")
                                : withinWindow ? "open" : (segNow < d + s.StartTime ? "upcoming" : "closed");
                            return (object)new
                            {
                                kind = "Exam",
                                id = s.SegmentID,
                                examId = s.CourseID,
                                title = s.CourseTitle,
                                batch = s.BatchName,
                                location = s.Location,
                                lecturers = s.InstructorNames,
                                start, end, zone, chinaStart, chinaEnd, startUtc, endUtc,
                                durationMinutes = info.Exam?.DurationMinutes,
                                attemptsUsed = info.Used,
                                maxAttempts = info.Exam?.MaxAttempts ?? 0,
                                state
                            };
                        }

                        var locked = student.IsContentRestricted || CourseLocked(s.CourseID);
                        return new
                        {
                            kind = "Lecture",
                            id = s.SegmentID,
                            courseId = s.CourseID,
                            title = s.CourseTitle,
                            batch = s.BatchName,
                            location = s.Location,
                            lecturers = s.InstructorNames,
                            start, end, zone, chinaStart, chinaEnd, startUtc, endUtc,
                            // Join opens 15 minutes early, like the dashboard.
                            joinFrom = start.AddMinutes(-15),
                            meetingLink = locked ? "" : SafeUrl.OrEmpty(s.MeetingLink),
                            locked
                        };
                    })
                    .ToList();
                days.Add(new { date = d.ToString("yyyy-MM-dd"), items });
            }

            return Ok(new { now, timeZone = "+05:30", days });
        }

        // The one-time "you have N updates waiting" list shown after sign-in,
        // flattened into rows the app renders as-is.
        [HttpGet("login-summary")]
        public async Task<IActionResult> LoginSummary()
        {
            var student = await CurrentStudent();
            if (student == null) return Unauthorized();
            var s = await loginSummary.BuildAsync(student, Auth.GetUserId());
            var today = SriLankaTime.Today;
            var items = new List<object>();

            if (s.AccountVerificationStatus != "Verified" || s.PassportVerificationStatus == "Rejected")
                items.Add(Row("verification", "Account verification",
                    s.AccountVerificationStatus != "Verified"
                        ? (s.AccountVerificationStatus == "Rejected" ? "Verification rejected. Please review your profile." : "Being verified. Materials unlock once approved.")
                        : "Passport photo rejected. Please upload a clear one.",
                    tone: "warning"));
            foreach (var (r, inst, total) in s.DueInstallments)
            {
                var overdue = inst.DueDate.Date < today;
                items.Add(Row("installment", $"{(overdue ? "Overdue" : "Due " + inst.DueDate.ToString("d MMM"))} · installment {inst.SeqNo} of {total}",
                    r.CourseTitle, $"{r.CurrencyCode} {inst.Remaining:N2}", overdue ? "danger" : "warning"));
            }
            foreach (var r in s.Discounts)
                items.Add(Row("discount", "Discount applied", r.CourseTitle, $"−{r.CurrencyCode} {r.PersonalDiscountAmount + r.DiscountAmount:N2}", "success"));
            foreach (var m in s.HomeworkDue)
            {
                var dueSoon = m.DueDate.HasValue && m.DueDate.Value.Date <= today.AddDays(1);
                items.Add(Row("homework", m.Title, $"Homework to submit · {m.CourseTitle}",
                    m.DueDate.HasValue ? "Due " + m.DueDate.Value.ToString("d MMM") : "", dueSoon ? "danger" : "info"));
            }
            foreach (var a in s.ReleasedResults)
                items.Add(Row("result", "Exam result released", a.ExamTitle,
                    a.Passed.HasValue ? (a.Passed == true ? "Pass" : "Fail") : "", a.Passed == false ? "danger" : "success"));
            foreach (var (m, sub) in s.GradedHomework)
                items.Add(Row("graded", "Homework graded", m.Title,
                    sub.MarksAwarded.HasValue ? sub.MarksAwarded.Value.ToString("0.##") + " marks" : "Graded", "success"));
            foreach (var r in s.LockedCourses)
                items.Add(Row("locked", "Course locked", $"{r.CourseTitle} · unlocks when fully paid", tone: "warning"));
            if (s.UnreadMessages > 0)
                items.Add(Row("messages", $"{s.UnreadMessages} unread message{(s.UnreadMessages == 1 ? "" : "s")}", "From the Proton team", tone: "info"));
            if (s.PendingDocumentRequests > 0)
                items.Add(Row("documents", $"{s.PendingDocumentRequests} document{(s.PendingDocumentRequests == 1 ? "" : "s")} requested", "Upload what the office asked for", tone: "warning"));
            if (s.UnreadNotifications > 0)
                items.Add(Row("notifications", $"{s.UnreadNotifications} unread notification{(s.UnreadNotifications == 1 ? "" : "s")}", "Tap the bell to read them", tone: "info"));

            return Ok(new { name = s.StudentName, items });
        }

        // ---------------- Exams ----------------
        // Same rules as the portal's Student/ExamAttemptController, as JSON:
        // ExamJoinRules before starting, ownership on every attempt call,
        // and never IsCorrect / marks while the attempt is in progress.

        [HttpGet("exams/{examId}")]
        public async Task<IActionResult> ExamInfo(string examId)
        {
            var student = await CurrentStudent();
            if (student == null) return Unauthorized();
            var exam = await examRep.Get(examId);
            if (exam == null) return NotFound(new { message = "Exam not found." });

            var blocked = await Areas.StudentPortal.ExamJoinRules.WhyCannotStart(exam, student.StudentID, examScheduleRep, registrationRep);
            var resume = await ResumableAttempt(examId, student.StudentID);
            // Only exams scheduled for this student (or already attempted) are
            // described; anything else looks like it doesn't exist.
            if (resume == null && blocked != null &&
                !(await examScheduleRep.GetSegmentsForStudent(student.StudentID, SriLankaTime.Today.AddDays(-366), SriLankaTime.Today.AddDays(366))).Any(s => s.ExamID == examId) &&
                await attemptRep.CountByExamAndStudent(examId, student.StudentID) == 0)
                return NotFound(new { message = "Exam not found." });
            return Ok(new
            {
                examId = exam.ExamID,
                title = exam.ExamTitle,
                description = exam.Description,
                durationMinutes = exam.DurationMinutes,
                questionCount = exam.QuestionCount,
                totalMarks = exam.TotalMarks,
                maxAttempts = exam.MaxAttempts,
                attemptsUsed = await attemptRep.CountByExamAndStudent(examId, student.StudentID),
                canStart = blocked == null || resume != null,
                blockedReason = resume != null ? null : blocked,
                resumeAttemptId = resume?.AttemptID
            });
        }

        public record StartExamRequest(string ConfirmEmail);

        [HttpPost("exams/{examId}/start")]
        public async Task<IActionResult> StartExam(string examId, [FromBody] StartExamRequest request)
        {
            var student = await CurrentStudent();
            var user = Auth.GetUser();
            if (student == null || user == null) return Unauthorized();

            if (!string.Equals(request.ConfirmEmail?.Trim(), user.Email, StringComparison.OrdinalIgnoreCase))
                return UnprocessableEntity(new { message = "The email you entered doesn't match your account email." });

            // A still-running attempt (app closed, phone restarted) carries on.
            var resume = await ResumableAttempt(examId, student.StudentID);
            if (resume != null) return Ok(new { attemptId = resume.AttemptID, resumed = true });

            var exam = await examRep.Get(examId);
            if (exam == null) return NotFound(new { message = "Exam not found." });
            var blocked = await Areas.StudentPortal.ExamJoinRules.WhyCannotStart(exam, student.StudentID, examScheduleRep, registrationRep);
            if (blocked != null) return Conflict(new { message = blocked });

            try
            {
                var attemptId = await attemptRep.Start(examId, student.StudentID);
                return Ok(new { attemptId, resumed = false });
            }
            catch (Exception ex)
            {
                return Conflict(new { message = "Could not start the exam: " + CleanSqlMessage(ex.Message) });
            }
        }

        [HttpGet("attempts/{attemptId}")]
        public async Task<IActionResult> Attempt(string attemptId)
        {
            var (student, attempt) = await OwnAttempt(attemptId);
            if (student == null) return Unauthorized();
            if (attempt == null) return NotFound(new { message = "Attempt not found." });

            var exam = await examRep.Get(attempt.ExamID);
            var answers = (await attemptRep.ListAnswers(attemptId)).OrderBy(a => a.SortOrder).ToList();
            var questions = new List<object>();
            foreach (var a in answers)
            {
                var options = a.IsMCQ
                    ? (await examRep.GetOptions(a.QuestionID)).OrderBy(o => o.SortOrder)
                        .Select(o => new { id = o.OptionID, text = o.OptionTextLatex }).ToList<object>()
                    : new List<object>();
                questions.Add(new
                {
                    id = a.QuestionID,
                    type = a.QuestionType,
                    text = a.QuestionTextLatex,
                    imageUrl = a.ImageURL,
                    audioUrl = a.AudioURL,
                    videoUrl = a.VideoURL,
                    marks = a.Marks,
                    options,
                    selectedOptionId = a.SelectedOptionID,
                    writtenAnswer = a.WrittenAnswerText
                });
            }

            return Ok(new
            {
                attemptId = attempt.AttemptID,
                examTitle = attempt.ExamTitle,
                status = attempt.Status,
                secondsRemaining = attempt.SecondsRemaining,
                strikeCount = attempt.StrikeCount,
                totalMarks = attempt.TotalMarks,
                description = exam?.Description ?? "",
                // 0117: online assignment -> no proctoring; dueAt is Sri Lanka time.
                isAssignment = exam?.IsAssignment ?? false,
                dueAt = exam?.DueDate is DateTime due ? ScheduleTime.Convert(due, exam.AssignmentTimeZone, ScheduleTime.SriLanka) : (DateTime?)null,
                questions
            });
        }

        public record SaveAnswerRequest(string? SelectedOptionId, string? WrittenAnswer);

        // 0125: the open assignment screen pings every few seconds; an assignment
        // not seen for about a minute is auto-submitted (ExamAttemptSweeper).
        [HttpPost("attempts/{attemptId}/ping")]
        public async Task<IActionResult> Ping(string attemptId)
        {
            var (student, attempt) = await OwnAttempt(attemptId);
            if (student == null) return Unauthorized();
            if (attempt == null) return NotFound(new { message = "Attempt not found." });
            return Ok(new { status = await attemptRep.Touch(attemptId) });
        }

        [HttpPut("attempts/{attemptId}/answers/{questionId}")]
        public async Task<IActionResult> SaveAnswer(string attemptId, string questionId, [FromBody] SaveAnswerRequest request)
        {
            var (student, attempt) = await OwnAttempt(attemptId);
            if (student == null) return Unauthorized();
            if (attempt == null) return NotFound(new { message = "Attempt not found." });

            var written = request.WrittenAnswer ?? "";
            if (written.Length > 20000) return UnprocessableEntity(new { message = "Answer is too long." });

            // Question must be this attempt's own; an MCQ choice one of its options.
            var question = (await attemptRep.ListAnswers(attemptId)).FirstOrDefault(a => a.QuestionID == questionId);
            if (question == null) return NotFound(new { message = "Question not part of this exam." });
            if (!string.IsNullOrEmpty(request.SelectedOptionId) &&
                (!question.IsMCQ || !(await examRep.GetOptions(questionId)).Any(o => o.OptionID == request.SelectedOptionId)))
                return UnprocessableEntity(new { message = "That option isn't part of this question." });

            try
            {
                await attemptRep.SaveAnswer(attemptId, questionId, request.SelectedOptionId, written);
                await attemptRep.Touch(attemptId); // 0125
                return Ok(new { saved = true });
            }
            catch (Exception ex)
            {
                // e.g. "Attempt is no longer accepting answers" (time up / ended).
                return Conflict(new { message = CleanSqlMessage(ex.Message) });
            }
        }

        public record ViolationRequest(string Type);

        [HttpPost("attempts/{attemptId}/violations")]
        public async Task<IActionResult> Violation(string attemptId, [FromBody] ViolationRequest request)
        {
            var (student, attempt) = await OwnAttempt(attemptId);
            if (student == null) return Unauthorized();
            if (attempt == null) return NotFound(new { message = "Attempt not found." });
            // Online assignments (0117) are unproctored: never count strikes.
            if ((await examRep.Get(attempt.ExamID))?.IsAssignment == true)
                return Ok(new { strikeCount = 0, status = attempt.Status });
            try
            {
                // The server keeps the count; 3 strikes terminates the attempt.
                var (strikeCount, status) = await attemptRep.ReportViolation(attemptId, request.Type);
                return Ok(new { strikeCount, status });
            }
            catch (Exception ex)
            {
                return UnprocessableEntity(new { message = CleanSqlMessage(ex.Message) });
            }
        }

        public record SubmitRequest(bool Forced);

        [HttpPost("attempts/{attemptId}/submit")]
        public async Task<IActionResult> Submit(string attemptId, [FromBody] SubmitRequest request)
        {
            var (student, attempt) = await OwnAttempt(attemptId);
            if (student == null) return Unauthorized();
            if (attempt == null) return NotFound(new { message = "Attempt not found." });
            if (!attempt.IsInProgress) return Ok(new { status = attempt.Status, alreadyFinished = true });

            try
            {
                await attemptRep.Submit(attemptId, request.Forced);
                await ExamGraderNotifier.NotifyAsync(attempt, student, examRep, registrationRep,
                    HttpContext.RequestServices.GetRequiredService<NotificationService>());
                var exam = await examRep.Get(attempt.ExamID);
                if (exam?.IsAssignment == true) // MCQ-only + final -> release now
                    await OnlineAssignmentRules.TryAutoReleaseMcq(exam, student.StudentID, attemptRep, examRep, HttpContext.RequestServices);
                var after = await attemptRep.Get(attemptId);
                return Ok(new { status = after?.Status ?? "Submitted" });
            }
            catch (Exception ex)
            {
                // e.g. "Answer every question before submitting".
                return UnprocessableEntity(new { message = CleanSqlMessage(ex.Message) });
            }
        }

        [HttpGet("attempts/{attemptId}/result")]
        public async Task<IActionResult> Result(string attemptId)
        {
            var (student, attempt) = await OwnAttempt(attemptId);
            if (student == null) return Unauthorized();
            if (attempt == null) return NotFound(new { message = "Attempt not found." });

            var resultExam = await examRep.Get(attempt.ExamID);
            if (resultExam?.IsAssignment == true && !attempt.ResultReleasedDate.HasValue &&
                await OnlineAssignmentRules.TryAutoReleaseMcq(resultExam, student.StudentID, attemptRep, examRep, HttpContext.RequestServices))
                attempt = await attemptRep.Get(attemptId) ?? attempt;
            var released = attempt.ResultReleasedDate.HasValue;
            return Ok(new
            {
                attemptId = attempt.AttemptID,
                examTitle = attempt.ExamTitle,
                status = attempt.Status,
                submittedAt = SriLankaTime.FromUtc(attempt.SubmittedDate), // Sri Lanka wall-clock, like the rest of the app
                strikeCount = attempt.StrikeCount,
                released,
                // Marks only once the result is released, like MyResults.
                marks = released ? attempt.TotalMarksAwarded : null,
                totalMarks = attempt.TotalMarks,
                passed = released ? attempt.Passed : null,
                // Online assignment: answers can be reviewed once released (GET .../review).
                isAssignment = resultExam?.IsAssignment ?? false,
                // Exams: answers + correct options once released; assignments: any submitted attempt.
                canReview = !attempt.IsInProgress && (resultExam?.IsAssignment == true || released)
            });
        }

        // Online assignments, any submitted attempt: the student's answers,
        // MCQ right/wrong + correct option at once, total/written marks after release (same as the portal's
        // Student/OnlineAssignment/Review). Exams stay Pass/Fail only.
        [HttpGet("attempts/{attemptId}/review")]
        public async Task<IActionResult> Review(string attemptId)
        {
            var (student, attempt) = await OwnAttempt(attemptId);
            if (student == null) return Unauthorized();
            if (attempt == null) return NotFound(new { message = "Attempt not found." });
            var exam = await examRep.Get(attempt.ExamID);
            if (exam == null)
                return NotFound(new { message = "Exam not found." });
            if (attempt.IsInProgress)
                return Conflict(new { message = "Submit this attempt first to see your answers." });
            if (!exam.IsAssignment)
                return await ExamReview(attempt, exam);

            // Any submitted attempt (same as the portal): MCQs show right/wrong and
            // the correct option at once; total and written marks once released.
            if (!attempt.ResultReleasedDate.HasValue &&
                await OnlineAssignmentRules.TryAutoReleaseMcq(exam, student.StudentID, attemptRep, examRep, HttpContext.RequestServices))
                attempt = await attemptRep.Get(attemptId) ?? attempt;
            var history = (await attemptRep.ListForStudent(student.StudentID))
                .Where(a => a.ExamID == exam.ExamID && a.Status != "Voided" && !a.IsInProgress)
                .OrderBy(a => a.AttemptNumber).ToList();
            var showMarks = history.Any(a => a.ResultReleasedDate.HasValue);

            var answers = (await attemptRep.ListAnswers(attemptId)).OrderBy(a => a.SortOrder).ToList();
            var questions = new List<object>();
            foreach (var a in answers)
            {
                var options = a.IsMCQ ? (await examRep.GetOptions(a.QuestionID)).OrderBy(o => o.SortOrder).ToList() : new();
                questions.Add(new
                {
                    id = a.QuestionID,
                    type = a.QuestionType,
                    text = a.QuestionTextLatex,
                    imageUrl = AbsoluteUrl(a.ImageURL),
                    marks = a.Marks,
                    marksAwarded = a.IsMCQ || showMarks ? a.MarksAwarded : null,
                    isCorrect = a.IsCorrect,
                    selectedOptionId = a.SelectedOptionID,
                    writtenAnswer = a.WrittenAnswerText ?? "",
                    options = options.Select(o => new { id = o.OptionID, text = o.OptionTextLatex, correct = o.IsCorrect })
                });
            }
            return Ok(new
            {
                attemptId = attempt.AttemptID,
                title = exam.ExamTitle,
                marks = showMarks ? attempt.TotalMarksAwarded : null,
                totalMarks = attempt.TotalMarks,
                passed = attempt.ResultReleasedDate.HasValue ? attempt.Passed : null,
                remark = attempt.TeacherReviewRemark ?? "",
                releasedAt = attempt.ResultReleasedDate,
                released = attempt.ResultReleasedDate.HasValue,
                showMarks,
                attemptNumber = attempt.AttemptNumber,
                submittedAt = SriLankaTime.FromUtc(attempt.SubmittedDate),
                attempts = history.Select(h => new { attemptId = h.AttemptID, number = h.AttemptNumber, counts = h.AttemptID == history[^1].AttemptID }),
                questions
            });
        }

        // Proctored exam, once its result is released: score, every answer
        // right/wrong with the correct option, and the strikes (same as the
        // portal's Student/ExamAttempt/Result). Same JSON shape as an
        // assignment review, plus isExam/strikes.
        private async Task<IActionResult> ExamReview(Areas.Admin.Models.ExamAttempt attempt, Areas.Admin.Models.Exam exam)
        {
            if (!attempt.ResultReleasedDate.HasValue)
                return Conflict(new { message = "Your answers will be available once your result is released." });

            var answers = (await attemptRep.ListAnswers(attempt.AttemptID)).OrderBy(a => a.SortOrder).ToList();
            var questions = new List<object>();
            foreach (var a in answers)
            {
                var options = a.IsMCQ ? (await examRep.GetOptions(a.QuestionID)).OrderBy(o => o.SortOrder).ToList() : new();
                questions.Add(new
                {
                    id = a.QuestionID,
                    type = a.QuestionType,
                    text = a.QuestionTextLatex,
                    imageUrl = AbsoluteUrl(a.ImageURL),
                    marks = a.Marks,
                    marksAwarded = a.MarksAwarded,
                    isCorrect = a.IsCorrect,
                    selectedOptionId = a.SelectedOptionID,
                    writtenAnswer = a.WrittenAnswerText ?? "",
                    options = options.Select(o => new { id = o.OptionID, text = o.OptionTextLatex, correct = o.IsCorrect })
                });
            }
            var strikes = (await attemptRep.ListViolations(attempt.AttemptID))
                .Where(v => v.CountsAsStrike).OrderBy(v => v.StrikeNumber ?? 0)
                .Select(v => new { number = v.StrikeNumber ?? 0, type = v.ViolationType, label = ViolationLabel(v.ViolationType) });
            return Ok(new
            {
                attemptId = attempt.AttemptID,
                title = exam.ExamTitle,
                isExam = true,
                marks = attempt.TotalMarksAwarded,
                totalMarks = attempt.TotalMarks,
                passed = attempt.Passed,
                remark = "",
                releasedAt = attempt.ResultReleasedDate,
                released = true,
                showMarks = true,
                attemptNumber = attempt.AttemptNumber,
                submittedAt = SriLankaTime.FromUtc(attempt.SubmittedDate),
                attempts = Array.Empty<object>(),
                strikeCount = attempt.StrikeCount,
                strikes,
                questions
            });
        }

        private static string ViolationLabel(string type) => type switch
        {
            "TabSwitch" => "Switched to another tab or app",
            "WindowBlur" => "Left the exam window",
            "FullscreenExit" => "Exited full screen",
            "CopyPaste" => "Tried to copy or paste",
            "RightClick" => "Right-clicked on the page",
            _ => type
        };

        // Home screen: the portal dashboard's numbers, courses, pending
        // payments and alerts, in one call (same queries and rules as
        // Student/DashboardController + its view).
        [HttpGet("dashboard")]
        public async Task<IActionResult> Dashboard([FromServices] IDocumentRequestData documentRequestRep, [FromServices] ICourseData courseRep)
        {
            var student = await CurrentStudent();
            if (student == null) return Unauthorized();

            var summary = await registrationRep.GetSummaryForStudent(student.StudentID);
            var registrations = (await registrationRep.GetByStudent(student.StudentID)).ToList();
            var plans = (await registrationRep.GetInstallmentsByStudent(student.StudentID))
                .GroupBy(i => i.RegistrationID).ToDictionary(g => g.Key, g => g.OrderBy(i => i.SeqNo).ToList());
            var pendingDocuments = (await documentRequestRep.ListForStudent(student.StudentID)).Count(i => i.CanSubmit);
            // Course pictures for the course cards (one list call).
            var images = registrations.Count == 0 ? new Dictionary<string, string>()
                : (await courseRep.GetList(new Areas.Admin.Models.CourseSearchView())).GroupBy(c => c.CourseID).ToDictionary(g => g.Key, g => g.First().CourseImageURL);
            var today = SriLankaTime.Today;

            return Ok(new
            {
                studentName = student.FullName,
                passportStatus = student.PassportVerificationStatus,
                contentRestricted = student.IsContentRestricted,
                pendingDocuments,
                courseCount = summary?.CourseCount ?? 0,
                totalPaid = summary?.TotalPaid ?? 0,
                totalBalance = summary?.TotalBalance ?? 0,
                // Shown next to the totals only when every course uses it.
                currency = registrations.Select(r => r.CurrencyCode).Distinct().Count() == 1 ? registrations[0].CurrencyCode : "",
                courses = registrations.Select(r => new
                {
                    registrationId = r.RegistrationID,
                    courseTitle = r.CourseTitle,
                    courseCode = r.CourseCode,
                    imageUrl = AbsoluteUrl(images.GetValueOrDefault(r.CourseID)),
                    paymentStatus = r.PaymentStatus,
                    currency = r.CurrencyCode,
                    fee = r.CourseFee,
                    paid = r.AmountPaid,
                    balance = r.BalanceDue,
                    fullAccess = r.FullAccess,
                    active = r.IsActive == "A"
                }),
                pendingPayments = registrations.Where(r => r.BalanceDue > 0).Select(r =>
                {
                    var plan = plans.TryGetValue(r.RegistrationID, out var p) ? p : null;
                    var due = plan?.Where(i => i.IsDueBy(today)).ToList() ?? new();
                    var next = plan?.FirstOrDefault(i => i.Remaining > 0);
                    return new
                    {
                        registrationId = r.RegistrationID,
                        courseTitle = r.CourseTitle,
                        currency = r.CurrencyCode,
                        balance = r.BalanceDue,
                        planParts = plan?.Count ?? 0,
                        dueNow = due.Sum(i => i.Remaining),
                        // e.g. "Installment 2 of 4 · overdue since 5 Oct"
                        dueLabel = string.Join(" + ", due.Select(i =>
                            $"Installment {i.SeqNo} of {plan!.Count} · {(i.DueDate.Date < today ? "overdue since" : "due")} {i.DueDate:d MMM}")),
                        nextAmount = next?.Remaining ?? 0,
                        nextLabel = next == null ? "" : $"Installment {next.SeqNo} on {next.DueDate:d MMM yyyy}",
                        payUrl = $"{Request.Scheme}://{Request.Host}/Student/Courses/PayBalance?registrationId={Uri.EscapeDataString(r.RegistrationID)}"
                    };
                })
            });
        }

        // My Results: every attempt, newest first. No marks here (same as
        // the portal list); the result screen shows them once released.
        [HttpGet("results")]
        public async Task<IActionResult> Results()
        {
            var student = await CurrentStudent();
            if (student == null) return Unauthorized();

            // 0127: only the latest attempt of an assignment is shown.
            var assignmentIds = (await examRep.GetList(new Areas.Admin.Models.ExamSearchView()))
                .Where(e => e.IsAssignment).Select(e => e.ExamID).ToHashSet();
            var attempts = OnlineAssignmentRules.HideSuperseded(await attemptRep.ListForStudent(student.StudentID), assignmentIds);
            return Ok(attempts
                .OrderByDescending(a => a.SubmittedDate ?? a.StartedDate)
                .Select(a => new
                {
                    attemptId = a.AttemptID,
                    examTitle = a.ExamTitle,
                    submittedAt = SriLankaTime.FromUtc(a.SubmittedDate), // Sri Lanka wall-clock, like the rest of the app
                    status = a.Status,
                    released = a.ResultReleasedDate.HasValue,
                    releasedAt = a.ResultReleasedDate,
                    passed = a.ResultReleasedDate.HasValue ? a.Passed : null,
                    isAssignment = assignmentIds.Contains(a.ExamID)
                }));
        }

        private async Task<Areas.Admin.Models.ExamAttempt?> ResumableAttempt(string examId, string studentId) =>
            (await attemptRep.ListForStudent(studentId))
                .FirstOrDefault(a => a.ExamID == examId && a.IsInProgress && a.SecondsRemaining > 0);

        private async Task<(Areas.Admin.Models.Student? Student, Areas.Admin.Models.ExamAttempt? Attempt)> OwnAttempt(string attemptId)
        {
            var student = await CurrentStudent();
            if (student == null) return (null, null);
            var attempt = await attemptRep.Get(attemptId);
            return (student, attempt != null && attempt.StudentID == student.StudentID ? attempt : null);
        }

        // "Maximum attempts reached. Script: edu.ExamAttempt_Start" -> "Maximum attempts reached."
        private static string CleanSqlMessage(string message)
        {
            var i = message.IndexOf(". Script:", StringComparison.Ordinal);
            var m = (i > 0 ? message[..i] : message).Trim();
            return m.EndsWith('.') ? m : m + ".";
        }

        private static object Row(string kind, string title, string subtitle, string value = "", string tone = "info") =>
            new { kind, title, subtitle, value, tone };

        private async Task<Areas.Admin.Models.Student?> CurrentStudent()
        {
            var userId = Auth.GetUserId();
            return string.IsNullOrEmpty(userId) ? null : await studentRep.GetByUserID(userId);
        }

        // Latest released app build. The app checks this on every launch and
        // resume and, when `force` is true, can't be used until it updates.
        // Version and size are read from the uploaded APK itself
        // (AppRelease/proton-student.apk), "what's new" from an optional
        // AppRelease/notes.txt beside it -- uploading the APK is the release.
        // Optional override in appsettings.Production.json (used when
        // LatestBuild > 0):
        //   "StudentApp": { "LatestVersion": "1.1.0", "LatestBuild": 2,
        //                   "MinBuild": 1, "ApkUrl": "https://.../proton.apk",
        //                   "Notes": "...", "ForceUpdate": true }
        // Readable signed out too, so the check runs before the login screen.
        [HttpGet("version")]
        public IActionResult Version([FromServices] IConfiguration config, [FromServices] IWebHostEnvironment env)
        {
            var s = config.GetSection("ApplicationSettings:StudentApp");
            var apkPath = StudentAppDownloadController.ApkPath(env);
            var apk = ApkVersionReader.Read(apkPath);
            var overrideBuild = int.TryParse(s["LatestBuild"], out var b) ? b : 0;

            var notesPath = Path.Combine(Path.GetDirectoryName(apkPath)!, "notes.txt");
            var fileNotes = System.IO.File.Exists(notesPath) ? System.IO.File.ReadAllText(notesPath).Trim() : "";

            return Ok(new
            {
                latestVersion = overrideBuild > 0 ? s["LatestVersion"] ?? "" : apk?.VersionName ?? "",
                latestBuild = overrideBuild > 0 ? overrideBuild : apk?.VersionCode ?? 0,
                minBuild = int.TryParse(s["MinBuild"], out var m) ? m : 0,
                // Blank ApkUrl = the copy this site serves itself.
                apkUrl = string.IsNullOrWhiteSpace(s["ApkUrl"])
                    ? $"{Request.Scheme}://{Request.Host}{StudentAppDownloadController.ApkRoute}"
                    : SafeUrl.OrEmpty(s["ApkUrl"]),
                apkSize = apk?.SizeBytes ?? 0,
                notes = !string.IsNullOrWhiteSpace(s["Notes"]) ? s["Notes"]! : fileNotes,
                // Every newer build is required unless switched off here.
                force = !string.Equals(s["ForceUpdate"], "false", StringComparison.OrdinalIgnoreCase)
            });
        }

        // Header/drawer summary: name, email, photo, verification state.
        [HttpGet("me")]
        public async Task<IActionResult> Me()
        {
            var user = Auth.GetUser();
            if (user == null) return Unauthorized();
            var student = await studentRep.GetByUserID(user.Id);
            if (student == null) return Forbid();

            return Ok(new
            {
                studentId = student.StudentID,
                fullName = student.FullName,
                email = user.Email,
                profileImageUrl = student.ProfileImageUrl,
                accountStatus = student.AccountVerificationStatus,
                contentRestricted = student.IsContentRestricted
            });
        }

        [HttpGet("notifications")]
        public async Task<IActionResult> Notifications()
        {
            var userId = await StudentUserId();
            if (userId == null) return Unauthorized();

            var items = await notificationRep.ListForUser(userId, 30);
            var unread = await notificationRep.UnreadCount(userId);
            return Ok(new
            {
                unread,
                items = items.Select(n => new
                {
                    id = n.NotificationID,
                    type = n.EventType,
                    title = n.Title,
                    body = n.Body,
                    isRead = n.IsRead,
                    // Website path; the app maps it to its own screen (tap to open).
                    link = n.LinkUrl,
                    createdAt = n.CreatedDate
                })
            });
        }

        [HttpPost("notifications/{id}/read")]
        public async Task<IActionResult> MarkRead(string id)
        {
            var userId = await StudentUserId();
            if (userId == null) return Unauthorized();
            // The proc only updates a row owned by this user.
            await notificationRep.MarkRead(id, userId);
            return Ok();
        }

        [HttpPost("notifications/read-all")]
        public async Task<IActionResult> MarkAllRead()
        {
            var userId = await StudentUserId();
            if (userId == null) return Unauthorized();
            await notificationRep.MarkAllRead(userId);
            return Ok();
        }

        // Signed in AND a student -- an admin/lecturer cookie gets nothing here.
        private async Task<string?> StudentUserId()
        {
            var userId = Auth.GetUserId();
            if (string.IsNullOrEmpty(userId)) return null;
            return await studentRep.GetByUserID(userId) == null ? null : userId;
        }
    }

    [AttributeUsage(AttributeTargets.Class)]
    public class RequireAppHeaderAttribute : Attribute, IActionFilter
    {
        public void OnActionExecuting(ActionExecutingContext context)
        {
            if (!context.HttpContext.Request.Headers.ContainsKey("X-Proton-App"))
                context.Result = new BadRequestObjectResult(new { message = "This endpoint is for the Proton app." });
        }

        public void OnActionExecuted(ActionExecutedContext context) { }
    }
}
