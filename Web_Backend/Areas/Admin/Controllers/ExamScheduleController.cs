using Microsoft.AspNetCore.Mvc;
using System.Text.Json;
using Web_Backend.Areas.Admin.Data;
using Web_Backend.Areas.Admin.Models;
using Web_Backend.Classes;

namespace Web_Backend.Areas.Admin.Controllers
{
    // Dated/timed sittings for an exam. Mirrors CourseScheduleController,
    // scoped to edu.Exam instead of edu.Course; no calendar-notes concept
    // (out of scope for this phase — see 0028_exam_schedule.sql's header).
    [Area("Admin")]
    public class ExamScheduleController : Controller
    {
        private readonly IExamScheduleData rep;
        private readonly IExamData examRep;
        private readonly IUserData userRep;
        private readonly IHolidayEventData holidayRep;
        private readonly ICourseScheduleData courseScheduleRep;
        private readonly IAudienceData audienceRep;
        private readonly CourseScope courseScope;

        public ExamScheduleController(IExamScheduleData rep, IExamData examRep, IUserData userRep, IHolidayEventData holidayRep, ICourseScheduleData courseScheduleRep, IAudienceData audienceRep, CourseScope courseScope)
        {
            this.courseScope = courseScope;
            this.audienceRep = audienceRep;
            this.rep = rep;
            this.examRep = examRep;
            this.userRep = userRep;
            this.holidayRep = holidayRep;
            this.courseScheduleRep = courseScheduleRep;
        }

        // Deny a restricted user acting on an exam sitting outside their courses (0136).
        private async Task EnsureExamAllowedAsync(string examId)
        {
            var scope = await courseScope.ResolveAsync();
            if (!scope.Restricted) return;
            var exam = (await examRep.GetList(new ExamSearchView())).FirstOrDefault(e => e.ExamID == examId);
            if (exam == null || !scope.AllowsCourse(exam.CourseID))
                throw new PermissionDeniedException("This exam sitting is outside your assigned courses.");
        }

        public async Task<IActionResult> Index(string KeyW = "", string ExamID = "", bool showInactive = false)
        {
            Auth.CheckPermission(PermissionCode.Exams, 'V');
            ViewBag.CurrentUser = Auth.GetUser();
            ViewBag.KeyW = KeyW;
            ViewBag.ExamID = ExamID;
            ViewBag.ShowInactive = showInactive;
            // Exam id -> allowed, for course-restricted staff (0136).
            var scope = await courseScope.ResolveAsync();
            var allExams = await examRep.GetList(new ExamSearchView());
            var allowedExamIds = scope.Restricted
                ? allExams.Where(e => scope.AllowsCourse(e.CourseID)).Select(e => e.ExamID).ToHashSet()
                : null;

            ViewBag.Exams = (await examRep.GetList(new ExamSearchView { IsActive = "A" }))
                .Where(x => !x.IsAssignment && (allowedExamIds == null || allowedExamIds.Contains(x.ExamID))).ToList();
            ViewBag.Instructors = await userRep.GetInstructors();
            // Batches (edu.CourseSchedule rows) an exam sitting can optionally
            // be linked to — e.g. a CSCA exam tied to a specific course intake.
            ViewBag.Batches = await courseScheduleRep.GetList(new CourseScheduleSearchView { IsActive = "A" });
            // 0131: "Who sits this exam" picker -- any batch of any course, or picked students.
            ViewBag.Audience = new AudiencePickerModel
            {
                FieldName = "AudienceJSON",
                Noun = "exam",
                Batches = (List<CourseSchedule>)ViewBag.Batches,
                Students = await audienceRep.Students()
            };

            // Calendar tab needs the full unfiltered-by-date set (it does its
            // own month navigation client-side), so KeyW/ExamID/showInactive
            // only affect the List tab's table — same list powers both.
            var list = await rep.GetList(new ExamScheduleSearchView
            {
                KeyW = KeyW,
                ExamID = ExamID,
                IsActive = showInactive ? "" : "A"
            });
            // Course-restricted staff see only sittings of their courses' exams (0136).
            if (allowedExamIds != null) list = list.Where(s => allowedExamIds.Contains(s.ExamID)).ToList();
            foreach (var s in list)
                s.SelectedStudents = await rep.ListStudents(s.ScheduleID);

            // Same "load everything once, navigate client-side" approach as
            // the schedule list above — a wide static window (today ± 2
            // years) comfortably covers anything the calendar's month/week/
            // day navigation could scroll to without needing a server round
            // trip per view change.
            var today = DateTime.Today;

            // Holidays/events are global (no ScheduleID) and shown as a
            // yellow marker on the same calendar — loaded over the same
            // date window as CourseScheduleController.
            var holidays = await holidayRep.GetByDateRange(today.AddYears(-2), today.AddYears(2));
            ViewBag.Holidays = holidays;

            return View(list);
        }

        // Students registered in a batch, for the "Who sits this exam" picker.
        [HttpGet]
        public async Task<IActionResult> BatchStudents(string courseScheduleId)
        {
            Auth.CheckPermission(PermissionCode.Exams, 'V');
            if (string.IsNullOrEmpty(courseScheduleId)) return Json(Array.Empty<object>());
            await courseScope.EnsureBatchIdAsync(courseScheduleId);
            var list = await rep.BatchStudents(courseScheduleId);
            return Json(list.Select(s => new { id = s.StudentID, name = s.FullName, email = s.Email }));
        }

        public async Task<IActionResult> Details(string id)
        {
            Auth.CheckPermission(PermissionCode.Exams, 'V');
            var schedule = await rep.Get(id);
            if (schedule == null) return NotFound();
            await EnsureExamAllowedAsync(schedule.ExamID);
            schedule.SelectedStudents = await rep.ListStudents(id);

            return View(schedule);
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Save(ExamSchedule form, string SegmentJSON = "[]", string InstructorUserIDsJSON = "[]", string AudienceJSON = "")
        {
            var isNew = string.IsNullOrEmpty(form.ScheduleID);
            Auth.CheckPermission(PermissionCode.Exams, isNew ? 'A' : 'E');
            if (!string.IsNullOrWhiteSpace(form.ExamID)) await EnsureExamAllowedAsync(form.ExamID);
            // Also the stored schedule's exam: otherwise an out-of-scope schedule
            // could be taken over by posting one of your own exam ids.
            if (!isNew) { var stored = await rep.Get(form.ScheduleID); if (stored != null) await EnsureExamAllowedAsync(stored.ExamID); }

            if (string.IsNullOrWhiteSpace(form.ExamID))
            {
                TempData["ErrorMessage"] = "Exam is required.";
                return RedirectToAction("Index");
            }

            try
            {
                form.Segments = JsonSerializer.Deserialize<List<ExamScheduleSegment>>(SegmentJSON, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new List<ExamScheduleSegment>();
                if (form.Segments.Count == 0)
                {
                    TempData["ErrorMessage"] = "At least one period (date range, days, time) is required.";
                    return RedirectToAction("Index");
                }
                form.Instructors = await ResolveInstructors(InstructorUserIDsJSON);
                form.IsActive = isNew ? "A" : form.IsActive;

                // 0131: who sits it -- batches (optionally only ticked students)
                // or picked students with no batch. Checked again here.
                var batches = await courseScheduleRep.GetList(new CourseScheduleSearchView { IsActive = "A" });
                var (pickedBatches, picked, audienceError) = AudienceRules.Clean(AudienceSelection.Parse(AudienceJSON), batches, await audienceRep.Students(), null, false);
                if (audienceError != null)
                {
                    TempData["ErrorMessage"] = audienceError;
                    return RedirectToAction("Index");
                }
                form.CourseScheduleID = pickedBatches.FirstOrDefault()?.Id ?? "";

                // Timing before the edit, to notify students only when it changed.
                var before = isNew ? null : StudentNotices.Timing((await rep.Get(form.ScheduleID))?.Segments);
                var savedId = await rep.AddEdit(form);
                if (string.IsNullOrEmpty(savedId)) savedId = form.ScheduleID;

                if (!string.IsNullOrEmpty(savedId))
                {
                    await audienceRep.SetExamScheduleBatches(savedId, pickedBatches.Select(b => b.Id));
                    await rep.SetStudents(savedId, picked);
                }
                if (!string.IsNullOrEmpty(savedId) && (isNew || before != StudentNotices.Timing(form.Segments)))
                {
                    form.ScheduleID = savedId;
                    await HttpContext.RequestServices.GetRequiredService<StudentNotices>().ExamScheduled(form, isNew, picked, pickedBatches.Select(b => b.Id).ToList());
                }
                TempData["SuccessMessage"] = isNew ? "Schedule created." : "Schedule saved.";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Could not save: " + ex.Message;
            }
            return RedirectToAction("Index");
        }

        // Quick single-period meeting-link edit from the calendar's day
        // popup — narrower than the full Save form.
        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> SetSegmentMeetingLink(string segmentId, string meetingLink)
        {
            Auth.CheckPermission(PermissionCode.Exams, 'E');
            if ((await courseScope.ResolveAsync()).Restricted)
            {
                var owner = (await rep.GetList(new ExamScheduleSearchView()))
                    .FirstOrDefault(x => x.Segments.Any(g => string.Equals(g.SegmentID, segmentId, StringComparison.OrdinalIgnoreCase)));
                if (owner == null) throw new PermissionDeniedException("This period is outside your assigned courses.");
                await EnsureExamAllowedAsync(owner.ExamID);
            }
            try
            {
                await rep.SetSegmentMeetingLink(segmentId, meetingLink ?? "");
                return Json(new { success = true, meetingLink });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, error = ex.Message });
            }
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Deactivate(string id)
        {
            Auth.CheckPermission(PermissionCode.Exams, 'D');
            { var _sch = await rep.Get(id); if (_sch != null) await EnsureExamAllowedAsync(_sch.ExamID); }
            try
            {
                await rep.Deactivate(id);
                TempData["SuccessMessage"] = "Schedule deactivated.";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Could not deactivate: " + ex.Message;
            }
            return RedirectToAction("Index");
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> DeletePermanently(string id)
        {
            Auth.CheckPermission(PermissionCode.Exams, 'D');
            { var _sch = await rep.Get(id); if (_sch != null) await EnsureExamAllowedAsync(_sch.ExamID); }
            try
            {
                await rep.DeletePermanently(id);
                TempData["SuccessMessage"] = "Schedule permanently deleted.";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Could not permanently delete: " + ex.Message;
            }
            return RedirectToAction("Index");
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Activate(string id)
        {
            Auth.CheckPermission(PermissionCode.Exams, 'E');
            { var _sch = await rep.Get(id); if (_sch != null) await EnsureExamAllowedAsync(_sch.ExamID); }
            try
            {
                var schedule = await rep.Get(id);
                if (schedule == null)
                {
                    TempData["ErrorMessage"] = "Schedule not found.";
                    return RedirectToAction("Index");
                }
                schedule.IsActive = "A";
                await rep.AddEdit(schedule);
                TempData["SuccessMessage"] = "Schedule activated.";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Could not activate: " + ex.Message;
            }
            return RedirectToAction("Index", new { showInactive = true });
        }

        // The instructor picker posts back bare UserID strings (the widget
        // already has FullName client-side for rendering pills, so there's
        // no need to round-trip it); look FullName up here so
        // ExamSchedule.Instructors is fully populated for InstructorsLabel
        // etc. even before the next page load re-fetches from the DB. Copied
        // verbatim from CourseScheduleController — it's course-agnostic.
        private async Task<List<ScheduleInstructor>> ResolveInstructors(string instructorUserIDsJSON)
        {
            var ids = JsonSerializer.Deserialize<List<string>>(instructorUserIDsJSON, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new List<string>();
            if (ids.Count == 0) return new List<ScheduleInstructor>();

            var instructors = await userRep.GetInstructors();
            return ids
                .Select(id => instructors.FirstOrDefault(u => u.UserID == id))
                .Where(u => u != null)
                .Select(u => new ScheduleInstructor { UserID = u!.UserID, FullName = u.FullName })
                .ToList();
        }
    }
}
