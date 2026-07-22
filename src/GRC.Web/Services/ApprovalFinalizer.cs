using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Services;

/// <summary>Canonical document-type keys used by the approval engine + matrix (ApprovalMatrixRule.DocType).</summary>
public static class DocTypes
{
    public const string Expense = "Expense";
    public const string VendorInvoice = "VendorInvoice";
    public const string Invoice = "Invoice";
    public const string ChangeOrder = "ChangeOrder";
    public const string Quotation = "Quotation";
    public const string PurchaseOrder = "PurchaseOrder";
    public const string EquipmentCost = "EquipmentCost";
    public const string Boq = "Boq";
    public const string VendorPayment = "VendorPayment";
    public const string Payment = "Payment";                   // client money-in receipt (maker-checker)
    public const string MaterialRequest = "MaterialRequest";   // procurement request
    public const string CustodyExpense = "CustodyExpense";     // spend out of a custody assignment (Phase 2)
    public const string RetentionRelease = "RetentionRelease"; // release of client retention (Phase 5)
    public const string AdvancePayment = "AdvancePayment";     // client advance received (Phase 5)
    public const string RfqAward = "RfqAward";                 // V2: the sourcing award itself — approved BEFORE any PO exists

    /// <summary>Doc types the engine can route + finalize.</summary>
    public static readonly string[] Routable =
        { Expense, VendorInvoice, ChangeOrder, Quotation, PurchaseOrder, EquipmentCost, Boq, Invoice, VendorPayment, Payment, MaterialRequest, CustodyExpense, RetentionRelease, AdvancePayment, RfqAward };
}

/// <inheritdoc />
public sealed class ApprovalFinalizer : IApprovalFinalizer
{
    private readonly IAppDbContext _db;
    private readonly INumberGenerator _numbers;
    private readonly IBudgetGuard _guard;
    public ApprovalFinalizer(IAppDbContext db, INumberGenerator numbers, IBudgetGuard guard)
    { _db = db; _numbers = numbers; _guard = guard; }

    public async Task<decimal> AmountOfAsync(string entityType, long id, CancellationToken ct = default) => entityType switch
    {
        DocTypes.Expense => (await _db.Set<Expense>().FirstOrDefaultAsync(x => x.Id == id, ct))?.Amount ?? 0,
        DocTypes.VendorInvoice => (await _db.Set<VendorInvoice>().FirstOrDefaultAsync(x => x.Id == id, ct))?.Total ?? 0,
        DocTypes.Invoice => (await _db.Set<Invoice>().FirstOrDefaultAsync(x => x.Id == id, ct))?.GrandTotal ?? 0,
        DocTypes.ChangeOrder => await ChangeOrderAmountAsync(id, ct),   // max(|contract delta|, |budget delta|) — the amount it actually moves
        DocTypes.Quotation => (await _db.Set<Quotation>().FirstOrDefaultAsync(x => x.Id == id, ct))?.GrandTotal ?? 0,
        DocTypes.PurchaseOrder => (await _db.Set<PurchaseOrder>().FirstOrDefaultAsync(x => x.Id == id, ct))?.Total ?? 0,
        DocTypes.EquipmentCost => (await _db.Set<EquipmentCost>().FirstOrDefaultAsync(x => x.Id == id, ct))?.Amount ?? 0,
        DocTypes.Boq => (await _db.Set<Boq>().FirstOrDefaultAsync(x => x.Id == id, ct))?.Total ?? 0,
        DocTypes.VendorPayment => (await _db.Set<VendorPayment>().FirstOrDefaultAsync(x => x.Id == id, ct))?.Amount ?? 0,
        DocTypes.Payment => (await _db.Set<Payment>().FirstOrDefaultAsync(x => x.Id == id, ct))?.Amount ?? 0,
        DocTypes.MaterialRequest => 0, // non-financial; bands can still route by 0-amount rule
        DocTypes.CustodyExpense => (await _db.Set<CustodyExpense>().FirstOrDefaultAsync(x => x.Id == id, ct))?.Amount ?? 0,
        DocTypes.RetentionRelease => (await _db.Set<RetentionRelease>().FirstOrDefaultAsync(x => x.Id == id, ct))?.Amount ?? 0,
        DocTypes.AdvancePayment => (await _db.Set<AdvancePayment>().FirstOrDefaultAsync(x => x.Id == id, ct))?.Amount ?? 0,
        DocTypes.RfqAward => await AwardTotalAsync(id, ct),   // the recommended bid's landed total drives the band
        _ => 0,
    };

    // The money value of an RFQ award = the CURRENT recommendation's winning landed total.
    private async Task<decimal> AwardTotalAsync(long rfqId, CancellationToken ct)
    {
        var rec = await _db.Set<RfqRecommendation>().AsNoTracking().Include(x => x.VendorQuotation)
            .Where(x => x.RfqId == rfqId && !x.IsSuperseded).OrderByDescending(x => x.Id).FirstOrDefaultAsync(ct);
        var vq = rec?.VendorQuotation;
        return vq is null ? 0 : (vq.GrandTotal > 0 ? vq.GrandTotal : vq.Total);
    }

    // A change order routes/bands on the LARGER of its client-contract delta and its internal-budget delta,
    // so a large Internal CO (BudgetDelta big, ContractValueDelta 0) can't slip through the lowest band.
    private async Task<decimal> ChangeOrderAmountAsync(long id, CancellationToken ct)
    {
        var c = await _db.Set<ChangeOrder>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        return c is null ? 0 : Math.Max(Math.Abs(c.ContractValueDelta), Math.Abs(c.BudgetDelta));
    }

    /// <summary>The document's creator — SoD key alignment (Phase 4): the engine blocks the CREATOR as well as
    /// the submitter from deciding a document, closing the proxy-submission self-approval gap.</summary>
    public async Task<long?> CreatedByOfAsync(string entityType, long id, CancellationToken ct = default) => entityType switch
    {
        DocTypes.Expense => (await _db.Set<Expense>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct))?.CreatedById,
        DocTypes.VendorInvoice => (await _db.Set<VendorInvoice>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct))?.CreatedById,
        DocTypes.Invoice => (await _db.Set<Invoice>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct))?.CreatedById,
        DocTypes.ChangeOrder => (await _db.Set<ChangeOrder>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct))?.CreatedById,
        DocTypes.Quotation => (await _db.Set<Quotation>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct))?.CreatedById,
        DocTypes.PurchaseOrder => (await _db.Set<PurchaseOrder>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct))?.CreatedById,
        DocTypes.EquipmentCost => (await _db.Set<EquipmentCost>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct))?.CreatedById,
        DocTypes.Boq => (await _db.Set<Boq>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct))?.CreatedById,
        DocTypes.VendorPayment => (await _db.Set<VendorPayment>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct))?.CreatedById,
        DocTypes.Payment => (await _db.Set<Payment>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct))?.CreatedById,
        DocTypes.MaterialRequest => (await _db.Set<MaterialRequest>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct))?.CreatedById,
        DocTypes.CustodyExpense => (await _db.Set<CustodyExpense>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct))?.CreatedById,
        DocTypes.RetentionRelease => (await _db.Set<RetentionRelease>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct))?.CreatedById,
        DocTypes.AdvancePayment => (await _db.Set<AdvancePayment>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct))?.CreatedById,
        DocTypes.RfqAward => (await _db.Set<Rfq>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct))?.CreatedById,
        _ => null,
    };

    /// <summary>Approve-time financial gate (see interface). Mirrors the checks in the document controllers so
    /// approving from the Approval Center inbox enforces the same limits. Read-only — never mutates.</summary>
    public async Task<string?> PreApproveErrorAsync(string entityType, long id, bool isSuperAdmin, CancellationToken ct = default)
    {
        switch (entityType)
        {
            case DocTypes.PurchaseOrder:
            {
                if (isSuperAdmin) return null;                                   // super-admin override, like the PO screen
                // Cost-Center commitment gate. (The old finer cost-code×cost-TYPE check was removed 2026-07-08:
                // industry systems control at a summary level — the type mismatch produced phantom blocks.)
                var po = await _db.Set<PurchaseOrder>().Include(x => x.Lines).AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
                if (po is null) return null;
                return await _guard.CheckAsync(po.ProjectId, po.Lines.Select(l => (l.CostCodeId, l.Amount)).ToList(),
                    BudgetStage.Commitment, false, excludePurchaseOrderId: po.Id, ct: ct);
            }
            case DocTypes.Expense:
            {
                var e = await _db.Set<Expense>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
                return e is null ? null : await _guard.CheckAsync(e.ProjectId, new[] { (e.CostCodeId, e.Amount) }, BudgetStage.Actual, isSuperAdmin, ct: ct);
            }
            case DocTypes.VendorInvoice:
            {
                // PO-backed lines were already gated at commitment (and are capped to the PO by the match);
                // only OFF-PO extra lines add new, un-gated cost — those must pass the Cost Center gate.
                var v = await _db.Set<VendorInvoice>().Include(x => x.Lines).AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
                if (v is null) return null;
                var offPo = v.Lines.Where(l => l.PoLineId == null).Select(l => (l.CostCodeId, l.Amount)).ToList();
                return offPo.Count == 0 ? null : await _guard.CheckAsync(v.ProjectId, offPo, BudgetStage.Actual, isSuperAdmin, ct: ct);
            }
            case DocTypes.EquipmentCost:
            {
                var e = await _db.Set<EquipmentCost>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
                return e is null ? null : await _guard.CheckAsync(e.ProjectId, new[] { (e.CostCodeId, e.Amount) }, BudgetStage.Actual, isSuperAdmin, ct: ct);
            }
            case DocTypes.CustodyExpense:
            {
                // Two gates: the Cost-Center budget (super-admin may override) AND the custody's physical
                // balance (NOBODY overrides — you cannot spend money the custody doesn't hold).
                var e = await _db.Set<CustodyExpense>().Include(x => x.CustodyAssignment).Include(x => x.Lines).AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
                if (e is null) return null;
                var a = e.CustodyAssignment!;
                if (a.Status != CustodyAssignmentStatus.Active) return $"Custody {a.AssignmentNo} is {a.Status} — its expenses can no longer be approved.";
                if (e.Amount > a.AvailableAmount) return $"Custody {a.AssignmentNo} only has {a.AvailableAmount:0.###} KD available — this expense needs {e.Amount:0.###} KD.";
                if (e.Lines.Count > 0)
                {
                    // Split expense: budget-gate each project's slice of the lines separately.
                    foreach (var g in e.Lines.GroupBy(l => l.ProjectId))
                        if (await _guard.CheckAsync(g.Key, g.Select(l => (l.CostCodeId, l.Amount)).ToList(), BudgetStage.Actual, isSuperAdmin, ct: ct) is { } lineErr)
                            return lineErr;
                    return null;
                }
                return await _guard.CheckAsync(e.ProjectId, new[] { (e.CostCodeId, e.Amount) }, BudgetStage.Actual, isSuperAdmin, ct: ct);
            }
            case DocTypes.Payment:
                return await ClientPaymentCapErrorAsync(id, ct);
            case DocTypes.VendorPayment:
                return await VendorPaymentCapErrorAsync(id, ct);
            case DocTypes.RfqAward:
            {
                // Budget validation BEFORE approval (V2 requirement): a project (Mode B) award must fit the cost
                // centre's allocation — Block mode refuses the approval. Tender (Mode A) awards have no budget yet
                // (the budget is BORN from the quotation on win), so nothing to gate.
                var r = await _db.Set<Rfq>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
                if (r?.ProjectId is not long projId) return null;
                var rec = await _db.Set<RfqRecommendation>().AsNoTracking()
                    .Where(x => x.RfqId == id && !x.IsSuperseded).OrderByDescending(x => x.Id).FirstOrDefaultAsync(ct);
                if (rec is null) return null;
                var vq = await _db.Set<VendorQuotation>().AsNoTracking().Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == rec.VendorQuotationId, ct);
                if (vq is null) return null;
                // Gate per COST CODE (matching the per-line commitment the generated PO will post), not the whole
                // landed total against one code — so every code's budget is actually checked before approval.
                var winRfqLineIds = vq.Lines.Where(l => l.RfqLineId != null).Select(l => l.RfqLineId!.Value).Distinct().ToList();
                var codeByRfqLine = winRfqLineIds.Count == 0 ? new() : await _db.Set<RfqLine>().AsNoTracking()
                    .Where(l => winRfqLineIds.Contains(l.Id) && l.CostCodeId != null)
                    .ToDictionaryAsync(l => l.Id, l => l.CostCodeId!.Value, ct);
                var perCode = new Dictionary<long, decimal>();
                foreach (var l in vq.Lines)
                {
                    var code = (l.RfqLineId is { } rlid && codeByRfqLine.TryGetValue(rlid, out var cc)) ? cc : rec.CostCodeId;
                    if (code is { } c) perCode[c] = perCode.GetValueOrDefault(c) + l.Amount;
                }
                return perCode.Count == 0 ? null : await _guard.CheckAsync(projId, perCode.Select(kv => (kv.Key, kv.Value)).ToArray(), BudgetStage.Commitment, isSuperAdmin, ct: ct);
            }
            case DocTypes.RetentionRelease:
            {
                // Approve-time cap: never release more than is actually held RIGHT NOW
                // (Σ retention withheld on approved invoices − Σ other APPROVED releases).
                var r = await _db.Set<RetentionRelease>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
                if (r is null) return null;
                var withheld = await _db.Set<Invoice>().Where(x => x.ProjectId == r.ProjectId && x.Status == DocumentStatus.Approved).SumAsync(x => (decimal?)x.RetentionAmount, ct) ?? 0;
                var released = await _db.Set<RetentionRelease>().Where(x => x.ProjectId == r.ProjectId && x.Id != id && x.Status == DocumentStatus.Approved).SumAsync(x => (decimal?)x.Amount, ct) ?? 0;
                var held = withheld - released;
                return r.Amount > held + 0.001m
                    ? $"This release exceeds the retention held on the project — only {(held < 0 ? 0 : held):0.###} KD is held." : null;
            }
            default:
                return null;
        }
    }

    private async Task<string?> ClientPaymentCapErrorAsync(long id, CancellationToken ct)
    {
        var pay = await _db.Set<Payment>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (pay is null) return null;
        var inv = await _db.Set<Invoice>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == pay.InvoiceId, ct);
        if (inv is null) return null;
        var priorApproved = await _db.Set<Payment>().Where(x => x.InvoiceId == pay.InvoiceId && x.Status == DocumentStatus.Approved && x.Id != id).SumAsync(x => (decimal?)x.Amount, ct) ?? 0;
        var remaining = inv.NetPayable - priorApproved;
        return pay.Amount > remaining + 0.001m
            ? $"This receipt exceeds the invoice balance — only {(remaining < 0 ? 0 : remaining):0.###} KD is outstanding." : null;
    }

    private async Task<string?> VendorPaymentCapErrorAsync(long id, CancellationToken ct)
    {
        var pay = await _db.Set<VendorPayment>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (pay is null) return null;
        var inv = await _db.Set<VendorInvoice>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == pay.VendorInvoiceId, ct);
        if (inv is null) return null;
        var priorApproved = await _db.Set<VendorPayment>().Where(x => x.VendorInvoiceId == pay.VendorInvoiceId && x.Status == DocumentStatus.Approved && x.Id != id).SumAsync(x => (decimal?)x.Amount, ct) ?? 0;
        var remaining = inv.Total - priorApproved;
        return pay.Amount > remaining + 0.001m
            ? $"This payment exceeds the invoice balance — only {(remaining < 0 ? 0 : remaining):0.###} KD remaining." : null;
    }

    public async Task SetStatusAsync(string entityType, long id, DocumentStatus status, CancellationToken ct = default)
    {
        switch (entityType)
        {
            case DocTypes.Expense: await SetAsync<Expense>(id, e => e.Status = status, ct); break;
            case DocTypes.VendorInvoice: await SetAsync<VendorInvoice>(id, e => e.Status = status, ct); break;
            case DocTypes.Invoice: await SetAsync<Invoice>(id, e => e.Status = status, ct); break;
            case DocTypes.ChangeOrder: await SetAsync<ChangeOrder>(id, e => e.Status = status, ct); break;
            case DocTypes.Quotation: await SetAsync<Quotation>(id, e => e.Status = status, ct); break;
            case DocTypes.PurchaseOrder: await SetAsync<PurchaseOrder>(id, e => e.Status = status, ct); break;
            case DocTypes.EquipmentCost: await SetAsync<EquipmentCost>(id, e => e.Status = status, ct); break;
            case DocTypes.Boq: await SetAsync<Boq>(id, e => e.Status = status, ct); break;
            case DocTypes.VendorPayment: await SetAsync<VendorPayment>(id, e => e.Status = status, ct); break;
            case DocTypes.Payment: await SetAsync<Payment>(id, e => e.Status = status, ct); break;
            case DocTypes.MaterialRequest: await SetAsync<MaterialRequest>(id, e => e.Status = status, ct); break;
            case DocTypes.CustodyExpense: await SetAsync<CustodyExpense>(id, e => e.Status = status, ct); break;
            case DocTypes.RetentionRelease: await SetAsync<RetentionRelease>(id, e => e.Status = status, ct); break;
            case DocTypes.AdvancePayment: await SetAsync<AdvancePayment>(id, e => e.Status = status, ct); break;
            // A rejected/returned AWARD does not kill the RFQ — sourcing goes back to evaluation so a different
            // vendor can be recommended (or the same one re-justified). Only Approved is terminal for the award.
            case DocTypes.RfqAward: await SetAsync<Rfq>(id, e => e.Status = status == DocumentStatus.Approved ? DocumentStatus.Approved : DocumentStatus.Submitted, ct); break;
            default: throw new InvalidOperationException($"Unknown document type '{entityType}'");
        }
    }

    private async Task SetAsync<T>(long id, Action<T> mutate, CancellationToken ct) where T : class
    {
        var e = await _db.Set<T>().FirstOrDefaultAsync(x => EF.Property<long>(x, "Id") == id, ct);
        if (e is null) return;
        mutate(e);
        await _db.SaveChangesAsync(ct);
    }

    public async Task FinalizeAsync(string entityType, long id, CancellationToken ct = default)
    {
        switch (entityType)
        {
            case DocTypes.Expense: await FinalizeExpense(id, ct); break;
            case DocTypes.VendorInvoice: await FinalizeVendorInvoice(id, ct); break;
            case DocTypes.ChangeOrder: await FinalizeChangeOrder(id, ct); break;
            case DocTypes.Quotation: await FinalizeQuotation(id, ct); break;
            case DocTypes.PurchaseOrder: await FinalizePurchaseOrder(id, ct); break;
            case DocTypes.EquipmentCost: await FinalizeEquipmentCost(id, ct); break;
            case DocTypes.Boq: await SetStatusAsync(DocTypes.Boq, id, DocumentStatus.Approved, ct); break;
            case DocTypes.Invoice: await FinalizeInvoice(id, ct); break;
            case DocTypes.VendorPayment: await SetStatusAsync(DocTypes.VendorPayment, id, DocumentStatus.Approved, ct); break;
            case DocTypes.Payment: await SetStatusAsync(DocTypes.Payment, id, DocumentStatus.Approved, ct); break;
            case DocTypes.MaterialRequest: await SetStatusAsync(DocTypes.MaterialRequest, id, DocumentStatus.Approved, ct); break;
            case DocTypes.CustodyExpense: await FinalizeCustodyExpense(id, ct); break;
            case DocTypes.RetentionRelease: await SetStatusAsync(DocTypes.RetentionRelease, id, DocumentStatus.Approved, ct); break;
            case DocTypes.AdvancePayment: await SetStatusAsync(DocTypes.AdvancePayment, id, DocumentStatus.Approved, ct); break;
            case DocTypes.RfqAward: await FinalizeRfqAward(id, ct); break;
            default: throw new InvalidOperationException($"Document type '{entityType}' cannot be finalized by the engine");
        }
    }

    // ── Expense → Actual CostEntry ──
    private async Task FinalizeExpense(long id, CancellationToken ct)
    {
        var e = await _db.Set<Expense>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null || e.Status == DocumentStatus.Approved) return; // idempotent
        e.Status = DocumentStatus.Approved;
        if (!await _db.Set<CostEntry>().AnyAsync(x => x.Source == CostEntrySource.Expense && x.SourceId == e.Id && !x.IsReversal, ct))
            _db.Set<CostEntry>().Add(new CostEntry { ProjectId = e.ProjectId, CostCodeId = e.CostCodeId, CostType = e.CostType, EntryDate = e.ExpenseDate, Amount = e.Amount, Source = CostEntrySource.Expense, SourceId = e.Id, Description = "Expense " + e.ExpenseNo });
        await _db.SaveChangesAsync(ct);
    }

    // ── Custody expense → ATOMIC custody debit + Actual CostEntry per line (Source=CustodyExpense) + ledger row ──
    private async Task FinalizeCustodyExpense(long id, CancellationToken ct)
    {
        var e = await _db.Set<CustodyExpense>().Include(x => x.CustodyAssignment).Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null || e.Status == DocumentStatus.Approved) return; // idempotent
        var a = e.CustodyAssignment!;

        // ATOMIC: the conditional debit (ExecuteUpdate auto-commits on its own) and the status flip + CostEntry +
        // ledger post (SaveChanges) run in ONE transaction — so a mid-way failure can't leave the custody debited
        // with no approved expense (which a retry would then double-debit, since idempotency keys on Status=Approved).
        await using var tx = await _db.Database.BeginTransactionAsync(ct);
        // ONE conditional UPDATE = check + debit in a single statement — the no-overspend race fix from the
        // custody redesign spec. If someone else consumed the balance since the pre-check, 0 rows → refuse.
        var debited = await _db.Set<CustodyAssignment>()
            .Where(x => x.Id == a.Id && x.Status == CustodyAssignmentStatus.Active
                     && x.AssignedAmount - x.SubAssignedAmount - x.SpentAmount - x.ReturnedAmount >= e.Amount)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.SpentAmount, x => x.SpentAmount + e.Amount), ct);
        if (debited == 0)
            throw new InvalidOperationException($"Custody {a.AssignmentNo} no longer has {e.Amount:0.###} KD available — the expense cannot be approved.");

        e.Status = DocumentStatus.Approved;
        if (!await _db.Set<CostEntry>().AnyAsync(x => x.Source == CostEntrySource.CustodyExpense && x.SourceId == e.Id && !x.IsReversal, ct))
        {
            if (e.Lines.Count > 0)
                foreach (var l in e.Lines) // split expense: each line's actual lands on ITS project + cost code
                    _db.Set<CostEntry>().Add(new CostEntry { ProjectId = l.ProjectId, CostCodeId = l.CostCodeId, CostType = l.CostType, EntryDate = e.ExpenseDate, Amount = l.Amount, Source = CostEntrySource.CustodyExpense, SourceId = e.Id, SourceLineId = l.Id, Description = "Custody expense " + e.ExpenseNo + (string.IsNullOrWhiteSpace(l.Description) ? "" : " — " + l.Description) });
            else
                _db.Set<CostEntry>().Add(new CostEntry { ProjectId = e.ProjectId, CostCodeId = e.CostCodeId, CostType = e.CostType, EntryDate = e.ExpenseDate, Amount = e.Amount, Source = CostEntrySource.CustodyExpense, SourceId = e.Id, Description = "Custody expense " + e.ExpenseNo });
        }
        _db.Set<CustodyEntry>().Add(new CustodyEntry { CustodyAssignmentId = a.Id, Type = CustodyEntryType.Expense, Amount = e.Amount, RefId = e.Id, ActorId = e.CreatedById, WhenUtc = DateTime.UtcNow, Note = e.Description });
        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        // Fully spent → flip to Exhausted (a top-up flips it back).
        await _db.Set<CustodyAssignment>()
            .Where(x => x.Id == a.Id && x.Status == CustodyAssignmentStatus.Active
                     && x.AssignedAmount - x.SubAssignedAmount - x.SpentAmount - x.ReturnedAmount == 0)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, CustodyAssignmentStatus.Exhausted), ct);

        // Tell the FUNDER their money moved (the submitter already gets the generic "approved" notice from the
        // interceptor). Best-effort after the money committed — a notify hiccup must never undo an approval.
        if (a.AssignerId > 0 && a.AssignerId != e.CreatedById)
        {
            var remaining = a.AssignedAmount - a.SubAssignedAmount - (a.SpentAmount + e.Amount) - a.ReturnedAmount;
            _db.Set<Notification>().Add(new Notification
            {
                UserId = a.AssignerId, Title = "Custody spend approved",
                Body = $"{e.ExpenseNo}: {e.Amount:0.###} KD was spent from custody {a.AssignmentNo} you funded{(string.IsNullOrWhiteSpace(e.Description) ? "" : $" — {e.Description}")}. About {Math.Max(0, remaining):0.###} KD remains with the holder.",
                Link = $"#custody/{a.Id}", Type = NotificationType.Info, EmailEligible = true, CreatedAtUtc = DateTime.UtcNow,
            });
            await _db.SaveChangesAsync(ct);
        }
    }

    // ── Vendor invoice → Actual CostEntry per line, with commitment relief (PoLineId) ──
    private async Task FinalizeVendorInvoice(long id, CancellationToken ct)
    {
        var v = await _db.Set<VendorInvoice>().Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (v is null || v.Status == DocumentStatus.Approved) return; // idempotent: don't re-post cost entries on re-finalize
        v.Status = DocumentStatus.Approved;
        if (!await _db.Set<CostEntry>().AnyAsync(x => x.Source == CostEntrySource.VendorInvoice && x.SourceId == v.Id && !x.IsReversal, ct))
            foreach (var l in v.Lines)
                _db.Set<CostEntry>().Add(new CostEntry { ProjectId = v.ProjectId, CostCodeId = l.CostCodeId, CostType = l.CostType, EntryDate = v.InvoiceDate, Amount = l.Amount, Source = CostEntrySource.VendorInvoice, SourceId = v.Id, SourceLineId = l.Id, VendorId = v.VendorId, PurchaseOrderId = v.PurchaseOrderId, PoLineId = l.PoLineId, Description = "Vendor invoice " + v.VendorInvNo });
        await _db.SaveChangesAsync(ct);
    }

    // ── Purchase order → Approved (committed). If it was raised by awarding an RFQ, finalize the award too:
    //    the RFQ flips to Awarded (Approved), its winning vendor quotation to Approved, and the awarded prices
    //    SYNC INTO THE SALES QUOTATION'S COSTING (RFQ↔Quotation cost mapping): for every winning bid line that
    //    traces to a BOQ line, the project's source-quotation line for that BOQ item gets UnitCost = awarded
    //    price, CostSource = Rfq + a document reference. Client Rate/totals are never touched; change audited. ──
    private async Task FinalizePurchaseOrder(long id, CancellationToken ct)
    {
        var po = await _db.Set<PurchaseOrder>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (po is null || po.Status == DocumentStatus.Approved) return; // idempotent
        po.Status = DocumentStatus.Approved;
        if (po.VendorQuotationId is { } vqId)
        {
            var vq = await _db.Set<VendorQuotation>().Include(x => x.Lines).Include(x => x.Vendor).FirstOrDefaultAsync(x => x.Id == vqId, ct);
            if (vq is not null)
            {
                vq.Status = DocumentStatus.Approved;                       // the winning quote
                var rfq = await _db.Set<Rfq>().FirstOrDefaultAsync(x => x.Id == vq.RfqId, ct);
                if (rfq is not null && rfq.Status != DocumentStatus.Approved) rfq.Status = DocumentStatus.Approved; // awarded

                // Awarded price → sales quotation costing (only lines that trace back to a BOQ item).
                var srcQuotationId = await _db.Set<Project>().AsNoTracking()
                    .Where(p => p.Id == po.ProjectId).Select(p => p.SourceQuotationId).FirstOrDefaultAsync(ct);
                if (srcQuotationId is { } qid && rfq is not null)
                {
                    var winLineIds = vq.Lines.Where(l => l.RfqLineId != null).Select(l => l.RfqLineId!.Value).ToList();
                    var boqByRfqLine = await _db.Set<RfqLine>().AsNoTracking()
                        .Where(l => winLineIds.Contains(l.Id) && l.BoqLineId != null)
                        .ToDictionaryAsync(l => l.Id, l => l.BoqLineId!.Value, ct);
                    if (boqByRfqLine.Count > 0)
                    {
                        var boqLineIds = boqByRfqLine.Values.Distinct().ToList();
                        var qLines = await _db.Set<QuotationLine>()
                            .Where(l => l.QuotationId == qid && l.BoqLineId != null && boqLineIds.Contains(l.BoqLineId.Value)).ToListAsync(ct);
                        int synced = 0;
                        foreach (var wl in vq.Lines.Where(l => l.RfqLineId != null && boqByRfqLine.ContainsKey(l.RfqLineId!.Value)))
                        {
                            var boqLineId = boqByRfqLine[wl.RfqLineId!.Value];
                            foreach (var ql in qLines.Where(x => x.BoqLineId == boqLineId))
                            {
                                if (ql.UnitCost == wl.UnitPrice && ql.CostSource == QuotationCostSource.Rfq) continue;
                                ql.UnitCost = wl.UnitPrice;
                                ql.CostSource = QuotationCostSource.Rfq;
                                ql.CostSourceRef = $"{rfq.RfqNo} · {vq.Vendor?.Name} · {po.PoNo}";
                                synced++;
                            }
                        }
                        if (synced > 0)
                            _db.Set<AuditLog>().Add(new AuditLog
                            {
                                Module = "Quotations", Action = "RfqCostSync", EntityType = "Quotation", EntityId = qid.ToString(),
                                WhenUtc = DateTime.UtcNow,
                                AfterJson = System.Text.Json.JsonSerializer.Serialize(new { linesUpdated = synced, source = $"award finalize {po.PoNo}", rfq = rfq.RfqNo }),
                            });
                    }
                }
            }
        }
        await _db.SaveChangesAsync(ct);
    }

    // ── RFQ award (V2) — the finalizer runs ONLY after the award approval completes on the matrix. ──
    //    Mode B (project): the PURCHASE ORDER IS GENERATED HERE — approval strictly precedes the PO
    //    (budget already gated at approve-time). Mode A (tender, no project): no PO — the win is priced
    //    into the client quotation instead. Both modes: RFQ → Awarded, winning quote → Approved, and the
    //    awarded prices sync into the target quotation's costing (CostSource = Rfq, audited, idempotent).
    private async Task FinalizeRfqAward(long rfqId, CancellationToken ct)
    {
        var rfq = await _db.Set<Rfq>().FirstOrDefaultAsync(x => x.Id == rfqId, ct);
        if (rfq is null || rfq.Status == DocumentStatus.Approved) return; // idempotent
        var rec = await _db.Set<RfqRecommendation>()
            .Where(x => x.RfqId == rfqId && !x.IsSuperseded).OrderByDescending(x => x.Id).FirstOrDefaultAsync(ct);
        if (rec is null) return;
        var vq = await _db.Set<VendorQuotation>().Include(x => x.Lines).Include(x => x.Vendor)
            .FirstOrDefaultAsync(x => x.Id == rec.VendorQuotationId, ct);
        if (vq is null) return;

        rfq.Status = DocumentStatus.Approved;                 // awarded
        rfq.AwardedAtUtc = DateTime.UtcNow;
        vq.Status = DocumentStatus.Approved;                  // the winning quote

        string refDoc = rfq.RfqNo;
        if (rfq.ProjectId is long projId)
        {
            // Mode B: generate the PO NOW — as the approved commitment (the award approval was the money approval).
            var landed = vq.GrandTotal > 0 ? vq.GrandTotal : vq.Total;
            var po = new PurchaseOrder
            {
                PoNo = await _numbers.NextAsync("PO", null, ct), ProjectId = projId, VendorId = vq.VendorId,
                VendorQuotationId = vq.Id, MaterialRequestId = rfq.MaterialRequestId,
                CommitmentType = CommitmentType.PurchaseOrder, Status = DocumentStatus.Approved,
            };
            // Each generated PO line keeps ITS OWN cost code from the RFQ scope line (mandatory at issue in Mode B),
            // so a multi-cost-code award commits against the right spine per line — not collapsed onto one code.
            // The recommendation's cost code is only the fallback for lines with no RFQ-line cost code.
            var winRfqLineIds = vq.Lines.Where(l => l.RfqLineId != null).Select(l => l.RfqLineId!.Value).Distinct().ToList();
            var codeByRfqLine = winRfqLineIds.Count == 0 ? new() : await _db.Set<RfqLine>().AsNoTracking()
                .Where(l => winRfqLineIds.Contains(l.Id) && l.CostCodeId != null)
                .ToDictionaryAsync(l => l.Id, l => l.CostCodeId!.Value, ct);
            foreach (var l in vq.Lines)
            {
                var lineCode = (l.RfqLineId is { } rlid && codeByRfqLine.TryGetValue(rlid, out var cc)) ? cc : rec.CostCodeId;
                if (lineCode is not { } code || code == 0)
                    throw new InvalidOperationException("Award cannot generate a purchase order: a line has no cost code (RFQ line or recommendation). Re-issue the RFQ with cost codes on every line.");
                po.Lines.Add(new PoLine { Description = l.Description, Quantity = l.Quantity, Unit = l.Unit, UnitPrice = l.UnitPrice, Amount = l.Amount,
                    CostCodeId = code, CostType = rec.CostType });
            }
            var goods = po.Lines.Sum(l => l.Amount);
            po.SubTotal = goods; po.Vat = Math.Round(landed - goods, 3); po.Total = landed;
            _db.Set<PurchaseOrder>().Add(po);
            await _db.SaveChangesAsync(ct);
            rec.PurchaseOrderId = po.Id;
            refDoc = $"{rfq.RfqNo} · {po.PoNo}";
        }

        // Awarded prices → quotation costing. Target: Mode B = the project's source quotation;
        // Mode A = the source BOQ's most recent live quotation (prefer one still editable).
        long? targetQuotationId = null;
        if (rfq.ProjectId is long pid)
            targetQuotationId = await _db.Set<Project>().AsNoTracking().Where(p => p.Id == pid).Select(p => p.SourceQuotationId).FirstOrDefaultAsync(ct);
        else if (rfq.BoqId is long boqId)
            targetQuotationId = await _db.Set<Quotation>().AsNoTracking()
                .Where(q => q.BoqId == boqId)
                .OrderBy(q => q.Status == DocumentStatus.Draft || q.Status == DocumentStatus.Returned ? 0 : 1).ThenByDescending(q => q.Id)
                .Select(q => (long?)q.Id).FirstOrDefaultAsync(ct);
        if (targetQuotationId is long qid)
        {
            var winLineIds = vq.Lines.Where(l => l.RfqLineId != null).Select(l => l.RfqLineId!.Value).ToList();
            var boqByRfqLine = await _db.Set<RfqLine>().AsNoTracking()
                .Where(l => winLineIds.Contains(l.Id) && l.BoqLineId != null)
                .ToDictionaryAsync(l => l.Id, l => l.BoqLineId!.Value, ct);
            if (boqByRfqLine.Count > 0)
            {
                var boqLineIds = boqByRfqLine.Values.Distinct().ToList();
                var qLines = await _db.Set<QuotationLine>()
                    .Where(l => l.QuotationId == qid && l.BoqLineId != null && boqLineIds.Contains(l.BoqLineId.Value)).ToListAsync(ct);
                int synced = 0;
                foreach (var wl in vq.Lines.Where(l => l.RfqLineId != null && boqByRfqLine.ContainsKey(l.RfqLineId!.Value)))
                    foreach (var ql in qLines.Where(x => x.BoqLineId == boqByRfqLine[wl.RfqLineId!.Value]))
                    {
                        if (ql.UnitCost == wl.UnitPrice && ql.CostSource == QuotationCostSource.Rfq) continue;
                        ql.UnitCost = wl.UnitPrice; ql.CostSource = QuotationCostSource.Rfq;
                        ql.CostSourceRef = $"{refDoc} · {vq.Vendor?.Name}";
                        synced++;
                    }
                if (synced > 0)
                    _db.Set<AuditLog>().Add(new AuditLog
                    {
                        Module = "Quotations", Action = "RfqCostSync", EntityType = "Quotation", EntityId = qid.ToString(),
                        WhenUtc = DateTime.UtcNow,
                        AfterJson = System.Text.Json.JsonSerializer.Serialize(new { linesUpdated = synced, source = $"award finalize {refDoc}" }),
                    });
            }
        }
        await _db.SaveChangesAsync(ct);
    }

    // ── Equipment cost → Actual Equipment CostEntry ──
    private async Task FinalizeEquipmentCost(long id, CancellationToken ct)
    {
        var e = await _db.Set<EquipmentCost>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null || e.Status == DocumentStatus.Approved) return; // idempotent
        e.Status = DocumentStatus.Approved;
        if (!await _db.Set<CostEntry>().AnyAsync(c => c.Source == CostEntrySource.Equipment && c.SourceId == e.Id, ct))
            _db.Set<CostEntry>().Add(new CostEntry { ProjectId = e.ProjectId, CostCodeId = e.CostCodeId, CostType = CostType.Equipment, EntryDate = e.PeriodTo, Amount = e.Amount, Source = CostEntrySource.Equipment, SourceId = e.Id, Description = "Equipment cost" });
        await _db.SaveChangesAsync(ct);
    }

    // ── Client invoice → mark Approved (billed) + draw down the client advance (capped at its outstanding balance) ──
    private async Task FinalizeInvoice(long id, CancellationToken ct)
    {
        var inv = await _db.Set<Invoice>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (inv is null) return;
        var alreadyApproved = inv.Status == DocumentStatus.Approved; // idempotency: re-finalize must not double-draw
        inv.Status = DocumentStatus.Approved;
        if (!alreadyApproved && inv.AdvanceRecoveredThisPeriod > 0)
        {
            // Draw down the client advance FIFO across the project's APPROVED advances (oldest first) —
            // a draft/submitted advance isn't received money yet, so it can't be recovered against.
            var remaining = inv.AdvanceRecoveredThisPeriod;
            var advances = await _db.Set<AdvancePayment>().Where(a => a.ProjectId == inv.ProjectId && a.Status == DocumentStatus.Approved).OrderBy(a => a.Id).ToListAsync(ct);
            foreach (var adv in advances)
            {
                if (remaining <= 0) break;
                var take = Math.Min(remaining, Math.Max(0, adv.Amount - adv.RecoveredToDate));
                adv.RecoveredToDate += take;
                remaining -= take;
            }
        }
        await _db.SaveChangesAsync(ct);
    }

    // ── Change order → contract + budget deltas ──
    private async Task FinalizeChangeOrder(long id, CancellationToken ct)
    {
        var c = await _db.Set<ChangeOrder>().Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null || c.Status == DocumentStatus.Approved) return; // idempotent: never apply the contract/budget deltas twice
        var project = await _db.Set<Project>().FirstOrDefaultAsync(p => p.Id == c.ProjectId, ct);
        if (project is null) return;
        if (c.Type == ChangeOrderType.Client)
        {
            var baseVal = project.RevisedContractValue == 0 ? project.ContractValue : project.RevisedContractValue;
            project.RevisedContractValue = baseVal + c.ContractValueDelta;
        }
        var budget = await _db.Set<Budget>().Include(b => b.Lines).Where(b => b.ProjectId == c.ProjectId && b.IsActive).OrderByDescending(b => b.Revision).FirstOrDefaultAsync(ct);
        // If the project has no active budget yet, CREATE one so the change order's budget delta is never lost
        // (previously it was silently dropped while the CO was still marked Approved — an unrecoverable divergence).
        if (budget is null && c.Lines.Count > 0)
        {
            budget = new Budget { BudgetNo = await _numbers.NextAsync("BUDGET", null, ct), ProjectId = c.ProjectId, Revision = 1, IsActive = true, Status = DocumentStatus.Draft };
            _db.Set<Budget>().Add(budget);
        }
        if (budget != null)
        {
            foreach (var line in c.Lines)
            {
                var bl = budget.Lines.FirstOrDefault(x => x.CostCodeId == line.CostCodeId && x.CostType == line.CostType);
                if (bl != null) bl.RevisedAmount = (bl.RevisedAmount) + line.Amount;
                else budget.Lines.Add(new BudgetLine { CostCodeId = line.CostCodeId, CostType = line.CostType, Description = line.Description, BudgetedAmount = 0, RevisedAmount = line.Amount });
            }
            budget.TotalBudget = budget.Lines.Sum(l => l.RevisedAmount);
        }
        c.Status = DocumentStatus.Approved;
        c.ApprovedDate = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
    }

    // ── Quotation → create the Project, seed the team, mark the inquiry Won ──
    private async Task FinalizeQuotation(long id, CancellationToken ct)
    {
        var q = await _db.Set<Quotation>().Include(x => x.Boq).ThenInclude(b => b!.Inquiry).Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (q is null) return;
        q.Status = DocumentStatus.Approved;
        if (await _db.Set<Project>().AnyAsync(p => p.SourceQuotationId == id, ct)) { await _db.SaveChangesAsync(ct); return; }

        var inquiry = q.Boq?.Inquiry;
        var company = await _db.Set<CompanyProfile>().OrderBy(x => x.Id).FirstOrDefaultAsync(ct);
        var project = new Project
        {
            ProjectNo = await _numbers.NextAsync("PROJECT", null, ct),
            ClientId = q.ClientId, SourceQuotationId = q.Id,
            Name = inquiry?.ProjectName ?? $"Project for {q.QuotationNo}",
            Location = inquiry?.Location, SiteAddress = inquiry?.SiteAddress, ScopeOfWork = q.Terms,
            ContractValue = q.GrandTotal, RevisedContractValue = q.GrandTotal,
            RetentionPct = company?.DefaultRetentionPct ?? 0,
            ProjectManagerId = inquiry?.AssignedPmId, StartDate = inquiry?.InquiryDate,
            Status = ProjectStatus.Planning,
        };
        _db.Set<Project>().Add(project);
        await _db.SaveChangesAsync(ct);

        if (inquiry?.AssignedPmId is { } pmId)
            _db.Set<ProjectMember>().Add(new ProjectMember { ProjectId = project.Id, UserId = pmId, RoleOnProject = ProjectRole.ProjectManager });
        if (inquiry?.AssignedSiteEngineerId is { } seId && seId != inquiry.AssignedPmId)
            _db.Set<ProjectMember>().Add(new ProjectMember { ProjectId = project.Id, UserId = seId, RoleOnProject = ProjectRole.SiteEngineer });
        if (inquiry is not null) inquiry.Status = InquiryStatus.Won;

        // A BOQ yields ONE project — winning this quotation closes its still-open siblings off the same BOQ, so
        // two quotations can't both be approved into two duplicate projects. Cancel their open approval requests too.
        var siblings = await _db.Set<Quotation>()
            .Where(s => s.BoqId == q.BoqId && s.Id != q.Id
                && (s.Status == DocumentStatus.Draft || s.Status == DocumentStatus.Submitted
                    || s.Status == DocumentStatus.UnderReview || s.Status == DocumentStatus.Returned))
            .ToListAsync(ct);
        if (siblings.Count > 0)
        {
            foreach (var s in siblings) s.Status = DocumentStatus.Cancelled;
            var sibIds = siblings.Select(s => s.Id).ToList();
            foreach (var openReq in await _db.Set<ApprovalRequest>()
                .Where(r => r.EntityType == DocTypes.Quotation && sibIds.Contains(r.EntityId) && r.Status == ApprovalRequestStatus.Pending).ToListAsync(ct))
                openReq.Status = ApprovalRequestStatus.Cancelled;
        }
        await _db.SaveChangesAsync(ct);

        // Seed the project's baseline budget from the quotation's line COSTS (our cost, not the client price).
        // This is what makes the project margin real from day one — the user enters cost + rate on the quotation
        // and the budget/EAC follow automatically, with no separate "generate budget" step. Only runs when at
        // least one line has a cost, and only here (inside the one-time project-creation block), so it can't double-create.
        // Every project gets its control backbone: the auto "General" Cost Center (CC-01). Budget allocation
        // derives from the budget lines of the codes attached to it, so with a single center the whole budget
        // is General's allocation; the PM can subdivide later from the Hub (create centers, move codes).
        var general = await _guard.EnsureGeneralAsync(project.Id, ct);

        // Landed-cost sheet extras (freight/fees/financing/overhead) are REAL project cost — they get their
        // own "Indirect & landed costs" budget line so the budget covers what the pricing promised.
        var sheet = await _db.Set<QuotationCostSheet>().AsNoTracking().FirstOrDefaultAsync(cs => cs.QuotationId == q.Id, ct);
        var baseCost = q.Lines.Sum(l => l.UnitCost * l.Quantity);
        var extras = sheet is null ? 0 : Controllers.QuotationsController.ComputeCostSheet(sheet, baseCost).extras;

        var costLines = q.Lines.Where(l => l.UnitCost > 0).ToList();
        if (costLines.Count > 0 || extras > 0)
        {
            var budget = new Budget { BudgetNo = await _numbers.NextAsync("BUDGET", null, ct), ProjectId = project.Id, Revision = 1, IsActive = true, Status = DocumentStatus.Draft };
            var seq = 1;
            foreach (var l in costLines)
            {
                var amount = l.UnitCost * l.Quantity;
                var cc = new CostCode { ProjectId = project.Id, CostCenterId = general.Id, Code = seq.ToString("00"), Name = string.IsNullOrWhiteSpace(l.Description) ? $"Item {seq}" : l.Description, IsTemplate = false, IsActive = true };
                budget.Lines.Add(new BudgetLine { CostCode = cc, CostType = CostType.Other, Description = l.Description, BudgetedAmount = amount, RevisedAmount = amount });
                seq++;
            }
            if (extras > 0)
            {
                var ind = new CostCode { ProjectId = project.Id, CostCenterId = general.Id, Code = "IND", Name = "Indirect & landed costs", IsTemplate = false, IsActive = true };
                budget.Lines.Add(new BudgetLine { CostCode = ind, CostType = CostType.Overhead, Description = "Cost sheet: logistics, fees, financing, fluctuation, overhead", BudgetedAmount = extras, RevisedAmount = extras });
            }
            budget.TotalBudget = budget.Lines.Sum(l => l.BudgetedAmount);
            _db.Set<Budget>().Add(budget);
            await _db.SaveChangesAsync(ct);
        }
    }
}
