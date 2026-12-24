using Web_Backend.Areas.Admin.Data;
using Web_Backend.Areas.Admin.Models;

namespace Web_Backend.Classes
{
    // The set of courses/batches the current admin user is allowed to see.
    //   Restricted == false  -> no limit (Master Admin, or a user whose
    //                           RestrictToCourses flag is off): see everything
    //                           their module permissions already allow.
    //   Restricted == true   -> only CourseIds / ScheduleIds.
    // Resolved once per request and cached on HttpContext.Items, so the extra
    // DB read happens at most once even when several lists are filtered.
    public class CourseScope
    {
        private const string CacheKey = "ProtonCourseScope";
        private readonly IUserAccessData accessRep;
        private readonly IHttpContextAccessor http;

        public CourseScope(IUserAccessData accessRep, IHttpContextAccessor http)
        {
            this.accessRep = accessRep;
            this.http = http;
        }

        public bool Restricted { get; private set; }
        public HashSet<string> CourseIds { get; private set; } = new();
        public HashSet<string> ScheduleIds { get; private set; } = new();

        // Call at the top of a scoped action. Cheap on repeat (per-request cache).
        public async Task<CourseScope> ResolveAsync()
        {
            var ctx = http.HttpContext;
            if (ctx != null && ctx.Items.TryGetValue(CacheKey, out var cached) && cached is CourseScope c)
                return c;

            var user = Auth.GetUser();
            // Not logged in, or Master Admin: never restricted.
            if (user == null || user.Role == Auth.MasterAdminRoleId)
            {
                Restricted = false;
            }
            else
            {
                var profile = await accessRep.Get(user.Id);
                Restricted = profile.RestrictToCourses;
                CourseIds = new HashSet<string>(profile.CourseIds, StringComparer.OrdinalIgnoreCase);
                ScheduleIds = new HashSet<string>(profile.ScheduleIds, StringComparer.OrdinalIgnoreCase);
            }

            ctx?.Items.TryAdd(CacheKey, this);
            return this;
        }

        public bool AllowsCourse(string? courseId) =>
            !Restricted || (courseId != null && CourseIds.Contains(courseId));

        // A batch is allowed if its own id is granted, or its parent course is.
        public bool AllowsBatch(string? scheduleId, string? courseId) =>
            !Restricted || (scheduleId != null && ScheduleIds.Contains(scheduleId)) || AllowsCourse(courseId);

        // Filter a list by each row's course id. Unrestricted -> unchanged.
        public List<T> FilterByCourse<T>(IEnumerable<T> rows, Func<T, string?> courseOf) =>
            Restricted ? rows.Where(r => AllowsCourse(courseOf(r))).ToList() : rows.ToList();

        // Throws the standard permission-denied (redirects via the existing
        // filter) when a restricted user opens something outside their courses.
        public void EnsureCourse(string? courseId)
        {
            if (!AllowsCourse(courseId))
                throw new PermissionDeniedException("This item is outside your assigned courses.");
        }
    }
}
