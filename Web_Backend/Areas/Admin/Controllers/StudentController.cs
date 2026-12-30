using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;
using Web_Backend.Areas.Admin.Data;
using Web_Backend.Areas.Admin.Models;
using Web_Backend.Classes;

namespace Web_Backend.Areas.Admin.Controllers
{
    // Admin-side student registration + management: a single-page step
    // wizard (Identity -> Personal -> Passport -> Emergency Contact) where
    // Next/Back is client-side only — the whole form is always present in
    // the DOM, and Save posts everything at once on the last step. Students
    // can also arrive via public self-registration
    // (Controllers/Api/StudentsApiController.cs) — both paths write to the
    // same usr.Users/mst.Student rows; this controller additionally stamps
    // CreatedByUserID/RegistrationSource = "Admin".
    [Area("Admin")]
    public class StudentController : Controller
    {
        private const string UploadFolder = "Students";
        private const string ProfileUploadFolder = "Profiles";
        // Physical folder for all course-registration payment slips, used by
        // every payment action below (add/edit) so slips look up consistently
        // regardless of which action recorded them.
        private const string PaymentSlipUploadFolder = "PaymentSlips";

        private readonly IStudentData rep;
        private readonly IUserData userRep;
        private readonly IUserAuthData authRep;
        private readonly IUserTypeData userTypeRep;
        private readonly IImageUploader uploader;
        private readonly ICourseRegistrationData registrationRep;
        private readonly ICourseData courseRep;
        private readonly ICourseScheduleData scheduleRep;
        private readonly IEmailSender emailSender;
        private readonly IConfiguration configuration;
        private readonly IServiceScopeFactory scopeFactory;
        private readonly ILogger<StudentController> logger;
        private readonly NotificationService notifier;
        private readonly IRegistrationOptionData optionRep;
        private readonly CourseScope courseScope;
        private Task<HashSet<string>?> AllowedStudentIdsAsync() => courseScope.AllowedStudentIdsAsync();
        private Task EnsureStudentAllowedAsync(string studentId) => courseScope.EnsureStudentAsync(studentId);

        // The registration must belong to this student and sit in an allowed course/batch.
        private async Task EnsureRegistrationAsync(string studentId, string registrationId)
        {
            await EnsureStudentAllowedAsync(studentId);
            var reg = await registrationRep.Get(registrationId);
            if (reg == null || !string.Equals(reg.StudentID, studentId, StringComparison.OrdinalIgnoreCase))
                throw new PermissionDeniedException("This enrollment doesn't belong to this student.");
            (await courseScope.ResolveAsync()).EnsureBatch(reg.ScheduleID, reg.CourseID);
        }

        // The payment must belong to one of this student's (allowed) registrations.
        private async Task EnsurePaymentAsync(string studentId, string paymentId)
        {
            await EnsureStudentAllowedAsync(studentId);
            var scope = await courseScope.ResolveAsync();
            foreach (var reg in await registrationRep.GetByStudent(studentId))
                if ((await registrationRep.GetPayments(reg.RegistrationID)).Any(x => string.Equals(x.PaymentID, paymentId, StringComparison.OrdinalIgnoreCase)))
                {
                    scope.EnsureBatch(reg.ScheduleID, reg.CourseID);
                    return;
                }
            throw new PermissionDeniedException("This payment doesn't belong to this student.");
        }

        public StudentController(
            IStudentData rep, IUserData userRep, IUserAuthData authRep, IUserTypeData userTypeRep, IImageUploader uploader,
            ICourseRegistrationData registrationRep, ICourseData courseRep, ICourseScheduleData scheduleRep, IEmailSender emailSender, IConfiguration configuration,
            IServiceScopeFactory scopeFactory, ILogger<StudentController> logger, NotificationService notifier,
            IRegistrationOptionData optionRep, CourseScope courseScope)
        {
            this.courseScope = courseScope;
            this.optionRep = optionRep;
            this.rep = rep;
            this.userRep = userRep;
            this.authRep = authRep;
            this.userTypeRep = userTypeRep;
            this.uploader = uploader;
            this.registrationRep = registrationRep;
            this.courseRep = courseRep;
            this.scheduleRep = scheduleRep;
            this.emailSender = emailSender;
            this.configuration = configuration;
            this.scopeFactory = scopeFactory;
            this.logger = logger;
            this.notifier = notifier;
        }

        // Marks the student's unread full-balance "Payment due" notification
        // for this course as read -- once a plan exists (or reminders are
        // off) that reminder no longer applies.
        private async Task ClearBalanceDueNotification(string studentId, string registrationId)
        {
            try
            {
                var student = await rep.Get(studentId);
                if (string.IsNullOrEmpty(student?.UserID)) return;
                var notifications = HttpContext.RequestServices.GetRequiredService<INotificationData>();
                foreach (var n in (await notifications.ListForUser(student.UserID, 100))
                             .Where(n => !n.IsRead && n.EventType == "BalanceDue" && n.RefID == registrationId))
                    await notifications.MarkRead(n.NotificationID, student.UserID);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Clearing BalanceDue notification failed");
            }
        }

        // Bell notification to the student themself. registrationId set →
        // links to that course's details page; otherwise to their dashboard.
        private async Task NotifyStudent(string studentId, string registrationId, string eventType, string title, string body, string? link = null)
        {
            try
            {
                var student = await rep.Get(studentId);
                if (student == null || string.IsNullOrEmpty(student.UserID)) return;
                link ??= string.IsNullOrEmpty(registrationId)
                    ? "/Student/Dashboard/Index"
                    : $"/Student/Courses/Details?registrationId={Uri.EscapeDataString(registrationId)}";
                await notifier.NotifyUser(student.UserID, eventType, title, body, link);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Student notification {EventType} failed", eventType);
            }
        }

        private async Task PopulateCourseList()
        {
            var courses = await courseRep.GetList(new CourseSearchView { IsActive = "A" });
            ViewBag.AvailableCourses = courses;

            var schedules = await scheduleRep.GetList(new CourseScheduleSearchView { IsActive = "A" });
            ViewBag.AvailableSchedules = schedules;

            // Registration options (all rows, so the form can still show a
            // student's current value after the admin deactivates it).
            ViewBag.ProgrammeLevels = await optionRep.List(RegistrationOptionType.ProgrammeLevel);
            ViewBag.CSCAPurposes = await optionRep.List(RegistrationOptionType.CSCAPurpose);
        }

        public async Task<IActionResult> Index(string KeyW = "", bool showInactive = false, string enrollmentFilter = "", string paymentStatusFilter = "", string agentUserId = "")
        {
            Auth.CheckPermission(PermissionCode.Students, 'V');
            ViewBag.CurrentUser = Auth.GetUser();
            ViewBag.KeyW = KeyW;
            ViewBag.ShowInactive = showInactive;
            ViewBag.EnrollmentFilter = enrollmentFilter;
            ViewBag.PaymentStatusFilter = paymentStatusFilter;
            ViewBag.AgentUserId = agentUserId;
            ViewBag.Agents = await userRep.GetAgents();

            var list = await rep.GetList(new StudentSearchView
            {
                KeyW = KeyW,
                IsActive = showInactive ? "" : "A",
                EnrollmentFilter = enrollmentFilter,
                PaymentStatusFilter = paymentStatusFilter,
                // Picking a specific agent implies "registered by an agent" —
                // CreatedByUserID alone is enough to scope the query without
                // also requiring RegistrationSource = 'Agent' explicitly.
                CreatedByUserID = agentUserId
            });

            // One aggregate query for every student's course-count/balance
            // summary, rather than N+1 registration+payment fetches per row.
            var summaries = await registrationRep.GetSummaryByStudent();
            var summaryByStudent = summaries.ToDictionary(s => s.StudentID);

            // Course-restricted staff see only students enrolled in their courses (0136).
            var allowedStudents = await AllowedStudentIdsAsync();
            if (allowedStudents != null) list = list.Where(s => allowedStudents.Contains(s.StudentID)).ToList();

            var rows = list.Select(s => new StudentIndexRowViewModel
            {
                Student = s,
                Summary = summaryByStudent.TryGetValue(s.StudentID, out var summary) ? summary : null
            }).ToList();

            // Only worth the per-student round trip when the delete button is
            // actually rendered — the counts exist solely to fill its dialog.
            if (Auth.HasPermission(PermissionCode.Students, 'D'))
            {
                foreach (var row in rows)
                {
                    var impact = await rep.GetDeleteImpact(row.Student.StudentID);
                    row.DeleteImpact = impact;

                    if (impact != null && impact.RegistrationCount > 0)
                        row.DeletePaymentImpact = await rep.GetDeletePaymentImpact(row.Student.StudentID);
                }
            }

            return View(rows);
        }

        [HttpGet]
        public async Task<IActionResult> Add()
        {
            Auth.CheckPermission(PermissionCode.Students, 'A');
            ViewBag.CurrentUser = Auth.GetUser();
            await PopulateCourseList();
            return View("Edit", new StudentDetailViewModel { Student = new StudentFormViewModel { IsActive = "A" } });
        }

        [HttpGet]
        public async Task<IActionResult> Edit(string id)
        {
            Auth.CheckPermission(PermissionCode.Students, 'V');
            await EnsureStudentAllowedAsync(id);
            ViewBag.CurrentUser = Auth.GetUser();
            await PopulateCourseList();

            var student = await rep.Get(id);
            if (student == null)
            {
                TempData["ErrorMessage"] = "Student not found.";
                return RedirectToAction("Index");
            }

            return View(new StudentDetailViewModel { Student = ToForm(student) });
        }

        // Read-only overview of one student — everything a staff member might
        // want to check at a glance without the wizard's forms getting in the
        // way. Mirrors UniversityController.Details.
        [HttpGet]
        public async Task<IActionResult> Details(string id)
        {
            Auth.CheckPermission(PermissionCode.Students, 'V');
            await EnsureStudentAllowedAsync(id);
            ViewBag.CurrentUser = Auth.GetUser();

            var student = await rep.Get(id);
            if (student == null)
            {
                TempData["ErrorMessage"] = "Student not found.";
                return RedirectToAction("Index");
            }

            await PopulateCourseList();
            var model = await BuildDetailsPageModel(student);
            return View("View", model);
        }

        // Shared by Details and by every course-enrollment/payment action
        // below that redirects back to Details — keeps the registration +
        // payment-list fetch (one GetPayments call per registration) in one
        // place.
        private async Task<StudentDetailsPageViewModel> BuildDetailsPageModel(Student student)
        {
            var registrations = await registrationRep.GetByStudent(student.StudentID);
            var remindersOff = await registrationRep.GetRemindersOff(student.StudentID);
            var detailModels = new List<CourseRegistrationDetailViewModel>();
            foreach (var reg in registrations)
            {
                var payments = await registrationRep.GetPayments(reg.RegistrationID);
                var installments = await registrationRep.GetInstallments(reg.RegistrationID);
                detailModels.Add(new CourseRegistrationDetailViewModel { Registration = reg, Payments = payments, Installments = installments, PaymentReminders = !remindersOff.Contains(reg.RegistrationID) });
            }

            var apps = HttpContext.RequestServices.GetRequiredService<IStudentApplicationData>();
            return new StudentDetailsPageViewModel
            {
                Student = student,
                Registrations = detailModels,
                ExamApplication = await apps.LoadExam(student),
                UniversityApplication = await apps.LoadUniversity(student)
            };
        }

        // Official PDF of a student's Placement Exam / University Application
        // (Classes/ApplicationPdf.cs). type = exam | university.
        [HttpGet]
        public async Task<IActionResult> ApplicationPdf(string id, string type, [FromServices] IStudentApplicationData apps)
        {
            Auth.CheckPermission(PermissionCode.Students, 'V');
            await EnsureStudentAllowedAsync(id);
            var student = await rep.Get(id);
            if (student == null) return NotFound();

            var appType = ApplicationTypes.Normalize(type);
            byte[] pdf;
            if (appType == ApplicationTypes.University)
            {
                var st = await apps.LoadUniversity(student);
                if (!st.Exists) return NotFound();
                pdf = Web_Backend.Classes.ApplicationPdf.University(student, st);
            }
            else
            {
                var st = await apps.LoadExam(student);
                if (!st.Exists) return NotFound();
                pdf = Web_Backend.Classes.ApplicationPdf.Exam(student, st);
            }

            var safeName = string.Concat((student.FullName ?? "student").Split(Path.GetInvalidFileNameChars())).Replace(' ', '_');
            var label = appType == ApplicationTypes.University ? "University_Application" : "Exam_Application";
            return File(pdf, "application/pdf", $"{label}_{student.StudentID}_{safeName}.pdf");
        }

        // Reopens a submitted application so the student can edit it again.
        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> UnlockApplication(string id, string type, [FromServices] IStudentApplicationData apps)
        {
            Auth.CheckPermission(PermissionCode.Students, 'E');
            await EnsureStudentAllowedAsync(id);
            var appType = ApplicationTypes.Normalize(type);
            var ok = await apps.Unlock(id, appType, Auth.GetUserId());
            if (ok) TempData["SuccessMessage"] = ApplicationTypes.Title(appType) + " unlocked — the student can edit and resubmit it.";
            else TempData["ErrorMessage"] = "That application is not currently submitted.";
            return Redirect($"/Admin/Student/Details/{Uri.EscapeDataString(id)}#applications");
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Save(StudentFormViewModel form, IFormFile? profileImage, IFormFile? passportPhoto)
        {
            ViewBag.CurrentUser = Auth.GetUser();

            var isNew = string.IsNullOrEmpty(form.StudentID);
            Auth.CheckPermission(PermissionCode.Students, isNew ? 'A' : 'E');
            if (!isNew) await EnsureStudentAllowedAsync(form.StudentID);

            Student? storedStudent = null;
            if (!isNew)
            {
                storedStudent = await rep.Get(form.StudentID);
                if (storedStudent == null)
                {
                    TempData["ErrorMessage"] = "Student not found.";
                    return RedirectToAction("Index");
                }
            }

            if (isNew)
            {
                var existing = await userRep.GetByEmail(form.Email);
                if (existing != null)
                    ModelState.AddModelError(nameof(form.Email), "A user with this email already exists.");

                if (!string.IsNullOrWhiteSpace(form.Phone))
                {
                    var existingPhone = await userRep.GetByPhone(form.Phone);
                    if (existingPhone != null)
                        ModelState.AddModelError(nameof(form.Phone), "A student with this phone number already exists.");
                }

                if (!string.IsNullOrWhiteSpace(form.PassportNumber))
                {
                    var existingPassport = await rep.GetByPassportNumber(form.PassportNumber);
                    if (existingPassport != null)
                        ModelState.AddModelError(nameof(form.PassportNumber), "A student with this passport number already exists.");
                }

                // Optional admin-chosen password (Identity step) — same
                // minimum length enforced by the public self-registration API
                // (StudentsApiController/EnrollmentsApiController). Left blank
                // is fine: Save falls back to an auto-generated temp password.
                if (!string.IsNullOrWhiteSpace(form.InitialPassword) && form.InitialPassword.Length < 8)
                    ModelState.AddModelError(nameof(form.InitialPassword), "Password must be at least 8 characters.");
            }


            var optionError = await optionRep.Validate(form.ProgrammeLevelID, form.CSCAPurposeID, requireProgrammeLevel: false, requireCscaPurpose: false,
                storedStudent?.ProgrammeLevelID, storedStudent?.CSCAPurposeID);
            if (optionError != null)
                ModelState.AddModelError(optionError.Contains("CSCA") ? nameof(form.CSCAPurposeID) : nameof(form.ProgrammeLevelID), optionError);

            // RequiresCSCA (0107): this form registers courses only for a new
            // student, so enforce "at least one CSCA course" there; edits just
            // show the hint next to the level select.
            if (isNew && optionError == null && form.ProgrammeLevelID != null)
            {
                var hasCsca = false;
                foreach (var cid in (form.SelectedCourseIDs ?? Enumerable.Empty<string>()).Where(c => !string.IsNullOrWhiteSpace(c)).Distinct())
                {
                    var c = await courseRep.Get(cid);
                    if (string.Equals(c?.CourseType, "CSCA", StringComparison.OrdinalIgnoreCase)) { hasCsca = true; break; }
                }
                var cscaError = await optionRep.CheckRequiresCsca(form.ProgrammeLevelID, hasCsca);
                if (cscaError != null)
                    ModelState.AddModelError(nameof(form.ProgrammeLevelID), cscaError);
            }

            if (!ModelState.IsValid)
            {
                await PopulateCourseList();
                return View("Edit", new StudentDetailViewModel { Student = form });
            }

            try
            {
                // A new record is always active; the toggle only shows on edit.
                form.IsActive = isNew ? "A" : form.IsActive;

                var newProfileImage = await uploader.SaveAsync(profileImage, ProfileUploadFolder);
                form.ProfileImageUrl = newProfileImage ?? (storedStudent?.ProfileImageUrl ?? "");

                var newPassportPhoto = await uploader.SaveAsync(passportPhoto, UploadFolder);
                form.PassportPhotoURL = newPassportPhoto ?? (storedStudent?.PassportPhotoURL ?? "");

                string userId;
                string tempPassword = "";

                if (isNew)
                {
                    var userTypes = await userTypeRep.GetList();
                    var studentTypeId = userTypes.FirstOrDefault(t => t.UserTypeName == "Student")?.UserTypeID ?? "";

                    userId = await userRep.AddEdit(new AppUser
                    {
                        FullName = $"{form.FirstName} {form.LastName}".Trim(),
                        FirstName = form.FirstName,
                        LastName = form.LastName,
                        Email = form.Email,
                        Phone = form.Phone,
                        ProfileImageUrl = form.ProfileImageUrl,
                        UserTypeID = studentTypeId,
                        IsActive = "A"
                    });

                    tempPassword = !string.IsNullOrWhiteSpace(form.InitialPassword) ? form.InitialPassword : TempPassword.Generate();
                    var (hash, salt) = PasswordHasher.Hash(tempPassword);
                    await authRep.AddEdit("", userId, form.Email, form.Email, hash, salt);

                    TempData["GeneratedPassword"] = tempPassword;
                }
                else
                {
                    userId = storedStudent!.UserID;
                    var existingUser = await userRep.Get(userId);

                    await userRep.AddEdit(new AppUser
                    {
                        UserID = userId,
                        FullName = $"{form.FirstName} {form.LastName}".Trim(),
                        FirstName = form.FirstName,
                        LastName = form.LastName,
                        Email = form.Email,
                        Phone = form.Phone,
                        ProfileImageUrl = form.ProfileImageUrl,
                        UserTypeID = existingUser?.UserTypeID ?? "",
                        IsActive = "A"
                    });
                }

                var studentId = await rep.AddEdit(new Student
                {
                    StudentID = form.StudentID,
                    UserID = userId,
                    DateOfBirth = form.DateOfBirth,
                    Gender = form.Gender,
                    Nationality = form.Nationality,
                    AddressLine1 = form.AddressLine1,
                    AddressLine2 = form.AddressLine2,
                    City = form.City,
                    StateProvince = form.StateProvince,
                    PostalCode = form.PostalCode,
                    Country = form.Country,
                    PassportNumber = form.PassportNumber,
                    PassportCountry = form.PassportCountry,
                    PassportExpiryDate = form.PassportExpiryDate,
                    PassportPhotoURL = form.PassportPhotoURL,
                    EmergencyContactName = form.EmergencyContactName,
                    EmergencyContactPhone = form.EmergencyContactPhone,
                    EmergencyRelationship = form.EmergencyRelationship,
                    ProgrammeLevelID = form.ProgrammeLevelID,
                    CSCAPurposeID = form.CSCAPurposeID,
                    SetRegistrationOptions = true, // optional fields on this form; empty = clear
                    CreatedByUserID = isNew ? Auth.GetUserId() : storedStudent!.CreatedByUserID,
                    RegistrationSource = isNew ? "Admin" : storedStudent!.RegistrationSource,
                    IsActive = form.IsActive
                });

                var enrollmentWarnings = new List<string>();
                var enrolledCount = 0;

                if (isNew && form.SelectedCourseIDs != null && form.SelectedCourseIDs.Any())
                {
                    var scheduleSelections = new Dictionary<string, string>();
                    if (!string.IsNullOrWhiteSpace(form.CourseScheduleSelectionsJson))
                    {
                        try
                        {
                            scheduleSelections = JsonSerializer.Deserialize<Dictionary<string, string>>(form.CourseScheduleSelectionsJson)
                                ?? new Dictionary<string, string>();
                        }
                        catch (JsonException)
                        {
                            // Malformed/tampered JSON — fall back to "no schedule chosen"
                            // for every course rather than failing the whole save.
                            scheduleSelections = new Dictionary<string, string>();
                        }
                    }

                    // Every selected course now carries its own independent
                    // payment declaration (CoursePaymentsJson, keyed by
                    // CourseID) instead of a single payment that only ever
                    // applied to the first course listed.
                    var coursePayments = new Dictionary<string, CoursePaymentEntry>();
                    if (!string.IsNullOrWhiteSpace(form.CoursePaymentsJson))
                    {
                        try
                        {
                            coursePayments = JsonSerializer.Deserialize<Dictionary<string, CoursePaymentEntry>>(form.CoursePaymentsJson, EnrollmentPricing.JsonOptions)
                                ?? new Dictionary<string, CoursePaymentEntry>();
                        }
                        catch (JsonException)
                        {
                            coursePayments = new Dictionary<string, CoursePaymentEntry>();
                        }
                    }
                    var currencySelections = EnrollmentPricing.ParseSelections(form.CourseCurrencySelectionsJson);

                    // De-dupe the submitted course IDs: the form only ever renders one
                    // checkbox per course, but a double-submit (double-click, or a
                    // resubmitted request) can otherwise send the same course twice,
                    // which the DB's (StudentID, CourseID) guard would then reject on
                    // the second attempt and report as a spurious enrollment failure.
                    var uniqueCourseIds = form.SelectedCourseIDs.Distinct().ToList();
                    var alreadyRegistered = (await registrationRep.GetByStudent(studentId))
                        .Where(r => r.IsActive == "A")
                        .Select(r => r.CourseID)
                        .ToHashSet();

                    var activeBatches = await scheduleRep.GetList(new CourseScheduleSearchView { IsActive = "A" });
                    foreach (var courseId in uniqueCourseIds)
                    {
                        var scheduleId = scheduleSelections.TryGetValue(courseId, out var sid) ? sid : "";
                        var payment = coursePayments.TryGetValue(courseId, out var p) ? p : null;

                        // Batch registration deadline (0126).
                        var batchError = BatchRegistration.CheckChosen(activeBatches.Where(b => b.CourseID == courseId).ToList(), scheduleId);
                        if (batchError != null)
                        {
                            enrollmentWarnings.Add($"Course '{courseId}' not enrolled: {batchError}");
                            continue;
                        }

                        // Pre-check rather than relying solely on the DB's unique-constraint
                        // throw: gives a clear, specific message instead of surfacing the
                        // stored procedure's generic exception text.
                        if (alreadyRegistered.Contains(courseId))
                        {
                            enrollmentWarnings.Add($"Already registered for course '{courseId}' — skipped.");
                            continue;
                        }

                        try
                        {
                            var slipUrl = "";
                            if (payment?.Method == "BankDeposit" || payment?.Method == "Cash")
                            {
                                // Each course's slip is its own uniquely-named file
                                // input (see Edit.cshtml), read directly from the
                                // multipart form rather than model-bound, since
                                // ASP.NET Core can't bind a dynamic-keyed file
                                // dictionary the way [FromForm] binds scalar fields.
                                var courseSlip = Request.Form.Files.GetFile($"PaymentSlip_{courseId}");
                                if (courseSlip != null)
                                {
                                    var savedSlipUrl = await uploader.SaveAsync(courseSlip, PaymentSlipUploadFolder);
                                    slipUrl = savedSlipUrl ?? "";
                                }
                            }

                            var course = await courseRep.Get(courseId);
                            var price = await EnrollmentPricing.Quote(registrationRep, courseId, course, currencySelections.GetValueOrDefault(courseId));
                            await registrationRep.AddEdit(new CourseRegistration
                            {
                                StudentID = studentId,
                                CourseID = courseId,
                                OriginalFee = price.OriginalFee,
                                CourseFee = price.CourseFee,
                                CurrencyCode = price.CurrencyCode,
                                DiscountAmount = price.DiscountAmount,
                                DiscountLabel = price.DiscountLabel,
                                FeeChargesTotal = price.FeeChargesTotal,
                                RegistrationSource = "Admin",
                                CreatedByUserID = Auth.GetUserId()
                            },
                            initialAmount: payment?.Amount ?? 0,
                            initialPaymentMethod: payment?.Method ?? "",
                            initialPaymentSlipUrl: slipUrl,
                            initialNotes: payment?.Notes ?? "",
                            scheduleId: scheduleId);
                            enrolledCount++;
                        }
                        catch (Exception ex)
                        {
                            enrollmentWarnings.Add($"Could not enroll in course '{courseId}': {ex.Message}");
                        }
                    }
                }

                if (isNew && form.SendWelcomeEmail)
                {
                    // Sent on a background task rather than awaited here: the SMTP
                    // round-trip (connect/authenticate/send) can take many seconds
                    // on the hosting provider, and awaiting it in-request was
                    // stretching this POST long enough to hit the server's HTTP/2
                    // response timeout (ERR_HTTP2_PROTOCOL_ERROR) even though the
                    // student record had already saved successfully. The DB write
                    // above is what must be synchronous, not the notification email.
                    var loginUrl = PortalUrls.Student(configuration, Request);
                    var description =
                        $"Your Proton student account has been created.<br/><br/>" +
                        $"Student portal: <strong>{loginUrl}</strong><br/>" +
                        $"Email: <strong>{form.Email}</strong><br/>" +
                        $"Temporary Password: <strong>{tempPassword}</strong><br/><br/>" +
                        "Please sign in and change your password as soon as possible.";
                    var studentName = $"{form.FirstName} {form.LastName}";
                    var recipientEmail = form.Email;

                    _ = Task.Run(async () =>
                    {
                        using var scope = scopeFactory.CreateScope();
                        var scopedEmailSender = scope.ServiceProvider.GetRequiredService<IEmailSender>();
                        try
                        {
                            await scopedEmailSender.SendTemplateEmailAsync(recipientEmail, studentName, "STUDENT_WELCOME_EMAIL", description, "Sign In to Student Portal", loginUrl, "");
                        }
                        catch (Exception ex)
                        {
                            logger.LogWarning(ex, "Could not send welcome email to {Email}.", recipientEmail);
                        }
                    });
                }

                var successMessage = isNew
                    ? $"'{form.FirstName} {form.LastName}' registered as a student." + (enrolledCount > 0 ? $" Enrolled in {enrolledCount} course(s)." : "")
                    : $"'{form.FirstName} {form.LastName}' saved.";

                TempData["SuccessMessage"] = successMessage;
                if (enrollmentWarnings.Any())
                {
                    // Explicitly framed as "student saved, but ..." — a plain
                    // ErrorMessage next to a SuccessMessage reads as ambiguous
                    // (did the whole save fail or not?) when in fact the student
                    // record is fine and only specific course enrollments failed.
                    TempData["ErrorMessage"] = "Student record saved, but: " + string.Join(" ", enrollmentWarnings);
                }

                return RedirectToAction("Details", new { id = studentId });
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Could not save: " + ex.Message;
                await PopulateCourseList();
                return View("Edit", new StudentDetailViewModel { Student = form });
            }
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Deactivate(string id)
        {
            Auth.CheckPermission(PermissionCode.Students, 'D');
            await EnsureStudentAllowedAsync(id);
            try
            {
                await rep.Deactivate(id, Auth.GetUserId());
                TempData["SuccessMessage"] = "Student deactivated.";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Could not deactivate: " + ex.Message;
            }
            return RedirectToAction("Index");
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Activate(string id)
        {
            Auth.CheckPermission(PermissionCode.Students, 'E');
            await EnsureStudentAllowedAsync(id);
            try
            {
                await rep.Activate(id, Auth.GetUserId());
                TempData["SuccessMessage"] = "Student activated.";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Could not activate: " + ex.Message;
            }
            return RedirectToAction("Index", new { showInactive = true });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> DeletePermanently(string id)
        {
            Auth.CheckPermission(PermissionCode.Students, 'D');
            await EnsureStudentAllowedAsync(id);
            try
            {
                await rep.DeletePermanently(id, Auth.GetUserId());
                TempData["SuccessMessage"] = "Student permanently deleted.";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Could not delete: " + ex.Message;
            }
            return RedirectToAction("Index");
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> VerifyAccount(string studentId)
        {
            Auth.CheckPermission(PermissionCode.Students, 'E');
            await EnsureStudentAllowedAsync(studentId);
            try
            {
                await rep.VerifyAccount(studentId, "Verified", Auth.GetUserId());
                TempData["SuccessMessage"] = "Account verified.";
                await NotifyStudent(studentId, "", "AccountVerified", "Account verified", "Your account has been verified. Welcome aboard!");
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Could not verify account: " + ex.Message;
            }
            return RedirectToAction("Details", new { id = studentId });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> RejectAccount(string studentId)
        {
            Auth.CheckPermission(PermissionCode.Students, 'E');
            await EnsureStudentAllowedAsync(studentId);
            try
            {
                await rep.VerifyAccount(studentId, "Rejected", Auth.GetUserId());
                TempData["SuccessMessage"] = "Account rejected.";
                await NotifyStudent(studentId, "", "AccountRejected", "Account verification rejected", "Your account could not be verified. Please check your profile details or contact us.", "/Student/Profile/Index");
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Could not reject account: " + ex.Message;
            }
            return RedirectToAction("Details", new { id = studentId });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> VerifyPassport(string studentId)
        {
            Auth.CheckPermission(PermissionCode.Students, 'E');
            await EnsureStudentAllowedAsync(studentId);
            try
            {
                await rep.VerifyPassport(studentId, "Verified", Auth.GetUserId());
                TempData["SuccessMessage"] = "Passport verified.";
                await NotifyStudent(studentId, "", "PassportVerified", "Passport verified", "Your passport has been verified.", "/Student/Profile/Index");
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Could not verify passport: " + ex.Message;
            }
            return RedirectToAction("Details", new { id = studentId });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> RejectPassport(string studentId)
        {
            Auth.CheckPermission(PermissionCode.Students, 'E');
            await EnsureStudentAllowedAsync(studentId);
            try
            {
                await rep.VerifyPassport(studentId, "Rejected", Auth.GetUserId());
                TempData["SuccessMessage"] = "Passport rejected.";
                await NotifyStudent(studentId, "", "PassportRejected", "Passport rejected", "Your passport could not be verified. Please upload a clear photo.", "/Student/Profile/Index");
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Could not reject passport: " + ex.Message;
            }
            return RedirectToAction("Details", new { id = studentId });
        }

        // Generates a fresh temp password for this student's login and emails
        // it via the same STUDENT_WELCOME_EMAIL template used at registration
        // time — covers both "admin didn't check Send Welcome Email at
        // creation" and "student lost/forgot their password" without a
        // separate self-service reset flow. Mirrors UserController.ResetPassword.
        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> ResetAndSendPassword(string studentId)
        {
            Auth.CheckPermission(PermissionCode.Students, 'E');
            await EnsureStudentAllowedAsync(studentId);

            var student = await rep.Get(studentId);
            if (student == null)
            {
                TempData["ErrorMessage"] = "Student not found.";
                return RedirectToAction("Index");
            }

            try
            {
                // Looked up by UserID (the real relationship), not by email —
                // the student's usr.Users.Email may have been edited since
                // their usr.UserAuth row was created, and that row's own
                // Email/Username column is never kept in sync automatically.
                var auth = await authRep.FindByUserId(student.UserID);
                var tempPassword = TempPassword.Generate();
                var (hash, salt) = PasswordHasher.Hash(tempPassword);

                if (auth == null)
                {
                    // No usr.UserAuth row exists yet — create it now rather
                    // than failing, so "reset password" always results in a
                    // working login the admin can hand to the student.
                    await authRep.AddEdit("", student.UserID, student.Email, student.Email, hash, salt);
                }
                else
                {
                    // Pass the existing AuthID + the CURRENT email so a
                    // stale Username/Email on this row gets corrected at the
                    // same time the password resets.
                    await authRep.AddEdit(auth.AuthID, student.UserID, student.Email, student.Email, hash, salt);
                }

                var loginUrl = PortalUrls.Student(configuration, Request);
                var description =
                    $"Your Proton student account password has been reset by an administrator.<br/><br/>" +
                    $"Student portal: <strong>{loginUrl}</strong><br/>" +
                    $"Email: <strong>{student.Email}</strong><br/>" +
                    $"New Temporary Password: <strong>{tempPassword}</strong><br/><br/>" +
                    "Please sign in and change your password as soon as possible.";
                await emailSender.SendTemplateEmailAsync(student.Email, student.FullName, "STUDENT_WELCOME_EMAIL", description, "Sign In to Student Portal", loginUrl, "");

                TempData["SuccessMessage"] = $"New password generated and emailed to {student.Email}.";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Could not reset password: " + ex.Message;
            }

            return RedirectToAction("Details", new { id = studentId });
        }

        // ===================================================================
        // Course enrollment / payment management — lives here, on the
        // student's own Details page, rather than a separate cross-student
        // "Enrollments" screen (removed per admin feedback: one screen per
        // student for everything about that student). Every action below
        // redirects back to Details(studentId) whether it succeeds or fails.
        // ===================================================================

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> AddCourseEnrollment(string studentId, string courseId, string scheduleId = "", string currencyCode = "")
        {
            Auth.CheckPermission(PermissionCode.Enrollments, 'A');
            await EnsureStudentAllowedAsync(studentId);
            var enrollScope = await courseScope.ResolveAsync();
            if (!string.IsNullOrEmpty(scheduleId)) await courseScope.EnsureBatchIdAsync(scheduleId); else enrollScope.EnsureCourse(courseId);
            try
            {
                var batchError = BatchRegistration.CheckChosen(
                    await scheduleRep.GetList(new CourseScheduleSearchView { CourseID = courseId, IsActive = "A" }), scheduleId);
                if (batchError != null)
                {
                    TempData["ErrorMessage"] = batchError;
                    return RedirectToAction("Details", new { id = studentId });
                }
                var course = await courseRep.Get(courseId);
                var price = await EnrollmentPricing.Quote(registrationRep, courseId, course, currencyCode);
                var newRegistrationId = await registrationRep.AddEdit(new CourseRegistration
                {
                    StudentID = studentId,
                    CourseID = courseId,
                    OriginalFee = price.OriginalFee,
                    CourseFee = price.CourseFee,
                    CurrencyCode = price.CurrencyCode,
                    DiscountAmount = price.DiscountAmount,
                    DiscountLabel = price.DiscountLabel,
                    FeeChargesTotal = price.FeeChargesTotal,
                    RegistrationSource = "Admin",
                    CreatedByUserID = Auth.GetUserId()
                }, scheduleId: scheduleId);
                await HttpContext.RequestServices.GetRequiredService<StudentNotices>()
                    .Enrolled(studentId, course?.CourseTitle ?? "a course", newRegistrationId ?? "");
                TempData["SuccessMessage"] = "Course enrollment added.";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Could not add enrollment: " + ex.Message;
            }
            return RedirectToAction("Details", new { id = studentId });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> AddCoursePayment(string studentId, string registrationId, decimal amount, string paymentMethod, string notes, IFormFile? paymentSlip)
        {
            Auth.CheckPermission(PermissionCode.Enrollments, 'E');
            await EnsureRegistrationAsync(studentId, registrationId);
            try
            {
                var slipUrl = "";
                if (paymentMethod == "BankDeposit")
                {
                    var savedUrl = await uploader.SaveAsync(paymentSlip, PaymentSlipUploadFolder);
                    slipUrl = savedUrl ?? "";
                }

                var newPaymentId = await registrationRep.AddPayment(registrationId, amount, paymentMethod, slipUrl, notes, Auth.GetUserId());
                // Staff took this payment themselves, so it's approved straight away.
                if (!string.IsNullOrEmpty(newPaymentId)) await registrationRep.VerifySlip(newPaymentId, Auth.GetUserId());
                TempData["SuccessMessage"] = "Payment recorded and approved.";
                await NotifyStudent(studentId, registrationId, "PaymentAdded", "Payment recorded", $"A payment of {amount:N2} was recorded on your course.");
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Could not record payment: " + ex.Message;
            }
            return RedirectToAction("Details", new { id = studentId });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> EditCoursePayment(string studentId, string paymentId, decimal amount, string paymentMethod, string notes, IFormFile? paymentSlip)
        {
            Auth.CheckPermission(PermissionCode.Enrollments, 'E');
            await EnsurePaymentAsync(studentId, paymentId);
            try
            {
                var slipUrl = "";
                if (paymentMethod == "BankDeposit" && paymentSlip != null)
                {
                    var savedUrl = await uploader.SaveAsync(paymentSlip, PaymentSlipUploadFolder);
                    slipUrl = savedUrl ?? "";
                }

                await registrationRep.EditPayment(paymentId, amount, paymentMethod, slipUrl, notes, Auth.GetUserId());
                TempData["SuccessMessage"] = "Payment updated.";
                await NotifyStudent(studentId, "", "PaymentEdited", "Payment updated", "One of your course payments was updated. Check your balance.", "/Student/Courses/Index");
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Could not update payment: " + ex.Message;
            }
            return RedirectToAction("Details", new { id = studentId });
        }

        // Hard delete — Master Admin only, by role rather than the
        // Enrollments 'D' flag, so it can't be granted via the permission grid.
        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteCoursePayment(string studentId, string paymentId)
        {
            Auth.CheckUserRole(Auth.MasterAdminRoleId);
            await EnsurePaymentAsync(studentId, paymentId);
            try
            {
                await registrationRep.DeletePayment(paymentId, Auth.GetUserId());
                TempData["SuccessMessage"] = "Payment deleted.";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Could not delete payment: " + ex.Message;
            }
            return RedirectToAction("Details", new { id = studentId });
        }

        // Rejects a submitted payment (bad/unclear slip, wrong amount...). It
        // drops out of every total, so the student owes it again (0096).
        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> RejectCoursePayment(string studentId, string paymentId, string reason)
        {
            Auth.CheckPermission(PermissionCode.Enrollments, 'E');
            await EnsurePaymentAsync(studentId, paymentId);
            try
            {
                var regId = "";
                var amountText = "";
                foreach (var reg in await registrationRep.GetByStudent(studentId))
                {
                    var p = (await registrationRep.GetPayments(reg.RegistrationID)).FirstOrDefault(x => x.PaymentID == paymentId);
                    if (p != null) { regId = reg.RegistrationID; amountText = $"{reg.CurrencyCode} {p.Amount:N2}"; break; }
                }
                if (regId == "") throw new Exception("Payment not found for this student.");
                await registrationRep.RejectPayment(paymentId, reason ?? "", Auth.GetUserId());
                TempData["SuccessMessage"] = "Payment rejected. The student has been asked to pay again.";
                await NotifyStudent(studentId, regId, "PaymentRejected", "Payment rejected, please pay again",
                    $"Your payment of {amountText} was rejected: {reason}. The amount is due again.");
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Could not reject payment: " + ex.Message;
            }
            return RedirectToAction("Details", new { id = studentId });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> VerifyCoursePaymentSlip(string studentId, string paymentId)
        {
            Auth.CheckPermission(PermissionCode.Enrollments, 'E');
            await EnsurePaymentAsync(studentId, paymentId);
            try
            {
                await registrationRep.VerifySlip(paymentId, Auth.GetUserId());
                TempData["SuccessMessage"] = "Payment approved.";
                await NotifyStudent(studentId, "", "SlipVerified", "Payment approved", "Your payment has been checked and approved. Thank you!", "/Student/Courses/Index");
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Could not verify slip: " + ex.Message;
            }
            return RedirectToAction("Details", new { id = studentId });
        }

        // 0128: switch a registration's currency while nothing is paid. The fee
        // is looked up for that currency (never sent by the browser).
        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> ChangeCurrency(string studentId, string registrationId, string currencyCode)
        {
            Auth.CheckPermission(PermissionCode.Enrollments, 'E');
            await EnsureRegistrationAsync(studentId, registrationId);
            try
            {
                var registration = await registrationRep.Get(registrationId);
                if (registration == null || registration.StudentID != studentId)
                {
                    TempData["ErrorMessage"] = "Registration not found.";
                    return RedirectToAction("Details", new { id = studentId });
                }
                var course = await courseRep.Get(registration.CourseID);
                var price = await EnrollmentPricing.Quote(registrationRep, registration.CourseID, course, currencyCode);
                if (string.Equals(price.CurrencyCode, registration.CurrencyCode, StringComparison.OrdinalIgnoreCase))
                {
                    TempData["SuccessMessage"] = $"Already in {price.CurrencyCode}.";
                    return RedirectToAction("Details", new { id = studentId });
                }
                await registrationRep.ChangeCurrency(registrationId, price, Auth.GetUserId());
                TempData["SuccessMessage"] = $"{registration.CourseTitle}: now {price.CurrencyCode} {price.CourseFee:N2}. Payments for this course are taken in {price.CurrencyCode}.";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Could not change the currency: " + System.Text.RegularExpressions.Regex.Replace(ex.Message, @"\. Script: .*$", "");
            }
            return RedirectToAction("Details", new { id = studentId });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> ChangeCourseSchedule(string studentId, string registrationId, string courseId, string scheduleId = "")
        {
            Auth.CheckPermission(PermissionCode.Enrollments, 'E');
            await EnsureRegistrationAsync(studentId, registrationId);
            if (!string.IsNullOrEmpty(scheduleId)) await courseScope.EnsureBatchIdAsync(scheduleId); else (await courseScope.ResolveAsync()).EnsureCourse(courseId);
            try
            {
                var registration = await registrationRep.Get(registrationId);
                if (registration == null)
                {
                    TempData["ErrorMessage"] = "Registration not found.";
                    return RedirectToAction("Details", new { id = studentId });
                }

                await registrationRep.AddEdit(new CourseRegistration
                {
                    RegistrationID = registration.RegistrationID,
                    StudentID = registration.StudentID,
                    CourseID = registration.CourseID,
                    CourseFee = registration.CourseFee,
                    CurrencyCode = registration.CurrencyCode,
                    RegistrationSource = registration.RegistrationSource,
                    CreatedByUserID = registration.CreatedByUserID,
                    IsActive = registration.IsActive
                }, scheduleId: scheduleId);
                if ((registration.ScheduleID ?? "") != (scheduleId ?? ""))
                    await HttpContext.RequestServices.GetRequiredService<StudentNotices>()
                        .BatchChanged(registration.StudentID, registration.CourseTitle, registration.RegistrationID);
                TempData["SuccessMessage"] = "Batch updated.";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Could not change batch: " + ex.Message;
            }
            return RedirectToAction("Details", new { id = studentId });
        }

        // Replaces a registration's installment plan. Rows arrive as parallel
        // arrays (dueDate[i], amount[i], discount[i], discountReason[i]);
        // an empty plan removes it. Totals are enforced by the proc.
        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveInstallmentPlan(string studentId, string registrationId,
            List<DateTime>? dueDate, List<decimal>? amount, List<decimal>? discount, List<string?>? discountReason)
        {
            Auth.CheckPermission(PermissionCode.Enrollments, 'E');
            await EnsureRegistrationAsync(studentId, registrationId);
            try
            {
                var rows = new List<InstallmentPlanRow>();
                for (var i = 0; i < (dueDate?.Count ?? 0); i++)
                {
                    rows.Add(new InstallmentPlanRow
                    {
                        DueDate = dueDate![i],
                        Amount = amount != null && i < amount.Count ? amount[i] : 0,
                        DiscountAmount = discount != null && i < discount.Count ? discount[i] : 0,
                        DiscountReason = discountReason != null && i < discountReason.Count ? discountReason[i] ?? "" : ""
                    });
                }
                await registrationRep.SaveInstallmentPlan(registrationId, rows, Auth.GetUserId());
                TempData["SuccessMessage"] = rows.Count == 0 ? "Installment plan removed." : $"Installment plan saved ({rows.Count} installments).";
                if (rows.Count > 0)
                {
                    await ClearBalanceDueNotification(studentId, registrationId);
                    var first = rows.OrderBy(r => r.DueDate).First();
                    await NotifyStudent(studentId, registrationId, "InstallmentPlan", "Your payment plan is ready",
                        $"Your course fee is split into {rows.Count} installments. First due {first.DueDate:d MMM yyyy}.");
                }
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Could not save installment plan: " + ex.Message;
            }
            return Redirect(Url.Action("Details", new { id = studentId }) + "#hl-" + registrationId);
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> SetPaymentReminders(string studentId, string registrationId, bool enabled)
        {
            Auth.CheckPermission(PermissionCode.Enrollments, 'E');
            await EnsureRegistrationAsync(studentId, registrationId);
            try
            {
                await registrationRep.SetPaymentReminders(registrationId, enabled);
                if (!enabled) await ClearBalanceDueNotification(studentId, registrationId);
                TempData["SuccessMessage"] = enabled
                    ? "Payment reminders turned on for this course."
                    : "Payment reminders turned off: the student won't see due payments for this course in their popup or notifications.";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Could not update reminders: " + ex.Message;
            }
            return Redirect(Url.Action("Details", new { id = studentId }) + "#hl-" + registrationId);
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> SetInstallmentDiscount(string studentId, string registrationId, string installmentId, decimal amount, string? reason)
        {
            Auth.CheckPermission(PermissionCode.Enrollments, 'E');
            await EnsureRegistrationAsync(studentId, registrationId);
            try
            {
                if (!(await registrationRep.GetInstallments(registrationId)).Any(i => string.Equals(i.InstallmentID, installmentId, StringComparison.OrdinalIgnoreCase)))
                    throw new PermissionDeniedException("This installment doesn't belong to this enrollment.");
                await registrationRep.SetInstallmentDiscount(installmentId, amount, reason ?? "", Auth.GetUserId());
                TempData["SuccessMessage"] = amount > 0 ? "Installment discount saved." : "Installment discount removed.";
                if (amount > 0)
                    await NotifyStudent(studentId, registrationId, "DiscountGiven", "You received a discount",
                        $"A discount of {amount:N2} was applied to one of your installments." + (string.IsNullOrWhiteSpace(reason) ? "" : $" Reason: {reason}"));
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Could not save discount: " + ex.Message;
            }
            return Redirect(Url.Action("Details", new { id = studentId }) + "#hl-" + registrationId);
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> SetPersonalDiscount(string studentId, string registrationId, decimal amount, string? reason)
        {
            Auth.CheckPermission(PermissionCode.Enrollments, 'E');
            await EnsureRegistrationAsync(studentId, registrationId);
            try
            {
                await registrationRep.SetPersonalDiscount(registrationId, amount, reason ?? "", Auth.GetUserId());
                TempData["SuccessMessage"] = amount > 0 ? "Personal discount saved." : "Personal discount removed.";
                if (amount > 0)
                    await NotifyStudent(studentId, registrationId, "DiscountGiven", "You received a discount", $"A discount of {amount:N2} was applied to your course." + (string.IsNullOrWhiteSpace(reason) ? "" : $" Reason: {reason}"));
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Could not save discount: " + ex.Message;
            }
            return RedirectToAction("Details", new { id = studentId });
        }

        // One-click "student paid the rest in cash": records a Cash payment
        // for exactly the remaining balance, which flips PaymentStatus to Paid.
        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> MarkFullyPaidCash(string studentId, string registrationId, string? notes)
        {
            Auth.CheckPermission(PermissionCode.Enrollments, 'E');
            await EnsureRegistrationAsync(studentId, registrationId);
            try
            {
                var registration = await registrationRep.Get(registrationId);
                if (registration == null) throw new Exception("Registration not found.");
                var paid = (await registrationRep.GetPayments(registrationId)).Where(p => p.IsActive == "A").Sum(p => p.Amount);
                var balance = registration.CourseFee - paid;
                if (balance <= 0) throw new Exception("This registration has no balance left.");

                var cashPaymentId = await registrationRep.AddPayment(registrationId, balance, "Cash", "",
                    string.IsNullOrWhiteSpace(notes) ? "Paid in full (cash)" : notes, Auth.GetUserId());
                if (!string.IsNullOrEmpty(cashPaymentId)) await registrationRep.VerifySlip(cashPaymentId, Auth.GetUserId());
                TempData["SuccessMessage"] = $"Cash payment of {registration.CurrencyCode} {balance:N2} recorded — marked fully paid.";
                await NotifyStudent(studentId, registrationId, "PaymentAdded", "Course fully paid", $"Your cash payment of {registration.CurrencyCode} {balance:N2} was recorded. Your course is fully paid.");
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Could not mark as fully paid: " + ex.Message;
            }
            return RedirectToAction("Details", new { id = studentId });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> SetFullAccess(string studentId, string registrationId, bool fullAccess, string? returnUrl = null)
        {
            Auth.CheckPermission(PermissionCode.Enrollments, 'E');
            await EnsureRegistrationAsync(studentId, registrationId);
            try
            {
                await registrationRep.SetFullAccess(registrationId, fullAccess);
                TempData["SuccessMessage"] = fullAccess
                    ? "Full access granted for this course."
                    : "Full access revoked for this course.";
                if (fullAccess)
                    await NotifyStudent(studentId, registrationId, "FullAccessGranted", "Course unlocked", "You now have full access to all modules of your course.");
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Could not update access: " + ex.Message;
            }
            if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl)) return LocalRedirect(returnUrl);
            return RedirectToAction("Details", new { id = studentId });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> CancelCourseRegistration(string studentId, string registrationId)
        {
            Auth.CheckPermission(PermissionCode.Enrollments, 'D');
            await EnsureRegistrationAsync(studentId, registrationId);
            try
            {
                var cancelled = await registrationRep.Get(registrationId);
                await registrationRep.Delete(registrationId);
                if (cancelled != null)
                    await HttpContext.RequestServices.GetRequiredService<StudentNotices>()
                        .EnrollmentCancelled(cancelled.StudentID, cancelled.CourseTitle, registrationId);
                TempData["SuccessMessage"] = "Registration cancelled.";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Could not cancel registration: " + ex.Message;
            }
            return RedirectToAction("Details", new { id = studentId });
        }

        private static StudentFormViewModel ToForm(Student s) => new()
        {
            StudentID = s.StudentID,
            UserID = s.UserID,
            FirstName = s.FirstName,
            LastName = s.LastName,
            Email = s.Email,
            Phone = s.Phone,
            ProfileImageUrl = s.ProfileImageUrl,
            DateOfBirth = s.DateOfBirth,
            Gender = s.Gender,
            Nationality = s.Nationality,
            AddressLine1 = s.AddressLine1,
            AddressLine2 = s.AddressLine2,
            City = s.City,
            StateProvince = s.StateProvince,
            PostalCode = s.PostalCode,
            Country = s.Country,
            PassportNumber = s.PassportNumber,
            PassportCountry = s.PassportCountry,
            PassportExpiryDate = s.PassportExpiryDate,
            PassportPhotoURL = s.PassportPhotoURL,
            EmergencyContactName = s.EmergencyContactName,
            EmergencyContactPhone = s.EmergencyContactPhone,
            EmergencyRelationship = s.EmergencyRelationship,
            ProgrammeLevelID = s.ProgrammeLevelID,
            CSCAPurposeID = s.CSCAPurposeID,
            IsActive = s.IsActive
        };
    }
}
