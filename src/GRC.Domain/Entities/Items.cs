using GRC.Domain.Common;

namespace GRC.Domain.Entities;

// ════════════════════════ MASTER ITEM & DESCRIPTION LIBRARY ════════════════════════
// Centralized, reusable construction items referenced by BOQ / Estimation / Quotation
// (and later Variation Orders / Procurement). A document line stores ItemId AND its own
// snapshot of the text (Description/Unit/Rate) so a project can OVERRIDE the wording
// without changing the master item. Deactivate (IsActive=false) rather than delete items in use.

public class Item : AuditableEntity, IAggregateRoot
{
    public string ItemCode { get; set; } = string.Empty;   // auto: ITM-####
    public string Name { get; set; } = string.Empty;        // short name, e.g. "Electrical Point Installation"
    public string? Description { get; set; }                // detailed description (spec/scope text)
    public string? Category { get; set; }                   // e.g. "Electrical Works"
    public string? Subcategory { get; set; }
    public string? Unit { get; set; }                       // unit of measure, e.g. "Nos"
    public decimal? DefaultRate { get; set; }               // optional default selling/cost rate
    public bool IsActive { get; set; } = true;
}
