using System.Security.Claims;
using System.Text.Json;
using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Services;

// ════════════════════════ DOCUMENT AUDIENCES (Internal Copy vs Client Copy) ════════════════════════
// One document, several output audiences. Each audience has a VISIBILITY PROFILE enforced in code
// (a hard floor the template config can narrow but never widen): the Client copy can never show
// approval workflow, internal users, statuses, notes or audit data — no matter what is configured.
// New audiences (Vendor / Management / Finance / Auditor) = one entry in Profiles + optional template
// rows; the generation logic does not change.

/// <summary>Per-audience hard visibility floor. Template options can turn OFF what a profile allows,
/// never turn ON what it forbids.</summary>
public sealed class AudienceProfile
{
    public bool WorkflowVisible { get; init; }      // status, approval trail, submitted/approved by, watermark
    public bool InternalPermRequired { get; init; } // generating this copy requires InternalDocs.Read
    public string FileSuffix { get; init; } = "";
}

/// <summary>Admin-configurable template options per (docKey × audience), stored as AppSetting JSON.
/// Internal-only flags simply have no effect for audiences whose profile forbids workflow data.</summary>
public sealed class PdfTemplateOptions
{
    public bool Watermark { get; set; } = true;             // status watermark (internal copies)
    public bool ShowQr { get; set; } = true;                // QR verify code
    public bool ShowCompanySignature { get; set; } = true;  // company signature/stamp images
    public bool ShowClientSignature { get; set; } = true;   // client acceptance box (internal copies)
    public bool ShowApprovalTrail { get; set; } = true;     // approval history table (internal copies)
    public bool ShowRevisionHistory { get; set; } = true;   // revision table (internal copies)
    public bool ShowAuditInfo { get; set; } = true;         // audit table (internal copies)
    public string? FooterText { get; set; }                 // extra footer line
    public string? ExtraTerms { get; set; }                 // appended to Terms & Conditions
}

/// <summary>The document-control payload rendered ONLY on internal copies.</summary>
public sealed class InternalDocInfo
{
    public List<KeyValuePair<string, string>> Facts { get; set; } = new();  // Document status / Approval status / Submitted / Approved / Level / Revision
    public DocTable? ApprovalTrail { get; set; }
    public DocTable? Revisions { get; set; }
    public DocTable? Audit { get; set; }
}

public static class DocumentAudience
{
    public const string Internal = "Internal";
    public const string Client = "Client";

    /// <summary>Audience registry. Future audiences are added HERE (plus optional template rows) —
    /// the endpoints, engine and admin screen all key off this table.</summary>
    public static readonly IReadOnlyDictionary<string, AudienceProfile> Profiles = new Dictionary<string, AudienceProfile>(StringComparer.OrdinalIgnoreCase)
    {
        [Internal] = new() { WorkflowVisible = true, InternalPermRequired = true, FileSuffix = "-Internal" },
        [Client] = new() { WorkflowVisible = false, InternalPermRequired = false, FileSuffix = "" },
    };

    /// <summary>Printable document catalog: stable key → display label (drives the admin template screen).</summary>
    public static readonly (string Key, string Label)[] DocCatalog =
    {
        ("Quotation", "Quotation"), ("Boq", "Bill of Quantities"), ("PurchaseOrder", "Purchase Order"),
        ("Invoice", "Payment Certificate / Invoice"), ("ChangeOrder", "Variation Order"),
        ("Estimation", "Estimation (internal costing)"), ("MaterialRequest", "Material Request"),
        ("Rfi", "RFI"), ("DailyLog", "Daily Site Report"), ("Progress", "Progress Report"),
        ("Project", "Project Certificates"),
    };

    /// <summary>Parse the ?copy= query value → a known audience (unknown/empty = Client, the safe default).</summary>
    public static string Parse(string? copy) =>
        copy is not null && Profiles.ContainsKey(copy.Trim()) ? Profiles.Keys.First(k => k.Equals(copy.Trim(), StringComparison.OrdinalIgnoreCase)) : Client;

    /// <summary>Can this user generate internal copies? (Same claim logic as PermissionHandler.)</summary>
    public static bool CanInternal(ClaimsPrincipal user) =>
        user.HasClaim("superadmin", "true") || user.HasClaim("perm", "InternalDocs.Read") || user.HasClaim("perm", "InternalDocs.FullControl");

    // Meta keys that reveal internal workflow/users — stripped from non-workflow audiences centrally,
    // so no per-endpoint code has to remember to do it.
    private static readonly string[] InternalMetaKeys =
        { "Status", "Requested by", "Answered by", "Assigned to", "Note", "Approved by", "Submitted by", "Created by" };

    // Body-paragraph prefixes that carry internal commentary — stripped from client copies.
    private static readonly string[] InternalBodyPrefixes = { "Site notes:", "Notes:", "Internal" };

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web); // rows are stored camelCase

    /// <summary>Resolve saved template options for (docKey, audience), falling back to defaults.</summary>
    public static async Task<PdfTemplateOptions> OptionsAsync(IAppDbContext db, string docKey, string audience, CancellationToken ct)
    {
        var raw = await db.Set<AppSetting>().AsNoTracking()
            .Where(s => s.Key == $"pdf.template.{docKey}.{audience}").Select(s => s.Value).FirstOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(raw)) return new PdfTemplateOptions();
        try { return JsonSerializer.Deserialize<PdfTemplateOptions>(raw!, Json) ?? new PdfTemplateOptions(); }
        catch { return new PdfTemplateOptions(); }
    }

    /// <summary>
    /// THE central audience step: every PDF endpoint builds its DocumentModel exactly as before, then calls
    /// this once. Client copies get internal data stripped (meta, stamp, status); internal copies get the
    /// document-control panel (facts, approval trail, revision history, audit) + client acceptance box.
    /// </summary>
    public static async Task ApplyAsync(IAppDbContext db, DocumentModel m, string audience, string docKey, long entityId,
        AuditableEntity? entity, CancellationToken ct)
    {
        var profile = Profiles.TryGetValue(audience, out var p) ? p : Profiles[Client];
        m.Audience = audience;
        m.DocKey = docKey;
        m.Options = await OptionsAsync(db, docKey, audience, ct);

        if (!profile.WorkflowVisible)
        {
            // ── CLIENT-SAFE: strip everything workflow/internal, whatever the endpoint put in. ──
            m.Meta = m.Meta.Where(kv => !InternalMetaKeys.Contains(kv.Key, StringComparer.OrdinalIgnoreCase)
                                     && kv.Key.IndexOf("Budget", StringComparison.OrdinalIgnoreCase) < 0).ToList();
            // Internal budget figures must never appear on a client copy (e.g. Variation Order "Budget impact").
            m.Totals = m.Totals.Where(kv => kv.Key.IndexOf("Budget", StringComparison.OrdinalIgnoreCase) < 0).ToList();
            // Internal free-text commentary that endpoints route through BodyParagraphs (site/progress notes).
            m.BodyParagraphs = m.BodyParagraphs
                .Where(t => !InternalBodyPrefixes.Any(pre => t.StartsWith(pre, StringComparison.OrdinalIgnoreCase))).ToList();
            m.Stamp = null;              // green APPROVED box names the approver — internal
            m.Notes = null;
            m.InternalInfo = null;
            m.HideStatus = true;         // no status in header, no watermark
            // The default signatory labels are internal-flavoured ("Reviewed by / Approved by") — client copies
            // get a clean commercial signature area instead. Endpoint-specific signatories stay as authored.
            if (m.Signatories.SequenceEqual(new[] { "Prepared by", "Reviewed by", "Approved by" }))
                m.Signatories = new() { "Authorized signatory (Company)", "Accepted by (Client)" };
            return;
        }

        // ── INTERNAL: assemble the document-control payload. Best-effort — a lookup failure never blocks the PDF. ──
        try { m.InternalInfo = await BuildInternalAsync(db, docKey, entityId, entity, m, ct); }
        catch { m.InternalInfo = new InternalDocInfo(); }

        // Deep Linking engine: internal copies carry a clickable "open in ERP" hyperlink so staff can jump
        // from a printed/attached PDF straight to the record. Origin comes from the QR verify URL (same host).
        if (GRC.Domain.Common.DeepLinks.For(docKey, entityId) is { } dl
            && m.VerifyUrl is { } vu && Uri.TryCreate(vu, UriKind.Absolute, out var origin))
            m.DeepLinkUrl = origin.GetLeftPart(UriPartial.Authority) + "/" + dl;
    }

    private static async Task<InternalDocInfo> BuildInternalAsync(IAppDbContext db, string docKey, long id,
        AuditableEntity? entity, DocumentModel m, CancellationToken ct)
    {
        var info = new InternalDocInfo();
        var facts = info.Facts;

        facts.Add(new("Document status", m.Status));

        // Creator (from the entity's own audit columns).
        if (entity is not null)
        {
            var createdBy = entity.CreatedById is long cid
                ? await db.Set<User>().AsNoTracking().Where(u => u.Id == cid).Select(u => u.FullName).FirstOrDefaultAsync(ct) : null;
            facts.Add(new("Created", $"{createdBy ?? "—"} · {AppTime.FmtLong(entity.CreatedAtUtc)}"));
        }

        // Approval engine: latest request → submitted by/date, approval status, level.
        var req = await db.Set<ApprovalRequest>().AsNoTracking()
            .Include(r => r.SubmittedBy)
            .Include(r => r.Steps).ThenInclude(s => s.ApproverRole)
            .Include(r => r.Steps).ThenInclude(s => s.Decisions).ThenInclude(d => d.Decider)
            .Where(r => r.EntityType == docKey && r.EntityId == id)
            .OrderByDescending(r => r.Id).FirstOrDefaultAsync(ct);
        if (req is not null)
        {
            facts.Add(new("Approval status", req.Status.ToString()));
            facts.Add(new("Submitted", $"{req.SubmittedBy?.FullName ?? "—"} · {AppTime.FmtLong(req.CreatedAtUtc)}"));
            facts.Add(new("Approval level", $"Step {Math.Min(req.CurrentStep, req.Steps.Count)} of {req.Steps.Count}"));
        }

        // Approved by/at — the central DocumentApproval stamp covers BOTH engine and direct-approve paths.
        var appr = await db.Set<DocumentApproval>().AsNoTracking()
            .Include(a => a.ApprovedBy)
            .Where(a => a.EntityType == docKey && a.EntityId == id)
            .OrderByDescending(a => a.Id).FirstOrDefaultAsync(ct);
        if (appr is not null)
            facts.Add(new("Approved", $"{appr.ApprovedBy?.FullName ?? "—"} · {AppTime.FmtLong(appr.ApprovedAtUtc)}"));

        facts.Add(new("Revision", m.Revision.ToString("00")));

        // Approval trail (every decision on every request for this document, incl. comments + SoD overrides).
        var trailRows = new List<string[]>();
        var reqs = await db.Set<ApprovalRequest>().AsNoTracking()
            .Include(r => r.Steps).ThenInclude(s => s.ApproverRole)
            .Include(r => r.Steps).ThenInclude(s => s.Decisions).ThenInclude(d => d.Decider)
            .Where(r => r.EntityType == docKey && r.EntityId == id)
            .OrderBy(r => r.Id).ToListAsync(ct);
        foreach (var r in reqs)
            foreach (var s in r.Steps.OrderBy(s => s.StepNo))
                foreach (var d in s.Decisions.OrderBy(d => d.DecidedAtUtc))
                    trailRows.Add(new[]
                    {
                        "Level " + s.StepNo,
                        d.Action + (d.IsSoDOverride ? " (override)" : ""),
                        d.Decider?.FullName ?? "—",
                        s.ApproverRole?.Name ?? "—",
                        AppTime.Fmt(d.DecidedAtUtc),
                        d.Comments ?? "",
                    });
        if (trailRows.Count > 0)
            info.ApprovalTrail = new DocTable
            {
                Columns = new() { new("Level", 1f), new("Action", 1.3f), new("By", 2f), new("Role", 1.6f), new("Date (Kuwait)", 1.6f), new("Comments", 2.5f) },
                Rows = trailRows,
            };

        // Revision history (documents that keep revision snapshots). Materialize BEFORE formatting —
        // ToString(format)/timezone conversion are not translatable to SQL.
        var revRaw = docKey switch
        {
            "Boq" => await db.Set<BoqRevision>().AsNoTracking().Where(r => r.BoqId == id).OrderBy(r => r.Revision)
                .Select(r => new { r.Revision, r.CreatedAtUtc, r.Reason }).ToListAsync(ct),
            "Quotation" => await db.Set<QuotationRevision>().AsNoTracking().Where(r => r.QuotationId == id).OrderBy(r => r.Revision)
                .Select(r => new { r.Revision, r.CreatedAtUtc, r.Reason }).ToListAsync(ct),
            _ => null,
        };
        var revRows = revRaw?.Select(r => new[] { r.Revision.ToString("00"), AppTime.Fmt(r.CreatedAtUtc), r.Reason ?? "" }).ToList() ?? new List<string[]>();
        if (revRows.Count > 0)
            info.Revisions = new DocTable
            {
                Columns = new() { new("Rev", 0.8f), new("Date (Kuwait)", 2f), new("Reason", 5f) },
                Rows = revRows,
            };

        // Audit information (most recent entries for this document).
        var audit = await db.Set<AuditLog>().AsNoTracking()
            .Where(a => a.EntityType == docKey && a.EntityId == id.ToString())
            .OrderByDescending(a => a.WhenUtc).Take(10).ToListAsync(ct);
        if (audit.Count > 0)
        {
            var uids = audit.Where(a => a.UserId.HasValue).Select(a => a.UserId!.Value).Distinct().ToList();
            var names = await db.Set<User>().AsNoTracking().Where(u => uids.Contains(u.Id))
                .Select(u => new { u.Id, u.FullName }).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
            info.Audit = new DocTable
            {
                Columns = new() { new("When (Kuwait)", 1.8f), new("User", 2f), new("Action", 1.5f) },
                Rows = audit.OrderBy(a => a.WhenUtc)
                    .Select(a => new[] { AppTime.Fmt(a.WhenUtc), a.UserId.HasValue && names.TryGetValue(a.UserId.Value, out var n) ? n : "—", a.Action })
                    .ToList(),
            };
        }

        return info;
    }
}
