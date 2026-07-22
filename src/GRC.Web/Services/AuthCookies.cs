using Microsoft.AspNetCore.Http;

namespace GRC.Web.Services;

/// <summary>
/// Central place for the refresh-token cookie, shared by the password and Microsoft sign-in flows so
/// login / refresh / logout all treat it identically.
///
/// The refresh token used to be returned in the JSON body and kept in <c>localStorage</c>, where any XSS
/// could read it and mint access tokens indefinitely (persistent account takeover). Storing it in an
/// <b>HttpOnly</b> cookie keeps it out of JavaScript's reach entirely. It is also <b>Secure</b> (over
/// HTTPS), <b>SameSite=Strict</b> (a cross-site page cannot cause it to be sent — CSRF-proof for the
/// refresh/logout endpoints), and scoped to <c>/api/v1/auth</c> so it never rides along on ordinary API
/// calls. The short-lived access token stays in the body (kept in memory/localStorage by the SPA).
/// </summary>
public static class AuthCookies
{
    public const string RefreshCookie = "grc_rt";
    private const string CookiePath = "/api/v1/auth";

    /// <summary>Writes the refresh token as an HttpOnly cookie whose lifetime matches the token.</summary>
    public static void SetRefresh(HttpResponse resp, string token, int days, bool isHttps)
    {
        resp.Cookies.Append(RefreshCookie, token, new CookieOptions
        {
            HttpOnly = true,
            Secure = isHttps,               // over HTTPS in prod; false on plain-http dev/localhost so it still works
            SameSite = SameSiteMode.Strict, // cross-site requests never carry it → CSRF-proof refresh/logout
            Path = CookiePath,
            Expires = DateTimeOffset.UtcNow.AddDays(days <= 0 ? 7 : days),
            IsEssential = true,             // exempt from cookie-consent gating (it's a security credential)
        });
    }

    /// <summary>Clears the refresh cookie (logout / dead session). Attributes must match the set call to delete reliably.</summary>
    public static void Clear(HttpResponse resp, bool isHttps)
    {
        resp.Cookies.Delete(RefreshCookie, new CookieOptions
        {
            HttpOnly = true,
            Secure = isHttps,
            SameSite = SameSiteMode.Strict,
            Path = CookiePath,
            IsEssential = true,
        });
    }

    /// <summary>Reads the refresh token: the cookie first, falling back to a request-body value.
    /// The body fallback exists only to migrate sessions created before the cookie model (old clients
    /// still POST the token) — the current SPA sends none.</summary>
    public static string Read(HttpRequest req, string? bodyFallback) =>
        req.Cookies.TryGetValue(RefreshCookie, out var c) && !string.IsNullOrWhiteSpace(c)
            ? c
            : (bodyFallback ?? string.Empty);

    // ── Remember-Me trusted-device cookie (login-OTP skip). Same hardening as the refresh cookie:
    //    HttpOnly + Secure + SameSite=Strict + auth-path-scoped. Holds only a random token whose hash
    //    is checked server-side — no user data. Lives longer (the configured Remember-Me days). ──
    public const string TrustedCookie = "grc_td";

    public static void SetTrusted(HttpResponse resp, string token, int days, bool isHttps)
    {
        resp.Cookies.Append(TrustedCookie, token, new CookieOptions
        {
            HttpOnly = true, Secure = isHttps, SameSite = SameSiteMode.Strict,
            Path = CookiePath, Expires = DateTimeOffset.UtcNow.AddDays(days <= 0 ? 7 : days), IsEssential = true,
        });
    }

    public static void ClearTrusted(HttpResponse resp, bool isHttps)
    {
        resp.Cookies.Delete(TrustedCookie, new CookieOptions
        {
            HttpOnly = true, Secure = isHttps, SameSite = SameSiteMode.Strict, Path = CookiePath, IsEssential = true,
        });
    }

    public static string? ReadTrusted(HttpRequest req) =>
        req.Cookies.TryGetValue(TrustedCookie, out var c) && !string.IsNullOrWhiteSpace(c) ? c : null;
}
