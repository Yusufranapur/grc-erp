using System.Text.Json;
using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

[ApiController]
[Route("api/v1/users")]
public class UsersController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    private readonly IPasswordService _pw;
    private readonly ICurrentUser _current;
    private readonly IRefreshTokenService _refresh;
    private readonly IPasswordResetService _reset;
    private readonly IConfiguration _config;

    public UsersController(IAppDbContext db, INumberGenerator numbers, IPasswordService pw, ICurrentUser current, IRefreshTokenService refresh, IPasswordResetService reset, IConfiguration config)
    { _db = db; _numbers = numbers; _pw = pw; _current = current; _refresh = refresh; _reset = reset; _config = config; }

    // Prefer the configured public URL (Production) so emailed links point at the public domain, not the tunnel origin.
    private string PublicBaseUrl()
    {
        var configured = _config["App:PublicBaseUrl"];
        return string.IsNullOrWhiteSpace(configured) ? $"{Request.Scheme}://{Request.Host}" : configured.TrimEnd('/');
    }

    public record UserDto(long Id, string EmployeeId, string UserName, string FullName, string? Email, string? Mobile,
        long? DepartmentId, string? DepartmentName, long? DesignationId, string? DesignationName,
        long? ReportingManagerId, long? ApprovalManagerId, decimal ApprovalLimit,
        UserStatus Status, bool IsSuperAdmin, DateTime? LastLoginUtc, int FailedLoginCount, DateTime? LockedUntilUtc, long[] RoleIds, string[] RoleNames);

    public record UserInput(string UserName, string FullName, string? Email, string? Mobile,
        long? DepartmentId, long? DesignationId, long? ReportingManagerId, long? ApprovalManagerId,
        decimal ApprovalLimit, UserStatus Status, bool IsSuperAdmin, string? Password, long[]? RoleIds);

    public record PasswordInput(string Password);

    private static UserDto Map(User u) => new(
        u.Id, u.EmployeeId, u.UserName, u.FullName, u.Email, u.Mobile,
        u.DepartmentId, u.Department?.Name, u.DesignationId, u.Designation?.Name,
        u.ReportingManagerId, u.ApprovalManagerId, u.ApprovalLimit, u.Status, u.IsSuperAdmin, u.LastLoginUtc, u.FailedLoginCount, u.LockedUntilUtc,
        u.UserRoles.Select(r => r.RoleId).ToArray(),
        u.UserRoles.Where(r => r.Role != null).Select(r => r.Role!.Name).ToArray());

    private IQueryable<User> WithIncludes() => _db.Set<User>()
        .Include(u => u.Department).Include(u => u.Designation)
        .Include(u => u.UserRoles).ThenInclude(r => r.Role!);

    [HttpGet, HasPermission("Users.Read")]
    public async Task<IActionResult> List([FromQuery] string? q, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = WithIncludes().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(q))
            query = query.Where(u => u.UserName.Contains(q) || u.FullName.Contains(q) || u.EmployeeId.Contains(q) || u.Email!.Contains(q));
        var total = await query.CountAsync(ct);
        var users = await query.OrderBy(u => u.UserName).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { data = users.Select(Map), page, pageSize, total });
    }

    [HttpGet("{id:long}"), HasPermission("Users.Read")]
    public async Task<IActionResult> Get(long id, CancellationToken ct)
    {
        var u = await WithIncludes().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        return u is null ? NotFound() : Ok(Map(u));
    }

    /// <summary>Eligible approvers/managers — excludes the current user (never appear in your own approver dropdown).</summary>
    [HttpGet("approvers"), HasPermission("Users.Read")]
    public async Task<IActionResult> Approvers(CancellationToken ct)
    {
        var meId = _current.UserId;
        var data = await _db.Set<User>().AsNoTracking()
            .Where(u => u.Status == UserStatus.Active && u.Id != meId)
            .OrderBy(u => u.FullName).Select(u => new { u.Id, u.FullName, u.UserName }).ToListAsync(ct);
        return Ok(new { data });
    }

    [HttpPost, HasPermission("Users.Create")]
    public async Task<IActionResult> Create([FromBody] UserInput input, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.UserName)) return BadRequest(new ProblemDetails { Title = "Username is required" });
        if (string.IsNullOrWhiteSpace(input.Password)) return BadRequest(new ProblemDetails { Title = "Password is required for a new user" });
        // Authorization (privilege-escalation) before input validation, so an unprivileged caller always gets 403.
        var reqRoles = (input.RoleIds ?? Array.Empty<long>()).Distinct().ToArray();
        if (await EscalationBlockAsync(input.IsSuperAdmin, currentRoleIds: Array.Empty<long>(), wantRoleIds: reqRoles, ct) is { } esc)
            return StatusCode(403, new ProblemDetails { Status = 403, Title = esc });
        if (await PasswordPolicy.ValidateAsync(_db, input.Password, input.UserName, ct) is { } pwErr) return BadRequest(new ProblemDetails { Title = pwErr });
        if (await _db.Set<User>().AnyAsync(u => u.UserName == input.UserName, ct))
            return Conflict(new ProblemDetails { Title = "That username is already taken" });

        var u = new User
        {
            EmployeeId = await _numbers.NextAsync("EMPLOYEE", null, ct),
            UserName = input.UserName.Trim(),
            FullName = input.FullName?.Trim() ?? input.UserName.Trim(),
            Email = input.Email?.Trim() ?? "",
            Mobile = input.Mobile?.Trim(),
            PasswordHash = _pw.Hash(input.Password),
            DepartmentId = input.DepartmentId,
            DesignationId = input.DesignationId,
            ReportingManagerId = input.ReportingManagerId,
            ApprovalManagerId = input.ApprovalManagerId,
            ApprovalLimit = input.ApprovalLimit,
            Status = input.Status,
            IsSuperAdmin = input.IsSuperAdmin,
            PasswordChangedUtc = DateTime.UtcNow,
        };
        foreach (var rid in (input.RoleIds ?? Array.Empty<long>()).Distinct())
            u.UserRoles.Add(new UserRole { RoleId = rid });
        _db.Set<User>().Add(u);
        await _db.SaveChangesAsync(ct);
        var saved = await WithIncludes().AsNoTracking().FirstAsync(x => x.Id == u.Id, ct);
        return Ok(Map(saved));
    }

    [HttpPut("{id:long}"), HasPermission("Users.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] UserInput input, CancellationToken ct)
    {
        var u = await _db.Set<User>().Include(x => x.UserRoles).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (u is null) return NotFound();

        // Privilege-escalation lockdown: only a super-admin may modify a super-admin account, change super-admin
        // status, or grant/revoke roles that administer identity/authz. A non-super-admin cannot elevate self or others.
        if (u.IsSuperAdmin && !_current.IsSuperAdmin)
            return StatusCode(403, new ProblemDetails { Status = 403, Title = "Only a super administrator can modify a super-admin account." });
        var currentRoleIds = u.UserRoles.Select(r => r.RoleId).ToArray();
        var wantRoleIds = (input.RoleIds ?? Array.Empty<long>()).Distinct().ToArray();
        var wasSuperAdmin = u.IsSuperAdmin;
        if (input.IsSuperAdmin != u.IsSuperAdmin && !_current.IsSuperAdmin)
            return StatusCode(403, new ProblemDetails { Status = 403, Title = "Only a super administrator can change super-admin status." });
        if (await EscalationBlockAsync(input.IsSuperAdmin, currentRoleIds, wantRoleIds, ct) is { } esc)
            return StatusCode(403, new ProblemDetails { Status = 403, Title = esc });

        // ── Phase 4 hardening ──
        // (a) SELF-EDIT GUARD: a non-super user editing their OWN account cannot change their approval routing
        //     or authority — manager fields steer who receives their approvals, the limit is financial authority,
        //     and roles/status are identity. Harmless self-edits (name, email, mobile, password) stay allowed.
        if (!_current.IsSuperAdmin && _current.UserId == id)
        {
            var rolesChanged = !wantRoleIds.OrderBy(x => x).SequenceEqual(currentRoleIds.OrderBy(x => x));
            if (input.ReportingManagerId != u.ReportingManagerId || input.ApprovalManagerId != u.ApprovalManagerId
                || input.ApprovalLimit != u.ApprovalLimit || input.Status != u.Status || rolesChanged)
                return StatusCode(403, new ProblemDetails { Status = 403, Title = "You cannot change your own managers, approval limit, status or roles — another administrator must make that change (segregation of duties)." });
        }
        // (b) APPROVAL LIMIT = financial authority: only a super administrator may change anyone's limit.
        if (!_current.IsSuperAdmin && input.ApprovalLimit != u.ApprovalLimit)
            return StatusCode(403, new ProblemDetails { Status = 403, Title = "Only a super administrator can change a user's approval limit (financial authority)." });
        // (c) VISIBILITY: when a non-super admin changes someone's roles or approval routing, every super admin
        //     gets an in-app alert — sensitive identity changes never happen quietly.
        var sensitiveChanged = !_current.IsSuperAdmin &&
            (!wantRoleIds.OrderBy(x => x).SequenceEqual(currentRoleIds.OrderBy(x => x))
             || input.ApprovalManagerId != u.ApprovalManagerId || input.ReportingManagerId != u.ReportingManagerId);
        if (sensitiveChanged)
        {
            var superIds = await _db.Set<User>().Where(x => x.IsSuperAdmin && x.Status == UserStatus.Active).Select(x => x.Id).ToListAsync(ct);
            foreach (var sid in superIds.Where(s => s != _current.UserId))
                _db.Set<Notification>().Add(new Notification
                {
                    UserId = sid, Title = "User security settings changed",
                    Body = $"{_current.UserName} changed roles/approval routing for {u.UserName} — review in Users if unexpected.",
                    Link = "#users", Type = NotificationType.Alert, EmailEligible = false, CreatedAtUtc = DateTime.UtcNow,
                });
        }

        // Phase 2: a user holding ACTIVE custody money cannot be deactivated — the money would be orphaned.
        // Settle or cancel their custody first (the custody screen shows what they hold).
        if (u.Status != input.Status && input.Status != UserStatus.Active
            && await _db.Set<CustodyAssignment>().AnyAsync(c => c.AssigneeId == u.Id
                && c.Status != CustodyAssignmentStatus.Settled && c.Status != CustodyAssignmentStatus.Cancelled, ct))
            return Conflict(new ProblemDetails { Status = 409, Title = $"{u.FullName} still holds unsettled custody money — settle or cancel their custody assignments before deactivating the account." });

        u.UserName = input.UserName.Trim();
        u.FullName = input.FullName?.Trim() ?? u.UserName;
        u.Email = input.Email?.Trim() ?? "";
        u.Mobile = input.Mobile?.Trim();
        u.DepartmentId = input.DepartmentId;
        u.DesignationId = input.DesignationId;
        u.ReportingManagerId = input.ReportingManagerId;
        u.ApprovalManagerId = input.ApprovalManagerId;
        u.ApprovalLimit = input.ApprovalLimit;
        u.Status = input.Status;
        u.IsSuperAdmin = input.IsSuperAdmin;
        var passwordChanged = false;
        if (!string.IsNullOrWhiteSpace(input.Password))
        {
            if (await PasswordPolicy.ValidateAsync(_db, input.Password, u.UserName, ct) is { } pwErr) return BadRequest(new ProblemDetails { Title = pwErr });
            u.PasswordHash = _pw.Hash(input.Password);
            u.PasswordChangedUtc = DateTime.UtcNow;
            passwordChanged = true;
        }

        var want = wantRoleIds.ToHashSet();
        u.UserRoles.Where(r => !want.Contains(r.RoleId)).ToList().ForEach(r => _db.Set<UserRole>().Remove(r));
        foreach (var rid in want.Where(rid => u.UserRoles.All(r => r.RoleId != rid)))
            u.UserRoles.Add(new UserRole { RoleId = rid });

        // Explicit RBAC-change audit: role assignments (UserRole) and super-admin flips aren't captured by the
        // entity interceptor (UserRole is a separate table; the parent row only shows scalar changes).
        var added = want.Except(currentRoleIds).ToArray();
        var removed = currentRoleIds.Except(want).ToArray();
        if (added.Length > 0 || removed.Length > 0 || input.IsSuperAdmin != wasSuperAdmin)
            _db.Set<AuditLog>().Add(new AuditLog
            {
                UserId = _current.UserId, Module = "Users", Action = "RbacChange",
                EntityType = "User", EntityId = id.ToString(), WhenUtc = DateTime.UtcNow,
                BeforeJson = JsonSerializer.Serialize(new { roleIds = currentRoleIds, isSuperAdmin = wasSuperAdmin }),
                AfterJson = JsonSerializer.Serialize(new { rolesAdded = added, rolesRemoved = removed, isSuperAdmin = input.IsSuperAdmin }),
            });

        await _db.SaveChangesAsync(ct);
        // If an admin changed someone's password, drop all that user's live sessions so any hijacker is logged out.
        if (passwordChanged)
        {
            await _refresh.RevokeAllForUserAsync(id, ClientIp(), "password-changed", ct);
            await _db.Set<TrustedDevice>().Where(d => d.UserId == id && d.RevokedAtUtc == null)
                .ExecuteUpdateAsync(x => x.SetProperty(d => d.RevokedAtUtc, DateTime.UtcNow).SetProperty(d => d.RevokedReason, "password-changed"), ct);
        }
        var saved = await WithIncludes().AsNoTracking().FirstAsync(x => x.Id == id, ct);
        return Ok(Map(saved));
    }

    [HttpPost("{id:long}/reset-password"), HasPermission("Users.Edit")]
    public async Task<IActionResult> ResetPassword(long id, [FromBody] PasswordInput input, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.Password)) return BadRequest(new ProblemDetails { Title = "Password is required" });
        var u = await _db.Set<User>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (u is null) return NotFound();
        if (u.IsSuperAdmin && !_current.IsSuperAdmin)
            return StatusCode(403, new ProblemDetails { Status = 403, Title = "Only a super administrator can reset a super-admin's password." });
        if (await PasswordPolicy.ValidateAsync(_db, input.Password, u.UserName, ct) is { } pwErr) return BadRequest(new ProblemDetails { Title = pwErr });
        u.PasswordHash = _pw.Hash(input.Password);
        u.PasswordChangedUtc = DateTime.UtcNow;
        u.MustChangePassword = true;                 // the target picks their own secret at next login
        await _db.SaveChangesAsync(ct);
        // Reset ends every existing session for that account (a compromised session can't survive the reset).
        await _refresh.RevokeAllForUserAsync(id, ClientIp(), "password-reset", ct);
        await _db.Set<TrustedDevice>().Where(d => d.UserId == id && d.RevokedAtUtc == null)
            .ExecuteUpdateAsync(x => x.SetProperty(d => d.RevokedAtUtc, DateTime.UtcNow).SetProperty(d => d.RevokedReason, "password-reset"), ct);
        return NoContent();
    }

    /// <summary>Super Admin / Admin (anyone with Users.Edit): unlock a locked account — clears the lockout window and the failed-attempt counter.</summary>
    [HttpPost("{id:long}/unlock"), HasPermission("Users.Edit")]
    public async Task<IActionResult> Unlock(long id, CancellationToken ct)
    {
        var u = await WithIncludes().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (u is null) return NotFound();
        if (u.IsSuperAdmin && !_current.IsSuperAdmin)
            return StatusCode(403, new ProblemDetails { Status = 403, Title = "Only a super administrator can unlock a super-admin account." });
        var wasLocked = u.Status == UserStatus.Locked || u.LockedUntilUtc != null;
        if (u.Status == UserStatus.Locked) u.Status = UserStatus.Active;
        u.FailedLoginCount = 0;
        u.LockedUntilUtc = null;
        if (wasLocked)
            _db.Set<Notification>().Add(new Notification
            {
                UserId = u.Id, Title = "Your account was unlocked",
                Body = "An administrator unlocked your account — you can sign in again.",
                Link = "#dashboard", Type = NotificationType.Info, EmailEligible = true, CreatedAtUtc = DateTime.UtcNow,
            });
        await _db.SaveChangesAsync(ct);
        return Ok(Map(u));
    }

    /// <summary>Admin (Users.Edit): trigger the secure email-link reset flow on a user's behalf — no password is
    /// ever shown to the admin; the user gets the same single-use link as self-service forgot-password.</summary>
    [HttpPost("{id:long}/send-reset-link"), HasPermission("Users.Edit")]
    public async Task<IActionResult> SendResetLink(long id, CancellationToken ct)
    {
        var u = await _db.Set<User>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (u is null) return NotFound();
        if (u.Status == UserStatus.Disabled) return BadRequest(new ProblemDetails { Title = "This account is disabled.", Status = 400 });
        if (string.IsNullOrWhiteSpace(u.Email)) return BadRequest(new ProblemDetails { Title = "This user has no email address on file.", Status = 400 });
        var sent = await _reset.IssueAndSendAsync(u, PublicBaseUrl(), ClientIp(), "AdminInitiated", ct);
        _db.Set<AuditLog>().Add(new AuditLog
        {
            UserId = _current.UserId, Module = "Users", Action = "SentResetLink", EntityType = "User", EntityId = id.ToString(),
            WhenUtc = DateTime.UtcNow, IpAddress = ClientIp(), UserAgent = Request.Headers.UserAgent.ToString(),
        });
        await _db.SaveChangesAsync(ct);
        return sent
            ? Ok(new { sent = true, message = "A password-reset link has been emailed to the user." })
            : StatusCode(502, new ProblemDetails { Title = "Couldn’t send the email — check SMTP settings in Company & Branding.", Status = 502 });
    }

    /// <summary>Active sessions (live refresh tokens) for a user — for the account-security view.</summary>
    [HttpGet("{id:long}/sessions"), HasPermission("Users.Read")]
    public async Task<IActionResult> Sessions(long id, CancellationToken ct)
    {
        if (!await _db.Set<User>().AnyAsync(x => x.Id == id, ct)) return NotFound();
        var data = await _refresh.ListSessionsAsync(id, ct);
        return Ok(new { data });
    }

    /// <summary>Force sign-out on all of a user's devices (revoke every live session).</summary>
    [HttpPost("{id:long}/revoke-sessions"), HasPermission("Users.Edit")]
    public async Task<IActionResult> RevokeSessions(long id, CancellationToken ct)
    {
        var u = await _db.Set<User>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (u is null) return NotFound();
        if (u.IsSuperAdmin && !_current.IsSuperAdmin)
            return StatusCode(403, new ProblemDetails { Status = 403, Title = "Only a super administrator can revoke a super-admin's sessions." });
        await _refresh.RevokeAllForUserAsync(id, ClientIp(), "admin-revoked", ct);
        // Admin "force re-verification" rule: dropping the sessions also drops Remember-Me → next login needs the OTP.
        await _db.Set<TrustedDevice>().Where(d => d.UserId == id && d.RevokedAtUtc == null)
            .ExecuteUpdateAsync(x => x.SetProperty(d => d.RevokedAtUtc, DateTime.UtcNow).SetProperty(d => d.RevokedReason, "admin-revoked"), ct);
        return NoContent();
    }

    [HttpDelete("{id:long}"), HasPermission("Users.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        if (_current.UserId == id) return BadRequest(new ProblemDetails { Title = "You cannot delete your own account" });
        var u = await _db.Set<User>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (u is null) return NotFound();
        if (u.IsSuperAdmin && !_current.IsSuperAdmin)
            return StatusCode(403, new ProblemDetails { Status = 403, Title = "Only a super administrator can delete a super-admin account." });
        if (u.IsSuperAdmin && await _db.Set<User>().CountAsync(x => x.IsSuperAdmin, ct) <= 1)
            return BadRequest(new ProblemDetails { Title = "Cannot delete the last super administrator" });
        // Phase 2: holders of unsettled custody money cannot be deleted — settle/cancel their custody first.
        if (await _db.Set<CustodyAssignment>().AnyAsync(c => c.AssigneeId == id
                && c.Status != CustodyAssignmentStatus.Settled && c.Status != CustodyAssignmentStatus.Cancelled, ct))
            return Conflict(new ProblemDetails { Status = 409, Title = $"{u.FullName} still holds unsettled custody money — settle or cancel their custody assignments first." });
        _db.Set<User>().Remove(u);
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    /// <summary>Returns a 403 message if the (non-super-admin) caller is trying to escalate privilege: grant
    /// super-admin, or add/remove a role that administers Users/Roles/ApprovalMatrix. Null = allowed.</summary>
    private string? ClientIp() => HttpContext.Connection.RemoteIpAddress?.ToString();

    private async Task<string?> EscalationBlockAsync(bool wantSuperAdmin, long[] currentRoleIds, long[] wantRoleIds, CancellationToken ct)
    {
        if (_current.IsSuperAdmin) return null;
        if (wantSuperAdmin) return "Only a super administrator can grant super-admin.";
        var sensitive = await RbacGuard.SensitiveRoleIdsAsync(_db, ct);
        var cur = currentRoleIds.ToHashSet();
        var want = wantRoleIds.ToHashSet();
        var touched = sensitive.Where(rid => cur.Contains(rid) != want.Contains(rid)).ToArray();
        return touched.Length > 0
            ? "Only a super administrator can assign or remove roles that administer users, roles, or the approval matrix."
            : null;
    }

}
