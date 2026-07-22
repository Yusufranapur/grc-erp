# Banking-Grade RBAC & Access Control — Design + Implementation Plan

**Date:** 2026-07-02 · **Environment:** DEV ONLY (`:5050`/`GRC_ERP`) · **Reference model:** Oracle FLEXCUBE-style RBAC (least privilege, SoD, maker-checker-approver, amount-banded matrix, immutable audit).

Derived from a **91-agent code-grounded gap analysis** (14 auditors × 10 principles → adversarial verification of every claimed gap). Result: **77 confirmed gaps**; the rest of each principle was verified **already satisfied** (see "Already strong" below). Companion evidence: workflow `wf_3b414e1c-200`.

## User decisions (locked)
1. **Approval depth** — matrix-configurable: 2-level default, **3-level** (maker → checker → approver) available above configurable thresholds per doc type.
2. **Client payments** — now routed through maker-checker (supersedes the earlier "reconciliation record" decision).
3. **Concurrent sessions** — cap at **3** active sessions/user (was soft-cap 10); add session list + revoke.
4. **Password policy** — **medium**: min 8 chars, letters + digits required, block username/common passwords; no forced expiry. Configurable via AppSettings.

## Already strong (verified — do NOT rebuild)
- Every one of 414 controller actions is explicitly authorized; only 5 deliberate anonymous endpoints; permission chain (JWT `perm` claims → `PermissionHandler`) coherent; non-admin roles seeded empty.
- ApprovalEngine: amount-banded matrix, per-project override, SoD (submitter ≠ decider) with recorded super-admin override + immutable AuditLog per decision; escalation hosted service; role-with-no-members fallback.
- Refresh tokens: 15-min access + ClockSkew 0, 7-day rotating refresh, SHA-256 hashed, reuse-detection family-revoke, atomic rotation, logout revocation, JWT fail-fast.
- Lockout (5 fails/15min) + login rate-limit; PBKDF2 HMAC-SHA512 100k hashing.
- Project-dimension data scoping across ~32 controllers; hierarchical custody holder/creator scoping + maker-checker returns.
- AuditableEntityInterceptor stamps CreatedBy/At + UpdatedBy/At + Before/After JSON + IP/UA on ~70 entities; most Approved financial docs block edit/delete; idempotent finalizers.

## Implementation batches (security priority order)

### Batch 1 — Privilege-escalation lockdown (CRITICAL: today Users.Edit ≈ root) ✅
- Only a super-admin may set `IsSuperAdmin` or grant/revoke roles holding sensitive perms (Users/Roles/ApprovalMatrix); no self-privilege change. (gaps P1.1, P7.1)
- Reset-password / unlock / delete against a super-admin target require super-admin caller. (P7.1)
- `RolesController.SetMatrix`/`Update` on system roles or sensitive-module grants require super-admin; block editing a role you hold. (P1.1, P7.2)
- Authorization **FallbackPolicy = RequireAuthenticatedUser** (fail-closed). (P1.2)
- Viewer seed-once (stop re-widening). (P1.3)
- Explicit AuditLog rows for RBAC changes (role-perm diff, user-role diff). (P6.5)

### Batch 2 — Maker-checker-approver engine: depth + coverage + SoD dedup ✅
- `ApprovalMatrixRule` gains **Step3RoleId**; engine step loop generalized to N steps; API/SPA allow 1–3. (P2.11, P4.3)
- Cross-step decider dedup: a decider who approved an earlier step can't approve a later one (super-admin override). (P2.9)
- Route the missing doc types through the engine: **Client Payment** (per decision), **Material Request**, **Budget lock**; route **custody expense unconditionally**; route **custody allocation/top-up** above a configurable threshold. (P2.1-2.8, P4.1-4.2, P7.7)
- Vendor master gets an approval/active gate. (P2.4)
- SPA matrix: doc-type dropdown from `/approvals/doc-types`, add ProjectId + Step3, fix missing slugs. (P4.5, P4.6, P4.9)

### Batch 3 — Financial immutability & sensitive-function gates ✅
- Client Payment: create Draft → route → block edit/delete Approved → super-admin reverse. (P9.1, P7.3)
- Vendor Payment: block delete when Approved. (P9.2, P7.4)
- Mid-approval mutation window closed: 6 doc types editable only when Draft/Returned. (P9.3)
- Approved BOQ delete guard; project close/cancel only via guarded endpoint; budget lock SoD. (P7.9, P7.6, P7.8)
- Legacy petty-cash replenish amount guard; reverse-approval mandatory reason. (P7.7, P7.10)

### Batch 4 — Session security & password policy ✅
- `PasswordPolicy` (min 8, letters+digits, block username/common), enforced on create/update/reset/change; AppSettings-tunable. (P8.1)
- Self-service `POST /auth/change-password` (verify current → policy → revoke other sessions). (P8.2)
- Admin reset revokes the target's sessions + sets `MustChangePassword`. (P8.3, P8.7)
- Concurrent-session cap 3 (configurable) + `GET /users/{id}/sessions` + revoke. (P8.6)
- SPA idle-timeout auto-logout. (P8.4)

### Batch 5 — Audit completeness & residual data-leak (high value) ✅ (core; some polish deferred — see below)
- Interceptor **redaction denylist** (PasswordHash, SmtpPassword, FileData, images, TokenHash) + strip Before/After from audit detail for non-super-admin. (P5.1, P6.9)
- Login / logout / failed-login / export / print / download audit events. (P6.1-6.4)
- AuditLog **DB immutability trigger**. (P6.7)
- Approval audit rows carry IP/UA + SoD flag. (P6.8)
- Sales-funnel (Quotation/BOQ) project scoping; legacy custody holder-scope; analytics pendingApprovals scope. (P5.2, P5.3, P5.7)

### Batch 6 — Traceability display (SPA) ✅
- DTOs expose Created/Updated By+At; generic **record-history** rowAction + audit filter by entityId; audit grid shows full name + before/after diff. (P10.1-10.4)
- SPA sidebar **permission-filtering**. (P1.5)

### Deferred (documented, low actual risk or architectural)
- Multi-branch/company/business-unit dimension — **does not exist by design** (single-company). Recorded, not built. (P5.4, P5.5)
- Department-level data scoping — Department is an org label only; documented as non-boundary. (P5.4)
- Refresh token in HttpOnly cookie instead of localStorage — architectural; rotation+reuse-detection already softens. (P8.9)
- `/verify` HMAC token + rate-limit; child-entity audit coverage; absolute session lifetime; per-record reversal for all cost docs — tracked in KNOWN_ISSUES.

## Delivered so far (2026-07-02, DEV ONLY)
**Batches 1–3 implemented, built clean, 32/32 tests green, live-verified on dev :5050:**
- **Privilege escalation closed** — proven live end-to-end: a non-super-admin holding `Users.Create` is **403** when minting a super-admin or resetting a super-admin's password, but **200** for normal-user creation (least privilege intact). Migration-free; `RbacGuard` service + guards in Users/Roles controllers + RBAC-change audit rows + fail-closed `FallbackPolicy` (with the SPA shell explicitly anonymous) + Viewer seed-once.
- **Maker-checker-approver engine** — `ApprovalMatrixRule.Step3RoleId` (migration `ApprovalStep3Level`) + engine generalized to 3 levels + cross-step decider dedup (one person can't satisfy two levels) + escalation armed on every step. Seeded a live **3-level PO chain (PM → Finance → Admin ≥ 20,000 KD)** — visible in the Approval Matrix UI. New routable doc types **Payment, MaterialRequest**; custody expense routes **unconditionally**; custody root **self-funding blocked**; budget lock **SoD**.
- **Financial immutability** — client Payments are now **maker-checker** (create Draft → submit → approve; edit/delete blocked once Approved; overpay re-checked at approval); vendor-payment & BOQ delete blocked when Approved; legacy petty-cash replenish amount-guarded. SPA: matrix screen exposes all 13 doc types + 3rd approver + per-project scope; payments module gets workflow buttons (`crud.js?v=48`).

## All 6 batches delivered (2026-07-02, DEV ONLY) — 32/32 tests green, live-verified
- **Batch 4 (session/password):** `PasswordPolicy` (min 8 + letter + digit + common-block, AppSettings-tunable) on create/update/reset/change — live-verified (`123`→400, `password`→400, strong→200). Self-service `POST /auth/change-password` (verify current → policy → revoke other sessions → fresh tokens) — live-verified old-pw-dies/new-pw-works. Admin reset → `MustChangePassword` + session-revoke. Concurrent-session cap **3** (was 10) — live-verified 4 logins → 3 sessions. `GET /users/{id}/sessions` + revoke-sessions; SPA 30-min idle-logout + "Change password" menu + admin "Force sign-out". Migration `PasswordPolicyFields`.
- **Batch 5 (audit):** interceptor **secret-redaction** (PasswordHash/SmtpPassword/FileData/images/TokenHash → `***redacted***`, byte[]→placeholder) — live-verified no hash in audit JSON; audit detail shows before/after to super-admins only; **login/logout/failed-login/lockout** audit events (IP+device) — live-verified; **AuditLog append-only DB trigger** (`AuditLogImmutabilityTrigger`) — live-verified UPDATE+DELETE both blocked; analytics pending-approvals scoped.
- **Batch 6 (traceability):** audit grid shows full name; **View-details** modal (When/Who/Action/IP/Device + diff) — live-verified; audit list filters by `entityId`/`userId`; generic **record-history** rowAction (Users, Invoices); **sidebar permission-filtering** (non-admins only see permitted modules; super-admin sees all).

**Deferred (documented, lower risk):** approval-decision audit rows still lack IP/UA; export/print/download not yet audited; sales-funnel (Quotation/BOQ) + legacy-custody data-scoping (behaviour changes needing care); multi-branch/company dimension (single-company by design); refresh-token-in-cookie. Tracked in [KNOWN_ISSUES.md](KNOWN_ISSUES.md).

_Status legend: ✅ implemented + verified on dev. Nothing deployed to prod without explicit approval._
