using GRC.Application.Abstractions;
using GRC.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Services;

/// <summary>
/// Banking-grade privilege-escalation guards for the RBAC surface. Prevents a holder of a generic
/// Users.*/Roles.* permission from minting super-admins or granting themselves the keys to the kingdom.
/// A role is "sensitive" if it grants any permission that administers identity/authz itself
/// (Users, Roles, ApprovalMatrix) — only a super-admin may hand those out.
/// </summary>
public static class RbacGuard
{
    public static readonly string[] SensitiveModules = { "Users", "Roles", "ApprovalMatrix" };

    /// <summary>Role ids that grant at least one permission in a sensitive module.</summary>
    public static async Task<HashSet<long>> SensitiveRoleIdsAsync(IAppDbContext db, CancellationToken ct) =>
        (await db.Set<RolePermission>()
            .Where(rp => rp.Permission != null && SensitiveModules.Contains(rp.Permission.Module))
            .Select(rp => rp.RoleId).Distinct().ToListAsync(ct)).ToHashSet();

    /// <summary>Permission ids belonging to a sensitive module (for matrix-grant checks).</summary>
    public static async Task<HashSet<long>> SensitivePermissionIdsAsync(IAppDbContext db, CancellationToken ct) =>
        (await db.Set<Permission>()
            .Where(p => SensitiveModules.Contains(p.Module))
            .Select(p => p.Id).ToListAsync(ct)).ToHashSet();

    /// <summary>Role ids the given user currently holds.</summary>
    public static async Task<HashSet<long>> UserRoleIdsAsync(IAppDbContext db, long userId, CancellationToken ct) =>
        (await db.Set<UserRole>().Where(ur => ur.UserId == userId).Select(ur => ur.RoleId).ToListAsync(ct)).ToHashSet();
}
