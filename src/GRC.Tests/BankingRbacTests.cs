using GRC.Application.Abstractions;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Controllers;
using Microsoft.AspNetCore.Mvc;

namespace GRC.Tests;

/// <summary>Banking-grade RBAC guards: privilege-escalation lockdown, SoD on budget lock, custody self-funding,
/// and client-payment maker-checker. Uses a NON-super-admin caller so the guards actually engage.</summary>
public class BankingRbacTests
{
    // A non-super-admin actor that "has" every permission (so only the elevation guards, not the perm gate, decide).
    private static FakeUser Actor(long id = 5) => new() { UserId = id, IsSuperAdmin = false };

    // ── Privilege escalation ──
    [Fact]
    public async Task NonSuperAdmin_CannotCreateSuperAdmin()
    {
        using var db = Harness.NewDb();
        var c = new UsersController(db, new FakeNumbers(), new FakePw(), Actor(), new FakeRefresh());
        var r = await c.Create(new UsersController.UserInput("mallory", "Mallory", null, null, null, null, null, null, 0,
            UserStatus.Active, IsSuperAdmin: true, Password: "Str0ngP9x", RoleIds: null), default);
        Harness.AssertStatus(r, 403);
    }

    [Fact]
    public async Task NonSuperAdmin_CannotAssignSensitiveRole()
    {
        using var db = Harness.NewDb();
        // A role that grants Users.Create is "sensitive".
        var role = new Role { Name = "UserAdmin" };
        db.Set<Role>().Add(role);
        var perm = new Permission { Module = "Users", Action = PermissionAction.Create, Code = "Users.Create" };
        db.Set<Permission>().Add(perm);
        await db.SaveChangesAsync();
        db.Set<RolePermission>().Add(new RolePermission { RoleId = role.Id, PermissionId = perm.Id, Level = PermissionAction.Create });
        await db.SaveChangesAsync();

        var c = new UsersController(db, new FakeNumbers(), new FakePw(), Actor(), new FakeRefresh());
        var r = await c.Create(new UsersController.UserInput("bob", "Bob", null, null, null, null, null, null, 0,
            UserStatus.Active, IsSuperAdmin: false, Password: "Str0ngP9x", RoleIds: new[] { role.Id }), default);
        Harness.AssertStatus(r, 403);
    }

    [Fact]
    public async Task NonSuperAdmin_CannotResetSuperAdminPassword()
    {
        using var db = Harness.NewDb();
        var target = new User { UserName = "root", FullName = "Root", Email = "", PasswordHash = "x", IsSuperAdmin = true, Status = UserStatus.Active };
        db.Set<User>().Add(target);
        await db.SaveChangesAsync();
        var c = new UsersController(db, new FakeNumbers(), new FakePw(), Actor(), new FakeRefresh());
        var r = await c.ResetPassword(target.Id, new UsersController.PasswordInput("NewPass1"), default);
        Harness.AssertStatus(r, 403);
    }

    [Fact]
    public async Task SuperAdmin_CanStillCreateSuperAdmin()
    {
        using var db = Harness.NewDb();
        var c = new UsersController(db, new FakeNumbers(), new FakePw(), new FakeUser(), new FakeRefresh()); // super-admin
        var r = await c.Create(new UsersController.UserInput("root2", "Root2", null, null, null, null, null, null, 0,
            UserStatus.Active, IsSuperAdmin: true, Password: "Str0ngP9x", RoleIds: null), default);
        Assert.IsType<OkObjectResult>(r);
    }

    // ── Budget-lock SoD ──
    [Fact]
    public async Task BudgetLock_BlockedForCreator()
    {
        using var db = Harness.NewDb();
        var (_, p) = Harness.Seed(db);
        var b = new Budget { BudgetNo = "B1", ProjectId = p.Id, IsActive = true, Status = DocumentStatus.Draft, CreatedById = 5 };
        db.Set<Budget>().Add(b);
        await db.SaveChangesAsync();
        var c = new BudgetsController(db, new FakeNumbers(), new FakeScope(), Actor(5)); // creator == locker
        var r = await c.Lock(b.Id, default);
        Harness.AssertStatus(r, 403);
    }

    // ── Client payment maker-checker ──
    [Fact]
    public async Task ClientPayment_IsCreatedAsDraft_NotApproved()
    {
        using var db = Harness.NewDb();
        var (_, p) = Harness.Seed(db);
        var inv = await Harness.CreateAndApprove(db, new InvoicesController.InvInput(
            p.Id, BillingType.Progress, default, 0, 0, 0, new() { Harness.Line("Work", 1000, 100) }));
        var pay = Harness.OkValue<PaymentsController.PayDto>(await Harness.Payments(db).Create(
            new PaymentsController.PayInput(inv.Id, 500, "Cash", default, null), default));
        Assert.Equal(DocumentStatus.Draft, pay.Status);   // money-in no longer auto-posts
    }

    [Fact]
    public async Task ApprovedClientPayment_CannotBeDeleted()
    {
        using var db = Harness.NewDb();
        var (_, p) = Harness.Seed(db);
        var inv = await Harness.CreateAndApprove(db, new InvoicesController.InvInput(
            p.Id, BillingType.Progress, default, 0, 0, 0, new() { Harness.Line("Work", 1000, 100) }));
        var pay = Harness.OkValue<PaymentsController.PayDto>(await Harness.Payments(db).Create(
            new PaymentsController.PayInput(inv.Id, 500, "Cash", default, null), default));
        // Push straight to Approved in the store, then attempt delete.
        var row = await db.Set<Payment>().FindAsync(pay.Id);
        row!.Status = DocumentStatus.Approved;
        await db.SaveChangesAsync();
        var r = await Harness.Payments(db).Delete(pay.Id, default);
        Harness.AssertBadRequest(r);
    }

    // ── Payload immutability (maker-checker reference rule): a SUBMITTED (pending) record is locked ──
    [Fact]
    public async Task SubmittedClientPayment_CannotBeEdited()
    {
        using var db = Harness.NewDb();
        var (_, p) = Harness.Seed(db);
        var inv = await Harness.CreateAndApprove(db, new InvoicesController.InvInput(
            p.Id, BillingType.Progress, default, 0, 0, 0, new() { Harness.Line("Work", 1000, 100) }));
        var pay = Harness.OkValue<PaymentsController.PayDto>(await Harness.Payments(db).Create(
            new PaymentsController.PayInput(inv.Id, 500, "Cash", default, null), default));
        var row = await db.Set<Payment>().FindAsync(pay.Id);
        row!.Status = DocumentStatus.Submitted;   // routed to an approver — now locked while pending
        await db.SaveChangesAsync();
        var r = await Harness.Payments(db).Update(pay.Id, new PaymentsController.PayInput(inv.Id, 400, "Cash", default, null), default);
        Harness.AssertBadRequest(r);              // can't change the amount after it's been submitted
    }
}
