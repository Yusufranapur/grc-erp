using System.Text.Json;
using GRC.Application.Abstractions;
using GRC.Application.Common;
using GRC.Domain.Common;
using GRC.Domain.Entities;
using GRC.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace GRC.Web.Controllers;

// ───────────────────────── Sign in with Microsoft (Entra ID / Azure AD, OIDC) ─────────────────────────
// Opt-in federated login that lives ALONGSIDE username/password. Microsoft runs the sign-in (including
// Authenticator number-matching MFA when the tenant enforces it); we then match the verified email to an
// existing ERP user and mint the app's own JWT + refresh token — so downstream RBAC is unchanged.
// All endpoints are anonymous by necessity (the user has no session yet).
[ApiController]
[Route("api/v1/auth/microsoft")]
[AllowAnonymous]
public class MicrosoftAuthController : ControllerBase
{
    private readonly IMicrosoftAuthService _ms;
    private readonly IAppDbContext _db;
    private readonly IJwtTokenService _jwt;
    private readonly IRefreshTokenService _refresh;
    private readonly IDataProtectionProvider _dp;
    private readonly IMemoryCache _cache;
    private readonly int _refreshDays;

    public MicrosoftAuthController(IMicrosoftAuthService ms, IAppDbContext db, IJwtTokenService jwt,
        IRefreshTokenService refresh, IDataProtectionProvider dp, IMemoryCache cache, IOptions<JwtSettings> jwtOpts)
    { _ms = ms; _db = db; _jwt = jwt; _refresh = refresh; _dp = dp; _cache = cache; _refreshDays = jwtOpts.Value.RefreshTokenDays; }

    private const string StateCookie = "grc_msauth";
    private const string CookiePath = "/api/v1/auth/microsoft";
    private string? Ip() => HttpContext.Connection.RemoteIpAddress?.ToString();
    private string CallbackUri() => $"{Request.Scheme}://{Request.Host}{CookiePath}/callback";
    private IDataProtector Protector() => _dp.CreateProtector("GRC.MicrosoftAuth.v1");
    private static IActionResult ToLogin(string hash) => new RedirectResult("/#" + hash);
    private static string Err(string msg) => "msautherror=" + Uri.EscapeDataString(msg);

    private sealed record StateData(string State, string Nonce, string Redirect);
    private sealed record SessionPayload(string Token, DateTime ExpiresUtc, string Refresh, long UserId,
        string UserName, string FullName, string? Email, bool IsSuperAdmin, List<string> Roles, List<string> Permissions);
    public record ExchangeRequest(string? Code);

    /// <summary>SPA calls this on the login screen to decide whether to show the "Sign in with Microsoft" button.</summary>
    [HttpGet("status")]
    public async Task<IActionResult> Status(CancellationToken ct) => Ok(new { enabled = await _ms.IsEnabledAsync(ct) });

    /// <summary>Begin the flow: stash an anti-forgery state+nonce in a short-lived protected cookie, then bounce to Microsoft.</summary>
    [HttpGet("start")]
    public async Task<IActionResult> Start(CancellationToken ct)
    {
        var state = Guid.NewGuid().ToString("N");
        var nonce = Guid.NewGuid().ToString("N");
        var redirect = CallbackUri();
        var url = await _ms.BuildAuthorizeUrlAsync(redirect, state, nonce, ct);
        if (url is null) return ToLogin(Err("Microsoft sign-in is not enabled."));
        var payload = Protector().Protect(JsonSerializer.Serialize(new StateData(state, nonce, redirect)));
        Response.Cookies.Append(StateCookie, payload, new CookieOptions
        {
            HttpOnly = true, Secure = Request.IsHttps, SameSite = SameSiteMode.Lax,
            MaxAge = TimeSpan.FromMinutes(10), Path = CookiePath,
        });
        return Redirect(url);
    }

    /// <summary>Microsoft redirects here with an auth code; validate everything and hand the SPA a one-time handoff code.</summary>
    [HttpGet("callback")]
    public async Task<IActionResult> Callback([FromQuery] string? code, [FromQuery] string? state,
        [FromQuery] string? error, [FromQuery(Name = "error_description")] string? errorDescription, CancellationToken ct)
    {
        var raw = Request.Cookies[StateCookie];
        Response.Cookies.Delete(StateCookie, new CookieOptions { Path = CookiePath });

        if (!string.IsNullOrEmpty(error))
            return ToLogin(Err(string.IsNullOrWhiteSpace(errorDescription) ? error : errorDescription!));

        StateData? sd = null;
        try { if (!string.IsNullOrEmpty(raw)) sd = JsonSerializer.Deserialize<StateData>(Protector().Unprotect(raw)); }
        catch { /* tampered/expired cookie → treated as no state below */ }
        if (sd is null || string.IsNullOrEmpty(code) || !string.Equals(state, sd.State, StringComparison.Ordinal))
            return ToLogin(Err("Your Microsoft sign-in session expired. Please try again."));

        var info = await _ms.ExchangeAndValidateAsync(code!, sd.Redirect, sd.Nonce, ct);
        if (info is null) return ToLogin(Err("Microsoft sign-in could not be verified. Please try again."));

        var email = !string.IsNullOrWhiteSpace(info.Email) ? info.Email : info.Upn;
        if (string.IsNullOrWhiteSpace(email))
            return ToLogin(Err("Your Microsoft account did not return an email address to match."));

        var user = await LoadUserByEmailAsync(email!, ct);
        if (user is null || user.Status == UserStatus.Disabled)
            return ToLogin(Err($"No active ERP account is linked to {email}. Ask an administrator to set your user's email to your Microsoft address."));

        var (roles, permissions) = Principal(user);
        var (token, expiresUtc) = _jwt.CreateAccessToken(user, roles, permissions);
        user.LastLoginUtc = DateTime.UtcNow;
        if (user.FailedLoginCount != 0 || user.LockedUntilUtc != null) { user.FailedLoginCount = 0; user.LockedUntilUtc = null; }
        await _db.SaveChangesAsync(ct);
        _db.Set<AuditLog>().Add(new AuditLog
        {
            UserId = user.Id, Module = "Auth", Action = "LoginMicrosoft", EntityType = "User", EntityId = user.Id.ToString(),
            WhenUtc = DateTime.UtcNow, IpAddress = Ip(), UserAgent = Request.Headers.UserAgent.ToString(),
        });
        await _db.SaveChangesAsync(ct);
        var refreshToken = await _refresh.IssueAsync(user.Id, Ip(), ct);

        // Don't put the JWT in the URL — hand back a single-use code the SPA immediately exchanges for the tokens.
        var handoff = Guid.NewGuid().ToString("N");
        _cache.Set("msauth:" + handoff,
            new SessionPayload(token, expiresUtc, refreshToken, user.Id, user.UserName, user.FullName, user.Email, user.IsSuperAdmin, roles, permissions),
            TimeSpan.FromMinutes(2));
        return ToLogin("msauth=" + handoff);
    }

    /// <summary>SPA redeems the one-time handoff code for the real token pair (single use, 2-minute TTL).</summary>
    [HttpPost("exchange")]
    public IActionResult Exchange([FromBody] ExchangeRequest req)
    {
        if (string.IsNullOrWhiteSpace(req?.Code) || !_cache.TryGetValue("msauth:" + req!.Code, out SessionPayload? s) || s is null)
            return Unauthorized(new ProblemDetails { Title = "This Microsoft sign-in link has expired. Please sign in again.", Status = 401 });
        _cache.Remove("msauth:" + req.Code); // single use
        // Refresh token goes into the HttpOnly cookie (same model as password login), not the JSON body.
        AuthCookies.SetRefresh(Response, s.Refresh, _refreshDays, Request.IsHttps);
        return Ok(new
        {
            accessToken = s.Token,
            expiresUtc = s.ExpiresUtc,
            user = new { id = s.UserId, userName = s.UserName, fullName = s.FullName, email = s.Email, isSuperAdmin = s.IsSuperAdmin, roles = s.Roles, permissions = s.Permissions },
        });
    }

    private Task<User?> LoadUserByEmailAsync(string email, CancellationToken ct) =>
        _db.Set<User>()
            .Include(u => u.UserRoles).ThenInclude(ur => ur.Role!)
                .ThenInclude(r => r.RolePermissions).ThenInclude(rp => rp.Permission!)
            .FirstOrDefaultAsync(u => u.Email == email, ct); // SQL Server default collation is case-insensitive

    private static (List<string> roles, List<string> permissions) Principal(User user)
    {
        var roles = user.UserRoles.Where(ur => ur.Role != null).Select(ur => ur.Role!.Name).Distinct().ToList();
        var permissions = user.UserRoles.Where(ur => ur.Role != null)
            .SelectMany(ur => ur.Role!.RolePermissions)
            .Where(rp => rp.Level != PermissionAction.NoAccess && rp.Permission != null)
            .Select(rp => rp.Permission!.Code).Distinct().ToList();
        return (roles, permissions);
    }
}
