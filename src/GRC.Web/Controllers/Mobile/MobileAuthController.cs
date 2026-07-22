using GRC.Application.Abstractions;
using GRC.Application.Common;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace GRC.Web.Controllers.Mobile;

/// <summary>
/// Mobile sign-in facade (Mobile App M1). SAME pipeline as the web login (IPasswordSignIn: status checks,
/// decoy hash, lockout counters, email OTP, audits) — only the TRANSPORT differs, because a native app
/// cannot use the SameSite=Strict path-scoped cookies:
///  · refresh + trusted-device tokens travel in the JSON body and live in the phone's Keystore/Keychain;
///  · every login names a DeviceId (install GUID) — sessions, Remember-Me and push hang off that device
///    row so it can be revoked remotely in one action;
///  · no Turnstile (browser widget): compensated by device registration, OTP on untrusted devices, the
///    per-IP rate-limit partitions and the account lockout (see MOBILE_APP_ARCHITECTURE.md §8.3).
/// The whole /api/mobile surface is dormant until MobileApi:Enabled = true (MobileApiGateMiddleware).
/// </summary>
[ApiController]
[Route("api/mobile/v1/auth")]
public class MobileAuthController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly IPasswordService _pw;
    private readonly IJwtTokenService _jwt;
    private readonly ICurrentUser _current;
    private readonly IRefreshTokenService _refresh;
    private readonly ILoginOtpService _otp;
    private readonly IPasswordSignIn _signin;
    private readonly IMobileDeviceService _devices;
    private readonly IPasswordResetService _reset;
    private readonly IPasswordHistoryService _history;
    private readonly IConfiguration _config;

    public MobileAuthController(IAppDbContext db, IPasswordService pw, IJwtTokenService jwt, ICurrentUser current,
        IRefreshTokenService refresh, ILoginOtpService otp, IPasswordSignIn signin, IMobileDeviceService devices,
        IPasswordResetService reset, IPasswordHistoryService history, IConfiguration config)
    {
        _db = db; _pw = pw; _jwt = jwt; _current = current; _refresh = refresh; _otp = otp;
        _signin = signin; _devices = devices; _reset = reset; _history = history; _config = config;
    }

    private string? ClientIp() => HttpContext.Connection.RemoteIpAddress?.ToString();
    private string UserAgent() => Request.Headers.UserAgent.ToString();

    public record DevicePayload(string? DeviceId, string? Platform, string? Model, string? OsVersion, string? AppVersion);
    public record MobileLoginRequest(string UserName, string Password, string? DeviceId, string? Platform,
        string? Model = null, string? OsVersion = null, string? AppVersion = null, string? TrustedDeviceToken = null);
    public record MobileOtpVerifyRequest(string? ChallengeToken, string? Code, bool RememberDevice, string? DeviceId,
        string? Platform, string? Model = null, string? OsVersion = null, string? AppVersion = null);
    public record MobileOtpResendRequest(string? ChallengeToken);
    public record MobileRefreshRequest(string? RefreshToken, string? DeviceId = null, string? AppVersion = null);
    public record MobileChangePasswordRequest(string CurrentPassword, string NewPassword, string? DeviceId = null);
    public record MobileForgotPasswordRequest(string? UserNameOrEmail);

    /// <summary>Validates + normalizes the device identity every mobile sign-in must carry.</summary>
    private static MobileDeviceInfo? DeviceOf(string? deviceId, string? platform, string? model, string? os, string? app)
    {
        deviceId = deviceId?.Trim();
        platform = platform?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(deviceId) || deviceId.Length is < 8 or > 64) return null;
        if (platform is not ("android" or "ios")) return null;
        static string? Cap(string? s, int n) => string.IsNullOrWhiteSpace(s) ? null : (s!.Length <= n ? s : s[..n]);
        return new MobileDeviceInfo(deviceId, platform, Cap(model, 128), Cap(os, 64), Cap(app, 32));
    }

    /// <summary>Everything a successful mobile sign-in returns — tokens in the BODY (stored in secure
    /// storage by the app), session chained to the device row.</summary>
    private async Task<object> IssueMobileSessionAsync(User user, MobileDeviceInfo device, CancellationToken ct)
    {
        await _devices.UpsertOnLoginAsync(user.Id, device, ClientIp(), ct);
        var (roles, permissions) = PasswordSignIn.Principal(user);
        var (token, expiresUtc) = _jwt.CreateAccessToken(user, roles, permissions);
        user.LastLoginUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        var refreshToken = await _refresh.IssueAsync(user.Id, ClientIp(), ct, device.DeviceId);
        return new
        {
            accessToken = token,
            expiresUtc,
            refreshToken,
            mustChangePassword = user.MustChangePassword,
            user = new { user.Id, user.UserName, user.FullName, user.Email, user.IsSuperAdmin, roles, permissions },
        };
    }

    [AllowAnonymous]
    [HttpPost("login")]
    public async Task<IActionResult> Login([FromBody] MobileLoginRequest req, CancellationToken ct)
    {
        var device = DeviceOf(req.DeviceId, req.Platform, req.Model, req.OsVersion, req.AppVersion);
        if (device is null)
            return BadRequest(new ProblemDetails { Title = "A valid device registration (deviceId + platform android/ios) is required.", Status = 400 });

        var r = await _signin.ExecuteAsync(req.UserName, req.Password, req.TrustedDeviceToken, ClientIp(), UserAgent(), ct);
        switch (r.Status)
        {
            case SignInStatus.InvalidCredentials:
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
        return Ok(await IssueMobileSessionAsync(r.User!, device, ct));
    }

    /// <summary>Anonymous: complete the sign-in with the emailed code. With RememberDevice a trusted-device
    /// token is returned in the body (Keystore/Keychain) so THIS install skips the OTP for the configured days.</summary>
    [AllowAnonymous]
    [HttpPost("otp/verify")]
    public async Task<IActionResult> OtpVerify([FromBody] MobileOtpVerifyRequest req, CancellationToken ct)
    {
        var device = DeviceOf(req.DeviceId, req.Platform, req.Model, req.OsVersion, req.AppVersion);
        if (device is null)
            return BadRequest(new ProblemDetails { Title = "A valid device registration (deviceId + platform android/ios) is required.", Status = 400 });

        var (status, userId, attemptsLeft) = await _otp.VerifyAsync(req?.ChallengeToken ?? "", req?.Code ?? "", ct);
        switch (status)
        {
            case OtpVerifyStatus.ExpiredOrUnknown:
                return BadRequest(new { title = "This verification code has expired — sign in again to get a new one.", status = 400, expired = true });
            case OtpVerifyStatus.AccountLocked:
                await _signin.WriteAuthAuditAsync("OtpFailed", userId, null, ClientIp(), UserAgent(), ct);
                await _signin.WriteAuthAuditAsync("AccountLocked", userId, null, ClientIp(), UserAgent(), ct);
                return Unauthorized(new ProblemDetails { Title = "Your account is locked after too many wrong verification codes. Try again in 15 minutes, or ask an administrator to unlock it.", Status = 401 });
            case OtpVerifyStatus.Invalid:
                await _signin.WriteAuthAuditAsync("OtpFailed", userId, null, ClientIp(), UserAgent(), ct);
                return BadRequest(new { title = $"That code isn’t right. {attemptsLeft} attempt(s) left.", status = 400, attemptsLeft });
        }

        var user = await _signin.LoadUserAsync(u => u.Id == userId, ct);
        if (user is null || user.Status != UserStatus.Active)
            return Unauthorized(new ProblemDetails { Title = "This account can’t sign in right now. Contact an administrator.", Status = 401 });

        await _signin.WriteAuthAuditAsync("OtpVerified", user.Id, null, ClientIp(), UserAgent(), ct);
        string? trustedDeviceToken = null;
        if (req!.RememberDevice)
        {
            var s = await _otp.SettingsAsync(ct);
            trustedDeviceToken = await _otp.IssueTrustedDeviceAsync(user.Id, ClientIp(), UserAgent(), s.RememberDays, ct, device.DeviceId);
            await _signin.WriteAuthAuditAsync("TrustedDeviceCreated", user.Id, null, ClientIp(), UserAgent(), ct);
            await _signin.WriteAuthAuditAsync("RememberMeEnabled", user.Id, null, ClientIp(), UserAgent(), ct);
        }
        await _signin.WriteAuthAuditAsync("Login", user.Id, null, ClientIp(), UserAgent(), ct);
        var session = await IssueMobileSessionAsync(user, device, ct);
        return trustedDeviceToken is null ? Ok(session) : Ok(new { session, trustedDeviceToken });
    }

    /// <summary>Anonymous: re-email a fresh code on the open challenge (resend-limited). Same semantics as web.</summary>
    [AllowAnonymous]
    [HttpPost("otp/resend")]
    public async Task<IActionResult> OtpResend([FromBody] MobileOtpResendRequest req, CancellationToken ct)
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

    /// <summary>Exchange a valid refresh token (from secure storage) for a fresh pair. Anonymous by design —
    /// the refresh token IS the credential. 409 = concurrent rotation, retry with the same token.</summary>
    [AllowAnonymous]
    [HttpPost("refresh")]
    public async Task<IActionResult> Refresh([FromBody] MobileRefreshRequest? req, CancellationToken ct)
    {
        var r = await _signin.RefreshAsync(req?.RefreshToken ?? "", ClientIp(), ct);
        if (r.Status == RefreshStatus.Retry)
            return StatusCode(409, new ProblemDetails { Title = r.Title, Status = 409 });
        if (r.Status == RefreshStatus.SignedOut)
            return Unauthorized(new ProblemDetails { Title = r.Title, Status = 401 });

        if (!string.IsNullOrWhiteSpace(req?.DeviceId))
            await _devices.TouchAsync(req!.DeviceId!, req.AppVersion, ct);   // heartbeat: LastSeen + app version

        var user = r.User!;
        var (roles, permissions) = PasswordSignIn.Principal(user);
        var (token, expiresUtc) = _jwt.CreateAccessToken(user, roles, permissions);
        return Ok(new
        {
            accessToken = token,
            expiresUtc,
            refreshToken = r.NewRawToken,   // replaces the stored one (rotation)
            user = new { user.Id, user.UserName, user.FullName, user.Email, user.IsSuperAdmin, roles, permissions },
        });
    }

    /// <summary>Revoke the refresh token server-side (real logout). Possessing the token is enough to retire it.</summary>
    [AllowAnonymous]
    [HttpPost("logout")]
    public async Task<IActionResult> Logout([FromBody] MobileRefreshRequest? req, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(req?.RefreshToken))
            await _refresh.RevokeAsync(req!.RefreshToken!, ClientIp(), "logout", ct);
        if (_current.UserId is { } uid)
            await _signin.WriteAuthAuditAsync("Logout", uid, null, ClientIp(), UserAgent(), ct);
        return NoContent();
    }

    [Authorize]
    [HttpGet("me")]
    public async Task<IActionResult> Me(CancellationToken ct)
    {
        if (_current.UserId is not { } id) return Unauthorized();
        var user = await _signin.LoadUserAsync(u => u.Id == id, ct);
        if (user is null) return Unauthorized();
        var (roles, permissions) = PasswordSignIn.Principal(user);
        return Ok(new { user.Id, user.UserName, user.FullName, user.Email, user.IsSuperAdmin,
            mustChangePassword = user.MustChangePassword, roles, permissions });
    }

    /// <summary>Self-service password change — same rules as web (re-auth, policy, history, revoke-everything),
    /// but the fresh session pair returns in the BODY and stays chained to this device.</summary>
    [Authorize]
    [HttpPost("change-password")]
    public async Task<IActionResult> ChangePassword([FromBody] MobileChangePasswordRequest req, CancellationToken ct)
    {
        if (_current.UserId is not { } id) return Unauthorized();
        var user = await _signin.LoadUserAsync(u => u.Id == id, ct);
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
        // End every existing session + Remember-Me everywhere, then reissue for THIS device so it stays signed in.
        await _refresh.RevokeAllForUserAsync(user.Id, ClientIp(), "password-changed", ct);
        await _otp.RevokeAllTrustedAsync(user.Id, "password-changed", ct);
        var (roles, permissions) = PasswordSignIn.Principal(user);
        var (token, expiresUtc) = _jwt.CreateAccessToken(user, roles, permissions);
        var refreshToken = await _refresh.IssueAsync(user.Id, ClientIp(), ct, req.DeviceId?.Trim());
        return Ok(new
        {
            accessToken = token, expiresUtc, refreshToken,
            user = new { user.Id, user.UserName, user.FullName, user.Email, user.IsSuperAdmin, roles, permissions },
        });
    }

    /// <summary>Anonymous: start self-service recovery. No Turnstile on mobile — compensated by the tight
    /// per-IP rate limit; ALWAYS the same generic response so accounts can't be probed. The emailed reset
    /// link opens the web SPA (correct for password recovery — it works even when the app can't sign in).</summary>
    [AllowAnonymous]
    [HttpPost("forgot-password")]
    public async Task<IActionResult> ForgotPassword([FromBody] MobileForgotPasswordRequest req, CancellationToken ct)
    {
        var generic = Ok(new { message = "If the account exists, password recovery instructions have been sent." });
        var idn = req?.UserNameOrEmail?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(idn)) return generic;

        var user = await _db.Set<User>().FirstOrDefaultAsync(u => u.UserName == idn || u.Email == idn, ct);
        if (user is null || user.Status == UserStatus.Disabled || string.IsNullOrWhiteSpace(user.Email))
        {
            await _signin.WriteAuthAuditAsync("PasswordResetRequested", user?.Id, idn, ClientIp(), UserAgent(), ct);
            return generic;   // identical response either way — no account-existence leak
        }
        await _reset.IssueAndSendAsync(user, PublicBaseUrl(), ClientIp(), "SelfService", ct);
        await _signin.WriteAuthAuditAsync("PasswordResetSent", user.Id, null, ClientIp(), UserAgent(), ct);
        return generic;
    }

    private string PublicBaseUrl()
    {
        var configured = _config["App:PublicBaseUrl"];
        return string.IsNullOrWhiteSpace(configured) ? $"{Request.Scheme}://{Request.Host}" : configured.TrimEnd('/');
    }
}
