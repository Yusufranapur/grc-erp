using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Services;

/// <summary>
/// Renders the CLIENT-COPY PDF of an externally shareable document (Quotation / Purchase Order /
/// Client Invoice) for the anonymous /share/{token} endpoint. Mirrors the authenticated PDF actions'
/// mapping but ALWAYS uses the Client audience — internal figures can never leak through a share link.
/// Keep in sync with QuotationsController.Pdf, PurchaseOrdersController.Pdf and
/// DocumentPdfController.PaymentCertificate when those templates change.
/// </summary>
public interface ISharedPdfRenderer
{
    /// <summary>Doc number for the management list, or null when the record doesn't exist.</summary>
    Task<(string? DocNo, DocumentStatus? Status)> DescribeAsync(string entityType, long id, CancellationToken ct = default);
    Task<(byte[] Bytes, string FileName)?> RenderClientCopyAsync(string entityType, long id, HttpRequest req, CancellationToken ct = default);
}

public sealed class SharedPdfRenderer : ISharedPdfRenderer
{
    public static readonly string[] AllowedTypes = { "Quotation", "PurchaseOrder", "Invoice" };

    private readonly IAppDbContext _db;
    private readonly IDocumentEngine _engine;
    public SharedPdfRenderer(IAppDbContext db, IDocumentEngine engine) { _db = db; _engine = engine; }

    private static string F(decimal? d) => DocumentSupport.F(d);

    public async Task<(string?, DocumentStatus?)> DescribeAsync(string entityType, long id, CancellationToken ct = default)
    {
        switch (entityType)
        {
            case "Quotation":
            {
                var r = await _db.Set<Quotation>().AsNoTracking().Where(x => x.Id == id).Select(x => new { No = x.QuotationNo, x.Status }).FirstOrDefaultAsync(ct);
                return r is null ? default : (r.No, r.Status);
            }
            case "PurchaseOrder":
            {
                var r = await _db.Set<PurchaseOrder>().AsNoTracking().Where(x => x.Id == id).Select(x => new { No = x.PoNo, x.Status }).FirstOrDefaultAsync(ct);
                return r is null ? default : (r.No, r.Status);
            }
            case "Invoice":
            {
                var r = await _db.Set<Invoice>().AsNoTracking().Where(x => x.Id == id).Select(x => new { No = x.InvoiceNo, x.Status }).FirstOrDefaultAsync(ct);
                return r is null ? default : (r.No, r.Status);
            }
            default: return default;
        }
    }

    public async Task<(byte[], string)?> RenderClientCopyAsync(string entityType, long id, HttpRequest req, CancellationToken ct = default)
    {
        var model = entityType switch
        {
            "Quotation" => await QuotationModelAsync(id, req, ct),
            "PurchaseOrder" => await PoModelAsync(id, req, ct),
            "Invoice" => await InvoiceModelAsync(id, req, ct),
            _ => null,
        };
        if (model is null) return null;
        await DocumentAudience.ApplyAsync(_db, model, DocumentAudience.Client, entityType, id, null, ct);
        return (_engine.Render(model), model.DocNo + DocumentAudience.Profiles[DocumentAudience.Client].FileSuffix + ".pdf");
    }

    private async Task<DocumentModel?> QuotationModelAsync(long id, HttpRequest req, CancellationToken ct)
    {
        var q = await _db.Set<Quotation>().AsNoTracking().Include(x => x.Client).Include(x => x.Project).Include(x => x.Lines)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (q is null) return null;
        var boq = await _db.Set<Boq>().AsNoTracking().Include(b => b.Inquiry).FirstOrDefaultAsync(b => b.Id == q.BoqId, ct);
        var shipName = q.Project?.Name ?? boq?.Inquiry?.ProjectName;
        var shipAddr = !string.IsNullOrWhiteSpace(q.ShipToAddress) ? q.ShipToAddress
            : (q.Project?.SiteAddress ?? boq?.Inquiry?.SiteAddress ?? q.Project?.Location ?? boq?.Inquiry?.Location);
        var meta = new List<KeyValuePair<string, string>>
        {
            new("Client", q.Client?.Name ?? ""), new("Client Ref", q.Client?.ClientCode ?? ""),
            new("Source BOQ", boq?.BoqNo ?? ""), new("Date", AppTime.Fmt(q.CreatedAtUtc, "dd-MMM-yyyy")),
            new("Status", q.Status.ToString()),
        };
        if (!string.IsNullOrWhiteSpace(q.DeliveryTerms)) meta.Add(new("Delivery Terms", q.DeliveryTerms!));
        if (!string.IsNullOrWhiteSpace(q.DeliveryPeriod)) meta.Add(new("Delivery Period", q.DeliveryPeriod!));
        return new DocumentModel
        {
            DocType = "Quotation", Title = "QUOTATION", DocNo = q.QuotationNo, Revision = q.Revision, Status = q.Status.ToString(),
            Meta = meta,
            BillTo = DocumentSupport.BillTo(q.Client),
            ShipTo = DocumentSupport.ShipTo(shipName, shipAddr),
            Table = new DocTable
            {
                Columns = new() { new("#", 0.5f), new("Description", 4f), new("Unit", 1f), new("Qty", 1f, true), new("Rate", 1.2f, true), new("Amount", 1.4f, true) },
                Rows = q.Lines.Select((l, i) => new[] { (i + 1).ToString(), l.Description, l.Unit ?? "", F(l.Quantity), F(l.Rate), F(l.Amount) }).ToList(),
            },
            Totals = new() { new("Sub-total", F(q.SubTotal)), new($"VAT ({F(q.VatPct)}%)", F(q.Vat)), new("Grand Total (KD)", F(q.GrandTotal)) },
            Terms = q.Terms,
            VerifyUrl = DocumentSupport.VerifyUrl(req, "Quotation", id, q.Revision),
            Stamp = q.Status == DocumentStatus.Approved ? await DocumentSupport.StampAsync(_db, "Quotation", id, ct) : null,
        };
    }

    private async Task<DocumentModel?> PoModelAsync(long id, HttpRequest req, CancellationToken ct)
    {
        var p = await _db.Set<PurchaseOrder>().AsNoTracking().Include(x => x.Project).Include(x => x.Vendor).Include(x => x.Lines)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return null;
        // Deliver-to mirrors PurchaseOrdersController.EffectiveDelivery: per-PO override, else the live project site.
        var deliverTo = !string.IsNullOrWhiteSpace(p.DeliveryLocation) ? p.DeliveryLocation : (p.Project?.SiteAddress ?? p.Project?.Location);
        var meta = new List<KeyValuePair<string, string>>
        {
            new("Vendor", p.Vendor?.Name ?? ""), new("Project", p.Project?.Name ?? ""),
            new("Date", AppTime.Fmt(p.CreatedAtUtc, "dd-MMM-yyyy")), new("Status", p.Status.ToString()),
        };
        if (!string.IsNullOrWhiteSpace(p.DeliveryTerms)) meta.Add(new("Delivery Terms", p.DeliveryTerms!));
        return new DocumentModel
        {
            DocType = "Purchase Order", Title = "PURCHASE ORDER", DocNo = p.PoNo, Revision = 1, Status = p.Status.ToString(),
            Meta = meta,
            ShipTo = DocumentSupport.ShipTo(p.Project?.Name, deliverTo),
            Table = new DocTable
            {
                Columns = new() { new("#", 0.5f), new("Description", 4f), new("Unit", 1f), new("Qty", 1f, true), new("Unit price", 1.3f, true), new("Amount", 1.4f, true) },
                Rows = p.Lines.Select((l, i) => new[] { (i + 1).ToString(), l.Description, l.Unit ?? "", F(l.Quantity), F(l.UnitPrice), F(l.Amount) }).ToList(),
            },
            Totals = new() { new("Sub-total", F(p.SubTotal)), new("VAT", F(p.Vat)), new("Total (KD)", F(p.Total)) },
            VerifyUrl = DocumentSupport.VerifyUrl(req, "PurchaseOrder", id, 1),
            Stamp = p.Status == DocumentStatus.Approved ? await DocumentSupport.StampAsync(_db, "PurchaseOrder", id, ct) : null,
        };
    }

    private async Task<DocumentModel?> InvoiceModelAsync(long id, HttpRequest req, CancellationToken ct)
    {
        var i = await _db.Set<Invoice>().AsNoTracking().Include(x => x.Project).Include(x => x.Client).Include(x => x.Lines)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (i is null) return null;
        return new DocumentModel
        {
            DocType = "Payment Certificate", Title = "PAYMENT CERTIFICATE", DocNo = i.InvoiceNo, Revision = 1, Status = i.Status.ToString(),
            Meta = new() { new("Project", i.Project?.Name ?? ""), new("Client", i.Client?.Name ?? ""), new("Client Ref", i.Client?.ClientCode ?? ""), new("Type", i.BillingType.ToString()), new("Invoice date", i.InvoiceDate.ToString("dd-MMM-yyyy")), new("Status", i.Status.ToString()) },
            BillTo = DocumentSupport.BillTo(i.Client),
            Table = new DocTable { Columns = new() { new("#", 0.5f), new("Description", 4f), new("Scheduled value", 1.6f, true), new("% complete", 1.2f, true), new("This period", 1.5f, true) }, Rows = i.Lines.Select((l, n) => new[] { (n + 1).ToString(), l.Description, F(l.ScheduledValue), F(l.PercentComplete) + "%", F(l.AmountThisPeriod) }).ToList() },
            Totals = new() { new("This period billed", F(i.ThisPeriodBilled)), new("Retention", F(i.RetentionAmount)), new("VAT", F(i.Vat)), new("Advance recovered", F(i.AdvanceRecoveredThisPeriod)), new("Net payable (KD)", F(i.NetPayable)) },
            VerifyUrl = DocumentSupport.VerifyUrl(req, "Invoice", id, 1),
            Stamp = await DocumentSupport.StampAsync(_db, "Invoice", id, ct),
            Signatories = new() { "Prepared by", "Consultant", "Approved by" },
        };
    }
}
