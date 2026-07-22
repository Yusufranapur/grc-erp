using System.Security.Claims;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using GRC.Application.Abstractions;
using GRC.Application.Common;
using GRC.Domain.Entities;
using GRC.Infrastructure;
using GRC.Infrastructure.Persistence;
using GRC.Web.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

// Centralized PDF/Document engine (QuestPDF) — Community licence (free; <$1M revenue).
QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;
// Register an Arabic-capable font so Arabic text in PDFs shapes correctly (not tofu).
GRC.Web.Services.PdfFonts.EnsureRegistered();

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft.AspNetCore", Serilog.Events.LogEventLevel.Warning)
    .MinimumLevel.Override("Microsoft.EntityFrameworkCore.Database.Command", Serilog.Events.LogEventLevel.Warning)
    .Enrich.FromLogContext()
    .WriteTo.Console()
    .WriteTo.File("logs/grc-.log", rollingInterval: RollingInterval.Day)
    .CreateLogger();
builder.Host.UseSerilog();
Log.Information("PDF Arabic font family: {Family}", GRC.Web.Services.PdfFonts.ArabicFamily ?? "(none — Arabic may render as tofu)");

// ── Services ──
builder.Services.AddControllers(mvc =>
        mvc.Filters.Add<GRC.Web.Authorization.PageSizeClampFilter>())   // pentest G3: cap pageSize globally
    .AddJsonOptions(o =>
    o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, CurrentUser>();
builder.Services.AddScoped<IApprovalFinalizer, ApprovalFinalizer>();
builder.Services.AddScoped<IBudgetGuard, BudgetGuard>();   // Cost-Center budget gate — the single control point for all money paths
builder.Services.AddScoped<IApprovalEngine, ApprovalEngine>();
builder.Services.AddScoped<IApprovalEscalator, ApprovalEscalator>();
builder.Services.AddHostedService<ApprovalEscalationHostedService>();
builder.Services.AddScoped<ICostRiskAnalyzer, CostRiskAnalyzer>();   // pending exposure + CPI/EAC risk (widget + PM alerts)
builder.Services.AddScoped<ISharedPdfRenderer, SharedPdfRenderer>(); // client-copy PDFs for external share links (Deep Linking)
builder.Services.AddHostedService<CostRiskScanHostedService>();
builder.Services.AddScoped<INotificationEmailer, NotificationEmailer>();
builder.Services.AddHostedService<NotificationEmailHostedService>();
builder.Services.AddScoped<ICustodyReminder, CustodyReminder>();            // custody nudges: stuck approvals + idle unaccounted cash
builder.Services.AddHostedService<CustodyReminderHostedService>();
builder.Services.AddScoped<IUPaymentsGateway, UPaymentsGateway>();          // online payment links (UPayments hosted checkout)
builder.Services.AddScoped<IPushSender, FcmPushSender>();                         // Web Push (Firebase Cloud Messaging)
builder.Services.AddHostedService<NotificationPushHostedService>();
builder.Services.AddHostedService<ReportScheduleHostedService>();   // BI R4: scheduled report emails
builder.Services.AddScoped<IEmailSender, SmtpEmailSender>();
builder.Services.AddSingleton<ISecretCipher, SecretCipher>();   // encrypts config secrets (SMTP password) at rest
builder.Services.AddScoped<IPasswordResetService, PasswordResetService>();       // password recovery: single-use reset tokens
builder.Services.AddScoped<IPasswordHistoryService, PasswordHistoryService>();   // password recovery: no-reuse history
builder.Services.AddScoped<ILoginOtpService, LoginOtpService>();                 // login OTP (email verification) + Remember-Me trusted devices
builder.Services.AddHttpClient();
builder.Services.AddMemoryCache();
builder.Services.AddScoped<IMicrosoftAuthService, MicrosoftAuthService>();
builder.Services.AddScoped<ITurnstileVerifier, TurnstileVerifier>();
builder.Services.AddScoped<IRefreshTokenService, RefreshTokenService>();
builder.Services.AddScoped<IPasswordSignIn, PasswordSignIn>();               // Mobile App M1: shared web+mobile sign-in pipeline
builder.Services.AddScoped<IMobileDeviceService, MobileDeviceService>();     // Mobile App M1: install registry (sessions/trust/push anchor)
builder.Services.AddScoped<IXlsxWriter, ClosedXmlWriter>();
builder.Services.AddScoped<IPdfReportWriter, PdfReportWriter>();
builder.Services.AddScoped<ReportScheduleRunner>();
builder.Services.AddScoped<IProjectFinancials, ProjectFinancials>();
builder.Services.AddScoped<IProjectScope, ProjectScope>();
builder.Services.AddScoped<ISalesScope, SalesScope>();
builder.Services.AddScoped<IDocumentEngine, PdfDocumentEngine>();
builder.Services.AddScoped<IClientContext, ClientContext>();
builder.Services.AddInfrastructure(builder.Configuration);

builder.Services.AddProblemDetails();

var jwt = builder.Configuration.GetSection("Jwt").Get<JwtSettings>() ?? new JwtSettings();
// Security: a non-Development environment must NOT boot on a missing / weak / placeholder signing key —
// otherwise tokens could be forged with the well-known dev key. Fail fast so production can't run insecurely.
if (!builder.Environment.IsDevelopment() &&
    (string.IsNullOrWhiteSpace(jwt.Key) || jwt.Key.Length < 32
     || jwt.Key.Contains("change-me", StringComparison.OrdinalIgnoreCase)
     || jwt.Key.StartsWith("dev-only", StringComparison.OrdinalIgnoreCase)))
{
    throw new InvalidOperationException(
        "Refusing to start: the JWT signing key is missing, too short (<32 chars), or the development placeholder. " +
        "Set a strong Jwt:Key (32+ chars) via appsettings.Production.json, an environment variable, or user-secrets.");
}
builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.MapInboundClaims = false; // keep raw "sub"/"perm" claims
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwt.Issuer,
            ValidateAudience = true,
            ValidAudience = jwt.Audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Key)),
            // L3: pin the signing algorithm so nothing but HMAC-SHA256 is ever accepted (defence-in-depth
            // against alg-none / alg-confusion — already safe by config since only a symmetric key exists).
            ValidAlgorithms = new[] { SecurityAlgorithms.HmacSha256 },
            ValidateLifetime = true,
            // Don't grant the default 5-min grace on top of the token lifetime — a logged-out / disabled
            // user should lose access at expiry, not ~5 min later. The refresh path re-checks user status.
            ClockSkew = TimeSpan.Zero,
            RoleClaimType = ClaimTypes.Role,
            NameClaimType = "unique_name",
        };
    });
builder.Services.AddAuthorization(options =>
{
    // Fail-closed: any endpoint without an explicit [AllowAnonymous]/[Authorize]/[HasPermission] still
    // requires an authenticated user, so a future action that forgets its attribute is never public.
    options.FallbackPolicy = new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser().Build();
});
builder.Services.AddSingleton<Microsoft.AspNetCore.Authorization.IAuthorizationPolicyProvider, GRC.Web.Authorization.PermissionPolicyProvider>();
builder.Services.AddSingleton<Microsoft.AspNetCore.Authorization.IAuthorizationHandler, GRC.Web.Authorization.PermissionHandler>();

// CORS: wide-open only in Development. Elsewhere restrict to configured origins (Cors:AllowedOrigins).
// The SPA is served same-origin, so an empty list simply blocks cross-origin callers (same-origin still works).
var corsOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? Array.Empty<string>();
builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
{
    if (builder.Environment.IsDevelopment()) p.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod();
    else p.WithOrigins(corsOrigins).AllowAnyHeader().AllowAnyMethod();
}));

// Rate limiting — throttle the login endpoint per client IP (30/min) to blunt brute-force / credential-stuffing.
// Combined with the per-account lockout, repeated guessing is futile. All other endpoints are unlimited.
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
    {
        var path = ctx.Request.Path;
        var ip = ctx.Connection.RemoteIpAddress?.ToString() ?? "?";
        if (path.StartsWithSegments("/api/v1/auth/login", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/api/mobile/v1/auth/login", StringComparison.OrdinalIgnoreCase))
            return RateLimitPartition.GetFixedWindowLimiter("login:" + ip,
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
        // Anonymous token endpoints: throttle to stop a runaway loop / abuse, but generous enough
        // that a busy office behind one NAT IP (many tabs silently refreshing) isn't mass-logged-out.
        if (path.StartsWithSegments("/api/v1/auth/refresh", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/api/v1/auth/logout", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/api/mobile/v1/auth/refresh", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/api/mobile/v1/auth/logout", StringComparison.OrdinalIgnoreCase))
            return RateLimitPartition.GetFixedWindowLimiter("token:" + ip,
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
        // OTP verify + resend (L2): the per-challenge attempt cap already limits guessing, but add a per-IP
        // throttle so the second factor gets the same network-level protection as the password step.
        if (path.StartsWithSegments("/api/v1/auth/otp", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/api/mobile/v1/auth/otp", StringComparison.OrdinalIgnoreCase))
            return RateLimitPartition.GetFixedWindowLimiter("otp:" + ip,
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
        // Forgot-password (anonymous, email-bombing surface) — tight per-IP cap. The mobile route shares the
        // partition; it has NO CAPTCHA (no native Turnstile), so this cap is its primary bot control.
        if (path.StartsWithSegments("/api/v1/auth/forgot-password", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/api/mobile/v1/auth/forgot-password", StringComparison.OrdinalIgnoreCase))
            return RateLimitPartition.GetFixedWindowLimiter("forgot:" + ip,
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromMinutes(15), QueueLimit = 0 });
        // Anonymous mobile version check — one call per launch/foreground; cap enumeration/abuse.
        if (path.StartsWithSegments("/api/mobile/v1/version", StringComparison.OrdinalIgnoreCase))
            return RateLimitPartition.GetFixedWindowLimiter("mversion:" + ip,
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 60, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
        // Reset + validate — more generous so a user retrying their new password isn't blocked, still bounded.
        if (path.StartsWithSegments("/api/v1/auth/reset-password", StringComparison.OrdinalIgnoreCase))
            return RateLimitPartition.GetFixedWindowLimiter("reset:" + ip,
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(15), QueueLimit = 0 });
        // Public QR verify (L-1): anonymous by design, but cap per-IP so document ids can't be enumerated to
        // harvest doc numbers/statuses. Genuine QR scans are one-off, so a tight window is plenty.
        if (path.StartsWithSegments("/api/v1/verify", StringComparison.OrdinalIgnoreCase))
            return RateLimitPartition.GetFixedWindowLimiter("verify:" + ip,
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
        // Anonymous payment webhook (pentest F5): the gateway calls it, but so could anyone. Cap per-IP so it
        // can't be spammed with guessed PL-numbers to amplify outbound get-payment-status calls / enumerate links.
        if (path.StartsWithSegments("/api/v1/payment-links/webhook", StringComparison.OrdinalIgnoreCase))
            return RateLimitPartition.GetFixedWindowLimiter("payhook:" + ip,
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 60, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
        return RateLimitPartition.GetNoLimiter("unlimited");
    });
});

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo { Title = "G&R Enterprise ERP API", Version = "v1" });
    var scheme = new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" },
    };
    c.AddSecurityDefinition("Bearer", scheme);
    c.AddSecurityRequirement(new OpenApiSecurityRequirement { [scheme] = Array.Empty<string>() });
});

var app = builder.Build();

// ── Migrate + seed baseline data on startup ──
using (var scope = app.Services.CreateScope())
{
    var sp = scope.ServiceProvider;
    var db = sp.GetRequiredService<AppDbContext>();
    var pw = sp.GetRequiredService<IPasswordService>();
    var cfg = app.Configuration.GetSection("Seed");
    await DbSeeder.SeedAsync(db, pw,
        cfg["SuperAdminUserName"] ?? "admin",
        cfg["SuperAdminEmail"] ?? "admin@local",
        cfg["SuperAdminPassword"] ?? "ChangeMe!2026");

    // One-time: encrypt any SMTP password still stored in plaintext (from before at-rest encryption).
    // Idempotent — already-encrypted values (enc:v1:) are skipped. Best-effort: never block startup.
    try
    {
        var cipher = sp.GetRequiredService<ISecretCipher>();
        var profile = await db.Set<CompanyProfile>().OrderBy(x => x.Id).FirstOrDefaultAsync();
        if (profile is not null && !string.IsNullOrEmpty(profile.SmtpPassword) && !cipher.IsEncrypted(profile.SmtpPassword))
        {
            profile.SmtpPassword = cipher.Encrypt(profile.SmtpPassword);
            await db.SaveChangesAsync();
        }
    }
    catch (Exception ex) { app.Logger.LogWarning(ex, "SMTP password at-rest migration skipped."); }
}

// ── Pipeline ──
// Behind the Cloudflare Tunnel (cloudflared → localhost), force HTTPS and honor the forwarded scheme/IP.
// cloudflared sends X-Forwarded-Proto (the scheme the visitor used at Cloudflare's edge). If that's http,
// bounce to https here (belt-and-suspenders with Cloudflare "Always Use HTTPS"). This only triggers for
// tunneled traffic — direct localhost/dev access has no X-Forwarded-Proto header, so it's never redirected.
app.Use(async (ctx, next) =>
{
    if (string.Equals(ctx.Request.Headers["X-Forwarded-Proto"].FirstOrDefault(), "http", StringComparison.OrdinalIgnoreCase))
    {
        ctx.Response.Redirect($"https://{ctx.Request.Host}{ctx.Request.Path}{ctx.Request.QueryString}", permanent: true);
        return;
    }
    await next();
});
// Now make Request.Scheme/RemoteIp reflect the real edge values (so OIDC callbacks build https:// URLs,
// secure cookies are flagged, and audit logs record the visitor's IP not 127.0.0.1). Trust only loopback
// (the local tunnel/IIS), never a spoofed header from a direct caller.
var fwd = new Microsoft.AspNetCore.Builder.ForwardedHeadersOptions
{
    ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor | Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto,
};
fwd.KnownNetworks.Clear(); fwd.KnownProxies.Clear();
fwd.KnownProxies.Add(System.Net.IPAddress.Loopback);
fwd.KnownProxies.Add(System.Net.IPAddress.IPv6Loopback);
app.UseForwardedHeaders(fwd);

// Security response headers (defense-in-depth): anti-clickjacking, MIME-sniff block, referrer &
// permissions policy, and a Content-Security-Policy. Runs before static files so EVERY response
// (SPA shell, assets, APIs) carries them. CSP allows 'self' + Cloudflare Turnstile (login widget);
// 'unsafe-inline' is required because the SPA uses inline event handlers and style attributes.
app.Use(async (ctx, next) =>
{
    var h = ctx.Response.Headers;
    h["X-Frame-Options"] = "DENY";
    h["X-Content-Type-Options"] = "nosniff";
    h["Referrer-Policy"] = "strict-origin-when-cross-origin";
    h["Permissions-Policy"] = "geolocation=(), camera=(), microphone=(), payment=()";
    // HSTS — only over HTTPS (the origin behind Cloudflare sees https via forwarded proto; skipped on dev http).
    // 1 year. 'includeSubDomains'/'preload' are deliberately omitted — enable those at the Cloudflare edge once
    // every subdomain is confirmed HTTPS-only (they're a semi-permanent, domain-wide commitment).
    if (ctx.Request.IsHttps) h["Strict-Transport-Security"] = "max-age=31536000";
    h["Content-Security-Policy"] =
        "default-src 'self'; " +
        // gstatic hosts the Firebase (web push) SDK; challenges.cloudflare.com is the Turnstile widget.
        "script-src 'self' 'unsafe-inline' https://challenges.cloudflare.com https://www.gstatic.com; " +
        "style-src 'self' 'unsafe-inline'; " +
        // OpenStreetMap tiles power the Site Survey map (Leaflet itself is self-hosted under /vendor/leaflet).
        "img-src 'self' data: blob: https://tile.openstreetmap.org https://*.tile.openstreetmap.org; " +
        "font-src 'self' data:; " +
        // Firebase Cloud Messaging endpoints the web-push SDK talks to (token registration + delivery).
        // nominatim = reverse geocoding (pin → address); open-meteo = weather auto-fill — both keyless public APIs.
        "connect-src 'self' https://challenges.cloudflare.com https://www.gstatic.com https://fcmregistrations.googleapis.com https://firebaseinstallations.googleapis.com https://fcm.googleapis.com https://firebase.googleapis.com https://nominatim.openstreetmap.org https://api.open-meteo.com; " +
        "frame-src https://challenges.cloudflare.com; " +
        "worker-src 'self'; " +
        "frame-ancestors 'none'; " +
        "object-src 'none'; " +
        "base-uri 'self'; " +
        "form-action 'self'";
    await next();
});

app.UseSerilogRequestLogging();
// Map DB constraint violations (CHECK / unique / FK) to friendly 400/409 instead of a raw 500.
app.UseMiddleware<GRC.Web.Services.DbExceptionMiddleware>();
// Audit data egress (PDF renders, XLSX exports, file downloads) — one row per pull, best-effort.
app.UseMiddleware<GRC.Web.Services.EgressAuditMiddleware>();
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseDefaultFiles();
app.UseStaticFiles();

app.UseCors();
// Mobile facade feature gate: /api/mobile/* is a plain 404 until MobileApi:Enabled = true, so the code
// can ship to production dormant (config flip at go-live, no deploy).
app.UseMiddleware<GRC.Web.Services.MobileApiGateMiddleware>();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
// After auth: a token flagged "must change password" may only reach change-password / me / logout.
app.UseMiddleware<GRC.Web.Services.PasswordChangeGateMiddleware>();

app.MapControllers();
// Unknown /api/* paths → a clean JSON 404 instead of the SPA shell, so API clients get a proper error
// (not a 200 HTML page). Real controller routes have higher priority; only truly unmatched /api/* land here.
app.MapFallback("api/{**rest}", () => Results.Json(new { title = "Not Found", status = 404 }, statusCode: StatusCodes.Status404NotFound))
   .AllowAnonymous();
// Everything else (client-side routes) → the SPA shell, which hosts the login screen for anonymous users.
// Explicitly anonymous so it is exempt from the fail-closed FallbackPolicy above.
app.MapFallbackToFile("index.html").AllowAnonymous();

// Startup DB connect-gate (2026-07-16 outage: pool recycled while SQL was briefly unreachable →
// instant startup crash → rapid-fail kept the site stopped). Wait for SQL up to ~60s instead of
// dying; if still unreachable, START ANYWAY — requests fail cleanly (DbExceptionMiddleware) and
// the watchdog revives the pool once SQL returns, rather than rapid-fail latching the site off.
using (var gate = app.Services.CreateScope())
{
    var gdb = gate.ServiceProvider.GetRequiredService<GRC.Infrastructure.Persistence.AppDbContext>();
    for (var attempt = 1; attempt <= 12; attempt++)
    {
        try { if (await gdb.Database.CanConnectAsync()) break; }
        catch { /* transient — retry below */ }
        app.Logger.LogWarning("Startup: database not reachable yet (attempt {Attempt}/12) — retrying in 5s.", attempt);
        await Task.Delay(TimeSpan.FromSeconds(5));
    }
}

app.Run();
