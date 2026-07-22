using GRC.Application.Abstractions;
using GRC.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Services;

/// <summary>
/// Feature gate for the whole mobile facade (Mobile App M1). Until <c>MobileApi:Enabled</c> is true in
/// configuration, every <c>/api/mobile/*</c> request gets a plain JSON 404 — so a full-publish deploy can
/// carry this code to production DORMANT (site-survey lesson: dev code rides along on every publish) and
/// go-live is a config flip, not a deploy.
/// </summary>
public sealed class MobileApiGateMiddleware
{
    private readonly RequestDelegate _next;
    private readonly bool _enabled;

    public MobileApiGateMiddleware(RequestDelegate next, IConfiguration config)
    { _next = next; _enabled = config.GetValue<bool>("MobileApi:Enabled"); }

    public async Task Invoke(HttpContext ctx)
    {
        if (!_enabled && ctx.Request.Path.StartsWithSegments("/api/mobile", StringComparison.OrdinalIgnoreCase))
        {
            ctx.Response.StatusCode = StatusCodes.Status404NotFound;
            ctx.Response.ContentType = "application/json";
            await ctx.Response.WriteAsync("{\"title\":\"Not Found\",\"status\":404}");
            return;
        }
        await _next(ctx);
    }
}

/// <summary>Device details the app sends on login / registration.</summary>
public sealed record MobileDeviceInfo(string DeviceId, string Platform, string? Model, string? OsVersion, string? AppVersion);

/// <summary>
/// Registry operations for mobile installs. A device is the anchor that ties together the install's
/// refresh-token session chain, its Remember-Me trust, and its FCM push registration — so one revoke
/// (self-service or admin) retires all three. Re-login with full credentials reactivates a revoked row:
/// revoke is "kill this device's access NOW", not a hardware ban (an attacker with valid credentials
/// could mint a fresh DeviceId anyway — the credential, OTP and lockout controls are the real gate).
/// </summary>
public interface IMobileDeviceService
{
    /// <summary>Upsert by DeviceId on successful login: (re)points the row at the user, refreshes metadata, clears any revocation.</summary>
    Task<MobileDevice> UpsertOnLoginAsync(long userId, MobileDeviceInfo info, string? ip, CancellationToken ct = default);
    /// <summary>Heartbeat on token refresh: LastSeen + app version (no-op for unknown/revoked devices).</summary>
    Task TouchAsync(string deviceId, string? appVersion, CancellationToken ct = default);
    /// <summary>Revokes the device + its refresh-token chain + trusted-device rows + FCM push registration.</summary>
    Task RevokeAsync(MobileDevice device, string reason, string? ip, CancellationToken ct = default);
}

public sealed class MobileDeviceService : IMobileDeviceService
{
    private readonly IAppDbContext _db;
    public MobileDeviceService(IAppDbContext db) => _db = db;

    public async Task<MobileDevice> UpsertOnLoginAsync(long userId, MobileDeviceInfo info, string? ip, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var d = await _db.Set<MobileDevice>().FirstOrDefaultAsync(x => x.DeviceId == info.DeviceId, ct);
        if (d is null)
        {
            d = new MobileDevice { DeviceId = info.DeviceId, FirstSeenUtc = now };
            _db.Set<MobileDevice>().Add(d);
        }
        d.UserId = userId;                       // shared/handed-over phone: the row follows the signer-in
        d.Platform = info.Platform;
        d.Model = info.Model;
        d.OsVersion = info.OsVersion;
        d.AppVersion = info.AppVersion;
        d.LastSeenUtc = now;
        d.RevokedAtUtc = null; d.RevokedReason = null;   // full re-auth reactivates (see interface note)
        await _db.SaveChangesAsync(ct);
        return d;
    }

    public async Task TouchAsync(string deviceId, string? appVersion, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return;
        await _db.Set<MobileDevice>()
            .Where(x => x.DeviceId == deviceId && x.RevokedAtUtc == null)
            .ExecuteUpdateAsync(u => u
                .SetProperty(x => x.LastSeenUtc, DateTime.UtcNow)
                .SetProperty(x => x.AppVersion, x => appVersion ?? x.AppVersion), ct);
    }

    public async Task RevokeAsync(MobileDevice device, string reason, string? ip, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        device.RevokedAtUtc = now;
        device.RevokedReason = reason;
        // Kill this install's session chain (refresh tokens carry the DeviceId across rotations)…
        await _db.Set<RefreshToken>()
            .Where(t => t.UserId == device.UserId && t.DeviceId == device.DeviceId && t.RevokedUtc == null)
            .ExecuteUpdateAsync(u => u
                .SetProperty(t => t.RevokedUtc, now)
                .SetProperty(t => t.RevokedByIp, ip)
                .SetProperty(t => t.RevokedReason, reason), ct);
        // …its Remember-Me trust (next login on this install needs the OTP again)…
        await _db.Set<TrustedDevice>()
            .Where(t => t.UserId == device.UserId && t.DeviceId == device.DeviceId && t.RevokedAtUtc == null)
            .ExecuteUpdateAsync(u => u
                .SetProperty(t => t.RevokedAtUtc, now)
                .SetProperty(t => t.RevokedReason, reason), ct);
        // …and its push registration (no notifications to a revoked device).
        if (!string.IsNullOrEmpty(device.FcmToken))
        {
            var dead = await _db.Set<DeviceToken>().Where(t => t.Token == device.FcmToken).ToListAsync(ct);
            if (dead.Count > 0) _db.Set<DeviceToken>().RemoveRange(dead);
            device.FcmToken = null;
        }
        await _db.SaveChangesAsync(ct);
    }
}

/// <summary>Dotted-numeric version comparison for the app-update gate ("1.10.0" &gt; "1.9.3").</summary>
public static class SemVer
{
    /// <summary>-1 / 0 / +1 like string.Compare; missing segments count as 0 ("1.2" == "1.2.0").
    /// Non-numeric segments compare as 0, so a malformed value never throws.</summary>
    public static int Compare(string? a, string? b)
    {
        var pa = Parts(a); var pb = Parts(b);
        for (var i = 0; i < Math.Max(pa.Length, pb.Length); i++)
        {
            var x = i < pa.Length ? pa[i] : 0;
            var y = i < pb.Length ? pb[i] : 0;
            if (x != y) return x < y ? -1 : 1;
        }
        return 0;
    }

    private static int[] Parts(string? v) =>
        (v ?? "").Trim().TrimStart('v', 'V').Split('.', StringSplitOptions.RemoveEmptyEntries)
        .Select(s => int.TryParse(s.Trim(), out var n) ? n : 0).ToArray();
}
