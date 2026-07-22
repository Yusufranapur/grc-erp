namespace GRC.Web.Services;

/// <summary>
/// Enforces "must change password" server-side (security finding M1). When an admin resets a user or seeds a
/// temporary password, the user's next token carries a <c>pwd_change_required</c> claim; this middleware then
/// blocks every request from that token EXCEPT the handful needed to actually change it (change-password, me,
/// logout, security-config) and static assets. Without this the flag was advisory only — the temp password
/// kept working and the user could call any API by ignoring the SPA prompt.
/// Returns 403 with a machine-readable <c>code</c> so the SPA can force the change-password screen.
/// </summary>
public sealed class PasswordChangeGateMiddleware
{
    private readonly RequestDelegate _next;
    public PasswordChangeGateMiddleware(RequestDelegate next) => _next = next;

    // The only API calls a must-change user may make until the password is changed.
    private static readonly HashSet<string> Allow = new(StringComparer.OrdinalIgnoreCase)
    {
        "/api/v1/auth/change-password",
        "/api/v1/auth/me",
        "/api/v1/auth/logout",
        "/api/v1/auth/security-config",
        // Mobile facade equivalents (Mobile App M1) — same minimal surface until the password is changed.
        "/api/mobile/v1/auth/change-password",
        "/api/mobile/v1/auth/me",
        "/api/mobile/v1/auth/logout",
    };

    public async Task Invoke(HttpContext ctx)
    {
        var user = ctx.User;
        if (user?.Identity?.IsAuthenticated == true
            && user.HasClaim("pwd_change_required", "true")
            && ctx.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
            && !Allow.Contains(ctx.Request.Path.Value ?? ""))
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            ctx.Response.ContentType = "application/problem+json";
            await ctx.Response.WriteAsync(
                "{\"title\":\"You must set a new password before continuing.\",\"status\":403,\"code\":\"password_change_required\"}");
            return;
        }
        await _next(ctx);
    }
}
