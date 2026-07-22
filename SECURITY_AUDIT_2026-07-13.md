# G&R Enterprise ERP — Comprehensive Security Audit & Hardening Report
**Date:** 2026-07-13 · **Scope:** entire codebase, database, API, auth, RBAC, infrastructure · **Method:** 5 parallel code-audit agents + live black-box probes (prod edge) + authenticated authorization probes (dev, identical code) · **Constraint:** zero disruption to active production users.

> No production secrets are printed in this report — only the *type* and *location* of each.

---

## Executive summary

**Overall posture: STRONG.** This is a mature, defense-in-depth codebase. The audit found **no critical vulnerability**, **no anonymous data exposure**, **no privilege-escalation path**, **no SQL injection**, **no mass-assignment/over-posting**, and **no IDOR on any mutating or financial endpoint**. Server-side authority over money, RBAC enforcement, and the append-only audit trail are all correctly implemented.

The findings are concentrated in: (a) two **read-only cross-scope data leaks** in quotation/BOQ costing helpers, (b) **two admin-configured secrets stored in plaintext** at rest (inconsistent with the already-encrypted ones), (c) **file-upload markup filtering**, and (d) **deployed-config hardening drift** (web.config reverted to the publish default).

**Fixed on dev this session (verified):** the 2 cross-scope leaks, both plaintext secrets, upload hardening, `/verify` rate-limit, 3 minor XSS escapes.
**Requires your approval (prod change):** deploy the fix batch; re-apply the hardened `web.config`; (optional, disruptive) rotate the JWT signing key.

---

## Findings by risk level

### CRITICAL — none.

### HIGH
| ID | Area | Finding | Status |
|----|------|---------|--------|
| H-1 | Frontend token | JWT **access token persisted in `localStorage`** (XSS-stealable). Mitigated by: httpOnly refresh cookie, 15-min token life, 30-min idle logout, strong CSP, consistent output escaping. | **Recommended** (memory-only refactor) — deferred: meaningful change, staged for a careful follow-up, not a same-day hotfix. |

### MEDIUM
| ID | Area | Finding | Status |
|----|------|---------|--------|
| M-1 | RBAC / Quotations | `GET quotations/boq-lines/{boqId}` and `POST from-boq/{boqId}` returned **internal estimation unit-costs** with only a module-Read/Create permission — no per-BOQ scope check. A sales user could enumerate `boqId` to read another owner's costing/margins. | **FIXED (dev)** — added `_scope.CanSeeBoqAsync` guard; out-of-scope now 404 (verified). |
| M-2 | RBAC / Quotations+BOQ | `{id}/revisions` on Quotations and BOQ gated on **existence only**, not visibility — revision snapshots carry full line pricing. | **FIXED (dev)** — gated like the parent record; out-of-scope now 404 (verified). |
| M-3 | Secrets at rest | **Microsoft OAuth client secret** stored **plaintext** in the DB (inconsistent with encrypted SMTP/UPayments). | **FIXED (dev)** — now AES-GCM encrypted on write, decrypted on read (legacy plaintext passes through). |
| M-4 | Secrets at rest | **Cloudflare Turnstile secret key** stored **plaintext** in the DB. | **FIXED (dev)** — encrypted at rest, same pattern. |
| M-5 | File upload | Executable deny-list did not block **`.html/.svg/.xml/...`** (stored-XSS vector if ever previewed inline). Partially mitigated (served as `attachment`). | **FIXED (dev)** — added markup extensions to deny-list + downgrade renderable content-types to `octet-stream` on download. |
| M-6 | Config drift | Deployed `app\web.config` reverted to the **un-hardened publish default**: `ASPNETCORE_ENVIRONMENT=Production` not pinned, `Server` header not stripped, request cap absent. Currently safe (ASP.NET defaults to Production) but fragile. | **Staged** — re-apply hardened template; **needs prod approval** (triggers app recycle). |
| M-7 | Secrets on disk | Base `app\appsettings.json` in the prod folder still carries the **dev placeholder JWT key + dev DB name** (overridden by `appsettings.Production.json`; safe only while env=Production). Prod `Jwt:Key` and `Seed:SuperAdminPassword` live in a config file in the `deploy\` source folder. | **Recommended** — move `Jwt__Key` to an app-pool env var; blank seed password post-rotation; rotate key (see below). |

### LOW
| ID | Area | Finding | Status |
|----|------|---------|--------|
| L-1 | API | Anonymous QR `/verify` not rate-limited → doc-number/status enumeration. | **FIXED (dev)** — 20/min per-IP partition added. |
| L-2 | XSS | 3 raw HTML sinks not escaped (`crud.js` PDF-template error box, `hub.js` costType + roleOnProject). | **FIXED (dev)** — `G.esc()` applied. |
| L-3 | Audit | Audit rows written best-effort **after** the business commit (a mid-crash could drop a trail row). Append-only is DB-enforced; coverage is broad. | **Recommended** — move audit write into the business transaction for financial modules. Deferred (interceptor change; needs care). |
| L-4 | Auth | Share-link viewer password uses unsalted SHA-256 (mitigated by 10-try lockout + 256-bit token). | Accepted / low. |
| L-5 | API | `device-token` unregister lacks an ownership check (self-DoS at most). | Recommended — minor. |
| L-6 | Config | `AllowedHosts: "*"` (host-header not restricted); CSP allows `'unsafe-inline'` (documented SPA requirement). | Recommended — set real hostname; plan CSP nonces. |

---

## Coverage against the 12 requested areas

1. **Secret management** — 2 plaintext secrets fixed (M-3/M-4); no hardcoded secrets in frontend/comments/tests/logs (EF logs contain column *names* only, no values); SMTP/UPayments already encrypted; FCM admin key stored server-only outside webroot; Firebase web config is intentionally public. Config-file placement of JWT key/seed pw flagged (M-7).
2. **Frontend security** — no secrets in JS; permissions are UX-only, server re-checks (verified live); access token in localStorage flagged (H-1); 3 XSS escapes fixed; CSV formula-injection already neutralized.
3. **Authentication** — PBKDF2-HMAC-SHA256 hashing; account lockout (5 fails → 15 min); OTP lockout; 15-min JWT + rotating httpOnly refresh with reuse-detection; secure logout revokes server-side; user-enumeration protection **verified live** (identical generic 401). Rate limits on all auth endpoints.
4. **RBAC (CRITICAL)** — global fail-closed fallback policy; every endpoint attributed; `[AllowAnonymous]` inventory all justified; **live-probed as non-admin**: users/settings/roles → 403, out-of-scope project/invoice → 404, own custody → 200. Two read-only scope leaks fixed (M-1/M-2).
5. **Multi-project isolation** — PM sees only managed/member projects; scope enforced on list + get-by-id + every mutation across all modules; out-of-scope returns NotFound (no existence leak).
6. **API security** — no IDOR on mutations; strict DTO boundary (no over-posting); request validation on amounts; verified live.
7. **Database** — parameterized everywhere (single raw-SQL site is parameterized, non-user input); DB CHECK constraints on money; FK integrity; ownership validated before mutate.
8. **Audit trail** — SQL Server, append-only via DB trigger; captures user/UTC-timestamp/module/action/before/after/**IP**/user-agent; covers login/create/update/delete/approve/reject/financial/permission-changes; secrets redacted at write. Best-effort-write caveat (L-3).
9. **Financial security** — invoice totals, custody balances, budgets all **server-computed**; approval bypass impossible (only the engine sets Approved); maker-checker + SoD enforced; payments immutable after approval; over-billing/over-recovery/over-draw all capped.
10. **File upload** — 50 MB cap, executable deny-list (now incl. markup), path-traversal-safe filenames, stored in DB not webroot, served as attachment. Base64 image fields size-cap recommended.
11. **Production hardening** — debug off (`stdoutLogEnabled=false`), **no test/dev accounts on prod**, no Swagger/dev endpoints in prod, strong security headers + HSTS + full CSP (verified live at edge), secure cookies (HttpOnly/Secure/SameSite=Strict), rate limiting, HTTPS via Cloudflare with loopback-only forwarded-header trust. web.config drift flagged (M-6).
12. **Security testing** — permission-bypass, URL/ID manipulation, unauth access, SQLi (code), XSS (code), user-enumeration, multi-user — all exercised; results above.

---

## Remaining risks (accepted or deferred)
- **H-1** access-token-in-localStorage — standard SPA trade-off; recommend memory-only refactor as a dedicated follow-up.
- **L-3** best-effort audit writes — recommend transactional audit for financial modules.
- **M-7 / JWT key rotation** — rotating the signing key signs out all users and requires re-entry of encrypted secrets; do during a maintenance window, not silently.

## Recommendations (priority order)
1. Deploy the fixed batch (M-1..M-5, L-1, L-2) — code-only, needs one approved prod publish + restart.
2. Re-apply hardened `web.config` (M-6) and move `Jwt__Key` to an env var (M-7).
3. Schedule: JWT key rotation + access-token memory-only refactor (H-1) + transactional audit (L-3) as a maintenance-window batch.
