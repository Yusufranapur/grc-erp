using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace GRC.Web.Services;

/// <summary>
/// Turns database constraint violations that reach the pipeline into friendly 400/409 ProblemDetails instead of
/// a raw HTTP 500. App-layer InputGuards catch most bad input first; this is the safety net for anything that
/// slips through (a negative amount vs a CHECK constraint, a duplicate unique value, an FK conflict). Unexpected
/// exceptions still bubble to Serilog's request logger and return a generic 500 (no internals leaked).
/// </summary>
public sealed class DbExceptionMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<DbExceptionMiddleware> _log;
    public DbExceptionMiddleware(RequestDelegate next, ILogger<DbExceptionMiddleware> log) { _next = next; _log = log; }

    public async Task Invoke(HttpContext ctx)
    {
        try { await _next(ctx); }
        catch (DbUpdateException ex) when (!ctx.Response.HasStarted)
        {
            var (status, title) = Classify(ex);
            _log.LogWarning(ex, "DB constraint violation mapped to {Status} on {Path}", status, ctx.Request.Path);
            await WriteProblem(ctx, status, title);
        }
    }

    // SQL Server: 547 = CHECK/FK conflict, 2601/2627 = duplicate unique key.
    private static (int status, string title) Classify(DbUpdateException ex)
    {
        // Optimistic concurrency (RowVersion mismatch): someone saved this record after the caller loaded it.
        if (ex is DbUpdateConcurrencyException)
            return (409, "Someone else changed this record while you were editing it. Please reload to see the latest version, then reapply your changes.");
        var sqlNo = (ex.InnerException as Microsoft.Data.SqlClient.SqlException)?.Number ?? 0;
        var msg = ex.InnerException?.Message ?? ex.Message;
        if (sqlNo is 2601 or 2627)
            return (409, "A record with the same value already exists. Please use a unique value.");
        if (sqlNo == 547)
        {
            if (msg.Contains("CHECK", StringComparison.OrdinalIgnoreCase))
                return (400, "A value is outside the allowed range (for example a negative amount or quantity). Please correct it and try again.");
            if (msg.Contains("REFERENCE", StringComparison.OrdinalIgnoreCase) || msg.Contains("FOREIGN KEY", StringComparison.OrdinalIgnoreCase))
                return (409, "This action conflicts with related records — a referenced item is missing, or this record is still linked to others and cannot be changed or removed.");
        }
        return (409, "The change could not be saved because it conflicts with existing data. Please review and try again.");
    }

    private static async Task WriteProblem(HttpContext ctx, int status, string title)
    {
        ctx.Response.Clear();
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/problem+json";
        await ctx.Response.WriteAsync(JsonSerializer.Serialize(new { type = "about:blank", title, status }));
    }
}
