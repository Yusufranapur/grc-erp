namespace GRC.Web.Services;

/// <summary>
/// The management category of a notification, derived from its deep-link slug (fallback: its type).
/// Shared so the inbox (which shows/filters by category) and the push dispatcher (which mutes by category)
/// agree on exactly one mapping. Categories are NOT stored — they're computed from the link everywhere.
/// </summary>
public static class NotificationCategories
{
    /// <summary>Every category a user can see or mute, in display order.</summary>
    public static readonly string[] All =
        { "Approval", "Sales", "Financial", "Procurement", "Equipment", "Project", "User", "General" };

    public static string Of(string? link, string type)
    {
        var s = (link ?? "").TrimStart('#');
        if (s.StartsWith("approvals")) return "Approval";
        if (s is "quotations" or "boq" or "inquiries" or "estimation" or "clients") return "Sales";
        if (s is "invoices" or "payments" or "expenses" or "advances" or "retention-releases" or "contracts") return "Financial";
        if (s is "purchase-orders" or "material-requests" or "rfqs" or "vendor-invoices" or "vendor-payments" or "goods-receipts" or "vendors") return "Procurement";
        if (s is "equipment" or "fuel" or "maintenance" or "allocations" or "equipment-requests") return "Equipment";
        if (s is "projects" or "milestones" or "progress" or "change-orders") return "Project";
        if (s is "users" or "roles") return "User";
        return type == "Approval" ? "Approval" : "General";
    }
}
