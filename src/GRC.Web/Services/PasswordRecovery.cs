using System.Security.Cryptography;
using System.Text;
using GRC.Application.Abstractions;
using GRC.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Services;

// ───────────────────────── Password reset tokens ─────────────────────────

/// <summary>
/// Issues / validates / consumes single-use password-reset tokens. Only a SHA-256 <c>TokenHash</c> is stored —
/// the raw token travels solely inside the emailed link, so a DB leak can't be replayed. Single-use (the
/// consume is an atomic conditional UPDATE, so a double-submit can't reset twice) and short-lived (15 min).
/// Issuing a fresh token deletes the user's prior unused ones, so only the newest link works.
/// </summary>
public interface IPasswordResetService
{
    Task<string> IssueAsync(long userId, string? ip, string purpose, CancellationToken ct = default);
    /// <summary>Issue a token AND email the branded reset link to the user (self-service or admin-initiated).
    /// Returns true if an email was sent. No-op (false) when the user has no email / SMTP is off.</summary>
    Task<bool> IssueAndSendAsync(User user, string appBaseUrl, string? ip, string purpose, CancellationToken ct = default);
    /// <summary>Returns the userId if the token is valid, unused and unexpired — WITHOUT consuming it.</summary>
    Task<long?> ValidateAsync(string rawToken, CancellationToken ct = default);
    /// <summary>Atomically marks the token used and returns the userId (null if invalid/used/expired).</summary>
    Task<long?> ConsumeAsync(string rawToken, string? ip, CancellationToken ct = default);
}

public sealed class PasswordResetService : IPasswordResetService
{
    private readonly IAppDbContext _db;
    private readonly IEmailSender _email;
    private const int LifetimeMinutes = 15;
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(LifetimeMinutes);
    public PasswordResetService(IAppDbContext db, IEmailSender email) { _db = db; _email = email; }

    public async Task<bool> IssueAndSendAsync(User user, string appBaseUrl, string? ip, string purpose, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(user.Email)) return false;
        var raw = await IssueAsync(user.Id, ip, purpose, ct);
        var link = $"{appBaseUrl.TrimEnd('/')}/#reset-password?token={raw}";
        var company = await _db.Set<CompanyProfile>().AsNoTracking().OrderBy(x => x.Id).FirstOrDefaultAsync(ct);
        var companyName = string.IsNullOrWhiteSpace(company?.Name) ? "G&R Enterprise" : company!.Name;
        var (html, text) = EmailTemplates.BuildPasswordReset(companyName, company?.BrandColor, user.FullName, link, LifetimeMinutes);
        var res = await _email.SendHtmlAsync(user.Email, "Reset your password", html, text, ct);
        return res.Sent;
    }

    private static string Hash(string raw) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));

    public async Task<string> IssueAsync(long userId, string? ip, string purpose, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        // Only the newest link should be valid → drop the user's prior unused tokens, and prune stale rows.
        var kill = await _db.Set<PasswordResetToken>()
            .Where(t => t.UserId == userId && (t.UsedAtUtc == null || t.CreatedUtc < now.AddDays(-1))).ToListAsync(ct);
        if (kill.Count > 0) _db.Set<PasswordResetToken>().RemoveRange(kill);

        var raw = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)); // 256-bit, URL-safe hex
        _db.Set<PasswordResetToken>().Add(new PasswordResetToken
        {
            UserId = userId, TokenHash = Hash(raw), CreatedUtc = now, ExpiresUtc = now.Add(Lifetime),
            CreatedByIp = ip, Purpose = string.IsNullOrWhiteSpace(purpose) ? "SelfService" : purpose,
        });
        await _db.SaveChangesAsync(ct);
        return raw;
    }

    public async Task<long?> ValidateAsync(string rawToken, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(rawToken)) return null;
        var hash = Hash(rawToken);
        var now = DateTime.UtcNow;
        return await _db.Set<PasswordResetToken>().AsNoTracking()
            .Where(x => x.TokenHash == hash && x.UsedAtUtc == null && x.ExpiresUtc > now)
            .Select(x => (long?)x.UserId).FirstOrDefaultAsync(ct);
    }

    public async Task<long?> ConsumeAsync(string rawToken, string? ip, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(rawToken)) return null;
        var hash = Hash(rawToken);
        var now = DateTime.UtcNow;
        // Atomically claim single-use: only one caller can flip UsedAtUtc null→now (double-submit safe).
        var won = await _db.Set<PasswordResetToken>()
            .Where(t => t.TokenHash == hash && t.UsedAtUtc == null && t.ExpiresUtc > now)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAtUtc, now), ct);
        if (won == 0) return null;
        return await _db.Set<PasswordResetToken>().AsNoTracking()
            .Where(t => t.TokenHash == hash).Select(t => (long?)t.UserId).FirstOrDefaultAsync(ct);
    }
}

// ───────────────────────── Password history (no-reuse) ─────────────────────────

/// <summary>Blocks reuse of a user's recent passwords — the current one plus the last N (default 5). Only
/// hashes are compared (via the password hasher's Verify), never plaintext. Depth is tunable via the
/// AppSetting <c>Security.PasswordHistoryCount</c>.</summary>
public interface IPasswordHistoryService
{
    Task<bool> IsReusedAsync(long userId, string candidatePassword, CancellationToken ct = default);
    Task RecordAsync(long userId, string newHash, CancellationToken ct = default);
}

public sealed class PasswordHistoryService : IPasswordHistoryService
{
    private readonly IAppDbContext _db;
    private readonly IPasswordService _pw;
    public PasswordHistoryService(IAppDbContext db, IPasswordService pw) { _db = db; _pw = pw; }

    private async Task<int> DepthAsync(CancellationToken ct)
    {
        var raw = await _db.Set<AppSetting>().AsNoTracking()
            .Where(s => s.Key == "Security.PasswordHistoryCount").Select(s => s.Value).FirstOrDefaultAsync(ct);
        return int.TryParse(raw, out var n) && n > 0 ? n : 5;
    }

    public async Task<bool> IsReusedAsync(long userId, string candidatePassword, CancellationToken ct = default)
    {
        var depth = await DepthAsync(ct);
        var hashes = new List<string>();
        var current = await _db.Set<User>().AsNoTracking().Where(u => u.Id == userId)
            .Select(u => u.PasswordHash).FirstOrDefaultAsync(ct);
        if (!string.IsNullOrEmpty(current)) hashes.Add(current);
        hashes.AddRange(await _db.Set<PasswordHistory>().AsNoTracking()
            .Where(h => h.UserId == userId).OrderByDescending(h => h.Id).Take(depth)
            .Select(h => h.PasswordHash).ToListAsync(ct));
        // Each hash has its own salt, so we can't compare hashes directly — verify the candidate against each.
        return hashes.Any(h => _pw.Verify(h, candidatePassword));
    }

    public async Task RecordAsync(long userId, string newHash, CancellationToken ct = default)
    {
        var depth = await DepthAsync(ct);
        _db.Set<PasswordHistory>().Add(new PasswordHistory { UserId = userId, PasswordHash = newHash, CreatedUtc = DateTime.UtcNow });
        await _db.SaveChangesAsync(ct);
        // Keep only the newest `depth` rows for this user.
        var extra = await _db.Set<PasswordHistory>()
            .Where(h => h.UserId == userId).OrderByDescending(h => h.Id).Skip(depth).ToListAsync(ct);
        if (extra.Count > 0) { _db.Set<PasswordHistory>().RemoveRange(extra); await _db.SaveChangesAsync(ct); }
    }
}
