using System.Security.Cryptography;
using System.Text;
using GRC.Application.Abstractions;
using GRC.Application.Common;
using GRC.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace GRC.Web.Services;

public enum RotateStatus { Ok, Invalid, Expired, Reuse, Retry }

/// <summary>Result of rotating a refresh token. <see cref="RawToken"/> is set only when <see cref="Status"/> is Ok.</summary>
public sealed record RotateResult(RotateStatus Status, long UserId, string? RawToken);

/// <summary>
/// Issues / rotates / revokes refresh tokens with OWASP-style rotation + reuse detection.
/// Only a SHA-256 hash of each token is stored. Every successful refresh rotates the token
/// (old one revoked); presenting an already-revoked token (outside a short concurrency grace)
/// is treated as theft and revokes the user's entire active token family.
/// </summary>
public interface IRefreshTokenService
{
    /// <summary><paramref name="deviceId"/> ties the session to a mobile install (null = web); rotation
    /// preserves it, so revoking a device can retire its whole session chain.</summary>
    Task<string> IssueAsync(long userId, string? ip, CancellationToken ct = default, string? deviceId = null);
    Task<RotateResult> RotateAsync(string rawToken, string? ip, CancellationToken ct = default);
    Task RevokeAsync(string rawToken, string? ip, string reason = "logout", CancellationToken ct = default);
    Task RevokeAllForUserAsync(long userId, string? ip, string reason, CancellationToken ct = default);
    Task<IReadOnlyList<SessionInfo>> ListSessionsAsync(long userId, CancellationToken ct = default);
}

/// <summary>A live session (active refresh token) for the account-security screen.</summary>
public sealed record SessionInfo(long Id, string? CreatedByIp, DateTime CreatedUtc, DateTime ExpiresUtc);

public sealed class RefreshTokenService : IRefreshTokenService
{
    private readonly IAppDbContext _db;
    private readonly IJwtTokenService _jwt;
    private readonly JwtSettings _settings;

    // A token just rotated by a concurrent request (e.g. two tabs sharing localStorage) may be replayed
    // within a heartbeat. Treat that as benign (ask the caller to retry) rather than as theft, so a
    // harmless race doesn't nuke the whole session. Kept short so it barely widens the theft-detection
    // blind spot — genuine reuse of an older dead token still trips detection.
    private static readonly TimeSpan ConcurrencyGrace = TimeSpan.FromSeconds(10);

    // Cap concurrent live tokens per user so the table can't grow without bound and a single account
    // can't accumulate unlimited valid sessions. Oldest live tokens beyond the cap are revoked on issue.
    // Configurable via Jwt:MaxSessionsPerUser (default 3, banking-grade); clamped to a sane floor.
    private int MaxActiveTokensPerUser => Math.Max(1, _settings.MaxSessionsPerUser);

    public RefreshTokenService(IAppDbContext db, IJwtTokenService jwt, IOptions<JwtSettings> settings)
    { _db = db; _jwt = jwt; _settings = settings.Value; }

    private static string Hash(string raw) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));

    public async Task<string> IssueAsync(long userId, string? ip, CancellationToken ct = default, string? deviceId = null)
    {
        var now = DateTime.UtcNow;
        var raw = _jwt.CreateRefreshToken();
        _db.Set<RefreshToken>().Add(new RefreshToken
        {
            UserId = userId,
            TokenHash = Hash(raw),
            CreatedUtc = now,
            ExpiresUtc = now.AddDays(_settings.RefreshTokenDays <= 0 ? 7 : _settings.RefreshTokenDays),
            CreatedByIp = ip,
            DeviceId = deviceId,
        });
        await CapActiveTokensAsync(userId, now);
        await PruneAsync(userId, now);
        await _db.SaveChangesAsync(ct);
        return raw;
    }

    // Keep at most MaxActiveTokensPerUser live tokens: revoke the oldest live ones beyond the cap so a
    // new login (this method's caller) lands within the limit. (The about-to-be-added token isn't in the
    // DB yet, so we keep cap-1 existing ones; together with the new one that's exactly the cap.)
    private async Task CapActiveTokensAsync(long userId, DateTime now)
    {
        var overflow = await _db.Set<RefreshToken>()
            .Where(t => t.UserId == userId && t.RevokedUtc == null && t.ExpiresUtc > now)
            .OrderByDescending(t => t.CreatedUtc)
            .Skip(MaxActiveTokensPerUser - 1)
            .ToListAsync();
        foreach (var t in overflow) { t.RevokedUtc = now; t.RevokedReason = "evicted"; }
    }

    public async Task<RotateResult> RotateAsync(string rawToken, string? ip, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(rawToken)) return new RotateResult(RotateStatus.Invalid, 0, null);
        var now = DateTime.UtcNow;
        var hash = Hash(rawToken);
        var tok = await _db.Set<RefreshToken>().AsNoTracking().FirstOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (tok is null) return new RotateResult(RotateStatus.Invalid, 0, null);

        if (tok.RevokedUtc is { } revoked)
        {
            // Already used. If it was just rotated (a concurrent refresh), treat as a benign retry.
            if (tok.RevokedReason == "rotated" && revoked >= now - ConcurrencyGrace)
                return new RotateResult(RotateStatus.Retry, tok.UserId, null);
            // Otherwise this is a replay of a dead token → assume compromise, kill the whole family.
            await RevokeAllForUserAsync(tok.UserId, ip, "reuse-detected", ct);
            return new RotateResult(RotateStatus.Reuse, tok.UserId, null);
        }

        if (tok.ExpiresUtc <= now) return new RotateResult(RotateStatus.Expired, tok.UserId, null);

        // Atomically CLAIM the rotation: flip RevokedUtc null→now in a single conditional UPDATE. Only one
        // of N concurrent callers presenting the same token can win (affected==1); the losers (affected==0)
        // get Retry instead of each minting their own replacement — this prevents a forked chain that would
        // otherwise defeat reuse detection. (RefreshToken has no rowversion, so the WHERE-guard is the lock.)
        var won = await _db.Set<RefreshToken>()
            .Where(t => t.Id == tok.Id && t.RevokedUtc == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(t => t.RevokedUtc, now)
                .SetProperty(t => t.RevokedByIp, ip)
                .SetProperty(t => t.RevokedReason, "rotated"), ct);
        if (won == 0) return new RotateResult(RotateStatus.Retry, tok.UserId, null); // lost the race

        // We won — mint exactly one replacement.
        var newRaw = _jwt.CreateRefreshToken();
        var replacement = new RefreshToken
        {
            UserId = tok.UserId,
            TokenHash = Hash(newRaw),
            CreatedUtc = now,
            ExpiresUtc = now.AddDays(_settings.RefreshTokenDays <= 0 ? 7 : _settings.RefreshTokenDays),
            CreatedByIp = ip,
            DeviceId = tok.DeviceId,   // a mobile session chain keeps its device identity across rotations
        };
        _db.Set<RefreshToken>().Add(replacement);
        await PruneAsync(tok.UserId, now);
        await _db.SaveChangesAsync(ct);

        // Forensic chain link — strictly optional; never let its failure undo a successful rotation.
        try
        {
            await _db.Set<RefreshToken>().Where(t => t.Id == tok.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.ReplacedByTokenId, replacement.Id), ct);
        }
        catch { /* forensic only */ }

        return new RotateResult(RotateStatus.Ok, tok.UserId, newRaw);
    }

    public async Task RevokeAsync(string rawToken, string? ip, string reason = "logout", CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(rawToken)) return;
        var hash = Hash(rawToken);
        var tok = await _db.Set<RefreshToken>().FirstOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (tok is null || tok.RevokedUtc != null) return; // idempotent
        tok.RevokedUtc = DateTime.UtcNow;
        tok.RevokedByIp = ip;
        tok.RevokedReason = reason;
        await _db.SaveChangesAsync(ct);
    }

    public async Task RevokeAllForUserAsync(long userId, string? ip, string reason, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var active = await _db.Set<RefreshToken>()
            .Where(t => t.UserId == userId && t.RevokedUtc == null)
            .ToListAsync(ct);
        foreach (var t in active) { t.RevokedUtc = now; t.RevokedByIp = ip; t.RevokedReason = reason; }
        if (active.Count > 0) await _db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<SessionInfo>> ListSessionsAsync(long userId, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        return await _db.Set<RefreshToken>().AsNoTracking()
            .Where(t => t.UserId == userId && t.RevokedUtc == null && t.ExpiresUtc > now)
            .OrderByDescending(t => t.CreatedUtc)
            .Select(t => new SessionInfo(t.Id, t.CreatedByIp, t.CreatedUtc, t.ExpiresUtc))
            .ToListAsync(ct);
    }

    // Reclaim this user's long-dead tokens on their own next login/refresh: rows expired > 1 day ago, OR
    // revoked > 2 days ago (short access tokens mean frequent rotation, so revoked rows pile up — but a
    // 2-day window is kept so reuse detection still has something to match against). Per-user, activity-
    // driven (not a global GC); the per-user active cap bounds live tokens.
    // No SaveChanges here — the caller's SaveChanges commits the deletes alongside the insert/update.
    private async Task PruneAsync(long userId, DateTime now)
    {
        var cutoffExpired = now.AddDays(-1);
        var cutoffRevoked = now.AddDays(-2);
        var stale = await _db.Set<RefreshToken>()
            .Where(t => t.UserId == userId &&
                (t.ExpiresUtc < cutoffExpired || (t.RevokedUtc != null && t.RevokedUtc < cutoffRevoked)))
            .ToListAsync();
        if (stale.Count > 0) _db.Set<RefreshToken>().RemoveRange(stale);
    }
}
