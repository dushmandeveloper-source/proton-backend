using System.ComponentModel.DataAnnotations;

namespace Web_Backend.Areas.Admin.Models
{
    // Maps mst.Student, joined with usr.Users for display fields (FullName,
    // Email, Phone, ProfileImageUrl). usr.Users holds the login identity;
    // this table holds only student-specific registration detail — see
    // Database/migrations/0004_student_module.sql for why the two aren't merged.
    public class Student
    {
        public string StudentID { get; set; } = "";
        public string UserID { get; set; } = "";

        // Personal
        public DateTime? DateOfBirth { get; set; }
        public string Gender { get; set; } = "";
        public string Nationality { get; set; } = "";

        // Address
        public string AddressLine1 { get; set; } = "";
        public string AddressLine2 { get; set; } = "";
        public string City { get; set; } = "";
        public string StateProvince { get; set; } = "";
        public string PostalCode { get; set; } = "";
        public string Country { get; set; } = "";

        // Passport
        public string PassportNumber { get; set; } = "";
        public string PassportCountry { get; set; } = "";
        public DateTime? PassportExpiryDate { get; set; }
        public string PassportPhotoURL { get; set; } = "";

        // Passport verification (0020_student_dashboard.sql): admin reviews
        // passport info the student submitted; once Verified, the passport
        // fields become locked against further self-service edits (see
        // mst.Student_UpdatePassportInfo).
        public string PassportVerificationStatus { get; set; } = "Pending";
        public string? PassportVerifiedByUserID { get; set; }
        public DateTime? PassportVerifiedDate { get; set; }

        // Account verification (0041_student_account_verification.sql): a
        // self-registered student's account itself, separate from their
        // passport — admin-created students are stamped Verified on
        // creation and never go through this.
        public string AccountVerificationStatus { get; set; } = "Pending";
        public string? AccountVerifiedByUserID { get; set; }
        public DateTime? AccountVerifiedDate { get; set; }

        // Emergency contact
        public string EmergencyContactName { get; set; } = "";
        public string EmergencyContactPhone { get; set; } = "";
        public string EmergencyRelationship { get; set; } = "";

        // Registration tracking: which admin created this row, or "" if the
        // student registered themselves through the public API.
        public string CreatedByUserID { get; set; } = "";
        public string RegistrationSource { get; set; } = "Self"; // "Self" | "Admin"

        // Registration options (0106_registration_options.sql): FKs into the
        // admin-managed mst.ProgrammeLevel / mst.CSCAPurpose lookup lists.
        public int? ProgrammeLevelID { get; set; }
        public int? CSCAPurposeID { get; set; }
        public string? ProgrammeLevelName { get; set; } // Student_Get only
        public string? CSCAPurposeName { get; set; }    // Student_Get only
        // Write-side flag for mst.Student_AddEdit: on UPDATE the two IDs above are
        // only written when true (admin/agent forms). Other callers keep the stored values.
        public bool SetRegistrationOptions { get; set; }

        public string IsActive { get; set; } = "A";
        public DateTime CreatedDate { get; set; }
        public DateTime? UpdatedDate { get; set; }

        // Joined from usr.Users by every sproc except AddEdit/Delete.
        public string FullName { get; set; } = "";
        public string FirstName { get; set; } = "";
        public string LastName { get; set; } = "";
        public string Email { get; set; } = "";
        public string Phone { get; set; } = "";
        public string ProfileImageUrl { get; set; } = "";

        // Populated by mst.Student_List only.
        public string CreatedByName { get; set; } = "";

        public string StatusLabel => IsActive == "A" ? "Active" : "Inactive";
        public bool IsSelfRegistered => RegistrationSource == "Self";

        // The student-portal content gate. Admin-created students are never
        // gated. A self-registered student needs their account verified
        // regardless of passport; if they also submitted a passport, that
        // must be verified too — but a passport they never submitted
        // doesn't count against them.
        public bool IsContentRestricted =>
            IsSelfRegistered &&
            (AccountVerificationStatus != "Verified" ||
             (!string.IsNullOrWhiteSpace(PassportNumber) && PassportVerificationStatus != "Verified"));
    }

    public class StudentSearchView
    {
        public string KeyW { get; set; } = "";
        public string RegistrationSource { get; set; } = "";
        public string IsActive { get; set; } = "";

        // "" = all, "Enrolled" = has at least one ACTIVE (IsActive='A')
        // mst.CourseRegistration row, "NotEnrolled" = has none.
        public string EnrollmentFilter { get; set; } = "";

        // "" = all, or "Unpaid" | "PartiallyPaid" | "Paid" (mirrors
        // mst.CourseRegistration.PaymentStatus). A student can have multiple
        // registrations with different statuses — this filters for "has AT
        // LEAST ONE active registration with the selected status", not "all
        // registrations match" (see mst.Student_List in
        // Database/migrations/0019_student_list_filters.sql for the EXISTS
        // subquery implementing this).
        public string PaymentStatusFilter { get; set; } = "";

        // "" = no filtering (every existing caller). Non-blank scopes the
        // list to students created by that one UserID -- the Agent portal's
        // "my students" list (Areas/Agent/Controllers/StudentController.cs).
        public string CreatedByUserID { get; set; } = "";
    }

    // Admin-side create/edit form: student identity (usr.Users fields) plus
    // the student-specific fields (mst.Student), flattened into one model.
    // Backs a single-page step wizard (Identity -> Personal -> Passport ->
    // Emergency Contact) where every step's fields are already present in
    // the DOM and Next/Back just toggles visibility client-side — only the
    // final step's submit posts the whole form and saves once.
    public class StudentFormViewModel
    {
        public string StudentID { get; set; } = "";
        public string UserID { get; set; } = "";

        [Required(ErrorMessage = "First name is required.")]
        public string FirstName { get; set; } = "";

        [Required(ErrorMessage = "Last name is required.")]
        public string LastName { get; set; } = "";

        [Required(ErrorMessage = "Email is required.")]
        public string Email { get; set; } = "";

        [Required(ErrorMessage = "Phone number is required.")]
        public string Phone { get; set; } = "";
        public string ProfileImageUrl { get; set; } = "";

        [Required(ErrorMessage = "Date of birth is required.")]
        public DateTime? DateOfBirth { get; set; }

        [Required(ErrorMessage = "Gender is required.")]
        public string Gender { get; set; } = "";

        [Required(ErrorMessage = "Nationality is required.")]
        public string Nationality { get; set; } = "";

        public string AddressLine1 { get; set; } = "";
        public string AddressLine2 { get; set; } = "";
        public string City { get; set; } = "";
        public string StateProvince { get; set; } = "";
        public string PostalCode { get; set; } = "";
        public string Country { get; set; } = "";

        // Passport details are optional (can be added later).
        public string PassportNumber { get; set; } = "";
        public string PassportCountry { get; set; } = "";
        public DateTime? PassportExpiryDate { get; set; }
        public string PassportPhotoURL { get; set; } = "";

        public string EmergencyContactName { get; set; } = "";
        public string EmergencyContactPhone { get; set; } = "";
        public string EmergencyRelationship { get; set; } = "";

        // Required whenever the list has at least one active option — checked
        // server-side by IRegistrationOptionData.Validate, not by [Required].
        public int? ProgrammeLevelID { get; set; }
        public int? CSCAPurposeID { get; set; }

        public string IsActive { get; set; } = "A";

        // Registration-time-only extras (5th wizard step, "Enrollment") — only
        // meaningful when creating a brand-new student. Ignored on edit: course
        // enrollment here is a one-time convenience at registration; ongoing
        // enrollment/payment management happens from the student's own Details
        // page (Views/Student/View.cshtml) instead.
        public bool SendWelcomeEmail { get; set; }
        // Optional — set by the admin on the Identity step (new student only)
        // to use a chosen password instead of an auto-generated temp one. If
        // blank, StudentController.Save falls back to TempPassword.Generate().
        public string InitialPassword { get; set; } = "";
        public List<string> SelectedCourseIDs { get; set; } = new();
        // JSON map of CourseID -> ScheduleID (or "" for "no batch"), built
        // client-side by Edit.cshtml's enrollment-step script. Parsed in
        // StudentController.Save via System.Text.Json.
        public string CourseScheduleSelectionsJson { get; set; } = "";
        // JSON map of CourseID -> { method, amount, notes }, built client-side
        // by Edit.cshtml's enrollment-step script — one independent payment
        // declaration per selected course, instead of a single payment that
        // only ever applied to the first course listed (that was the old
        // PaymentMethod/InitialPaymentAmount/PaymentNotes behavior below,
        // which StudentController.Save no longer reads once this is
        // populated). Each course's slip file (if any) is a separate
        // uniquely-named <input type="file"> read directly from
        // Request.Form.Files in Save, keyed "PaymentSlip_{courseId}".
        public string CoursePaymentsJson { get; set; } = "";
        // JSON map of CourseID -> currency code to pay in ("Pay in" picker).
        // A missing/unknown code means the course's base currency; the fee
        // itself is always looked up server-side (EnrollmentPricing).
        public string CourseCurrencySelectionsJson { get; set; } = "";

        // Legacy singular fields — no longer read by Save once
        // CoursePaymentsJson is populated; kept only so old cached pages
        // still bind without a hard model error.
        public string PaymentMethod { get; set; } = "";      // "Cash" | "BankDeposit" | "" (no payment recorded now)
        public decimal? InitialPaymentAmount { get; set; }
        public string PaymentNotes { get; set; } = "";
    }

    // One course's payment declaration, deserialized from
    // StudentFormViewModel.CoursePaymentsJson.
    public class CoursePaymentEntry
    {
        public string Method { get; set; } = "";   // "Cash" | "BankDeposit" | ""
        public decimal Amount { get; set; }
        public string Notes { get; set; } = "";
    }

    // Backs the step-wizard add/edit page.
    public class StudentDetailViewModel
    {
        public StudentFormViewModel Student { get; set; } = new();
        public bool IsNew => string.IsNullOrEmpty(Student.StudentID);
    }

    // Backs one row of the Student Index (list) page: the student plus their
    // enrollment/balance summary (or null if not enrolled in anything active),
    // so Index.cshtml doesn't need a ViewBag lookup dictionary per row.
    public class StudentIndexRowViewModel
    {
        public Student Student { get; set; } = new();
        public CourseRegistrationStudentSummary? Summary { get; set; }

        // What a permanent delete would take with it, so the confirm dialog
        // can spell it out. Null when the viewer has no delete permission.
        public StudentDeleteImpact? DeleteImpact { get; set; }

        // Per-currency registration count + amount paid that a permanent
        // delete would erase — same shape/source as Course's DeletePaymentImpacts
        // (edu.Course_GetDeletePaymentImpact). Empty when the student has no
        // registrations, or the viewer has no delete permission.
        public List<CoursePaymentImpact> DeletePaymentImpact { get; set; } = new();
    }

    public class StudentDeleteImpact
    {
        public int RegistrationCount { get; set; }
        public int PaymentCount { get; set; }
        public int LoginAccountCount { get; set; }
    }

    // Backs the read-only Student Details page (Views/Student/View.cshtml):
    // the student plus their full course registration history (each with
    // its own payment list), so enrollment/payment management lives on the
    // student's own page instead of a separate cross-student screen.
    public class StudentDetailsPageViewModel
    {
        public Student Student { get; set; } = new();
        public List<CourseRegistrationDetailViewModel> Registrations { get; set; } = new();
        public ApplicationState<ExamApplicationForm> ExamApplication { get; set; } = new();
        public ApplicationState<UniversityApplicationForm> UniversityApplication { get; set; } = new();
    }

    // Public self-registration payload (Controllers/Api/StudentsApiController.cs).
    public class StudentRegistrationRequest
    {
        public string FirstName { get; set; } = "";
        public string LastName { get; set; } = "";
        public string Email { get; set; } = "";
        public string Password { get; set; } = "";
        public string Phone { get; set; } = "";

        public DateTime? DateOfBirth { get; set; }
        public string Gender { get; set; } = "";
        public string Nationality { get; set; } = "";

        public string AddressLine1 { get; set; } = "";
        public string AddressLine2 { get; set; } = "";
        public string City { get; set; } = "";
        public string StateProvince { get; set; } = "";
        public string PostalCode { get; set; } = "";
        public string Country { get; set; } = "";

        public string PassportNumber { get; set; } = "";
        public string PassportCountry { get; set; } = "";
        public DateTime? PassportExpiryDate { get; set; }

        public string EmergencyContactName { get; set; } = "";
        public string EmergencyContactPhone { get; set; } = "";
        public string EmergencyRelationship { get; set; } = "";

        // Registration options — required when the list has active rows;
        // validated server-side against ACTIVE rows (IRegistrationOptionData.Validate).
        public int? ProgrammeLevelID { get; set; }
        public int? CSCAPurposeID { get; set; }

        // Courses selected in the registration modal (Controllers/Api/EnrollmentsApiController.cs
        // register-new). Optional — a visitor can self-register without picking any course.
        public List<string> CourseIDs { get; set; } = new();

        // Batch selections for the courses above, keyed by CourseID -> ScheduleID.
        // A course only appears here if it has schedules AND the visitor picked
        // one — courses with no schedules (or where selection was skipped) are
        // simply absent, same optionality as CourseIDs itself.
        public Dictionary<string, string> CourseScheduleSelections { get; set; } = new();

        // Currency selections for the courses above, keyed by CourseID ->
        // CurrencyCode — only meaningful for a course that actually offers
        // more than its base currency (edu.CourseFeeOption). A course absent
        // here (or naming a currency the course doesn't actually offer)
        // falls back to the course's own base CurrencyCode/Fee — the server
        // resolves the real fee for whichever currency ends up chosen
        // (EnrollmentsApiController.ResolveFee), never trusting a client-
        // supplied amount.
        public Dictionary<string, string> CourseCurrencySelections { get; set; } = new();

        // Optional payment declaration for the public registration page's
        // payment step, keyed by CourseID — a visitor with several selected
        // courses can now declare a separate payment (method/amount/notes)
        // for EACH one in the same submission, rather than only the first
        // (that "first course only" restriction was the previous behavior;
        // CoursePayments replaces it — see EnrollmentsApiController.RegisterNew).
        // A course absent here (or entirely omitted) simply gets no initial
        // payment recorded, same as leaving the payment step blank today.
        public Dictionary<string, CoursePaymentDeclaration> CoursePayments { get; set; } = new();

        // Legacy singular fields — kept only so an old cached frontend build
        // (pre-CoursePayments) still compiles/binds against this model
        // without a hard error; RegisterNew no longer reads them once
        // CoursePayments is populated. "Cash" | "BankDeposit" | "" (none).
        public string PaymentMethod { get; set; } = "";
        public decimal? InitialPaymentAmount { get; set; }
        public string PaymentNotes { get; set; } = "";
    }

    public class CoursePaymentDeclaration
    {
        public string PaymentMethod { get; set; } = "";
        public decimal? Amount { get; set; }
        public string Notes { get; set; } = "";
    }
}
