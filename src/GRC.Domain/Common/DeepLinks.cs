namespace GRC.Domain.Common;

/// <summary>
/// THE central deep-link registry (Deep Linking &amp; Hyperlink Engine, 2026-07-09).
/// Maps an entity/document type name (CLR entity name — identical to the workflow DocTypes constants)
/// to its SPA route so every producer — notifications, approval engine, emails, dashboards, PDFs,
/// future mobile/portal clients — builds the SAME link for the same record.
///
/// Link format: <c>#{slug}/{id}</c>. The SPA router opens the module page and then the record itself
/// (Project Hub for projects, the record view for list pages, the approval trail for approvals).
/// Security is enforced by the API when the link is opened — an unauthorized user gets the page shell
/// with "record not found / no access", never data.
/// </summary>
public static class DeepLinks
{
    // Entity type name → SPA hash slug. Slugs must match G.modules keys in wwwroot/js/crud.js.
    private static readonly Dictionary<string, string> Slugs = new(StringComparer.OrdinalIgnoreCase)
    {
        // Sales funnel
        ["Client"] = "clients",
        ["Inquiry"] = "inquiries",
        ["SiteSurvey"] = "site-surveys",
        ["Boq"] = "boq",
        ["Estimation"] = "estimation",
        ["Quotation"] = "quotations",
        // Projects & cost spine
        ["Project"] = "projects",
        ["ChangeOrder"] = "change-orders",
        ["ProgressUpdate"] = "progress",
        ["Milestone"] = "milestones",
        ["CostCode"] = "cost-codes",
        // Finance
        ["Invoice"] = "invoices",
        ["Payment"] = "payments",
        ["Expense"] = "expenses",
        ["RetentionRelease"] = "retention-releases",
        ["AdvancePayment"] = "advances",
        // Procurement & inventory
        ["Vendor"] = "vendors",
        ["Material"] = "materials",
        ["MaterialRequest"] = "material-requests",
        ["PurchaseOrder"] = "purchase-orders",
        ["VendorInvoice"] = "vendor-invoices",
        ["VendorPayment"] = "vendor-payments",
        ["GoodsReceipt"] = "goods-receipts",
        ["Rfq"] = "rfqs",
        ["VendorQuotation"] = "vendor-quotations",
        ["Contract"] = "contracts",
        ["StockTransfer"] = "stock-transfers",
        ["MaterialConsumption"] = "consumption",
        // Equipment
        ["Equipment"] = "equipment",
        ["EquipmentCost"] = "equipment-costs",
        ["EquipmentRequest"] = "equipment-requests",
        ["EquipmentAllocation"] = "allocations",
        ["FuelLog"] = "fuel",
        ["MaintenanceOrder"] = "maintenance",
        // Field & resources
        ["Rfi"] = "rfis",
        ["DailyLog"] = "daily-logs",
        ["Risk"] = "risks",
        ["PunchItem"] = "punch-items",
        ["Timesheet"] = "timesheets",
        ["Document"] = "documents",
        // Custody — the custody page is assignment-centric; expenses open the page (no per-expense view).
        ["CustodyAssignment"] = "custody",
        // Admin
        ["User"] = "users",
    };

    /// <summary>SPA slug for an entity type, or null when the type has no routable page.</summary>
    public static string? SlugOf(string entityType) => Slugs.TryGetValue(entityType, out var s) ? s : null;

    /// <summary>In-app hash link to a specific record — "#quotations/15" — or null when not routable.</summary>
    public static string? For(string entityType, long id) =>
        entityType == "CustodyExpense" ? "#custody"                          // page-level: no per-expense record view
        : SlugOf(entityType) is { } slug ? $"#{slug}/{id}" : null;

    /// <summary>In-app hash link to a specific approval request's trail in the Approval Center.</summary>
    public static string ForApproval(long requestId) => $"#approvals/{requestId}";

    /// <summary>Absolute URL for emails/PDFs/external clients: base app URL + hash link.</summary>
    public static string Absolute(string baseUrl, string hashLink) =>
        string.IsNullOrWhiteSpace(baseUrl) ? hashLink : baseUrl.TrimEnd('/') + "/" + hashLink;
}
