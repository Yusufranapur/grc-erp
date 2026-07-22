# G&R Enterprise ERP — Security Test Report

**Date:** 2026-07-07 · **Target:** production (`https://cms.mashayeikhconstruction.com` + origin `http://localhost:8081`)
**Type:** non-destructive black-box runtime probes + security-config code review. No brute-forcing, no data mutation, no DoS. Authorized test of the owner's own system.

---

## Verdict

**Posture is strong.** No critical or high-severity issues found. The application's core defenses (authentication, authorization, login protection, secret handling, transport) are well-implemented and verified live. The findings below are **defense-in-depth hardening** — 2 medium, 4 low/informational. Nothing here is an active breach path on its own.

---

## ✅ Controls verified working

| # | Control | Evidence |
|---|---|---|
| 1 | **Fail-closed authorization** — every endpoint without explicit `[AllowAnonymous]` requires auth (`FallbackPolicy = RequireAuthenticatedUser`) | `/api/v1/users,/projects,/invoices,/roles,/activity/feed` all → **401** unauthenticated |
| 2 | **JWT hardening** — validates issuer, audience, signing key, lifetime; `ClockSkew = 0`; **fail-fast refusal to boot on a weak/placeholder key** | `Program.cs` JwtBearer + startup guard |
| 3 | **Login brute-force protection** — Turnstile enforced **before** password check (`captchaAlways`), 30/min/IP rate limit, 5-fail account lockout | Login attempt → `400 {captchaRequired:true}` before any credential check |
| 4 | **No user enumeration** — generic response; captcha gate fires before the username is even evaluated | Nonexistent user → identical `400 "Please complete the security check."` |
| 5 | **CORS locked down** — wide-open only in Development; production restricts to `Cors:AllowedOrigins` (empty ⇒ same-origin only) | `Program.cs`; SPA is same-origin |
| 6 | **Forwarded-headers anti-spoof** — trusts `X-Forwarded-For/Proto` only from loopback (the local tunnel), `KnownNetworks/KnownProxies` cleared | `Program.cs` `UseForwardedHeaders` |
| 7 | **Swagger/API docs disabled in production** (Development-only) | `/swagger/*` not served (only the SPA fallback responds) |
| 8 | **Secrets not downloadable** — `appsettings.Production.json`, `GRC.Web.dll`, `.pdb` → 401, `web.config` → 404 | direct GETs return no content |
| 9 | **Path traversal blocked** | `/..%2f..%2fweb.config` → **403** |
| 10 | **Transport** — HSTS (`max-age=15552000`) + `X-Content-Type-Options: nosniff` at the edge; HTTPS forced; origin IP/stack hidden (`Server: cloudflare`, no inbound ports) | edge headers |
| 11 | **Misc** — `X-Powered-By` removed; audit log append-only (immutability trigger); 50 MB upload cap; Microsoft-OIDC state cookie is `HttpOnly`+`Secure`+`SameSite=Lax` | code + headers |

> **Note on false alarms:** initial probes showed `200` for `/logs/stdout`, `/.git/config`, `/api/v1/platform/company`, and `/api/v1/audit`. Content-type inspection confirmed **all return the SPA `index.html` (the catch-all fallback), not real files or data** — these are **not** exposures.

---

## ⚠️ Findings

### M1 — Missing security response headers (Medium) — ✅ FIXED & DEPLOYED 2026-07-07
The origin app sets **no** security headers. Cloudflare adds HSTS + `nosniff`, but **`Content-Security-Policy`, `X-Frame-Options` (frame-ancestors), `Referrer-Policy`, and `Permissions-Policy` are absent everywhere.**
- **Impact:** the ERP can be embedded in an `<iframe>` on a malicious site → **clickjacking**; no CSP means weaker defense-in-depth against XSS; referrer/permissions leakage.
- **Fix (recommended):** add a small response-headers middleware in `Program.cs` (applies at the origin regardless of Cloudflare):
  - `X-Frame-Options: DENY` (+ CSP `frame-ancestors 'none'`)
  - `Content-Security-Policy` (start report-only to avoid breaking the SPA, then enforce)
  - `Referrer-Policy: strict-origin-when-cross-origin`
  - `Permissions-Policy: geolocation=(), camera=(), microphone=()`
  - `X-Content-Type-Options: nosniff` (also at origin, not just edge)
- **Effort:** ~15 lines, one C# middleware. CSP needs light tuning for the Turnstile/Chart.js/inline-style usage.
- **✅ RESOLUTION (2026-07-07):** Added a security-headers middleware in `Program.cs` (runs before static files, applies to every response). Now live at origin **and** edge: `X-Frame-Options: DENY`, `X-Content-Type-Options: nosniff`, `Referrer-Policy: strict-origin-when-cross-origin`, `Permissions-Policy: geolocation=(), camera=(), microphone=(), payment=()`, and a `Content-Security-Policy` (`default-src 'self'`; scripts/styles `'self' 'unsafe-inline'`; `img-src 'self' data: blob:`; Turnstile allow-listed in `script-src`/`connect-src`/`frame-src`; **`frame-ancestors 'none'`** kills clickjacking; `object-src 'none'`; `base-uri 'self'`; `form-action 'self'`). `'unsafe-inline'` retained because the SPA uses inline handlers/styles — removing it is future work (would need to refactor inline `onclick`/`style=`). **Tested on dev with Turnstile enabled (CF test keys): login widget renders + full login succeeds + all 6 dashboards + Users/Quotations/Clients/Settings swept — zero CSP violations. Verified on prod: headers present origin+edge, prod login page loads Turnstile under CSP with no violations, protected endpoints still 401.**

### M2 — Access + refresh tokens stored in `localStorage` (Medium) — ✅ FIXED & DEPLOYED 2026-07-07
`app.js` keeps **both** the JWT access token and the long-lived **refresh token** in `localStorage`.
- **Impact:** any successful XSS could read both and achieve **persistent account takeover** (the refresh token re-mints access indefinitely). `localStorage` is readable by any script on the page.
- **Mitigating factors:** prior audits fixed known XSS sinks and the app escapes output; but with **no CSP** (M1) the XSS blast radius is larger.
- **Fix (recommended):** move the **refresh token** to an `HttpOnly` + `Secure` + `SameSite=Strict/Lax` cookie so scripts can't read it (add CSRF protection on the refresh endpoint). Access token in memory/`localStorage` is the common trade-off; the refresh token is the one worth protecting. This is a non-trivial change (backend + frontend) — plan it, don't rush it.
- **✅ RESOLUTION (2026-07-07):** The refresh token now lives ONLY in an `HttpOnly` + `Secure`(https) + **`SameSite=Strict`** cookie (`grc_rt`, `Path=/api/v1/auth`), never in the JSON body or `localStorage` — so XSS can no longer read it. SameSite=Strict makes the refresh/logout endpoints CSRF-proof (a cross-site page can't cause the cookie to be sent). Shared `AuthCookies` helper; `AuthController` login/refresh/change-password set the cookie & drop `refreshToken` from the body, refresh reads it from the cookie (body fallback only to **migrate** pre-cookie sessions) & clears it on any dead-session 401, logout clears it; mirrored in `MicrosoftAuthController.Exchange`. The SPA keeps only the short-lived access token + a non-sensitive `grc.sess` hint; a one-time boot migration moves any old `localStorage` refresh token into the cookie so **existing users are not forced to re-login**. `app.js?v=46`. **Tested on dev:** login sets HttpOnly cookie (invisible to JS) with no `refreshToken` in body/LS; cookie-based silent refresh recovers an expired access token without re-login; logout clears the cookie + revokes server-side (post-logout refresh → 401); legacy token migrates & is deleted. Caught & fixed a model-validation bug (empty `{}` body). **Verified on prod:** `/auth/refresh` with no cookie → 401 (not the pre-fix 400), logout → 204, `app.js?v=46` no longer writes the refresh token to `localStorage`, protected 401 / public 200. DLL backup `_dllbackup_m2_20260707_124140`.

### L1 — Logo-kit README publicly served (Low) — ✅ FIXED & DEPLOYED 2026-07-07
`/images/brand/README.txt` returned real content (the brand asset guide: palette hex, typeface, usage). Low sensitivity, but it needn't ship. **Fix:** delete `wwwroot/images/brand/README.txt` (and optionally the unused SVGs) from the deployed app.
- **✅ RESOLUTION (2026-07-07):** Removed `README.txt` **and** the unused `.svg` logo sources — including the publish-generated pre-compressed `.br`/`.gz` variants (those are directly fetchable, so leaving them would still leak the content) — from both source `wwwroot` and prod. Verified on prod: `README.txt`, `README.txt.br`, `*.svg`, `*.svg.gz` all → 401 (no longer serve real content); the referenced PNG logos still serve `200 image/png`. Static-only, no build/restart. Only PNG logos remain in `wwwroot/images/brand/`.

### L2 — Unmatched `/api/v1/*` routes return the SPA (Informational) — ✅ FIXED & DEPLOYED 2026-07-07
Unknown API paths fell through to the SPA fallback and returned `200 text/html (index.html)` instead of `404`. Not a vulnerability (real endpoints are protected), but API clients got HTML for bad routes. **Fix:** scope the fallback to exclude `/api`, returning a proper JSON 404.
- **✅ RESOLUTION:** Added `app.MapFallback("api/{**rest}", … 404 JSON).AllowAnonymous()` before the SPA file fallback in `Program.cs`. Verified on prod: `/api/v1/thisdoesnotexist` → **404 `application/json`** (origin + through the tunnel); real routes and the SPA shell unaffected.

### L3 — Origin discloses `Server: Microsoft-IIS/10.0` (Low) — ✅ FIXED & DEPLOYED 2026-07-07
Hidden at the Cloudflare edge (public sees `Server: cloudflare`), so this only mattered if the origin were reached directly. **Fix:** remove the IIS server header.
- **✅ RESOLUTION:** Added `removeServerHeader="true"` to `<requestFiltering>` in `web.config`. Verified on prod: the origin `Server` header is now **empty/removed**.

### L4 — HSTS lacks `includeSubDomains` / `preload` (Low) — ⚠️ PARTIAL (edge is a Cloudflare-dashboard setting)
Edge HSTS is 180 days without `includeSubDomains`/`preload`.
- **✅ DONE in code:** the origin now emits `Strict-Transport-Security: max-age=31536000` (1 yr) over HTTPS (defense-in-depth for direct-origin access).
- **⚠️ Empirically confirmed on prod:** **Cloudflare overrides the origin HSTS** — the public edge still returns `max-age=15552000` (Cloudflare's own). So the effective public HSTS is controlled at Cloudflare, not the origin. A 6-month HSTS is already a solid, standard value.
- **Remaining (user action, deliberate):** to add `includeSubDomains` + `preload` (a semi-permanent, domain-wide commitment), enable them in the **Cloudflare dashboard → SSL/TLS → Edge Certificates → HSTS** — only once every subdomain is confirmed HTTPS-only. Intentionally NOT forced from code.

---

## Recommended remediation order
1. **M1 (security headers)** — quick, high value, closes clickjacking. Do first (dev → test the SPA still works, especially CSP → deploy).
2. **L1 (remove README)** — trivial, bundle with M1.
3. **M2 (refresh-token cookie)** — schedule as a planned change; biggest effort, needs CSRF handling.
4. **L2/L3/L4** — optional polish.

## Test scope / limitations
- Non-destructive only: no credential brute-force (would lock real accounts / pollute audit), no injection payloads against prod data, no load/DoS.
- Injection resistance (SQLi via EF parameterization, output escaping) was assessed by **code review + prior audits** (see `SYSTEM_AUDIT_2026-07-02.md`, `System_Bug_Report.md`), not by live payloads on production.
- This complements — does not replace — the earlier deep code audits (banking-grade RBAC, 116-agent system audit, stabilization batch).

*Generated 2026-07-07 from live runtime probes + source review.*
