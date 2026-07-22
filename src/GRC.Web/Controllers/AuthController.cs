using GRC.Application.Abstractions;
using GRC.Application.Common;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace GRC.Web.Controllers;

[ApiController]
[Route("api/v1/auth")]
public class AuthController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly IPasswordService _pw;
    private readonly IJwtTokenService _jwt;
    private readonly ICurrentUser _current;
    private readonly IRefreshTokenService _refresh;
    private readonly ITurnstileVerifier _turnstile;
    private readonly IPasswordResetService _reset;
    private readonly IPasswordHistoryService _history;
    private readonly IEmailSender _email;
    private readonly ILoginOtpService _otp;
    private readonly IConfiguration _config;
    private readonly IPasswordSignIn _signin;
    private readonly int _refreshDays;

    public AuthController(IAppDbContext db, IPasswordService pw, IJwtTokenService jwt, ICurrentUser current, IRefreshTokenService refresh,
        ITurnstileVerifier turnstile, IPasswordResetService reset, IPasswordHistoryService history, IEmailSender email, ILoginOtpService otp, IConfiguration config, IOptions<JwtSettings> jwtOpts, IPasswordSignIn signin)
    {
        _signin = signin;
        _db = db;
        _pw = pw;
        _jwt = jwt;
        _current = current;
        _refresh = refresh;
        _turnstile = turnstile;
        _reset = reset;
        _history = history;
        _email = email;
        _otp = otp;
        _config = config;
        _refreshDays = jwtOpts.Value.RefreshTokenDays;
    }

    // Base URL for links inside emails (reset link, "password changed" notice). Behind the Cloudflare Tunnel,
    // Request.Host can resolve to the localhost origin — so in Production we use the configured public URL
    // (App:PublicBaseUrl). On dev that key is absent, so it falls back to the actual request host (localhost:5050).
    private string PublicBaseUrl()
    {
        var configured = _config["App:PublicBaseUrl"];
        return string.IsNullOrWhiteSpace(configured) ? $"{Request.Scheme}://{Request.Host}" : configured.TrimEnd('/');
    }

    public record LoginRequest(string UserName, string Password, string? CaptchaToken = null);
    // RefreshToken is optional: the current SPA sends none (the token rides in the HttpOnly cookie); a value
    // is only present for legacy/migration clients. Nullable so a body of "{}" passes model validation.
    public record RefreshRequest(string? RefreshToken = null);

    private string? ClientIp() => HttpContext.Connection.RemoteIpAddress?.ToString();

    /// <summary>Records a security-relevant auth event (login / failed login / lockout / logout) with IP + device.</summary>
    private async Task WriteAuthAuditAsync(string action, long? uid, string? attemptedUser, CancellationToken ct)
    {
        _db.Set<AuditLog>().Add(new AuditLog
        {
            UserId = uid, Module = "Auth", Action = action, EntityType = "User",
            EntityId = uid?.ToString() ?? "", WhenUtc = DateTime.UtcNow,
            IpAddress = ClientIp(), UserAgent = Request.Headers.UserAgent.ToString(),
            AfterJson = attemptedUser is null ? null : System.Text.Json.JsonSerializer.Serialize(new { attemptedUser }),
        });
        await _db.SaveChangesAsync(ct);
    }

    private static (List<string> roles, List<string> permissions) Principal(User user)
    {
        var roles = user.UserRoles.Where(ur => ur.Role != null).Select(ur => ur.Role!.Name).Distinct().ToList();
        var permissions = user.UserRoles.Where(ur => ur.Role != null)
            .SelectMany(ur => ur.Role!.RolePermissions)
            .Where(rp => rp.Level != PermissionAction.NoAccess && rp.Permission != null)
            .Select(rp => rp.Permission!.Code).Distinct().ToList();
        return (roles, permissions);
    }

    private Task<User?> LoadUserAsync(System.Linq.Expressions.Expression<Func<User, bool>> predicate, CancellationToken ct) =>
        _db.Set<User>()
            .Include(u => u.UserRoles).ThenInclude(ur => ur.Role!)
                .ThenInclude(r => r.RolePermissions).ThenInclude(rp => rp.Permission!)
            .FirstOrDefaultAsync(predicate, ct);

    /// <summary>Public: tells the login page whether Turnstile is on and whether to show the widget up-front
    /// (captchaAlways) or only after failed attempts. No secrets returned.</summary>
    [AllowAnonymous]
    [HttpGet("security-config")]
    public async Task<IActionResult> SecurityConfig(CancellationToken ct)
    {
        var s = await _turnstile.SettingsAsync(ct);
        var o = await _otp.SettingsAsync(ct);
        return Ok(new
        {
            turnstileEnabled = s.Enabled, siteKey = s.SiteKey, captchaAlways = s.Enabled && s.FailThreshold <= 0,
            otpEnabled = o.Enabled, rememberDays = o.RememberDays,   // login page: show OTP UI + the Remember-Me checkbox
        });
    }

    /// <summary>Everything a successful sign-in returns (password login, OTP verify, refresh reuse this).</summary>
    private async Task<object> IssueSessionAsync(User user, CancellationToken ct)
    {
        var (roles, permissions) = Principal(user);
        var (token, expiresUtc) = _jwt.CreateAccessToken(user, roles, permissions);
        user.LastLoginUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        var refreshToken = await _refresh.IssueAsync(user.Id, ClientIp(), ct);
        AuthCookies.SetRefresh(Response, refreshToken, _refreshDays, Request.IsHttps);
        return new
        {
            accessToken = token,
            expiresUtc,
            mustChangePassword = user.MustChangePassword,
            user = new { user.Id, user.UserName, user.FullName, user.Email, user.IsSuperAdmin, roles, permissions },
        };
    }

    [AllowAnonymous]
    [HttpPost("login")]
    public async Task<IActionResult> Login([FromBody] LoginRequest req, CancellationToken ct)
    {
        // ── Risk-based bot protection (Cloudflare Turnstile). Verified SERVER-SIDE. Required when Turnstile is
        //    enabled AND (threshold is 0 = always, OR this account already has ≥ threshold failed sign-ins). A
        //    missing/invalid/expired token is rejected here, before the password is ever checked. ──
        var ts = await _turnstile.SettingsAsync(ct);
        var acct = await _db.Set<User>().AsNoTracking().Where(u => u.UserName == req.UserName)
            .Select(u => new { u.Id, u.FailedLoginCount }).FirstOrDefaultAsync(ct);
        var captchaRequired = ts.Enabled && (ts.FailThreshold <= 0 || (acct?.FailedLoginCount ?? 0) >= ts.FailThreshold);
        if (captchaRequired)
        {
            var cap = await _turnstile.VerifyAsync(req.CaptchaToken, ClientIp(), ct);
            if (!cap.Ok)
            {
                await WriteAuthAuditAsync("CaptchaFailed", acct?.Id, req.UserName, ct);
                return BadRequest(new { title = cap.Error ?? "Please complete the security check.", status = 400, captchaRequired = true });
            }
            await WriteAuthAuditAsync("CaptchaPassed", acct?.Id, null, ct);
        }

        // Shared pipeline (status checks, decoy hash, lockout counters, OTP-vs-trusted-device, audits) —
        // one rule set for web and mobile; only the transport below differs.
        var r = await _signin.ExecuteAsync(req.UserName, req.Password, AuthCookies.ReadTrusted(Request),
            ClientIp(), Request.Headers.UserAgent.ToString(), ct);
        switch (r.Status)
        {
            case SignInStatus.InvalidCredentials:
                // Tell the login page to show the security check from now on (risk escalated past the threshold).
                var nowRequires = ts.Enabled && (ts.FailThreshold <= 0 || r.FailedCount >= ts.FailThreshold);
                return Unauthorized(new { title = r.Title, status = 401, captchaRequired = nowRequires });
            case SignInStatus.Disabled:
            case SignInStatus.Locked:
                return Unauthorized(new ProblemDetails { Title = r.Title, Status = 401 });
            case SignInStatus.OtpDeliveryFailed:
                return StatusCode(503, new ProblemDetails { Title = r.Title, Status = 503 });
            case SignInStatus.OtpRequired:
                var ch = r.Challenge!;
                return Ok(new
                {
                    requiresOtp = true,
                    challengeToken = ch.ChallengeToken,
                    maskedEmail = ch.MaskedEmail,
                    expiryMinutes = ch.ExpiryMinutes,
                    resendsLeft = ch.ResendsLeft,
                });
        }

        // The refresh token lives ONLY in an HttpOnly cookie (never in the JSON body / localStorage),
        // so XSS can't read it. The SPA keeps just the short-lived access token.
        return Ok(await IssueSessionAsync(r.User!, ct));
    }

    // ═══════════════════════ Login OTP verification + Remember-Me ═══════════════════════

    public record OtpVerifyRequest(string? ChallengeToken, string? Code, bool RememberMe = false);
    public record OtpResendRequest(string? ChallengeToken);

    /// <summary>Anonymous: complete the sign-in with the emailed code. On success the full session is issued;
    /// with RememberMe a trusted-device cookie lets this browser skip the OTP for the configured days.</summary>
    [AllowAnonymous]
    [HttpPost("otp/verify")]
    public async Task<IActionResult> OtpVerify([FromBody] OtpVerifyRequest req, CancellationToken ct)
    {
        var (status, userId, attemptsLeft) = await _otp.VerifyAsync(req?.ChallengeToken ?? "", req?.Code ?? "", ct);
        switch (status)
        {
            case OtpVerifyStatus.ExpiredOrUnknown:
                return BadRequest(new { title = "This verification code has expired — sign in again to get a new one.", status = 400, expired = true });
            case OtpVerifyStatus.AccountLocked:
                await WriteAuthAuditAsync("OtpFailed", userId, null, ct);
                await WriteAuthAuditAsync("AccountLocked", userId, null, ct);
                return Unauthorized(new ProblemDetails { Title = "Your account is locked after too many wrong verification codes. Try again in 15 minutes, or ask an administrator to unlock it.", Status = 401 });
            case OtpVerifyStatus.Invalid:
                await WriteAuthAuditAsync("OtpFailed", userId, null, ct);
                return BadRequest(new { title = $"That code isn’t right. {attemptsLeft} attempt(s) left.", status = 400, attemptsLeft });
        }

        var user = await LoadUserAsync(u => u.Id == userId, ct);
        if (user is null || user.Status != UserStatus.Active)
            return Unauthorized(new ProblemDetails { Title = "This account can’t sign in right now. Contact an administrator.", Status = 401 });

        await WriteAuthAuditAsync("OtpVerified", user.Id, null, ct);
        if (req!.RememberMe)
        {
            var s = await _otp.SettingsAsync(ct);
            var raw = await _otp.IssueTrustedDeviceAsync(user.Id, ClientIp(), Request.Headers.UserAgent.ToString(), s.RememberDays, ct);
            AuthCookies.SetTrusted(Response, raw, s.RememberDays, Request.IsHttps);
            await WriteAuthAuditAsync("TrustedDeviceCreated", user.Id, null, ct);
            await WriteAuthAuditAsync("RememberMeEnabled", user.Id, null, ct);
        }
        await WriteAuthAuditAsync("Login", user.Id, null, ct);
        return Ok(await IssueSessionAsync(user, ct));
    }

    /// <summary>Anonymous: re-email a fresh code on the open challenge (resend-limited).</summary>
    [AllowAnonymous]
    [HttpPost("otp/resend")]
    public async Task<IActionResult> OtpResend([FromBody] OtpResendRequest req, CancellationToken ct)
    {
        var (status, info) = await _otp.ResendAsync(req?.ChallengeToken ?? "", ct);
        return status switch
        {
            OtpResendStatus.Ok => Ok(new { resent = true, maskedEmail = info!.MaskedEmail, expiryMinutes = info.ExpiryMinutes, resendsLeft = info.ResendsLeft }),
            OtpResendStatus.LimitReached => BadRequest(new ProblemDetails { Title = "Resend limit reached — sign in again to start over.", Status = 400 }),
            OtpResendStatus.DeliveryFailed => StatusCode(503, new ProblemDetails { Title = "The code could not be emailed. Try again, or contact your administrator.", Status = 503 }),
            _ => BadRequest(new ProblemDetails { Title = "This sign-in attempt has expired — sign in again.", Status = 400 }),
        };
    }

    // ═══════════════════════ My trusted devices (Remember-Me management) ═══════════════════════

    [Authorize]
    [HttpGet("trusted-devices")]
    public async Task<IActionResult> TrustedDevices(CancellationToken ct)
    {
        if (_current.UserId is not { } uid) return Unauthorized();
        var currentHash = AuthCookies.ReadTrusted(Request) is { } raw
            ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(raw))) : null;
        var rows = await _db.Set<TrustedDevice>().AsNoTracking()
            .Where(d => d.UserId == uid && d.RevokedAtUtc == null && d.ExpiresUtc > DateTime.UtcNow)
            .OrderByDescending(d => d.LastUsedUtc ?? d.CreatedUtc)
            .Select(d => new { d.Id, d.DeviceName, d.Ip, d.CreatedUtc, d.ExpiresUtc, d.LastUsedUtc, isCurrent = d.TokenHash == currentHash })
            .ToListAsync(ct);
        return Ok(new { data = rows });
    }

    [Authorize]
    [HttpDelete("trusted-devices/{id:long}")]
    public async Task<IActionResult> RemoveTrustedDevice(long id, CancellationToken ct)
    {
        if (_current.UserId is not { } uid) return Unauthorized();
        var d = await _db.Set<TrustedDevice>().FirstOrDefaultAsync(x => x.Id == id && x.UserId == uid && x.RevokedAtUtc == null, ct);
        if (d is null) return NotFound();
        d.RevokedAtUtc = DateTime.UtcNow; d.RevokedReason = "user-removed";
        await _db.SaveChangesAsync(ct);
        await WriteAuthAuditAsync("TrustedDeviceRemoved", uid, null, ct);
        return NoContent();
    }

    [Authorize]
    [HttpPost("trusted-devices/revoke-all")]
    public async Task<IActionResult> RevokeAllTrustedDevices(CancellationToken ct)
    {
        if (_current.UserId is not { } uid) return Unauthorized();
        var n = await _otp.RevokeAllTrustedAsync(uid, "user-revoked-all", ct);
        AuthCookies.ClearTrusted(Response, Request.IsHttps);
        await WriteAuthAuditAsync("TrustedDeviceRemoved", uid, null, ct);
        return Ok(new { revoked = n });
    }

    /// <summary>Exchange a valid refresh token for a fresh access token + a rotated refresh token.
    /// Anonymous by design (the access token may already be expired); the refresh token is the credential.
    /// The token comes from the HttpOnly cookie (body is only a migration fallback for pre-cookie clients).</summary>
    [AllowAnonymous]
    [HttpPost("refresh")]
    public async Task<IActionResult> Refresh([FromBody] RefreshRequest? req, CancellationToken ct)
    {
        var raw = AuthCookies.Read(Request, req?.RefreshToken);
        // Shared rotate-and-recheck-user policy (rotation race → retry; disabled → family revoked;
        // transient lock → only the just-minted token revoked). Same pipeline as the mobile app.
        var r = await _signin.RefreshAsync(raw, ClientIp(), ct);
        // A concurrent refresh already rotated this token (benign race) — tell the client to retry, NOT to
        // log out. 409 lets the SPA adopt the sibling-rotated cookie instead of treating it as a dead session.
        if (r.Status == RefreshStatus.Retry)
            return StatusCode(409, new ProblemDetails { Title = r.Title, Status = 409 });
        if (r.Status == RefreshStatus.SignedOut)
        {
            AuthCookies.Clear(Response, Request.IsHttps);
            return Unauthorized(new ProblemDetails { Title = r.Title, Status = 401 });
        }

        var user = r.User!;
        var (roles, permissions) = Principal(user);
        var (token, expiresUtc) = _jwt.CreateAccessToken(user, roles, permissions);
        // Rotate the cookie to the freshly minted refresh token.
        AuthCookies.SetRefresh(Response, r.NewRawToken!, _refreshDays, Request.IsHttps);

        return Ok(new
        {
            accessToken = token,
            expiresUtc,
            user = new { user.Id, user.UserName, user.FullName, user.Email, user.IsSuperAdmin, roles, permissions },
        });
    }

    /// <summary>Revoke the refresh token server-side (real logout) and clear the cookie. Anonymous:
    /// possessing the token (via the cookie) is enough to retire it.</summary>
    [AllowAnonymous]
    [HttpPost("logout")]
    public async Task<IActionResult> Logout([FromBody] RefreshRequest? req, CancellationToken ct)
    {
        var raw = AuthCookies.Read(Request, req?.RefreshToken);
        if (!string.IsNullOrWhiteSpace(raw))
            await _refresh.RevokeAsync(raw, ClientIp(), "logout", ct);
        AuthCookies.Clear(Response, Request.IsHttps);
        if (_current.UserId is { } uid) await WriteAuthAuditAsync("Logout", uid, null, ct);
        return NoContent();
    }

    public record ChangePasswordRequest(string CurrentPassword, string NewPassword);

    /// <summary>Self-service password change: re-authenticate with the current password, enforce the policy,
    /// then revoke every other session and hand THIS client a fresh token pair.</summary>
    [Authorize]
    [HttpPost("change-password")]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest req, CancellationToken ct)
    {
        var id = _current.UserId;
        if (id is null) return Unauthorized();
        var user = await LoadUserAsync(u => u.Id == id, ct);
        if (user is null) return Unauthorized();
        if (!_pw.Verify(user.PasswordHash, req?.CurrentPassword ?? ""))
            return BadRequest(new ProblemDetails { Title = "Your current password is incorrect.", Status = 400 });
        if (await PasswordPolicy.ValidateAsync(_db, req!.NewPassword, user.UserName, ct) is { } pwErr)
            return BadRequest(new ProblemDetails { Title = pwErr, Status = 400 });
        if (await _history.IsReusedAsync(user.Id, req.NewPassword, ct))
            return BadRequest(new ProblemDetails { Title = "You can’t reuse one of your recent passwords. Choose a new one.", Status = 400 });

        user.PasswordHash = _pw.Hash(req.NewPassword);
        user.PasswordChangedUtc = DateTime.UtcNow;
        user.MustChangePassword = false;
        await _db.SaveChangesAsync(ct);
        await _history.RecordAsync(user.Id, user.PasswordHash, ct);
        await _signin.NotifyPasswordChangedAsync(user, PublicBaseUrl(), ct);
        // End every existing session (other devices), then reissue for the current client so it stays signed in.
        await _refresh.RevokeAllForUserAsync(user.Id, ClientIp(), "password-changed", ct);
        // Security rule: a password change invalidates Remember-Me — the next login on every device needs the OTP again.
        await _otp.RevokeAllTrustedAsync(user.Id, "password-changed", ct);
        AuthCookies.ClearTrusted(Response, Request.IsHttps);
        var (roles, permissions) = Principal(user);
        var (token, expiresUtc) = _jwt.CreateAccessToken(user, roles, permissions);
        var refreshToken = await _refresh.IssueAsync(user.Id, ClientIp(), ct);
        AuthCookies.SetRefresh(Response, refreshToken, _refreshDays, Request.IsHttps);
        return Ok(new
        {
            accessToken = token, expiresUtc,
            user = new { user.Id, user.UserName, user.FullName, user.Email, user.IsSuperAdmin, roles, permissions },
        });
    }

    [Authorize]
    [HttpGet("me")]
    public async Task<IActionResult> Me(CancellationToken ct)
    {
        var id = _current.UserId;
        if (id is null) return Unauthorized();

        var user = await LoadUserAsync(u => u.Id == id, ct);
        if (user is null) return Unauthorized();

        var (roles, permissions) = Principal(user);
        return Ok(new { user.Id, user.UserName, user.FullName, user.Email, user.IsSuperAdmin, roles, permissions });
    }

    // ═══════════════════════ Password recovery (forgot / reset) ═══════════════════════

    public record ForgotPasswordRequest(string? UserNameOrEmail, string? CaptchaToken = null);
    public record ResetPasswordRequest(string? Token, string? NewPassword);

    /// <summary>Anonymous: start self-service recovery. Turnstile-gated + rate-limited; ALWAYS returns the same
    /// generic message so it can't be used to probe which accounts exist.</summary>
    [AllowAnonymous]
    [HttpPost("forgot-password")]
    public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordRequest req, CancellationToken ct)
    {
        var ts = await _turnstile.SettingsAsync(ct);
        if (ts.Enabled)
        {
            var cap = await _turnstile.VerifyAsync(req?.CaptchaToken, ClientIp(), ct);
            if (!cap.Ok) return BadRequest(new { title = cap.Error ?? "Please complete the security check.", status = 400, captchaRequired = true });
        }
        var generic = Ok(new { message = "If the account exists, password recovery instructions have been sent." });
        var idn = req?.UserNameOrEmail?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(idn)) return generic;

        var user = await _db.Set<User>().FirstOrDefaultAsync(u => u.UserName == idn || u.Email == idn, ct);
        // Eligible: exists, not disabled, has an email. Locked accounts CAN reset (a successful reset unlocks them).
        if (user is null || user.Status == UserStatus.Disabled || string.IsNullOrWhiteSpace(user.Email))
        {
            await WriteAuthAuditAsync("PasswordResetRequested", user?.Id, idn, ct);
            return generic;   // identical response either way — no account-existence leak
        }
        await _reset.IssueAndSendAsync(user, PublicBaseUrl(), ClientIp(), "SelfService", ct);
        await WriteAuthAuditAsync("PasswordResetSent", user.Id, null, ct);
        return generic;
    }

    /// <summary>Anonymous: lets the reset screen check a link is still valid before showing the form.</summary>
    [AllowAnonymous]
    [HttpGet("reset-password/validate")]
    public async Task<IActionResult> ValidateResetToken([FromQuery] string? token, CancellationToken ct)
        => Ok(new { valid = await _reset.ValidateAsync(token ?? "", ct) is not null });

    /// <summary>Anonymous: set a new password using a valid single-use reset token.</summary>
    [AllowAnonymous]
    [HttpPost("reset-password")]
    public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordRequest req, CancellationToken ct)
    {
        var uid = await _reset.ValidateAsync(req?.Token ?? "", ct);   // check first so a policy failure doesn't burn the token
        if (uid is null) return BadRequest(new ProblemDetails { Title = "This reset link is invalid or has expired. Please request a new one.", Status = 400 });
        var user = await LoadUserAsync(u => u.Id == uid, ct);
        if (user is null || user.Status == UserStatus.Disabled)
            return BadRequest(new ProblemDetails { Title = "This account can’t be reset. Contact an administrator.", Status = 400 });

        if (await PasswordPolicy.ValidateAsync(_db, req!.NewPassword, user.UserName, ct) is { } pwErr)
            return BadRequest(new ProblemDetails { Title = pwErr, Status = 400 });
        if (await _history.IsReusedAsync(user.Id, req.NewPassword!, ct))
            return BadRequest(new ProblemDetails { Title = "You can’t reuse one of your recent passwords. Choose a new one.", Status = 400 });

        var consumed = await _reset.ConsumeAsync(req.Token!, ClientIp(), ct);   // single-use claim (double-submit safe)
        if (consumed is null) return BadRequest(new ProblemDetails { Title = "This reset link was already used or expired. Please request a new one.", Status = 400 });

        user.PasswordHash = _pw.Hash(req.NewPassword!);
        user.PasswordChangedUtc = DateTime.UtcNow;
        user.MustChangePassword = false;
        user.Status = UserStatus.Active; user.FailedLoginCount = 0; user.LockedUntilUtc = null;   // a successful reset clears any lockout
        await _db.SaveChangesAsync(ct);
        await _history.RecordAsync(user.Id, user.PasswordHash, ct);
        await _refresh.RevokeAllForUserAsync(user.Id, ClientIp(), "password-reset", ct);   // kill any existing (possibly attacker) session
        await _otp.RevokeAllTrustedAsync(user.Id, "password-reset", ct);                   // Remember-Me dies with the old password
        await WriteAuthAuditAsync("PasswordReset", user.Id, null, ct);
        await _signin.NotifyPasswordChangedAsync(user, PublicBaseUrl(), ct);
        return Ok(new { ok = true });
    }
}
