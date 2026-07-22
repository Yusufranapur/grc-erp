# SECURITY_REVIEW.md — G&R Enterprise ERP V2.1

_Stabilization audit — 2026-07-10. Report only. Black-box probes against live prod (https://cms.mashayeikhconstruction.com) + config review. Complements the 2026-07-09 login/security check (posture STRONG, no crit/high) — re-verified here._

## Overall posture: **STRONG** — no Critical or High technical vulnerability found. The main risk is a **governance** one (too many super-admins), not a code weakness.

## Verified controls (all PASS)
| Control | Result |
|---------|--------|
| HTTPS + HSTS | `Strict-Transport-Security: max-age` present; HTTP→HTTPS 301. |
| Content-Security-Policy | `default-src 'self'`; `frame-ancestors 'none'`; `object-src 'none'`; `base-uri`/`form-action 'self'`; scoped allowances for Cloudflare Turnstile + gstatic/FCM (push). |
| Anti-clickjacking / MIME | `X-Frame-Options: DENY`, `X-Content-Type-Options: nosniff`, `Referrer-Policy`, `Permissions-Policy`. |
| Login bot-protection | Cloudflare **Turnstile ON**, `captchaAlways=true` — CAPTCHA required **before** the password is checked (blocks brute-force + enumeration at the door). |
| Second factor | Email **OTP ON** in prod; Remember-Me trusted devices (hashed tokens, browser-change rule, revoke on password change). |
| User enumeration | `forgot-password` returns byte-identical responses for real vs. junk usernames. |
| AuthN on APIs | Protected endpoints (`/projects`, `/users`, `/company-profile`) → **401** without a token. |
| Session tokens | Refresh token in **HttpOnly + SameSite=Strict** cookie (`grc_rt`); access token short-lived (15 min); 3-session cap; idle logout. |
| Secrets at rest | SMTP password AES-GCM encrypted; Turnstile/MS secrets write-only (never returned by the API). Firebase service-account JSON stored outside `wwwroot`. |
| Error handling / leakage | Unknown `/api` → 404 JSON; no `Server`/`X-Powered-By`/ASP.NET headers; `appsettings*.json`, DLLs → 401/404; no `.git` or directory listing (SPA fallback only). |
| External share links | Tokenised (256-bit, stored as SHA-256), expiring, optional password (locks after 10 tries), revocable, **audited** (Generate/Open/OpenDenied/Revoke with IP); serve **client-copy PDF only**. |
| Audit immutability | `AuditLog` append-only (DB trigger); secret redaction in audit diffs. |
| Password policy | Complexity + history (no-reuse) + denylist; force-change-on-login; single-use 15-min reset tokens; Turnstile-gated reset. |

## Findings
| # | Sev | Finding | Recommendation |
|---|-----|---------|----------------|
| S1 | 🟠 | **Over-provisioned super-admins** — 5 of 6 prod accounts are Super Admin, which bypasses approvals, budget gate, and data scoping. This is the highest-impact security/governance issue in prod. | Reduce to 1–2 break-glass super-admins; give everyone else least-privilege roles. Enforce SoD by role, not by trust. |
| S2 | 🟡 | **HSTS not preloaded** — origin sends `max-age` without `includeSubDomains; preload`. The Cloudflare edge is the effective TLS layer. | One-time toggle in the Cloudflare dashboard if HSTS preload is wanted; low priority. |
| S3 | 🟢 | **Data-egress not audited** (mirrors B6) — XLSX/PDF/download leave no audit trail. | Add egress audit events if exfiltration monitoring is required. |
| S4 | 🟢 | **Approval-decision rows lack IP/UA** (mirrors B5) — the immutable AuditLog has them; the operational decision row doesn't. | Parity write. |
| S5 | ⚪ | **Microsoft SSO live on prod** with tenant/client/secret set (single-tenant). | Confirm redirect URIs; before opening to external tenants, do the multi-tenant hardening (D9). |
| S6 | ⚪ | **Turnstile/OTP fail-closed** verified — with OTP on and SMTP unreachable, ALL logins (incl. admin) are blocked. Correct, but it means an SMTP outage locks everyone out. | Keep a documented break-glass: `UPDATE CompanyProfiles SET OtpEnabled=0` via SQL. |

## OWASP Top-10 quick map
- **A01 Broken Access Control** — mitigated by permission gates + project scoping + membership rules; **residual risk = super-admin over-provisioning (S1)**.
- **A02 Cryptographic Failures** — secrets encrypted/write-only; TLS enforced. OK.
- **A03 Injection** — EF Core parameterised queries; no raw string SQL in request paths. OK.
- **A05 Security Misconfiguration** — headers/CSP strong; no info leaks. OK.
- **A07 Auth Failures** — MFA (OTP) + CAPTCHA + lockout + no enumeration. OK.
- **A09 Logging/Monitoring** — append-only audit strong; **gap = data-egress events (S3)**.
