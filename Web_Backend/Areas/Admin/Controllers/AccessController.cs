using Microsoft.AspNetCore.Mvc;
using Web_Backend.Areas.Admin.Data;
using Web_Backend.Areas.Admin.Models;
using Web_Backend.Classes;

namespace Web_Backend.Areas.Admin.Controllers
{
    // "Course & Batch Access" (0136) — Master Admin only. Assign one or more
    // staff users to a batch; a user assigned here can see that batch (and
    // its course's information) even if it isn't in their course list. The
    // per-user course restriction itself is set on the User edit page.
    [Area("Admin")]
    public class AccessController : Controller
    {
        private readonly IUserAccessData accessRep;
        private readonly ICourseScheduleData scheduleRep;
        private readonly IUserData userRep;
        private readonly IUserTypeData userTypeRep;

        public AccessController(IUserAccessData accessRep, ICourseScheduleData scheduleRep, IUserData userRep, IUserTypeData userTypeRep)
        {
            this.accessRep = accessRep;
            this.scheduleRep = scheduleRep;
            this.userRep = userRep;
            this.userTypeRep = userTypeRep;
        }

        [HttpGet]
        public async Task<IActionResult> Index(string? scheduleId = null)
        {
            Auth.CheckUserRole(Auth.MasterAdminRoleId);
            ViewBag.CurrentUser = Auth.GetUser();

            var batches = await scheduleRep.GetList(new CourseScheduleSearchView { IsActive = "A" });
            var model = new BatchAccessViewModel
            {
                Batches = batches,
                SelectedScheduleId = scheduleId ?? batches.FirstOrDefault()?.ScheduleID ?? ""
            };

            if (!string.IsNullOrEmpty(model.SelectedScheduleId))
            {
                // Assignable staff = non-student, non-instructor admin users
                // (students/instructors are scoped their own way).
                var roles = await userTypeRep.GetList(isActive: "A");
                var excluded = roles.Where(r => r.UserTypeName.Equals("Student", StringComparison.OrdinalIgnoreCase)
                                             || r.UserTypeName.Equals("Instructor", StringComparison.OrdinalIgnoreCase))
                                    .Select(r => r.UserTypeID).ToHashSet();
                var users = await userRep.GetList(new AppUserSearchView());
                model.Staff = users.Where(u => !excluded.Contains(u.UserTypeID) && u.IsActive == "A")
                                   .OrderBy(u => u.FullName).ToList();
                model.AssignedUserIds = (await accessRep.ListStaffForBatch(model.SelectedScheduleId)).Select(u => u.UserID).ToHashSet();
            }

            return View(model);
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Save(string scheduleId, List<string>? userIds)
        {
            Auth.CheckUserRole(Auth.MasterAdminRoleId);
            if (string.IsNullOrEmpty(scheduleId))
            {
                TempData["ErrorMessage"] = "Pick a batch first.";
                return RedirectToAction("Index");
            }
            try
            {
                await accessRep.SetBatchUsers(scheduleId, (userIds ?? new()).Distinct());
                TempData["SuccessMessage"] = "Batch access updated.";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Could not save: " + ex.Message;
            }
            return RedirectToAction("Index", new { scheduleId });
        }
    }

    public class BatchAccessViewModel
    {
        public List<CourseSchedule> Batches { get; set; } = new();
        public string SelectedScheduleId { get; set; } = "";
        public List<AppUser> Staff { get; set; } = new();
        public HashSet<string> AssignedUserIds { get; set; } = new();
    }
}
