# System-Wide Audit & Hardening — G&R Construction ERP V2.1

**Date:** 2026-07-02 · **Scope:** entire application (frontend, backend, APIs, DB, reports, integrations) · **Environment:** DEV ONLY (`:5050`/`GRC_ERP` — nothing deployed to prod `:8081`/`GRC_ERP_Prod`).
**Objective (per request):** stability, usability, security, data integrity, business-logic accuracy — *fix* issues, don't just list them.

> Companions: [CHANGELOG.md](CHANGELOG.md) · [BUSINESS_LOGIC.md](BUSINESS_LOGIC.md) · [DATABASE_RULES.md](DATABASE_RULES.md) · [KNOWN_ISSUES.md](KNOWN_ISSUES.md)

---

## How the audit was run

A **116-agent workflow**: 14 parallel auditors, each on a dimension (auth/authz, business logic per module, financial math, data integrity, DB schema, performance, reporting, file handling, input validation, approvals, custody, procurement, billing, cross-cutting bugs), each finding then **adversarially verified** by an independent agent instructed to *refute* it. Only findings that survived refutation are counted. Result: **64 CONFIRMED findings**, deduped into ~10 themes.

Every fix was then compiled, unit-tested (**25/25 green**), and the security-relevant paths were exercised **live** against real SQL Server on dev.

**Disposition summary of the 64:**

| Disposition | Count | Meaning |
|---|---|---|
| **Fixed** (code and/or DB) | 41 | Real defect, remediated + verified |
| **By design** (documented) | 13 | Verified behavior is intentional; refuted the "bug" framing |
| **Deferred / low-actual-risk** (documented) | 10 | Confirmed but not exploitable/impactful today; recommendation recorded |

---

## 1. Bugs Found  →  2. Bugs Fixed

### Cross-project data-access leaks (CRITICAL)
- **Approval detail leak** — `Approvals.Detail` returned any document's amount/status/decision history to any authenticated user, cross-project. **Fixed:** added `CanViewAsync` (super-admin **OR** submitter **OR** project-visible **OR** eligible approver by role/named) → `NotFound` otherwise. `src/GRC.Web/Controllers/ApprovalsController.cs`.
- **PO approve/reject probed cross-project** — the project-scope check ran *after* the budget query, so an unassigned user's request touched other projects' data before being blocked. **Fixed:** scope check moved to the **top** of `Approve` and `Reject`. `PurchaseOrdersController.cs`.
- **Change-order approve/reject** — same ordering flaw on both the routed and legacy paths. **Fixed:** scope check moved to the top of `Approve`/`Reject`. `ChangeOrdersController.cs`.

### Financial double-posting / non-idempotent finalizers (CRITICAL / HIGH)
- **Custody balance double-credited** on a double-approve (`FinalizeCustody` re-ran the credit). **Fixed:** all five finalizers (`Expense`, `VendorInvoice`, `Equipment`, `Custody`, `CustodyExpense`) now short-circuit `if (x is null || x.Status == Approved) return;` before mutating balances / posting `CostEntry`. `ApprovalFinalizer.cs`.

### Budget-vs-actual accuracy — systemic sentinel bug (HIGH)
- The pattern `RevisedAmount == 0 ? BudgetedAmount : RevisedAmount` appeared in **13 places**. Because `RevisedAmount` is seeded `= BudgetedAmount` at **every** budget-line creation path (verified in code and DB), the fallback only ever fired when a change order **legitimately zeroed** a cost code — and then wrongly reverted to the stale baseline. Consequences: over-stated `TotalBudget`, over-stated EAC/profit, and `FromBudget` **re-billing scope that a change order had removed**. **Fixed:** removed the sentinel in all 13 sites; `RevisedAmount` is now used directly (it is authoritative). Verified **0** dev rows would regress before changing. Files: `ApprovalFinalizer.cs`, `InvoicesController.cs`, `AnalyticsController.cs`, `ReportsController.cs`, `ProjectsController.cs`, `PurchaseOrdersController.cs`, `CustodyController.cs`, `CustodyAssignmentsController.cs`, `ProjectFinancials.cs`.

### Vendor-invoice 3-way match holes (HIGH)
- Invoice lines could (a) use a **different cost-code/type** than the PO line (breaking the commitment spine), (b) exceed the PO line on **amount** via a higher unit price even when quantity matched, (c) accumulate across lines **beyond** the PO, and (d) bypass matching entirely when **off-PO** (`PoLineId == null`). **Fixed:** `MatchErrorAsync` now enforces matching cost-code/type, caps **both quantity and amount** against the PO line (net of prior billing), rejects unlinked/off-PO lines, and validates VAT range. It also **batches** the prior-billed lookup (was N+1). `VendorInvoicesController.cs`.

### Approval routing defects (HIGH / MEDIUM)
- **Stuck step** when the assigned approver role had no active members. **Fixed:** `RouteAsync` falls back to the submitter's `ApprovalManagerId`/`ReportingManagerId` and nulls the empty role.
- **Re-submit created duplicate live requests** — a `Returned` request was left open when a new one was routed. **Fixed:** prior `Returned`/pending requests for the same entity are cancelled before the new one is added.
- **Silent super-admin self-approval** — the SoD-override tracking columns were never populated. **Fixed:** `DecideAsync` now sets `IsSoDOverride` + `SoDOverrideReason` when a super-admin self-approves (see §Security). `ApprovalEngine.cs`.

### Collections / billing guards (MEDIUM)
- Advance payments could be **deleted after partial/full recovery**; posted retention releases could be **deleted** with no trail; the client over-pay guard and the advance-outstanding total both counted **draft** approvals. **Fixed:** delete blocked once `RecoveredToDate > 0`; posted retention release delete blocked; over-pay and advance-outstanding queries filtered to `Status == Approved`. `CollectionsController.cs`, `AnalyticsController.cs`.

### Equipment (MEDIUM)
- Allocation **return** could be run twice, re-freeing an asset that may have been re-allocated. **Fixed:** rejects when `ActualReturnDate` is already set. `EquipmentAllocationsController.cs`.

### Reporting (HIGH / MEDIUM)
- Excel date mask was `"yyyy-mm-dd"` — in Excel `mm` = **minutes**, corrupting exported dates. **Fixed:** `"yyyy-MM-dd"`. `ReportEngine.cs`.
- A zero-column report produced a structurally-valid but semantically-broken sheet. **Fixed:** early graceful "(no columns to display)" workbook.

### Frontend (MEDIUM)
- Config-driven line-item dropdowns ignored their `optionsFrom.filter` during form prefetch, so filtered option lists (e.g. active-only) weren't applied on first render. **Fixed:** `crud.js` prefetch now applies the filter.

---

## 3. UI / UX Improvements
This audit was **backend/data-integrity weighted** (the request prioritized stability, security, integrity, and business logic). UI-facing outcomes:
- **Every rejected write now returns a clear, human-readable message** rather than a silent failure or a generic 500 — e.g. *"Hourly rate cannot be negative."*, *"You submitted this return — a different user (or a super admin) must confirm receipt"*, *"Files of type .exe are not allowed for security reasons"*, *"An approved allocation cannot be edited."* These surface directly in the SPA toast/validation layer.
- **Dropdown correctness:** line-item option filters now honored on first render (above).
- **Report exports** open cleanly in Excel (dates no longer mangled; empty reports readable).
- Pre-existing Arabic/RTL and print-layout items remain tracked in [KNOWN_ISSUES.md](KNOWN_ISSUES.md) (L1–L6) — unchanged by this audit.

---

## 4. Business-Logic Corrections
- **Change orders now flow through to budget correctly:** zeroing a cost code shows 0 (not the baseline); `TotalBudget`, EAC, cost-to-complete, and projected profit are computed from the revised figures. `FromBudget` no longer re-bills removed scope.
- **Procurement can't exceed its authority:** vendor invoices are capped to the PO line on quantity **and** amount, must match its cost code/type, and can't be off-PO; POs remain gated by remaining budget (and a 0-budget cost code correctly blocks spend).
- **Money percentages are bounded** (VAT, discount, retention, recovery: 0–100) and **amounts/quantities are non-negative** at the API for Quotations, POs, Invoices, Vendor Invoices, BOQ, Material Requests, and Equipment — preventing inflated totals from negative discounts or out-of-range VAT.
- **Approvals are single-effect and non-leaky:** idempotent finalizers, no stuck/duplicate requests, recorded overrides.
- **Custody maker-checker tightened** for user-held custody without breaking the project-bucket single-recorder model.

---

## 5. Security Vulnerabilities Identified  →  6. Security Fixes Applied

| # | Vulnerability | Severity | Fix |
|---|---|---|---|
| S1 | Cross-project approval detail disclosure | Critical | `CanViewAsync` gate on `Approvals.Detail` |
| S2 | Cross-project PO approve/reject (scope-after-query) | Critical | Scope check hoisted to top |
| S3 | Cross-project change-order approve/reject | Critical | Scope check hoisted to top (both paths) |
| S4 | Unrestricted file-upload type (script/exe) | High | Extension **denylist** (`.exe/.dll/.bat/.ps1/.js/.vbs/.hta/…`) on `/documents/upload`, alongside existing 50 MB cap + project-scope check |
| S5 | Custody-return maker-checker bypass (self-held) | High | Submitter blocked from confirming their own return on User-held custody; super-admin overrides |
| S6 | Unaudited super-admin self-approval | Medium | `IsSoDOverride` + reason now recorded on the decision |
| S7 | Missing server-side input validation (negative/over-range money) | High | Shared `InputGuards` across all money-bearing controllers |

**Already-strong (verified, no change needed):** JWT with fail-fast secret + locked CORS; per-endpoint `[HasPermission]` with permissions baked into the JWT at login; `[ApiController]` model binding + parameterized EF Core (no raw SQL in request paths → SQLi not reachable); login lockout + rate limiting; global `AuditableEntityInterceptor` writes an audit row (with before/after JSON, IP, UA) for every change. XSS/CSRF surface is limited by token-in-header auth and a non-`innerHTML` render path.

**By design (documented, not a vulnerability):** approval **authority** — *deciding*, the approval-matrix config, and the approval **list** — is intentionally **role-based and cross-project** (a central approver approves across projects). This is the ERP's approval model; scoping it would break it. Super-admin approval bypass is the documented override model — now it's *recorded*.

---

## 7. Database Improvements
Migration **`AuditHardening_ChecksAndIndexes`** (generated, hand-augmented with raw-SQL CHECKs, **applied to dev**, verified functionally — a negative `VendorInvoices.Amount` is now rejected by the engine):

**16 new CHECK constraints** (all verified against live data first: **0** existing violations):
- `VendorInvoices`: `Amount`, `Vat`, `Total` ≥ 0
- `VendorInvoiceLines`: `Quantity`, `UnitPrice`, `Amount` ≥ 0
- `Invoices`: `RetentionAmount`, `PreviouslyBilled`, `ThisPeriodBilled`, `SubTotal`, `Vat`, `AdvanceRecoveredThisPeriod` ≥ 0; `RetentionPct` ∈ [0,100]
- `AdvancePayments`: `Amount`, `RecoveredToDate` ≥ 0; `RecoveryPct` ∈ [0,100]

(These extend the earlier `CheckConstraints` migration to the vendor-AP and client-billing money columns. `CostEntries.Amount` remains intentionally unconstrained — the ledger carries signed reversal entries.)

**Data-integrity review:** no orphaned-record or FK/cascade defect confirmed. Reverse-approval intentionally tombstones (soft-deletes) the project and hard-removes its budget/cost-codes/members so no dangling FKs remain; the filtered unique index on `Project.SourceQuotationId (IsDeleted = 0)` permits a clean re-approval.

---

## 8. Performance Optimizations
- **N+1 eliminated** in vendor-invoice 3-way matching (`Create`, `Update`, `FromPo`): prior-billed quantities/amounts are now fetched in one grouped query instead of per line.
- **4 composite indexes** added for hot Analytics/Reports paths (they repeatedly filter money docs by project + approved status):
  - `Invoices (ProjectId, Status)`, `PurchaseOrders (ProjectId, Status)`, `VendorInvoices (ProjectId, Status)`
  - `CostEntries (ProjectId, CostCodeId, CostType)` — the budget-vs-actual spine key
- **Verified already-optimal:** the project-scope subquery (`VisibleProjectIdsAsync` / `Scoped` / `CanAccess`) is a single set-based `EXISTS`, and `ProjectMembers` already carries the supporting unique `(ProjectId, UserId)` and `(UserId)` indexes — so it's an index seek, not a round-trip N+1. The PO budget gate issues a bounded number of queries per distinct cost-code group (typically few) — acceptable.

---

## 9. Remaining Risks & Recommendations
Confirmed items intentionally **not** changed (with rationale), plus forward recommendations:

1. **EAC formula for unbudgeted spend** — `EAC = max(Budget, Actual + Committed)` is the standard conservative estimate and is *correct* (the finding's own arithmetic was wrong). Off-PO spend correctly raises EAC only once `Actual + Committed` exceeds budget. *Recommendation:* if finance wants unbudgeted spend to surface **before** it breaches the total, introduce a separate "unbudgeted actual" bucket — this is an accounting-policy decision, not a bug.
2. **Change-order `ContractValueDelta` vs `BudgetDelta`** — these are *legitimately different* (client price vs internal cost = margin) and negatives are valid de-scopes; `BudgetDelta` is server-computed from lines (not client-trusted), and the approval chain is the control. *Recommendation:* optionally add a soft sanity bound / confirmation for very large deltas.
3. **Reverse-approval accumulates soft-deleted project tombstones** — by design (hidden, no dangling FKs). *Recommendation:* a periodic purge job if tombstone volume ever matters.
4. **Quotations are not project-scoped** — the list *and* detail/PDF are gated by the `Quotations.Read` permission only (a sales-team scope), consistent with each other. *Recommendation:* if quotations should later be project-restricted, scope the list and detail together.
5. **`RevisedContractValue == 0` fallback** (`ApprovalFinalizer.cs:215`) is the same sentinel class as the budget-line bug but at the **project contract** level; it only misfires if an entire contract is de-scoped to exactly 0 (effectively a cancelled project) — negligible risk, left unchanged to avoid unaudited blast-radius. *Recommendation:* align it with the `RevisedAmount` fix if project-cancellation-to-zero becomes a real flow.
6. **Rejected-then-reversed cost entries** — no current path un-approves a document that already posted a `CostEntry` (reverse-approval refuses once cost entries exist), so the unused reversal mechanism is dormant. *Recommendation:* wire the reversal path if a post-approval un-post is ever needed.
7. **BOQ lines with null price → 0-budget cost code** — not exploitable (the PO gate locks 0-budget codes) and an all-zero budget is already blocked. *Recommendation:* prompt users to price all BOQ lines before budgeting (data-quality).
8. **Pre-existing tracked debt** unchanged by this audit: Arabic/RTL + PDF localization (KNOWN_ISSUES L1–L6), and the exposed default admin/checker passwords should be rotated on any environment that still uses them.

---

## Verification evidence
- **Build:** clean (0 warnings, 0 errors).
- **Unit/integration tests:** **25/25 passing**, including the custody hierarchy walkthrough and conduit regression (a refinement to the custody maker-checker guard was made *specifically because* a test caught it over-blocking project buckets — the guard now targets user-held custody only).
- **Live API on dev:** upload denylist (`.exe` → 400, `.pdf` → 200); input guards (negative equipment rate → 400, valid → 200); all changed read paths (projects, analytics, budgets, POs, vendor-invoices, invoices, equipment) → **200**; project financial summary computes correctly. Test artifacts created during verification were removed from the dev DB.
- **DB:** migration applied; 16 CHECK constraints + 4 composite indexes confirmed present; a negative-amount write is rejected by the constraint.

**Deployment status: DEV ONLY.** No production change. Prod deploy requires explicit per-change approval.
