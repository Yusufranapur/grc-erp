# Workflow Architecture Review — G&R Enterprise ERP V2.1

**Date:** 2026-07-08 · **Status:** FOR APPROVAL — no code changes made
**Method:** Four independent deep-dive reviews of the live codebase (data model, workflow/approvals, procurement/cost flows, RBAC/security), every finding backed by `file:line` evidence. The current implementation was deliberately *challenged*, not assumed correct.

---

## 0. Executive Summary

The system has a **strong skeleton**: a single actuals ledger (`CostEntry` keyed by Project × CostCode × CostType), a configurable 3-level approval matrix with SoD, a revisable budget baseline, and a structurally-enforced sales pipeline (Quotation requires BOQ; a won quotation auto-creates the Project and seeds its Budget from line costs).

But the review confirms your core concern. **The system tracks cost well and controls it almost nowhere:**

1. **There is exactly ONE budget gate in the entire system** — Purchase Order approval. All **seven** actual-cost writers (Vendor Invoice, Expense, Material Consumption, Equipment Cost, Fuel, Maintenance, Timesheet) post to the ledger with **zero budget check**. A project can be driven arbitrarily over budget through any of them.
2. **There is no Cost Center layer.** `CostCode` is a tagging dimension, not a control object — it has no allocated/consumed/remaining balances, no status, no gate. Budget control cannot be enforced "at cost-center level" because that level doesn't exist.
3. **There is no Custody module.** Petty-cash / advance-money control is absent: `Expense.PaidBy` just records who typed the entry; nobody has a spending limit of any kind. (A full hierarchical custody design already exists — `CUSTODY_MODULE_REDESIGN.md` — its implementation was removed on 2026-07-05; dead fragments remain in the code and SPA.)
4. **The "3-way match" is actually a 2-way match.** Vendor invoices are capped against the PO but **never against goods received** — you can fully invoice and pay for goods that never arrived.
5. **User-level approval authority is decorative.** `User.ApprovalLimit` is stored and editable but **read by no code anywhere** — any step-eligible approver can approve any amount.

The recommended architecture (Section 3–5) introduces **Cost Center as the financial control backbone** (auto-created on project win, budget distributed across it, every transaction resolving to one, a single central `BudgetGuard` gate used by *all* eight money paths) and **rebuilds Custody on the existing hierarchical design, now anchored to Cost Centers**.

---

## 1. Current Workflow Issues

Severity: 🔴 critical control gap · 🟠 significant · 🟡 improvement

### A. Budget & cost control (the theme)

| # | Issue | Evidence |
|---|---|---|
| A1 🔴 | **No Cost Center module.** CostCode is a passive tag: no balances, no hierarchy of control, no gate. "Budget validation at cost-center level" is impossible today. | `Projects.cs:61` (CostCode = Code/Name/Parent/IsTemplate only) |
| A2 🔴 | **7 of 8 money paths post actual cost with NO budget check**: VendorInvoice (`ApprovalFinalizer.cs:185`), Expense (`:173`), EquipmentCost (`:196`), Timesheet (`ResourcesController.cs:169`), MaterialConsumption (`InventoryOpsController.cs:138`), Fuel (`EquipmentOpsController.cs:118`), Maintenance (`:300`). Only PO approval is gated (`PurchaseOrdersController.cs:198-203`, mirrored `ApprovalFinalizer.cs:70-94`). | as cited |
| A3 🔴 | **A project with no active budget is completely ungated** — the PO gate returns "allow" when no budget exists. | `ApprovalFinalizer.cs:76` |
| A4 🔴 | **No Custody module** — no spending limits, no advance accountability, no user-level money control. `Expense.PaidById` is set to the creator and means nothing financially. | `ExpensesController.cs:103`; DropCustodyModule migration `20260705094404` |
| A5 🟠 | **No cost-reversal path.** `IsReversal`/`ReversesCostEntryId` are modeled and every read filters on them, but **no code ever writes a reversal** — an approved cost document can never be correctly voided. | `Projects.cs:210-214`; all writers forward-only |
| A6 🟠 | **Equipment cost can double-count or escape.** Fuel/Maintenance post their own CostEntry *and* can be re-entered as an EquipmentCost (no cross-source dedupe); their Project/CostCode is *optional*, so unattributed equipment cost silently bypasses the project ledger. | `Equipment.cs:73-108`; `EquipmentOpsController.cs:116-118,298-300` |
| A7 🟡 | Inventory issue valuation is a **user-typed UnitCost** — not StandardCost, not FIFO/WAC. Material cost to the project is manually settable. | `InventoryOpsController.cs:86,114` |

### B. Procurement chain

| # | Issue | Evidence |
|---|---|---|
| B1 🔴 | **"3-way match" never checks the GRN.** `VendorInvoice.GoodsReceiptId` is captured but unused; the match caps only qty/amount vs the PO. Goods never received can be fully invoiced **and paid**. | `VendorInvoicesController.cs:48-88` (no GrnLine read) |
| B2 🟠 | **Direct-to-PO is unrestricted** — a PO needs no Material Request and no RFQ/quote; the competitive-bidding trail is optional end-to-end (MR→RFQ optional, RFQ→PO optional). | `Procurement.cs:80,135`; `PurchaseOrdersController.cs:124-139` |
| B3 🟠 | **GRN is created directly as Approved** — no maker-checker on the receipt that (should) unlock invoicing. | `ProcurementDocsController.cs:224` |
| B4 🟡 | MaterialRequest lines don't require a cost code — the spine key appears only at PO stage. | `Procurement.cs:71` |
| B5 🟡 | **No vendor AP aging report** (client AR aging exists; payables get only a flat register). | `ReportsController.cs:274-305` vs `:373` |

### C. Sales pipeline

| # | Issue | Evidence |
|---|---|---|
| C1 🟠 | **A Draft/Rejected BOQ can be quoted** — quotation creation checks the BOQ *exists*, not that it's Approved. | `QuotationsController.cs:173,195` |
| C2 🟠 | **Estimation is an orphan module.** It must reference a BOQ but *nothing reads it downstream* — it feeds neither the quotation nor the budget (budget seeds from `Quotation.UnitCost`). Internal costing is duplicated between Estimation and Quotation with no link. | `EstimationsController.cs`; consumers: none; `ApprovalFinalizer.cs:286-300` |
| C3 🟡 | Site Survey is optional with no downstream reference — fine as business choice, but the Inquiry status enum (`SiteVisitScheduled`, `BoqPreparation`…) is free-set with no state machine. | `SalesController.cs:55,69` |

### D. Project lifecycle & progress

| # | Issue | Evidence |
|---|---|---|
| D1 🟠 | **No project state machine.** `InProgress` is never set by any flow; any status can be jumped to via the generic update PUT. `Cancelled` has no transition. Closure has a readiness checklist (good) but arbitrary jumps bypass everything before it. | `ProjectsController.cs:76,301-329` |
| D2 🟠 | **Two competing writers clobber `PhysicalProgressPct`** — WBS-task roll-up vs ProgressUpdate; last writer wins. Milestone `Weightage` exists but feeds nothing. | `ProjectOpsController.cs:28-33` vs `:124-129`; `:226-286` |
| D3 🟠 | **RetentionRelease and AdvancePayment are created directly as Approved** — real money movements that bypass the approval engine entirely. | `CollectionsController.cs:193,246` |

### E. Approvals, RBAC, users

| # | Issue | Evidence |
|---|---|---|
| E1 🔴 | **`User.ApprovalLimit` is enforced nowhere** — grep shows zero reads. Any step-eligible user approves any amount. | `Security.cs:45`; no consumer |
| E2 🔴 | **A `Users.Edit` holder can edit their own record** and set their own `ApprovalManagerId` / `ReportingManagerId` / `ApprovalLimit`. Combined with the matrix's empty-role fallback (routes to *the submitter's own manager*), approval routing is gameable. | `UsersController.cs:147-150`; `ApprovalEngine.cs:44-52` |
| E3 🟠 | **Delegation is unscoped and unmanaged**: `Delegation.Module` is never filtered (all-modules pass), there is no create/manage endpoint, and the engine's Delegate action doesn't block delegating a step to yourself. | `ApprovalEngine.cs:166-188,235-268` |
| E4 🟠 | **SoD key mismatch**: engine blocks on `SubmittedById`, legacy paths on `CreatedById` — a proxy-submitted document can be self-approved by its creator (or vice versa). SoD also missing entirely on Fuel/Maintenance/Contracts/EquipmentRequests legacy paths. | `ApprovalEngine.cs:84` vs `Permissions.cs:8-13`; `System_Bug_Report.md:55` |
| E5 🟠 | **No maker-checker on user/role administration** — user create/edit, role grants are single-actor with only after-the-fact audit. | `UsersController.cs` |
| E6 🟡 | Escalation always targets a super-admin, not the next hierarchy level. | `ApprovalEscalation.cs:43` |
| E7 🟡 | Project scoping (`VisibleProjectIdsAsync`) is applied manually per controller (~40 call sites), not as a global filter — every new endpoint is a potential IDOR. | `ProjectScope.cs:12-40` |

### F. Dead code from the deleted Custody module

| # | Issue | Evidence |
|---|---|---|
| F1 🟠 | `CustodyAccount/Transaction/Replenishment` classes still compile (unmapped); `CostEntrySource.Custody/CustodyExpense` enum values orphaned; custody NumberSequences still seeded; **the SPA still ships a full custody UI posting to endpoints that don't exist**. | `Finance.cs:7-50`; `DbSeeder.cs:42-43`; `crud.js:1705-2007` |

---

## 2. Missing Relationships

1. **CostCode → Cost Center** (missing layer): no control object above the tag. → introduce `CostCenter`, with `CostCode.CostCenterId`.
2. **VendorInvoiceLine → GrnLine**: field exists but the match never reads it. → wire received-qty caps.
3. **PurchaseOrder → MaterialRequest**: no FK at all (only PO→VendorQuotation, optional). → add optional `MaterialRequestId` + a policy flag to require it.
4. **Estimation → Quotation**: none. Estimation output should pre-fill `QuotationLine.UnitCost` (single entry of internal cost).
5. **Custody → Project / CostCenter / Expense**: module absent. → new `CustodyAssignment`/`CustodyExpense` anchored to Project + CostCenter, posting to CostEntry.
6. **Milestone → progress roll-up**: weightage stored, never used.
7. **Payments ↔ GRN**: nothing constrains cash-out to goods received (consequence of B1).
8. **User.ApprovalLimit → ApprovalEngine**: field exists, engine ignores it.
9. **Budget ↔ Cost Center**: budget lines allocate to cost codes but no allocation object carries live Allocated/Committed/Consumed/Available balances.

---

## 3. Recommended End-to-End Workflow

Your target flow, mapped onto the system — items marked **NEW** or **FIX** are the changes:

```
Client
  ↓
Inquiry                       (state machine on InquiryStatus — FIX C3)
  ↓
Site Visit / Survey           (optional by policy — unchanged)
  ↓
BOQ  (scope & quantities)     (must be APPROVED before quoting — FIX C1)
  ↓
Estimation (optional)         (pre-fills Quotation UnitCost — FIX C2; single source of truth stays the quotation)
  ↓
Quotation (rate + unit cost)  (already one-screen with live profit — done 2026-07-08)
  ↓
Approval (matrix)             (existing engine)
  ↓
PROJECT CREATION              (existing finalizer)
  ↓
BUDGET CREATION               (existing: auto from quotation costs)
  ↓
COST CENTER CREATION & ALLOCATION   ← NEW (auto in same finalizer; budget distributed across CCs)
  ↓
─────────── EXECUTION (all paths below gated by BudgetGuard at Cost Center level — NEW) ───────────
  ├─ Procurement:  MR → RFQ → Comparison → PO(commit gate) → GRN(maker-checker) → V.Invoice(3-way vs GRN) → V.Payment(dual)
  ├─ CUSTODY:      Assignment(User/Project, from CC) → Custody Expense → Approval → CostEntry + CC consumption   ← NEW
  ├─ Expenses:     Expense → Approval → CostEntry + CC consumption
  ├─ Inventory:    Material issue → CostEntry + CC consumption
  ├─ Equipment:    EquipmentCost / Fuel / Maintenance → CostEntry + CC consumption (attribution REQUIRED — FIX A6)
  └─ Labor:        Timesheet → CostEntry + CC consumption
  ↓
Progress Tracking             (ONE writer policy — FIX D2)
  ↓
Billing (SOV, retention, advance)  (existing, solid)
  ↓
Collections (maker-checker)   (existing, solid; RetentionRelease/Advance → route via engine — FIX D3)
  ↓
Project Closure               (existing readiness checklist + state machine — FIX D1;
                               requires: custody settled, CCs closed — NEW)
```

---

## 4. Proposed Cost Center Module (the control backbone)

### 4.1 Design principle — one dimension, not two

The single most important design decision: **do NOT bolt a second costing dimension next to CostCode.** That would force double data-entry on every transaction — the exact disease this review is meant to cure. Instead:

> **Cost Center = the control & allocation layer. Cost Code = the detail line beneath it.**
> Every existing transaction already carries `CostCodeId`; adding `CostCode.CostCenterId` means **every transaction resolves to its Cost Center automatically, with zero new data entry.**

### 4.2 Data model

```
CostCenter
├─ Id, ProjectId (required)            — every CC belongs to one project
├─ Code (unique per project, "CC-01")   — auto-numbered
├─ Name                                 — e.g. "Civil Works", "MEP", "General"
├─ ParentCostCenterId (nullable)        — optional sub-cost-centers (1 level recommended)
├─ AllocatedBudget                      — distributed from the project Budget
├─ CommittedAmount   (denormalized)     — Σ approved PO lines (net of relief) in this CC
├─ ConsumedAmount    (denormalized)     — Σ actual CostEntries in this CC
├─ AvailableAmount   (computed persisted: Allocated − Committed − Consumed, CHECK ≥ 0 unless overridden)
├─ Status: Active / Frozen / Closed     — Frozen blocks new transactions; Closed at project closure
└─ AuditableEntity base (soft delete OFF for this entity — control objects don't vanish)

CostCode  + CostCenterId (nullable for global templates, REQUIRED for project cost codes)
BudgetLine (unchanged — allocation is derived: CC.AllocatedBudget = Σ BudgetLines of its CostCodes)
CostEntry  + CostCenterId (stamped at post time from the cost code — fast roll-ups, immutable)
```

### 4.3 Behavior

1. **Auto-creation on project win** — `FinalizeQuotation` (which already creates Project + Budget) additionally creates:
   - one **Cost Center per costed quotation line group** (default: a single "General" CC if lines aren't grouped; PM can restructure while budget is unlocked),
   - assigns each auto-created CostCode to its CC,
   - distributes `AllocatedBudget` = Σ its budget lines.
2. **Budget redistribution** — moving allocation between CCs is a `Budgets.Edit` action while unlocked; after baseline lock, only via Change Order (which already updates budget lines → CC allocations follow).
3. **The BudgetGuard (single central gate)** — one service, `IBudgetGuard`:
   - `CheckAsync(costCenterId, amount, stage)` where stage ∈ {Commitment, Actual}
   - Called from `ApprovalFinalizer.PreApproveErrorAsync` for **every** routed money doc (PO, VendorInvoice, Expense, EquipmentCost) **and** from the ops approve paths (Timesheet, MaterialConsumption, Fuel, Maintenance, CustodyExpense).
   - Over-limit → 409 with a clear message ("CC-02 MEP has 1,240.500 KD available; this document needs 1,900.000 KD").
   - **Policy switch per company** (AppSetting): `Block` (default) / `WarnAndAllow` / super-admin override (audited `IsSoDOverride`-style).
   - Balances updated **atomically** (single conditional UPDATE, the technique from the custody spec) at approve time; reversals credit back.
4. **A project with no budget/CCs = frozen execution** (fixes A3): money documents are blocked with "Set up the project budget first" instead of silently ungated.
5. **Real-time tracking UI** — the Project Hub cost ledger gains the CC dimension: Allocated / Committed / Consumed / Available per CC with drill-down to cost codes and entries.

### 4.4 What this fixes
A1, A2, A3 (gates everywhere, at CC level) · gives Custody its anchor · turns the misleading budget-tag model into actual budget *control*.

---

## 5. Proposed Custody Module (revived, Cost-Center-anchored)

Revive the already-designed hierarchical model (`CUSTODY_MODULE_REDESIGN.md` Part B) — it solved concurrency, hierarchy, and audit correctly — with **one structural change**: custody money is earmarked **from a Cost Center**, so custody spending consumes CC budget like every other path.

### 5.1 Data model

```
CustodyAssignment                       — "X entrusts Y with an amount"
├─ AssignmentNo (CUA-YYYY-####)
├─ AssignerId → User                    — who gave the money
├─ AssigneeId → User                    — who holds it (spending limit = this assignment)
├─ ProjectId (required) + CostCenterId (required)   ← the NEW anchor
├─ ParentAssignmentId (nullable)        — sub-custody chains (depth ≤ 10, cycle-blocked)
├─ AssignedAmount / SubAssigned / Spent / Returned (denormalized)
├─ Available (persisted computed: Assigned − SubAssigned − Spent − Returned, CHECK ≥ 0)
└─ Status: Active / Exhausted / Settled / Cancelled / Suspended

CustodyEntry     — append-only ledger (ASSIGN, SUB-ASSIGN, EXPENSE, RETURN, ADJUSTMENT, REVERSAL); balances rebuildable
CustodyExpense   — (CUX-YYYY-####) Draft→Submit→Approve; REQUIRED CostCodeId (within the assignment's CC)
CustodyReturn    — (CUR-YYYY-####) maker-checker return of unspent money
```

### 5.2 Flow (matches your required chain)

```
Custody Creation (root: Finance/Admin funds a holder from a CC allocation)
  ↓ User Assignment (optional sub-assignment down the hierarchy)
  ↓ Expense Entry   (holder records spend; BLOCKED beyond Available — atomic conditional debit)
  ↓ Approval        (existing matrix, DocType=CustodyExpense; SoD applies)
  ↓ Budget Consumption (BudgetGuard Actual-stage check at the CC)
  ↓ Cost Center Update (CostEntry posted, Source=CustodyExpense, CC.Consumed += amount)
  ↓ Settlement      (returns + every-fils-accounted closure; project closure requires all custody Settled)
```

### 5.3 Controls carried over from the previous design
Atomic check-and-debit (no overspend race) · relationship-based access (assignee sees only own node; creator sees subtree; others 404) · cancel requires zero downstream spend · user deactivation blocked while holding active custody · append-only ledger + AuditLog + approval trail (3 audit layers).

### 5.4 Cleanup of the dead remnant (F1) happens as part of this build: old entities/enums/seeds/SPA surface replaced by the new module.

---

## 6. Database Changes Required

| # | Change | Type |
|---|---|---|
| 1 | **`CostCenters` table** (§4.2) + indexes (ProjectId, Status) + CHECK (Available ≥ 0) | New table |
| 2 | `CostCodes.CostCenterId` (nullable, FK; required-by-validation for project codes) | Column |
| 3 | `CostEntries.CostCenterId` (stamped at post; backfill from cost code) | Column |
| 4 | **`CustodyAssignments`, `CustodyEntries`, `CustodyExpenses`, `CustodyReturns`** (§5.1) + persisted computed columns + CHECKs + unique filtered index on `CostEntries(Source,SourceId)` for custody | New tables |
| 5 | `VendorInvoices` match: no schema change; **logic** reads `GrnLine.QtyReceived` (B1). Optional policy column `PurchaseOrders.RequiresGrn` | Logic + optional column |
| 6 | `PurchaseOrders.MaterialRequestId` (nullable FK) + AppSetting policy "PO requires MR/RFQ above X KD" | Column |
| 7 | Reversal writers: no schema change (`IsReversal` exists) — implement void endpoints per cost doc | Logic |
| 8 | Remove dead custody classes/enums/number-sequences/SPA surface | Cleanup migration |
| 9 | `Delegations`: managed via new endpoint; enforce `Module` scope filter; self-delegation block | Logic |
| 10 | Project state machine: no schema change (statuses exist) — transition endpoints + guard on generic update | Logic |
| 11 | AppSettings: `Budget.EnforcementMode` (Block/Warn), `Procurement.RequireGrnMatch`, `Procurement.DirectPoCeiling` | Seeds |

All migrations are additive except #8; current prod data is small (4 projects, 1 budget, 0 cost entries) so backfill is trivial.

---

## 7. High-Priority Fixes (proposed build order)

**Phase 1 — Cost Center backbone** 🔴 *(the prerequisite for everything)*
1. CostCenter entity + auto-creation on win + Hub UI (Allocated/Committed/Consumed/Available)
2. `BudgetGuard` central gate wired into **all 8** money paths (fixes A2) + no-budget-means-blocked (A3) + enforcement-mode policy
3. Backfill CCs for the 4 existing prod projects

**Phase 2 — Custody module** 🔴
4. CustodyAssignment/Entry/Expense/Return + approval integration + atomic balances
5. Dead-custody cleanup (F1)
6. Custody settlement added to project-closure readiness

**Phase 3 — Procurement integrity** 🟠
7. Real 3-way match: invoice qty ≤ received qty when GRN linked; `RequireGrnMatch` policy (B1)
8. GRN maker-checker (B3); PO→MR link + direct-PO ceiling policy (B2)
9. AP aging report (B5)

**Phase 4 — Approval & RBAC hardening** 🟠
10. Enforce `ApprovalLimit` in engine eligibility (or explicitly retire the field) (E1)
11. Self-edit guard: users cannot set their own manager/limit; sensitive user-admin actions get maker-checker (E2, E5)
12. SoD key alignment (Submitted **and** Created) + add SoD to Fuel/Maintenance/Contracts paths (E4)
13. Delegation endpoint + module scoping + self-delegation block (E3)

**Phase 5 — Lifecycle & polish** 🟡
14. Project state machine (D1); single progress-writer policy + milestone weightage decision (D2)
15. RetentionRelease/AdvancePayment through the approval engine (D3)
16. Cost-reversal (void) endpoints for cost documents (A5)
17. Estimation → pre-fills Quotation UnitCost, or formally retire the module (C2); BOQ must be Approved to quote (C1)
18. Fuel/Maintenance attribution required or folded into EquipmentCost-only posting (A6)

---

## 8. Final Architecture Diagram

```
                                   ┌─────────────────────────── MASTERS ────────────────────────────┐
                                   │  Clients · Vendors · Items · Materials · Equipment · Resources  │
                                   │  Users/Roles/Permissions · Departments · Cost-Code Templates    │
                                   └────────────────────────────────┬─────────────────────────────────┘
                                                                    │
  SALES PIPELINE                                                    ▼
  Client → Inquiry → Site Survey → BOQ ──(approved)──► Quotation (rate + unit cost, live profit)
                          (optional)   ▲                    │
                                       │                    │ Estimation (optional) pre-fills UnitCost
                                       └────────────────────┘
                                                            │  APPROVAL MATRIX (1–3 steps, SoD,
                                                            ▼   escalation, ApprovalLimit enforced)
                                             ┌──────────────────────────┐
                                             │        PROJECT           │ state machine:
                                             │  ContractValue = quote   │ Planning→InProgress→Completed→Closed
                                             └──────┬───────────────────┘
                                                    │ auto on win
                              ┌─────────────────────┼──────────────────────┐
                              ▼                     ▼                      ▼
                        ┌──────────┐        ┌──────────────┐        ┌────────────┐
                        │  BUDGET  │───────►│ COST CENTERS │◄───────│ Change     │
                        │ baseline │ alloc  │  (NEW core)  │ revise │ Orders     │
                        └──────────┘        │ Alloc/Commit/│        └────────────┘
                                            │ Consumed/    │
                                            │ Available    │
                                            └──────┬───────┘
                                                   │  ⛔ BudgetGuard — ONE central gate,
                                                   │     checked at EVERY approval below
        ┌──────────────┬──────────────┬────────────┼─────────────┬──────────────┬─────────────┐
        ▼              ▼              ▼            ▼             ▼              ▼             ▼
   PROCUREMENT     CUSTODY (NEW)   EXPENSES    INVENTORY     EQUIPMENT       LABOR       (all lines carry
   MR→RFQ→Compare  CC-funded       Expense──►  Material      EquipCost/     Timesheet     CostCode → CC)
   →PO (commit)    Assignment      approval    issue         Fuel/Maint     approval
   →GRN (checked)  →sub-assign     │           (on-hand +    (attribution   │
   →V.Invoice      →CustodyExpense │           valuation)    required)      │
    (3-way w/ GRN) →Return/Settle  │           │             │              │
   →V.Payment(dual)│               │           │             │              │
        │          └───────┬───────┴───────────┴──────┬──────┴──────────────┘
        │                  ▼                          ▼
        │          ┌────────────────────────────────────────┐
        └─────────►│      COST ENTRY LEDGER (single truth)  │──► CC.Consumed ▲ · commitment relief
                   │  (Project × CostCenter × CostCode ×    │
                   │   CostType · reversible · append-only) │
                   └───────────────┬────────────────────────┘
                                   ▼
                    PROGRESS (single writer) → EVM/S-curve
                                   ▼
                    BILLING  (SOV · retention · advance)  → anti-double-billing
                                   ▼
                    COLLECTIONS (maker-checker) · RetentionRelease/Advance via engine
                                   ▼
                    PROJECT CLOSURE  (readiness: billed, collected, retention, punch,
                                      RFIs, budget, CUSTODY SETTLED, CCs CLOSED)
```

---

## 9. Decisions needed before build

1. **Cost Center granularity default** — auto-create one CC per costed quotation line, or one "General" CC per project that the PM subdivides? *(Recommend: one General CC by default + easy split screen — avoids clutter on small projects.)*
2. **Enforcement mode default** — hard **Block** on over-budget (recommended) or Warn-and-allow with audit?
3. **Estimation module** — wire it (pre-fill quotation costs) or retire it? *(Recommend: wire it as optional; retiring loses nothing functionally but the screen exists.)*
4. **`ApprovalLimit`** — enforce it in the engine (recommended) or remove the field?
5. **Direct PO policy** — allow direct POs up to a ceiling (e.g. 1,000 KD) and require MR+RFQ above it? What ceiling?
6. **Custody root funding** — who may create root custody assignments? *(Previous spec said CFO/Finance only.)*
