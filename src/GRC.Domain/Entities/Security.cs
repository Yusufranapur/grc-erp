using GRC.Domain.Common;

namespace GRC.Domain.Entities;

// ════════════════════════ MODULE 1: ORGANIZATION & SECURITY ════════════════════════

public class Department : AuditableEntity, IAggregateRoot
{
    public string Code { get; set; } = string.Empty;        // auto: DEP-####
    public string Name { get; set; } = string.Empty;
    public long? ParentDepartmentId { get; set; }
    public Department? ParentDepartment { get; set; }
    public bool IsActive { get; set; } = true;

    public ICollection<User> Users { get; set; } = new List<User>();
}

public class Designation : AuditableEntity
{
    public string Name { get; set; } = string.Empty;
    public int Level { get; set; }                          // seniority rank (used by approval routing)
    public bool IsActive { get; set; } = true;
}

public class User : AuditableEntity, IAggregateRoot
{
    public string EmployeeId { get; set; } = string.Empty;  // auto: EMP-####
    public string UserName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string? Mobile { get; set; }

    public long? DepartmentId { get; set; }
    public Department? Department { get; set; }
    public long? DesignationId { get; set; }
    public Designation? Designation { get; set; }

    // Reporting & approval hierarchy (self-references) — drives automatic approver selection.
    public long? ReportingManagerId { get; set; }
    public User? ReportingManager { get; set; }
    public long? ApprovalManagerId { get; set; }
    public User? ApprovalManager { get; set; }

    /// <summary>Maximum value (KD) this user may personally approve before escalation.</summary>
    public decimal ApprovalLimit { get; set; }

    public UserStatus Status { get; set; } = UserStatus.Active;
    public bool IsSuperAdmin { get; set; }                  // bypasses project-scoping & sees all
    public DateTime? LastLoginUtc { get; set; }
    public int FailedLoginCount { get; set; }               // consecutive failed logins; resets on success
    public DateTime? LockedUntilUtc { get; set; }           // lockout window (auto-unlocks after); admins can unlock anytime
    public DateTime? PasswordChangedUtc { get; set; }       // when the password was last set (audit / expiry)
    public bool MustChangePassword { get; set; }            // forces a change on next login (set on admin reset)
    public bool EmailNotificationsEnabled { get; set; } = true; // email a copy of this user's in-app notifications

    /// <summary>
    /// Skips the email-OTP second factor for THIS account only, while OTP stays enforced company-wide.
    /// Exists for accounts that cannot receive the code — notably the Apple/Google app-review account, whose
    /// reviewers have no access to a company mailbox. An exempt account is password-only, so it must be
    /// least-privilege (read-only), carry a long random password, and be disabled once the review is done.
    /// Deliberately NOT exposed in the admin UI: it is set directly in the database so it can't be toggled
    /// casually, and every exempt sign-in is stamped "OtpSkippedExempt" in the auth audit trail.
    /// </summary>
    public bool OtpExempt { get; set; }

    public ICollection<UserRole> UserRoles { get; set; } = new List<UserRole>();
    public ICollection<ProjectMember> ProjectMemberships { get; set; } = new List<ProjectMember>();
}

public class Role : AuditableEntity, IAggregateRoot
{
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public bool IsSystem { get; set; }                      // seeded roles can't be deleted
    public bool IsCheckerRole { get; set; }                 // approver-type role (admins/managers)

    public ICollection<UserRole> UserRoles { get; set; } = new List<UserRole>();
    public ICollection<RolePermission> RolePermissions { get; set; } = new List<RolePermission>();
}

/// <summary>A grantable capability = (Module, Action). Seeded; referenced by RolePermission.</summary>
public class Permission : BaseEntity
{
    public string Module { get; set; } = string.Empty;     // e.g. "Projects", "Procurement.PurchaseOrder"
    public PermissionAction Action { get; set; }
    public string Code { get; set; } = string.Empty;       // e.g. "Projects.Approve"
    public string? Description { get; set; }
}

public class RolePermission : BaseEntity
{
    public long RoleId { get; set; }
    public Role? Role { get; set; }
    public long PermissionId { get; set; }
    public Permission? Permission { get; set; }
    public PermissionAction Level { get; set; }            // granted level for this role/module
}

public class UserRole : BaseEntity
{
    public long UserId { get; set; }
    public User? User { get; set; }
    public long RoleId { get; set; }
    public Role? Role { get; set; }
}

/// <summary>
/// A long-lived refresh token (rotated on every use). Only the SHA-256 <see cref="TokenHash"/> is
/// persisted — the raw token is shown to the client once and never stored, so a DB leak can't be replayed.
/// Rotation + reuse-detection: using an already-revoked token signals theft and revokes the whole family.
/// </summary>
public class RefreshToken : BaseEntity
{
    public long UserId { get; set; }
    public User? User { get; set; }
    public string TokenHash { get; set; } = string.Empty;   // SHA-256 (hex) of the raw token
    public DateTime CreatedUtc { get; set; }
    public DateTime ExpiresUtc { get; set; }
    public string? CreatedByIp { get; set; }
    public DateTime? RevokedUtc { get; set; }
    public string? RevokedByIp { get; set; }
    public string? RevokedReason { get; set; }              // rotated | logout | reuse-detected | user-disabled
    public long? ReplacedByTokenId { get; set; }            // rotation chain (forensics)
    public string? DeviceId { get; set; }                   // mobile install this session belongs to (null = web); carried across rotations so revoking a device kills its session chain
}

/// <summary>
/// A single-use, short-lived password-reset token. Only the SHA-256 <see cref="TokenHash"/> is persisted
/// (the raw token travels only in the emailed link), so a DB leak can't be replayed. Consumed exactly once
/// (<see cref="UsedAtUtc"/>) and expires (<see cref="ExpiresUtc"/>, typically 15 min). Issuing a new token
/// invalidates the user's other unused tokens.
/// </summary>
public class PasswordResetToken : BaseEntity
{
    public long UserId { get; set; }
    public User? User { get; set; }
    public string TokenHash { get; set; } = string.Empty;   // SHA-256 (hex) of the raw token
    public DateTime CreatedUtc { get; set; }
    public DateTime ExpiresUtc { get; set; }
    public DateTime? UsedAtUtc { get; set; }                 // null = unused; set once when consumed
    public string? CreatedByIp { get; set; }
    public string Purpose { get; set; } = "SelfService";     // SelfService | AdminInitiated (audit/forensics)
}

/// <summary>
/// Recent password hashes for a user, so a reset/change can reject reuse of the last N passwords.
/// Only hashes are stored (never plaintext). Pruned to the configured depth on each new entry.
/// </summary>
public class PasswordHistory : BaseEntity
{
    public long UserId { get; set; }
    public User? User { get; set; }
    public string PasswordHash { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; }
}

/// <summary>
/// One login-OTP challenge: created after a correct password when email OTP is enabled, consumed by a
/// correct code. Only the SHA-256 <see cref="CodeHash"/> is persisted (the code travels only in the email);
/// the client holds the opaque <see cref="ChallengeToken"/> between login and verify. Wrong codes count up
/// <see cref="Attempts"/>; at the limit the account is temporarily locked. Resends regenerate the code on
/// the SAME challenge up to the resend limit. Issuing a new challenge invalidates the user's open ones.
/// </summary>
public class LoginOtpChallenge : BaseEntity
{
    public long UserId { get; set; }
    public User? User { get; set; }
    public string ChallengeToken { get; set; } = string.Empty;  // opaque GUID handle held by the client
    public string CodeHash { get; set; } = string.Empty;        // SHA-256(code + ":" + ChallengeToken)
    public DateTime CreatedUtc { get; set; }
    public DateTime ExpiresUtc { get; set; }
    public int Attempts { get; set; }
    public int ResendCount { get; set; }
    public DateTime? ConsumedAtUtc { get; set; }                // null = open; set once on success or lockout
    public string? Ip { get; set; }
    public string? UserAgent { get; set; }
}

/// <summary>
/// A "Remember me" trusted device: after a successful OTP the user may trust THIS browser for N days —
/// a random 256-bit token goes into an HttpOnly cookie and only its SHA-256 hash is stored here. While
/// valid (not expired/revoked, same browser+OS family), password login skips the OTP. Revoked by the
/// user (My trusted devices), by any password change/reset, or by an admin force sign-out.
/// </summary>
public class TrustedDevice : BaseEntity
{
    public long UserId { get; set; }
    public User? User { get; set; }
    public string TokenHash { get; set; } = string.Empty;       // SHA-256 (hex) of the raw cookie token
    public string? DeviceName { get; set; }                     // parsed for display: "Chrome · Windows"
    public string? UserAgent { get; set; }                      // full UA at creation (browser-change detection)
    public string? Ip { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime ExpiresUtc { get; set; }
    public DateTime? LastUsedUtc { get; set; }
    public DateTime? RevokedAtUtc { get; set; }                 // null = live
    public string? RevokedReason { get; set; }
    public string? DeviceId { get; set; }                       // mobile install this trust belongs to (null = browser cookie); lets a device revoke also drop its Remember-Me
}

// Org chart / approval hierarchy is the single source of truth on User
// (ReportingManagerId + ApprovalManagerId). A separate edge table was intentionally
// dropped to avoid two competing representations of the same relationship.
