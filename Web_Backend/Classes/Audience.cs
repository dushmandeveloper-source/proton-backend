using System.Text.Json;
using System.Text.Json.Serialization;
using DBAccess;
using Web_Backend.Areas.Admin.Models;

namespace Web_Backend.Classes
{
    // 0131: who takes an exam sitting / online assignment -- one or more
    // batches (optionally narrowed to ticked students), or hand-picked
    // students with no batch ("standalone"). Shared by the exam schedule form
    // and the assignment forms through Views/Shared/Audience/_AudiencePicker.

    // A sitting/assignment <-> batch link. OwnerID = ScheduleID (exam sitting)
    // or ExamID (assignment). ModuleID only for assignments ("" = General).
    public class AudienceLink
    {
        public string OwnerID { get; set; } = "";
        public string CourseScheduleID { get; set; } = "";
        public string? ModuleID { get; set; }
        public string BatchName { get; set; } = "";
        public string CourseTitle { get; set; } = "";
    }

    // One row per active student + batch (BatchID null = in no batch).
    public class AudienceStudentRow
    {
        public string StudentID { get; set; } = "";
        public string FullName { get; set; } = "";
        public string Email { get; set; } = "";
        public string? BatchID { get; set; }
    }

    // What the picker posts (one hidden JSON field).
    public class AudienceSelection
    {
        [JsonPropertyName("mode")] public string Mode { get; set; } = "batches"; // batches | students
        [JsonPropertyName("batches")] public List<AudienceBatchPick> Batches { get; set; } = new();
        [JsonPropertyName("narrow")] public bool Narrow { get; set; }
        [JsonPropertyName("students")] public List<string> Students { get; set; } = new();

        [JsonIgnore] public bool IsStandalone => Mode == "students";

        private static readonly JsonSerializerOptions Opts = new() { PropertyNameCaseInsensitive = true };

        public static AudienceSelection Parse(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new();
            try { return JsonSerializer.Deserialize<AudienceSelection>(json, Opts) ?? new(); }
            catch (JsonException) { return new(); }
        }

        public string ToJson() => JsonSerializer.Serialize(this);
    }

    public class AudienceBatchPick
    {
        [JsonPropertyName("id")] public string Id { get; set; } = "";
        [JsonPropertyName("moduleId")] public string ModuleId { get; set; } = "";
    }

    // Everything the picker needs, rendered into the page once.
    public class AudiencePickerModel
    {
        public string FieldName { get; set; } = "AudienceJSON";
        public bool ShowModules { get; set; }
        public string HomeBatchID { get; set; } = "";       // assignments: the classroom it was made in
        public string Noun { get; set; } = "exam";           // "exam" | "assignment" (labels)
        public bool ReadOnly { get; set; }
        public List<CourseSchedule> Batches { get; set; } = new();
        public List<BatchModule> Modules { get; set; } = new();
        public List<AudienceStudentRow> Students { get; set; } = new();
        public AudienceSelection Selection { get; set; } = new();
    }

    public interface IAudienceData
    {
        Task<List<AudienceStudentRow>> Students();
        Task<List<BatchModule>> AllModules();
        Task<List<AudienceLink>> ExamScheduleLinks(string? scheduleId = null);
        Task SetExamScheduleBatches(string scheduleId, IEnumerable<string> batchIds);
        Task<List<AudienceLink>> AssignmentLinks(string? examId = null);
        Task SetAssignmentBatches(string examId, IEnumerable<AudienceBatchPick> batches);
    }

    public class AudienceData : IAudienceData
    {
        private readonly IDBAccess db;
        public AudienceData(IDBAccess db) { this.db = db; }

        public Task<List<AudienceStudentRow>> Students() =>
            db.GetList<AudienceStudentRow, object>("edu.Audience_Students", new { APIKey = AppData.GetAPIKey() });

        public Task<List<BatchModule>> AllModules() =>
            db.GetList<BatchModule, object>("edu.BatchModule_ListAll", new { APIKey = AppData.GetAPIKey() });

        public Task<List<AudienceLink>> ExamScheduleLinks(string? scheduleId = null) =>
            db.GetList<AudienceLink, object>("edu.ExamScheduleBatch_List", new { APIKey = AppData.GetAPIKey(), ScheduleID = scheduleId });

        public Task SetExamScheduleBatches(string scheduleId, IEnumerable<string> batchIds) =>
            db.ExecuteNonQuery("edu.ExamScheduleBatch_Set", new
            {
                APIKey = AppData.GetAPIKey(),
                ScheduleID = scheduleId,
                BatchIDsJSON = JsonSerializer.Serialize(batchIds.Distinct().ToList())
            });

        public Task<List<AudienceLink>> AssignmentLinks(string? examId = null) =>
            db.GetList<AudienceLink, object>("edu.ExamAssignmentBatch_List", new { APIKey = AppData.GetAPIKey(), ExamID = examId });

        public Task SetAssignmentBatches(string examId, IEnumerable<AudienceBatchPick> batches) =>
            db.ExecuteNonQuery("edu.ExamAssignmentBatch_Set", new
            {
                APIKey = AppData.GetAPIKey(),
                ExamID = examId,
                BatchesJSON = JsonSerializer.Serialize(batches.GroupBy(b => b.Id).Select(g => new { id = g.Key, moduleId = g.First().ModuleId ?? "" }).ToList())
            });
    }

    public static class AudienceRules
    {
        // Server-side check of a posted selection. allowedBatches = batches this
        // user may target; students = Audience_Students rows. Returns the clean
        // batch list + chosen students, or an error message for the user.
        //  * batches mode: >= 1 allowed batch; "narrow" keeps only ticked
        //    students who are in one of those batches (>= 1 required).
        //  * students mode (standalone): >= 1 student; a lecturer may only pick
        //    students of their own batches (restrictStandaloneToAllowed).
        public static (List<AudienceBatchPick> Batches, List<string> Students, string? Error) Clean(
            AudienceSelection sel, IEnumerable<CourseSchedule> allowedBatches, List<AudienceStudentRow> students,
            IEnumerable<BatchModule>? modules, bool restrictStandaloneToAllowed)
        {
            var allowed = allowedBatches.Select(b => b.ScheduleID).ToHashSet();
            var moduleOf = (modules ?? Enumerable.Empty<BatchModule>()).ToDictionary(m => m.ModuleID, m => m.ScheduleID);

            if (sel.IsStandalone)
            {
                var pool = students.Where(s => !restrictStandaloneToAllowed || (s.BatchID != null && allowed.Contains(s.BatchID)))
                    .Select(s => s.StudentID).ToHashSet();
                var picked = sel.Students.Where(pool.Contains).Distinct().ToList();
                return picked.Count == 0
                    ? (new(), new(), "Pick at least one student.")
                    : (new(), picked, null);
            }

            var batches = sel.Batches.Where(b => allowed.Contains(b.Id)).GroupBy(b => b.Id).Select(g => g.First())
                .Select(b => new AudienceBatchPick
                {
                    Id = b.Id,
                    // a module must belong to that batch, else General
                    ModuleId = !string.IsNullOrEmpty(b.ModuleId) && moduleOf.TryGetValue(b.ModuleId, out var sid) && sid == b.Id ? b.ModuleId : ""
                }).ToList();
            if (batches.Count == 0) return (new(), new(), "Choose at least one batch.");
            if (!sel.Narrow) return (batches, new(), null);

            var ids = batches.Select(b => b.Id).ToHashSet();
            var roster = students.Where(s => s.BatchID != null && ids.Contains(s.BatchID)).Select(s => s.StudentID).ToHashSet();
            var chosen = sel.Students.Where(roster.Contains).Distinct().ToList();
            return chosen.Count == 0
                ? (batches, new(), "Tick at least one student, or choose “Everyone in these batches”.")
                : (batches, chosen, null);
        }

        // Build the picker's starting selection from what is saved.
        public static AudienceSelection FromSaved(IEnumerable<AudienceLink> links, IEnumerable<string> chosenStudents)
        {
            var l = links.ToList();
            var s = chosenStudents.ToList();
            if (l.Count == 0 && s.Count > 0)
                return new AudienceSelection { Mode = "students", Students = s };
            return new AudienceSelection
            {
                Mode = "batches",
                Batches = l.Select(x => new AudienceBatchPick { Id = x.CourseScheduleID, ModuleId = x.ModuleID ?? "" }).ToList(),
                Narrow = s.Count > 0,
                Students = s
            };
        }

        // "Batch A", "Batch A + 2 more", "Standalone · 5 students".
        public static string Summary(IReadOnlyCollection<AudienceLink> links, int chosenCount)
        {
            var who = chosenCount > 0 ? $" · {chosenCount} student{(chosenCount == 1 ? "" : "s")}" : "";
            if (links.Count == 0) return chosenCount > 0 ? "Standalone" + who : "No batch";
            var first = links.First().BatchName;
            return (links.Count == 1 ? first : $"{first} + {links.Count - 1} more") + who;
        }
    }
}
