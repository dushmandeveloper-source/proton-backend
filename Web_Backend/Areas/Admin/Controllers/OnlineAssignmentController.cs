using Microsoft.AspNetCore.Mvc;
using Web_Backend.Areas.Admin.Data;
using Web_Backend.Areas.Admin.Models;
using Web_Backend.Classes;

namespace Web_Backend.Areas.Admin.Controllers
{
    // Admin side of online assignments (0117): every active batch, gated by
    // the same PermissionCode.Exams as the exam editor/grading.
    [Area("Admin")]
    public class OnlineAssignmentController : OnlineAssignmentStaffController
    {
        private readonly CourseScope courseScope;

        public OnlineAssignmentController(IExamData examRep, IExamAttemptData attemptRep, ICourseScheduleData scheduleRep, IImageUploader uploader, IExamScheduleData examScheduleRep, IBatchModuleData moduleRep, CourseScope courseScope)
            : base(examRep, attemptRep, scheduleRep, uploader, examScheduleRep, moduleRep) { this.courseScope = courseScope; }

        protected override string GradeController => "ExamGrading";
        protected override bool IsAdmin => true;

        protected override void CheckView() => Auth.CheckPermission(PermissionCode.Exams, 'V');
        protected override void CheckEdit() => Auth.CheckPermission(PermissionCode.Exams, 'E');
        protected override void CheckDelete() => Auth.CheckPermission(PermissionCode.Exams, 'D');
        protected override bool CanEdit() => Auth.HasPermission(PermissionCode.Exams, 'E');

        // Course-restricted staff see only their assigned batches/courses (0136).
        protected override async Task<List<CourseSchedule>> GetBatches()
        {
            var batches = await scheduleRep.GetList(new CourseScheduleSearchView { IsActive = "A" });
            var scope = await courseScope.ResolveAsync();
            return scope.Restricted ? batches.Where(b => scope.AllowsBatch(b.ScheduleID, b.CourseID)).ToList() : batches;
        }
    }
}
