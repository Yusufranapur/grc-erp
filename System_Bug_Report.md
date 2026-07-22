# System Bug Report — G&R Construction ERP V2.1 (Production Stabilization)

**Date:** 2026-07-07 · **Environment audited:** live production (`GRC_ERP_Prod`, IIS :8081 behind cms.mashayeikhconstruction.com) + code at `D:\New G&R`.
**Method:** 10 parallel read-only code-review passes (security/RBAC, approval engine, financial logic, recent-feature regression, SPA, validation, performance, dashboards, procurement, inventory/equipment/admin) + read-only SQL integrity queries on the production database. **No test data was written to production. No code was changed during the audit.**

Each finding was triaged against the source; the ones marked **✓verified** were re-read and confirmed by the orchestrator directly. Severity reflects real-world exploitability/impact at this deployment (≈6 users, small-but-growing data).

---

## Executive summary

Production data integrity is **sound**: the sales chain (Client→Inquiry→BOQ→Quotation→Project) has zero orphans/mismatches, all document totals reconcile, no duplicate document numbers, and no self-approvals exist in the live decision history. The defects are almost entirely **latent code paths** — things a user *could* do that would corrupt data or leak information, not corruption that has already happened. The dominant theme (found independently by 4 agents) is a single architectural gap: **business gates live in the per-document controllers, but the Approval Center and post-submit edits reach the engine/finalizer directly, bypassing them.**

Counts: **8 Critical, 19 High, ~22 Medium, ~15 Low** (after de-duplication).

---

## CRITICAL

**C1. Approval-Center decisions bypass every controller-level financial gate.** ✓verified
`ApprovalsController.Decide` → `ApprovalEngine.DecideAsync` → `ApprovalFinalizer.FinalizeAsync`. For PurchaseOrder/Payment/VendorPayment/Invoice the finalizer only sets status Approved (`ApprovalFinalizer.cs:87-93`). The PO budget gate (`PurchaseOrdersController.cs:196-203`), client-payment overpay cap (`CollectionsController.cs:104-108`) and invoice anti-double-billing exist **only** in the document screens' own `/approve`. Since the Approval Center inbox is the *primary* approval surface for matrix-routed docs, an over-budget PO or an over-paying receipt is committed with no gate and no override recorded. **Root cause of C2, and of several High findings.**

**C2. Money documents are editable while Submitted (maker-checker bypass).** ✓verified
`VendorPayment.Update` (`ProcurementDocsController.cs:76`) and `MaterialRequest.Update` (`MaterialRequestsController.cs:85`) block only `Approved` — a Submitted doc's amount/lines/FKs can be rewritten *after* approval routing chose its band and *while* the checker reviews it. Maker submits 100 KD, edits to 100,000 KD, checker approves the stale request. (`VendorQuotation` same, `RfqController.cs:220`.)

**C3. Vendor payments have no amount validation.** ✓verified
`ProcurementDocsController.cs:52-80`: no cap vs invoice total, no sum-of-prior-payments, no check the invoice is Approved, accepts 0 and (via CHECK→500) negative. Pay 10,000 KD twice against a 100 KD invoice; AP dashboards then *hide* the overpayment (`Math.Max(0, Total−Paid)`).

**C4. Negative material-consumption inflates stock and deflates project cost.** `InventoryOpsController.cs:106-135`
`Quantity`/`UnitCost` never sign-checked; approve guard `if (Quantity > onHand)` always passes for a negative; posts `StockTxn{Out, -100}` → on-hand *rises* 100, paired `CostEntry.Amount` negative. No DB CHECK on `MaterialConsumptions`.

**C5. Negative EquipmentCost / Fuel / Maintenance amounts post to the cost ledger.** ✓verified (EquipmentCost)
`EquipmentCostController.cs:86-115`, `EquipmentOpsController.cs:67/81/245/259`. No `InputGuards`, no DB CHECK. A −5,000,000 KD equipment cost, once approved, reduces project Actual and *frees* budget headroom — a lever to defeat the PO budget gate.

**C6. GRN quantities unguarded → phantom stock + over-receipt headroom.** `ProcurementDocsController.cs:207-236`
Negative `QtyReceived` passes over-receipt check and lowers the cumulative received sum; `QtyAccepted` never validated vs `QtyReceived`; no CHECK on `GrnLines`. GRN delete doesn't reverse its `StockTxn` rows and leaves the received-qty sum poisoned.

**C7. 3-way match defeated by duplicate PO-line references in one document.** `VendorInvoicesController.cs:59-79`, `ProcurementDocsController.cs:207-219`
Prior-billed sums come from the DB only; each payload line is checked independently with no in-request accumulation. Two lines against the same `PoLineId`, each at the remaining qty, both pass → 2× the PO line billed/received.

**C8. Master-data deletes / unguarded negatives surface as raw HTTP 500.** `Program.cs` (no `IExceptionHandler`)
No global exception handler is registered, so any `DbUpdateException` (a CHECK-constraint violation from a negative amount, or an FK conflict) returns an uncaught 500 with a stack context instead of a friendly 400/409. (Most *deletes* are soft — the interceptor converts `Remove` to soft-delete — so the dominant 500 trigger is CHECK violations from the unguarded numeric inputs above, and the dominant delete failure mode is silent orphaning; see M-cluster.)

---

## HIGH

**H1. Fixed header discount is unbounded → negative quotation total → negative project ContractValue.** ✓verified
`QuotationsController.ValidateInput:49-58` caps percent discounts and line fixed discounts, but a *fixed header* discount is only checked non-negative. Lines 10,000 + fixed header discount 50,000 → GrandTotal −42,000 → `FinalizeQuotation` seeds `Project.ContractValue = −42,000`, poisoning margin/EAC KPIs. No DB CHECK on `Quotations.GrandTotal`/`Projects.ContractValue`.

**H2. `FinalizeChangeOrder` is the only non-idempotent finalizer.** ✓verified
`ApprovalFinalizer.cs:156-181` lacks the `if (Status==Approved) return` guard that Expense/VendorInvoice/EquipmentCost/Invoice/Quotation all have. A double-finalize (race, or `/change-orders/{id}/approve` racing `/approvals/{id}/decide`) applies `ContractValueDelta` and every budget-line delta twice.

**H3. Self-approval (SoD) block missing on all `Move()`-pattern approvals.** ✓verified (Fuel/Maintenance)
`Sod.BlocksSelfApproval` absent from Fuel & Maintenance (`EquipmentOpsController.cs:100,278`), Contracts (`ContractsController.cs`), EquipmentRequests. A user with `Equipment.Edit`+`Equipment.Approve` creates and self-approves a fuel/maintenance order, posting a real `CostEntry`.

**H4. `Delegation.Module` scope is ignored.** `ApprovalEngine.cs` (`PendingForAsync`/`IsEligibleAsync`)
Delegation is matched on user/date only; a manager delegating "Expenses" cover becomes a valid approver for *every* doc type for the window.

**H5. Client-copy PDF leaks (recent PDF-audience feature).**
- Estimation client copy strips the "Internal costing — not for client issue" note and dresses the internal cost sheet as a client deliverable (`DocumentPdfController.cs:38` note is in the strip list; Estimation permits Client audience with only `Estimation.Read`).
- Variation Order client copy prints internal **Budget change/impact (KD)** (`DocumentPdfController.cs:77,80`) — not in the strip list, Totals never stripped.
- Daily Site Report & Progress Report internal **Notes** reach the client copy via `BodyParagraphs` (only `m.Notes` is nulled, not `BodyParagraphs`) (`DocumentPdfController.cs:143,166`).

**H6. PDF Templates admin "Save" is double-JSON-encoded and always 400s (recent-feature regression).** ✓verified-by-2-agents
`crud.js` PDF-templates Save passes `body: JSON.stringify({options})` but `_api` already `JSON.stringify`s the body → server gets a string literal → `[FromBody]` fails. **No PDF template setting can be saved.**

**H7. Stored XSS via unescaped `<select>` option text on "Add line".** `crud.js` `wireLines` add-handler
New line rows are built with an *identity* escaper (`escapeHtml:(s)=>s`), so a cost-code/material/equipment name like `</select><img src=x onerror=…>` executes in the editor's (or approver's) session on any doc with select line-columns.

**H8. Attribute-breakout XSS + broken Edit on WBS task names.** `crud.js` WBS `rowHtml`
`data-edit='${escapeAttr(JSON.stringify(meta))}'` in a single-quoted attribute, but `escapeAttr` only escapes `"`. A task name with `'` injects an event handler; an innocent `Owner's scope` truncates the JSON and makes the task uneditable.

**H9. ProjectFinancials "Received"/"Outstanding" counts payments of every status.** ✓cross-checked
`ProjectFinancials.cs:56-57` (and s-curve) sum payments with no `Status==Approved` filter — a Draft or **Rejected** receipt permanently inflates the Project Hub's Received and understates Outstanding, contradicting the Executive dashboard (which filters Approved) and the maker-checker premise.

**H10. Equipment dashboard fuel/maintenance costs sum all statuses.** `AnalyticsController.cs:226-256`
A Rejected 5,000 KD maintenance order still adds to the Equipment dashboard "Maintenance cost", disagreeing with the Maintenance-centre "Cost YTD" (Approved-only) on the adjacent screen.

**H11. Off-PO vendor-invoice lines are completely uncapped and can carry foreign cost codes.** `VendorInvoicesController.cs:51-79`, `ApprovalFinalizer.cs:117`
`PoLineId=null` lines skip all matching, and the only budget gate in the system is at PO commitment — so an off-PO line posts unlimited Actual with no control, optionally against another project's cost code (no ownership check). Also `VendorInvoice.Update` skips the *entire* match when the PO was soft-deleted (`po==null`).

**H12. Users/Roles update-path duplicate & FK gaps → 500 or imposter role.**
`Users.Update` doesn't re-check username uniqueness (→500 on collision) and Email is never dup-checked even on Create (→500); `Role.Update` has no duplicate-name check and `Role.Name` has no unique index, so a `Roles.Edit` holder can rename "Viewer"→"Admin" — and the name-based Super-Admin/Admin protections then *shield* the imposter. Bogus `RoleIds`/`PermissionId` (`Users`, `Roles.SetMatrix`) → FK 500.

**H13. `/approvals/stamps` has no permission gate and no project scope.** ✓verified-by-2-agents
`ApprovalsController.cs:167-186` is only `[Authorize]`. Any authenticated user (even Viewer) can POST arbitrary entityType+ids and harvest approver names + approval timestamps for projects they can't see.

**H14. Estimation PDF endpoint & Estimation Update/Delete skip the scope check their siblings enforce.**
`DocumentPdfController.cs:29-42` (Estimation PDF) omits `CanSeeAsync`; `EstimationsController` Update/Delete omit the `CanSeeBoqAsync` gate that `Get` uses — cross-project read/mutate of internal cost sheets by id enumeration for an `Estimation.*` holder.

**H15. Approval Center approve/reject use native `confirm()`/`prompt()` — Enter approves.** `crud.js` approval-center `act()`
Deliberately-safe `grcConfirm` (ignores Enter) is bypassed on the highest-stakes screen; a stray Enter approves.

**H16. One permanently-failing email stalls the whole notification queue for ~3 days.** `NotificationEmailer.cs:49-55`
The loop `break`s on the first send failure; a single bad recipient blocks all later notifications for all users until the row ages past the 3-day cutoff.

**H17. Microsoft sign-in (when enabled multi-tenant) allows account takeover via unverified `email` claim; also bypasses lockout.** `MicrosoftAuthService.cs:49,108-134`, `MicrosoftAuthController.cs:90-101`
Blank `MicrosoftTenantId` defaults to `organizations` (any tenant) and matching is by attacker-settable `email`/`preferred_username`; `Locked` status is not rejected and is reset on MS login. **Feature is OFF in production** → not currently exploitable, but the default invites misconfiguration.

**H18. VendorInvoice/GRN/PO receive/invoice against unapproved POs; unvalidated warehouse/cost-code FKs.** `ProcurementDocsController.cs:202-219`, `VendorInvoicesController.cs:104-118`
No `po.Status` check on GRN/vendor-invoice create; `WarehouseId`/`CostCodeId` unvalidated → FK 500 or cross-project stock/cost.

**H19. Check-then-act races on every money gate (no transaction/RowVersion).**
PO budget gate, client-payment cap, retention release, stock/consumption, vendor-invoice caps all read-then-save without a serializable transaction or optimistic-concurrency token. Low probability at ~6 users but structurally unguarded. `RowVersion` exists on every entity but no controller round-trips it.

---

## MEDIUM (grouped)

- **M1. Enum inputs accepted as raw ints** (Status/CostType/OwnershipType/MaintenanceType/CommitmentType across Equipment/Expense/PO/VendorInvoice/User/Inquiry): out-of-range values (e.g. `status:999`) deserialize and store, breaking status-driven logic.
- **M2. FK "ownership"/existence not validated** on many assignment/link fields (AssignedPm/SiteEngineer, EquipmentId on updates, Rfq.MaterialRequestId, Survey.InquiryId, Department.ParentDepartmentId incl. self-parent cycle) → FK 500 or silent cross-project links.
- **M3. Master-data deletes orphan children** (Material/Warehouse/Equipment/Vendor deletable while referenced): soft-delete hides the FK error but strands stock/allocations and shows "?" in reports; `MaterialRequest.Delete` has **no status guard** (an Approved MR is deletable).
- **M4. Dashboard basis mismatches** (all cosmetic but user-visible): "Committed" = header Total on Procurement dash vs ex-VAT PoLine−relief elsewhere; Hub Outstanding gross vs Executive net; Hub "Retention held" doesn't subtract releases; "Billed" KPI (GrandTotal) vs cash-flow "Billed" series (NetPayable); "Pending approvals" KPI counts company-wide project-less requests not scoped to the viewer.
- **M5. Inquiry funnel status never advances** (all prod inquiries sit at `New` despite approved BOQs / a won project) and `Inquiry.Status` is directly settable to any value (incl. `Won`) via edit, bypassing the quotation-approval path.
- **M6. RetentionRelease & AdvancePayment post directly as Approved** (no maker-checker, unlike client payments) with weak FK checks; advance recovery validated at submit only (parallel invoices under-bill).
- **M7. Equipment double-booking guard client-bypassable** (`allowOverlap` from request body) and racy; utilization hours unvalidated → feed auto-billing.
- **M8. Dead cost-reversal machinery**: nothing sets `IsReversal=true`, and every aggregate filters `!IsReversal`; approved cost postings can't be corrected in the ledger, and if wired up the filter is inverted.
- **M9. Deleting a Submitted document strands its Pending approval request** in every approver's inbox forever (delete guards block only Approved).
- **M10. Routing fallback edge cases**: memberless role + no manager → un-actionable step; same fallback manager on two steps → cross-step-SoD deadlock. Config-dependent.
- **M11. Reverse-approval leaves stale `DocumentApproval` stamps** → a reversed-to-Draft doc still shows "Approved by X" in lists / register.
- **M12. Delegate/Forward target unvalidated** (existence/active/deleted); can point a step at a login-disabled user.
- **M13. Submit→Route not atomic** and no unique-Pending index → a rare double-submit can create two Pending requests or a Submitted doc with none (silently falls to legacy single-step, skipping the matrix).
- **M14. PDF "Date" meta printed from raw UTC** (`CreatedAtUtc.ToString`) next to Kuwait-labelled timestamps → off-by-one for docs created in the late Kuwait evening.

## LOW (grouped)

- **L1. CSV list-export formula injection** (`=`,`+`,`-`,`@` unescaped) — the analytics exporter guards this, the list exporter doesn't. (Also: the analytics guard prefixes `'` to negative numbers, breaking numeric sort.)
- **L2. Anonymous QR-verify endpoint is enumerable/unthrottled** (by design, but harvests doc numbers/status).
- **L3. Login response distinguishes disabled/locked vs wrong-password** → username enumeration.
- **L4. Pagination params unvalidated** (`pageSize` unbounded, `page=0/negative` → `Skip(-N)` 500).
- **L5. Free-text fields unbounded** (`nvarchar(max)`), blank-name via `" "` on many Update paths, no vendor real-invoice-number field (double-entry of the same physical bill), unbounded `Rating`/`ApprovalLimit`/`DefaultVatPct`/`Designation.Level`.
- **L6. Project Hub "← Projects" / sidebar Projects link dead** after opening a project (hash unchanged → no `hashchange`).
- **L7. RTL/i18n gaps** on newer components (PDF chooser, approval tabs, quick-pills, native `confirm/prompt` dialogs untranslatable; `grc-act-menu`/`grc-pdf-opt`/toast not flipped in rtl.css).
- **L8. Misc SPA**: single-copy PDF `window.open` popup-blocked after slow generation; empty last page after deleting last row; Gantt tooltips never render; 401-mid-modal renders login under the modal; PDF chooser can stack; ~150 lines dead custody UI.
- **L9. Emailer**: `AppUrl` hard-coded to prod; possible duplicate send if two app instances share the DB; zero emails when submitter has no manager configured.

## Performance (separate track — not defects, scaling risks)

- **P1. Pending-approvals inbox + badge** (`ApprovalEngine.PendingForAsync`) materializes the whole pending table and filters in memory; polled every 60 s per tab. Push the predicate into SQL.
- **P2. N+1 doc-number lookups** in approvals inbox/register — each loads the full document entity for one `*No` string. Batch per type or stamp `DocNo` on the request.
- **P3. List endpoints `Include(Lines)`** on ~10 controllers serialize every child line into list rows (no `AsSplitQuery`). Header-only projection for `List`.
- **P4. Unindexed periodic scans**: `Notifications` (emailer, 60 s) and `ApprovalRequests(Status)` (escalator, 5 min); CashFlow/BudgetLine aggregated in memory; `AuditLogs` filter columns unindexed. Add filtered/covering indexes; group in SQL.

## Production data (read-only findings — legacy artifacts, not active corruption)

- **D1. Orphan approval artifacts** from the earlier "Al Muthanna" hard-delete: `ApprovalRequests` 1 & 5 and `DocumentApprovals` 1 & 2 reference Quotations 1 & 2 which no longer exist; `Project PRJ-00003` has `SourceQuotationId=1` (deleted) and `ContractValue=0`, Status Closed. Cosmetic (register/stamp display); safe to clean with a backup.
- **D2. `BOQ-2026-0002` (Approved) is alive under soft-deleted Inquiry `INQ-2026-0003`** — a real dangling parent (leftover from the same cleanup). Low impact.
- **D3.** 4 quotations (QTN-0005..0008) sit **Submitted** with 22-hour-old pending approvals (not yet past their 48 h due date) — **business follow-up, not a defect.**
- Chains, totals, numbering, self-approval history, notifications→user, refresh-token expiry: **all clean (0 issues).**

---

## Fix plan (see Production_Readiness_Report.md for status)

Batch 1 (this stabilization deploy) targets every Critical/High with a clear, low-regression fix: engine-level financial gates (C1), submitted-lock (C2), input guards across all money/qty inputs (C3–C6, H1), in-request match accumulation (C7), a global `DbUpdateException`→400/409 handler (C8), ChangeOrder idempotency (H2), Move()-SoD (H3), client-copy leak fixes (H5), the PDF-templates save fix (H6), SPA XSS/CSV/confirm fixes (H7,H8,H15,L1), dashboard status filters (H9,H10), `/approvals/stamps` + Estimation scope gates (H13,H14), emailer skip-on-failure (H16), and PDF-date Kuwait fix (M14). Concurrency/RowVersion (H19), Microsoft-multitenant hardening (H17 — feature off), enum-range validation (M1) and the Medium/Low tail are documented with recommendations; the legacy data artifacts (D1/D2) are cleaned with a pre-change backup.
