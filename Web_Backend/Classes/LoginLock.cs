using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Web_Backend.Classes
{
    // Site-wide login block. Configured in the server's own
    // appsettings.Production.json (reloads live, no redeploy):
    //   "LoginLock": {
    //     "Enabled": true,
    //     "Title": "Access suspended",
    //     "Message": "Your Cloudflare account has expired. Please renew it to restore access.",
    //     "BypassKey": "some-long-secret"   // optional
    //   }
    // While Enabled, every login screen (Admin, Lecturer, Agent, Student) is
    // replaced by a blocking popup and every login POST / API login
    // (/api/auth/login, used by the website and the app) is refused.
    // People already signed in are not affected.
    // Bypass: open any login page once with ?unlock=<BypassKey>; that browser
    // then gets the normal login until the cookie expires (12 h).
    public static class LoginLock
    {
        private const string BypassCookie = "ll_bypass";

        private static IConfigurationSection Section => SettingHelper.Configuration.GetSection("ApplicationSettings:LoginLock");

        public static bool Enabled => string.Equals(Section["Enabled"], "true", StringComparison.OrdinalIgnoreCase);

        private static bool IsLoginPath(PathString path)
        {
            var p = (path.Value ?? "").TrimEnd('/').ToLowerInvariant();
            if (p == "/api/auth/login") return true;
            foreach (var area in new[] { "admin", "lecturer", "agent", "student" })
                if (p == "/" + area || p == $"/{area}/account" || p == $"/{area}/account/login")
                    return true;
            return false;
        }

        private static string Token(string key) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("login-lock:" + key)));

        public static async Task InvokeAsync(HttpContext ctx, Func<Task> next)
        {
            if (!Enabled || !IsLoginPath(ctx.Request.Path)) { await next(); return; }

            var key = Section["BypassKey"];
            if (!string.IsNullOrWhiteSpace(key))
            {
                var token = Token(key);
                if (ctx.Request.Query.TryGetValue("unlock", out var u) && u.ToString() == key)
                {
                    ctx.Response.Cookies.Append(BypassCookie, token, new CookieOptions
                    {
                        HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax,
                        Expires = DateTimeOffset.UtcNow.AddHours(12)
                    });
                    ctx.Response.Redirect(ctx.Request.Path); // drop the key from the address bar
                    return;
                }
                if (ctx.Request.Cookies.TryGetValue(BypassCookie, out var c) && c == token) { await next(); return; }
            }

            var title = string.IsNullOrWhiteSpace(Section["Title"]) ? "Access suspended" : Section["Title"]!;
            var message = string.IsNullOrWhiteSpace(Section["Message"]) ? "Your Cloudflare account has expired. Please renew it to restore access." : Section["Message"]!;

            ctx.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            ctx.Response.Headers.CacheControl = "no-store";
            if (ctx.Request.Path.StartsWithSegments("/api"))
            {
                await ctx.Response.WriteAsJsonAsync(new { message = $"{title}. {message}" });
                return;
            }
            ctx.Response.ContentType = "text/html; charset=utf-8";
            await ctx.Response.WriteAsync(Page(WebUtility.HtmlEncode(title), WebUtility.HtmlEncode(message)));
        }

        private static string Page(string title, string message) => $$"""
<!DOCTYPE html>
<html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>{{title}}</title><meta name="robots" content="noindex">
<style>
*{box-sizing:border-box}html,body{height:100%;margin:0}
body{font-family:Inter,system-ui,-apple-system,Segoe UI,Roboto,sans-serif;background:#0b1020 radial-gradient(ellipse at top,#1e1b4b 0,#0b1020 60%);display:flex;align-items:center;justify-content:center;padding:16px;color:#e2e8f0}
.backdrop{position:fixed;inset:0;background:rgba(2,6,23,.55);backdrop-filter:blur(4px)}
.card{position:relative;max-width:440px;width:100%;background:#111827;border:1px solid #1f2937;border-radius:24px;padding:32px 28px;text-align:center;box-shadow:0 24px 60px rgba(0,0,0,.5)}
.icon{width:56px;height:56px;border-radius:50%;background:rgba(239,68,68,.12);display:flex;align-items:center;justify-content:center;margin:0 auto 16px}
h1{font-size:20px;margin:0 0 8px;color:#f8fafc}p{font-size:14px;line-height:1.6;margin:0;color:#94a3b8}
</style></head>
<body><div class="backdrop"></div>
<div class="card" role="alertdialog" aria-modal="true" aria-labelledby="t" aria-describedby="m">
<div class="icon"><svg width="26" height="26" viewBox="0 0 24 24" fill="none" stroke="#f87171" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><rect x="3" y="11" width="18" height="11" rx="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/></svg></div>
<h1 id="t">{{title}}</h1><p id="m">{{message}}</p>
</div></body></html>
""";
    }
}
