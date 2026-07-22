# QA_TEST_REPORT — G&R Enterprise ERP V2.1
_Full-system QA, logic validation, workflow, integration, security & performance review · 2026-07-12_
_Method: 8 parallel read-only code reviewers (multi-persona) + live end-to-end workflow testing on dev (:5050) + read-only data-integrity SQL sweep on production (GRC_ERP_Prod). No code was changed; feature development halted for this review._

> **Companion reports:** [LOGIC_ISSUES.md](LOGIC_ISSUES.md) · [WORKFLOW_ISSUES.md](WORKFLOW_ISSUES.md) · [SECURITY_FINDINGS.md](SECURITY_FINDINGS.md) · [PERFORMANCE_REPORT.md](PERFORMANCE_REPORT.md) · [PRODUCTION_READINESS_REPORT.md](PRODUCTION_READINESS_REPORT.md)

---

## 1. Headline verdict

The system is **architecturally strong and largely correct**, but it is **NOT production-ready today** because of **one confirmed CRITICAL crash** that breaks a core workflow, and a cluster of **HIGH-severity approval-authority and cost-attribution gaps** that a determined or careless user could exploit to move money incorrectly. None of these are "rewrite" problems — they are targeted fixes on an otherwise sound spine.

**The single most important fact:** production has **almost no transactional history** (0 POs, 0 vendor invoices, 0 client invoices, 0 payments, 0 expenses). The procurement and billing/collection halves of the workflow have **never actually run in production**. So "prod data is clean" is true but shallow — the modules that carry the most risk have never been exercised with real users. The live end-to-end test in this review is the first time that money loop has been driven to completion anywhere.

| Severity | Count | Meaning |
|---|---|---|
| 🔴 Critical | 1 | Confirmed crash; blocks go-live |
| 🟠 High | 14 | Real financial / security / integrity impact; fix before real usage |
| 🟡 Medium | ~22 | Correctness/robustness gaps; fix in first hardening sprint |
| 🟢 Low | ~15 | Cosmetic / edge / defense-in-depth |
| ✅ Verified false positive | 2 | Reviewer-flagged, disproven by live test |

---

## 2. What was tested LIVE (not just read)

| Test | Result |
|---|---|
| Production data-integrity sweep (12 orphan checks, 6 financial reconciliations, dup-doc-number checks) | ✅ **CLEAN** — 0 orphans, 0 mismatches, 0 duplicates; custody balances reconcile to the fils |
| Money loop — GRN → Vendor Invoice → CostEntry (dev) | ✅ **WORKS** — 3-way match enforced (invoice needs approved GRN), actual posted, PO commitment correctly relieved, project financials correct (committed 0, actual 175, EAC 175, margin 125) |
| Custody expense → balance + ledger + actual (dev) | ⚠️ **Posts correctly BUT submit crashes** — single debit, correct ledger + CostEntry, no double-post on the serial path; **submit throws HTTP 500** (see C-1) |
| Negative expense (−50,000) rejected | ✅ **BLOCKED** at DB CHECK layer → false-positive on reviewer "no amount validation" claims |
| Non-admin scoping (user `rajifaraj`) across reports | ⚠️ Mostly correct, but two report endpoints over-share (see H-2) |
| Report column/row alignment — all 30 builders | ✅ **PERFECT** — 0 mismatches, hidden-id columns all correct, drills valid |

---

## 3. Module-by-module status

Legend: ✅ solid · ⚠️ works with caveats · 🔴 has a blocking/serious issue

| Module | Status | Notes |
|---|---|---|
| Dashboard (6 dashboards) | ⚠️ | Correct figures; several load with >10 sequential queries + unbounded utilization/audit scans (perf) |
| Client Management | ✅ | Validation, 360° roll-up, delete guard all solid |
| Inquiry Management | ⚠️ | Status & ClientId client-settable unchecked; no child guard on delete (logic) |
| BOQ | ⚠️ | Revise nulls `BoqLineId` on **approved/won** quotations; Revise/Revisions miss sales-scope guard |
| Estimation | ⚠️ | Line `BoqLineId` not validated to the BOQ; **PDF endpoint has no scope check (IDOR)** |
| Quotation | 🔴/⚠️ | Two quotations from one BOQ both approvable → duplicate projects; margin & client PDF exclude header discount |
| Project Management | ✅ | State machine, scope, progress writer solid |
| Budget Management | ⚠️ | Draft (unlocked) budget is the live gate baseline; UpdateLines can wipe applied CO deltas |
| Cost Centers | ✅ | Derived allocation reconciles; drill + transactions correct |
| RFQ | 🔴/⚠️ | Draft RFQ awardable (bypasses issue gate); award band/limit evadable via editable VQ; multi-code award collapses to one code |
| Procurement (PO/GRN/VI/Pay) | ⚠️ | 3-way match + GRN maker-checker solid; **vendor-payment cap bypass on fallback**; no PO cancel/void; PO line cost-code not project-validated |
| Vendor Management | ✅ | Performance engine correct (slow at scale) |
| Custody Management | 🔴 | **Submit crashes (C-1)**; non-transactional sub-assign/top-up; no reversal for approved custody expense |
| Expense Management | ✅ | Posts correctly; negative blocked at DB; (missing app-guard is cosmetic) |
| Equipment Management | ⚠️ | Fuel/maintenance + manual EquipmentCost can double-post same period; allocation overlap bypassable |
| User Management / RBAC | ✅ | Fail-closed fallback policy, no stray public endpoints, SoD solid |
| Approval Matrix / Engine | 🔴 | **Unbanded amount → NRE crash (C-1)**; otherwise SoD, limits, mutation-lock all correct |
| Reports (30) | ⚠️ | Alignment perfect; two reports over-share; running-balance/cumulative wrongly summed in totals |
| PDF Engine | ✅ | Audience gating solid; Estimation PDF scope gap noted above; Progress internal-link slug typo |
| Notifications | ⚠️ | One-email targeting correct; category filter breaks pagination; permanently-bad address retried ~4,300×/3 days |
| Audit Logs | ⚠️ | Correct + append-only; **no index on WhenUtc/UserId** (perf at scale); some entity types render unlinked |

---

## 4. Verified FALSE POSITIVES (reviewer-flagged, disproven live)

1. **"Expense/CO amount has no `>0` validation → negative CostEntry posts."** Live test: `amount:-50000` → **HTTP 400**, blocked by a DB CHECK constraint surfaced through `DbExceptionMiddleware`. Negative money cannot post on CHECK-guarded columns. (The controller *does* lack an app-layer guard, so the user gets a generic message instead of a field error — a UX nicety, not a financial hole.)
2. **"Report column/row misalignment risk."** All 30 builders audited cell-by-cell **and** spot-checked live: columns == row-array length, order matches, hidden-id columns populated at the right index. Zero mismatches.

---

## 5. The "definition of done" scorecard (per your final requirement)

| Criterion | Verdict |
|---|---|
| UI works | ✅ (Reporting Center, dashboards, lists, drills all verified in browser) |
| Database integration | ✅ (money loop posts correct CostEntries; integrity clean) |
| Business logic | ⚠️ (correct on happy paths; see LOGIC_ISSUES for the gaps) |
| Workflow | 🔴 (custody submit crashes on unbanded amounts — C-1) |
| Approvals | ⚠️ (SoD/limits solid; unbanded-amount crash + RFQ-award evasion) |
| Notifications | ⚠️ (targeting correct; pagination + retry issues) |
| Reports | ✅ (alignment/links/exports correct; two scope leaks to fix) |
| PDF generation | ✅ (one scope gap + one link typo) |
| Security validation | ✅ (strong; see SECURITY_FINDINGS — no critical, one conditional-high on disabled MS multi-tenant) |
| Hyperlinks | ✅ (all slugs resolve to real routes) |
| Audit logging | ✅ (append-only, complete; indexing is a perf matter) |
| Mobile API compatibility | ✅ (all endpoints are JSON REST under /api/v1; no server-rendered coupling introduced) |

**Cannot mark the system "done" until C-1 is fixed and the HIGH cluster is triaged.**

---

## 6. Reviewer coverage (8 personas)
Sales chain · Financial spine · Procurement chain · Custody/Expense/Equipment · RBAC & Approvals · Reports/PDF/Notifications/Links · Security (OWASP) · Performance & SPA. Full findings distributed across the five companion reports; severities reconciled and de-duplicated here.
