using Microsoft.AspNetCore.Mvc;
using Web_Backend.Areas.Admin.Data;
using Web_Backend.Areas.Admin.Models;
using Web_Backend.Areas.StudentPortal;

namespace Web_Backend.Classes
{
    // Online assignments (0117) for the Admin and Lecturer portals, opened
    // from a Classroom batch: create/schedule (open + due date), author
    // questions with the same editor as Exams (Views/Shared/Exam/
    // _QuestionEditor), and see who submitted. Grading reuses the exam
    // grading screens (Lecturer ExamReview / Admin ExamGrading); a lecturer's
    // approval releases an assignment result directly (ExamReviewController).
    // Subclasses decide who may see/edit which batches, like
    // ClassroomStaffController.
    public abstract class OnlineAssignmentStaffController : Controller
    {
        private const string UploadFolder = "Exams";
        private static readonly string[] AudioExtensions = { ".mp3", ".wav", ".ogg", ".m4a" };
        private static readonly string[] VideoExtensions = { ".mp4", ".webm", ".ogg", ".mov" };
        private const long AudioVideoMaxBytes = 50 * 1024 * 1024;

        protected readonly IExamData examRep;
        protected readonly IExamAttemptData attemptRep;
        protected readonly ICourseScheduleData scheduleRep;
        protected readonly IExamScheduleData examScheduleRep;
        protected readonly IBatchModuleData moduleRep;
        private readonly IImageUploader uploader;

        protected OnlineAssignmentStaffController(IExamData examRep, IExamAttemptData attemptRep, ICourseScheduleData scheduleRep, IImageUploader uploader, IExamScheduleData examScheduleRep, IBatchModuleData moduleRep)
        {
            this.moduleRep = moduleRep;
            this.examScheduleRep = examScheduleRep;
            this.examRep = examRep;
            this.attemptRep = attemptRep;
            this.scheduleRep = scheduleRep;
            this.uploader = uploader;
        }

        protected abstract void CheckView();
        protected abstract void CheckEdit();
        // Deleting; defaults to the edit check (Lecturer). Admin overrides with 'D'.
        protected virtual void CheckDelete() => CheckEdit();
        protected abstract bool CanEdit();

        // Batches the current user may manage.
        protected abstract Task<List<CourseSchedule>> GetBatches();

        // Controller hosting Grade(attemptId) for this portal.
        protected abstract string GradeController { get; }

        // Admins mark any assignment; a lecturer only one with no chosen
        // marker or where they are the marker (0122).
        protected abstract bool IsAdmin { get; }

        // 0123: several markers; none chosen = any lecturer of the batch.
        protected async Task<bool> CanMark(Exam exam)
        {
            if (!CanEdit()) return false;
            if (IsAdmin) return true;
            var markers = await examRep.ListAssignmentMarkers(exam.ExamID);
            return markers.Count == 0 || markers.Any(m => m.UserID == Auth.GetUserId());
        }

        // Sidebar "Assignment review": every submission of the assignments this
        // user can see, across their batches. tab = mark | released.
        [HttpGet]
        public async Task<IActionResult> Review(string tab = "mark")
        {
            CheckView();
            var batches = (await GetBatches()).ToDictionary(b => b.ScheduleID, b => b);
            // Also assignments of other batches where this user is a chosen
            // marker (review/marking only -- not editing; see FindSubmission).
            var markedByMe = (await examRep.ListAssignmentMarkers())
                .Where(m => m.UserID == Auth.GetUserId()).Select(m => m.ExamID).ToHashSet();
            var linkedToMine = (await examRep.ListAssignmentLinks())
                .Where(l => batches.ContainsKey(l.CourseScheduleID)).Select(l => l.OwnerID).ToHashSet(); // 0131
            var exams = (await examRep.GetList(new ExamSearchView { IsActive = "A" }))
                .Where(x => x.IsAssignment && (batches.ContainsKey(x.AssignmentScheduleID) || linkedToMine.Contains(x.ExamID) || markedByMe.Contains(x.ExamID)))
                .ToDictionary(x => x.ExamID, x => x);
            foreach (var sid in exams.Values.Select(x => x.AssignmentScheduleID).Where(s => !batches.ContainsKey(s)).Distinct().ToList())
            {
                var b = await scheduleRep.Get(sid);
                if (b != null) batches[sid] = b;
            }
            var all = exams.Count == 0 ? new List<ExamAttempt>() :
                (await attemptRep.ListAllForAdmin()).Where(a => exams.ContainsKey(a.ExamID)).ToList();
            // 0127: only FINAL attempts are marked; one a student may still
            // retry waits, a superseded one is never marked.
            var states = await OnlineAssignmentRules.Classify(exams.Values, all, examRep);
            var attempts = all.Where(a => states.GetValueOrDefault(a.AttemptID) == "final")
                .OrderByDescending(a => a.SubmittedDate).ToList();
            // 0131: a lecturer of another linked batch sees only their own students' work.
            var limits = new Dictionary<string, HashSet<string>?>();
            foreach (var x in exams.Values) limits[x.ExamID] = await VisibleStudents(x);
            attempts = attempts.Where(a => limits.GetValueOrDefault(a.ExamID) is not { } lim || lim.Contains(a.StudentID)).ToList();
            ViewBag.WaitingCount = all.Count(a => states.GetValueOrDefault(a.AttemptID) == "waiting");

            ViewBag.CurrentUser = Auth.GetUser();
            ViewBag.Tab = tab == "released" ? "released" : "mark";
            ViewBag.Exams = exams;
            ViewBag.Batches = batches;
            ViewBag.MineOnly = !IsAdmin;
            ViewBag.Markers = (await examRep.ListAssignmentMarkers()).GroupBy(m => m.ExamID).ToDictionary(g => g.Key, g => g.Select(m => m.UserID).ToHashSet());
            ViewBag.UserId = Auth.GetUserId();
            return View("Review", attempts);
        }

        // Every lecturer/instructor (same list as exam scheduling), for "Marked by".
        private Task<List<AppUser>> Instructors() =>
            HttpContext.RequestServices.GetRequiredService<IUserData>().GetInstructors();

        private async Task<CourseSchedule?> FindBatch(string? scheduleId)
        {
            if (string.IsNullOrWhiteSpace(scheduleId)) return null;
            return (await GetBatches()).FirstOrDefault(b => b.ScheduleID == scheduleId);
        }

        // The assignment, only if it is one and belongs to a batch this user manages.
        private async Task<(Exam? Exam, CourseSchedule? Batch)> FindAssignment(string? examId)
        {
            if (string.IsNullOrWhiteSpace(examId)) return (null, null);
            var exam = await examRep.Get(examId);
            if (exam == null || !exam.IsAssignment) return (null, null);
            var batch = await FindBatch(exam.AssignmentScheduleID);
            return batch == null ? (null, null) : (exam, batch);
        }

        // 0131: the assignment in one of this user's batches -- its home
        // classroom or any batch it is set for. Home managers (and admins)
        // edit it; managers of another linked batch see and mark it.
        private async Task<(Exam? Exam, CourseSchedule? Batch)> FindLinkedAssignment(string? examId)
        {
            var (exam, batch) = await FindAssignment(examId);
            if (exam != null) return (exam, batch);
            if (string.IsNullOrWhiteSpace(examId)) return (null, null);
            var e = await examRep.Get(examId);
            if (e == null || !e.IsAssignment) return (null, null);
            var mine = (await GetBatches()).ToDictionary(b => b.ScheduleID);
            var link = (await examRep.ListAssignmentLinks(e.ExamID)).FirstOrDefault(l => mine.ContainsKey(l.CourseScheduleID));
            return link == null ? (null, null) : (e, mine[link.CourseScheduleID]);
        }

        // Student IDs in this user's batches that the assignment is set for
        // (null = no limit: admin, home-classroom lecturer or chosen marker).
        private async Task<HashSet<string>?> VisibleStudents(Exam exam)
        {
            if (IsAdmin || (await FindAssignment(exam.ExamID)).Exam != null) return null;
            if ((await examRep.ListAssignmentMarkers(exam.ExamID)).Any(m => m.UserID == Auth.GetUserId())) return null;
            var mine = (await GetBatches()).Select(b => b.ScheduleID).ToHashSet();
            var linked = (await examRep.ListAssignmentLinks(exam.ExamID)).Select(l => l.CourseScheduleID).Where(mine.Contains).ToHashSet();
            var rows = await HttpContext.RequestServices.GetRequiredService<IAudienceData>().Students();
            return rows.Where(r => r.BatchID != null && linked.Contains(r.BatchID)).Select(r => r.StudentID).ToHashSet();
        }

        private IActionResult NotFoundBack(string? scheduleId = null)
        {
            TempData["ErrorMessage"] = "Assignment not found, or you don't have access to it.";
            return string.IsNullOrEmpty(scheduleId)
                ? RedirectToAction("Index", "Classroom")
                : RedirectToAction("Index", new { scheduleId });
        }

        [HttpGet]
        public async Task<IActionResult> Index(string scheduleId)
        {
            CheckView();
            var batch = await FindBatch(scheduleId);
            if (batch == null) return NotFoundBack();

            var allLinks = (await examRep.ListAssignmentLinks()).GroupBy(l => l.OwnerID).ToDictionary(g => g.Key, g => g.ToList());
            var exams = (await examRep.GetList(new ExamSearchView { IsActive = "A" }))
                .Where(x => x.IsAssignment && (x.AssignmentScheduleID == scheduleId
                    || (allLinks.TryGetValue(x.ExamID, out var ls) && ls.Any(l => l.CourseScheduleID == scheduleId))))
                .OrderByDescending(x => x.DueDate).ToList();
            var ids = exams.Select(x => x.ExamID).ToHashSet();
            var attempts = ids.Count == 0
                ? new List<ExamAttempt>()
                : (await attemptRep.ListAllForAdmin()).Where(a => ids.Contains(a.ExamID) && a.Status != "Voided").ToList();
            // 0127: count each student's latest attempt only.
            var states = await OnlineAssignmentRules.Classify(exams, attempts, examRep);
            attempts = attempts.Where(a => states.GetValueOrDefault(a.AttemptID) != "superseded").ToList();

            var selected = new Dictionary<string, List<ExamScheduleStudentRow>>();
            foreach (var x in exams) selected[x.ExamID] = await examRep.ListAssignmentStudents(x.ExamID);

            ViewBag.CurrentUser = Auth.GetUser();
            return View("Index", new OnlineAssignmentListViewModel
            {
                Batch = batch,
                CanEdit = CanEdit(),
                Rows = exams.Select(x =>
                {
                    var mine = attempts.Where(a => a.ExamID == x.ExamID).ToList();
                    return new OnlineAssignmentRow
                    {
                        Exam = x,
                        InProgress = mine.Count(a => a.IsInProgress),
                        Submitted = mine.Count(a => !a.IsInProgress),
                        AwaitingMarks = mine.Count(a => states.GetValueOrDefault(a.AttemptID) == "final" && !a.ResultReleasedDate.HasValue),
                        Released = mine.Count(a => a.ResultReleasedDate.HasValue),
                        SelectedStudents = selected[x.ExamID],
                        Links = allLinks.GetValueOrDefault(x.ExamID) ?? new()
                    };
                }).ToList()
            });
        }

        [HttpGet]
        public async Task<IActionResult> Add(string scheduleId, string? moduleId)
        {
            CheckEdit();
            var batch = await FindBatch(scheduleId);
            if (batch == null) return NotFoundBack();

            // New assignments use the site's default zone (Admin -> Site Content),
            // same as new class/exam schedules (0119); the lecturer can switch.
            var zone = await ScheduleTime.DefaultZone(HttpContext.RequestServices.GetRequiredService<DBAccess.IDBAccess>());
            var now = ScheduleTime.Now(zone);
            return await EditView(batch, new OnlineAssignmentForm
            {
                ScheduleID = scheduleId,
                ModuleID = moduleId ?? "",
                TimeZone = zone,
                MarkerUserIDs = IsAdmin ? new List<string>() : new List<string> { Auth.GetUserId() },
                OpenDate = now.AddMinutes(-now.Minute % 15).AddSeconds(-now.Second),
                DueDate = now.Date.AddDays(7).AddHours(23).AddMinutes(59)
            }, null, "details");
        }

        [HttpGet]
        public async Task<IActionResult> Edit(string id, string tab = "details")
        {
            CheckView();
            var (exam, batch) = await FindLinkedAssignment(id);
            if (exam == null) return NotFoundBack();
            var form = ToForm(exam);
            form.MarkerUserIDs = (await examRep.ListAssignmentMarkers(exam.ExamID)).Select(m => m.UserID).ToList();
            var chosen = await examRep.ListAssignmentStudents(exam.ExamID);
            form.StudentIDs = chosen.Select(c => c.StudentID).ToList();
            form.AudienceJSON = AudienceRules.FromSaved(await examRep.ListAssignmentLinks(exam.ExamID), form.StudentIDs).ToJson();
            return await EditView(batch!, form, exam, tab == "questions" ? "questions" : "details");
        }

        private static OnlineAssignmentForm ToForm(Exam e) => new()
        {
            ExamID = e.ExamID,
            ScheduleID = e.AssignmentScheduleID,
            ModuleID = e.AssignmentModuleID ?? "",
            Title = e.ExamTitle,
            Description = e.Description,
            OpenDate = e.OpenDate,
            DueDate = e.DueDate,
            PassingPercentage = e.PassingPercentage ?? 50,
            MaxAttempts = Math.Max(1, e.MaxAttempts),
            TimeZone = ScheduleTime.Normalize(e.AssignmentTimeZone)
        };

        private async Task<IActionResult> EditView(CourseSchedule batch, OnlineAssignmentForm form, Exam? exam, string tab)
        {
            var detail = new ExamDetailViewModel { Exam = exam ?? new Exam(), ActiveTab = tab };
            var attemptCount = 0;
            if (exam != null)
            {
                var questions = await examRep.GetQuestions(exam.ExamID);
                foreach (var q in questions.Where(q => q.IsMCQ))
                    q.Options = await examRep.GetOptions(q.QuestionID);
                detail.Questions = questions;
                attemptCount = await CountAttempts(exam.ExamID);
            }

            ViewBag.CurrentUser = Auth.GetUser();
            var canEdit = CanEdit() && (exam == null || IsAdmin || (await FindAssignment(exam.ExamID)).Exam != null);
            return View("Edit", new OnlineAssignmentEditViewModel
            {
                Batch = batch,
                Form = form,
                Detail = detail,
                Tab = exam == null ? "details" : tab,
                AttemptCount = attemptCount,
                CanEdit = canEdit,
                Modules = await moduleRep.List(batch.ScheduleID),
                Lecturers = await Instructors(),
                Audience = await PickerFor(form, canEdit)
            });
        }

        // 0131: batches this user may set it for (+ any it is already set for),
        // and the students to pick from.
        private async Task<(List<CourseSchedule> Batches, List<AudienceStudentRow> Students)> AudienceOptions(string? examId)
        {
            var batches = await GetBatches();
            if (!string.IsNullOrEmpty(examId))
            {
                var have = batches.Select(b => b.ScheduleID).ToHashSet();
                var extra = (await examRep.ListAssignmentLinks(examId)).Select(l => l.CourseScheduleID).Where(id => !have.Contains(id)).ToHashSet();
                if (extra.Count > 0)
                    batches = batches.Concat((await scheduleRep.GetList(new CourseScheduleSearchView { IsActive = "A" })).Where(b => extra.Contains(b.ScheduleID))).ToList();
            }
            var students = await HttpContext.RequestServices.GetRequiredService<IAudienceData>().Students();
            if (!IsAdmin)
            {
                // a lecturer picks from the students of their own batches
                var ids = batches.Select(b => b.ScheduleID).ToHashSet();
                var keep = students.Where(r => r.BatchID != null && ids.Contains(r.BatchID)).Select(r => r.StudentID).ToHashSet();
                students = students.Where(r => keep.Contains(r.StudentID) && r.BatchID != null && ids.Contains(r.BatchID)).ToList();
            }
            return (batches.OrderBy(b => b.CourseTitle).ThenBy(b => b.ScheduleName).ToList(), students);
        }

        private async Task<AudiencePickerModel> PickerFor(OnlineAssignmentForm form, bool canEdit)
        {
            var (batches, students) = await AudienceOptions(form.IsNew ? null : form.ExamID);
            var ids = batches.Select(b => b.ScheduleID).ToHashSet();
            return new AudiencePickerModel
            {
                FieldName = "Form.AudienceJSON",
                Noun = "assignment",
                ShowModules = true,
                HomeBatchID = form.ScheduleID,
                ReadOnly = !canEdit,
                Batches = batches,
                Modules = (await HttpContext.RequestServices.GetRequiredService<IAudienceData>().AllModules()).Where(m => ids.Contains(m.ScheduleID)).ToList(),
                Students = students,
                Selection = string.IsNullOrWhiteSpace(form.AudienceJSON)
                    ? new AudienceSelection { Batches = new() { new AudienceBatchPick { Id = form.ScheduleID, ModuleId = form.ModuleID } } }
                    : AudienceSelection.Parse(form.AudienceJSON)
            };
        }

        private async Task<int> CountAttempts(string examId) =>
            (await attemptRep.ListAllForAdmin()).Count(a => a.ExamID == examId && a.Status != "Voided");

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Save([Bind(Prefix = "Form")] OnlineAssignmentForm form)
        {
            CheckEdit();
            Exam? existing = null;
            CourseSchedule? batch;
            if (form.IsNew)
            {
                batch = await FindBatch(form.ScheduleID);
            }
            else
            {
                (existing, batch) = await FindAssignment(form.ExamID);
            }
            if (batch == null) return NotFoundBack();
            form.ScheduleID = batch.ScheduleID;

            if (form.OpenDate.HasValue && form.DueDate.HasValue && form.DueDate <= form.OpenDate)
                ModelState.AddModelError("Form.DueDate", "The due date must be after the open date.");
            form.TimeZone = ScheduleTime.Normalize(form.TimeZone);
            if (form.IsNew && form.DueDate.HasValue && form.DueDate <= ScheduleTime.Now(form.TimeZone))
                ModelState.AddModelError("Form.DueDate", "The due date must be in the future.");
            var instructorIds = (await Instructors()).Select(i => i.UserID).ToHashSet();
            form.MarkerUserIDs = form.MarkerUserIDs.Where(instructorIds.Contains).Distinct().ToList();
            // 0131: who takes it -- batches (+ module each), or picked students.
            var (optBatches, optStudents) = await AudienceOptions(form.IsNew ? null : form.ExamID);
            var (picks, picked, audienceError) = AudienceRules.Clean(AudienceSelection.Parse(form.AudienceJSON), optBatches, optStudents,
                await HttpContext.RequestServices.GetRequiredService<IAudienceData>().AllModules(), restrictStandaloneToAllowed: !IsAdmin);
            if (audienceError != null) ModelState.AddModelError("Form.AudienceJSON", audienceError);
            if (!ModelState.IsValid)
            {
                TempData["ErrorMessage"] = string.Join(" ", ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage).Distinct());
                return await EditView(batch, form, existing, "details");
            }

            try
            {
                var exam = existing ?? new Exam { MaxAttempts = 1, IsActive = "A" };
                exam.ExamTitle = form.Title.Trim();
                exam.Description = form.Description?.Trim() ?? "";
                exam.CourseID = batch.CourseID;   // lets the batch's lecturers grade it (ExamReview access)
                exam.SubjectID = "";
                exam.DurationMinutes = null;
                exam.PassingMarks = null;
                exam.PassingPercentage = form.PassingPercentage;
                exam.MaxAttempts = Math.Clamp(form.MaxAttempts, 1, 5);

                var id = await examRep.AddEdit(exam);
                // Home classroom stays the batch it was made in; its module = the one picked for it.
                var homeModule = picks.FirstOrDefault(p => p.Id == batch.ScheduleID)?.ModuleId ?? "";
                await examRep.SetAssignment(id, batch.ScheduleID, form.OpenDate!.Value, form.DueDate!.Value, Auth.GetUserId(), homeModule);
                await examRep.SetAssignmentStudents(id, picked);
                await HttpContext.RequestServices.GetRequiredService<IAudienceData>().SetAssignmentBatches(id, picks);
                await examRep.SetAssignmentExtra(id, null, form.TimeZone);
                await examRep.SetAssignmentMarkers(id, form.MarkerUserIDs);

                TempData["SuccessMessage"] = form.IsNew ? "Assignment created — now add its questions." : "Assignment updated.";
                return RedirectToAction("Edit", new { id, tab = form.IsNew ? "questions" : "details" });
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Could not save the assignment: " + ex.Message;
                return await EditView(batch, form, existing, "details");
            }
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Remove(string id)
        {
            CheckDelete();
            var (exam, batch) = await FindAssignment(id);
            if (exam == null) return NotFoundBack();
            try
            {
                await examRep.Deactivate(id);
                TempData["SuccessMessage"] = $"\"{exam.ExamTitle}\" was removed. Submitted work and results are kept.";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Could not remove the assignment: " + ex.Message;
            }
            return RedirectToAction("Index", new { scheduleId = batch!.ScheduleID });
        }

        [HttpGet]
        public async Task<IActionResult> Results(string id)
        {
            CheckView();
            var (exam, batch) = await FindLinkedAssignment(id);
            if (exam == null) return NotFoundBack();
            var limit = await VisibleStudents(exam); // 0131: own batches' students only

            var resultAttempts = (await attemptRep.ListAllForAdmin())
                .Where(a => a.ExamID == id && a.Status != "Voided" && (limit == null || limit.Contains(a.StudentID)))
                .OrderBy(a => a.StudentName).ThenByDescending(a => a.AttemptNumber).ToList();
            ViewBag.States = await OnlineAssignmentRules.Classify(new[] { exam }, resultAttempts, examRep); // 0127
            ViewBag.CurrentUser = Auth.GetUser();
            return View("Results", new OnlineAssignmentResultsViewModel
            {
                Batch = batch!,
                Exam = exam,
                Attempts = resultAttempts,
                GradeController = GradeController
            });
        }

        // ---------- Marking (admin and lecturer) ----------
        // One submission: mark written answers (MCQs are auto-marked), then
        // "Approve & release" -- the student sees marks + answers at once and
        // gets a notification. Assignments have no separate admin step.

        private async Task<(ExamAttempt? Attempt, Exam? Exam, CourseSchedule? Batch)> FindSubmission(string? attemptId)
        {
            if (string.IsNullOrWhiteSpace(attemptId)) return (null, null, null);
            var attempt = await attemptRep.Get(attemptId);
            if (attempt == null) return (null, null, null);
            // edu.ExamAttempt_Get has no student name/email -- fill them for the page.
            if (string.IsNullOrEmpty(attempt.StudentName))
            {
                var s = await HttpContext.RequestServices.GetRequiredService<IStudentData>().Get(attempt.StudentID);
                if (s != null)
                {
                    attempt.StudentName = string.IsNullOrWhiteSpace(s.FullName) ? $"{s.FirstName} {s.LastName}".Trim() : s.FullName;
                    attempt.StudentEmail = s.Email;
                }
            }
            var (exam, batch) = await FindLinkedAssignment(attempt.ExamID);
            if (exam != null && await VisibleStudents(exam) is { } lim && !lim.Contains(attempt.StudentID))
                (exam, batch) = (null, null);
            if (exam == null)
            {
                // A chosen marker from outside the batch may review/mark it
                // (only these marking actions use FindSubmission).
                var e = await examRep.Get(attempt.ExamID);
                if (e != null && e.IsAssignment &&
                    (await examRep.ListAssignmentMarkers(e.ExamID)).Any(m => m.UserID == Auth.GetUserId()))
                {
                    exam = e;
                    batch = await scheduleRep.Get(e.AssignmentScheduleID);
                }
            }
            return exam == null ? (null, null, null) : (attempt, exam, batch);
        }

        // 0127: final | waiting | superseded | inprogress | voided for one attempt.
        private async Task<string> AttemptState(ExamAttempt attempt, Exam exam)
        {
            var siblings = (await attemptRep.ListForStudent(attempt.StudentID)).Where(a => a.ExamID == exam.ExamID);
            return (await OnlineAssignmentRules.Classify(new[] { exam }, siblings, examRep)).GetValueOrDefault(attempt.AttemptID, "final");
        }

        [HttpGet]
        public async Task<IActionResult> Grade(string attemptId, string? from = null)
        {
            CheckView();
            var (attempt, exam, batch) = await FindSubmission(attemptId);
            if (attempt == null) return NotFoundBack();

            var answers = (await attemptRep.ListAnswers(attemptId)).OrderBy(a => a.SortOrder).ToList();
            ViewBag.CurrentUser = Auth.GetUser();
            ViewBag.Attempt = attempt;
            ViewBag.Exam = exam;
            ViewBag.Batch = batch;
            ViewBag.From = from == "review" ? "review" : "";
            var canMark = await CanMark(exam!);
            ViewBag.CanEdit = canMark;
            // Outside markers can't open the batch's Submissions page -- back goes to Assignment review.
            ViewBag.InBatch = (await FindLinkedAssignment(exam!.ExamID)).Exam != null;
            var state = await AttemptState(attempt, exam!);
            ViewBag.AttemptState = state;
            // Every submitted attempt by this student on this assignment, for
            // comparing them (switcher on the page).
            ViewBag.History = (await attemptRep.ListForStudent(attempt.StudentID))
                .Where(a => a.ExamID == exam!.ExamID && a.Status != "Voided" && !a.IsInProgress)
                .OrderBy(a => a.AttemptNumber).ToList();
            ViewBag.MarkerNote = !canMark ? "Only the chosen marking lecturers can mark and release this assignment."
                : state == "waiting" ? "The student can still try again before the due date, so this attempt isn't ready to mark yet. It's marked once they use all their attempts, press “I'm done”, or the due date passes."
                : state == "superseded" ? "The student submitted a newer attempt, which is the one that counts. This earlier attempt is kept for the record only."
                : "";
            if (state is "waiting" or "superseded") ViewBag.CanEdit = false;
            ViewBag.OptionsByQuestion = await ExamAnswerOptions.ForMcq(answers, examRep);
            return View("Grade", answers);
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveGrade(string attemptId, string questionId, decimal marksAwarded, string? from = null)
        {
            CheckEdit();
            var (attempt, exam, _) = await FindSubmission(attemptId);
            if (attempt == null) return NotFoundBack();
            if (!await CanMark(exam!)) { TempData["ErrorMessage"] = "Only the chosen marking lecturers can mark this assignment."; return RedirectToAction("Grade", new { attemptId, from }); }
            if (await AttemptState(attempt, exam!) is "waiting" or "superseded") { TempData["ErrorMessage"] = "This attempt isn't final yet (or a newer one replaced it), so it can't be marked."; return RedirectToAction("Grade", new { attemptId, from }); }
            if (attempt.ResultReleasedDate.HasValue)
            {
                TempData["ErrorMessage"] = "Marks are already released to the student.";
                return RedirectToAction("Grade", new { attemptId, from });
            }
            try
            {
                await attemptRep.GradeWritten(attemptId, questionId, marksAwarded);
                TempData["SuccessMessage"] = "Marks saved.";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Could not save marks: " + ex.Message;
            }
            return RedirectToAction("Grade", new { attemptId, from });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Release(string attemptId, string? from = null)
        {
            CheckEdit();
            var (attempt, exam, _) = await FindSubmission(attemptId);
            if (attempt == null) return NotFoundBack();
            if (!await CanMark(exam!)) { TempData["ErrorMessage"] = "Only the chosen marking lecturers can release this assignment."; return RedirectToAction("Grade", new { attemptId, from }); }
            if (await AttemptState(attempt, exam!) is "waiting" or "superseded") { TempData["ErrorMessage"] = "This attempt isn't final yet (or a newer one replaced it), so it can't be marked."; return RedirectToAction("Grade", new { attemptId, from }); }
            var userId = Auth.GetUserId();
            try
            {
                if (attempt.TeacherReviewStatus != "Approved")
                    await attemptRep.TeacherApprove(attemptId, userId);
                var released = await attemptRep.AdminApprove(attemptId, userId);
                if (released != null)
                    await ResultReleaseNotifier.NotifyAsync(released, attempt.StudentID, HttpContext.RequestServices);
                TempData["SuccessMessage"] = $"Marks released to {attempt.StudentName}. They've been notified.";
                return from != "review" && (await FindLinkedAssignment(exam!.ExamID)).Exam != null
                    ? RedirectToAction("Results", new { id = exam.ExamID })
                    : RedirectToAction("Review");
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Could not release: " + ex.Message.Replace(". Script: edu.ExamAttempt_TeacherApprove", "").Replace(". Script: edu.ExamAttempt_AdminApprove", "");
                return RedirectToAction("Grade", new { attemptId, from });
            }
        }

        // Reject one submission (same choices as the exam reject):
        //  * mode = "remark": sent back for marking again (TeacherReject).
        //  * mode = "redo":   the attempt is set aside (Voided, kept on record)
        //    and the student may answer again until their own redo deadline;
        //    they get a notification with the reason.
        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Reject(string attemptId, string remark, string mode, DateTime? redoDueDate, string? from = null)
        {
            CheckEdit();
            var (attempt, exam, _) = await FindSubmission(attemptId);
            if (attempt == null) return NotFoundBack();
            if (!await CanMark(exam!)) { TempData["ErrorMessage"] = "Only the chosen marking lecturers can reject this submission."; return RedirectToAction("Grade", new { attemptId, from }); }
            if (await AttemptState(attempt, exam!) is "waiting" or "superseded") { TempData["ErrorMessage"] = "This attempt isn't final yet (or a newer one replaced it), so it can't be marked."; return RedirectToAction("Grade", new { attemptId, from }); }
            if (attempt.ResultReleasedDate.HasValue) { TempData["ErrorMessage"] = "Marks are already released to the student."; return RedirectToAction("Grade", new { attemptId, from }); }
            if (string.IsNullOrWhiteSpace(remark)) { TempData["ErrorMessage"] = "Write a reason so the student knows what to fix."; return RedirectToAction("Grade", new { attemptId, from }); }

            var userId = Auth.GetUserId();
            try
            {
                if (mode == "redo")
                {
                    var zone = exam!.AssignmentTimeZone;
                    var due = redoDueDate ?? ScheduleTime.Now(zone).AddDays(3);
                    if (due <= ScheduleTime.Now(zone))
                    {
                        TempData["ErrorMessage"] = "The redo deadline must be in the future.";
                        return RedirectToAction("Grade", new { attemptId, from });
                    }
                    await attemptRep.GrantRetake(attemptId, userId, remark.Trim());
                    await examRep.SetAssignmentRedo(exam.ExamID, attempt.StudentID, due, remark.Trim(), userId);

                    var student = await HttpContext.RequestServices.GetRequiredService<IStudentData>().Get(attempt.StudentID);
                    await HttpContext.RequestServices.GetRequiredService<NotificationService>().NotifyUser(student?.UserID, "AssignmentRedo",
                        "Please redo your assignment",
                        $"\"{exam.ExamTitle}\": {remark.Trim()} — redo by {ScheduleTime.DualDateTime(due, zone)}.",
                        "/Student/OnlineAssignment",
                        attemptId);
                    TempData["SuccessMessage"] = $"{attempt.StudentName} was asked to redo it and has been notified.";
                }
                else
                {
                    await attemptRep.TeacherReject(attemptId, userId, remark.Trim());
                    TempData["SuccessMessage"] = "Sent back for marking again.";
                    return RedirectToAction("Grade", new { attemptId, from });
                }
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Could not reject: " + System.Text.RegularExpressions.Regex.Replace(ex.Message, @"\. Script: .*$", "");
                return RedirectToAction("Grade", new { attemptId, from });
            }
            return from != "review" && (await FindLinkedAssignment(exam!.ExamID)).Exam != null
                ? RedirectToAction("Results", new { id = exam.ExamID })
                : RedirectToAction("Review");
        }

        // ---------- Question editor endpoints (same contract as
        // Admin/ExamController, used by Views/Shared/Exam/_QuestionEditor).
        // Every call is scoped to an assignment in one of this user's batches;
        // an existing question's ExamID is always read from the database. ----------

        private class NewOptionDto
        {
            public string Text { get; set; } = "";
            public bool Correct { get; set; }
        }

        private async Task<bool> CanAuthor(string? examId)
        {
            if (!CanEdit()) return false;
            var (exam, _) = await FindAssignment(examId);
            return exam != null;
        }

        [HttpGet]
        public async Task<IActionResult> GetQuestion(string id)
        {
            CheckView();
            var q = await examRep.GetQuestion(id);
            if (q == null || (await FindLinkedAssignment(q.ExamID)).Exam == null) return NotFound();
            if (q.IsMCQ) q.Options = await examRep.GetOptions(q.QuestionID);
            return Json(q);
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveQuestion(
            ExamQuestion form, IFormFile? imageFile, IFormFile? audioFile, IFormFile? videoFile, string? OptionsJson = null)
        {
            CheckEdit();
            if (!string.IsNullOrEmpty(form.QuestionID))
            {
                var existing = await examRep.GetQuestion(form.QuestionID);
                if (existing == null) return Json(new { success = false, message = "Question not found." });
                form.ExamID = existing.ExamID;
            }
            if (!await CanAuthor(form.ExamID))
                return Json(new { success = false, message = "You can't edit this assignment." });

            try
            {
                if (!form.IsMCQ) form.QuestionType = "Written";

                var newImage = await uploader.SaveAsync(imageFile, UploadFolder);
                if (newImage != null) form.ImageURL = newImage;
                var newAudio = await uploader.SaveMediaAsync(audioFile, UploadFolder, AudioExtensions, AudioVideoMaxBytes);
                if (newAudio != null) form.AudioURL = newAudio;
                var newVideo = await uploader.SaveMediaAsync(videoFile, UploadFolder, VideoExtensions, AudioVideoMaxBytes);
                if (newVideo != null) form.VideoURL = newVideo;

                form.IsActive = string.IsNullOrEmpty(form.QuestionID) ? "A" : form.IsActive;
                var questionId = await examRep.AddEditQuestion(form);

                if (form.IsMCQ)
                {
                    foreach (var old in await examRep.GetOptions(questionId))
                        await examRep.DeleteOption(old.OptionID);

                    if (!string.IsNullOrWhiteSpace(OptionsJson))
                    {
                        var options = System.Text.Json.JsonSerializer.Deserialize<List<NewOptionDto>>(
                            OptionsJson, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();
                        var sort = 0;
                        foreach (var o in options.Where(o => !string.IsNullOrWhiteSpace(o.Text)))
                            await examRep.AddEditOption(new ExamQuestionOption { QuestionID = questionId, OptionTextLatex = o.Text, IsCorrect = o.Correct, SortOrder = sort++ });
                    }
                }
                return Json(new { success = true, message = "Question saved.", questionId });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Could not save question: " + ex.Message });
            }
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteQuestion(string id)
        {
            CheckDelete();
            var q = await examRep.GetQuestion(id);
            if (q == null || !await CanAuthor(q.ExamID))
                return Json(new { success = false, message = "You can't edit this assignment." });
            try
            {
                await examRep.DeleteQuestion(id);
                return Json(new { success = true, message = "Question removed." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Could not remove question: " + ex.Message });
            }
        }

        [HttpGet]
        public IActionResult WordTemplate()
        {
            CheckView();
            return File(WordQuestionTemplate.Build(),
                "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                "Proton-assignment-questions-template.docx");
        }

        [HttpPost, ValidateAntiForgeryToken, RequestSizeLimit(30 * 1024 * 1024)]
        public IActionResult ReadWord(IFormFile? file)
        {
            CheckEdit();
            if (file == null || file.Length == 0)
                return Json(new { success = false, message = "Choose a Word file first." });

            using var ms = new MemoryStream();
            file.CopyTo(ms);
            var bytes = ms.ToArray();
            if (bytes.Length < 4 || bytes[0] != 'P' || bytes[1] != 'K')
                return Json(new { success = false, message = "This is an old-format Word file (.doc). Open it in Word, choose File → Save As → Word Document (.docx), and upload that." });

            try
            {
                var result = WordQuestionImporter.Parse(new MemoryStream(bytes));
                return Json(new { success = true, result });
            }
            catch (Exception ex) when (ex is DocumentFormat.OpenXml.Packaging.OpenXmlPackageException or InvalidDataException or InvalidOperationException or System.IO.FileFormatException)
            {
                return Json(new { success = false, message = "Couldn't read this file as a Word document (" + ex.Message + "). Try opening it in Word and saving it again as .docx." });
            }
        }

        private class ImportQuestionDto
        {
            public string Text { get; set; } = "";
            public string QuestionType { get; set; } = "MCQ";
            public decimal Marks { get; set; } = 1;
            public List<NewOptionDto> Options { get; set; } = new();
        }

        // All-or-nothing, as in Admin/ExamController.ImportQuestions.
        [HttpPost, ValidateAntiForgeryToken, RequestSizeLimit(100 * 1024 * 1024)]
        public async Task<IActionResult> ImportQuestions(string ExamID, string QuestionsJson)
        {
            CheckEdit();
            if (!await CanAuthor(ExamID))
                return Json(new { success = false, message = "Save the assignment first, then import questions into it." });

            List<ImportQuestionDto> items;
            try
            {
                items = System.Text.Json.JsonSerializer.Deserialize<List<ImportQuestionDto>>(QuestionsJson ?? "",
                    new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();
            }
            catch (System.Text.Json.JsonException)
            {
                return Json(new { success = false, message = "The question list was not readable — reload the page and try again." });
            }
            if (items.Count == 0) return Json(new { success = false, message = "No questions selected to import." });

            var problems = new List<string>();
            for (var i = 0; i < items.Count; i++)
            {
                var q = items[i];
                var isMcq = q.QuestionType != "Written";
                q.Options = q.Options.Where(o => !string.IsNullOrWhiteSpace(o.Text)).ToList();
                if (string.IsNullOrWhiteSpace(q.Text)) problems.Add($"#{i + 1}: no question text");
                if (q.Marks <= 0) problems.Add($"#{i + 1}: marks must be more than 0");
                if (isMcq && q.Options.Count < 2) problems.Add($"#{i + 1}: needs at least 2 options");
                if (isMcq && q.Options.Count(o => o.Correct) != 1) problems.Add($"#{i + 1}: tick exactly one correct answer");
            }
            if (problems.Count > 0)
                return Json(new { success = false, message = "Fix these first — " + string.Join("; ", problems.Take(10)) + (problems.Count > 10 ? "…" : "") });

            var existing = await examRep.GetQuestions(ExamID);
            var sort = existing.Count == 0 ? 0 : existing.Max(q => q.SortOrder);
            var createdIds = new List<string>();
            var savedImages = new List<string>();
            try
            {
                for (var i = 0; i < items.Count; i++)
                {
                    var q = items[i];
                    var isMcq = q.QuestionType != "Written";
                    var image = await uploader.SaveAsync(Request.Form.Files.GetFile($"image_{i}"), UploadFolder);
                    if (image != null) savedImages.Add(image);

                    var id = await examRep.AddEditQuestion(new ExamQuestion
                    {
                        ExamID = ExamID,
                        QuestionType = isMcq ? "MCQ" : "Written",
                        QuestionTextLatex = q.Text.Trim(),
                        ImageURL = image ?? "",
                        Marks = q.Marks,
                        SortOrder = ++sort,
                        IsActive = "A"
                    });
                    createdIds.Add(id);

                    if (isMcq)
                    {
                        var o = 0;
                        foreach (var opt in q.Options)
                            await examRep.AddEditOption(new ExamQuestionOption { QuestionID = id, OptionTextLatex = opt.Text.Trim(), IsCorrect = opt.Correct, SortOrder = o++ });
                    }
                }
                return Json(new { success = true, message = $"{items.Count} question{(items.Count == 1 ? "" : "s")} imported." });
            }
            catch (Exception ex)
            {
                foreach (var id in createdIds)
                {
                    try { await examRep.DeleteQuestion(id); } catch { /* best effort */ }
                }
                foreach (var url in savedImages) uploader.Delete(url);
                return Json(new { success = false, message = "Import stopped and was undone — nothing was added. Reason: " + ex.Message });
            }
        }
    }
}
