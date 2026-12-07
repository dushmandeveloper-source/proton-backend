using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Web_Backend.Areas.Admin.Data;
using Web_Backend.Areas.Admin.Models;
using Web_Backend.Areas.StudentPortal.Controllers;
using Web_Backend.Classes;

namespace Web_Backend.Controllers.Api
{
    // Student app: Placement Exam + University Application. Same data, prefill
    // and lock rules as the portal (Student/ApplicationController).
    //   GET  applications/options              dropdown lists
    //   GET  applications/{exam|university}    form + status + prefill sources
    //   PUT  applications/{exam|university}    save draft (?submit=true to submit)
    public partial class StudentAppApiController
    {
        [HttpGet("applications/options")]
        public async Task<IActionResult> ApplicationOptionsList([FromServices] IStudentApplicationData apps)
        {
            if (await CurrentStudent() == null) return Unauthorized();
            var o = await apps.GetOptions();
            return Ok(new
            {
                districts = ApplicationOptions.Districts,
                streams = ApplicationOptions.Streams,
                subjects = ApplicationOptions.Subjects,
                attempts = ApplicationOptions.Attempts,
                genders = ApplicationOptions.Genders,
                passedOptions = new[] { "Yes", "No", "Results pending" },
                programTypes = ApplicationOptions.ProgramTypes,
                programs = o.Programs.Select(p => new { id = p.ProgramID, name = p.ProgramName, type = p.ProgramType, universityId = p.UniversityID, universityName = p.UniversityName }),
                intakes = o.Intakes.Select(i => new { universityId = i.UniversityID, name = i.IntakeName })
            });
        }

        [HttpGet("applications/{type}")]
        public async Task<IActionResult> GetApplication(string type, [FromServices] IStudentApplicationData apps)
        {
            var student = await CurrentStudent();
            if (student == null) return Unauthorized();
            return ApplicationTypes.Normalize(type) == ApplicationTypes.University
                ? Ok(Shape(await apps.LoadUniversity(student)))
                : Ok(Shape(await apps.LoadExam(student)));
        }

        [HttpPut("applications/exam")]
        public Task<IActionResult> SaveExamApplication([FromBody] ExamApplicationForm form, [FromQuery] bool submit, [FromServices] IStudentApplicationData apps) =>
            SaveApplication(submit, form.Validate, s => apps.SaveExam(s.StudentID, form, submit), s => apps.LoadExam(s).ContinueWith(t => Shape(t.Result)));

        [HttpPut("applications/university")]
        public Task<IActionResult> SaveUniversityApplication([FromBody] UniversityApplicationForm form, [FromQuery] bool submit, [FromServices] IStudentApplicationData apps, [FromServices] NotificationService notifier) =>
            SaveApplication(submit, form.Validate, async s =>
            {
                var r = await apps.SaveUniversity(s.StudentID, form, submit);
                if (submit)
                    await notifier.NotifyStaff(PermissionCode.Students, "ApplicationSubmitted", "University application submitted",
                        $"{s.FullName} submitted a university application.",
                        $"/Admin/Student/Details/{Uri.EscapeDataString(s.StudentID)}#applications", s.StudentID);
                return r;
            }, s => apps.LoadUniversity(s).ContinueWith(t => Shape(t.Result)));

        private async Task<IActionResult> SaveApplication(bool submit, Func<List<string>> validate,
            Func<Student, Task<string>> save, Func<Student, Task<object>> reload)
        {
            var student = await CurrentStudent();
            if (student == null) return Unauthorized();
            if (submit)
            {
                var errors = validate();
                if (errors.Count > 0) return BadRequest(new { message = errors[0], errors });
            }
            try
            {
                await save(student);
            }
            catch (SqlException ex)
            {
                return Conflict(new { message = ApplicationController.CleanError(ex) });
            }
            return Ok(new { message = submit ? "Application submitted." : "Draft saved.", application = await reload(student) });
        }

        private static object Shape<T>(ApplicationState<T> st) where T : new() => new
        {
            status = st.Status,          // New | Draft | Submitted | Unlocked
            locked = st.IsLocked,
            submittedAt = st.SubmittedDate,
            updatedAt = st.UpdatedDate,
            // field (camelCase, same as form keys) -> "profile" | "exam"
            sources = st.Sources.ToDictionary(kv => System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(kv.Key), kv => kv.Value),
            form = st.Form
        };
    }
}
