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
        private readonly ICourseRegistrationData registrationRep;
        private readonly ICourseScheduleData scheduleRep;
        private HashSet<string>? allowedStudentIds;

        public CourseScope(IUserAccessData accessRep, IHttpContextAccessor http,
            ICourseRegistrationData registrationRep, ICourseScheduleData scheduleRep)
        {
            this.accessRep = accessRep;
            this.http = http;
            this.registrationRep = registrationRep;
            this.scheduleRep = scheduleRep;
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

        public void EnsureBatch(string? scheduleId, string? courseId)
        {
            if (!AllowsBatch(scheduleId, courseId))
                throw new PermissionDeniedException("This batch is outside your assigned courses.");
        }

        // Loads the stored batch and checks it (and its course). Unknown id -> denied
        // for a restricted user, no-op otherwise (the action handles "not found").
        public async Task EnsureBatchIdAsync(string? scheduleId)
        {
            await ResolveAsync();
            if (!Restricted) return;
            var b = string.IsNullOrEmpty(scheduleId) ? null : await scheduleRep.Get(scheduleId);
            EnsureBatch(b?.ScheduleID, b?.CourseID);
        }

        // Students a restricted user may see: registered in an allowed course
        // or an allowed batch. null = unrestricted. Cached per request.
        public async Task<HashSet<string>?> AllowedStudentIdsAsync()
        {
            await ResolveAsync();
            if (!Restricted) return null;
            if (allowedStudentIds != null) return allowedStudentIds;
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var courses = new HashSet<string>(CourseIds, StringComparer.OrdinalIgnoreCase);
            var batchCourses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var sid in ScheduleIds)
            {
                var b = await scheduleRep.Get(sid);
                if (b != null && !courses.Contains(b.CourseID)) batchCourses.Add(b.CourseID);
            }
            foreach (var courseId in courses.Concat(batchCourses))
                foreach (var reg in await registrationRep.GetList(new CourseRegistrationSearchView { CourseID = courseId, IsActive = "" }))
                    if (AllowsBatch(reg.ScheduleID, reg.CourseID)) ids.Add(reg.StudentID);
            return allowedStudentIds = ids;
        }

        public async Task EnsureStudentAsync(string? studentId)
        {
            var allowed = await AllowedStudentIdsAsync();
            if (allowed != null && (studentId == null || !allowed.Contains(studentId)))
                throw new PermissionDeniedException("This student is outside your assigned courses.");
        }
    }
}
