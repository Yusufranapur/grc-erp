using GRC.Application.Abstractions;
using GRC.Domain.Entities;

namespace GRC.Web.Services;

/// <summary>
/// Central audit for data leaving the system: PDF renders (…/pdf), report exports (…/xlsx) and stored-file
/// downloads (…/download) get one AuditLog row each — who pulled what, from where. One middleware covers
/// every current and future endpoint that follows the route conventions, so nothing has to remember to log.
/// Best-effort by design: a failed audit write never breaks the download the user already received.
/// (List "Export" buttons build CSV client-side from data the list API already served — no server event exists.)
/// </summary>
public sealed class EgressAuditMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<EgressAuditMiddleware> _log;
    public EgressAuditMiddleware(RequestDelegate next, ILogger<EgressAuditMiddleware> log) { _next = next; _log = log; }

    public async Task Invoke(HttpContext ctx, IAppDbContext db, ICurrentUser user, IClientContext client)
    {
        await _next(ctx);

        if (!HttpMethods.IsGet(ctx.Request.Method) || ctx.Response.StatusCode is < 200 or >= 300) return;
        var path = ctx.Request.Path.Value ?? "";
        var kind = path.EndsWith("/pdf", StringComparison.OrdinalIgnoreCase) ? "PdfRender"
                 : path.EndsWith("/xlsx", StringComparison.OrdinalIgnoreCase) ? "XlsxExport"
                 : path.EndsWith("/download", StringComparison.OrdinalIgnoreCase) ? "FileDownload"
                 : null;
        if (kind is null) return;

        try
        {
            // /api/v1/{module}/{id}/pdf → module + id; /api/v1/reports/{key}/xlsx → module reports + key.
            var parts = path.Trim('/').Split('/');
            var module = parts.Length >= 3 ? parts[2] : "unknown";
            var entityId = parts.Length >= 4 ? parts[3] : "";
            db.Set<AuditLog>().Add(new AuditLog
            {
                UserId = user.UserId, Module = "Egress", Action = kind,
                EntityType = module, EntityId = entityId, WhenUtc = DateTime.UtcNow,
                AfterJson = ctx.Request.QueryString.HasValue ? $"{{\"query\":\"{ctx.Request.QueryString.Value!.Replace("\"", "'")}\"}}" : null,
                IpAddress = client.IpAddress, UserAgent = client.UserAgent,
            });
            await db.SaveChangesAsync(ctx.RequestAborted);
        }
        catch (Exception ex) { _log.LogWarning(ex, "Egress audit write failed for {Path}", path); }
    }
}
