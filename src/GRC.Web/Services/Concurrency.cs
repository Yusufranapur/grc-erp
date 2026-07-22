using GRC.Application.Abstractions;
using GRC.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Services;

/// <summary>
/// Optimistic-concurrency helpers over the RowVersion column every AuditableEntity already carries
/// (mapped IsRowVersion in AppDbContext). List/detail DTOs expose the token via <see cref="Token"/>;
/// the SPA round-trips it on edit; Update actions call <see cref="Stamp"/> before SaveChanges so EF
/// issues UPDATE … WHERE RowVersion = @token. A mismatch throws DbUpdateConcurrencyException, which
/// DbExceptionMiddleware maps to a friendly 409. A missing/malformed token means the caller predates
/// this feature (stale SPA cache) — we fall back to last-writer-wins rather than rejecting the save.
/// </summary>
public static class Concurrency
{
    public static string? Token(AuditableEntity e) =>
        e.RowVersion is { Length: > 0 } rv ? Convert.ToBase64String(rv) : null;

    public static void Stamp(IAppDbContext db, AuditableEntity entity, string? token)
    {
        if (string.IsNullOrWhiteSpace(token) || db is not DbContext ctx) return;
        try
        {
            ctx.Entry(entity).Property(nameof(AuditableEntity.RowVersion)).OriginalValue = Convert.FromBase64String(token);
        }
        catch (FormatException) { /* malformed token — ignore (last-writer-wins fallback) */ }
    }
}
