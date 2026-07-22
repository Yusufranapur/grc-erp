# PRODUCTION_READINESS_REPORT — Go-Live Assessment
_G&R Enterprise ERP V2.1 · QA Lead / ERP Consultant / Solution Architect / Finance Auditor / Procurement Specialist / Security Reviewer · 2026-07-12_
_**Supersedes the 2026-07-10 edition.** That edition concluded "production-ready, no Critical/High code defect." This review reaches a stricter verdict because it did what the earlier one did not: **drive the money loop and the custody workflow live to completion**, which surfaced a confirmed crash (C-1) and a cluster of approval-authority gaps that a read-only review missed. The architecture assessment is unchanged; the confidence bar moved because the testing got deeper._

---

## Verdict: **CONDITIONAL — not ready today; ready after a small, well-scoped fix batch**

The system is well-architected, secure at the foundation, and correct on the paths that have been exercised. It is **held back by one confirmed crash and a cluster of approval-authority / cost-attribution gaps** — all fixable in days, not weeks. This is a *finish-the-hardening* situation, not a *rebuild* situation.

**Do not onboard real financial transactions until the 🔴 and the 🟠 "money-movement" items below are fixed and re-tested.** Reference/master-data usage (clients, inquiries, BOQs, quotations) is lower-risk and could proceed sooner if needed.

---

## The brutally honest summary

**What's genuinely good** (don't let the issue list obscure it):
- The **cost spine is real**: every money-out posts one `CostEntry`, commitment relief works, reversals use a correct dual-exclusion pattern, and the budget gate covers every posting path. The live money loop reconciled to the fils.
- **Security is above the bar** for an SME ERP: fail-closed authorization, strong token/crypto/reset design, no injection or traversal, no stray public endpoints.
- **The reporting layer I'd have most expected to be sloppy is clean**: all 30 report builders align perfectly, deep-links resolve, exports are correct.
- **Approval SoD, delegation, escalation and mutation-locking are solid.**
- **Production data is clean** — zero orphans, zero financial mismatches.

**What's genuinely concerning:**
1. **A core workflow crashes.** Custody-expense submit throws a 500 for any amount outside the approval-matrix bands — which today is *all* of them. This is a one-character bug (`rule.EscalationHours` → `rule?.EscalationHours`) with an outsized blast radius: it can brick *any* document type whose amount exceeds the top band. That it survived to now is the strongest evidence for the next point.
2. **The riskiest half of the system has never run in production.** 0 POs, 0 vendor invoices, 0 client invoices, 0 payments. The procurement and billing modules — where money actually moves — have no real-world mileage. Clean prod data reflects an *unused* system, not a *proven* one.
3. **Several approval-authority gaps let money move at the wrong level:** award band/limit evasion via an editable winning quote, change orders banded on the wrong field, a vendor-payment cap bypass, and award-before-issue. Individually medium; together they mean the approval matrix is not yet a reliable financial control under adversarial or careless use.
4. **No correction paths** for a mistaken approved PO / custody expense / timesheet — real operations will need these within the first month.

---

## Prioritized fix plan

### 🔴 P0 — Blocker (fix before ANY go-live) — ~½ day
| ID | Fix | Effort |
|---|---|---|
| C-1 | `ApprovalEngine.cs:61` → `rule?.EscalationHours`; then seed catch-all approval-matrix bands for **every** routable doc type (custody expense confirmed missing); add regression test for an above-top-band amount | 2–3 h + test |

### 🟠 P1 — Before real financial transactions — ~3–5 days
| ID | Area | Fix |
|---|---|---|
| H-2 / S-3 | Reports | Align quotation-margins & custody report "privileged" predicate to module gate (FullControl/owner-scope) |
| H-10 / S-2 | PDF | Add sales-scope check to the Estimation PDF endpoint |
| H-3 | RFQ | Lock winning-quote edits once an award request is open (or re-derive band at decision) |
| H-4 | RFQ | Require issued RFQ to award; gate VQ creation on issued RFQ; run direct-PO ceiling in the finalizer path |
| H-5 | RFQ | Carry per-RfqLine cost codes onto generated PO lines; gate per code; reject `CostCodeId 0` |
| H-6 | Procurement | Validate PO / vendor-invoice line cost code belongs to the project |
| H-11(pay) | Procurement | Call the payment cap in the vendor-payment fallback approve path |
| H-1 | Change orders | Route/band on `max(|ContractValueDelta|, |BudgetDelta|)` |
| H-8 | Quotation | Close / mark-Lost sibling quotations of a BOQ on win |
| H-9 | Quotation | Margin on discounted net + discount row on client PDF |
| H-12(custody) | Custody | Wrap finalize + balance move in one transaction; atomic idempotency |

### 🟡 P2 — First hardening sprint — reliability & correctness
**STATUS: LARGELY DONE ON DEV 2026-07-12 (⏳ HOLD for prod; carries migration 59 `AddAuditLogIndexes`).** Fixed + live-verified: PO cancel/close (H-7 — releases commitment ✓), custody-expense void (reverses actual + refunds balance ✓), delete-submitted cancels approval request (M-15), CO budget-delta persistence incl. create-budget-if-missing + preserve deltas on re-baseline (M-1), over-billing cap vs contract (M-2), ProjectFinancials outstanding uses net-payable + retention nets releases (M-3/M-4), equipment double-post guard + FromUtilization dedup (M-6/M-7), BOQ-revise preserves won-quotation lineage (M-8), non-additive report totals suppressed (M-11), cash-flow synthetic row removed (M-12), Feed/Notifications filter-before-paginate (P-5 — verified total 275→94 ✓), audit-log WhenUtc/UserId indexes (P-2), schedule next-run recompute (M-16), idempotency !IsReversal (M-14), custody sub-assign atomicity (part of M-13).
### 🟢 P3 — Reliability tail & performance
**STATUS: DEPLOYED TO PROD 2026-07-13** (backend-only, no migration; backups `predeploy_20260713_p3` pair; endpoints verified 401-gated; edge OK; dev = prod in sync). **With this, the entire QA remediation backlog (C-1 → P3) is live on production.** Fixed + live-verified: custody **TopUp/Cancel** wrapped in transactions with conditional status flips — a cancelled/settled custody can no longer be resurrected by a top-up (M-13, live ✓ 400); custody **reversal ledger rows** now typed `Reversal` and reference the original Assign/SubAssign so balances rebuild correctly (M-17, live ✓ parent 500→400→500, child 100→0); **void endpoints for Timesheet and Material Consumption** (consumption void also restores warehouse stock via a compensating Stock-In) with SoD + reason. Performance: **UserActivity** now aggregates in SQL (P-1); **cost-ledger / cost-center-transactions** bounded to newest 20k (P-3); **BudgetVsActual + ProjectCostBreakdown** server-side GroupBy + dictionary maps, no O(n²) (P-6); **VendorPerformanceEngine** pre-groups by vendor (P-7); **Executive cash-flow** single-pass month buckets (P-9); **Equipment dashboard + utilization report** aggregate in SQL with a default 12-month window (P-11).
**Still open (accepted / low-value):** draft-budget forced-lock governance (M-5 — mitigated by delta-preservation), BudgetGuard aggregate batching (P-8), remaining dashboard round-trip trims (P-10), i18n Arabic MutationObserver caching (P-12 — Arabic-only cosmetic jank), S-1 MS-SSO (only if enabled; OFF).

### 🟢 P3 — Backlog — polish & defense-in-depth
Login enumeration, share-link hashing, OTP token CSPRNG, remaining perf GroupBy conversions, unlinked audit slugs, notification retry backoff, rounding.

**Before enabling Microsoft SSO (currently OFF):** fix S-1 (pin single-tenant GUID or verify `tid`/`email_verified`). Do not enable multi-tenant with a blank tenant id.

---

## Go-live gate checklist

- [ ] C-1 fixed + catch-all matrix bands seeded + regression test green
- [ ] P1 money-movement items fixed and **re-driven live** (award→PO→GRN→invoice→payment; custody expense as a non-admin; client invoice→collection)
- [ ] SMTP configured so approval + scheduled-report emails actually deliver (outstanding from prior work)
- [ ] A UAT pass on prod with a **real pilot project** run end-to-end by actual role-holders (PM, procurement, finance) — this is what the empty prod tables are telling you is missing
- [ ] Audit-log indexes added before data volume grows
- [ ] Backup/restore drill validated (backups exist; restore not tested in this review)

---

## Recommendation

**Fix C-1 immediately** (it makes custody unusable and is trivial), then work the **P1 batch** on dev, re-run the full live money loop including the billing tail and a non-admin custody expense, and only then pilot **one real project** on production before general onboarding. The architecture has earned that confidence; the transaction modules have not yet earned it *in production*, and this review is the moment to change that deliberately rather than discover it under load.

_This assessment made no code changes. Live testing left a handful of QA transactions on the **dev** database (one GRN, one vendor invoice, two expenses, two custody expenses + their CostEntries); production was touched read-only. Clean these from dev before UAT._
