# WORKFLOWS.md — G&R Construction ERP V2.1

> Approval workflows, business logic, module relationships, escalation rules. Update whenever workflows change.
> **Authoritative companion with full rules:** [BUSINESS_LOGIC.md](BUSINESS_LOGIC.md).

_Last updated: 2026-06-29_

## Sales → project funnel
`Client → Inquiry → Site Survey → BOQ → (Estimation) → Quotation`. Approving a quotation **auto-creates the Project** (seeds team from inquiry, scope, PM, retention, start). BOQ/Quotation support in-place **revisions** (`/revise` snapshots the prior version, bumps `Revision`, returns to Draft).

## Cost spine (financial control)
Keyed by **(ProjectId, CostCodeId, CostType)**: **Budget** (from BOQ; `generate-from-boq` refuses an unpriced BOQ and back-stamps cost codes; `resync-from-boq` re-pulls amounts into a draft) → **Committed** (approved PO lines, minus relief once invoiced) → **Actual** (`CostEntry`, idempotent per source) → **EAC** = Actual + Committed + max(0, Budget − Committed − Actual). Single source: `IProjectFinancials`.

## Approval engine (matrix-routed)
- Routable docs: Expense, VendorInvoice, ChangeOrder, Quotation, PurchaseOrder, EquipmentCost, CustodyTransaction (when over budget).
- `submit` → `RouteAsync` selects a rule from `ApprovalMatrixRule` by **(DocType, amount band, project)**; 1–2 steps.
- **Absolute SoD:** nobody approves their own submission — not even a super-admin.
- Role-based eligibility + **delegation** + super-admin override + **escalation** (idle-hours due dates). Every decision writes an `AuditLog` row.
- `approve`/`reject`/`return` drive `DecideAsync`; the **finalizer** is the single authority for what approval *does* (post CostEntry / create project / adjust budget / set status). Engine and legacy direct-approve both converge there.

## Module-specific rules (highlights)
- **Custody:** a spend over the cost-code budget is force-routed to a manager; approval also checks cash balance (≤ available) before posting the Custody CostEntry and drawing down the float. Replenishment: quick `/replenish` or the maker-checker `/custody-replenishments`.
- **Procurement 3-way match:** GRN received ≤ PO ordered; vendor-invoice qty ≤ ordered; approving a vendor invoice posts Actual and relieves the PO commitment.
- **Billing:** progress invoice SOV → amountThisPeriod = scheduledValue × (pct − prevPct); retention + advance recovery applied; payments capped at net payable.
- **Equipment:** approving a project-attributed fuel/maintenance order posts an Equipment CostEntry; allocations block double-booking.
- **WBS:** weighted physical-progress roll-up drives the project % and the S-curve EV.

## Document control & PDF (centralized engine)
Every module renders documents through the single `IDocumentEngine` (QuestPDF) — no module generates PDFs independently. The engine applies, centrally: company-master **branding**, a diagonal **status watermark** (Draft/Under Review/Approved/Rejected/Cancelled/Expired), a **digital approval stamp** built from the approval engine's final Approve decision (approver/role/date/level), a **QR code** linking to the anonymous `/verify` page, document metadata (No/Rev/Status/Date), line table, totals, signature area, and page numbering. Lifecycle/audit data (created/modified by-and-when, revision) comes from the existing `AuditableEntity` + revision tables; approval history from the approval engine. Live for Quotation/BOQ/Purchase Order; other construction templates are a phased roll-out (see KNOWN_ISSUES I5).

## Localization impact
Workflows are unchanged by the Arabic/RTL feature — only their **labels/notifications** are translated in the UI. Notification *content* localization (translating the stored message) is a planned enhancement; see [KNOWN_ISSUES.md](KNOWN_ISSUES.md) L2.
