# Login & Security Review — G&R Enterprise ERP (2026-07-10)

_Authorized security test of the owner's own system. Method: black-box probing of live production (https://cms.mashayeikhconstruction.com) + full source review of the auth/login/authorization code. No production data or code was changed._

## Verdict: **STRONG — not hackable through the tested attack surface.**
Every classic login/auth attack I threw at it was already closed. There is **one real logic gap worth fixing** (M1, below) — it happens to match the "something feels off with login logic" instinct — plus a latent config item and a few defence-in-depth hardenings. No Critical/High exploit exists on prod today.

---

## What was PROVEN safe (live prod, black-box)
| Attack tried | Result |
|---|---|
| **User enumeration** (unknown user vs wrong password) | Identical response + identical timing — Turnstile gates before any credential check. Closed. |
| **Forgot-password enumeration** (real vs fake account) | Identical response — also Turnstile-gated. Closed. |
| **Forged `alg=none` "admin" JWT** | 401. Signature validation solid, no alg-none/confusion. |
| **Garbage / tampered token** | 401. |
| **Unauth access to protected APIs** (users, quotations, invoices, approvals, reports) | All 401. Fail-closed. |
| **Config-file theft** (appsettings.json, .Production.json, web.config, path traversal) | 401/404, no file contents leaked. |
| **CORS abuse** (evil origin) | No `Access-Control-Allow-Origin` reflected. |
| **HTTP verb tampering** on /login (GET/PUT/DELETE/TRACE) | 404/405 — only POST routed. |
| **Info leakage** (unmatched /api, malformed JSON) | JSON 404 / validation 400 — no stack traces, no ASP.NET version, no Server header. |

## What was PROVEN safe (authenticated, as a real low-privilege user)
| Attack tried | Result |
|---|---|
| Low-priv user **lists all users** | 403 |
| Low-priv user **creates a super-admin** | 403 |
| Low-priv user **edits role permissions** (grant self power) | 403 |
| Low-priv user **reads another user's record** (`/users/1`) | 403 |
| Low-priv **IDOR**: read/edit/delete an admin-owned quotation by id | 404 (scoped away) / 403 |

## Cryptography & session handling (code review — all solid)
- **Passwords:** PBKDF2-HMAC-SHA256, per-password salt, constant-time verify; no-reuse history checked correctly.
- **Reset tokens:** 256-bit CSPRNG, only the SHA-256 hash stored, 15-min expiry, **atomic single-use**, reset revokes all sessions + trusted devices.
- **Refresh tokens:** 64-byte CSPRNG, hashed at rest, **rotated on every use**, **reuse → whole family revoked**, per-user session cap, in an **HttpOnly + Secure + SameSite=Strict** cookie scoped to `/api/v1/auth` (JS can't read it; CSRF-safe).
- **OTP:** CSPRNG unbiased digits, only hashes stored, constant-time compare, per-challenge attempt cap → temp lock, single live challenge, resend doesn't reset the counter.
- **JWT:** issuer + audience + signing key + lifetime all validated, `ClockSkew=0`, 15-min access token, **prod boot-guard refuses to start on a missing/short/placeholder key**.
- **Login lockout:** 5 fails → 15-min lock, auto-unlock, admin unlock, reset on success.
- **Microsoft SSO:** id_token fully validated (signature via tenant JWKS over HTTPS, audience, pinned issuer, lifetime, nonce); anti-CSRF state in an encrypted HttpOnly cookie; token never in the URL.
- **Pipeline:** fail-closed fallback policy (unattributed endpoints require auth), forwarded-headers trust limited to loopback, full security-header set + CSP + HSTS.

---

## Findings worth acting on

### ✅ M1 — DEPLOYED TO PROD 2026-07-10 — "Must change password" is advisory only (no server-side gate)
**Fix applied:** tokens minted while a user still owes a password change now carry a `pwd_change_required` claim (`JwtTokenService`); a new `PasswordChangeGateMiddleware` (registered after auth in Program.cs) blocks every `/api` call from such a token except change-password / me / logout / security-config, returning **403 `{code:"password_change_required"}`**. The SPA (`app.js?v=55`) routes that 403 to the force-change screen as a backstop. **Tested end-to-end on dev:** admin reset → login carries the claim → GET /quotations & /projects = 403, /auth/me & logout = 200 → change-password succeeds → new token unflagged, works everywhere → old temp password is dead. No migration.

_Original finding:_
When an admin resets a user to a temporary password, the next login still returns a **full working access + refresh token**; the `mustChangePassword` flag is only shown to the web UI. Nothing forces the change, so **the temporary password keeps working indefinitely** and a user (or anyone who obtained that temp password) can call any authorized API directly, ignoring the prompt.
**Fix:** bake a `pwd_change_required` claim and add an authorization filter that rejects everything except change-password / me / logout until the password is changed (same idea for the OTP-verified session).

### 🟡 M2 — Seed super-admin password is committed in `appsettings.json` (latent)
`Seed:SuperAdminPassword = "ChangeMe!2026"`. Prod's admin password was already rotated, so this is **not active today** — but unlike the JWT key, there's no boot-guard forcing it to be overridden, so a rebuilt/fresh database would recreate `admin / ChangeMe!2026`.
**Fix:** move `Seed:*` to env/user-secrets and refuse to boot outside Development if it's still the placeholder (mirror the JWT-key guard), and/or seed the admin with `MustChangePassword=true` (needs M1 to be a real gate).

### 🟢 Hardening (defence-in-depth) — ✅ L1/L2/L3 + M2 DEPLOYED TO PROD 2026-07-10
- **L1 ✅ — Timing.** Login now runs a decoy PBKDF2 verify when the username is unknown, so the dominant "unknown vs wrong-password" timing tell is gone (dev delta dropped to ~50 ms of DB-write noise, from a full PBKDF2 gap; fully masked by Turnstile on prod anyway). `AuthController.Login`.
- **L2 ✅ — Rate limit.** Added a per-IP throttle on `/api/v1/auth/otp` (verify + resend), 20/min → **429** (tested). Login (30/min), forgot (5/15m), reset (20/15m) were already covered. Cloudflare edge rate-rule still recommended as an outer layer.
- **L3 ✅ — Algorithm pinned.** `ValidAlgorithms = HmacSha256` added to the token validation params. Forged `alg=none` still 401 (regression-tested).
- **M2 ✅ — Seed password.** The seeded super-admin is now created with `MustChangePassword=true`, so a fresh/rebuilt DB's `admin/ChangeMe!2026` is forced to rotate on first login (M1 gate blocks all access until then) — no more usable known-credential admin. Existing prod admin is untouched (seeder only runs for a new admin). Chose this over a hard boot-guard to avoid any risk of bricking prod on a config mismatch.
- **L4 — Claims baked in the 15-min token** (demote/disable lag ≤15 min) — left as the standard stateless-JWT tradeoff; add a SecurityStamp check only if instant revocation is ever needed.

---
_Companion to SECURITY_REVIEW.md (2026-07-10 stabilization audit) and Security_Test_Report.md (2026-07-07). This review focused specifically on login + auth per the owner's request. Recommended action order: M1 → L2 → L1/L3 → M2._
