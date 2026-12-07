using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Web_Backend.Areas.Admin.Data;
using Web_Backend.Areas.Admin.Models;
using Web_Backend.Classes;

namespace Web_Backend.Areas.StudentPortal.Controllers
{
    // Placement Exam Application + University Application (edu.StudentApplication,
    // Database/migrations/0134). Prefilled from the profile (and the exam form
    // for the university form); every field stays editable until submitted,
    // then locked until an admin unlocks it.
    [Area("Student")]
    public class ApplicationController : Controller
    {
        private readonly IStudentData studentRep;
        private readonly IStudentApplicationData appRep;

        public ApplicationController(IStudentData studentRep, IStudentApplicationData appRep)
        {
            this.studentRep = studentRep;
            this.appRep = appRep;
        }

        [HttpGet]
        public async Task<IActionResult> Index(string? type)
        {
            Auth.CheckUser();
            var student = await studentRep.GetByUserID(Auth.GetUserId());
            if (student == null) return RedirectToAction("Index", "Dashboard");
            ViewBag.CurrentUser = Auth.GetUser();
            return View(await BuildModel(student, ApplicationTypes.Normalize(type)));
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveExam(ExamApplicationForm form, string? submit)
        {
            Auth.CheckUser();
            var student = await studentRep.GetByUserID(Auth.GetUserId());
            if (student == null) return RedirectToAction("Index", "Dashboard");

            var isSubmit = submit == "1";
            var errors = isSubmit ? form.Validate() : new List<string>();
            if (errors.Count == 0)
            {
                try
                {
                    await appRep.SaveExam(student.StudentID, form, isSubmit);
                    TempData["SuccessMessage"] = isSubmit ? "Your exam application has been submitted." : "Draft saved.";
                    return RedirectToAction("Index", new { type = "exam" });
                }
                catch (SqlException ex) { errors.Add(CleanError(ex)); }
            }

            ViewBag.CurrentUser = Auth.GetUser();
            var model = await BuildModel(student, ApplicationTypes.Exam);
            model.Exam.Form = form;
            model.Errors = errors;
            return View("Index", model);
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveUniversity(UniversityApplicationForm form, string? submit)
        {
            Auth.CheckUser();
            var student = await studentRep.GetByUserID(Auth.GetUserId());
            if (student == null) return RedirectToAction("Index", "Dashboard");

            var isSubmit = submit == "1";
            var errors = isSubmit ? form.Validate() : new List<string>();
            if (errors.Count == 0)
            {
                try
                {
                    await appRep.SaveUniversity(student.StudentID, form, isSubmit);
                    TempData["SuccessMessage"] = isSubmit ? "Your university application has been submitted." : "Draft saved.";
                    if (isSubmit)
                        await HttpContext.RequestServices.GetRequiredService<NotificationService>().NotifyStaff(PermissionCode.Students,
                            "ApplicationSubmitted", "University application submitted",
                            $"{student.FullName} submitted a university application.",
                            $"/Admin/Student/Details/{Uri.EscapeDataString(student.StudentID)}#applications", student.StudentID);
                    return RedirectToAction("Index", new { type = "university" });
                }
                catch (SqlException ex) { errors.Add(CleanError(ex)); }
            }

            ViewBag.CurrentUser = Auth.GetUser();
            var model = await BuildModel(student, ApplicationTypes.University);
            model.University.Form = form;
            model.Errors = errors;
            return View("Index", model);
        }

        private async Task<StudentApplicationsViewModel> BuildModel(Student student, string active) => new()
        {
            Student = student,
            Exam = await appRep.LoadExam(student),
            University = await appRep.LoadUniversity(student),
            Options = await appRep.GetOptions(),
            Active = active
        };

        // "xyz. Script: edu.StudentApplication_Save" -> "xyz."
        internal static string CleanError(SqlException ex)
        {
            var m = ex.Message;
            var i = m.IndexOf(". Script:", StringComparison.Ordinal);
            return i > 0 ? m[..(i + 1)] : "Could not save the application. Please try again.";
        }
    }
}
