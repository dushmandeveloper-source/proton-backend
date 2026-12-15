using System.Threading.RateLimiting;
using DBAccess;
using Microsoft.AspNetCore.ResponseCompression;
using Web_Backend.Areas.Admin.Data;
using Web_Backend.Areas.Admin.Models;
using Web_Backend.Classes;

var builder = WebApplication.CreateBuilder(args);

// Application-form PDFs (Classes/ApplicationPdf.cs). Community licence: free below the
// QuestPDF revenue threshold -- see https://www.questpdf.com/license/.
QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;

SettingHelper.Initialize(builder.Configuration);

builder.Services.AddControllersWithViews(options =>
{
    options.Filters.Add<UnauthorizedRedirectFilter>();
    options.Filters.Add<AreaAccessFilter>();

    // These models follow the stored-procedure convention where an empty id
    // means "insert" (see @UniversityID = '' in the sprocs), so a non-nullable
    // string id must be allowed to arrive empty. Fields that really are
    // required carry an explicit [Required] instead.
    options.SuppressImplicitRequiredAttributeForNonNullableReferenceTypes = true;
});

builder.Services.AddHttpContextAccessor();

// Four independent cookie-auth schemes, one per portal (Admin/Student/
// Lecturer/Agent) -- see Classes/Auth.cs's header comment for why this
// replaced session-based auth (in-memory session data didn't survive an
// IIS app pool recycle, so "Remember Me"'s 30-day cookie outlived the
// session it pointed at). Each scheme's cookie carries its own signed-in
// identity as encrypted claims, so there's no server-side store to lose,
// and no default scheme is set here on purpose -- Auth.GetUser() checks
// all four explicitly, since a browser can hold more than one of these
// cookies at once (e.g. an Admin who is also a Lecturer, in two tabs).
// LoginPath/AccessDeniedPath are set for completeness but never actually
// exercised — this app never calls ChallengeAsync/ForbidAsync (no
// [Authorize] attributes anywhere); access is instead gated manually via
// Auth.CheckUser()/Auth.CheckPermission(), whose exceptions
// UnauthorizedRedirectFilter catches and redirects from directly.
builder.Services.AddAuthentication()
    .AddCookie(Auth.AdminScheme, options =>
    {
        options.Cookie.Name = ".Proton.Admin";
        options.Cookie.HttpOnly = true;
        options.Cookie.IsEssential = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.ExpireTimeSpan = TimeSpan.FromDays(30);
        options.SlidingExpiration = true;
        options.LoginPath = "/Admin/Account/Login";
    })
    .AddCookie(Auth.StudentScheme, options =>
    {
        options.Cookie.Name = ".Proton.Student";
        options.Cookie.HttpOnly = true;
        options.Cookie.IsEssential = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.ExpireTimeSpan = TimeSpan.FromDays(30);
        options.SlidingExpiration = true;
        options.LoginPath = "/Student/Account/Login";
    })
    .AddCookie(Auth.LecturerScheme, options =>
    {
        options.Cookie.Name = ".Proton.Lecturer";
        options.Cookie.HttpOnly = true;
        options.Cookie.IsEssential = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.ExpireTimeSpan = TimeSpan.FromDays(30);
        options.SlidingExpiration = true;
        options.LoginPath = "/Lecturer/Account/Login";
    })
    .AddCookie(Auth.AgentScheme, options =>
    {
        options.Cookie.Name = ".Proton.Agent";
        options.Cookie.HttpOnly = true;
        options.Cookie.IsEssential = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.ExpireTimeSpan = TimeSpan.FromDays(30);
        options.SlidingExpiration = true;
        options.LoginPath = "/Agent/Account/Login";
    });

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

// The public marketing site (Vite dev server locally, its own host once
// deployed) reads /api/universities directly from the browser, so its
// origin(s) must be allowed here. Configured in appsettings — add the
// production frontend's URL under ApplicationSettings:PublicSiteOrigins
// once it's hosted, rather than hardcoding it.
const string PublicSiteCors = "PublicSiteCors";
var publicSiteOrigins = builder.Configuration
    .GetSection("ApplicationSettings:PublicSiteOrigins")
    .Get<string[]>() ?? new[] { "http://localhost:5173" };

builder.Services.AddCors(options =>
{
    options.AddPolicy(PublicSiteCors, policy =>
        policy.WithOrigins(publicSiteOrigins)
              .AllowAnyHeader()
              .AllowAnyMethod()
              // Cookie-based session auth (Auth.SignIn) requires the browser
              // to send/receive the session cookie cross-origin, which needs
              // credentialed CORS. Safe only because origins above are an
              // explicit allowlist, never AllowAnyOrigin().
              .AllowCredentials());
});

// Per-IP limits on endpoints a script could hammer: password guessing
// (auth), mail-bombing through forgot-password/contact (email) and bulk
// fake sign-ups (register). Attached with [EnableRateLimiting("...")].
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (ctx, token) =>
    {
        var response = ctx.HttpContext.Response;
        const string message = "Too many attempts. Please wait a few minutes and try again.";
        if (ctx.HttpContext.Request.Path.StartsWithSegments("/api"))
            await response.WriteAsJsonAsync(new { message }, token);
        else
            await response.WriteAsync(message, token);
    };

    void AddPerIp(string name, int permitLimit, TimeSpan window) =>
        options.AddPolicy(name, http => RateLimitPartition.GetFixedWindowLimiter(
            http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = permitLimit, Window = window, QueueLimit = 0 }));

    AddPerIp("auth", 10, TimeSpan.FromMinutes(1));
    AddPerIp("email", 3, TimeSpan.FromMinutes(10));
    AddPerIp("register", 5, TimeSpan.FromHours(1));
});

builder.Services.AddSingleton<IDBAccess>(new MSSQLDataAccess(AppData.GetMSSQLDBCon()));

builder.Services.AddTransient<IUserData, UserData>();
builder.Services.AddTransient<StudentLoginSummaryService>();
builder.Services.AddTransient<IUserAuthData, UserAuthData>();
builder.Services.AddTransient<IUserTypeData, UserTypeData>();
builder.Services.AddTransient<PortalSignIn>();
builder.Services.AddTransient<IEmailSettingsData, EmailSettingsData>();
builder.Services.AddTransient<IEmailTemplateData, EmailTemplateData>();
builder.Services.AddTransient<IPasswordResetData, PasswordResetData>();
builder.Services.AddTransient<IEmailSender, EmailSender>();
builder.Services.AddTransient<IUniversityData, UniversityData>();
builder.Services.AddTransient<IStudentData, StudentData>();
builder.Services.AddTransient<IAgentData, AgentData>();
builder.Services.AddTransient<ICourseRegistrationData, CourseRegistrationData>();
builder.Services.AddTransient<ICourseCategoryData, CourseCategoryData>();
builder.Services.AddTransient<ICourseData, CourseData>();
builder.Services.AddTransient<ICourseScheduleData, CourseScheduleData>();
builder.Services.AddTransient<IDashboardData, DashboardData>();
builder.Services.AddTransient<IExamScheduleData, ExamScheduleData>();
builder.Services.AddTransient<ICourseScheduleNoteData, CourseScheduleNoteData>();
builder.Services.AddTransient<IHolidayEventData, HolidayEventData>();
builder.Services.AddTransient<IExamData, ExamData>();
builder.Services.AddTransient<IExamAttemptData, ExamAttemptData>();
builder.Services.AddTransient<IRolePermissionData, RolePermissionData>();
builder.Services.AddTransient<IUserPermissionOverrideData, UserPermissionOverrideData>();
builder.Services.AddTransient<ICourseScheduleRescheduleData, CourseScheduleRescheduleData>();
builder.Services.AddTransient<IExamScheduleRescheduleData, ExamScheduleRescheduleData>();
builder.Services.AddTransient<ILectureMaterialData, LectureMaterialData>();
builder.Services.AddTransient<IHomeworkSubmissionData, HomeworkSubmissionData>();
builder.Services.AddTransient<IBatchModuleData, BatchModuleData>();
builder.Services.AddTransient<Web_Backend.Classes.IAudienceData, Web_Backend.Classes.AudienceData>();
builder.Services.AddTransient<IDocumentTypeData, DocumentTypeData>();
builder.Services.AddTransient<IDocumentRequestData, DocumentRequestData>();
builder.Services.AddTransient<IStudentApplicationData, StudentApplicationData>();
builder.Services.AddTransient<ICourseVideoData, CourseVideoData>();
builder.Services.AddTransient<IDocumentData, DocumentData>();
builder.Services.AddSingleton<IImageUploader, ImageUploader>();
builder.Services.AddSingleton<IDocumentStorage, DocumentStorage>();
builder.Services.AddTransient<INotificationData, NotificationData>();
builder.Services.AddTransient<NotificationService>();
builder.Services.AddTransient<StudentNotices>(); // student notifications for staff actions
builder.Services.AddTransient<IMessagingData, MessagingData>();
builder.Services.AddTransient<IFinanceData, FinanceData>();
builder.Services.AddTransient<IUserPreferenceData, UserPreferenceData>();
builder.Services.AddTransient<ISiteContentData, SiteContentData>();
builder.Services.AddTransient<IGuideData, GuideData>();
builder.Services.AddTransient<ITestimonialData, TestimonialData>();
builder.Services.AddTransient<IRegistrationOptionData, RegistrationOptionData>();
builder.Services.AddTransient<IGalleryData, GalleryData>();
builder.Services.AddTransient<MessagingService>();
builder.Services.AddSignalR();

// --- Speed: compression, image shrinking, public API cache ---
// Brotli (then gzip) for HTML/JS/CSS/JSON — roughly 4x smaller over the wire.
// Images/video are already compressed and aren't in the default MIME list.
builder.Services.AddResponseCompression(o =>
{
    o.EnableForHttps = true;
    o.Providers.Add<BrotliCompressionProvider>();
    o.Providers.Add<GzipCompressionProvider>();
});
builder.Services.Configure<BrotliCompressionProviderOptions>(o => o.Level = System.IO.Compression.CompressionLevel.Fastest);
builder.Services.Configure<GzipCompressionProviderOptions>(o => o.Level = System.IO.Compression.CompressionLevel.Fastest);

builder.Services.AddMemoryCache();
builder.Services.AddSingleton<PublicApiCache>();
builder.Services.AddSingleton<UploadPaths>();
builder.Services.AddSingleton<ImageOptimizer>();
builder.Services.AddSingleton<IceServerProvider>();
builder.Services.AddHostedService<ImageBackfillService>();
// Force-submits exam attempts still InProgress after their time ran out.
builder.Services.AddHostedService<ExamAttemptSweeper>();

var app = builder.Build();

var accessor = app.Services.GetRequiredService<IHttpContextAccessor>();
Auth.Initialize(accessor);

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();
app.UseResponseCompression(); // must come before UseStaticFiles

// Browser caching for static files. Uploads get a fresh GUID name on every
// upload (never reused), so they can be cached for a year; lib/css/js/img
// change rarely and are versioned with asp-append-version where it matters.
app.UseStaticFiles(new StaticFileOptions
{
    ContentTypeProvider = MediaTypes.ContentTypes(),
    OnPrepareResponse = ctx =>
    {
        var path = ctx.Context.Request.Path.Value ?? "";
        var headers = ctx.Context.Response.Headers;
        if (path.StartsWith("/Uploads/", StringComparison.OrdinalIgnoreCase))
        {
            headers.CacheControl = "public, max-age=31536000, immutable";
            UploadSafety.ApplyHeaders(ctx.Context);
        }
        else if (ctx.Context.Request.Query.ContainsKey("v"))
            headers.CacheControl = "public, max-age=31536000, immutable";
        else
            headers.CacheControl = "public, max-age=604800, stale-while-revalidate=86400";
    }
});

// Uploads moved out of wwwroot (ApplicationSettings:Uploads:Path): serve that
// folder at the same /Uploads URL. If IIS maps /Uploads as a virtual directory,
// IIS answers first and this never runs.
var uploadPaths = app.Services.GetRequiredService<UploadPaths>();
if (uploadPaths.IsCustom)
{
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(uploadPaths.Root),
        RequestPath = "/Uploads",
        ContentTypeProvider = MediaTypes.ContentTypes(),
        ServeUnknownFileTypes = false,
        OnPrepareResponse = ctx =>
        {
            ctx.Context.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
            UploadSafety.ApplyHeaders(ctx.Context);
        }
    });
}
app.UseRouting();
app.UseCors(PublicSiteCors);

// Site-wide login block, switched in appsettings (Classes/LoginLock.cs).
app.Use((ctx, next) => LoginLock.InvokeAsync(ctx, () => next()));

// Public API response cache (see Classes/PublicApiCache.cs). After UseCors so
// cached hits still get the CORS headers the public site needs.
var publicApiCache = app.Services.GetRequiredService<PublicApiCache>();
app.Use((ctx, next) => publicApiCache.InvokeAsync(ctx, _ => next()));
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapControllerRoute(
    name: "areas",
    pattern: "{area:exists}/{controller=Account}/{action=Login}/{id?}");

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

app.MapHub<Web_Backend.Hubs.ExamWatchHub>("/hubs/exam-watch");
app.MapHub<Web_Backend.Hubs.NotificationHub>("/hubs/notifications");

await SeedContactEmailTemplatesAsync(app.Services);

app.Run();

// Seeds the two syst.EmailTemplate rows the public Contact Us form
// (ContactApiController) sends through SendTemplateEmailAsync — one for
// notifying Admin/SuperAdmin users of a new submission, one thanking the
// client who submitted it. Idempotent: skips a template whose TemplateCode
// already exists, so re-running (or running against a database an admin
// has since customized these in) never overwrites it.
static async Task SeedContactEmailTemplatesAsync(IServiceProvider services)
{
    using var scope = services.CreateScope();
    var templateRep = scope.ServiceProvider.GetRequiredService<IEmailTemplateData>();

    var existing = await templateRep.GetList();
    bool HasCode(string code) => existing.Any(t => t.TemplateCode == code);

    if (!HasCode("CONTACT_ADMIN_NOTIFY"))
    {
        await templateRep.AddEdit(new EmailTemplate
        {
            TemplateCode = "CONTACT_ADMIN_NOTIFY",
            TemplateName = "Contact Form - Admin Notification",
            Subject = "New Contact Form Submission",
            BodyHtml =
                "<p>Hi {ToName},</p>" +
                "<p>A new message was submitted through the {WebName} contact form.</p>" +
                "<p>{Description}</p>" +
                "<table class=\"btn\"><tr><td><a href=\"{URL}\">{ActionName}</a></td></tr></table>",
            IsActive = "A"
        });
    }

    if (!HasCode("CONTACT_CLIENT_THANKS"))
    {
        await templateRep.AddEdit(new EmailTemplate
        {
            TemplateCode = "CONTACT_CLIENT_THANKS",
            TemplateName = "Contact Form - Client Acknowledgement",
            Subject = "Thanks for reaching out to {WebName}",
            BodyHtml =
                "<p>Hi {ToName},</p>" +
                "<p>Thanks for contacting {WebName} — we've received your message and someone " +
                "from our team will get back to you shortly.</p>" +
                "<p>{Description}</p>",
            IsActive = "A"
        });
    }
}
