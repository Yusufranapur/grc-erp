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
[Route("api/v1/roles")]
public class RolesController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _current;
    public RolesController(IAppDbContext db, ICurrentUser current) { _db = db; _current = current; }

    public record RoleDto(long Id, string Name, string? Description, bool IsSystem, bool IsCheckerRole, int UserCount);
    public record RoleInput(string Name, string? Description, bool IsCheckerRole);
    public record MatrixRow(long PermissionId, string Module, string Action, string Code, PermissionAction Level);
    public record MatrixItem(long PermissionId, PermissionAction Level);

    [HttpGet, HasPermission("Roles.Read")]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var data = await _db.Set<Role>().AsNoTracking().OrderBy(r => r.Name)
            .Select(r => new RoleDto(r.Id, r.Name, r.Description, r.IsSystem, r.IsCheckerRole,
                _db.Set<UserRole>().Count(ur => ur.RoleId == r.Id)))
            .ToListAsync(ct);
        return Ok(new { data, page = 1, pageSize = data.Count, total = data.Count });
    }

    [HttpPost, HasPermission("Roles.Create")]
    public async Task<IActionResult> Create([FromBody] RoleInput input, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.Name)) return BadRequest(new ProblemDetails { Title = "Name is required" });
        if (await _db.Set<Role>().AnyAsync(r => r.Name == input.Name, ct))
            return Conflict(new ProblemDetails { Title = "A role with that name already exists" });
        var r = new Role { Name = input.Name.Trim(), Description = input.Description, IsCheckerRole = input.IsCheckerRole, IsSystem = false };
        _db.Set<Role>().Add(r);
        await _db.SaveChangesAsync(ct);
        return Ok(new RoleDto(r.Id, r.Name, r.Description, r.IsSystem, r.IsCheckerRole, 0));
    }

    [HttpPut("{id:long}"), HasPermission("Roles.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] RoleInput input, CancellationToken ct)
    {
        var r = await _db.Set<Role>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        if (r.Name is "Super Admin" or "Admin" && !_current.IsSuperAdmin)
            return StatusCode(403, new ProblemDetails { Status = 403, Title = "Only a super administrator can edit the Super Admin or Admin role." });
        r.Name = input.Name.Trim(); r.Description = input.Description; r.IsCheckerRole = input.IsCheckerRole;
        await _db.SaveChangesAsync(ct);
        return Ok(new RoleDto(r.Id, r.Name, r.Description, r.IsSystem, r.IsCheckerRole, 0));
    }

    [HttpDelete("{id:long}"), HasPermission("Roles.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var r = await _db.Set<Role>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        if (r.IsSystem) return BadRequest(new ProblemDetails { Title = "System roles cannot be deleted" });
        if (await _db.Set<UserRole>().AnyAsync(ur => ur.RoleId == id, ct))
            return BadRequest(new ProblemDetails { Title = "Cannot delete a role that is still assigned to users" });
        _db.Set<Role>().Remove(r);
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    // ── Permission matrix ──
    [HttpGet("{id:long}/permissions"), HasPermission("Roles.Read")]
    public async Task<IActionResult> GetMatrix(long id, CancellationToken ct)
    {
        if (!await _db.Set<Role>().AnyAsync(r => r.Id == id, ct)) return NotFound();
        var grants = await _db.Set<RolePermission>().Where(rp => rp.RoleId == id)
            .ToDictionaryAsync(rp => rp.PermissionId, rp => rp.Level, ct);
        var rows = await _db.Set<Permission>().AsNoTracking().OrderBy(p => p.Module).ThenBy(p => p.Action)
            .Select(p => new { p.Id, p.Module, p.Action, p.Code }).ToListAsync(ct);
        var data = rows.Select(p => new MatrixRow(p.Id, p.Module, p.Action.ToString(), p.Code,
            grants.TryGetValue(p.Id, out var lvl) ? lvl : PermissionAction.NoAccess));
        return Ok(new { roleId = id, data });
    }

    [HttpPut("{id:long}/permissions"), HasPermission("Roles.Edit")]
    public async Task<IActionResult> SetMatrix(long id, [FromBody] List<MatrixItem> items, CancellationToken ct)
    {
        var role = await _db.Set<Role>().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (role is null) return NotFound();

        // Banking-grade guards (only a super-admin bypasses):
        if (!_current.IsSuperAdmin)
        {
            // (1) Protect ONLY the top-tier admin roles from re-permissioning — the other seeded business roles
            // (Finance Manager, Project Manager, Accountant, Site Engineer, Viewer…) are meant to be configured
            // by admins via this screen, so blocking all IsSystem roles was too strict. Escalation is still
            // prevented by guards (2) and (3) below.
            if (role.Name is "Super Admin" or "Admin")
                return StatusCode(403, new ProblemDetails { Status = 403, Title = "Only a super administrator can change the permissions of the Super Admin or Admin role." });
            // (2) SoD: can't edit the permissions of a role you yourself hold.
            var myRoles = await RbacGuard.UserRoleIdsAsync(_db, _current.UserId ?? 0, ct);
            if (myRoles.Contains(id))
                return StatusCode(403, new ProblemDetails { Status = 403, Title = "You cannot change the permissions of a role assigned to you (segregation of duties)." });
            // (3) Can't grant identity/authz-administering permissions (Users/Roles/ApprovalMatrix).
            var sensitivePerms = await RbacGuard.SensitivePermissionIdsAsync(_db, ct);
            if (items.Any(i => i.Level != PermissionAction.NoAccess && sensitivePerms.Contains(i.PermissionId)))
                return StatusCode(403, new ProblemDetails { Status = 403, Title = "Only a super administrator can grant permissions that administer users, roles, or the approval matrix." });
        }

        var existing = await _db.Set<RolePermission>().Where(rp => rp.RoleId == id).ToListAsync(ct);
        var before = existing.Select(e => new { e.PermissionId, e.Level }).ToArray();
        foreach (var item in items)
        {
            var row = existing.FirstOrDefault(e => e.PermissionId == item.PermissionId);
            if (item.Level == PermissionAction.NoAccess)
            {
                if (row != null) _db.Set<RolePermission>().Remove(row);
            }
            else if (row != null) row.Level = item.Level;
            else _db.Set<RolePermission>().Add(new RolePermission { RoleId = id, PermissionId = item.PermissionId, Level = item.Level });
        }
        // Explicit audit — RolePermission rows aren't covered by the entity interceptor.
        _db.Set<AuditLog>().Add(new AuditLog
        {
            UserId = _current.UserId, Module = "Roles", Action = "SetPermissions",
            EntityType = "Role", EntityId = id.ToString(), WhenUtc = DateTime.UtcNow,
            BeforeJson = JsonSerializer.Serialize(before),
            AfterJson = JsonSerializer.Serialize(items.Where(i => i.Level != PermissionAction.NoAccess).Select(i => new { i.PermissionId, i.Level })),
        });
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }
}

[ApiController]
[Route("api/v1/permissions")]
public class PermissionsController : ControllerBase
{
    private readonly IAppDbContext _db;
    public PermissionsController(IAppDbContext db) => _db = db;

    [HttpGet, HasPermission("Roles.Read")]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var data = await _db.Set<Permission>().AsNoTracking().OrderBy(p => p.Module).ThenBy(p => p.Action)
            .Select(p => new { p.Id, p.Module, action = p.Action.ToString(), p.Code }).ToListAsync(ct);
        return Ok(new { data });
    }
}
