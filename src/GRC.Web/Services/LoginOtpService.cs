using System.Security.Cryptography;
using System.Text;
using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Services;

/// <summary>
/// Email-OTP login verification + Remember-Me trusted devices (2026-07-08).
///
/// Flow: password OK → (trusted device? skip) → challenge issued + code EMAILED → user verifies the code
/// → session issued (+ optional trusted-device cookie). Codes are crypto-random digits; only SHA-256
/// hashes are persisted (challenge codes AND device tokens), so a DB leak can't be replayed. Wrong codes
/// count up per challenge; at the limit the account gets the standard temporary lock. All knobs live on
/// CompanyProfile (admin-editable, no code changes). OFF by default.
/// </summary>
public interface ILoginOtpService
{
    Task<OtpSettings> SettingsAsync(CancellationToken ct = default);
    /// <summary>Create a challenge for the user and email the code. Throws OtpDeliveryException when the email cannot be sent.</summary>
    Task<OtpChallengeInfo> IssueAsync(User user, string? ip, string? userAgent, CancellationToken ct = default);
    /// <summary>Regenerate + re-email the code on an open challenge (resend-limited).</summary>
    Task<(OtpResendStatus status, OtpChallengeInfo? info)> ResendAsync(string challengeToken, CancellationToken ct = default);
    /// <summary>Check a submitted code. Ok → challenge consumed and the user returned; AccountLocked → limit hit, account temp-locked.</summary>
    Task<(OtpVerifyStatus status, long userId, int attemptsLeft)> VerifyAsync(string challengeToken, string code, CancellationToken ct = default);

    /// <summary>True when the raw cookie token matches a live trusted device of this user on the SAME browser+OS (updates LastUsed).</summary>
    Task<bool> IsTrustedDeviceAsync(long userId, string? rawToken, string? userAgent, CancellationToken ct = default);
    /// <summary>Create a trusted device for the user; returns the RAW token for the HttpOnly cookie
    /// (web) or the response body (mobile — <paramref name="deviceId"/> ties it to the install).</summary>
    Task<string> IssueTrustedDeviceAsync(long userId, string? ip, string? userAgent, int days, CancellationToken ct = default, string? deviceId = null);
    Task<int> RevokeAllTrustedAsync(long userId, string reason, CancellationToken ct = default);
    /// <summary>"Chrome · Windows" from a raw User-Agent (display + browser-change comparisons).</summary>
    string DeviceNameOf(string? userAgent);
}

public record OtpSettings(bool Enabled, int Length, int ExpiryMinutes, int MaxAttempts, int MaxResends, int RememberDays);
public record OtpChallengeInfo(string ChallengeToken, string MaskedEmail, int ExpiryMinutes, int ResendsLeft);
public enum OtpVerifyStatus { Ok = 1, Invalid = 2, ExpiredOrUnknown = 3, AccountLocked = 4 }
public enum OtpResendStatus { Ok = 1, LimitReached = 2, ExpiredOrUnknown = 3, DeliveryFailed = 4 }

public sealed class OtpDeliveryException : Exception
{
    public OtpDeliveryException(string message) : base(message) { }
}

public sealed class LoginOtpService : ILoginOtpService
{
    private readonly IAppDbContext _db;
    private readonly IEmailSender _email;
    public LoginOtpService(IAppDbContext db, IEmailSender email) { _db = db; _email = email; }

    public async Task<OtpSettings> SettingsAsync(CancellationToken ct = default)
    {
        var p = await _db.Set<CompanyProfile>().AsNoTracking().OrderBy(x => x.Id).FirstOrDefaultAsync(ct);
        if (p is null) return new OtpSettings(false, 6, 10, 5, 3, 7);
        return new OtpSettings(
            p.OtpEnabled,
            Math.Clamp(p.OtpLength <= 0 ? 6 : p.OtpLength, 4, 8),
            Math.Clamp(p.OtpExpiryMinutes <= 0 ? 10 : p.OtpExpiryMinutes, 1, 60),
            Math.Clamp(p.OtpMaxAttempts <= 0 ? 5 : p.OtpMaxAttempts, 3, 10),
            Math.Clamp(p.OtpMaxResends < 0 ? 3 : p.OtpMaxResends, 0, 10),
            Math.Clamp(p.OtpRememberDays <= 0 ? 7 : p.OtpRememberDays, 1, 90));
    }

    // ── crypto helpers ──
    private static string Sha256Hex(string s)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(s));
        return Convert.ToHexString(bytes);
    }
    private static string CodeHash(string code, string challengeToken) => Sha256Hex(code + ":" + challengeToken);
    private static string NewNumericCode(int length)
    {
        // Unbiased digits from the CSPRNG — never Random().
        var sb = new StringBuilder(length);
        Span<byte> b = stackalloc byte[1];
        while (sb.Length < length)
        {
            RandomNumberGenerator.Fill(b);
            if (b[0] < 250) sb.Append((char)('0' + b[0] % 10));   // reject 250-255 so 0-9 stay uniform
        }
        return sb.ToString();
    }
    private static string NewRawToken()
    {
        Span<byte> b = stackalloc byte[32];
        RandomNumberGenerator.Fill(b);
        return Convert.ToHexString(b);
    }
    private static bool FixedTimeEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    public static string MaskEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email) || !email.Contains('@')) return "your email";
        var parts = email.Split('@');
        var local = parts[0];
        var shown = local.Length <= 2 ? local[..1] : local[..2];
        return $"{shown}{new string('•', Math.Max(3, local.Length - shown.Length))}@{parts[1]}";
    }

    // ── challenges ──
    public async Task<OtpChallengeInfo> IssueAsync(User user, string? ip, string? userAgent, CancellationToken ct = default)
    {
        var s = await SettingsAsync(ct);
        // One open challenge per user: expire the previous ones so an attacker can't stockpile codes.
        await _db.Set<LoginOtpChallenge>()
            .Where(c => c.UserId == user.Id && c.ConsumedAtUtc == null)
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.ConsumedAtUtc, DateTime.UtcNow), ct);

        var token = Guid.NewGuid().ToString("N");
        var code = NewNumericCode(s.Length);
        var ch = new LoginOtpChallenge
        {
            UserId = user.Id, ChallengeToken = token, CodeHash = CodeHash(code, token),
            CreatedUtc = DateTime.UtcNow, ExpiresUtc = DateTime.UtcNow.AddMinutes(s.ExpiryMinutes),
            Ip = ip, UserAgent = userAgent,
        };
        _db.Set<LoginOtpChallenge>().Add(ch);
        await _db.SaveChangesAsync(ct);

        await SendCodeEmailAsync(user, code, s.ExpiryMinutes, ct);
        return new OtpChallengeInfo(token, MaskEmail(user.Email), s.ExpiryMinutes, s.MaxResends);
    }

    public async Task<(OtpResendStatus status, OtpChallengeInfo? info)> ResendAsync(string challengeToken, CancellationToken ct = default)
    {
        var s = await SettingsAsync(ct);
        var ch = await _db.Set<LoginOtpChallenge>().Include(c => c.User)
            .FirstOrDefaultAsync(c => c.ChallengeToken == challengeToken && c.ConsumedAtUtc == null, ct);
        if (ch is null || ch.User is null) return (OtpResendStatus.ExpiredOrUnknown, null);
        if (ch.ResendCount >= s.MaxResends) return (OtpResendStatus.LimitReached, null);

        var code = NewNumericCode(s.Length);
        ch.CodeHash = CodeHash(code, ch.ChallengeToken);
        ch.ExpiresUtc = DateTime.UtcNow.AddMinutes(s.ExpiryMinutes);   // fresh window for the fresh code
        ch.ResendCount++;
        await _db.SaveChangesAsync(ct);
        try { await SendCodeEmailAsync(ch.User, code, s.ExpiryMinutes, ct); }
        catch { return (OtpResendStatus.DeliveryFailed, null); }
        return (OtpResendStatus.Ok, new OtpChallengeInfo(ch.ChallengeToken, MaskEmail(ch.User.Email), s.ExpiryMinutes, s.MaxResends - ch.ResendCount));
    }

    public async Task<(OtpVerifyStatus status, long userId, int attemptsLeft)> VerifyAsync(string challengeToken, string code, CancellationToken ct = default)
    {
        var s = await SettingsAsync(ct);
        var ch = await _db.Set<LoginOtpChallenge>().Include(c => c.User)
            .FirstOrDefaultAsync(c => c.ChallengeToken == challengeToken && c.ConsumedAtUtc == null, ct);
        if (ch is null || ch.User is null || ch.ExpiresUtc <= DateTime.UtcNow) return (OtpVerifyStatus.ExpiredOrUnknown, ch?.UserId ?? 0, 0);

        var ok = FixedTimeEquals(ch.CodeHash, CodeHash((code ?? "").Trim(), ch.ChallengeToken));
        if (ok)
        {
            ch.ConsumedAtUtc = DateTime.UtcNow;                        // single use
            await _db.SaveChangesAsync(ct);
            return (OtpVerifyStatus.Ok, ch.UserId, 0);
        }

        ch.Attempts++;
        if (ch.Attempts >= s.MaxAttempts)
        {
            // Too many wrong codes = someone may hold the password. Same temporary lock as failed passwords,
            // and the user is told (bell + email are wired by the caller's notification insert below).
            ch.ConsumedAtUtc = DateTime.UtcNow;
            ch.User.Status = UserStatus.Locked;
            ch.User.LockedUntilUtc = DateTime.UtcNow.AddMinutes(15);
            _db.Set<Notification>().Add(new Notification
            {
                UserId = ch.UserId, Title = "Your account was locked",
                Body = "Your account was locked after too many wrong login verification codes. It unlocks automatically in 15 minutes, or an administrator can unlock it sooner. If this wasn’t you, someone may have your password — change it immediately.",
                Link = "#dashboard", Type = NotificationType.Alert, EmailEligible = true, CreatedAtUtc = DateTime.UtcNow,
            });
            await _db.SaveChangesAsync(ct);
            return (OtpVerifyStatus.AccountLocked, ch.UserId, 0);
        }
        await _db.SaveChangesAsync(ct);
        return (OtpVerifyStatus.Invalid, ch.UserId, s.MaxAttempts - ch.Attempts);
    }

    private async Task SendCodeEmailAsync(User user, string code, int expiryMinutes, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(user.Email))
            throw new OtpDeliveryException("This account has no email address — an administrator must add one before you can sign in with verification enabled.");
        var company = await _db.Set<CompanyProfile>().AsNoTracking().OrderBy(x => x.Id).FirstOrDefaultAsync(ct);
        var companyName = string.IsNullOrWhiteSpace(company?.Name) ? "G&R Enterprise" : company!.Name;
        var (html, text) = EmailTemplates.BuildLoginOtp(companyName, company?.BrandColor, user.FullName, code, expiryMinutes);
        var r = await _email.SendHtmlAsync(user.Email, "Login Verification Code", html, text, ct);
        if (!r.Sent) throw new OtpDeliveryException(r.Error ?? "The verification code could not be emailed. Try again, or contact your administrator.");
    }

    // ── trusted devices (Remember me) ──
    public async Task<bool> IsTrustedDeviceAsync(long userId, string? rawToken, string? userAgent, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(rawToken)) return false;
        var hash = Sha256Hex(rawToken);
        var d = await _db.Set<TrustedDevice>().FirstOrDefaultAsync(x =>
            x.UserId == userId && x.TokenHash == hash && x.RevokedAtUtc == null && x.ExpiresUtc > DateTime.UtcNow, ct);
        if (d is null) return false;
        // Browser-change rule: the cookie only counts on the same browser+OS family it was trusted on.
        if (DeviceNameOf(d.UserAgent) != DeviceNameOf(userAgent)) return false;
        d.LastUsedUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<string> IssueTrustedDeviceAsync(long userId, string? ip, string? userAgent, int days, CancellationToken ct = default, string? deviceId = null)
    {
        var raw = NewRawToken();
        _db.Set<TrustedDevice>().Add(new TrustedDevice
        {
            UserId = userId, TokenHash = Sha256Hex(raw),
            DeviceName = DeviceNameOf(userAgent), UserAgent = userAgent, Ip = ip,
            CreatedUtc = DateTime.UtcNow, ExpiresUtc = DateTime.UtcNow.AddDays(days),
            DeviceId = deviceId,
        });
        await _db.SaveChangesAsync(ct);
        return raw;
    }

    public async Task<int> RevokeAllTrustedAsync(long userId, string reason, CancellationToken ct = default)
        => await _db.Set<TrustedDevice>()
            .Where(x => x.UserId == userId && x.RevokedAtUtc == null)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.RevokedAtUtc, DateTime.UtcNow)
                                      .SetProperty(x => x.RevokedReason, reason), ct);

    public string DeviceNameOf(string? ua)
    {
        ua ??= "";
        // Order matters: Edge/Opera carry "Chrome", Chrome carries "Safari".
        var browser = ua.Contains("Edg/") || ua.Contains("Edge/") ? "Edge"
            : ua.Contains("OPR/") || ua.Contains("Opera") ? "Opera"
            : ua.Contains("Firefox/") ? "Firefox"
            : ua.Contains("Chrome/") ? "Chrome"
            : ua.Contains("Safari/") ? "Safari"
            : "Browser";
        var os = ua.Contains("Windows") ? "Windows"
            : ua.Contains("iPhone") || ua.Contains("iPad") ? "iOS"
            : ua.Contains("Android") ? "Android"
            : ua.Contains("Mac OS") || ua.Contains("Macintosh") ? "macOS"
            : ua.Contains("Linux") ? "Linux"
            : "Device";
        return browser + " · " + os;
    }
}
