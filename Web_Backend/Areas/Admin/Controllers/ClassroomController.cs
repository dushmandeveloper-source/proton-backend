using Microsoft.AspNetCore.Mvc;
using Web_Backend.Areas.Admin.Data;
using Web_Backend.Areas.Admin.Models;
using Web_Backend.Classes;

namespace Web_Backend.Areas.Admin.Controllers
{
    // Admin Classroom -- every active batch, gated by the same
    // PermissionCode.LectureNotes as the older Homework / Lecture Notes page.
    [Area("Admin")]
    public class ClassroomController : ClassroomStaffController
    {
        private readonly CourseScope courseScope;

        public ClassroomController(ICourseScheduleData scheduleRep, IBatchModuleData moduleRep, ILectureMaterialData materialRep, IImageUploader uploader, CourseScope courseScope)
            : base(scheduleRep, moduleRep, materialRep, uploader) { this.courseScope = courseScope; }

        protected override string Role => "Admin";
        protected override string SubmissionsController => "LectureNote";

        protected override void CheckView() => Auth.CheckPermission(PermissionCode.LectureNotes, 'V');
        protected override void CheckEdit() => Auth.CheckPermission(PermissionCode.LectureNotes, 'A');
        protected override void CheckDelete() => Auth.CheckPermission(PermissionCode.LectureNotes, 'D');
        protected override bool CanEdit() => Auth.HasPermission(PermissionCode.LectureNotes, 'A');

        // Course-restricted staff see only their assigned batches/courses (0136).
        protected override async Task<List<CourseSchedule>> GetBatches()
        {
            var batches = await scheduleRep.GetList(new CourseScheduleSearchView { IsActive = "A" });
            var scope = await courseScope.ResolveAsync();
            return scope.Restricted ? batches.Where(b => scope.AllowsBatch(b.ScheduleID, b.CourseID)).ToList() : batches;
        }

        protected override bool CanDeleteItem(LectureMaterial item) => Auth.HasPermission(PermissionCode.LectureNotes, 'D');
    }
}
