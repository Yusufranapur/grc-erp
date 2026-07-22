using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Controllers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Tests;

/// <summary>Covers the client-invoice billing logic hardened during the A-Z audit and the follow-up features.</summary>
public class InvoiceBillingTests
{
    [Fact]
    public async Task CumulativeBilling_SelfCorrects_WhenScheduledValueChanges()
    {
        using var db = Harness.NewDb();
        var (_, p) = Harness.Seed(db);
        // Period 1 — bill 40% of a 100,000 scheduled value = 40,000, and approve it.
        await Harness.CreateAndApprove(db, new InvoicesController.InvInput(
            p.Id, BillingType.Progress, default, 0, 0, 0, new() { Harness.Line("Foundation", 100000, 40) }));
        // Period 2 — a change order raised the scheduled value to 120,000; now 60% complete.
        var b = await Harness.CreateAndApprove(db, new InvoicesController.InvInput(
            p.Id, BillingType.Progress, default, 0, 0, 0, new() { Harness.Line("Foundation", 120000, 60) }));
        // Cumulative-value billing: 120,000 × 60% − 40,000 already billed = 32,000
        // (the old delta math ScheduledValue×(pct−prevPct) would have billed only 24,000 and lost 8,000).
        Assert.Equal(32000m, b.ThisPeriodBilled);
        Assert.Equal(40000m, b.PreviouslyBilled);
    }

    [Fact]
    public async Task AutoAdvanceRecovery_ComputesFromEachAdvanceRecoveryPct()
    {
        using var db = Harness.NewDb();
        var (_, p) = Harness.Seed(db);
        Harness.OkValue<AdvancesController.AdvDto>(await Harness.Advances(db).Create(
            new AdvancesController.AdvInput(p.Id, 10000, 20, default), default));
        var inv = Harness.OkValue<InvoicesController.InvDto>(await Harness.Invoices(db).Create(
            new InvoicesController.InvInput(p.Id, BillingType.Progress, default, 0, 0, 0,
                new() { Harness.Line("Work", 50000, 40) }, AutoAdvanceRecovery: true), default));
        // 50,000 × 40% = 20,000 billed; auto-recover 20% = 4,000; net = 20,000 − 0 retention − 4,000 = 16,000.
        Assert.Equal(4000m, inv.AdvanceRecoveredThisPeriod);
        Assert.Equal(16000m, inv.NetPayable);
    }

    [Fact]
    public async Task BillingType_IsRequired_OnCreate()
    {
        using var db = Harness.NewDb();
        var (_, p) = Harness.Seed(db);
        var r = await Harness.Invoices(db).Create(new InvoicesController.InvInput(
            p.Id, null, default, 0, 0, 0, new() { Harness.Line("x", 1000, 50) }), default);
        Harness.AssertBadRequest(r);
    }

    [Fact]
    public async Task FinalInvoice_BlocksFurtherInvoices_UntilReversed()
    {
        using var db = Harness.NewDb();
        var (_, p) = Harness.Seed(db);
        var fin = await Harness.CreateAndApprove(db, new InvoicesController.InvInput(
            p.Id, BillingType.Final, default, 10, 0, 0, new() { Harness.Line("Final bill", 5000, 100) }));
        Assert.Equal(BillingType.Final, fin.BillingType);

        // A further invoice on a finalized project is blocked...
        var blocked = await Harness.Invoices(db).Create(new InvoicesController.InvInput(
            p.Id, BillingType.Progress, default, 0, 0, 0, new() { Harness.Line("more", 1000, 50) }), default);
        Harness.AssertBadRequest(blocked);

        // ...until the Final invoice is reversed, which re-opens billing.
        Harness.OkValue<InvoicesController.InvDto>(await Harness.Invoices(db).ReverseApproval(fin.Id, default));
        var allowed = await Harness.Invoices(db).Create(new InvoicesController.InvInput(
            p.Id, BillingType.Progress, default, 0, 0, 0, new() { Harness.Line("more", 1000, 50) }), default);
        Assert.IsType<OkObjectResult>(allowed);
    }

    [Fact]
    public async Task ReverseApproval_ReturnsInvoiceToDraft_AndReturnsRecoveredAdvance()
    {
        using var db = Harness.NewDb();
        var (_, p) = Harness.Seed(db);
        var adv = Harness.OkValue<AdvancesController.AdvDto>(await Harness.Advances(db).Create(
            new AdvancesController.AdvInput(p.Id, 10000, 20, default), default));
        var inv = await Harness.CreateAndApprove(db, new InvoicesController.InvInput(
            p.Id, BillingType.Progress, default, 0, 0, 0, new() { Harness.Line("Work", 50000, 40) }, AutoAdvanceRecovery: true));
        Assert.Equal(4000m, inv.AdvanceRecoveredThisPeriod);
        Assert.Equal(4000m, (await db.Set<AdvancePayment>().FindAsync(adv.Id))!.RecoveredToDate);

        var rev = Harness.OkValue<InvoicesController.InvDto>(await Harness.Invoices(db).ReverseApproval(inv.Id, default));
        Assert.Equal(DocumentStatus.Draft, rev.Status);
        Assert.Equal(0m, (await db.Set<AdvancePayment>().FindAsync(adv.Id))!.RecoveredToDate);
    }

    [Fact]
    public async Task FromQuotation_BuildsScheduleOfValues_FromApprovedQuotation()
    {
        using var db = Harness.NewDb();
        var (client, p) = Harness.Seed(db);
        var q = new Quotation { QuotationNo = "QTN-1", ClientId = client.Id, VatPct = 5, Status = DocumentStatus.Approved };
        q.Lines.Add(new QuotationLine { Description = "Civil works", Amount = 30000 });
        q.Lines.Add(new QuotationLine { Description = "MEP", Amount = 20000 });
        db.Set<Quotation>().Add(q);
        db.SaveChanges();
        p.SourceQuotationId = q.Id;
        db.SaveChanges();

        var tmpl = Harness.OkValue<InvoicesController.QtnTemplate>(await Harness.Invoices(db).FromQuotation(p.Id, default));
        Assert.Equal(2, tmpl.Lines.Count);
        Assert.Equal("Civil works", tmpl.Lines[0].Description);
        Assert.Equal(30000m, tmpl.Lines[0].ScheduledValue);
        Assert.Equal(5m, tmpl.VatPct);
        Assert.Equal(0m, tmpl.Lines[0].PreviousPct); // nothing billed yet
    }

    [Fact]
    public async Task FromQuotation_ReflectsAlreadyBilledPercent_OnLaterInvoice()
    {
        using var db = Harness.NewDb();
        var (client, p) = Harness.Seed(db);
        var q = new Quotation { QuotationNo = "QTN-2", ClientId = client.Id, VatPct = 0, Status = DocumentStatus.Approved };
        q.Lines.Add(new QuotationLine { Description = "Civil works", Amount = 30000 });
        db.Set<Quotation>().Add(q);
        db.SaveChanges();
        p.SourceQuotationId = q.Id;
        db.SaveChanges();
        // Bill 40% of the 30,000 line and approve it.
        await Harness.CreateAndApprove(db, new InvoicesController.InvInput(
            p.Id, BillingType.Progress, default, 0, 0, 0, new() { Harness.Line("Civil works", 30000, 40) }));
        // The next from-quotation template shows 40% already billed on that line.
        var tmpl = Harness.OkValue<InvoicesController.QtnTemplate>(await Harness.Invoices(db).FromQuotation(p.Id, default));
        Assert.Equal(40m, tmpl.Lines[0].PreviousPct);
    }

    [Fact]
    public async Task FromQuotation_WithoutQuotation_ReturnsBadRequest()
    {
        using var db = Harness.NewDb();
        var (_, p) = Harness.Seed(db);
        Harness.AssertBadRequest(await Harness.Invoices(db).FromQuotation(p.Id, default));
    }

    [Fact]
    public async Task ReverseApproval_Blocked_WhenPaymentRecorded()
    {
        using var db = Harness.NewDb();
        var (_, p) = Harness.Seed(db);
        var inv = await Harness.CreateAndApprove(db, new InvoicesController.InvInput(
            p.Id, BillingType.Progress, default, 0, 0, 0, new() { Harness.Line("Work", 1000, 100) }));
        Harness.OkValue<PaymentsController.PayDto>(await Harness.Payments(db).Create(
            new PaymentsController.PayInput(inv.Id, 1000, "Cheque", default, null), default));
        var r = await Harness.Invoices(db).ReverseApproval(inv.Id, default);
        Harness.AssertStatus(r, 409); // downstream activity → refused
    }
}
