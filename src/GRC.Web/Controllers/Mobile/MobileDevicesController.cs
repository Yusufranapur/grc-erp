using GRC.Application.Abstractions;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers.Mobile;

/// <summary>
/// Self-service device management (Mobile App M1): the signed-in user's installs — list, keep the FCM push
/// token current, and remotely revoke a lost/old phone. Revoking kills the device's refresh-token chain,
/// its Remember-Me trust, and its push registration in one action (MobileDeviceService.RevokeAsync).
/// Admin-side management lives in MobileDevicesAdminController below.
/// </summary>
[ApiController]
[Authorize]
[Route("api/mobile/v1/devices")]
public class MobileDevicesController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _current;
    private readonly IMobileDeviceService _devices;
    private readonly ILoginOtpService _otp;   // DeviceNameOf (display name for the push registration row)

    public MobileDevicesController(IAppDbContext db, ICurrentUser current, IMobileDeviceService devices, ILoginOtpService otp)
    { _db = db; _current = current; _devices = devices; _otp = otp; }

    private static object Map(MobileDevice d, string? currentDeviceId) => new
    {
        d.Id, d.DeviceId, d.Platform, d.Model, d.OsVersion, d.AppVersion,
        hasPush = !string.IsNullOrEmpty(d.FcmToken),
        d.FirstSeenUtc, d.LastSeenUtc, d.RevokedAtUtc,
        isCurrent = currentDeviceId != null && d.DeviceId == currentDeviceId,
    };

    /// <summary>My installs. The caller identifies itself via the X-Device-Id header (sets isCurrent).</summary>
    [HttpGet]
    public async Task<IActionResult> Mine(CancellationToken ct)
    {
        if (_current.UserId is not { } uid) return Unauthorized();
        var currentDeviceId = Request.Headers["X-Device-Id"].FirstOrDefault();
        var rows = await _db.Set<MobileDevice>().AsNoTracking()
            .Where(d => d.UserId == uid)
            .OrderByDescending(d => d.LastSeenUtc)
            .ToListAsync(ct);
        return Ok(new { data = rows.Select(d => Map(d, currentDeviceId)) });
    }

    public record PushTokenInput(string? DeviceId, string? FcmToken, string? AppVersion);

    /// <summary>Registers/rotates this install's FCM push token (idempotent). Mirrors the token into the
    /// existing DeviceToken table so the unchanged push pipeline (FcmPushSender) targets phones too;
    /// a null FcmToken unregisters push for the device.</summary>
    [HttpPut("current")]
    public async Task<IActionResult> UpdateCurrent([FromBody] PushTokenInput input, CancellationToken ct)
    {
        if (_current.UserId is not { } uid) return Unauthorized();
        var deviceId = input?.DeviceId?.Trim();
        if (string.IsNullOrEmpty(deviceId))
            return BadRequest(new ProblemDetails { Title = "deviceId is required.", Status = 400 });
        var d = await _db.Set<MobileDevice>().FirstOrDefaultAsync(x => x.DeviceId == deviceId && x.UserId == uid && x.RevokedAtUtc == null, ct);
        if (d is null) return NotFound();

        var newToken = string.IsNullOrWhiteSpace(input!.FcmToken) ? null : input.FcmToken!.Trim();
        if (d.FcmToken != newToken)
        {
            // Drop the old push registration row (if any), then mirror the new token into DeviceToken.
            if (!string.IsNullOrEmpty(d.FcmToken))
            {
                var old = await _db.Set<DeviceToken>().Where(t => t.Token == d.FcmToken).ToListAsync(ct);
                if (old.Count > 0) _db.Set<DeviceToken>().RemoveRange(old);
            }
            if (newToken is not null)
            {
                var existing = await _db.Set<DeviceToken>().FirstOrDefaultAsync(t => t.Token == newToken, ct);
                if (existing is null)
                    _db.Set<DeviceToken>().Add(new DeviceToken
                    {
                        UserId = uid, Token = newToken,
                        DeviceName = $"{(d.Platform == "ios" ? "iPhone" : "Android")} · {d.Model ?? _otp.DeviceNameOf(Request.Headers.UserAgent.ToString())}",
                        CreatedAtUtc = DateTime.UtcNow, LastSeenUtc = DateTime.UtcNow,
                    });
                else { existing.UserId = uid; existing.LastSeenUtc = DateTime.UtcNow; }
            }
            d.FcmToken = newToken;
        }
        if (!string.IsNullOrWhiteSpace(input.AppVersion)) d.AppVersion = input.AppVersion!.Trim();
        d.LastSeenUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        return Ok(new { ok = true, hasPush = d.FcmToken != null });
    }

    /// <summary>Remotely sign out one of MY devices (lost phone). Next API call from it dies at refresh.</summary>
    [HttpPost("{deviceId}/revoke")]
    public async Task<IActionResult> Revoke(string deviceId, CancellationToken ct)
    {
        if (_current.UserId is not { } uid) return Unauthorized();
        var d = await _db.Set<MobileDevice>().FirstOrDefaultAsync(x => x.DeviceId == deviceId && x.UserId == uid && x.RevokedAtUtc == null, ct);
        if (d is null) return NotFound();
        await _devices.RevokeAsync(d, "user-revoked", HttpContext.Connection.RemoteIpAddress?.ToString(), ct);
        return Ok(new { ok = true });
    }
}

/// <summary>Admin view over ALL mobile installs (System → Mobile Devices): who is signed in on which phone,
/// with force sign-out. Read = Users.Read, revoke = Users.Edit (device access is a user-security concern).</summary>
[ApiController]
[Route("api/v1/mobile-devices")]
public class MobileDevicesAdminController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly IMobileDeviceService _devices;
    public MobileDevicesAdminController(IAppDbContext db, IMobileDeviceService devices) { _db = db; _devices = devices; }

    [HasPermission("Users.Read")]
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] long? userId, [FromQuery] string? q, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
    {
        var query = _db.Set<MobileDevice>().AsNoTracking().Include(d => d.User).AsQueryable();
        if (userId is { } uid) query = query.Where(d => d.UserId == uid);
        if (!string.IsNullOrWhiteSpace(q))
            query = query.Where(d => (d.User != null && (d.User.FullName.Contains(q) || d.User.UserName.Contains(q))) || (d.Model != null && d.Model.Contains(q)));
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(d => d.LastSeenUtc)
            .Skip((Math.Max(1, page) - 1) * pageSize).Take(pageSize)
            .Select(d => new
            {
                d.Id, d.DeviceId, UserName = d.User != null ? d.User.FullName : "", d.UserId,
                d.Platform, d.Model, d.OsVersion, d.AppVersion,
                HasPush = d.FcmToken != null, d.FirstSeenUtc, d.LastSeenUtc, d.RevokedAtUtc, d.RevokedReason,
                Status = d.RevokedAtUtc == null ? "Active" : "Revoked",
            })
            .ToListAsync(ct);
        return Ok(new { data = rows, page, pageSize, total });
    }

    [HasPermission("Users.Edit")]
    [HttpPost("{id:long}/revoke")]
    public async Task<IActionResult> Revoke(long id, CancellationToken ct)
    {
        var d = await _db.Set<MobileDevice>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return NotFound();
        if (d.RevokedAtUtc != null) return Ok(new { ok = true });   // idempotent
        await _devices.RevokeAsync(d, "admin-revoked", HttpContext.Connection.RemoteIpAddress?.ToString(), ct);
        return Ok(new { ok = true });
    }
}

/// <summary>
/// Anonymous app-update gate (Mobile App M1): called on launch/foreground with the installed version;
/// answers whether an update exists and whether it's mandatory. Only the newest ACTIVE row per platform
/// counts. Anonymous like /health (the gate must work before login); rate-limited per IP.
/// </summary>
[ApiController]
[Route("api/mobile/v1/version")]
public class MobileVersionController : ControllerBase
{
    private readonly IAppDbContext _db;
    public MobileVersionController(IAppDbContext db) => _db = db;

    [AllowAnonymous]
    [HttpGet]
    public async Task<IActionResult> Check([FromQuery] string? platform, [FromQuery] string? current, CancellationToken ct)
    {
        platform = platform?.Trim().ToLowerInvariant();
        if (platform is not ("android" or "ios"))
            return BadRequest(new ProblemDetails { Title = "platform must be android or ios.", Status = 400 });

        var v = await _db.Set<MobileAppVersion>().AsNoTracking()
            .Where(x => x.Platform == platform && x.IsActive)
            .OrderByDescending(x => x.PublishedAtUtc).ThenByDescending(x => x.Id)
            .FirstOrDefaultAsync(ct);
        if (v is null)
            return Ok(new { configured = false, updateAvailable = false, updateRequired = false });

        var updateAvailable = !string.IsNullOrWhiteSpace(current) && SemVer.Compare(current, v.LatestVersion) < 0;
        var updateRequired = !string.IsNullOrWhiteSpace(current) &&
            (SemVer.Compare(current, v.MinSupportedVersion) < 0 || (v.ForceUpdate && updateAvailable));
        return Ok(new
        {
            configured = true,
            platform = v.Platform,
            latest = v.LatestVersion,
            minSupported = v.MinSupportedVersion,
            forceUpdate = v.ForceUpdate,
            releaseNotes = v.ReleaseNotes,
            releaseNotesAr = v.ReleaseNotesAr,
            storeUrl = v.StoreUrl,
            updateAvailable,
            updateRequired,
        });
    }
}

/// <summary>Admin CRUD for the mobile release channel (System → Mobile App Versions), following the
/// ReportSchedules admin pattern. Gated on Settings.* — release gating is company configuration.
/// Procedure: publish the build to the store/track FIRST, then update the row.</summary>
[ApiController]
[Route("api/v1/mobile-app-versions")]
public class MobileAppVersionsController : ControllerBase
{
    private readonly IAppDbContext _db;
    public MobileAppVersionsController(IAppDbContext db) => _db = db;

    public record VersionInput(string? Platform, string? LatestVersion, string? MinSupportedVersion,
        bool ForceUpdate, string? ReleaseNotes, string? ReleaseNotesAr, string? StoreUrl, bool IsActive = true);

    private static string? Validate(VersionInput i)
    {
        var platform = i.Platform?.Trim().ToLowerInvariant();
        if (platform is not ("android" or "ios")) return "Platform must be android or ios.";
        static bool Ver(string? v) => !string.IsNullOrWhiteSpace(v) &&
            v!.Trim().Split('.').All(p => int.TryParse(p, out var n) && n >= 0);
        if (!Ver(i.LatestVersion)) return "Latest version must be a dotted number, e.g. 1.2.0";
        if (!Ver(i.MinSupportedVersion)) return "Minimum supported version must be a dotted number, e.g. 1.0.0";
        if (SemVer.Compare(i.MinSupportedVersion, i.LatestVersion) > 0) return "Minimum supported version cannot be above the latest version.";
        return null;
    }

    [HasPermission("Settings.Read")]
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var rows = await _db.Set<MobileAppVersion>().AsNoTracking()
            .OrderByDescending(x => x.PublishedAtUtc)
            .Select(x => new { x.Id, x.Platform, x.LatestVersion, x.MinSupportedVersion, x.ForceUpdate,
                x.ReleaseNotes, x.ReleaseNotesAr, x.StoreUrl, x.IsActive, x.PublishedAtUtc })
            .ToListAsync(ct);
        return Ok(new { data = rows });
    }

    [HasPermission("Settings.Edit")]
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] VersionInput input, CancellationToken ct)
    {
        if (Validate(input) is { } err) return BadRequest(new ProblemDetails { Title = err, Status = 400 });
        var v = new MobileAppVersion
        {
            Platform = input.Platform!.Trim().ToLowerInvariant(),
            LatestVersion = input.LatestVersion!.Trim(),
            MinSupportedVersion = input.MinSupportedVersion!.Trim(),
            ForceUpdate = input.ForceUpdate,
            ReleaseNotes = input.ReleaseNotes,
            ReleaseNotesAr = input.ReleaseNotesAr,
            StoreUrl = input.StoreUrl?.Trim(),
            IsActive = input.IsActive,
            PublishedAtUtc = DateTime.UtcNow,
        };
        _db.Set<MobileAppVersion>().Add(v);
        await _db.SaveChangesAsync(ct);
        return Ok(new { v.Id });
    }

    [HasPermission("Settings.Edit")]
    [HttpPut("{id:long}")]
    public async Task<IActionResult> Update(long id, [FromBody] VersionInput input, CancellationToken ct)
    {
        if (Validate(input) is { } err) return BadRequest(new ProblemDetails { Title = err, Status = 400 });
        var v = await _db.Set<MobileAppVersion>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (v is null) return NotFound();
        v.Platform = input.Platform!.Trim().ToLowerInvariant();
        v.LatestVersion = input.LatestVersion!.Trim();
        v.MinSupportedVersion = input.MinSupportedVersion!.Trim();
        v.ForceUpdate = input.ForceUpdate;
        v.ReleaseNotes = input.ReleaseNotes;
        v.ReleaseNotesAr = input.ReleaseNotesAr;
        v.StoreUrl = input.StoreUrl?.Trim();
        v.IsActive = input.IsActive;
        v.PublishedAtUtc = DateTime.UtcNow;   // edits re-publish (the version check picks the newest active row)
        await _db.SaveChangesAsync(ct);
        return Ok(new { v.Id });
    }

    [HasPermission("Settings.Edit")]
    [HttpDelete("{id:long}")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var v = await _db.Set<MobileAppVersion>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (v is null) return NotFound();
        _db.Set<MobileAppVersion>().Remove(v);
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }
}
