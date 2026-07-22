using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace GRC.Application.Abstractions;

/// <summary>
/// Application-facing view of the persistence context. Kept entity-agnostic (generic Set&lt;T&gt;)
/// so the Application layer depends on EF Core abstractions, not the concrete Infrastructure context.
/// </summary>
public interface IAppDbContext
{
    DbSet<TEntity> Set<TEntity>() where TEntity : class;
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
    /// <summary>DB facade — lets services wrap a conditional ExecuteUpdate + SaveChanges in one transaction
    /// (e.g. the atomic custody debit + ledger post), so a mid-way failure can't half-apply a money move.</summary>
    DatabaseFacade Database { get; }
}
