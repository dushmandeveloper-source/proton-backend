using DBAccess;
using Web_Backend.Areas.Admin.Models;
using Web_Backend.Classes;

namespace Web_Backend.Areas.Admin.Data
{
    public class ExamData : IExamData
    {
        private readonly IDBAccess db;

        public ExamData(IDBAccess db)
        {
            this.db = db;
        }

        // ---------- Exam ----------
        public Task<List<Exam>> GetList(ExamSearchView search) =>
            db.GetList<Exam, object>("edu.Exam_List", new
            {
                APIKey = AppData.GetAPIKey(),
                search.KeyW,
                search.CourseID,
                search.IsActive
            });

        public Task<Exam?> Get(string id) =>
            db.Get<Exam, object>("edu.Exam_Get", new { APIKey = AppData.GetAPIKey(), ID = id });

        public Task<string> AddEdit(Exam e) =>
            db.Execute("edu.Exam_AddEdit", new
            {
                APIKey = AppData.GetAPIKey(),
                e.ExamID,
                e.ExamTitle,
                CourseID = string.IsNullOrEmpty(e.CourseID) ? null : e.CourseID,
                SubjectID = string.IsNullOrEmpty(e.SubjectID) ? null : e.SubjectID,
                e.Description,
                e.DurationMinutes,
                e.MaxAttempts,
                e.PassingMarks,
                e.PassingPercentage,
                e.IsActive
            });

        public Task Deactivate(string id) =>
            db.ExecuteNonQuery("edu.Exam_Deactivate", new { APIKey = AppData.GetAPIKey(), ID = id });

        public Task DeletePermanently(string id) =>
            db.ExecuteNonQuery("edu.Exam_DeletePermanently", new { APIKey = AppData.GetAPIKey(), ID = id });

        public Task SetAssignment(string examId, string scheduleId, DateTime openDate, DateTime dueDate, string createdByUserId, string? moduleId) =>
            db.ExecuteNonQuery("edu.Exam_SetAssignment", new
            {
                APIKey = AppData.GetAPIKey(),
                ExamID = examId,
                AssignmentScheduleID = scheduleId,
                OpenDate = openDate,
                DueDate = dueDate,
                CreatedByUserID = createdByUserId,
                ModuleID = string.IsNullOrEmpty(moduleId) ? null : moduleId
            });

        // 0118: empty list = the whole batch.
        public Task SetAssignmentStudents(string examId, IEnumerable<string> studentIds) =>
            db.ExecuteNonQuery("edu.ExamAssignmentStudent_Set", new
            {
                APIKey = AppData.GetAPIKey(),
                ExamID = examId,
                StudentIDsJSON = System.Text.Json.JsonSerializer.Serialize(studentIds.Distinct().ToList())
            });

        // 0122: marking lecturer ("" = any batch lecturer) + zone of Open/DueDate.
        public Task SetAssignmentExtra(string examId, string? markerUserId, string timeZone) =>
            db.ExecuteNonQuery("edu.Exam_SetAssignmentExtra", new
            {
                APIKey = AppData.GetAPIKey(),
                ExamID = examId,
                MarkerUserID = string.IsNullOrEmpty(markerUserId) ? null : markerUserId,
                TimeZone = ScheduleTime.Normalize(timeZone)
            });

        // 0123: marking lecturers/instructors; empty = any lecturer of the batch.
        public Task SetAssignmentMarkers(string examId, IEnumerable<string> userIds) =>
            db.ExecuteNonQuery("edu.ExamAssignmentMarker_Set", new
            {
                APIKey = AppData.GetAPIKey(),
                ExamID = examId,
                UserIDsJSON = System.Text.Json.JsonSerializer.Serialize(userIds.Distinct().ToList())
            });

        public Task<List<AssignmentMarker>> ListAssignmentMarkers(string? examId = null) =>
            db.GetList<AssignmentMarker, object>("edu.ExamAssignmentMarker_List", new { APIKey = AppData.GetAPIKey(), ExamID = examId });

        // 0124: a student's redo deadline after a reject.
        public Task SetAssignmentRedo(string examId, string studentId, DateTime dueDate, string remark, string userId) =>
            db.ExecuteNonQuery("edu.ExamAssignmentRedo_Set", new
            {
                APIKey = AppData.GetAPIKey(),
                ExamID = examId,
                StudentID = studentId,
                DueDate = dueDate,
                Remark = remark,
                CreatedByUserID = userId
            });

        public Task<List<AssignmentRedo>> ListAssignmentRedos(string? examId = null, string? studentId = null) =>
            db.GetList<AssignmentRedo, object>("edu.ExamAssignmentRedo_List", new { APIKey = AppData.GetAPIKey(), ExamID = examId, StudentID = studentId });

        public Task SetAssignmentDone(string attemptId) =>
            db.ExecuteNonQuery("edu.ExamAssignmentDone_Set", new { APIKey = AppData.GetAPIKey(), AttemptID = attemptId });

        public Task<List<AssignmentDone>> ListAssignmentDone(string? examId = null, string? studentId = null) =>
            db.GetList<AssignmentDone, object>("edu.ExamAssignmentDone_List", new { APIKey = AppData.GetAPIKey(), ExamID = examId, StudentID = studentId });

        public Task<List<Web_Backend.Classes.AudienceLink>> ListAssignmentLinks(string? examId = null) =>
            db.GetList<Web_Backend.Classes.AudienceLink, object>("edu.ExamAssignmentBatch_List", new { APIKey = AppData.GetAPIKey(), ExamID = examId });

        public Task<List<ExamScheduleStudentRow>> ListAssignmentStudents(string examId) =>
            db.GetList<ExamScheduleStudentRow, object>("edu.ExamAssignmentStudent_List", new { APIKey = AppData.GetAPIKey(), ExamID = examId });

        // ---------- Questions ----------
        public Task<List<ExamQuestion>> GetQuestions(string examId) =>
            db.GetList<ExamQuestion, object>("edu.ExamQuestion_List",
                new { APIKey = AppData.GetAPIKey(), ExamID = examId, IsActive = "A" });

        public Task<ExamQuestion?> GetQuestion(string id) =>
            db.Get<ExamQuestion, object>("edu.ExamQuestion_Get", new { APIKey = AppData.GetAPIKey(), ID = id });

        public Task<string> AddEditQuestion(ExamQuestion q) =>
            db.Execute("edu.ExamQuestion_AddEdit", new
            {
                APIKey = AppData.GetAPIKey(),
                q.QuestionID,
                q.ExamID,
                q.QuestionType,
                q.QuestionTextLatex,
                q.ImageURL,
                q.AudioURL,
                q.VideoURL,
                q.Marks,
                q.SortOrder,
                q.IsActive
            });

        public Task DeleteQuestion(string id) =>
            db.ExecuteNonQuery("edu.ExamQuestion_Delete", new { APIKey = AppData.GetAPIKey(), ID = id });

        // ---------- Options (MCQ only) ----------
        public Task<List<ExamQuestionOption>> GetOptions(string questionId) =>
            db.GetList<ExamQuestionOption, object>("edu.ExamQuestionOption_List",
                new { APIKey = AppData.GetAPIKey(), QuestionID = questionId });

        public Task<string> AddEditOption(ExamQuestionOption o) =>
            db.Execute("edu.ExamQuestionOption_AddEdit", new
            {
                APIKey = AppData.GetAPIKey(),
                o.OptionID,
                o.QuestionID,
                o.OptionTextLatex,
                o.IsCorrect,
                o.SortOrder
            });

        public Task DeleteOption(string id) =>
            db.ExecuteNonQuery("edu.ExamQuestionOption_Delete", new { APIKey = AppData.GetAPIKey(), ID = id });
    }
}
