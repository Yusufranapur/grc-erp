using Microsoft.AspNetCore.Mvc.Filters;

namespace GRC.Web.Authorization;

/// <summary>
/// Global guard (pentest G3): clamps any action argument named "pageSize" to a sane maximum so a caller cannot
/// request pageSize=999999999 and force the server to materialize an entire table (resource exhaustion +
/// excessive data exposure). Applied to every controller action via MVC options — no per-endpoint change needed.
/// A non-positive value falls back to the endpoint's own default (left untouched here).
/// </summary>
public sealed class PageSizeClampFilter : IActionFilter
{
    public const int MaxPageSize = 200;

    public void OnActionExecuting(ActionExecutingContext context)
    {
        if (context.ActionArguments.TryGetValue("pageSize", out var raw) && raw is int ps && ps > MaxPageSize)
            context.ActionArguments["pageSize"] = MaxPageSize;
    }

    public void OnActionExecuted(ActionExecutedContext context) { }
}
