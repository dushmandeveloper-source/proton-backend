using DBAccess;
using Microsoft.Extensions.Caching.Memory;
using Web_Backend.Areas.Admin.Models;
using Web_Backend.Classes;

namespace Web_Backend.Areas.Admin.Data
{
    public interface IStudentApplicationData
    {
        Task<ApplicationState<ExamApplicationForm>> LoadExam(Student student);
        Task<ApplicationState<UniversityApplicationForm>> LoadUniversity(Student student);
        Task<string> SaveExam(string studentId, ExamApplicationForm form, bool submit);
        Task<string> SaveUniversity(string studentId, UniversityApplicationForm form, bool submit);
        Task<bool> Unlock(string studentId, string appType, string adminUserId);
        Task<UniversityApplicationOptions> GetOptions();
    }

    // edu.StudentApplication (Database/migrations/0134). Shared by the
    // Student portal, the student-app API and the Admin student page, so
    // prefill/lock rules live in one place.
    public class StudentApplicationData : IStudentApplicationData
    {
        private const string OptionsCacheKey = "studentapp:univ-options";
        private readonly IDBAccess db;
        private readonly IMemoryCache cache;

        public StudentApplicationData(IDBAccess db, IMemoryCache cache)
        {
            this.db = db;
            this.cache = cache;
        }

        private Task<StudentApplicationRecord?> Get(string studentId, string appType) =>
            db.Get<StudentApplicationRecord, object>("edu.StudentApplication_Get",
                new { APIKey = AppData.GetAPIKey(), StudentID = studentId, AppType = appType });

        private static ApplicationState<T> ToState<T>(StudentApplicationRecord? rec) where T : new() =>
            rec == null
                ? new ApplicationState<T>()
                : new ApplicationState<T>
                {
                    Form = ApplicationJson.Read<T>(rec.DataJSON),
                    Status = rec.Status,
                    SubmittedDate = rec.SubmittedDate,
                    UpdatedDate = rec.UpdatedDate ?? rec.CreatedDate
                };

        public async Task<ApplicationState<ExamApplicationForm>> LoadExam(Student student)
        {
            var st = ToState<ExamApplicationForm>(await Get(student.StudentID, ApplicationTypes.Exam));
            ApplicationPrefill.Exam(st, student);
            return st;
        }

        public async Task<ApplicationState<UniversityApplicationForm>> LoadUniversity(Student student)
        {
            var st = ToState<UniversityApplicationForm>(await Get(student.StudentID, ApplicationTypes.University));
            if (!st.IsLocked)
            {
                var examRec = await Get(student.StudentID, ApplicationTypes.Exam);
                var exam = examRec == null ? null : ApplicationJson.Read<ExamApplicationForm>(examRec.DataJSON);
                ApplicationPrefill.University(st, student, exam);
            }
            return st;
        }

        private Task<string> Save(string studentId, string appType, string json, bool submit) =>
            db.Execute("edu.StudentApplication_Save", new
            {
                APIKey = AppData.GetAPIKey(),
                StudentID = studentId,
                AppType = appType,
                DataJSON = json,
                Submit = submit
            });

        public Task<string> SaveExam(string studentId, ExamApplicationForm form, bool submit) =>
            Save(studentId, ApplicationTypes.Exam, ApplicationJson.Write(Clean(form)), submit);

        public async Task<string> SaveUniversity(string studentId, UniversityApplicationForm form, bool submit)
        {
            // Resolve names from the real option list -- never trust posted names.
            var opts = await GetOptions();
            var prog = opts.Programs.FirstOrDefault(p => p.ProgramID == form.ProgramID);
            form.ProgramName = prog?.ProgramName ?? "";
            if (prog == null) form.ProgramID = "";
            else form.ProgramType = prog.ProgramType;
            var uni = opts.Universities.FirstOrDefault(u => u.Key == form.UniversityID);
            form.UniversityName = uni.Value ?? "";
            if (uni.Key == null) form.UniversityID = "";
            return await Save(studentId, ApplicationTypes.University, ApplicationJson.Write(Clean(form)), submit);
        }

        public async Task<bool> Unlock(string studentId, string appType, string adminUserId)
        {
            var r = await db.Execute("edu.StudentApplication_Unlock", new
            {
                APIKey = AppData.GetAPIKey(),
                StudentID = studentId,
                AppType = appType,
                LogUserID = adminUserId
            });
            return r != "0";
        }

        public async Task<UniversityApplicationOptions> GetOptions()
        {
            if (cache.TryGetValue(OptionsCacheKey, out UniversityApplicationOptions? cached) && cached != null)
                return cached;
            var opts = new UniversityApplicationOptions
            {
                Programs = await db.GetList<ProgramOption, object>("edu.UniversityProgram_ListAll", new { APIKey = AppData.GetAPIKey() }),
                Intakes = await db.GetList<IntakeOption, object>("edu.UniversityIntake_ListAll", new { APIKey = AppData.GetAPIKey() })
            };
            cache.Set(OptionsCacheKey, opts, TimeSpan.FromMinutes(5));
            return opts;
        }

        // Trim every string and cap length so a hostile client can't store megabytes.
        private static T Clean<T>(T form)
        {
            foreach (var p in typeof(T).GetProperties().Where(p => p.PropertyType == typeof(string) && p.CanWrite))
            {
                var v = ((string?)p.GetValue(form) ?? "").Trim();
                p.SetValue(form, v.Length > 1000 ? v[..1000] : v);
            }
            return form;
        }
    }
}
