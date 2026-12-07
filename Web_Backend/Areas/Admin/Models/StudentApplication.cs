using System.Text.Json;

namespace Web_Backend.Areas.Admin.Models
{
    // edu.StudentApplication row (Database/migrations/0134). The form itself
    // is stored as JSON (ExamApplicationForm / UniversityApplicationForm).
    public class StudentApplicationRecord
    {
        public string StudentID { get; set; } = "";
        public string AppType { get; set; } = "";
        public string DataJSON { get; set; } = "{}";
        public string Status { get; set; } = "Draft";
        public DateTime? SubmittedDate { get; set; }
        public string? UnlockedBy { get; set; }
        public DateTime? UnlockedDate { get; set; }
        public DateTime CreatedDate { get; set; }
        public DateTime? UpdatedDate { get; set; }
    }

    public static class ApplicationTypes
    {
        public const string Exam = "EXAM";
        public const string University = "UNIV";

        public static string Normalize(string? t) =>
            string.Equals(t, University, StringComparison.OrdinalIgnoreCase) || string.Equals(t, "university", StringComparison.OrdinalIgnoreCase)
                ? University : Exam;

        public static string Title(string t) => t == University ? "University Application" : "Placement Exam Application";
    }

    public static class ApplicationOptions
    {
        public static readonly string[] Districts =
        {
            "Ampara", "Anuradhapura", "Badulla", "Batticaloa", "Colombo", "Galle", "Gampaha", "Hambantota",
            "Jaffna", "Kalutara", "Kandy", "Kegalle", "Kilinochchi", "Kurunegala", "Mannar", "Matale",
            "Matara", "Monaragala", "Mullaitivu", "Nuwara Eliya", "Polonnaruwa", "Puttalam", "Ratnapura",
            "Trincomalee", "Vavuniya", "Outside Sri Lanka"
        };

        public static readonly string[] Streams = { "Maths", "Biology", "Commerce", "Arts", "Technology", "Other" };

        public static readonly string[] Subjects =
        {
            "Combined Mathematics", "Physics", "Chemistry", "Biology", "ICT", "Accounting", "Economics",
            "Business Studies", "Engineering Technology", "Science for Technology", "English", "Other"
        };

        public static readonly string[] Attempts = { "1st attempt", "2nd attempt", "3rd attempt" };
        public static readonly string[] Genders = { "Male", "Female" };
        public static readonly string[] ProgramTypes = { "Undergraduate", "Postgraduate", "Non-Degree / Foundation" };

        // edu.UniversityProgram.ProgramLevel -> the three types shown to students.
        public static string TypeForLevel(string level) => level switch
        {
            "Bachelor" => "Undergraduate",
            "Master" or "PhD" => "Postgraduate",
            _ => "Non-Degree / Foundation"
        };
    }

    public class ExamApplicationForm
    {
        public string Surname { get; set; } = "";
        public string GivenName { get; set; } = "";
        public DateTime? DateOfBirth { get; set; }
        public string NicOrPassport { get; set; } = "";
        public string SchoolName { get; set; } = "";
        public string ALStream { get; set; } = "";
        public string PreferredSubject { get; set; } = "";
        public string PassedAllThree { get; set; } = "";   // Yes | No
        public string ALYear { get; set; } = "";
        public string ALAttempts { get; set; } = "";
        public string Gender { get; set; } = "";
        public string Email { get; set; } = "";
        public string Phone { get; set; } = "";
        public string WhatsApp { get; set; } = "";
        public string District { get; set; } = "";
        public string Address { get; set; } = "";

        public int? Age => ApplicationPrefill.AgeOn(DateOfBirth, DateTime.Today);

        public List<string> Validate()
        {
            var e = new List<string>();
            void Req(string v, string label) { if (string.IsNullOrWhiteSpace(v)) e.Add(label + " is required."); }
            Req(GivenName, "Given name");
            if (DateOfBirth == null) e.Add("Date of birth is required.");
            else if (Age is < 17 or > 25) e.Add("Applicants must be 17–25 years old.");
            Req(NicOrPassport, "NIC / passport number");
            Req(SchoolName, "School name");
            Req(ALStream, "A/L subject stream");
            Req(PreferredSubject, "Preferred subject");
            Req(PassedAllThree, "A/L pass status");
            Req(ALAttempts, "A/L attempts");
            Req(Gender, "Gender");
            Req(Email, "Email");
            Req(Phone, "Phone number");
            Req(WhatsApp, "WhatsApp number");
            Req(District, "District");
            Req(Address, "Address");
            if (!string.IsNullOrWhiteSpace(ALYear) && (!int.TryParse(ALYear, out var y) || y < 1990 || y > DateTime.Today.Year + 2))
                e.Add("Year of completing A/L is not a valid year.");
            return e;
        }
    }

    public class UniversityApplicationForm
    {
        public string ProgramType { get; set; } = "";
        public string ProgramID { get; set; } = "";
        public string ProgramName { get; set; } = "";       // snapshot, so the PDF survives program edits
        public string UniversityID { get; set; } = "";      // "" = no preference
        public string UniversityName { get; set; } = "";
        public string Intake { get; set; } = "";

        public string FullName { get; set; } = "";
        public string Gender { get; set; } = "";
        public DateTime? DateOfBirth { get; set; }
        public string Nationality { get; set; } = "";
        public string NicNumber { get; set; } = "";
        public string PassportNumber { get; set; } = "";
        public string Email { get; set; } = "";
        public string Phone { get; set; } = "";
        public string WhatsApp { get; set; } = "";
        public string Address { get; set; } = "";

        public string OLResults { get; set; } = "";
        public string ALResults { get; set; } = "";
        public string EnglishProficiency { get; set; } = "";
        public string PreferredYear { get; set; } = "";

        public List<string> Validate()
        {
            var e = new List<string>();
            void Req(string v, string label) { if (string.IsNullOrWhiteSpace(v)) e.Add(label + " is required."); }
            Req(ProgramType, "Program type");
            Req(ProgramID, "Program");
            Req(Intake, "Intake");
            Req(FullName, "Full name");
            Req(Gender, "Gender");
            if (DateOfBirth == null) e.Add("Date of birth is required.");
            Req(NicNumber, "NIC number");
            Req(PassportNumber, "Passport number");
            Req(Email, "Email");
            Req(Phone, "Phone");
            Req(WhatsApp, "WhatsApp");
            Req(OLResults, "O/L results");
            Req(ALResults, "A/L results");
            return e;
        }
    }

    public class ProgramOption
    {
        public string ProgramID { get; set; } = "";
        public string UniversityID { get; set; } = "";
        public string UniversityName { get; set; } = "";
        public string ProgramLevel { get; set; } = "";
        public string ProgramName { get; set; } = "";
        public string ProgramType => ApplicationOptions.TypeForLevel(ProgramLevel);
    }

    public class IntakeOption
    {
        public string IntakeID { get; set; } = "";
        public string UniversityID { get; set; } = "";
        public string IntakeName { get; set; } = "";
        public DateTime? ApplicationDeadline { get; set; }
    }

    public class UniversityApplicationOptions
    {
        public List<ProgramOption> Programs { get; set; } = new();
        public List<IntakeOption> Intakes { get; set; } = new();
        public List<KeyValuePair<string, string>> Universities =>
            Programs.GroupBy(p => p.UniversityID)
                    .Select(g => new KeyValuePair<string, string>(g.Key, g.First().UniversityName))
                    .OrderBy(k => k.Value).ToList();
    }

    // One loaded application: stored data (or prefill) + status + which
    // fields came from where (drives the "from profile" tags).
    public class ApplicationState<T> where T : new()
    {
        public T Form { get; set; } = new();
        public string Status { get; set; } = "New";        // New | Draft | Submitted | Unlocked
        public DateTime? SubmittedDate { get; set; }
        public DateTime? UpdatedDate { get; set; }
        public Dictionary<string, string> Sources { get; set; } = new();
        public bool IsLocked => Status == "Submitted";
        public bool Exists => Status != "New";
    }

    public class StudentApplicationsViewModel
    {
        public Student Student { get; set; } = new();
        public ApplicationState<ExamApplicationForm> Exam { get; set; } = new();
        public ApplicationState<UniversityApplicationForm> University { get; set; } = new();
        public UniversityApplicationOptions Options { get; set; } = new();
        public string Active { get; set; } = ApplicationTypes.Exam;
        public List<string> Errors { get; set; } = new();
    }

    public static class ApplicationJson
    {
        private static readonly JsonSerializerOptions Opts = new() { PropertyNameCaseInsensitive = true };
        public static string Write<T>(T v) => JsonSerializer.Serialize(v, Opts);
        public static T Read<T>(string? json) where T : new()
        {
            if (string.IsNullOrWhiteSpace(json)) return new T();
            try { return JsonSerializer.Deserialize<T>(json, Opts) ?? new T(); }
            catch (JsonException) { return new T(); }
        }
    }

    public static class ApplicationPrefill
    {
        public const string FromProfile = "profile";
        public const string FromExam = "exam";

        public static int? AgeOn(DateTime? dob, DateTime today)
        {
            if (dob == null) return null;
            var age = today.Year - dob.Value.Year;
            if (dob.Value.Date > today.AddYears(-age)) age--;
            return age;
        }

        public static string ProfileAddress(Student s) =>
            string.Join(", ", new[] { s.AddressLine1, s.AddressLine2, s.City, s.StateProvince }
                .Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()));

        // Only fills blanks: a saved draft always wins over profile data.
        private static string Fill(Dictionary<string, string> src, string key, string current, string? value, string from)
        {
            if (!string.IsNullOrWhiteSpace(current) || string.IsNullOrWhiteSpace(value)) return current;
            src[key] = from;
            return value.Trim();
        }

        public static void Exam(ApplicationState<ExamApplicationForm> st, Student s)
        {
            if (st.IsLocked) return;
            var f = st.Form; var src = st.Sources;
            f.Surname = Fill(src, "Surname", f.Surname, s.LastName, FromProfile);
            f.GivenName = Fill(src, "GivenName", f.GivenName, s.FirstName, FromProfile);
            if (f.DateOfBirth == null && s.DateOfBirth != null) { f.DateOfBirth = s.DateOfBirth; src["DateOfBirth"] = FromProfile; }
            f.NicOrPassport = Fill(src, "NicOrPassport", f.NicOrPassport, s.PassportNumber, FromProfile);
            f.Gender = Fill(src, "Gender", f.Gender, NormalizeGender(s.Gender), FromProfile);
            f.Email = Fill(src, "Email", f.Email, s.Email, FromProfile);
            f.Phone = Fill(src, "Phone", f.Phone, s.Phone, FromProfile);
            f.WhatsApp = Fill(src, "WhatsApp", f.WhatsApp, s.Phone, FromProfile);
            f.Address = Fill(src, "Address", f.Address, ProfileAddress(s), FromProfile);
            var district = ApplicationOptions.Districts.FirstOrDefault(d =>
                string.Equals(d, s.City?.Trim(), StringComparison.OrdinalIgnoreCase) ||
                string.Equals(d, s.StateProvince?.Trim(), StringComparison.OrdinalIgnoreCase));
            f.District = Fill(src, "District", f.District, district, FromProfile);
        }

        public static void University(ApplicationState<UniversityApplicationForm> st, Student s, ExamApplicationForm? exam)
        {
            if (st.IsLocked) return;
            var f = st.Form; var src = st.Sources;
            var examName = exam == null ? "" : $"{exam.GivenName} {exam.Surname}".Trim();
            f.FullName = Fill(src, "FullName", f.FullName, examName, FromExam);
            f.FullName = Fill(src, "FullName", f.FullName, s.FullName, FromProfile);
            if (f.DateOfBirth == null)
            {
                if (exam?.DateOfBirth != null) { f.DateOfBirth = exam.DateOfBirth; src["DateOfBirth"] = FromExam; }
                else if (s.DateOfBirth != null) { f.DateOfBirth = s.DateOfBirth; src["DateOfBirth"] = FromProfile; }
            }
            f.Gender = Fill(src, "Gender", f.Gender, exam?.Gender, FromExam);
            f.Gender = Fill(src, "Gender", f.Gender, NormalizeGender(s.Gender), FromProfile);
            f.Nationality = Fill(src, "Nationality", f.Nationality, s.Nationality, FromProfile);
            f.NicNumber = Fill(src, "NicNumber", f.NicNumber, exam?.NicOrPassport, FromExam);
            f.PassportNumber = Fill(src, "PassportNumber", f.PassportNumber, s.PassportNumber, FromProfile);
            f.Email = Fill(src, "Email", f.Email, exam?.Email, FromExam);
            f.Email = Fill(src, "Email", f.Email, s.Email, FromProfile);
            f.Phone = Fill(src, "Phone", f.Phone, exam?.Phone, FromExam);
            f.Phone = Fill(src, "Phone", f.Phone, s.Phone, FromProfile);
            f.WhatsApp = Fill(src, "WhatsApp", f.WhatsApp, exam?.WhatsApp, FromExam);
            var examAddress = exam == null ? "" : string.Join(", ", new[] { exam.Address, exam.District }.Where(x => !string.IsNullOrWhiteSpace(x)));
            f.Address = Fill(src, "Address", f.Address, examAddress, FromExam);
            f.Address = Fill(src, "Address", f.Address, ProfileAddress(s), FromProfile);
        }

        private static string NormalizeGender(string? g) =>
            ApplicationOptions.Genders.FirstOrDefault(x => string.Equals(x, g?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? "";
    }
}
