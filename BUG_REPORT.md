# BUG_REPORT.md — G&R Enterprise ERP V2.1

_Stabilization audit — 2026-07-10. Mode: **report only** (no fixes applied; dev + prod untouched). Verified against live prod DB (`GRC_ERP_Prod`, 45 migrations) and dev test data (`GRC_ERP`)._

Reviewer stance: Solution Architect + QA Lead. "The page exists" was **not** accepted as working — every item below was checked against real data or code behaviour. Prod is early-stage (1 client, 6 inquiries, 5 BOQs, 6 quotations, 4 projects, 6 budgets, 9 cost centers, **0** POs/expenses/invoices/cost-entries, 6 users, 17 approval requests), so the money-out chain was validated on dev test data + code.

## Severity legend
🔴 Critical (data loss / security / blocks core flow) · 🟠 High · 🟡 Medium · 🟢 Low · ⚪ Info/observation

---

## Confirmed findings

| # | Sev | Area | Finding | Evidence | Recommended fix (not applied) |
|---|-----|------|---------|----------|-------------------------------|
| B1 | 🟠 | RBAC / governance | **5 of 6 prod users were Super Admins** (admin, Mubarak, abdallah, mkorany, talghanim; only rajifaraj scoped). Super Admin bypasses approvals, the budget gate, and project scoping. | `SELECT UserName,IsSuperAdmin FROM Users`. | **PARTLY ACTIONED 2026-07-10** (backup `predeploy_20260710_rbac`): abdallah → Project Manager, mkorany's roles trimmed to Admin+Finance Manager. Owner chose to keep 4 super-admins (admin/talghanim/Mubarak/mkorany) → SoD still advisory for those 4. Affected users re-login to apply. |
| B2 | 🟡 | Approval engine / data | **2 orphaned ApprovalRequests** point at deleted quotations (IDs 1 & 5 → Quotation 1 & 2, removed in the 2026-07-02 Al Muthanna delete). Worse live gap found while fixing: deleting a doc while **Submitted** left a ghost Pending request in approver inboxes. | `ApprovalRequests` EntityType='Quotation' with no matching row. | **FIXED ON DEV 2026-07-10 (⏳ HOLD for prod):** interceptor auto-cancels open requests when their doc is deleted (+ submitter notification, audited); readers label unresolvable docs "(deleted)". Existing prod orphans need no data surgery. See CHANGELOG 2026-07-10. |
| B3 | 🟡 | Concurrency (D1) | **Optimistic concurrency not enforced** — RowVersion was already mapped on every entity, but controllers never round-tripped it, so two users editing the same draft silently last-writer-wins. | Code: no token in DTOs/inputs; read-modify-save. | **FIXED ON DEV 2026-07-10 (⏳ HOLD for prod):** token round-trip + friendly 409 on 13 aggregates via shared `Concurrency` helper + crud.js v=101; legacy callers fall back gracefully. Hub/custom-page edit paths can be extended later. See CHANGELOG 2026-07-10. |
| B4 | 🟢 | Procurement (D2) | Off-PO vendor-invoice lines bypass the `Procurement.DirectPoCeiling` (1000 KD) requisition-trail rule that direct POs enforce. | Code: ceiling checked in PO submit, not in off-PO VendorInvoice lines. | Apply the ceiling to off-PO invoice line totals, or document as accepted. |
| B5 | 🟢 | Audit (D3) | Approval **decision** rows (approve/reject/return) in `ApprovalDecision` don't carry IP/UserAgent, though the immutable AuditLog rows for the same action do. | Code: `ApprovalEngine` writes AuditLog with IP/UA (good) but the operational decision row omits them. | Inject `IClientContext` into the decision write for parity. Minor. |
| B6 | 🟢 | Audit (D4) | XLSX export, PDF render, and document download write **no audit event**. | Code: export/PDF endpoints have no AuditLog write. | Add lightweight audit events for data egress if required by policy. |
| B7 | ⚪ | Docs drift | KNOWN_ISSUES **U4 says "Microsoft sign-in is OFF"** but prod has `MicrosoftAuthEnabled=1` with tenant + client ID + **secret set** — it is live and configured. | `CompanyProfiles` MS columns all populated. | Update KNOWN_ISSUES; confirm the Azure app redirect URIs point at the prod hostname (functional check pending). |
| B8 | ⚪ | Naming convention | Child tables created without a DbSet use the **singular CLR name** (`SurveyChecklistItem`, `SurveyMeasurement`, `QuotationCostSheet`) — a repeated gotcha when writing raw SQL / verifying prod (expecting plural). | `sys.tables` shows singular. | No fix needed; documented so future SQL uses the singular names. |

## Areas checked and found CLEAN (no bug)
- **Sales-chain relational integrity** (Quotation→BOQ→Inquiry→Client, Project→SourceQuotation, Budget→Project, CostCenter→Project): **0 orphans** on prod.
- **Budget / cost-code / cost-center integrity**: 0 budget lines with a missing code, 0 codes with a missing project, **0 cost codes whose cost center belongs to a different project** — the Phase-1 cost-spine holds.
- **Approved documents carry approval stamps**: 0 approved quotations without a `DocumentApproval`.
- **Approval queue health**: 0 Pending requests, 0 stuck (>3 days), status mix healthy (10 Approved / 1 Rejected / 6 Cancelled = supersede cleanup).
- **Cost-entry idempotency**: enforced by the `UX_CostEntries_*` unique indexes; no duplicate postings observed.
- **Money-flow reconciliation (dev)**: budget vs committed vs consumed reconciles; over-budget & unbudgeted spend are **recorded** (not lost) exactly as the cost-control redesign intends.
- **Notification pipeline**: 64 rows, 35 emailed (the rest are in-app-only by the one-email-to-manager policy), 0 pushed only because no browser has opted into push yet.

_See WORKFLOW_GAP_ANALYSIS.md for lifecycle/logic gaps and SECURITY_REVIEW.md for the security posture._
