namespace Web_Backend.Areas.Admin.Models
{
    // Per-user course scoping (usr.UserAccess / UserCourseAccess /
    // UserBatchAccess, migration 0136). RestrictToCourses off = the user
    // sees everything their module permissions allow; on = only the listed
    // courses (and batches).
    public class UserAccessProfile
    {
        public string UserID { get; set; } = "";
        public bool RestrictToCourses { get; set; }
        public List<string> CourseIds { get; set; } = new();
        public List<string> ScheduleIds { get; set; } = new();
    }
}
