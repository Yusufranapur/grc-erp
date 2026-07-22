using GRC.Application.Abstractions;
using GRC.Domain.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

/// <summary>Public (anonymous) document-verification target encoded into every PDF's QR code.
/// Scanning the QR shows the document's current number / revision / approval status — proving authenticity.</summary>
[ApiController]
[Route("api/v1/verify")]
[AllowAnonymous]
public class VerificationController : ControllerBase
{
    private readonly IAppDbContext _db;
    public VerificationController(IAppDbContext db) { _db = db; }

    [HttpGet]
    public async Task<IActionResult> Verify([FromQuery] string? type, [FromQuery] long id, [FromQuery] int? rev, CancellationToken ct)
    {
        (string no, string status)? found = type switch
        {
            "Quotation" => await _db.Set<Quotation>().AsNoTracking().Where(x => x.Id == id).Select(x => new ValueTuple<string, string>(x.QuotationNo, x.Status.ToString())).Cast<(string, string)?>().FirstOrDefaultAsync(ct),
            "Boq" => await _db.Set<Boq>().AsNoTracking().Where(x => x.Id == id).Select(x => new ValueTuple<string, string>(x.BoqNo, x.Status.ToString())).Cast<(string, string)?>().FirstOrDefaultAsync(ct),
            "PurchaseOrder" => await _db.Set<PurchaseOrder>().AsNoTracking().Where(x => x.Id == id).Select(x => new ValueTuple<string, string>(x.PoNo, x.Status.ToString())).Cast<(string, string)?>().FirstOrDefaultAsync(ct),
            "Estimation" => await _db.Set<Estimation>().AsNoTracking().Where(x => x.Id == id).Select(x => new ValueTuple<string, string>(x.EstimationNo, x.Status.ToString())).Cast<(string, string)?>().FirstOrDefaultAsync(ct),
            "MaterialRequest" => await _db.Set<MaterialRequest>().AsNoTracking().Where(x => x.Id == id).Select(x => new ValueTuple<string, string>(x.MrNo, x.Status.ToString())).Cast<(string, string)?>().FirstOrDefaultAsync(ct),
            "ChangeOrder" => await _db.Set<ChangeOrder>().AsNoTracking().Where(x => x.Id == id).Select(x => new ValueTuple<string, string>(x.ChangeOrderNo, x.Status.ToString())).Cast<(string, string)?>().FirstOrDefaultAsync(ct),
            "Rfi" => await _db.Set<Rfi>().AsNoTracking().Where(x => x.Id == id).Select(x => new ValueTuple<string, string>(x.RfiNo, x.Status.ToString())).Cast<(string, string)?>().FirstOrDefaultAsync(ct),
            "Invoice" => await _db.Set<Invoice>().AsNoTracking().Where(x => x.Id == id).Select(x => new ValueTuple<string, string>(x.InvoiceNo, x.Status.ToString())).Cast<(string, string)?>().FirstOrDefaultAsync(ct),
            "DailyLog" => await _db.Set<DailyLog>().AsNoTracking().Where(x => x.Id == id).Select(x => new ValueTuple<string, string>(x.LogNo, "Issued")).Cast<(string, string)?>().FirstOrDefaultAsync(ct),
            "Progress" => await _db.Set<ProgressUpdate>().AsNoTracking().Where(x => x.Id == id).Select(x => new ValueTuple<string, string>(x.ProgressNo, "Issued")).Cast<(string, string)?>().FirstOrDefaultAsync(ct),
            "Project" => await _db.Set<Project>().AsNoTracking().Where(x => x.Id == id).Select(x => new ValueTuple<string, string>(x.ProjectNo, x.Status.ToString())).Cast<(string, string)?>().FirstOrDefaultAsync(ct),
            _ => null,
        };
        var company = (await _db.Set<CompanyProfile>().AsNoTracking().FirstOrDefaultAsync(ct))?.Name ?? "G&R Construction";
        var now = GRC.Web.Services.AppTime.FmtLong(DateTime.UtcNow);
        string html;
        if (found is null)
        {
            html = Page(company, $"<div class='bad'>✕ Document not found</div><p>No <b>{Esc(type)}</b> matches this code. It may have been deleted or the code is invalid.</p>", now);
            return Content(html, "text/html");
        }
        var (no, status) = found.Value;
        var color = status switch { "Approved" => "#1FA971", "Rejected" or "Cancelled" => "#D9534F", "Submitted" or "UnderReview" => "#E0A800", _ => "#8089A8" };
        var ok = status == "Approved";
        var body =
            $"<div class='ico' style='color:{color}'>{(ok ? "✓" : "•")}</div>" +
            "<table>" +
            $"<tr><td>Document</td><th>{Esc(type)}</th></tr>" +
            $"<tr><td>Number</td><th>{Esc(no)}</th></tr>" +
            (rev.HasValue ? $"<tr><td>Revision</td><th>Rev {rev:00}</th></tr>" : "") +
            $"<tr><td>Status</td><th style='color:{color}'>{Esc(status)}</th></tr>" +
            "</table>" +
            (ok ? "<p class='note'>This document is an approved record in the system.</p>"
                : "<p class='note'>This document exists but is not in an approved state.</p>");
        return Content(Page(company, body, now), "text/html");
    }

    private static string Page(string company, string body, string now) =>
        "<!DOCTYPE html><html><head><meta charset='utf-8'><meta name='viewport' content='width=device-width,initial-scale=1'>" +
        "<title>Document Verification</title><style>" +
        "body{font-family:system-ui,Segoe UI,Arial,sans-serif;background:#eef0f8;margin:0;padding:24px;color:#222}" +
        ".card{max-width:420px;margin:24px auto;background:#fff;border-radius:14px;box-shadow:0 12px 40px rgba(31,42,103,.15);overflow:hidden}" +
        ".hd{background:#3B4CB8;color:#fff;padding:16px 20px;font-weight:700;font-size:18px}" +
        ".bd{padding:20px}.ico{font-size:46px;text-align:center;margin-bottom:8px}" +
        "table{width:100%;border-collapse:collapse}td,th{padding:7px 4px;text-align:left;border-bottom:1px solid #eef0f6}td{color:#777;width:40%}th{text-align:right}" +
        ".bad{color:#D9534F;font-size:22px;font-weight:700;text-align:center}.note{color:#777;font-size:13px;margin-top:14px}" +
        ".ft{padding:10px 20px;color:#999;font-size:11px;border-top:1px solid #eef0f6}</style></head><body>" +
        $"<div class='card'><div class='hd'>{Esc(company)} — Document Verification</div><div class='bd'>{body}</div>" +
        $"<div class='ft'>Verified {now}</div></div></body></html>";

    private static string Esc(string? s) => System.Net.WebUtility.HtmlEncode(s ?? "");
}
