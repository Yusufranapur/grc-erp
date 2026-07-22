using GRC.Application.Abstractions;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

/// <summary>
/// Phase-2 construction document templates — all rendered through the ONE centralized document engine.
/// Each action only maps an entity → DocumentModel; branding / watermark / approval stamp / QR are applied
/// centrally by the engine. Routes use the owning module's path (absolute templates).
/// </summary>
[ApiController]
public class DocumentPdfController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly IDocumentEngine _engine;
    private readonly IProjectScope _scope;
    private readonly ISalesScope _sales;
    private readonly ICurrentUser _current;
    public DocumentPdfController(IAppDbContext db, IDocumentEngine engine, IProjectScope scope, ISalesScope sales, ICurrentUser current) { _db = db; _engine = engine; _scope = scope; _sales = sales; _current = current; }

    private static string F(decimal? d) => DocumentSupport.F(d);
    private async Task<bool> CanSeeAsync(long? projectId, CancellationToken ct)
        => projectId is null || _scope.IsAdmin || (await _scope.VisibleProjectIdsAsync(ct)).Contains(projectId.Value);

    /// <summary>Internal copies are gated: only users holding InternalDocs.Read may generate them.</summary>
    private bool InternalDenied(string audience)
        => DocumentAudience.Profiles[audience].InternalPermRequired && !DocumentAudience.CanInternal(User);

    /// <summary>Apply the audience step (strip internal data for client copies / attach document control
    /// for internal copies), render, and name the file with the audience suffix.</summary>
    private async Task<FileResult> PdfAsync(DocumentModel m, string name, string audience, string docKey, long id,
        GRC.Domain.Common.AuditableEntity? entity, CancellationToken ct)
    {
        await DocumentAudience.ApplyAsync(_db, m, audience, docKey, id, entity, ct);
        return File(_engine.Render(m), "application/pdf", name + DocumentAudience.Profiles[audience].FileSuffix + ".pdf");
    }

    // ───────────────────────── Estimation (internal costing) ─────────────────────────
    [HttpGet("/api/v1/estimations/{id:long}/pdf"), HasPermission("Estimation.Read")]
    public async Task<IActionResult> Estimation(long id, [FromQuery] string? copy, CancellationToken ct)
    {
        // Estimation is an internal costing sheet (unit costs / margin) — it has NO client copy. Always render the
        // internal audience and require the internal-documents permission, regardless of the requested copy.
        var audience = DocumentAudience.Internal;
        if (InternalDenied(audience)) return Forbid();
        var e = await _db.Set<Estimation>().AsNoTracking().Include(x => x.Boq).Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        // Sales-scope guard (same rule as the JSON view) — the estimation exposes internal unit costs & margin,
        // so a non-owner outside the BOQ's scope must not pull its PDF (IDOR on internal costing).
        if (!_sales.IsAdmin && e.CreatedById != (_current.UserId ?? 0) && !await _sales.CanSeeBoqAsync(e.BoqId, ct)) return NotFound();
        var rows = e.Lines.Select((l, i) => new[] { (i + 1).ToString(), l.CostType.ToString(), l.Description, F(l.Quantity), F(l.UnitCost), F(l.Total) }).ToList();
        return await PdfAsync(new DocumentModel
        {
            DocType = "Estimation", Title = "ESTIMATION", DocNo = e.EstimationNo, Revision = 1, Status = e.Status.ToString(),
            Meta = new() { new("Source BOQ", e.Boq?.BoqNo ?? ""), new("Date", e.CreatedAtUtc.ToString("dd-MMM-yyyy")), new("Status", e.Status.ToString()), new("Note", "Internal costing — not for client issue") },
            Table = new DocTable { Columns = new() { new("#", 0.5f), new("Cost type", 1.5f), new("Description", 4f), new("Qty", 1f, true), new("Unit cost", 1.3f, true), new("Total", 1.4f, true) }, Rows = rows },
            Totals = new() { new("Total cost (KD)", F(e.Total)) },
            VerifyUrl = DocumentSupport.VerifyUrl(Request, "Estimation", id, 1),
        }, e.EstimationNo, audience, "Estimation", id, e, ct);
    }

    // ───────────────────────── Material Request ─────────────────────────
    [HttpGet("/api/v1/material-requests/{id:long}/pdf"), HasPermission("Procurement.Read")]
    public async Task<IActionResult> MaterialRequest(long id, [FromQuery] string? copy, CancellationToken ct)
    {
        var audience = DocumentAudience.Parse(copy);
        if (InternalDenied(audience)) return Forbid();
        var m = await _db.Set<MaterialRequest>().AsNoTracking().Include(x => x.Project).Include(x => x.RequestedBy).Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (m is null) return NotFound();
        if (!await CanSeeAsync(m.ProjectId, ct)) return NotFound();
        var rows = m.Lines.Select((l, i) => new[] { (i + 1).ToString(), l.Description, F(l.Quantity), l.Unit ?? "" }).ToList();
        return await PdfAsync(new DocumentModel
        {
            DocType = "Material Request", Title = "MATERIAL REQUEST", DocNo = m.MrNo, Revision = 1, Status = m.Status.ToString(),
            Meta = new() { new("Project", m.Project?.Name ?? ""), new("Requested by", m.RequestedBy?.FullName ?? ""), new("Required date", m.RequiredDate?.ToString("dd-MMM-yyyy") ?? "—"), new("Status", m.Status.ToString()) },
            Table = new DocTable { Columns = new() { new("#", 0.5f), new("Description", 5f), new("Qty", 1.2f, true), new("Unit", 1.2f) }, Rows = rows },
            VerifyUrl = DocumentSupport.VerifyUrl(Request, "MaterialRequest", id, 1),
            Stamp = await DocumentSupport.StampAsync(_db, "MaterialRequest", id, ct),
            Signatories = new() { "Requested by", "Approved by" },
        }, m.MrNo, audience, "MaterialRequest", id, m, ct);
    }

    // ───────────────────────── Variation Order (Change Order) ─────────────────────────
    [HttpGet("/api/v1/change-orders/{id:long}/pdf"), HasPermission("ChangeOrders.Read")]
    public async Task<IActionResult> Variation(long id, [FromQuery] string? copy, CancellationToken ct)
    {
        var audience = DocumentAudience.Parse(copy);
        if (InternalDenied(audience)) return Forbid();
        var c = await _db.Set<ChangeOrder>().AsNoTracking().Include(x => x.Project).Include(x => x.Lines).ThenInclude(l => l.CostCode).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound();
        if (!await CanSeeAsync(c.ProjectId, ct)) return NotFound();
        var rows = c.Lines.Select((l, i) => new[] { (i + 1).ToString(), l.CostCode == null ? "" : l.CostCode.Code + " · " + l.CostCode.Name, l.CostType.ToString(), l.Description ?? "", F(l.Amount) }).ToList();
        var body = new List<string>();
        if (!string.IsNullOrWhiteSpace(c.Reason)) body.Add("Reason: " + c.Reason);
        return await PdfAsync(new DocumentModel
        {
            DocType = "Variation Order", Title = "VARIATION ORDER", DocNo = c.ChangeOrderNo, Revision = 1, Status = c.Status.ToString(),
            Meta = new() { new("Project", c.Project?.Name ?? ""), new("Title", c.Title), new("Type", c.Type.ToString()), new("Contract change (KD)", F(c.ContractValueDelta)), new("Budget change (KD)", F(c.BudgetDelta)), new("Status", c.Status.ToString()) },
            BodyParagraphs = body,
            Table = new DocTable { Columns = new() { new("#", 0.5f), new("Cost code", 2.2f), new("Type", 1.2f), new("Description", 4f), new("Amount", 1.4f, true) }, Rows = rows },
            Totals = new() { new("Budget impact (KD)", F(c.BudgetDelta)), new("Contract impact (KD)", F(c.ContractValueDelta)) },
            VerifyUrl = DocumentSupport.VerifyUrl(Request, "ChangeOrder", id, 1),
            Stamp = await DocumentSupport.StampAsync(_db, "ChangeOrder", id, ct),
            Signatories = new() { "Prepared by", "Consultant", "Client" },
        }, c.ChangeOrderNo, audience, "ChangeOrder", id, c, ct);
    }

    // ───────────────────────── RFI (Request For Information) ─────────────────────────
    [HttpGet("/api/v1/rfis/{id:long}/pdf"), HasPermission("Rfi.Read")]
    public async Task<IActionResult> Rfi(long id, [FromQuery] string? copy, CancellationToken ct)
    {
        var audience = DocumentAudience.Parse(copy);
        if (InternalDenied(audience)) return Forbid();
        var r = await _db.Set<Rfi>().AsNoTracking().Include(x => x.Project).Include(x => x.AssignedTo).Include(x => x.AnsweredBy).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        if (!await CanSeeAsync(r.ProjectId, ct)) return NotFound();
        var body = new List<string> { "Question:", r.Question };
        if (!string.IsNullOrWhiteSpace(r.Answer)) { body.Add(""); body.Add("Answer:"); body.Add(r.Answer!); }
        return await PdfAsync(new DocumentModel
        {
            DocType = "RFI", Title = "REQUEST FOR INFORMATION", DocNo = r.RfiNo, Revision = 1, Status = r.Status.ToString(),
            Meta = new() { new("Project", r.Project?.Name ?? ""), new("Subject", r.Subject), new("Assigned to", r.AssignedTo?.FullName ?? "—"), new("Due", r.DueDate?.ToString("dd-MMM-yyyy") ?? "—"), new("Status", r.Status.ToString()), new("Answered by", r.AnsweredBy?.FullName ?? "—") },
            BodyParagraphs = body,
            VerifyUrl = DocumentSupport.VerifyUrl(Request, "Rfi", id, 1),
            Signatories = new() { "Raised by", "Answered by" },
        }, r.RfiNo, audience, "Rfi", id, r, ct);
    }

    // ───────────────────────── Payment Certificate (client invoice) ─────────────────────────
    [HttpGet("/api/v1/invoices/{id:long}/pdf"), HasPermission("Billing.Read")]
    public async Task<IActionResult> PaymentCertificate(long id, [FromQuery] string? copy, CancellationToken ct)
    {
        var audience = DocumentAudience.Parse(copy);
        if (InternalDenied(audience)) return Forbid();
        var i = await _db.Set<Invoice>().AsNoTracking().Include(x => x.Project).Include(x => x.Client).Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (i is null) return NotFound();
        if (!await CanSeeAsync(i.ProjectId, ct)) return NotFound();
        var rows = i.Lines.Select((l, n) => new[] { (n + 1).ToString(), l.Description, F(l.ScheduledValue), F(l.PercentComplete) + "%", F(l.AmountThisPeriod) }).ToList();
        return await PdfAsync(new DocumentModel
        {
            DocType = "Payment Certificate", Title = "PAYMENT CERTIFICATE", DocNo = i.InvoiceNo, Revision = 1, Status = i.Status.ToString(),
            Meta = new() { new("Project", i.Project?.Name ?? ""), new("Client", i.Client?.Name ?? ""), new("Client Ref", i.Client?.ClientCode ?? ""), new("Type", i.BillingType.ToString()), new("Invoice date", i.InvoiceDate.ToString("dd-MMM-yyyy")), new("Status", i.Status.ToString()) },
            BillTo = DocumentSupport.BillTo(i.Client),
            Table = new DocTable { Columns = new() { new("#", 0.5f), new("Description", 4f), new("Scheduled value", 1.6f, true), new("% complete", 1.2f, true), new("This period", 1.5f, true) }, Rows = rows },
            Totals = new() { new("This period billed", F(i.ThisPeriodBilled)), new("Retention", F(i.RetentionAmount)), new("VAT", F(i.Vat)), new("Advance recovered", F(i.AdvanceRecoveredThisPeriod)), new("Net payable (KD)", F(i.NetPayable)) },
            VerifyUrl = DocumentSupport.VerifyUrl(Request, "Invoice", id, 1),
            Stamp = await DocumentSupport.StampAsync(_db, "Invoice", id, ct),
            Signatories = new() { "Prepared by", "Consultant", "Approved by" },
        }, i.InvoiceNo, audience, "Invoice", id, i, ct);
    }

    // ───────────────────────── Daily Site Report ─────────────────────────
    [HttpGet("/api/v1/daily-logs/{id:long}/pdf"), HasPermission("DailyLogs.Read")]
    public async Task<IActionResult> DailySiteReport(long id, [FromQuery] string? copy, CancellationToken ct)
    {
        var audience = DocumentAudience.Parse(copy);
        if (InternalDenied(audience)) return Forbid();
        var d = await _db.Set<DailyLog>().AsNoTracking().Include(x => x.Project).Include(x => x.Labour).Include(x => x.Equipment).ThenInclude(e => e.Equipment).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return NotFound();
        if (!await CanSeeAsync(d.ProjectId, ct)) return NotFound();
        var sections = new List<DocSection>
        {
            new() { Caption = "Labour on site", Table = new DocTable { Columns = new() { new("Trade", 3f), new("Workers", 1.2f, true), new("Hours", 1.2f, true) }, Rows = d.Labour.Select(l => new[] { l.Trade, l.HeadCount.ToString(), F(l.Hours) }).ToList() } },
            new() { Caption = "Equipment on site", Table = new DocTable { Columns = new() { new("Equipment", 3f), new("Hours", 1.2f, true) }, Rows = d.Equipment.Select(e => new[] { e.Equipment?.Name ?? "", F(e.Hours) }).ToList() } },
        };
        return await PdfAsync(new DocumentModel
        {
            DocType = "Daily Site Report", Title = "DAILY SITE REPORT", DocNo = d.LogNo, Revision = 1, Status = "Issued",
            Meta = new() { new("Project", d.Project?.Name ?? ""), new("Date", d.LogDate.ToString("dd-MMM-yyyy")), new("Weather", d.Weather ?? "—") },
            BodyParagraphs = string.IsNullOrWhiteSpace(d.Notes) ? new() : new() { "Site notes: " + d.Notes },
            Sections = sections,
            VerifyUrl = DocumentSupport.VerifyUrl(Request, "DailyLog", id, 1),
            Signatories = new() { "Site engineer", "Project manager" },
        }, d.LogNo, audience, "DailyLog", id, d, ct);
    }

    // ───────────────────────── Progress Report ─────────────────────────
    [HttpGet("/api/v1/progress-updates/{id:long}/pdf"), HasPermission("Progress.Read")]
    public async Task<IActionResult> ProgressReport(long id, [FromQuery] string? copy, CancellationToken ct)
    {
        var audience = DocumentAudience.Parse(copy);
        if (InternalDenied(audience)) return Forbid();
        var p = await _db.Set<ProgressUpdate>().AsNoTracking().Include(x => x.Project).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();
        if (!await CanSeeAsync(p.ProjectId, ct)) return NotFound();
        return await PdfAsync(new DocumentModel
        {
            DocType = "Progress Report", Title = "PROGRESS REPORT", DocNo = p.ProgressNo, Revision = 1, Status = "Issued",
            Meta = new() { new("Project", p.Project?.Name ?? ""), new("As of", p.AsOfDate.ToString("dd-MMM-yyyy")), new("Physical progress", F(p.PhysicalPct) + "%"), new("Financial progress", F(p.FinancialPct) + "%") },
            Table = new DocTable
            {
                Columns = new() { new("Earned-value metric", 3f), new("Value (KD)", 2f, true) },
                Rows = new() { new[] { "Planned value (PV)", F(p.PlannedValue) }, new[] { "Earned value (EV)", F(p.EarnedValue) }, new[] { "Actual cost (AC)", F(p.ActualCost) } },
            },
            BodyParagraphs = string.IsNullOrWhiteSpace(p.Notes) ? new() : new() { "Notes: " + p.Notes },
            VerifyUrl = DocumentSupport.VerifyUrl(Request, "Progress", id, 1),
            Signatories = new() { "Prepared by", "Project manager" },
        }, p.ProgressNo, audience, "Progress", id, p, ct);
    }

    // ───────────────────────── Project certificates (Completion / Handover / Warranty) ─────────────────────────
    [HttpGet("/api/v1/projects/{id:long}/certificate"), HasPermission("Projects.Read")]
    public async Task<IActionResult> Certificate(long id, [FromQuery] string? kind, [FromQuery] string? copy, CancellationToken ct)
    {
        var audience = DocumentAudience.Parse(copy);
        if (InternalDenied(audience)) return Forbid();
        var p = await _db.Set<Project>().AsNoTracking().Include(x => x.Client).Include(x => x.ProjectManager).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();
        if (!await CanSeeAsync(p.Id, ct)) return NotFound();
        var k = (kind ?? "completion").ToLowerInvariant();
        var (title, statement) = k switch
        {
            "handover" => ("PROJECT HANDOVER CERTIFICATE",
                $"This is to certify that the works under Project {p.ProjectNo} — \"{p.Name}\" for {p.Client?.Name} have been handed over to the Client, who has taken possession of the works as of the date of this certificate."),
            "warranty" => ("WARRANTY CERTIFICATE",
                $"This is to certify that the works executed under Project {p.ProjectNo} — \"{p.Name}\" for {p.Client?.Name} are warranted against defects in materials and workmanship for the agreed defects-liability period from the date of completion."),
            _ => ("PROJECT COMPLETION CERTIFICATE",
                $"This is to certify that the works under Project {p.ProjectNo} — \"{p.Name}\", executed for {p.Client?.Name}, have been completed in accordance with the contract documents and specifications."),
        };
        var body = new List<string>
        {
            statement, "",
            $"Project location: {p.Location ?? "—"}",
            $"Contract value: {F(p.RevisedContractValue == 0 ? p.ContractValue : p.RevisedContractValue)} KD",
            $"Period: {(p.StartDate?.ToString("dd-MMM-yyyy") ?? "—")} to {(p.EndDate?.ToString("dd-MMM-yyyy") ?? "—")}",
            $"Project manager: {p.ProjectManager?.FullName ?? "—"}",
        };
        return await PdfAsync(new DocumentModel
        {
            DocType = title, Title = title, DocNo = p.ProjectNo, Revision = 1, Status = "Approved",
            Meta = new() { new("Project", p.Name), new("Client", p.Client?.Name ?? ""), new("Project No", p.ProjectNo), new("Status", p.Status.ToString()) },
            BodyParagraphs = body,
            VerifyUrl = DocumentSupport.VerifyUrl(Request, "Project", id, 1),
            Signatories = new() { "Contractor", "Consultant", "Client" },
        }, $"{p.ProjectNo}-{k}", audience, "Project", id, p, ct);
    }
}
