using GRC.Domain.Common;
using GRC.Web.Controllers;
using Microsoft.AspNetCore.Mvc;

namespace GRC.Tests;

/// <summary>Covers the money-in validation guards added in the audit: payment overpay, retention over-release, advance sanity.</summary>
public class CollectionGuardTests
{
    [Fact]
    public async Task Payment_Create_RejectsOverpay()
    {
        using var db = Harness.NewDb();
        var (_, p) = Harness.Seed(db);
        var inv = await Harness.CreateAndApprove(db, new InvoicesController.InvInput(
            p.Id, BillingType.Progress, default, 0, 0, 0, new() { Harness.Line("Work", 1000, 100) })); // net 1000
        var r = await Harness.Payments(db).Create(new PaymentsController.PayInput(inv.Id, 1500, "Cash", default, null), default);
        Harness.AssertBadRequest(r);
    }

    [Fact]
    public async Task Payment_Update_RejectsOverpay()
    {
        using var db = Harness.NewDb();
        var (_, p) = Harness.Seed(db);
        var inv = await Harness.CreateAndApprove(db, new InvoicesController.InvInput(
            p.Id, BillingType.Progress, default, 0, 0, 0, new() { Harness.Line("Work", 1000, 100) }));
        var pay = Harness.OkValue<PaymentsController.PayDto>(await Harness.Payments(db).Create(
            new PaymentsController.PayInput(inv.Id, 500, "Cash", default, null), default));
        var r = await Harness.Payments(db).Update(pay.Id, new PaymentsController.PayInput(inv.Id, 1500, "Cash", default, null), default);
        Harness.AssertBadRequest(r); // editing to overpay must be re-validated
    }

    [Fact]
    public async Task Payment_RejectsZeroAmount()
    {
        using var db = Harness.NewDb();
        var (_, p) = Harness.Seed(db);
        var inv = await Harness.CreateAndApprove(db, new InvoicesController.InvInput(
            p.Id, BillingType.Progress, default, 0, 0, 0, new() { Harness.Line("Work", 1000, 100) }));
        var r = await Harness.Payments(db).Create(new PaymentsController.PayInput(inv.Id, 0, "Cash", default, null), default);
        Harness.AssertBadRequest(r);
    }

    [Fact]
    public async Task RetentionRelease_CapsAtRetentionHeld()
    {
        using var db = Harness.NewDb();
        var (_, p) = Harness.Seed(db);
        // 5,000 @ 10% retention → 500 withheld on approval.
        await Harness.CreateAndApprove(db, new InvoicesController.InvInput(
            p.Id, BillingType.Progress, default, 10, 0, 0, new() { Harness.Line("Work", 5000, 100) }));
        // Over-release refused.
        Harness.AssertBadRequest(await Harness.Retention(db).Create(new RetentionReleasesController.RrInput(p.Id, null, 1000, default), default));
        // Exact held amount released OK.
        Assert.IsType<OkObjectResult>(await Harness.Retention(db).Create(new RetentionReleasesController.RrInput(p.Id, null, 500, default), default));
        // Nothing left → any further release refused.
        Harness.AssertBadRequest(await Harness.Retention(db).Create(new RetentionReleasesController.RrInput(p.Id, null, 100, default), default));
    }

    [Fact]
    public async Task Advance_RejectsZero_AndClampsRecoveryPct()
    {
        using var db = Harness.NewDb();
        var (_, p) = Harness.Seed(db);
        Harness.AssertBadRequest(await Harness.Advances(db).Create(new AdvancesController.AdvInput(p.Id, 0, 20, default), default));
        var adv = Harness.OkValue<AdvancesController.AdvDto>(await Harness.Advances(db).Create(
            new AdvancesController.AdvInput(p.Id, 1000, 150, default), default));
        Assert.Equal(100m, adv.RecoveryPct); // clamped to [0,100]
    }
}
