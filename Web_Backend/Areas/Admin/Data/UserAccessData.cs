using DBAccess;
using Web_Backend.Areas.Admin.Models;
using Web_Backend.Classes;

namespace Web_Backend.Areas.Admin.Data
{
    public interface IUserAccessData
    {
        Task<UserAccessProfile> Get(string userId);
        Task SetRestrict(string userId, bool restrict);
        Task SetCourses(string userId, IEnumerable<string> courseIds);
        Task SetBatches(string userId, IEnumerable<string> scheduleIds);
        Task<List<AppUser>> ListStaffForBatch(string scheduleId);
        Task SetBatchUsers(string scheduleId, IEnumerable<string> userIds);
    }

    // usr.UserAccess* (migration 0136). The multi-result UserAccess_Get is
    // read with a Dapper multi-mapper, so this repo holds a direct
    // IDBAccess.Connection the way the rest of the app does via sprocs.
    public class UserAccessData : IUserAccessData
    {
        private readonly IDBAccess db;
        public UserAccessData(IDBAccess db) { this.db = db; }

        public async Task<UserAccessProfile> Get(string userId)
        {
            var key = AppData.GetAPIKey();
            var flag = await db.Get<UserAccessProfile, object>("usr.UserAccess_Get", new { APIKey = key, UserID = userId });
            var courses = await db.GetList<string, object>("usr.UserCourseAccess_List", new { APIKey = key, UserID = userId });
            var batches = await db.GetList<string, object>("usr.UserBatchAccess_List", new { APIKey = key, UserID = userId });
            return new UserAccessProfile
            {
                UserID = userId,
                RestrictToCourses = flag?.RestrictToCourses ?? false,
                CourseIds = courses,
                ScheduleIds = batches
            };
        }

        public Task SetRestrict(string userId, bool restrict) =>
            db.Execute("usr.UserAccess_SetRestrict", new { APIKey = AppData.GetAPIKey(), UserID = userId, Restrict = restrict });

        public Task SetCourses(string userId, IEnumerable<string> courseIds) =>
            db.Execute("usr.UserCourseAccess_Set", new { APIKey = AppData.GetAPIKey(), UserID = userId, CourseIDs = string.Join(",", courseIds ?? Enumerable.Empty<string>()) });

        public Task SetBatches(string userId, IEnumerable<string> scheduleIds) =>
            db.Execute("usr.UserBatchAccess_Set", new { APIKey = AppData.GetAPIKey(), UserID = userId, ScheduleIDs = string.Join(",", scheduleIds ?? Enumerable.Empty<string>()) });

        public Task<List<AppUser>> ListStaffForBatch(string scheduleId) =>
            db.GetList<AppUser, object>("usr.UserBatchAccess_ListForBatch", new { APIKey = AppData.GetAPIKey(), ScheduleID = scheduleId });

        public Task SetBatchUsers(string scheduleId, IEnumerable<string> userIds) =>
            db.Execute("usr.UserBatchAccess_SetForBatch", new { APIKey = AppData.GetAPIKey(), ScheduleID = scheduleId, UserIDs = string.Join(",", userIds ?? Enumerable.Empty<string>()) });
    }
}
