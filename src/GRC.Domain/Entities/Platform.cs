using GRC.Domain.Common;

namespace GRC.Domain.Entities;

// ════════════════════════ PLATFORM: numbering, audit, notifications, settings ════════════════════════

/// <summary>
/// Concurrency-safe document numbering. One row per (Key, Scope, Year?, ProjectId?).
/// NextValue is incremented atomically (UPDLOCK) inside the document's insert transaction.
/// </summary>
public class NumberSequence : AuditableEntity
{
    public string Key { get; set; } = string.Empty;        // e.g. "PROJECT", "PO", "INVOICE"
    public string Prefix { get; set; } = string.Empty;     // e.g. "PRJ"
    public int Pad { get; set; } = 4;                      // zero-pad width
    public long NextValue { get; set; } = 1;
    public SequenceScope Scope { get; set; } = SequenceScope.Global;
    public int? Year { get; set; }                         // set when Scope = Yearly
    public long? ProjectId { get; set; }                   // set when Scope = Project
    public string Format { get; set; } = "{prefix}-{seq}"; // tokens: {prefix} {year} {seq} {project}
    public bool IsActive { get; set; } = true;
}

/// <summary>Immutable, append-only audit record written by the SaveChanges interceptor.</summary>
public class AuditLog : BaseEntity
{
    public long? UserId { get; set; }
    public string Module { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;     // Created | Updated | Deleted | Approved …
    public string EntityType { get; set; } = string.Empty;
    public string EntityId { get; set; } = string.Empty;
    public DateTime WhenUtc { get; set; }
    public string? BeforeJson { get; set; }
    public string? AfterJson { get; set; }
    public string? IpAddress { get; set; }
    public string? UserAgent { get; set; }                 // requesting browser/device (best-effort)
}

public class ActivityLog : BaseEntity
{
    public long? UserId { get; set; }
    public string EntityType { get; set; } = string.Empty;
    public string EntityId { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public DateTime WhenUtc { get; set; }
}

public class Notification : BaseEntity
{
    public long UserId { get; set; }
    public User? User { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public string? Link { get; set; }                      // deep link to the entity
    public NotificationType Type { get; set; } = NotificationType.Info;
    public bool IsRead { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public bool IsArchived { get; set; }                   // archived = hidden from the inbox default view (kept for history)
    public DateTime? EmailedAtUtc { get; set; }            // set once the background emailer has sent this by email
    public bool EmailEligible { get; set; } = true;        // false = in-app only (bell), no email. Approval-needed
                                                            // notices go in-app to the whole approver role but are
                                                            // email-eligible ONLY for the submitter's approval manager.
    public DateTime? PushedAtUtc { get; set; }             // set once the background pusher has sent this via FCM web push
}

/// <summary>
/// A browser/device registration for Web Push (Firebase Cloud Messaging). One row per user × browser.
/// The FCM registration token is what the server targets; it's rotated by the browser and pruned here when
/// FCM reports it dead. Registered after the user grants notification permission (opt-in).
/// </summary>
public class DeviceToken : BaseEntity
{
    public long UserId { get; set; }
    public User? User { get; set; }
    public string Token { get; set; } = string.Empty;      // FCM registration token (unique)
    public string? DeviceName { get; set; }                // parsed from the user agent (e.g. "Chrome on Windows")
    public DateTime CreatedAtUtc { get; set; }
    public DateTime LastSeenUtc { get; set; }              // refreshed each time the same browser re-registers
}

public class AppSetting : AuditableEntity
{
    public string Key { get; set; } = string.Empty;
    public string? Value { get; set; }
    public string? Category { get; set; }                  // e.g. "Smtp", "Branding"
}

/// <summary>
/// A point-in-time snapshot of the whole System Configuration (all sections, secrets included),
/// stored as ONE SecretCipher-encrypted JSON blob. Taken automatically before every import/restore
/// and on demand (export). Restore = decrypt blob → write values back through the settings service
/// (so every restored value is re-audited like a normal edit).
/// </summary>
public class ConfigSnapshot : BaseEntity
{
    public DateTime TakenAtUtc { get; set; }
    public long? TakenById { get; set; }
    public string Reason { get; set; } = string.Empty;     // "export" | "before-import" | "before-restore" | "manual"
    public string Blob { get; set; } = string.Empty;       // enc:v1:… (never plaintext)
}

/// <summary>
/// Per-user notification delivery preferences (Mobile Phase 2). Governs the PUSH channel only — the in-app
/// bell always records everything (muting a category never hides history). One row per user; absent = the
/// permissive defaults below (push on, nothing muted, no quiet hours). Email stays governed by
/// <see cref="User.EmailNotificationsEnabled"/> and the per-notification EmailEligible flag.
/// </summary>
public class NotificationPreference : BaseEntity
{
    public long UserId { get; set; }
    public User? User { get; set; }
    public bool PushEnabled { get; set; } = true;          // master switch for this user's push
    public string? MutedCategories { get; set; }           // CSV of category names to suppress from push (e.g. "Financial,Procurement")
    public bool QuietHoursEnabled { get; set; }
    public int QuietStartMinutes { get; set; } = 1320;     // minutes from local midnight; 1320 = 22:00
    public int QuietEndMinutes { get; set; } = 420;        // 420 = 07:00 (wraps past midnight when start > end)
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
}

public class CompanyProfile : AuditableEntity
{
    public string Name { get; set; } = string.Empty;
    public string? Logo { get; set; }
    public string? Address { get; set; }
    public string? TaxNumber { get; set; }
    public string Currency { get; set; } = "KD";
    public decimal DefaultVatPct { get; set; } = 0m;
    public decimal DefaultRetentionPct { get; set; } = 0m;

    // ── Branding master — read by the centralized document engine at render time, so changes
    //    flow into every future PDF automatically (no template redesign). Images are base64 data URIs. ──
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? Website { get; set; }
    public string? BrandColor { get; set; }        // hex, e.g. "#3B4CB8"
    public string? StampImage { get; set; }        // company stamp (base64 data URI)
    public string? SignatureImage { get; set; }    // authorized signature (base64 data URI)
    public string? BackgroundLogo { get; set; }    // optional faint background logo / watermark (base64 data URI)
    public int? BackgroundLogoOpacity { get; set; } // 0–100 (% visibility of the background logo); default 50

    // ── Email / SMTP (self-service; outbound email stays OFF until configured + enabled) ──
    public bool SmtpEnabled { get; set; }
    public string? SmtpHost { get; set; }
    public int SmtpPort { get; set; } = 587;
    public bool SmtpUseSsl { get; set; } = true;
    public string? SmtpUsername { get; set; }
    public string? SmtpPassword { get; set; }
    public string? SmtpFromEmail { get; set; }
    public string? SmtpFromName { get; set; }

    // ── Sign in with Microsoft (Entra ID / Azure AD OIDC) — opt-in; stays OFF until configured + enabled. ──
    //    Users click "Sign in with Microsoft", authenticate at Microsoft (incl. Authenticator number-matching
    //    MFA if the tenant enforces it), and are matched to an existing ERP user by email. The client secret
    //    is write-only (never returned by the settings API), mirroring the SMTP password.
    public bool MicrosoftAuthEnabled { get; set; }
    public string? MicrosoftTenantId { get; set; }     // tenant GUID (single-tenant) or "organizations"/"common"
    public string? MicrosoftClientId { get; set; }     // Application (client) ID from the Azure app registration
    public string? MicrosoftClientSecret { get; set; } // client secret value (write-only)

    // ── Cloudflare Turnstile (bot protection) — part of the reusable Security Framework; opt-in, OFF until
    //    configured + enabled. All tokens are verified SERVER-SIDE against Cloudflare's siteverify API. The
    //    secret key is write-only (never returned by the settings API), like the SMTP/Microsoft secrets. ──
    public bool TurnstileEnabled { get; set; }
    public string? TurnstileSiteKey { get; set; }      // public site key (rendered in the widget)
    public string? TurnstileSecretKey { get; set; }    // secret key (write-only; used only server-side)
    public int CaptchaFailThreshold { get; set; }      // require the CAPTCHA only after N failed sign-ins (0 = always, when enabled)

    // ── Cost control (budget gate) — SAP/Oracle-style graduated control, admin-configurable.
    //    Company-wide default mode; individual projects may override (e.g. Track for cost-to-cost jobs). ──
    public CostControlMode BudgetControlMode { get; set; } = CostControlMode.Block;
    public int BudgetWarnThresholdPct { get; set; } = 80;   // notify the PM when a cost center passes this % consumed

    // ── Login OTP (email verification after the password) + Remember-Me trusted devices.
    //    OFF until an admin enables it (requires SMTP). All admin-configurable without code changes. ──
    public bool OtpEnabled { get; set; }
    public int OtpLength { get; set; } = 6;            // digits in the code (4–8)
    public int OtpExpiryMinutes { get; set; } = 10;    // code validity window
    public int OtpMaxAttempts { get; set; } = 5;       // wrong codes before a temporary account lock
    public int OtpMaxResends { get; set; } = 3;        // resends per challenge
    public int OtpRememberDays { get; set; } = 7;      // Remember-Me trusted-device lifetime

    // ── Web Push (Firebase Cloud Messaging). Operational on/off toggle; the Firebase keys live in
    //    appsettings (Firebase section). OFF until an admin enables it AND the server is configured. ──
    public bool PushEnabled { get; set; }

    // ── Online payments (UPayments gateway) — OFF until configured + enabled. The API token is write-only
    //    and encrypted at rest (same SecretCipher scheme as the SMTP password). Multivendor split: when an
    //    IBAN + commission are set, each charge carries extraMerchantData so the gateway itself settles the
    //    partner commission and deposits the remainder to the sub-merchant IBAN (no manual transfers). ──
    public bool UpayEnabled { get; set; }
    public string? UpayApiToken { get; set; }              // Bearer token (write-only; encrypted at rest)
    public string? UpayBaseUrl { get; set; }               // default sandbox: https://sandboxapi.upayments.com/api/v1
    public bool UpayMultivendor { get; set; }              // ON → send extraMerchantData split on every charge
    public string? UpaySubMerchantIban { get; set; }       // company (sub-merchant) IBAN that receives the remainder
    public decimal UpayCommissionFixed { get; set; }       // main-merchant fixed commission per transaction (KD)
}

/// <summary>
/// Secure EXTERNAL share link (Deep Linking engine): lets a client/vendor open one document's CLIENT-COPY
/// PDF via a tokenized URL - no login, view-only, time-boxed, optional password, revocable, fully audited.
/// The raw token appears only in the URL handed to the creator; the DB stores its SHA-256.
/// </summary>
public class ShareLink : AuditableEntity, IAggregateRoot
{
    public string TokenHash { get; set; } = string.Empty;   // SHA-256 hex of the URL token
    public string EntityType { get; set; } = string.Empty;  // Quotation | PurchaseOrder | Invoice
    public long EntityId { get; set; }
    public string? DocNo { get; set; }                      // denormalized for the management list
    public DateTime ExpiresAtUtc { get; set; }
    public string? PasswordHash { get; set; }               // optional viewer password: SHA-256(pw + ":" + TokenHash)
    public int WrongPasswordCount { get; set; }             // link locks after too many wrong passwords
    public DateTime? RevokedAtUtc { get; set; }
    public int AccessCount { get; set; }
    public DateTime? LastAccessAtUtc { get; set; }
    public string? LastAccessIp { get; set; }
}

/// <summary>BI R4: a saved report + filters emailed on a schedule. Admin-managed (Reports.FullControl);
/// scheduled runs use company-wide scope, so treat recipients as management-level.</summary>
public class ReportSchedule : AuditableEntity, IAggregateRoot
{
    public string ReportKey { get; set; } = string.Empty;   // must match the report catalog
    public string? FiltersJson { get; set; }                // {"projectId":1,"status":"Approved"} — date window is derived per run
    public ScheduleFrequency Frequency { get; set; } = ScheduleFrequency.Weekly;
    public string Recipients { get; set; } = string.Empty;  // comma/semicolon-separated email addresses
    public string Format { get; set; } = "xlsx";            // xlsx | pdf
    public bool IsActive { get; set; } = true;
    public DateTime NextRunUtc { get; set; }
    public DateTime? LastRunUtc { get; set; }
    public string? LastResult { get; set; }                 // last send outcome, shown in the admin list
}
