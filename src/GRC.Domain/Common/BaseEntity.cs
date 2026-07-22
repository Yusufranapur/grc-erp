namespace GRC.Domain.Common;

/// <summary>Marker for aggregate roots (the entities an approval/transaction hangs off).</summary>
public interface IAggregateRoot { }

/// <summary>Base for every persisted entity. PK is a bigint identity (fast joins, small indexes).</summary>
public abstract class BaseEntity
{
    public long Id { get; set; }
}

/// <summary>
/// Audit + soft-delete + optimistic-concurrency base carried by every business entity.
/// RowVersion and the audit fields are populated centrally by the DbContext interceptor.
/// </summary>
public abstract class AuditableEntity : BaseEntity
{
    public DateTime CreatedAtUtc { get; set; }
    public long? CreatedById { get; set; }
    public DateTime? UpdatedAtUtc { get; set; }
    public long? UpdatedById { get; set; }

    // Soft delete — global query filter hides these; only Super Admin hard-deletes (with reason).
    public bool IsDeleted { get; set; }
    public string? DeleteReason { get; set; }

    // Optimistic concurrency (SQL Server rowversion). Configured in Fluent API.
    public byte[]? RowVersion { get; set; }
}
