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
[Route("api/v1/quotations")]
public class QuotationsController : ControllerBase
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    private readonly ICurrentUser _current;
    private readonly IApprovalEngine _approvals;
    private readonly IApprovalFinalizer _finalizer;
    private readonly ISalesScope _scope;
    public QuotationsController(IAppDbContext db, INumberGenerator numbers, ICurrentUser current, IApprovalEngine approvals, IApprovalFinalizer finalizer, ISalesScope scope)
    { _db = db; _numbers = numbers; _current = current; _approvals = approvals; _finalizer = finalizer; _scope = scope; }

    /// <summary>Owner-visible when the caller created the quotation OR its source BOQ is visible to them.</summary>
    private async Task<bool> CanSeeAsync(Quotation q, CancellationToken ct)
        => _scope.IsAdmin || q.CreatedById == (_current.UserId ?? 0) || await _scope.CanSeeBoqAsync(q.BoqId, ct);

    public record LineDto(long Id, long? BoqLineId, string Description, decimal Quantity, string? Unit, decimal Rate, decimal UnitCost, decimal Amount, DiscountType DiscountType, decimal DiscountValue, long? ItemId, string CostSource, string? CostSourceRef);
    public record LineInput(long? BoqLineId, string Description, decimal Quantity, string? Unit, decimal Rate, DiscountType DiscountType, decimal DiscountValue, long? ItemId = null, decimal UnitCost = 0, string? CostSource = null, string? CostSourceRef = null);
    private static QuotationCostSource ParseCostSource(string? s) => Enum.TryParse<QuotationCostSource>(s, true, out var v) ? v : QuotationCostSource.Manual;
    public record QuotationDto(long Id, string QuotationNo, long BoqId, string? BoqNo, long ClientId, string? ClientName, string? ClientRefNo,
        int Revision, DiscountType DiscountType, decimal DiscountValue, decimal VatPct, decimal SubTotal, decimal Vat, decimal GrandTotal,
        string? Terms, string? ShipToAddress, string? DeliveryTerms, string? DeliveryPeriod, DocumentStatus Status, long? ProjectId, string? ProjectNo, string? ProjectName,
        decimal TotalCost, decimal Profit, decimal MarginPct, List<LineDto> Lines, bool HasCostSheet, decimal CostSheetExtras, string? RowVersion);
    public record QuotationInput(long BoqId, DiscountType DiscountType, decimal DiscountValue, decimal VatPct, string? Terms,
        string? ShipToAddress, string? DeliveryTerms, string? DeliveryPeriod, List<LineInput> Lines, string? RowVersion = null);
    public record ReviseInput(string? Reason);
    public record RevisionDto(long Id, int Revision, string? Reason, DateTime CreatedAtUtc, string? SnapshotJson);

    private IQueryable<Quotation> Q() => _db.Set<Quotation>().Include(q => q.Boq).ThenInclude(b => b!.Inquiry).Include(q => q.Client).Include(q => q.Lines).Include(q => q.Project).Include(q => q.CostSheet);

    /// <summary>Cost-sheet math (single source of truth): extras = fixed amounts + financing + %-of-base
    /// buffers; landed = base + extras; suggested sell price = landed × (1 + profit%).</summary>
    internal static (decimal extras, decimal landed, decimal suggested) ComputeCostSheet(QuotationCostSheet s, decimal baseCost)
    {
        var fixedSum = s.LocalTransportation + s.DocumentsFees + s.Forwarding + s.Freight + s.Insurance + s.Charges + s.ClearingFees
                     + s.BankFeesPerMonth * Math.Max(0, s.NumberOfMonths);
        var pctSum = baseCost * (Math.Max(0, s.FluctuationPct) + Math.Max(0, s.OverheadPct)) / 100m;
        var extras = Math.Round(fixedSum + pctSum, 3);
        var landed = baseCost + extras;
        var suggested = Math.Round(landed * (1 + Math.Max(0, s.ProfitPct) / 100m), 3);
        return (extras, landed, suggested);
    }

    private static QuotationDto Map(Quotation q)
    {
        // Profitability: cost = Σ(unit cost × qty) PLUS the landed-cost sheet extras (freight/fees/financing/
        // overhead) so the margin is TRUE; revenue base = the client price after BOTH line and HEADER discounts,
        // before VAT (VAT is a pass-through, not ours). Margin is profit ÷ revenue.
        var baseCost = q.Lines.Sum(l => l.UnitCost * l.Quantity);
        var extras = q.CostSheet is null ? 0 : ComputeCostSheet(q.CostSheet, baseCost).extras;
        var totalCost = baseCost + extras;
        var headerDisc = q.DiscountType == DiscountType.Percent ? q.SubTotal * q.DiscountValue / 100m : q.DiscountValue;
        var netRevenue = q.SubTotal - headerDisc;
        var profit = netRevenue - totalCost;
        var marginPct = netRevenue > 0 ? Math.Round(profit / netRevenue * 100, 2) : 0;
        return new(q.Id, q.QuotationNo, q.BoqId, q.Boq?.BoqNo, q.ClientId, q.Client?.Name, q.Client?.ClientCode,
            q.Revision, q.DiscountType, q.DiscountValue, q.VatPct, q.SubTotal, q.Vat, q.GrandTotal, q.Terms, q.ShipToAddress, q.DeliveryTerms, q.DeliveryPeriod, q.Status,
            q.Project?.Id, q.Project?.ProjectNo, q.Boq?.Inquiry?.ProjectName,
            totalCost, profit, marginPct,
            q.Lines.Select(l => new LineDto(l.Id, l.BoqLineId, l.Description, l.Quantity, l.Unit, l.Rate, l.UnitCost, l.Amount, l.DiscountType, l.DiscountValue, l.ItemId, l.CostSource.ToString(), l.CostSourceRef)).ToList(),
            q.CostSheet is not null, extras, Concurrency.Token(q));
    }

    /// <summary>Validate header + line money inputs so no discount/VAT can drive a negative total. Percent
    /// discounts and VAT are 0–100; fixed discounts and rates/quantities are non-negative; a fixed line discount
    /// cannot exceed its own gross.</summary>
    private static string? ValidateInput(DiscountType headerType, decimal headerDisc, decimal vatPct, List<LineInput>? lines)
    {
        if (InputGuards.First(InputGuards.Pct("VAT %", vatPct), InputGuards.NonNeg("Discount", headerDisc)) is { } e) return e;
        if (headerType == DiscountType.Percent && headerDisc > 100m) return "Header discount % cannot exceed 100.";
        decimal subTotal = 0;
        foreach (var l in lines ?? new())
        {
            if (InputGuards.First(InputGuards.NonNeg("Quantity", l.Quantity), InputGuards.NonNeg("Rate", l.Rate), InputGuards.NonNeg("Unit cost", l.UnitCost), InputGuards.NonNeg("Discount", l.DiscountValue)) is { } le) return le;
            if (l.DiscountType == DiscountType.Percent && l.DiscountValue > 100m) return "A line discount % cannot exceed 100.";
            if (l.DiscountType == DiscountType.Fixed && l.DiscountValue > l.Quantity * l.Rate) return "A line's fixed discount cannot exceed the line amount.";
            var gross = l.Quantity * l.Rate;
            subTotal += gross - (l.DiscountType == DiscountType.Percent ? gross * l.DiscountValue / 100m : l.DiscountValue);
        }
        // A fixed overall discount cannot exceed the order subtotal — otherwise the grand total (and the project
        // contract value it becomes on approval) would go negative.
        if (headerType == DiscountType.Fixed && headerDisc > subTotal)
            return "The overall discount cannot exceed the order subtotal.";
        return null;
    }

    private void Recalculate(Quotation q, List<LineInput> lines)
    {
        // Replace lines: delete old rows explicitly (Restrict FK → Clear() alone throws "association severed").
        if (q.Lines.Count > 0) { _db.Set<QuotationLine>().RemoveRange(q.Lines); q.Lines.Clear(); }
        decimal subTotal = 0;
        foreach (var l in lines ?? new())
        {
            var gross = l.Quantity * l.Rate;
            var lineDisc = l.DiscountType == DiscountType.Percent ? gross * l.DiscountValue / 100m : l.DiscountValue;
            var net = gross - lineDisc;
            q.Lines.Add(new QuotationLine { BoqLineId = l.BoqLineId, ItemId = l.ItemId, Description = l.Description?.Trim() ?? "", Quantity = l.Quantity, Unit = l.Unit?.Trim(), Rate = l.Rate, UnitCost = l.UnitCost, Amount = net, DiscountType = l.DiscountType, DiscountValue = l.DiscountValue,
                CostSource = ParseCostSource(l.CostSource), CostSourceRef = l.CostSourceRef?.Trim() });
            subTotal += net;
        }
        var headerDisc = q.DiscountType == DiscountType.Percent ? subTotal * q.DiscountValue / 100m : q.DiscountValue;
        var taxable = subTotal - headerDisc;
        q.SubTotal = subTotal;
        q.Vat = taxable * q.VatPct / 100m;
        q.GrandTotal = taxable + q.Vat;
    }

    // Client-PDF totals with an explicit header-discount deduction line, so Sub-total − Discount + VAT = Grand Total.
    private static List<KeyValuePair<string, string>> BuildQuotationTotals(Quotation q, Func<decimal?, string> f)
    {
        var headerDisc = q.DiscountType == DiscountType.Percent ? q.SubTotal * q.DiscountValue / 100m : q.DiscountValue;
        var totals = new List<KeyValuePair<string, string>> { new("Sub-total", f(q.SubTotal)) };
        if (headerDisc != 0)
            totals.Add(new(q.DiscountType == DiscountType.Percent ? $"Discount ({f(q.DiscountValue)}%)" : "Discount", "-" + f(headerDisc)));
        totals.Add(new($"VAT ({f(q.VatPct)}%)", f(q.Vat)));
        totals.Add(new("Grand Total (KD)", f(q.GrandTotal)));
        return totals;
    }

    [HttpGet, HasPermission("Quotations.Read")]
    public async Task<IActionResult> List([FromQuery] string? q, [FromQuery] long? boqId, [FromQuery] long? clientId,
        [FromQuery] string? status, [FromQuery] long? createdById, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var query = Q().AsNoTracking();
        if (!_scope.IsAdmin) { var uid = _current.UserId ?? 0; var vis = await _scope.VisibleBoqIdsAsync(ct); query = query.Where(x => x.CreatedById == uid || vis.Contains(x.BoqId)); }
        if (boqId.HasValue) query = query.Where(x => x.BoqId == boqId);
        if (clientId.HasValue) query = query.Where(x => x.ClientId == clientId);
        if (createdById.HasValue) query = query.Where(x => x.CreatedById == createdById);
        if (Enum.TryParse<DocumentStatus>(status, true, out var st)) query = query.Where(x => x.Status == st);
        if (from.HasValue) query = query.Where(x => x.CreatedAtUtc >= from.Value);
        if (to.HasValue) query = query.Where(x => x.CreatedAtUtc < to.Value.AddDays(1));
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.QuotationNo.Contains(q));
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(x => x.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Ok(new { data = rows.Select(Map), page, pageSize, total });
    }

    [HttpGet("{id:long}"), HasPermission("Quotations.Read")]
    public async Task<IActionResult> Get(long id, CancellationToken ct)
    {
        var x = await Q().AsNoTracking().FirstOrDefaultAsync(q => q.Id == id, ct);
        if (x is null || !await CanSeeAsync(x, ct)) return NotFound();
        return Ok(Map(x));
    }

    /// <summary>Branded PDF via the centralized document engine (watermark + approval stamp + QR verification).</summary>
    [HttpGet("{id:long}/pdf"), HasPermission("Quotations.Read")]
    public async Task<IActionResult> Pdf(long id, [FromQuery] string? copy, [FromServices] IDocumentEngine engine, CancellationToken ct)
    {
        var audience = DocumentAudience.Parse(copy);
        if (DocumentAudience.Profiles[audience].InternalPermRequired && !DocumentAudience.CanInternal(User)) return Forbid();
        var q = await Q().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (q is null || !await CanSeeAsync(q, ct)) return NotFound();
        var dto = Map(q);
        var f = (decimal? d) => DocumentSupport.F(d);
        // Ship-To = the doc's own (editable) address, else the project/inquiry site address, else the short location.
        var boq = await _db.Set<Boq>().AsNoTracking().Include(b => b.Inquiry).FirstOrDefaultAsync(b => b.Id == q.BoqId, ct);
        var shipName = q.Project?.Name ?? boq?.Inquiry?.ProjectName;
        var shipAddr = !string.IsNullOrWhiteSpace(q.ShipToAddress) ? q.ShipToAddress
            : (q.Project?.SiteAddress ?? boq?.Inquiry?.SiteAddress ?? q.Project?.Location ?? boq?.Inquiry?.Location);
        var meta = new List<KeyValuePair<string, string>>
        {
            new("Client", dto.ClientName ?? ""), new("Client Ref", q.Client?.ClientCode ?? ""),
            new("Source BOQ", dto.BoqNo ?? ""), new("Date", GRC.Web.Services.AppTime.Fmt(q.CreatedAtUtc, "dd-MMM-yyyy")),
            new("Status", q.Status.ToString()),
        };
        if (!string.IsNullOrWhiteSpace(q.DeliveryTerms)) meta.Add(new("Delivery Terms", q.DeliveryTerms!));
        if (!string.IsNullOrWhiteSpace(q.DeliveryPeriod)) meta.Add(new("Delivery Period", q.DeliveryPeriod!));
        var model = new DocumentModel
        {
            DocType = "Quotation", Title = "QUOTATION", DocNo = dto.QuotationNo, Revision = dto.Revision,
            Status = q.Status.ToString(),
            Meta = meta,
            BillTo = DocumentSupport.BillTo(q.Client),
            ShipTo = DocumentSupport.ShipTo(shipName, shipAddr),
            Table = new DocTable
            {
                Columns = new() { new("#", 0.5f), new("Description", 4f), new("Unit", 1f), new("Qty", 1f, true), new("Rate", 1.2f, true), new("Amount", 1.4f, true) },
                Rows = dto.Lines.Select((l, i) => new[] { (i + 1).ToString(), l.Description, l.Unit ?? "", f(l.Quantity), f(l.Rate), f(l.Amount) }).ToList(),
            },
            // Show the header discount as its own line so Sub-total − Discount + VAT reconciles to Grand Total on the client PDF.
            Totals = BuildQuotationTotals(q, f),
            Terms = q.Terms,
            VerifyUrl = DocumentSupport.VerifyUrl(Request, "Quotation", id, dto.Revision),
            Stamp = q.Status == DocumentStatus.Approved ? await DocumentSupport.StampAsync(_db, "Quotation", id, ct) : null,
        };
        await DocumentAudience.ApplyAsync(_db, model, audience, "Quotation", id, q, ct);
        return File(engine.Render(model), "application/pdf", $"{dto.QuotationNo}{DocumentAudience.Profiles[audience].FileSuffix}.pdf");
    }

    [HttpPost, HasPermission("Quotations.Create")]
    public async Task<IActionResult> Create([FromBody] QuotationInput input, CancellationToken ct)
    {
        var boq = await _db.Set<Boq>().Include(b => b.Inquiry).FirstOrDefaultAsync(b => b.Id == input.BoqId, ct);
        if (boq is null) return BadRequest(new ProblemDetails { Title = "Select a valid BOQ" });
        // Phase 5 — the BOQ must be APPROVED before it can be quoted: quoting an unreviewed scope is how
        // wrong prices reach the client. (Was documented as the rule but never enforced.)
        if (boq.Status != DocumentStatus.Approved)
            return BadRequest(new ProblemDetails { Title = $"BOQ {boq.BoqNo} is {boq.Status} — a quotation can only be created from an APPROVED BOQ. Submit and approve it first." });
        if (ValidateInput(input.DiscountType, input.DiscountValue, input.VatPct, input.Lines) is { } verr) return BadRequest(new ProblemDetails { Title = verr });
        // Ship-To defaults from the inquiry's site address (editable per document); blank input inherits it.
        var shipTo = string.IsNullOrWhiteSpace(input.ShipToAddress)
            ? (boq.Inquiry?.SiteAddress ?? boq.Inquiry?.Location) : input.ShipToAddress.Trim();
        var q = new Quotation
        {
            QuotationNo = await _numbers.NextAsync("QUOTATION", null, ct), BoqId = boq.Id, ClientId = boq.ClientId,
            Revision = 1, DiscountType = input.DiscountType, DiscountValue = input.DiscountValue, VatPct = input.VatPct,
            Terms = input.Terms, ShipToAddress = shipTo, DeliveryTerms = input.DeliveryTerms, DeliveryPeriod = input.DeliveryPeriod, Status = DocumentStatus.Draft,
        };
        Recalculate(q, input.Lines);
        _db.Set<Quotation>().Add(q);
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == q.Id, ct)));
    }

    /// <summary>Enter-once: spin up a draft quotation from an APPROVED BOQ, copying its lines.
    /// Phase 5: each line's internal UnitCost is pre-filled from the BOQ's latest ESTIMATION
    /// (Σ estimated cost for that BOQ line ÷ quantity) — the estimate finally drives the quote's
    /// costing, profit strip and, on win, the project budget.</summary>
    [HttpPost("from-boq/{boqId:long}"), HasPermission("Quotations.Create")]
    public async Task<IActionResult> FromBoq(long boqId, CancellationToken ct)
    {
        // Scope guard (M-1): the estimation-derived unit costs this seeds are internal — only for a BOQ the caller may see.
        if (!_scope.IsAdmin && !await _scope.CanSeeBoqAsync(boqId, ct)) return NotFound();
        var boq = await _db.Set<Boq>().Include(b => b.Lines).FirstOrDefaultAsync(b => b.Id == boqId, ct);
        if (boq is null) return NotFound();
        if (boq.Status != DocumentStatus.Approved)
            return BadRequest(new ProblemDetails { Title = $"BOQ {boq.BoqNo} is {boq.Status} — a quotation can only be created from an APPROVED BOQ. Submit and approve it first." });

        // Cost basis for this BOQ: prefer the latest APPROVED estimation (the maker-checker makes it the
        // authoritative worksheet); fall back to the latest of any status only when none is approved yet.
        var est = await _db.Set<Estimation>().Include(e => e.Lines).AsNoTracking()
                      .Where(e => e.BoqId == boqId && e.Status == DocumentStatus.Approved).OrderByDescending(e => e.Id).FirstOrDefaultAsync(ct)
                  ?? await _db.Set<Estimation>().Include(e => e.Lines).AsNoTracking()
                      .Where(e => e.BoqId == boqId).OrderByDescending(e => e.Id).FirstOrDefaultAsync(ct);
        decimal CostOf(BoqLine l)
        {
            var lines = est?.Lines.Where(x => x.BoqLineId == l.Id).ToList();
            if (lines is null || lines.Count == 0) return 0;
            var total = lines.Sum(x => x.Total);            // Σ qty × unit cost across cost types for this BOQ line
            return l.Quantity > 0 ? Math.Round(total / l.Quantity, 3) : 0;
        }

        var q = new Quotation
        {
            QuotationNo = await _numbers.NextAsync("QUOTATION", null, ct), BoqId = boq.Id, ClientId = boq.ClientId,
            Revision = 1, DiscountType = DiscountType.Fixed, DiscountValue = 0, VatPct = 0, Status = DocumentStatus.Draft,
        };
        Recalculate(q, boq.Lines.OrderBy(l => l.ItemNo).Select(l => new LineInput(l.Id, l.Description, l.Quantity, l.Unit, l.Rate ?? 0, DiscountType.Fixed, 0, l.ItemId, CostOf(l))).ToList());
        _db.Set<Quotation>().Add(q);
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == q.Id, ct)));
    }

    /// <summary>The approved BOQ's lines as READY quotation-line inputs (V2 — kills the "Quotations → Add makes
    /// unlinked lines" trap): description/qty/unit/item + BoqLineId + the estimation-based unit cost, exactly what
    /// FromBoq seeds. The Add/Edit quotation form loads these LINKED when a BOQ is picked.</summary>
    [HttpGet("boq-lines/{boqId:long}"), HasPermission("Quotations.Read")]
    public async Task<IActionResult> BoqLines(long boqId, CancellationToken ct)
    {
        // Scope guard (M-1): unit costs here come from the internal estimation — restrict to a BOQ the caller may see.
        if (!_scope.IsAdmin && !await _scope.CanSeeBoqAsync(boqId, ct)) return NotFound();
        var boq = await _db.Set<Boq>().AsNoTracking().Include(b => b.Lines).FirstOrDefaultAsync(b => b.Id == boqId, ct);
        if (boq is null) return NotFound();
        if (boq.Status != DocumentStatus.Approved) return Ok(new { boqNo = boq.BoqNo, approved = false, data = Array.Empty<object>() });
        var est = await _db.Set<Estimation>().Include(e => e.Lines).AsNoTracking()
                      .Where(e => e.BoqId == boqId && e.Status == DocumentStatus.Approved).OrderByDescending(e => e.Id).FirstOrDefaultAsync(ct)
                  ?? await _db.Set<Estimation>().Include(e => e.Lines).AsNoTracking()
                      .Where(e => e.BoqId == boqId).OrderByDescending(e => e.Id).FirstOrDefaultAsync(ct);
        decimal CostOf(BoqLine l)
        {
            var lines = est?.Lines.Where(x => x.BoqLineId == l.Id).ToList();
            if (lines is null || lines.Count == 0) return 0;
            var total = lines.Sum(x => x.Total);
            return l.Quantity > 0 ? Math.Round(total / l.Quantity, 3) : 0;
        }
        return Ok(new
        {
            boqNo = boq.BoqNo, approved = true,
            data = boq.Lines.OrderBy(l => l.ItemNo).Select(l => new
            {
                boqLineId = l.Id, itemId = l.ItemId, description = l.Description, quantity = l.Quantity,
                unit = l.Unit, rate = l.Rate ?? 0, unitCost = CostOf(l),
            }),
        });
    }

    // ═══════════ Landed-cost sheet (2026-07-09 — from the trading cost-sheet reference; no BG/tender fees) ═══════════

    public record CostSheetInput(string? Incoterm, decimal LocalTransportation, decimal DocumentsFees, decimal Forwarding,
        decimal Freight, decimal Insurance, decimal Charges, decimal ClearingFees, decimal BankFeesPerMonth, int NumberOfMonths,
        decimal FluctuationPct, decimal OverheadPct, decimal ProfitPct, string? Notes);

    private object CostSheetDto(Quotation q, QuotationCostSheet s)
    {
        var baseCost = q.Lines.Sum(l => l.UnitCost * l.Quantity);
        var (extras, landed, suggested) = ComputeCostSheet(s, baseCost);
        // Revenue base = client price after the header discount, pre-VAT (matches Map's margin base).
        var netRevenue = q.SubTotal - (q.DiscountType == DiscountType.Percent ? q.SubTotal * q.DiscountValue / 100m : q.DiscountValue);
        return new
        {
            s.Incoterm, s.LocalTransportation, s.DocumentsFees, s.Forwarding, s.Freight, s.Insurance, s.Charges,
            s.ClearingFees, s.BankFeesPerMonth, s.NumberOfMonths, s.FluctuationPct, s.OverheadPct, s.ProfitPct, s.Notes,
            // Live computation vs the current quotation
            baseCost, extras, landedCost = landed, suggestedPrice = suggested,
            quotedSubTotal = q.SubTotal, trueProfit = netRevenue - landed,
            trueMarginPct = netRevenue > 0 ? Math.Round((netRevenue - landed) / netRevenue * 100, 2) : 0,
        };
    }

    [HttpGet("{id:long}/cost-sheet"), HasPermission("Quotations.Read")]
    public async Task<IActionResult> GetCostSheet(long id, CancellationToken ct)
    {
        var q = await Q().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (q is null) return NotFound();
        if (!await CanSeeAsync(q, ct)) return NotFound();
        return Ok(CostSheetDto(q, q.CostSheet ?? new QuotationCostSheet { QuotationId = id }));
    }

    /// <summary>Upsert the quotation's landed-cost sheet. Editable while the quotation itself is editable —
    /// once submitted/approved the costing is locked with the document (maker-checker consistency).</summary>
    [HttpPut("{id:long}/cost-sheet"), HasPermission("Quotations.Edit")]
    public async Task<IActionResult> SaveCostSheet(long id, [FromBody] CostSheetInput i, CancellationToken ct)
    {
        var q = await _db.Set<Quotation>().Include(x => x.Lines).Include(x => x.CostSheet).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (q is null) return NotFound();
        if (!await CanSeeAsync(q, ct)) return NotFound();
        if (q.Status is not (DocumentStatus.Draft or DocumentStatus.Returned))
            return BadRequest(new ProblemDetails { Title = "Only a draft or returned quotation's cost sheet can be edited — the costing locks with the document." });
        if (InputGuards.First(
                InputGuards.NonNeg("Local transportation", i.LocalTransportation), InputGuards.NonNeg("Documents fees", i.DocumentsFees),
                InputGuards.NonNeg("Forwarding", i.Forwarding), InputGuards.NonNeg("Freight", i.Freight),
                InputGuards.NonNeg("Insurance", i.Insurance), InputGuards.NonNeg("Charges", i.Charges),
                InputGuards.NonNeg("Clearing fees", i.ClearingFees), InputGuards.NonNeg("Bank fees / month", i.BankFeesPerMonth),
                InputGuards.Pct("Fluctuation %", i.FluctuationPct), InputGuards.Pct("Overhead %", i.OverheadPct)) is { } g)
            return BadRequest(new ProblemDetails { Title = g });
        if (i.NumberOfMonths is < 0 or > 120) return BadRequest(new ProblemDetails { Title = "Number of months must be between 0 and 120" });
        if (i.ProfitPct is < 0 or > 500) return BadRequest(new ProblemDetails { Title = "Profit % must be between 0 and 500" });

        var s = q.CostSheet;
        if (s is null) { s = new QuotationCostSheet { QuotationId = q.Id }; _db.Set<QuotationCostSheet>().Add(s); }
        s.Incoterm = i.Incoterm?.Trim();
        s.LocalTransportation = i.LocalTransportation; s.DocumentsFees = i.DocumentsFees; s.Forwarding = i.Forwarding;
        s.Freight = i.Freight; s.Insurance = i.Insurance; s.Charges = i.Charges; s.ClearingFees = i.ClearingFees;
        s.BankFeesPerMonth = i.BankFeesPerMonth; s.NumberOfMonths = i.NumberOfMonths;
        s.FluctuationPct = i.FluctuationPct; s.OverheadPct = i.OverheadPct; s.ProfitPct = i.ProfitPct;
        s.Notes = i.Notes?.Trim();
        await _db.SaveChangesAsync(ct);
        return Ok(CostSheetDto(q, s));
    }

    [HttpPut("{id:long}"), HasPermission("Quotations.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] QuotationInput input, CancellationToken ct)
    {
        var q = await _db.Set<Quotation>().Include(x => x.Lines).Include(x => x.Boq!).ThenInclude(b => b.Inquiry)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (q is null) return NotFound();
        if (!await CanSeeAsync(q, ct)) return NotFound();
        if (q.Status is not (DocumentStatus.Draft or DocumentStatus.Returned)) return BadRequest(new ProblemDetails { Title = "Only a draft or returned quotation can be edited — a submitted quotation is locked while it awaits approval (maker-checker)" });
        if (ValidateInput(input.DiscountType, input.DiscountValue, input.VatPct, input.Lines) is { } verr) return BadRequest(new ProblemDetails { Title = verr });
        q.DiscountType = input.DiscountType; q.DiscountValue = input.DiscountValue; q.VatPct = input.VatPct; q.Terms = input.Terms;
        q.ShipToAddress = string.IsNullOrWhiteSpace(input.ShipToAddress)
            ? (q.Boq?.Inquiry?.SiteAddress ?? q.Boq?.Inquiry?.Location) : input.ShipToAddress.Trim();
        q.DeliveryTerms = input.DeliveryTerms; q.DeliveryPeriod = input.DeliveryPeriod;
        Recalculate(q, input.Lines);
        Concurrency.Stamp(_db, q, input.RowVersion);   // stale edit → 409 via DbExceptionMiddleware
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpDelete("{id:long}"), HasPermission("Quotations.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var q = await _db.Set<Quotation>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (q is null) return NotFound();
        if (!await CanSeeAsync(q, ct)) return NotFound();
        if (q.Status == DocumentStatus.Approved) return BadRequest(new ProblemDetails { Title = "An approved quotation cannot be deleted" });
        await ApprovalCleanup.CancelOpenAsync(_db, DocTypes.Quotation, id, ct);   // don't orphan an open approval request
        _db.Set<Quotation>().Remove(q);
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    /// <summary>Open a new revision of an approved quotation: snapshot the current version to history, bump Revision, return it to Draft for re-pricing. Blocked once it has won a project.</summary>
    [HttpPost("{id:long}/revise"), HasPermission("Quotations.Edit")]
    public async Task<IActionResult> Revise(long id, [FromBody] ReviseInput? input, CancellationToken ct)
    {
        var q = await _db.Set<Quotation>().Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (q is null) return NotFound();
        if (!await CanSeeAsync(q, ct)) return NotFound();
        if (q.Status == DocumentStatus.Draft) return BadRequest(new ProblemDetails { Title = "This quotation is still a draft — edit it directly instead of revising" });
        // A revision returns the quotation to Draft for re-pricing; that must not happen while an approval is open,
        // or the stale (old-amount) request could be approved against the re-priced document. Withdraw first.
        if (await _approvals.FindOpenAsync(DocTypes.Quotation, id, ct) is not null)
            return BadRequest(new ProblemDetails { Title = "This quotation is awaiting approval — reject or await that decision before opening a revision." });
        if (await _db.Set<Project>().AnyAsync(p => p.SourceQuotationId == id, ct)) return BadRequest(new ProblemDetails { Title = "This quotation has already become a project and can no longer be revised" });

        var snapshot = JsonSerializer.Serialize(new
        {
            q.Revision, q.Status, q.DiscountType, q.DiscountValue, q.VatPct, q.SubTotal, q.Vat, q.GrandTotal, q.Terms,
            Lines = q.Lines.Select(l => new { l.BoqLineId, l.Description, l.Quantity, l.Unit, l.Rate, l.Amount, l.DiscountType, l.DiscountValue }),
        });
        _db.Set<QuotationRevision>().Add(new QuotationRevision { QuotationId = q.Id, Revision = q.Revision, SnapshotJson = snapshot, Reason = input?.Reason?.Trim(), CreatedAtUtc = DateTime.UtcNow });
        q.Revision += 1;
        q.Status = DocumentStatus.Draft;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    /// <summary>Revision history (prior versions snapshotted on each /revise), newest first.</summary>
    [HttpGet("{id:long}/revisions"), HasPermission("Quotations.Read")]
    public async Task<IActionResult> Revisions(long id, CancellationToken ct)
    {
        // Scope guard (M-2): revision snapshots carry full line pricing — gate like the record itself, not just existence.
        var q = await _db.Set<Quotation>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (q is null || !await CanSeeAsync(q, ct)) return NotFound();
        var data = await _db.Set<QuotationRevision>().AsNoTracking().Where(r => r.QuotationId == id)
            .OrderByDescending(r => r.Revision)
            .Select(r => new RevisionDto(r.Id, r.Revision, r.Reason, r.CreatedAtUtc, r.SnapshotJson)).ToListAsync(ct);
        return Ok(new { data, page = 1, pageSize = data.Count, total = data.Count });
    }

    // ── Workflow ──
    [HttpPost("{id:long}/submit"), HasPermission("Quotations.Edit")]
    public async Task<IActionResult> Submit(long id, CancellationToken ct)
    {
        var q = await _db.Set<Quotation>().Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (q is null) return NotFound();
        if (!await CanSeeAsync(q, ct)) return NotFound();
        if (q.Status is not (DocumentStatus.Draft or DocumentStatus.Returned)) return BadRequest(new ProblemDetails { Title = $"Cannot submit a {q.Status} quotation" });
        // No empty/zero-value submit: it would win into a 0-value Project + Won inquiry (phantom project).
        if (q.Lines.Count == 0 || q.GrandTotal <= 0) return BadRequest(new ProblemDetails { Title = "Add at least one line with a value before submitting — a quotation must have a positive total." });
        q.Status = DocumentStatus.Submitted;
        await _db.SaveChangesAsync(ct);
        await _approvals.RouteAsync(DocTypes.Quotation, q.Id, null, q.GrandTotal, _current.UserId ?? q.CreatedById ?? 0, ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    [HttpPost("{id:long}/reject"), HasPermission("Quotations.Approve")]
    public async Task<IActionResult> Reject(long id, CancellationToken ct)
    {
        var q = await _db.Set<Quotation>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (q is null) return NotFound();
        if (q.Status is not (DocumentStatus.Submitted or DocumentStatus.UnderReview)) return BadRequest(new ProblemDetails { Title = "Only a submitted quotation can be rejected" });
        var req = await _approvals.FindOpenAsync(DocTypes.Quotation, id, ct);
        if (req is not null)
        {
            var rr = await _approvals.DecideAsync(req.Id, _current.UserId ?? 0, ApprovalAction.Reject, null, null, ct);
            if (!rr.Success) return StatusCode(rr.Status, new ProblemDetails { Title = rr.Error, Status = rr.Status });
            return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
        }
        q.Status = DocumentStatus.Rejected;
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    /// <summary>Approve the quotation → on final approval the finalizer creates the Project (core funnel rule).</summary>
    [HttpPost("{id:long}/approve"), HasPermission("Quotations.Approve")]
    public async Task<IActionResult> Approve(long id, CancellationToken ct)
    {
        var q = await _db.Set<Quotation>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (q is null) return NotFound();
        if (q.Status is not (DocumentStatus.Submitted or DocumentStatus.UnderReview)) return BadRequest(new ProblemDetails { Title = "Only a submitted quotation can be approved" });
        if (await _db.Set<Project>().AnyAsync(p => p.SourceQuotationId == id, ct)) return BadRequest(new ProblemDetails { Title = "A project already exists for this quotation" });

        var req = await _approvals.FindOpenAsync(DocTypes.Quotation, id, ct);
        if (req is not null)
        {
            var r = await _approvals.DecideAsync(req.Id, _current.UserId ?? 0, ApprovalAction.Approve, null, null, ct);
            if (!r.Success) return StatusCode(r.Status, new ProblemDetails { Title = r.Error, Status = r.Status });
            return Ok(await ApproveResult(id, ct));
        }
        if (Sod.BlocksSelfApproval(_current, q.CreatedById)) return StatusCode(403, new ProblemDetails { Title = "You cannot approve a quotation you created", Status = 403 });
        await _finalizer.FinalizeAsync(DocTypes.Quotation, id, ct);
        return Ok(await ApproveResult(id, ct));
    }

    /// <summary>
    /// Super-Admin only: reverse an accidental approval. Removes the auto-created project and returns the
    /// quotation to Draft — allowed ONLY when that project has no downstream activity (pristine), so real
    /// work is never deleted. The unique SourceQuotationId index is filtered on IsDeleted, so the quotation
    /// can be cleanly re-submitted and re-approved afterwards.
    /// </summary>
    [HttpPost("{id:long}/reverse-approval"), HasPermission("Quotations.Approve")]
    public async Task<IActionResult> ReverseApproval(long id, CancellationToken ct)
    {
        if (!_current.IsSuperAdmin)
            return StatusCode(403, new ProblemDetails { Status = 403, Title = "Only a Super Admin can reverse an approval" });

        var q = await _db.Set<Quotation>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (q is null) return NotFound();
        if (q.Status != DocumentStatus.Approved)
            return BadRequest(new ProblemDetails { Title = $"Only an approved quotation can be reversed (this one is {q.Status})" });

        var project = await _db.Set<Project>().FirstOrDefaultAsync(p => p.SourceQuotationId == id, ct);
        if (project is not null)
        {
            // Refuse only when the project carries real money / operational activity. The auto/early SETUP that a
            // fresh approval (and its budget generation) produces — budget, cost codes, baselines, team — is removed
            // together with the project below, so an accidental approve can still be undone even after a budget exists.
            var blockers = new List<string>();
            if (await _db.Set<PurchaseOrder>().AnyAsync(x => x.ProjectId == project.Id, ct)) blockers.Add("purchase orders");
            if (await _db.Set<CostEntry>().AnyAsync(x => x.ProjectId == project.Id, ct)) blockers.Add("cost entries");
            if (await _db.Set<Invoice>().AnyAsync(x => x.ProjectId == project.Id, ct)) blockers.Add("client invoices");
            if (await _db.Set<Payment>().AnyAsync(x => x.ProjectId == project.Id, ct)) blockers.Add("payments");
            if (await _db.Set<CustodyAssignment>().AnyAsync(x => x.ProjectId == project.Id || x.ScopeProjects.Any(sp => sp.ProjectId == project.Id), ct)) blockers.Add("custody");
            if (await _db.Set<ChangeOrder>().AnyAsync(x => x.ProjectId == project.Id, ct)) blockers.Add("change orders");
            if (await _db.Set<MaterialRequest>().AnyAsync(x => x.ProjectId == project.Id, ct)) blockers.Add("material requests");
            if (await _db.Set<Expense>().AnyAsync(x => x.ProjectId == project.Id, ct)) blockers.Add("expenses");
            if (await _db.Set<GoodsReceipt>().AnyAsync(x => x.ProjectId == project.Id, ct)) blockers.Add("goods receipts");
            if (await _db.Set<VendorInvoice>().AnyAsync(x => x.ProjectId == project.Id, ct)) blockers.Add("vendor invoices");
            if (await _db.Set<ProgressUpdate>().AnyAsync(x => x.ProjectId == project.Id, ct)) blockers.Add("progress updates");
            if (await _db.Set<Milestone>().AnyAsync(x => x.ProjectId == project.Id, ct)) blockers.Add("milestones");
            if (await _db.Set<ProjectTask>().AnyAsync(x => x.ProjectId == project.Id, ct)) blockers.Add("tasks");
            if (await _db.Set<Contract>().AnyAsync(x => x.ProjectId == project.Id, ct)) blockers.Add("contracts");
            if (blockers.Count > 0)
                return StatusCode(409, new ProblemDetails { Status = 409, Title = $"Cannot reverse — project {project.ProjectNo} already has {string.Join(", ", blockers)}. Reversal is only for undoing an accidental approval before any real activity (a budget or cost codes are fine — they're removed automatically)." });

            // Un-stamp BOQ lines that budget-generation back-stamped to this project's cost codes, so a later re-approval
            // regenerates fresh cost codes rather than reusing soft-deleted ones.
            var ccIds = await _db.Set<CostCode>().Where(c => c.ProjectId == project.Id).Select(c => c.Id).ToListAsync(ct);
            if (ccIds.Count > 0)
                foreach (var bl in await _db.Set<BoqLine>().Where(l => l.CostCodeId != null && ccIds.Contains(l.CostCodeId.Value)).ToListAsync(ct))
                    bl.CostCodeId = null;

            // Remove the auto/early setup, then the project. Budgets & cost codes soft-delete (rows persist so any FK
            // references stay valid); budget-lines/baselines/members hard-delete; the project soft-deletes (its
            // SourceQuotationId unique index is filtered on IsDeleted, so the quotation can be re-approved cleanly).
            var budgets = await _db.Set<Budget>().Include(b => b.Lines).Where(b => b.ProjectId == project.Id).ToListAsync(ct);
            foreach (var b in budgets) if (b.Lines.Count > 0) _db.Set<BudgetLine>().RemoveRange(b.Lines);
            _db.Set<Budget>().RemoveRange(budgets);
            _db.Set<Baseline>().RemoveRange(await _db.Set<Baseline>().Where(x => x.ProjectId == project.Id).ToListAsync(ct));
            _db.Set<CostCode>().RemoveRange(await _db.Set<CostCode>().Where(x => x.ProjectId == project.Id).ToListAsync(ct));
            // Phase 1 auto-creates the General Cost Center with the project — remove it with the rest of the setup.
            _db.Set<CostCenter>().RemoveRange(await _db.Set<CostCenter>().Where(x => x.ProjectId == project.Id).ToListAsync(ct));
            _db.Set<ProjectMember>().RemoveRange(await _db.Set<ProjectMember>().Where(m => m.ProjectId == project.Id).ToListAsync(ct));
            _db.Set<Project>().Remove(project);
        }

        // Return the quotation to Draft, cancel its now-terminal approval request, and un-Win the inquiry.
        q.Status = DocumentStatus.Draft;
        foreach (var r in await _db.Set<ApprovalRequest>().Where(r => r.EntityType == DocTypes.Quotation && r.EntityId == id && r.Status == ApprovalRequestStatus.Approved).ToListAsync(ct))
            r.Status = ApprovalRequestStatus.Cancelled;
        var boq = await _db.Set<Boq>().FirstOrDefaultAsync(b => b.Id == q.BoqId, ct);
        if (boq is not null)
        {
            var inquiry = await _db.Set<Inquiry>().FirstOrDefaultAsync(i => i.Id == boq.InquiryId, ct);
            if (inquiry is not null && inquiry.Status == InquiryStatus.Won) inquiry.Status = InquiryStatus.QuotationPreparation;
        }
        _db.Set<AuditLog>().Add(new AuditLog
        {
            UserId = _current.UserId ?? 0, Module = "Quotations", Action = "ReverseApproval",
            EntityType = DocTypes.Quotation, EntityId = id.ToString(), WhenUtc = DateTime.UtcNow,
            AfterJson = JsonSerializer.Serialize(new { reversedProjectId = project?.Id, reversedProjectNo = project?.ProjectNo }),
        });
        await _db.SaveChangesAsync(ct);
        return Ok(Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)));
    }

    // Re-read the quotation + the project the finalizer created (if the workflow is now complete).
    private async Task<object> ApproveResult(long id, CancellationToken ct)
    {
        var saved = Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct));
        var proj = await _db.Set<Project>().AsNoTracking().FirstOrDefaultAsync(p => p.SourceQuotationId == id, ct);
        return new { quotation = saved, projectId = proj?.Id, projectNo = proj?.ProjectNo };
    }

    // ───────────────────────── RFQ ↔ Quotation cost mapping (procurement→costing loop) ─────────────────────────

    public record RfqCostRow(long QuotationLineId, long BoqLineId, string Description, decimal Quantity,
        decimal CurrentCost, string CostSource, decimal RfqCost, string RfqNo, string VendorName, bool IsAwarded, decimal? VariancePct);

    // Vendor bids per BOQ line — from PROJECT RFQs (Mode B, when the quotation was won) AND TENDER RFQs raised
    // straight on this quotation's BOQ (Mode A). Awarded price wins as the reference; otherwise the lowest live bid.
    private async Task<List<RfqCostRow>> ComputeRfqCostRowsAsync(Quotation q, long? projectId, CancellationToken ct)
    {
        var boqLineIds = q.Lines.Where(l => l.BoqLineId != null).Select(l => l.BoqLineId!.Value).Distinct().ToList();
        if (boqLineIds.Count == 0) return new();
        var bids = await _db.Set<VendorQuotationLine>().AsNoTracking()
            .Where(l => l.RfqLineId != null && l.RfqLine!.BoqLineId != null && boqLineIds.Contains(l.RfqLine.BoqLineId!.Value)
                     && (l.VendorQuotation!.Rfq!.BoqId == q.BoqId || (projectId != null && l.VendorQuotation.Rfq.ProjectId == projectId)))
            .Select(l => new
            {
                BoqLineId = l.RfqLine!.BoqLineId!.Value, l.UnitPrice,
                VqStatus = l.VendorQuotation!.Status, RfqStatus = l.VendorQuotation.Rfq!.Status,
                RfqNo = l.VendorQuotation.Rfq.RfqNo, Vendor = l.VendorQuotation.Vendor!.Name,
            }).ToListAsync(ct);

        var rows = new List<RfqCostRow>();
        foreach (var l in q.Lines.Where(x => x.BoqLineId != null))
        {
            var mine = bids.Where(b => b.BoqLineId == l.BoqLineId && b.UnitPrice > 0).ToList();
            if (mine.Count == 0) continue;
            var awarded = mine.Where(b => b.VqStatus == DocumentStatus.Approved && b.RfqStatus == DocumentStatus.Approved)
                              .OrderBy(b => b.UnitPrice).FirstOrDefault();
            var best = awarded ?? mine.OrderBy(b => b.UnitPrice).First();
            rows.Add(new RfqCostRow(l.Id, l.BoqLineId!.Value, l.Description, l.Quantity, l.UnitCost, l.CostSource.ToString(),
                best.UnitPrice, best.RfqNo, best.Vendor, awarded != null,
                l.UnitCost > 0 ? Math.Round((best.UnitPrice - l.UnitCost) / l.UnitCost * 100, 1) : null));
        }
        return rows;
    }

    /// <summary>Compare this quotation's line costs against RFQ pricing for the same BOQ items on the won project —
    /// powers the "RFQ pricing exists — use / override / compare" flow.</summary>
    [HttpGet("{id:long}/rfq-costs"), HasPermission("Quotations.Read")]
    public async Task<IActionResult> RfqCosts(long id, CancellationToken ct)
    {
        var q = await _db.Set<Quotation>().AsNoTracking().Include(x => x.Lines).Include(x => x.Project).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (q is null || !await CanSeeAsync(q, ct)) return NotFound();
        var projectId = q.Project?.Id;
        return Ok(new { projectId, data = await ComputeRfqCostRowsAsync(q, projectId, ct) });
    }

    /// <summary>Adopt RFQ pricing into this quotation's COSTING (UnitCost + CostSource only — the client Rate and
    /// all client-facing totals are never touched, so this is safe on any status). lineIds empty = every line that
    /// has RFQ pricing. Each change is audited.</summary>
    public record ApplyRfqCostsInput(List<long>? LineIds);
    [HttpPost("{id:long}/apply-rfq-costs"), HasPermission("Quotations.Edit")]
    public async Task<IActionResult> ApplyRfqCosts(long id, [FromBody] ApplyRfqCostsInput input, CancellationToken ct)
    {
        var q = await _db.Set<Quotation>().Include(x => x.Lines).Include(x => x.Project).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (q is null || !await CanSeeAsync(q, ct)) return NotFound();
        if (q.Project?.Id is not long projectId) return BadRequest(new ProblemDetails { Title = "This quotation has no project yet — RFQ pricing appears once the project is won and sourcing starts." });
        var rows = await ComputeRfqCostRowsAsync(q, projectId, ct);
        int applied = 0;
        foreach (var r in rows)
        {
            if (input.LineIds is { Count: > 0 } && !input.LineIds.Contains(r.QuotationLineId)) continue;
            var line = q.Lines.First(l => l.Id == r.QuotationLineId);
            if (line.UnitCost == r.RfqCost && line.CostSource == QuotationCostSource.Rfq) continue;   // already in sync
            line.UnitCost = r.RfqCost;
            line.CostSource = QuotationCostSource.Rfq;
            line.CostSourceRef = $"{r.RfqNo} · {r.VendorName}";
            applied++;
        }
        if (applied > 0)
        {
            _db.Set<AuditLog>().Add(new AuditLog
            {
                UserId = _current.UserId, Module = "Quotations", Action = "RfqCostSync", EntityType = "Quotation",
                EntityId = q.Id.ToString(), WhenUtc = DateTime.UtcNow,
                AfterJson = JsonSerializer.Serialize(new { linesUpdated = applied, source = "manual apply-rfq-costs" }),
            });
            await _db.SaveChangesAsync(ct);
        }
        return Ok(new { applied, quotation = Map(await Q().AsNoTracking().FirstAsync(x => x.Id == id, ct)) });
    }
}
