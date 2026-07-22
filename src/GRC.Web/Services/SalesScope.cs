using GRC.Application.Abstractions;
using GRC.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Services;

/// <summary>
/// Owner-based visibility for the pre-project "sales pipeline" (Inquiry → Survey → BOQ → Estimation →
/// Quotation). These entities precede the project so they carry no ProjectId; instead a non-admin sees a
/// record only when they own it via the owner chain. Admins (super-admin / Projects.FullControl) see all.
/// Mirrors <see cref="ProjectScope"/>: NotFound (never Forbid) is the caller's response on a scope miss.
///
/// Rule:
///   Inquiry            : AssignedPmId==U || AssignedSiteEngineerId==U || CreatedById==U.
///   SiteSurvey / Boq   : CreatedById==U || the record's Inquiry is visible to U.
///   Estimation / Quote : CreatedById==U || the record's Boq is visible to U.
/// </summary>
public interface ISalesScope
{
    /// <summary>True when the caller may see every sales record (super-admin / Projects.FullControl).</summary>
    bool IsAdmin { get; }

    /// <summary>Inquiry ids the caller may see (cached per request). Empty for an unassigned non-admin.</summary>
    Task<HashSet<long>> VisibleInquiryIdsAsync(CancellationToken ct = default);

    /// <summary>Boq ids the caller may see: any Boq under a visible inquiry, or one they created.</summary>
    Task<HashSet<long>> VisibleBoqIdsAsync(CancellationToken ct = default);

    /// <summary>Convenience: is this inquiry visible to the caller? (admins → true).</summary>
    Task<bool> CanSeeInquiryAsync(long inquiryId, CancellationToken ct = default);

    /// <summary>Convenience: is this Boq visible to the caller? (admins → true).</summary>
    Task<bool> CanSeeBoqAsync(long boqId, CancellationToken ct = default);
}

public sealed class SalesScope : ISalesScope
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _current;
    private HashSet<long>? _inquiryCache;
    private HashSet<long>? _boqCache;
    public SalesScope(IAppDbContext db, ICurrentUser current) { _db = db; _current = current; }

    public bool IsAdmin => _current.IsSuperAdmin || _current.HasPermission("Projects.FullControl");

    public async Task<HashSet<long>> VisibleInquiryIdsAsync(CancellationToken ct = default)
    {
        if (_inquiryCache is not null) return _inquiryCache;
        var uid = _current.UserId ?? 0;
        var ids = await _db.Set<Inquiry>().AsNoTracking()
            .Where(i => i.AssignedPmId == uid || i.AssignedSiteEngineerId == uid || i.CreatedById == uid)
            .Select(i => i.Id).ToListAsync(ct);
        _inquiryCache = ids.ToHashSet();
        return _inquiryCache;
    }

    public async Task<HashSet<long>> VisibleBoqIdsAsync(CancellationToken ct = default)
    {
        if (_boqCache is not null) return _boqCache;
        var uid = _current.UserId ?? 0;
        var inqIds = await VisibleInquiryIdsAsync(ct);
        var ids = await _db.Set<Boq>().AsNoTracking()
            .Where(b => inqIds.Contains(b.InquiryId) || b.CreatedById == uid)
            .Select(b => b.Id).ToListAsync(ct);
        _boqCache = ids.ToHashSet();
        return _boqCache;
    }

    public async Task<bool> CanSeeInquiryAsync(long inquiryId, CancellationToken ct = default)
        => IsAdmin || (await VisibleInquiryIdsAsync(ct)).Contains(inquiryId);

    public async Task<bool> CanSeeBoqAsync(long boqId, CancellationToken ct = default)
        => IsAdmin || (await VisibleBoqIdsAsync(ct)).Contains(boqId);
}
