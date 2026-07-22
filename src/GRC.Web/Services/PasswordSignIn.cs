using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Services;

public enum SignInStatus { InvalidCredentials, Disabled, Locked, OtpRequired, OtpDeliveryFailed, Success }

/// <summary><see cref="FailedCount"/> is the account's failed-login counter AFTER this attempt (drives the
/// web login page's risk-based CAPTCHA). <see cref="Title"/> is the user-facing error for failure states.</summary>
public sealed record SignInResult(SignInStatus Status, User? User = null, OtpChallengeInfo? Challenge = null, int FailedCount = 0, string? Title = null);

public enum RefreshStatus { Retry, SignedOut, Ok }

/// <summary>Outcome of a refresh-token exchange incl. the user-status policy checks. On SignedOut the
/// caller must drop its stored token (web: clear the cookie); Title carries the user-facing message.</summary>
public sealed record RefreshOutcome(RefreshStatus Status, string? Title = null, User? User = null, string? NewRawToken = null);

/// <summary>
/// The SHARED password sign-in pipeline (Mobile App M1): everything between "credentials received" and
/// "session may be issued" — account status + auto-unlock, anti-enumeration decoy hash, failed-count
/// lockout, email-OTP challenge vs trusted-device skip, and the auth audit trail. Extracted verbatim from
/// AuthController.Login so the web SPA and the mobile app enforce ONE rule set; only transport differs
/// (web: Turnstile pre-check + HttpOnly cookies · mobile: device registration + body tokens).
/// <see cref="RefreshAsync"/> is the same idea for the rotate-and-recheck-user policy of /refresh.
/// </summary>
public interface IPasswordSignIn
{
    Task<SignInResult> ExecuteAsync(string userName, string? password, string? trustedDeviceToken, string? ip, string? userAgent, CancellationToken ct = default);
    Task<RefreshOutcome> RefreshAsync(string rawToken, string? ip, CancellationToken ct = default);
    /// <summary>Loads a user with roles→permissions for token issuance.</summary>
    Task<User?> LoadUserAsync(System.Linq.Expressions.Expression<Func<User, bool>> predicate, CancellationToken ct = default);
    /// <summary>Security-relevant auth event with IP + device (same rows AuthController writes).</summary>
    Task WriteAuthAuditAsync(string action, long? uid, string? attemptedUser, string? ip, string? userAgent, CancellationToken ct = default);
    /// <summary>In-app bell + best-effort security email confirming a password change/reset ("if this wasn't you…").</summary>
    Task NotifyPasswordChangedAsync(User user, string publicBaseUrl, CancellationToken ct = default);
}

public sealed class PasswordSignIn : IPasswordSignIn
{
    private readonly IAppDbContext _db;
    private readonly IPasswordService _pw;
    private readonly ILoginOtpService _otp;
    private readonly IRefreshTokenService _refresh;
    private readonly IEmailSender _email;

    public PasswordSignIn(IAppDbContext db, IPasswordService pw, ILoginOtpService otp, IRefreshTokenService refresh, IEmailSender email)
    { _db = db; _pw = pw; _otp = otp; _refresh = refresh; _email = email; }

    /// <summary>Roles + permission codes for JWT claims (identical to AuthController.Principal).</summary>
    public static (List<string> roles, List<string> permissions) Principal(User user)
    {
        var roles = user.UserRoles.Where(ur => ur.Role != null).Select(ur => ur.Role!.Name).Distinct().ToList();
        var permissions = user.UserRoles.Where(ur => ur.Role != null)
            .SelectMany(ur => ur.Role!.RolePermissions)
            .Where(rp => rp.Level != PermissionAction.NoAccess && rp.Permission != null)
            .Select(rp => rp.Permission!.Code).Distinct().ToList();
        return (roles, permissions);
    }

    public Task<User?> LoadUserAsync(System.Linq.Expressions.Expression<Func<User, bool>> predicate, CancellationToken ct = default) =>
        _db.Set<User>()
            .Include(u => u.UserRoles).ThenInclude(ur => ur.Role!)
                .ThenInclude(r => r.RolePermissions).ThenInclude(rp => rp.Permission!)
            .FirstOrDefaultAsync(predicate, ct);

    public async Task WriteAuthAuditAsync(string action, long? uid, string? attemptedUser, string? ip, string? userAgent, CancellationToken ct = default)
    {
        _db.Set<AuditLog>().Add(new AuditLog
        {
            UserId = uid, Module = "Auth", Action = action, EntityType = "User",
            EntityId = uid?.ToString() ?? "", WhenUtc = DateTime.UtcNow,
            IpAddress = ip, UserAgent = userAgent,
            AfterJson = attemptedUser is null ? null : System.Text.Json.JsonSerializer.Serialize(new { attemptedUser }),
        });
        await _db.SaveChangesAsync(ct);
    }

    // L1 (anti-enumeration): a valid PBKDF2 hash of a throwaway value — unknown user costs the same time
    // as a wrong password (no timing oracle). Same decoy AuthController used before the extraction.
    private static string? _decoyHash;
    private string DecoyHash => _decoyHash ??= _pw.Hash("decoy$not-a-real-account$do-not-use");

    public async Task<SignInResult> ExecuteAsync(string userName, string? password, string? trustedDeviceToken, string? ip, string? userAgent, CancellationToken ct = default)
    {
        var user = await LoadUserAsync(u => u.UserName == userName, ct);

        if (user is null)
        {
            _ = _pw.Verify(DecoyHash, password ?? "");   // burn the same PBKDF2 time as a real check
            await WriteAuthAuditAsync("LoginFailed", null, userName, ip, userAgent, ct);
            return new SignInResult(SignInStatus.InvalidCredentials, Title: "Invalid username or password");
        }
        if (user.Status == UserStatus.Disabled)
        {
            await WriteAuthAuditAsync("LoginFailed", user.Id, userName, ip, userAgent, ct);
            return new SignInResult(SignInStatus.Disabled, FailedCount: user.FailedLoginCount,
                Title: "This account is disabled. Contact an administrator.");
        }
        // Locked: auto-unlock once the lockout window has passed; otherwise block.
        if (user.Status == UserStatus.Locked)
        {
            if (user.LockedUntilUtc is { } until && until <= DateTime.UtcNow)
            { user.Status = UserStatus.Active; user.FailedLoginCount = 0; user.LockedUntilUtc = null; }
            else
            {
                await WriteAuthAuditAsync("LoginFailed", user.Id, userName, ip, userAgent, ct);
                return new SignInResult(SignInStatus.Locked, FailedCount: user.FailedLoginCount,
                    Title: "Your account is locked after too many failed sign-ins. Try again later, or ask a Super Admin / Admin to unlock it.");
            }
        }
        if (!_pw.Verify(user.PasswordHash, password))
        {
            // Lock after the 5th consecutive failure (auto-unlocks after 15 minutes; an admin can unlock sooner).
            var locked = false;
            if (++user.FailedLoginCount >= 5) { user.Status = UserStatus.Locked; user.LockedUntilUtc = DateTime.UtcNow.AddMinutes(15); locked = true; }
            if (locked)
                _db.Set<Notification>().Add(new Notification   // security signal: someone is trying to break in
                {
                    UserId = user.Id, Title = "Your account was locked",
                    Body = "Your account was locked after too many failed sign-in attempts. It unlocks automatically in 15 minutes, or an administrator can unlock it sooner. If this wasn’t you, someone may be trying to access your account.",
                    Link = "#dashboard", Type = NotificationType.Alert, EmailEligible = true, CreatedAtUtc = DateTime.UtcNow,
                });
            await _db.SaveChangesAsync(ct);
            await WriteAuthAuditAsync(locked ? "AccountLocked" : "LoginFailed", user.Id, userName, ip, userAgent, ct);
            return new SignInResult(SignInStatus.InvalidCredentials, FailedCount: user.FailedLoginCount, Title: "Invalid username or password");
        }
        if (user.FailedLoginCount != 0 || user.LockedUntilUtc != null) { user.FailedLoginCount = 0; user.LockedUntilUtc = null; }

        // Email OTP (second factor) when enabled — a live trusted device (web cookie / mobile stored token)
        // skips it; otherwise the password alone earns a CHALLENGE (no tokens yet).
        var otp = await _otp.SettingsAsync(ct);
        // OtpExempt accounts (the app-store review login) skip the challenge because they cannot receive the
        // emailed code. The exemption is per-user and DB-set only — OTP stays enforced for everyone else —
        // and each skip is stamped in the audit trail so a password-only sign-in is never silent.
        if (otp.Enabled && user.OtpExempt)
            await WriteAuthAuditAsync("OtpSkippedExempt", user.Id, null, ip, userAgent, ct);
        else if (otp.Enabled)
        {
            var trusted = await _otp.IsTrustedDeviceAsync(user.Id, trustedDeviceToken, userAgent, ct);
            if (!trusted)
            {
                try
                {
                    var ch = await _otp.IssueAsync(user, ip, userAgent, ct);
                    await WriteAuthAuditAsync("OtpGenerated", user.Id, null, ip, userAgent, ct);
                    return new SignInResult(SignInStatus.OtpRequired, user, ch, user.FailedLoginCount);
                }
                catch (OtpDeliveryException ex)
                {
                    await WriteAuthAuditAsync("OtpSendFailed", user.Id, null, ip, userAgent, ct);
                    return new SignInResult(SignInStatus.OtpDeliveryFailed, Title: ex.Message);
                }
            }
            await WriteAuthAuditAsync("TrustedDeviceLogin", user.Id, null, ip, userAgent, ct);
        }

        await WriteAuthAuditAsync("Login", user.Id, null, ip, userAgent, ct);   // also flushes the tracked unlock/reset above
        return new SignInResult(SignInStatus.Success, user);
    }

    public async Task<RefreshOutcome> RefreshAsync(string rawToken, string? ip, CancellationToken ct = default)
    {
        var result = await _refresh.RotateAsync(rawToken, ip, ct);
        // A concurrent refresh already rotated this token (benign race) — the client should retry, NOT log out.
        if (result.Status == RotateStatus.Retry)
            return new RefreshOutcome(RefreshStatus.Retry, "A concurrent refresh is in progress — please retry.");
        if (result.Status != RotateStatus.Ok)
            return new RefreshOutcome(RefreshStatus.SignedOut, "Your session expired — please sign in again.");

        var user = await LoadUserAsync(u => u.Id == result.UserId, ct);
        // Gone for good (soft-deleted → filtered out) or hard-disabled: kill the whole family incl. the
        // freshly minted token. A TRANSIENT lockout must NOT nuke the family — it would turn a temporary
        // lock into a permanent forced re-login on every device.
        if (user is null || user.Status == UserStatus.Disabled)
        {
            await _refresh.RevokeAllForUserAsync(result.UserId, ip, "user-disabled", ct);
            return new RefreshOutcome(RefreshStatus.SignedOut, "Your session is no longer valid — please sign in again.");
        }
        if (user.Status != UserStatus.Active)
        {
            // Deny THIS refresh but spare the user's other sessions: revoke only the just-minted token.
            if (!string.IsNullOrEmpty(result.RawToken))
                await _refresh.RevokeAsync(result.RawToken, ip, "locked", ct);
            return new RefreshOutcome(RefreshStatus.SignedOut, "Your account is temporarily locked. Try again shortly.");
        }

        return new RefreshOutcome(RefreshStatus.Ok, User: user, NewRawToken: result.RawToken);
    }

    public async Task NotifyPasswordChangedAsync(User user, string publicBaseUrl, CancellationToken ct = default)
    {
        _db.Set<Notification>().Add(new Notification
        {
            UserId = user.Id, Title = "Your password was changed",
            Body = "Your password was just changed. If this wasn’t you, contact an administrator immediately.",
            Link = "#dashboard", Type = NotificationType.Alert, EmailEligible = false, CreatedAtUtc = DateTime.UtcNow,
        });
        await _db.SaveChangesAsync(ct);
        if (string.IsNullOrWhiteSpace(user.Email)) return;
        try
        {
            var company = await _db.Set<CompanyProfile>().AsNoTracking().OrderBy(x => x.Id).FirstOrDefaultAsync(ct);
            var companyName = string.IsNullOrWhiteSpace(company?.Name) ? "G&R Enterprise" : company!.Name;
            var (html, text) = EmailTemplates.BuildPasswordChanged(companyName, company?.BrandColor, publicBaseUrl, user.FullName);
            await _email.SendHtmlAsync(user.Email, "Your password was changed", html, text, ct);
        }
        catch { /* email is best-effort; never fail the password operation on a mail hiccup */ }
    }
}
