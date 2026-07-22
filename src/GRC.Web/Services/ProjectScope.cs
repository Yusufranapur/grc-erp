using GRC.Application.Abstractions;
using GRC.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Services;

/// <summary>
/// Enforces the spec's mandatory rule "users only see projects assigned to them". Admins
/// (super-admin or Projects.FullControl) see everything; everyone else is limited to projects
/// they manage or are a member of. Controllers apply this to their transaction list queries.
/// </summary>
public interface IProjectScope
{
    /// <summary>True when the caller may see every project (super-admin / Projects.FullControl).</summary>
    bool IsAdmin { get; }

    /// <summary>The project ids the caller may see (cached per request). Empty for an unassigned non-admin —
    /// a user sees only projects they manage (PM) or are a member of. Assign a user to a project to grant access.</summary>
    Task<List<long>> VisibleProjectIdsAsync(CancellationToken ct = default);
}

public sealed class ProjectScope : IProjectScope
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _current;
    private List<long>? _cache;
    public ProjectScope(IAppDbContext db, ICurrentUser current) { _db = db; _current = current; }

    public bool IsAdmin => _current.IsSuperAdmin || _current.HasPermission("Projects.FullControl");

    public async Task<List<long>> VisibleProjectIdsAsync(CancellationToken ct = default)
    {
        if (_cache is not null) return _cache;
        var uid = _current.UserId;
        _cache = await _db.Set<Project>().AsNoTracking()
            .Where(p => p.ProjectManagerId == uid || _db.Set<ProjectMember>().Any(m => m.ProjectId == p.Id && m.UserId == uid))
            .Select(p => p.Id).ToListAsync(ct);
        return _cache;
    }
}
