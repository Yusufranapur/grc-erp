using GRC.Domain.Common;

namespace GRC.Domain.Entities;

/// <summary>
/// A user's saved filter preset for a list page. Personal — every query is scoped to the owning user,
/// so presets are never shared or leaked across accounts. <see cref="FiltersJson"/> is the serialized
/// {key:value} filter map the SPA re-applies when the preset is chosen.
/// </summary>
public class UserListPreset : AuditableEntity
{
    public long UserId { get; set; }                     // owner — scopes every read/write
    public string PageSlug { get; set; } = string.Empty; // list page, e.g. "inquiries", "change-orders"
    public string Name { get; set; } = string.Empty;     // user-given label
    public string FiltersJson { get; set; } = "{}";      // serialized filter map applied on select
    public bool IsFavorite { get; set; }                 // pinned to the front of the preset list
}
