# SECURITY_FINDINGS — OWASP-lens review
_G&R Enterprise ERP V2.1 · QA 2026-07-12 · defensive review of the owner's own system. No exploit run against production; findings from source review + authenticated dev probes._

**Overall: strong.** No unauthenticated data exposure, no SQL injection, no path traversal, no critical auth flaw on the default (username/password + optional OTP) configuration. The auth/token/crypto foundations are notably well-built. The items below are one conditional-high (only if a specific disabled feature is turned on unsafely), a handful of authorization scope leaks (shared with RBAC), and defense-in-depth hardening.

Severity: 🟠 High · 🟡 Medium · 🟢 Low · ℹ️ Info

---

## 🟠 HIGH (conditional)

### S-1 · Microsoft SSO multi-tenant trusts an unverified `email` claim — **[code]** · OWASP A07
`MicrosoftAuthService.cs:49,120-134` + `MicrosoftAuthController.cs:97`. When `MicrosoftTenantId` is blank the tenant defaults to `"organizations"` (multi-tenant): the issuer validator then accepts **any** Microsoft tenant, and the only account match is `email == u.Email`. An attacker who registers their own Azure AD tenant can mint an id_token whose `email` equals a victim's ERP email → **full account takeover**.
- **Conditional:** only exploitable if MS sign-in is enabled AND tenant is left blank. Single-tenant (GUID) config pins the issuer and is safe. MS sign-in currently ships **OFF**.
- **Fix before enabling:** require a single-tenant GUID, or verify `tid` against an allow-list and require `email_verified`.

---

## 🟠 HIGH (authorization — cross-referenced from RBAC/reports review)

### S-2 · Estimation PDF IDOR — cross-scope leak of internal costing — **[confirmed by code]** · A01
`DocumentPdfController.cs:41-49` enforces only `Estimation.Read` + internal-docs; it does **not** apply sales scope (no `ISalesScope`/`CanSeeBoqAsync`). Any Estimation.Read + InternalDocs holder can pull the unit-cost/margin PDF of **any** estimation by id, though the JSON view of the same record is owner-scoped. → Add the sales-scope check to the PDF endpoint. (Also tracked as H-10 in RBAC terms.)

### S-3 · Two BI reports over-share vs their module gate — **[confirmed]** · A01
quotation-margins and custody-summary/ledger treat `Module.Read` as privileged and return the full register, leaking colleagues' margins / all custody balances (see LOGIC_ISSUES H-2). Authorization-relevant: it's an intra-app confidentiality break for non-privileged authenticated users.

---

## 🟡 MEDIUM

### S-4 · `ApprovalEngine.cs:61` NRE is also a availability issue · A05/Resilience
The unbanded-amount crash (C-1) means a document above the top matrix band cannot be routed. Beyond the workflow break, it's a fail-**open**-shaped risk: the "never let the largest amounts fall through" control crashes instead of enforcing the manager step. Treat as security-adjacent (largest-value approvals are exactly what must not slip). Fixed by C-1.

---

## 🟢 LOW / defense-in-depth

- **S-5** Login enumerates disabled/locked accounts (distinct messages) while unknown/wrong-password are generic (`AuthController.cs:158-172`). Partial username disclosure. A07.
- **S-6** External-share viewer password is single-round unsalted SHA-256 (min 4 chars) (`ShareController.cs:103`). Online guessing capped at 10 tries; offline risk only if the table leaks. Low blast radius (view-only client PDFs). A02. → PBKDF2/bcrypt + longer min.
- **S-7** OTP `ChallengeToken` uses `Guid.NewGuid()` not a CSPRNG (`LoginOtpService.cs:113`). Negligible given the CSPRNG numeric code + attempt/IP caps, but should use `RandomNumberGenerator`. A02.
- **S-8** CSP `script-src` includes `'unsafe-inline'` (`Program.cs:256`) — required by the SPA's inline handlers, so XSS defense-in-depth is reduced. Server-rendered pages do HTML-encode. A05.
- **ℹ️ S-9** Per-account lockout (5 tries/15 min) enables targeted lockout DoS on a known username — standard trade-off, offset by post-threshold Turnstile.

---

## ✅ Verified strong (do not regress)

- **No SQL injection** — zero `FromSqlRaw`/`ExecuteSqlRaw`; all EF LINQ parameterized.
- **No path traversal** — document uploads stored as DB bytes, `Path.GetFileName`, download by id with project-scope + uploader/admin gate; executable extensions denylisted.
- **CSV/formula injection** — export paths prefix `=+-@`-leading cells with `'` and quote-escape.
- **Refresh token** — SHA-256 at rest, rotation with reuse-detection→family revoke, atomic claim, per-user cap; `grc_rt` cookie HttpOnly + Secure(prod) + SameSite=Strict + path-scoped.
- **Password reset** — 256-bit CSPRNG, hashed, 15-min, single-use, anti-enumeration, Turnstile + rate limit, revokes sessions/devices on success.
- **Password policy** — PBKDF2 (ASP.NET PasswordHasher), history no-reuse, denylist, complexity.
- **JWT** — issuer/audience/lifetime/key validated, `ClockSkew=Zero`, HS256 pinned (anti alg-confusion), prod fail-fast on weak/placeholder key.
- **SecretCipher** — AES-256-GCM for SMTP password, versioned prefix, fails closed.
- **Fail-closed authorization** — global `FallbackPolicy = RequireAuthenticatedUser`; `[AllowAnonymous]` limited to exactly the intended set (auth/OTP/refresh/logout/forgot/reset, MS-auth, share viewer, QR verify, health, push-config). No stray public endpoints.
- **Forced password change** enforced server-side by middleware, not advisory.
- **Turnstile** verified server-side, fail-closed, risk-based.
- **Secrets** — committed JWT key is dev-only placeholder (prod guard blocks it); seed admin password neutralized by MustChangePassword; connection string uses Windows auth.

---

## OWASP Top-10 posture

| | Status |
|---|---|
| A01 Broken Access Control | ⚠️ S-2/S-3 scope leaks; otherwise scoped + fail-closed |
| A02 Cryptographic Failures | 🟢 S-6/S-7 minor; core crypto strong |
| A03 Injection | ✅ none found |
| A04 Insecure Design | ✅ maker-checker, SoD, gates |
| A05 Security Misconfiguration | 🟢 S-8 CSP inline; headers/HSTS present |
| A06 Vulnerable Components | ✅ current .NET 9 stack (dependency scan not in scope) |
| A07 Auth Failures | ⚠️ S-1 conditional (disabled feature); base auth strong |
| A08 Integrity Failures | ✅ signed JWT, audit trail |
| A09 Logging/Monitoring | ✅ append-only audit + egress audit + Serilog |
| A10 SSRF | ✅ no server-side fetch of user URLs |
