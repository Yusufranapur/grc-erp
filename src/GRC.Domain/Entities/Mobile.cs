using GRC.Domain.Common;

namespace GRC.Domain.Entities;

/// <summary>
/// A registered mobile-app installation (Mobile App M1, 2026-07-14). One row per physical device install;
/// <see cref="DeviceId"/> is a client-generated GUID minted once per install and presented on every mobile
/// login. Refresh tokens and trusted-device tokens created from that install carry the same DeviceId, so
/// revoking the device (user self-service or admin) kills its sessions, its Remember-Me token, and its
/// push registration in one action. Unlike <see cref="DeviceToken"/> (a web-push FCM registration), this
/// is the device's identity/session anchor; its <see cref="FcmToken"/> mirrors the push token when granted.
/// </summary>
public class MobileDevice : BaseEntity
{
    public long UserId { get; set; }
    public User? User { get; set; }
    public string DeviceId { get; set; } = string.Empty;   // client-generated GUID, unique per install
    public string Platform { get; set; } = string.Empty;   // "android" | "ios"
    public string? Model { get; set; }                     // e.g. "Pixel 8", "iPhone 15"
    public string? OsVersion { get; set; }                 // e.g. "Android 15", "iOS 18.2"
    public string? AppVersion { get; set; }                // app semver at last contact, e.g. "1.0.3"
    public string? FcmToken { get; set; }                  // current FCM push token for this install (null until granted)
    public DateTime FirstSeenUtc { get; set; }
    public DateTime LastSeenUtc { get; set; }              // refreshed on login + token refresh
    public DateTime? RevokedAtUtc { get; set; }            // null = live; revoked devices cannot sign in
    public string? RevokedReason { get; set; }             // user-revoked | admin-revoked | ...
}

/// <summary>
/// Mobile app release channel (Mobile App M1): admin-managed per-platform version gate consumed by the
/// anonymous /api/mobile/v1/version check. A client below <see cref="MinSupportedVersion"/> (or when
/// <see cref="ForceUpdate"/> is on and it's below <see cref="LatestVersion"/>) gets a blocking
/// update-required screen; otherwise merely an optional-update banner. Only the newest ACTIVE row per
/// platform counts. Publish the build to the store/track first, then flip the row.
/// </summary>
public class MobileAppVersion : AuditableEntity, IAggregateRoot
{
    public string Platform { get; set; } = string.Empty;         // "android" | "ios"
    public string LatestVersion { get; set; } = string.Empty;    // semver "1.2.3"
    public string MinSupportedVersion { get; set; } = string.Empty;
    public bool ForceUpdate { get; set; }                        // true = anything below Latest must update
    public string? ReleaseNotes { get; set; }
    public string? ReleaseNotesAr { get; set; }
    public string? StoreUrl { get; set; }                        // store / internal-distribution link
    public bool IsActive { get; set; } = true;
    public DateTime PublishedAtUtc { get; set; }
}
