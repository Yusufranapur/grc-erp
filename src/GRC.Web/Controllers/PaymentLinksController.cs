using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

/// <summary>
/// Online payment links (UPayments) for client invoices: generate a hosted checkout link, send it to the
/// client, and reconcile automatically. TRUST MODEL: the webhook and the return page are only TRIGGERS —
/// nothing is marked paid until the server itself re-verifies the transaction with the gateway
/// (get-payment-status) over an authenticated server-to-server call. A confirmed CAPTURE creates the
/// money-in Payment as Approved (the gateway capture is the second control), capped at the invoice balance.
/// </summary>
[ApiController]
[Route("api/v1/payment-links")]
public class PaymentLinksController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _current;
    private readonly INumberGenerator _numbers;
    private readonly IUPaymentsGateway _gateway;
    private readonly IProjectScope _scope;
    private readonly IConfiguration _cfg;
    public PaymentLinksController(IAppDbContext db, ICurrentUser current, INumberGenerator numbers,
        IUPaymentsGateway gateway, IProjectScope scope, IConfiguration cfg)
    { _db = db; _current = current; _numbers = numbers; _gateway = gateway; _scope = scope; _cfg = cfg; }

    public record CreateInput(long InvoiceId, decimal? Amount);
    public record EmailInput(string? ToEmail);

    private string PublicBaseUrl() => (_cfg["App:PublicBaseUrl"] ?? "https://cms.mashayeikhconstruction.com/").TrimEnd('/');

    private async Task<CompanyProfile?> GatewayConfigAsync(CancellationToken ct) =>
        await _db.Set<CompanyProfile>().AsNoTracking().OrderBy(x => x.Id).FirstOrDefaultAsync(ct);

    private static object Map(PaymentLink l) => new
    {
        l.Id, linkNo = l.LinkNo, l.InvoiceId, invoiceNo = l.Invoice?.InvoiceNo, l.Amount, l.Url,
        status = l.Status.ToString(), l.PaidAtUtc, l.PaymentId, l.EmailedTo, l.EmailedAtUtc,
        l.CreatedAtUtc, lastResult = l.LastGatewayResult,
    };

    private async Task<decimal> OutstandingAsync(Invoice inv, CancellationToken ct)
    {
        var paid = await _db.Set<Payment>().Where(p => p.InvoiceId == inv.Id && p.Status == DocumentStatus.Approved)
            .SumAsync(p => (decimal?)p.Amount, ct) ?? 0;
        return Math.Max(0, inv.NetPayable - paid);
    }

    /// <summary>Links for one invoice (newest first) + the current outstanding balance for the modal.</summary>
    [HttpGet("by-invoice/{invoiceId:long}"), HasPermission("Payments.Read")]
    public async Task<IActionResult> ForInvoice(long invoiceId, CancellationToken ct)
    {
        var inv = await _db.Set<Invoice>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == invoiceId, ct);
        if (inv is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(inv.ProjectId)) return NotFound();
        var links = await _db.Set<PaymentLink>().AsNoTracking().Include(l => l.Invoice)
            .Where(l => l.InvoiceId == invoiceId).OrderByDescending(l => l.Id).Take(50).ToListAsync(ct);
        var cfgRow = await GatewayConfigAsync(ct);
        return Ok(new
        {
            data = links.Select(Map), total = links.Count,
            outstanding = await OutstandingAsync(inv, ct),
            gatewayEnabled = cfgRow?.UpayEnabled == true && !string.IsNullOrEmpty(cfgRow.UpayApiToken),
        });
    }

    /// <summary>Generate a hosted payment link for an APPROVED invoice (amount defaults to the full balance).</summary>
    [HttpPost, HasPermission("Payments.Create")]
    public async Task<IActionResult> Create([FromBody] CreateInput i, CancellationToken ct)
    {
        var cfg = await GatewayConfigAsync(ct);
        if (cfg is null || !cfg.UpayEnabled || string.IsNullOrEmpty(cfg.UpayApiToken))
            return BadRequest(new ProblemDetails { Title = "Online payments are not enabled — configure the UPayments gateway in Company Profile first." });

        var inv = await _db.Set<Invoice>().Include(x => x.Client).FirstOrDefaultAsync(x => x.Id == i.InvoiceId, ct);
        if (inv is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(inv.ProjectId)) return NotFound();
        if (inv.Status != DocumentStatus.Approved)
            return BadRequest(new ProblemDetails { Title = "Payment links can only be generated for an approved invoice" });

        var outstanding = await OutstandingAsync(inv, ct);
        if (outstanding <= 0) return BadRequest(new ProblemDetails { Title = "This invoice is already fully paid" });
        var amount = Math.Round(i.Amount ?? outstanding, 3);
        if (amount <= 0) return BadRequest(new ProblemDetails { Title = "Amount must be greater than zero" });
        if (amount > outstanding + 0.001m)
            return BadRequest(new ProblemDetails { Title = $"Amount exceeds the invoice balance ({outstanding:0.###} KD outstanding)" });

        // PL numbering: seed a proper yearly-formatted sequence once (the generator's fallback prefix is ugly).
        if (!await _db.Set<NumberSequence>().AnyAsync(s => s.Key == "PAYMENTLINK", ct))
        {
            _db.Set<NumberSequence>().Add(new NumberSequence { Key = "PAYMENTLINK", Prefix = "PL", Pad = 4, Format = "{prefix}-{year}-{seq}", IsActive = true });
            await _db.SaveChangesAsync(ct);
        }
        var linkNo = await _numbers.NextAsync("PAYMENTLINK", null, ct);

        var res = await _gateway.CreateLinkAsync(cfg, inv, amount, linkNo, PublicBaseUrl(), ct);
        if (!res.Ok) return StatusCode(502, new ProblemDetails { Title = res.Error, Status = 502 });

        var link = new PaymentLink { LinkNo = linkNo, InvoiceId = inv.Id, Amount = amount, Url = res.Url!, TrackId = res.TrackId };
        _db.Set<PaymentLink>().Add(link);
        await _db.SaveChangesAsync(ct);
        link.Invoice = inv;
        return Ok(Map(link));
    }

    /// <summary>Email the link to the client (defaults to the invoice's client email).</summary>
    [HttpPost("{id:long}/email"), HasPermission("Payments.Create")]
    public async Task<IActionResult> Email(long id, [FromBody] EmailInput i, [FromServices] IEmailSender email, CancellationToken ct)
    {
        var l = await _db.Set<PaymentLink>().Include(x => x.Invoice).ThenInclude(v => v!.Client)
            .Include(x => x.Invoice).ThenInclude(v => v!.Project).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (l is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(l.Invoice!.ProjectId)) return NotFound();
        if (l.Status != PaymentLinkStatus.Pending) return BadRequest(new ProblemDetails { Title = $"This link is {l.Status} — generate a fresh one" });
        var to = string.IsNullOrWhiteSpace(i?.ToEmail) ? l.Invoice!.Client?.Email : i!.ToEmail!.Trim();
        if (string.IsNullOrWhiteSpace(to)) return BadRequest(new ProblemDetails { Title = "The client has no email on file — enter one" });
        if (!await email.IsConfiguredAsync(ct)) return BadRequest(new ProblemDetails { Title = "Outbound email (SMTP) is not configured" });

        var company = await GatewayConfigAsync(ct);
        var companyName = string.IsNullOrWhiteSpace(company?.Name) ? "G&R Construction" : company!.Name;
        var alreadyPaid = await _db.Set<Payment>().Where(p => p.InvoiceId == l.InvoiceId && p.Status == DocumentStatus.Approved)
            .SumAsync(p => (decimal?)p.Amount, ct) ?? 0;
        var (html, text) = EmailTemplates.BuildPaymentRequest(
            companyName, company?.BrandColor, l.Invoice!.Client?.Name, l.Url,
            l.Invoice.InvoiceNo, l.Invoice.InvoiceDate, l.Invoice.Project?.Name,
            l.Invoice.NetPayable, alreadyPaid, l.Amount,
            company?.Phone, company?.Email);
        var sent = await email.SendHtmlAsync(to, $"{companyName} — payment request for invoice {l.Invoice.InvoiceNo}", html, text, ct);
        if (!sent.Sent) return StatusCode(502, new ProblemDetails { Title = $"Email failed: {sent.Error}", Status = 502 });
        l.EmailedTo = to; l.EmailedAtUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(l));
    }

    /// <summary>Mark a pending link cancelled locally (stops the team sharing it; the ERP will refuse its webhook).</summary>
    [HttpPost("{id:long}/cancel"), HasPermission("Payments.Create")]
    public async Task<IActionResult> Cancel(long id, CancellationToken ct)
    {
        var l = await _db.Set<PaymentLink>().Include(x => x.Invoice).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (l is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(l.Invoice!.ProjectId)) return NotFound();
        if (l.Status != PaymentLinkStatus.Pending) return BadRequest(new ProblemDetails { Title = $"Already {l.Status}" });
        l.Status = PaymentLinkStatus.Cancelled;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(l));
    }

    /// <summary>Re-check a link with the gateway now (same verified path the webhook uses).</summary>
    [HttpPost("{id:long}/refresh"), HasPermission("Payments.Read")]
    public async Task<IActionResult> Refresh(long id, CancellationToken ct)
    {
        var l = await _db.Set<PaymentLink>().Include(x => x.Invoice).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (l is null) return NotFound();
        if (!_scope.IsAdmin && !(await _scope.VisibleProjectIdsAsync(ct)).Contains(l.Invoice!.ProjectId)) return NotFound();
        var (ok, error) = await VerifyAndSettleAsync(l, ct);
        if (!ok && error is not null) return StatusCode(502, new ProblemDetails { Title = error, Status = 502 });
        return Ok(Map(l));
    }

    /// <summary>Gateway callback (notificationUrl). Anonymous by necessity — treated ONLY as a wake-up call:
    /// we locate our link by our own order id / track id, then verify server-to-server before touching money.
    /// Always answers 200 so the gateway doesn't hammer retries for links we don't recognize.</summary>
    [HttpPost("webhook"), HttpGet("webhook"), AllowAnonymous]
    public async Task<IActionResult> Webhook(CancellationToken ct)
    {
        string payload = "";
        try
        {
            if (Request.HasFormContentType)
                payload = string.Join("&", Request.Form.Select(kv => $"{kv.Key}={kv.Value}"));
            else { using var r = new StreamReader(Request.Body); payload = await r.ReadToEndAsync(ct); }
        }
        catch { /* unreadable body — fall through to query string */ }
        payload += "&" + Request.QueryString.Value;

        // Find OUR reference in whatever arrived: the PL-#### order id we generated, else a known track id.
        var linkNo = System.Text.RegularExpressions.Regex.Match(payload, @"PL-\d{4}-\d+").Value;
        PaymentLink? l = null;
        if (!string.IsNullOrEmpty(linkNo))
            l = await _db.Set<PaymentLink>().Include(x => x.Invoice).FirstOrDefaultAsync(x => x.LinkNo == linkNo, ct);
        if (l is null)
        {
            var candidates = await _db.Set<PaymentLink>().Include(x => x.Invoice)
                .Where(x => x.Status == PaymentLinkStatus.Pending && x.TrackId != null)
                .OrderByDescending(x => x.Id).Take(100).ToListAsync(ct);
            l = candidates.FirstOrDefault(x => payload.Contains(x.TrackId!, StringComparison.OrdinalIgnoreCase));
        }
        if (l is null) return Ok(new { received = true });

        await VerifyAndSettleAsync(l, ct);
        return Ok(new { received = true });
    }

    /// <summary>The single settlement path: ask the GATEWAY, and only a confirmed capture moves money.
    /// Idempotent — a second webhook / refresh for a Paid link does nothing.</summary>
    private async Task<(bool Ok, string? Error)> VerifyAndSettleAsync(PaymentLink l, CancellationToken ct)
    {
        if (l.Status != PaymentLinkStatus.Pending) return (true, null);
        if (string.IsNullOrEmpty(l.TrackId)) return (false, "This link has no gateway track id to verify against");
        var cfg = await GatewayConfigAsync(ct);
        if (cfg is null || string.IsNullOrEmpty(cfg.UpayApiToken)) return (false, "Gateway is not configured");

        var st = await _gateway.GetStatusAsync(cfg, l.TrackId!, ct);
        if (!st.Ok) return (false, st.Error);
        l.LastGatewayResult = st.ResultText;
        if (!st.Captured) { await _db.SaveChangesAsync(ct); return (true, null); } // still unpaid — record what we saw

        // Confirmed capture → money-in Payment, Approved (the gateway capture is the checker), balance-capped.
        var inv = l.Invoice ?? await _db.Set<Invoice>().FirstAsync(x => x.Id == l.InvoiceId, ct);
        var priorPaid = await _db.Set<Payment>().Where(p => p.InvoiceId == inv.Id && p.Status == DocumentStatus.Approved)
            .SumAsync(p => (decimal?)p.Amount, ct) ?? 0;
        var amount = Math.Min(l.Amount, Math.Max(0, inv.NetPayable - priorPaid));
        var pay = new Payment
        {
            PaymentNo = await _numbers.NextAsync("PAYMENT", null, ct),
            InvoiceId = inv.Id, ProjectId = inv.ProjectId, ClientId = inv.ClientId,
            Amount = amount, Method = "Online (UPayments)", ReceivedDate = DateTime.UtcNow,
            Reference = $"{l.LinkNo} / {st.GatewayPaymentId ?? l.TrackId}",
            Status = DocumentStatus.Approved,
        };
        _db.Set<Payment>().Add(pay);
        l.Status = PaymentLinkStatus.Paid; l.PaidAtUtc = DateTime.UtcNow; l.GatewayPaymentId = st.GatewayPaymentId;
        try { await _db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException)
        {
            // Pentest F6: a concurrent webhook+refresh both passed the Pending check; the RowVersion on the link
            // makes the second committer lose. No duplicate Payment is created (the whole SaveChanges rolls back).
            // Treat as already-settled and return success idempotently instead of surfacing a 500.
            return (true, null);
        }
        l.PaymentId = pay.Id;

        // Tell the person who generated the link (bell + email) — money arrived while nobody was watching.
        if (l.CreatedById is long uid && uid > 0)
            _db.Set<Notification>().Add(new Notification
            {
                UserId = uid, Title = "Online payment received",
                Body = $"Invoice {inv.InvoiceNo}: {amount:0.###} KD was paid online via {l.LinkNo} — receipt {pay.PaymentNo} is posted against the invoice.",
                Link = DeepLinks.For("Invoice", inv.Id) ?? "#invoices", Type = NotificationType.Info,
                EmailEligible = true, CreatedAtUtc = DateTime.UtcNow,
            });
        await _db.SaveChangesAsync(ct);
        return (true, null);
    }
}
