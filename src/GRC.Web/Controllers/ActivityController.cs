using GRC.Application.Abstractions;
using GRC.Domain.Entities;
using GRC.Web.Authorization;
using GRC.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Controllers;

/// <summary>
/// ADMIN ACTIVITY CENTER — a management-facing, categorized, real-time view over the ONE central capture that
/// already exists: the AuditLog (written for every entity create/update/delete, every approval decision, and
/// every auth event). This controller only READS and ENRICHES that data (friendly text, category, priority,
/// actor name, document number, deep-link) — it captures nothing itself and changes no business behavior.
/// Gated by Audit.Read, so regular users don't see it (they keep their own notification bell); Super Admins
/// see everything including the sensitive before/after diff on the existing audit screen.
/// </summary>
[ApiController]
[Route("api/v1/activity")]
public class ActivityController : ControllerBase
{
    private readonly IAppDbContext _db;
    public ActivityController(IAppDbContext db) { _db = db; }

    // ── Category = the management bucket an activity belongs to (keyed on the audited entity/module type) ──
    private static readonly Dictionary<string, string> Category = new(StringComparer.OrdinalIgnoreCase)
    {
        ["User"] = "User", ["Role"] = "User", ["Permission"] = "User", ["RolePermission"] = "User", ["UserRole"] = "User",
        ["Department"] = "User", ["Designation"] = "User", ["Delegation"] = "User",
        ["Approvals"] = "Approval", ["ApprovalRequest"] = "Approval", ["ApprovalMatrixRule"] = "Approval",
        ["Project"] = "Project", ["Milestone"] = "Project", ["ProgressUpdate"] = "Project", ["ScheduleTask"] = "Project",
        ["CostCode"] = "Project", ["Budget"] = "Project", ["ChangeOrder"] = "Project",
        ["Inquiry"] = "Sales", ["SiteSurvey"] = "Sales", ["Boq"] = "Sales", ["Estimation"] = "Sales", ["Quotation"] = "Sales",
        ["Client"] = "Sales",
        ["Invoice"] = "Financial", ["Payment"] = "Financial", ["RetentionRelease"] = "Financial", ["AdvancePayment"] = "Financial",
        ["Expense"] = "Financial", ["ExpenseCategory"] = "Financial", ["Contract"] = "Financial",
        ["MaterialRequest"] = "Procurement", ["Rfq"] = "Procurement", ["VendorQuotation"] = "Procurement",
        ["PurchaseOrder"] = "Procurement", ["GoodsReceipt"] = "Procurement", ["VendorInvoice"] = "Procurement",
        ["VendorPayment"] = "Procurement", ["Vendor"] = "Procurement",
        ["Material"] = "Inventory", ["Warehouse"] = "Inventory", ["StockTransfer"] = "Inventory", ["MaterialConsumption"] = "Inventory",
        ["Equipment"] = "Equipment", ["EquipmentCategory"] = "Equipment", ["FuelLog"] = "Equipment", ["MaintenanceOrder"] = "Equipment",
        ["EquipmentCost"] = "Equipment", ["EquipmentAllocation"] = "Equipment", ["EquipmentUtilization"] = "Equipment", ["EquipmentRequest"] = "Equipment",
        ["Rfi"] = "Field", ["Risk"] = "Field", ["PunchItem"] = "Field", ["DailyLog"] = "Field", ["Document"] = "Field",
    };

    // ── Deep-link: entity type → the SPA route slug that opens its module ──
    internal static readonly Dictionary<string, string> Slug = new(StringComparer.OrdinalIgnoreCase)
    {
        ["User"] = "users", ["Role"] = "roles", ["Department"] = "departments", ["Designation"] = "designations",
        ["Project"] = "projects", ["Milestone"] = "milestones", ["ProgressUpdate"] = "progress", ["CostCode"] = "cost-codes",
        ["Budget"] = "budgets", ["ChangeOrder"] = "change-orders",
        ["Inquiry"] = "inquiries", ["SiteSurvey"] = "site-surveys", ["Boq"] = "boq", ["Estimation"] = "estimation",
        ["Quotation"] = "quotations", ["Client"] = "clients",
        ["Invoice"] = "invoices", ["Payment"] = "payments", ["RetentionRelease"] = "retention-releases",
        ["AdvancePayment"] = "advances", ["Expense"] = "expenses", ["ExpenseCategory"] = "expense-categories", ["Contract"] = "contracts",
        ["MaterialRequest"] = "material-requests", ["Rfq"] = "rfqs", ["VendorQuotation"] = "vendor-quotations",
        ["PurchaseOrder"] = "purchase-orders", ["GoodsReceipt"] = "goods-receipts", ["VendorInvoice"] = "vendor-invoices",
        ["VendorPayment"] = "vendor-payments", ["Vendor"] = "vendors",
        ["Material"] = "materials", ["Warehouse"] = "warehouses", ["StockTransfer"] = "stock-transfers", ["MaterialConsumption"] = "consumption",
        ["Equipment"] = "equipment", ["FuelLog"] = "fuel", ["MaintenanceOrder"] = "maintenance", ["EquipmentCost"] = "equipment-costs",
        ["EquipmentAllocation"] = "allocations", ["EquipmentUtilization"] = "utilization", ["EquipmentRequest"] = "equipment-requests",
        ["Rfi"] = "rfis", ["Risk"] = "risks", ["PunchItem"] = "punch-items", ["DailyLog"] = "daily-logs", ["Document"] = "documents",
        ["ApprovalMatrixRule"] = "approval-matrix",
    };

    private static string CategoryOf(string module, string entityType) =>
        module == "Auth" ? "User" : module == "Approvals" ? "Approval" : Category.GetValueOrDefault(entityType, "System");

    // ── Priority: what management needs to see first ──
    private static string PriorityOf(string module, string action, string category)
    {
        if (module == "Approvals" && (action == "Reject" || action == "Escalate")) return "High";
        if (action is "AccountLocked" or "Deleted") return "High";
        if (module == "Approvals" && action is "Approve" or "Return") return "Medium";
        if (action == "Created" && category is "Sales" or "Financial" or "Procurement" or "Project") return "Medium";
        if (action is "LoginFailed") return "Medium";
        return "Low"; // Login/Logout, profile/master updates, general
    }

    private static string VerbOf(string module, string action) => (module, action) switch
    {
        ("Auth", "Login") => "logged in", ("Auth", "Logout") => "logged out",
        ("Auth", "LoginFailed") => "failed to log in", ("Auth", "AccountLocked") => "account locked",
        ("Approvals", "Approve") => "approved", ("Approvals", "Reject") => "rejected",
        ("Approvals", "Return") => "returned for correction", ("Approvals", "Delegate") => "delegated",
        ("Approvals", "Escalate") => "escalated", ("Approvals", "Forward") => "forwarded",
        (_, "Created") => "created", (_, "Updated") => "updated", (_, "Deleted") => "deleted",
        _ => action.ToLowerInvariant(),
    };

    private static string FriendlyType(string t) =>
        System.Text.RegularExpressions.Regex.Replace(t, "(?<=.)([A-Z])", " $1");

    public record ActivityItem(long Id, DateTime WhenUtc, string When, long? UserId, string Actor, string Category,
        string Module, string Action, string Verb, string EntityType, string EntityId, string? DocNo, string Text,
        string Priority, string? Slug);

    [HttpGet("feed"), HasPermission("Audit.Read")]
    public async Task<IActionResult> Feed([FromQuery] string? q, [FromQuery] string? category, [FromQuery] string? action,
        [FromQuery] long? userId, [FromQuery] string? priority, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 40, CancellationToken ct = default)
    {
        var query = _db.Set<AuditLog>().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(a => a.EntityType.Contains(q) || a.Action.Contains(q) || a.Module.Contains(q));
        if (!string.IsNullOrWhiteSpace(action)) query = query.Where(a => a.Action == action);
        if (userId.HasValue) query = query.Where(a => a.UserId == userId);
        if (from.HasValue) query = query.Where(a => a.WhenUtc >= from);
        if (to.HasValue) query = query.Where(a => a.WhenUtc < to.Value.AddDays(1));
        // Category is derived from Module/EntityType — translate it to a QUERY-level filter (not in-memory after
        // paging) so pagination and the total count stay correct when a category tab is active (QA P-5).
        if (!string.IsNullOrWhiteSpace(category))
        {
            var mapped = Category.Where(kv => string.Equals(kv.Value, category, StringComparison.OrdinalIgnoreCase)).Select(kv => kv.Key).ToList();
            var allMapped = Category.Keys.ToList();
            if (string.Equals(category, "User", StringComparison.OrdinalIgnoreCase))
                query = query.Where(a => a.Module == "Auth" || (a.Module != "Approvals" && mapped.Contains(a.EntityType)));
            else if (string.Equals(category, "Approval", StringComparison.OrdinalIgnoreCase))
                query = query.Where(a => a.Module == "Approvals" || (a.Module != "Auth" && mapped.Contains(a.EntityType)));
            else if (string.Equals(category, "System", StringComparison.OrdinalIgnoreCase))
                query = query.Where(a => a.Module != "Auth" && a.Module != "Approvals" && !allMapped.Contains(a.EntityType));
            else
                query = query.Where(a => a.Module != "Auth" && a.Module != "Approvals" && mapped.Contains(a.EntityType));
        }
        pageSize = Math.Clamp(pageSize, 1, 200); page = Math.Max(1, page);

        // Only the (rare) priority filter remains in-memory — over-fetch a little so it can still fill the page.
        var over = string.IsNullOrWhiteSpace(priority) ? 0 : pageSize * 3;
        var rawTotal = await query.CountAsync(ct);
        var raw = await query.OrderByDescending(a => a.Id)
            .Skip((page - 1) * pageSize).Take(pageSize + over)
            .Select(a => new { a.Id, a.UserId, a.Module, a.Action, a.EntityType, a.EntityId, a.WhenUtc }).ToListAsync(ct);

        // Actor names (batch).
        var uids = raw.Where(r => r.UserId.HasValue).Select(r => r.UserId!.Value).Distinct().ToList();
        var names = await _db.Set<User>().AsNoTracking().Where(u => uids.Contains(u.Id))
            .Select(u => new { u.Id, u.FullName }).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);

        // Document numbers (batch per type) for the entity types that carry a number.
        var docNos = await ResolveDocNosAsync(raw.Select(r => (r.EntityType, r.EntityId)), ct);

        var items = raw.Select(a =>
        {
            var cat = CategoryOf(a.Module, a.EntityType);
            var verb = VerbOf(a.Module, a.Action);
            var actor = a.UserId is long uid && names.TryGetValue(uid, out var n) ? n : "System";
            var docNo = docNos.GetValueOrDefault(a.EntityType + "#" + a.EntityId);
            var subject = a.Module == "Auth" ? "" : $"{FriendlyType(a.EntityType)} {docNo ?? ("#" + a.EntityId)}";
            var text = a.Module == "Auth" ? $"{actor} {verb}" : $"{actor} {verb} {subject}".Trim();
            return new ActivityItem(a.Id, a.WhenUtc, AppTime.FmtLong(a.WhenUtc), a.UserId, actor, cat, a.Module, a.Action, verb,
                a.EntityType, a.EntityId, docNo, text, PriorityOf(a.Module, a.Action, cat),
                a.Module == "Auth" ? null : Slug.GetValueOrDefault(a.EntityType));
        });

        if (!string.IsNullOrWhiteSpace(priority)) items = items.Where(i => string.Equals(i.Priority, priority, StringComparison.OrdinalIgnoreCase));
        var data = items.Take(pageSize).ToList();
        return Ok(new { data, page, pageSize, total = rawTotal });
    }

    [HttpGet("summary"), HasPermission("Audit.Read")]
    public async Task<IActionResult> Summary(CancellationToken ct)
    {
        // "Today" = the current Kuwait calendar day (storage is UTC; Kuwait = UTC+3, no DST).
        var startUtc = AppTime.Local(DateTime.UtcNow).Date.AddHours(-3);
        var today = _db.Set<AuditLog>().AsNoTracking().Where(a => a.WhenUtc >= startUtc);

        async Task<int> C(string module, string action, string? entityType = null) =>
            await today.CountAsync(a => a.Module == module && a.Action == action && (entityType == null || a.EntityType == entityType), ct);
        async Task<int> Created(string entityType) => await today.CountAsync(a => a.Action == "Created" && a.EntityType == entityType, ct);

        var approvalsDone = await C("Approvals", "Approve");
        var rejections = await C("Approvals", "Reject");
        var returns = await C("Approvals", "Return");
        var newQuotations = await Created("Quotation");
        var newBoqs = await Created("Boq");
        var newProjects = await Created("Project");
        var newExpenses = await Created("Expense");
        var newMrs = await Created("MaterialRequest");
        var newPos = await Created("PurchaseOrder");
        var newInvoices = await Created("Invoice");
        var newRequests = newMrs + newQuotations + newPos;       // "requests" management cares about
        var logins = await C("Auth", "Login");
        var totalToday = await today.CountAsync(ct);

        return Ok(new
        {
            date = AppTime.Fmt(DateTime.UtcNow, "dd-MMM-yyyy") + " (Kuwait)",
            totalToday,
            tiles = new object[]
            {
                new { key = "newRequests", label = "New Requests", value = newRequests, icon = "inbox", tone = "primary" },
                new { key = "approvalsDone", label = "Approvals Completed", value = approvalsDone, icon = "check-circle", tone = "success" },
                new { key = "rejections", label = "Rejections", value = rejections + returns, icon = "times-circle", tone = "danger" },
                new { key = "newProjects", label = "New Projects", value = newProjects, icon = "folder-plus", tone = "info" },
                new { key = "newQuotations", label = "New Quotations", value = newQuotations, icon = "file-invoice", tone = "primary" },
                new { key = "newExpenses", label = "Expense Entries", value = newExpenses, icon = "coins", tone = "warning" },
                new { key = "newInvoices", label = "New Invoices", value = newInvoices, icon = "file-invoice-dollar", tone = "info" },
                new { key = "logins", label = "User Logins", value = logins, icon = "sign-in-alt", tone = "secondary" },
            },
        });
    }

    /// <summary>Batch-resolve document numbers for the audited (type, id) pairs on this page — one small query per type.</summary>
    private async Task<Dictionary<string, string>> ResolveDocNosAsync(IEnumerable<(string type, string id)> pairs, CancellationToken ct)
    {
        var byType = pairs.Where(p => long.TryParse(p.id, out _))
            .GroupBy(p => p.type).ToDictionary(g => g.Key, g => g.Select(p => long.Parse(p.id)).Distinct().ToList());
        var result = new Dictionary<string, string>();
        // Only resolve for types that have a human number; everything else falls back to "#id" in the caller.
        foreach (var (type, ids) in byType)
        {
            List<(long Id, string No)>? rows = type switch
            {
                "Quotation" => await _db.Set<Quotation>().AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => new ValueTuple<long, string>(x.Id, x.QuotationNo)).ToListAsync(ct),
                "Boq" => await _db.Set<Boq>().AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => new ValueTuple<long, string>(x.Id, x.BoqNo)).ToListAsync(ct),
                "Inquiry" => await _db.Set<Inquiry>().AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => new ValueTuple<long, string>(x.Id, x.InquiryNo)).ToListAsync(ct),
                "Estimation" => await _db.Set<Estimation>().AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => new ValueTuple<long, string>(x.Id, x.EstimationNo)).ToListAsync(ct),
                "Project" => await _db.Set<Project>().AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => new ValueTuple<long, string>(x.Id, x.ProjectNo)).ToListAsync(ct),
                "Expense" => await _db.Set<Expense>().AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => new ValueTuple<long, string>(x.Id, x.ExpenseNo)).ToListAsync(ct),
                "Invoice" => await _db.Set<Invoice>().AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => new ValueTuple<long, string>(x.Id, x.InvoiceNo)).ToListAsync(ct),
                "Payment" => await _db.Set<Payment>().AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => new ValueTuple<long, string>(x.Id, x.PaymentNo)).ToListAsync(ct),
                "PurchaseOrder" => await _db.Set<PurchaseOrder>().AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => new ValueTuple<long, string>(x.Id, x.PoNo)).ToListAsync(ct),
                "MaterialRequest" => await _db.Set<MaterialRequest>().AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => new ValueTuple<long, string>(x.Id, x.MrNo)).ToListAsync(ct),
                "VendorInvoice" => await _db.Set<VendorInvoice>().AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => new ValueTuple<long, string>(x.Id, x.VendorInvNo)).ToListAsync(ct),
                "ChangeOrder" => await _db.Set<ChangeOrder>().AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => new ValueTuple<long, string>(x.Id, x.ChangeOrderNo)).ToListAsync(ct),
                "Client" => await _db.Set<Client>().AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => new ValueTuple<long, string>(x.Id, x.Name)).ToListAsync(ct),
                "Vendor" => await _db.Set<Vendor>().AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => new ValueTuple<long, string>(x.Id, x.Name)).ToListAsync(ct),
                _ => null,
            };
            if (rows != null) foreach (var r in rows) result[type + "#" + r.Id] = r.No;
        }
        return result;
    }
}
