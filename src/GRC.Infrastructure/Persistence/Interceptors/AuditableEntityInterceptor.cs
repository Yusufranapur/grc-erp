using System.Text.Json;
using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace GRC.Infrastructure.Persistence.Interceptors;

/// <summary>
/// Centralises audit stamping, soft-delete conversion, and the immutable audit trail.
/// Audit fields/soft-delete are applied in SavingChanges; the audit-log rows are written in
/// SavedChanges so they capture the FINAL identity keys (not EF's temporary negative keys).
/// Captures BEFORE values for updates/deletes and the requester's IP + user agent.
/// </summary>
public sealed class AuditableEntityInterceptor : SaveChangesInterceptor
{
    private readonly ICurrentUser _user;
    private readonly IDateTimeProvider _clock;
    private readonly IClientContext _client;

    private readonly List<(EntityEntry entry, string action, string? beforeJson)> _pending = new();
    private readonly List<(EntityEntry entry, DocumentStatus status)> _pendingNotify = new(); // docs whose Status just became Approved/Rejected/Returned
    private readonly List<(string type, long id)> _pendingDeletes = new(); // deleted docs — their open approval requests must be cancelled
    private long? _stampUserId;
    private DateTime _stampUtc;

    public AuditableEntityInterceptor(ICurrentUser user, IDateTimeProvider clock, IClientContext client)
    {
        _user = user;
        _clock = clock;
        _client = client;
    }

    // ── Stamp audit fields + convert hard deletes to soft deletes ──
    public override InterceptionResult<int> SavingChanges(DbContextEventData e, InterceptionResult<int> result)
    {
        Stamp(e.Context);
        return base.SavingChanges(e, result);
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData e, InterceptionResult<int> result, CancellationToken ct = default)
    {
        Stamp(e.Context);
        return base.SavingChangesAsync(e, result, ct);
    }

    // ── Write audit-log rows once real keys exist ──
    public override int SavedChanges(SaveChangesCompletedEventData e, int result)
    {
        FlushAudit(e.Context, persistAsync: false).GetAwaiter().GetResult();
        return base.SavedChanges(e, result);
    }

    public override async ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData e, int result, CancellationToken ct = default)
    {
        await FlushAudit(e.Context, persistAsync: true, ct);
        return await base.SavedChangesAsync(e, result, ct);
    }

    private void Stamp(DbContext? ctx)
    {
        if (ctx is null) return;
        _pending.Clear();
        _pendingNotify.Clear();
        _pendingDeletes.Clear();
        _stampUtc = _clock.UtcNow;
        _stampUserId = _user.UserId;

        foreach (var entry in ctx.ChangeTracker.Entries<AuditableEntity>())
        {
            switch (entry.State)
            {
                case EntityState.Added:
                    // Respect explicitly-set values (seeder backfills / migrations stamp historic creators).
                    if (entry.Entity.CreatedAtUtc == default) entry.Entity.CreatedAtUtc = _stampUtc;
                    entry.Entity.CreatedById ??= _stampUserId;
                    _pending.Add((entry, "Created", null));
                    if (StatusBecame(entry, requireTransition: false) is { } sa) _pendingNotify.Add((entry, sa)); // created already-approved
                    break;

                case EntityState.Modified:
                    entry.Entity.UpdatedAtUtc = _stampUtc;
                    entry.Entity.UpdatedById = _stampUserId;
                    _pending.Add((entry, "Updated", Snapshot(entry.OriginalValues)));
                    if (StatusBecame(entry, requireTransition: true) is { } sm) _pendingNotify.Add((entry, sm)); // Status → Approved/Rejected/Returned
                    break;

                case EntityState.Deleted:
                    // Hard delete → soft delete (only Super Admin services may truly remove rows).
                    var before = Snapshot(entry.OriginalValues);
                    entry.State = EntityState.Modified;
                    entry.Entity.IsDeleted = true;
                    entry.Entity.UpdatedAtUtc = _stampUtc;
                    entry.Entity.UpdatedById = _stampUserId;
                    _pending.Add((entry, "Deleted", before));
                    if (entry.Property(nameof(BaseEntity.Id)).CurrentValue is long deletedId && deletedId > 0)
                        _pendingDeletes.Add((entry.Entity.GetType().Name, deletedId));
                    break;
            }
        }
    }

    private async Task FlushAudit(DbContext? ctx, bool persistAsync, CancellationToken ct = default)
    {
        if (ctx is null || (_pending.Count == 0 && _pendingNotify.Count == 0 && _pendingDeletes.Count == 0)) return;

        var logs = _pending.Select(p => Log(p.entry, p.action, p.beforeJson, _stampUserId, _stampUtc, _client)).ToList();
        _pending.Clear(); // clear before re-saving so the audit save doesn't recurse into itself

        // Approval stamps ("who approved") + a submitter notification on approve/reject/return — recorded here
        // (post-save) so entity keys are final and a failure can never roll back the committed business change.
        var stamps = new List<DocumentApproval>();
        var notifs = new List<Notification>();
        try
        {
            foreach (var (entry, status) in _pendingNotify)
            {
                if (entry.Property(nameof(BaseEntity.Id)).CurrentValue is not long entityId || entityId <= 0) continue;
                var typeName = entry.Entity.GetType().Name;
                var docNo = DocNoOf(entry.Entity);

                if (status == DocumentStatus.Approved)
                    stamps.Add(new DocumentApproval { EntityType = typeName, EntityId = entityId, DocNo = docNo, ApprovedById = _stampUserId, ApprovedAtUtc = _stampUtc });

                // Notify the document's owner (creator/submitter) — for EVERY module, engine-routed or direct
                // approve. Skip notifying someone about their own action.
                var ownerId = (entry.Entity as AuditableEntity)?.CreatedById;
                if (ownerId is long uid && uid > 0 && uid != _stampUserId)
                {
                    var docType = Friendly(typeName);
                    var reference = string.IsNullOrWhiteSpace(docNo) ? $"{docType} #{entityId}" : $"{docType} {docNo}";
                    var (title, body, ntype) = status switch
                    {
                        DocumentStatus.Approved => ($"{docType} approved", $"Your {reference} was approved.", NotificationType.Info),
                        DocumentStatus.Rejected => ($"{docType} rejected", $"Your {reference} was rejected.", NotificationType.Alert),
                        DocumentStatus.Returned => ($"{docType} returned", $"Your {reference} was returned for changes.", NotificationType.Reminder),
                        _ => ("", "", NotificationType.Info),
                    };
                    if (title.Length > 0)
                        notifs.Add(new Notification { UserId = uid, Title = title, Body = body, Type = ntype, CreatedAtUtc = _stampUtc,
                            Link = DeepLinks.For(typeName, entityId) });   // clicking the notice opens the record itself
                }
            }
        }
        catch { /* best-effort — never block the business flow */ }
        _pendingNotify.Clear();

        // A deleted document must not leave live approval work behind: cancel its open (Pending/Returned)
        // ApprovalRequests so approvers aren't asked to decide a document that no longer exists, and tell the
        // submitter. Matches by (EntityType == CLR type name, EntityId) — deletions of non-approvable entities
        // simply match nothing. Terminal requests (Approved/Rejected/Cancelled) are kept as history.
        if (_pendingDeletes.Count > 0)
        {
            var deleted = new HashSet<(string, long)>(_pendingDeletes);
            _pendingDeletes.Clear();
            try
            {
                var types = deleted.Select(d => d.Item1).Distinct().ToList();
                var ids = deleted.Select(d => d.Item2).Distinct().ToList();
                var open = await ctx.Set<ApprovalRequest>()
                    .Where(r => types.Contains(r.EntityType) && ids.Contains(r.EntityId)
                             && (r.Status == ApprovalRequestStatus.Pending || r.Status == ApprovalRequestStatus.Returned))
                    .ToListAsync(ct);
                foreach (var req in open.Where(r => deleted.Contains((r.EntityType, r.EntityId))))
                {
                    req.Status = ApprovalRequestStatus.Cancelled;
                    if (req.SubmittedById > 0 && req.SubmittedById != _stampUserId)
                        notifs.Add(new Notification
                        {
                            UserId = req.SubmittedById, Type = NotificationType.Alert, CreatedAtUtc = _stampUtc,
                            Title = $"{Friendly(req.EntityType)} approval cancelled",
                            Body = $"Your {Friendly(req.EntityType)} #{req.EntityId} was deleted while awaiting approval, so its approval request was cancelled.",
                        });
                }
            }
            catch { /* best-effort — the delete itself already committed */ }
        }

        if (logs.Count > 0) ctx.Set<AuditLog>().AddRange(logs);
        if (stamps.Count > 0) ctx.Set<DocumentApproval>().AddRange(stamps);
        if (notifs.Count > 0) ctx.Set<Notification>().AddRange(notifs);
        // This runs AFTER the business transaction already committed (SavedChanges). If this best-effort audit/
        // notify/auto-cancel write fails, swallow it — surfacing the error to the caller would report a false
        // failure for a save that actually succeeded, and invite a duplicate-side-effect retry. Detach the
        // pending audit entities so a later real save on this context isn't poisoned by them.
        try
        {
            if (persistAsync) await ctx.SaveChangesAsync(ct);
            else ctx.SaveChanges();
        }
        catch
        {
            foreach (var e in logs) ctx.Entry(e).State = EntityState.Detached;
            foreach (var e in stamps) ctx.Entry(e).State = EntityState.Detached;
            foreach (var e in notifs) ctx.Entry(e).State = EntityState.Detached;
        }
    }

    private static string Friendly(string typeName) =>
        System.Text.RegularExpressions.Regex.Replace(typeName, "(?<=.)([A-Z])", " $1");

    // Best-effort read of a document's own number (e.g. PoNo/MaintNo/InvoiceNo) for the approvals register.
    // Grabs the first non-empty "*No"-style string property, skipping obvious non-document-number fields.
    private static readonly HashSet<string> NotDocNo = new(StringComparer.OrdinalIgnoreCase)
    { "SerialNo", "AssetNo", "RegistrationNo", "TaxNo", "TaxNumber", "PhoneNo", "MobileNo", "AccountNo", "ChequeNo", "RowVersionNo" };
    private static string? DocNoOf(object entity)
    {
        try
        {
            foreach (var p in entity.GetType().GetProperties())
            {
                if (p.PropertyType != typeof(string) || !p.CanRead) continue;
                if (!p.Name.EndsWith("No", StringComparison.Ordinal) && !p.Name.EndsWith("Number", StringComparison.Ordinal)) continue;
                if (NotDocNo.Contains(p.Name)) continue;
                if (p.GetValue(entity) is string s && !string.IsNullOrWhiteSpace(s)) return s;
            }
        }
        catch { /* best-effort */ }
        return null;
    }

    // Returns the workflow status a document just moved INTO (Approved/Rejected/Returned) — or null if its
    // Status isn't a DocumentStatus, isn't one of those three, or (when requireTransition) didn't just change.
    private static readonly DocumentStatus[] Notable = { DocumentStatus.Approved, DocumentStatus.Rejected, DocumentStatus.Returned };
    private static DocumentStatus? StatusBecame(EntityEntry entry, bool requireTransition)
    {
        var meta = entry.Metadata.FindProperty("Status");
        if (meta is null || meta.ClrType != typeof(DocumentStatus)) return null;
        var pe = entry.Property("Status");
        if (pe.CurrentValue is not DocumentStatus cur || Array.IndexOf(Notable, cur) < 0) return null;
        if (!requireTransition) return cur;
        return (pe.OriginalValue is DocumentStatus orig && orig == cur) ? null : cur; // only on a real change
    }

    // Never let secrets or large blobs land in the audit trail (readable via the audit API). Redact by name
    // and replace byte[]/oversized strings with a placeholder.
    private static readonly HashSet<string> Sensitive = new(StringComparer.OrdinalIgnoreCase)
    {
        "PasswordHash", "SmtpPassword", "TokenHash", "Logo", "StampImage", "SignatureImage", "BackgroundLogo", "FileData",
    };

    private static string? SerializeRedacted(IEnumerable<string> names, Func<string, object?> get)
    {
        try
        {
            var dict = new Dictionary<string, object?>();
            foreach (var name in names)
            {
                var v = get(name);
                if (Sensitive.Contains(name)) dict[name] = v is null ? null : "***redacted***";
                else if (v is byte[] b) dict[name] = $"[binary {b.Length} bytes]";
                else if (v is string s && s.Length > 2000) dict[name] = s[..2000] + "…(truncated)";
                else dict[name] = v;
            }
            return JsonSerializer.Serialize(dict);
        }
        catch { return null; /* audit best-effort; never block the save */ }
    }

    private static string? Snapshot(PropertyValues values) =>
        SerializeRedacted(values.Properties.Select(p => p.Name), n => values[n]);

    private static AuditLog Log(EntityEntry entry, string action, string? beforeJson, long? uid, DateTime now, IClientContext client)
    {
        var typeName = entry.Entity.GetType().Name;
        var id = entry.Property(nameof(BaseEntity.Id)).CurrentValue?.ToString() ?? string.Empty;

        var afterJson = SerializeRedacted(entry.CurrentValues.Properties.Select(p => p.Name), n => entry.CurrentValues[n]);

        return new AuditLog
        {
            UserId = uid,
            Module = typeName,
            Action = action,
            EntityType = typeName,
            EntityId = id,
            WhenUtc = now,
            BeforeJson = beforeJson,
            AfterJson = afterJson,
            IpAddress = client.IpAddress,
            UserAgent = client.UserAgent,
        };
    }
}
