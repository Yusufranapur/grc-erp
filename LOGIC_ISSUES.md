# LOGIC_ISSUES — Business-logic & financial-correctness defects
_G&R Enterprise ERP V2.1 · QA 2026-07-12. Confidence: **[confirmed]** = proven live or by direct code read; **[code]** = read in source; **[plausible]** = race/edge not reproduced under serial testing._

Severity key: 🔴 Critical · 🟠 High · 🟡 Medium · 🟢 Low

---

## 🔴 CRITICAL

### C-1 · Approval routing crashes for any amount outside the matrix bands — **[confirmed live]**
`ApprovalEngine.RouteAsync` (`src/GRC.Web/Services/ApprovalEngine.cs:61`) dereferences `rule.EscalationHours` when `rule` is `null`. `rule` is legitimately null whenever a document's amount matches **no** active `ApprovalMatrixRule` band — a case the surrounding code (lines 43–56) explicitly intends to support by falling back to the submitter's approval manager. Line 61 crashes before that fallback runs.
- **Reproduced:** custody-expense submit (amounts 100 and 50) → `HTTP 500 System.NullReferenceException … ApprovalEngine.cs:line 57`. Document left `Submitted` with **no approval request** → a normal user is dead-ended; only a super-admin can limp it through by approving directly (which skips proper routing/audit).
- **Blast radius:** every routable document type (expense, PO, vendor invoice, custody, budget change, RFQ award, retention, advance…) whose amount exceeds the top configured band or falls in a gap. Custody clearly has no matching band today, so **the entire custody-expense workflow is broken for non-super-admins.**
- **Fix:** `rule.EscalationHours` → `rule?.EscalationHours` (one character). Then seed/verify catch-all matrix bands per doc type. Add a regression test: submit a document with an amount above all bands.

---

## 🟠 HIGH

### H-1 · Change orders are banded on `ContractValueDelta`, not `BudgetDelta` — **[code]**
`ApprovalFinalizer.cs:46` + `ChangeOrdersController.cs:114`. An Internal CO with `ContractValueDelta = 0` but `BudgetDelta = 500,000` routes at **amount 0** (lowest band), passes any personal `ApprovalLimit`, then inflates `RevisedAmount` by 500k. Because budget is the BudgetGuard denominator, a low-band approver indirectly unlocks unlimited downstream PO/expense spend. CO lines also accept absurd/negative values (negative is legitimate for reductions, but there is no sanity ceiling). **Fix:** route/band on `max(|ContractValueDelta|, |BudgetDelta|)`.

### H-2 · Two BI reports over-share vs their own module — **[confirmed by cross-check]**
`ReportsController.cs:974` (quotation-margins) treats bare `Quotations.Read` as privileged and returns the **entire** quotation register (value, internal cost, margin) though `QuotationsController.List` restricts the same user to their owner chain. `ReportsController.cs:1193` (custody-summary/ledger) treats `Custody.Read` as privileged though the module requires `Custody.FullControl`. Net: a salesperson exports every colleague's margins; any custody user sees every holder's balances. **Fix:** align the report "privileged" predicate to each module's gate (FullControl / owner-scope), else fall back to scoped rows. _Also confirmed in this review: `rajifaraj` (Quotations.Read) saw the full quotation-margins register during R2 testing — previously mis-attributed as "by design"._

### H-3 · RFQ award authority/limit evadable via still-editable winning quote — **[code]**
The routed document for an award is the `Rfq`, and its frozen `req.Amount` comes from the winning `VendorQuotation` at recommend time. But `VendorQuotationsController.Update` only locks when the **VQ** is `Approved`; during a pending award the VQ is still `Submitted` and editable. Recommend a 100 KD quote (routes to a junior within limit) → edit the same VQ up to 1,000,000 → junior approves against the stale band/limit → `FinalizeRfqAward` cuts a 1,000,000 PO. Only the budget gate re-reads live totals. **Fix:** lock VQ edits once its RFQ has an open award request, or re-derive `req.Amount` at decision time.

### H-4 · Award to a draft, never-issued RFQ bypasses the whole issue gate — **[code]**
`RfqController.cs:395` blocks only `Status == Approved`; a `Draft` RFQ can be awarded. `VendorQuotationsController.Create` has no RFQ-status gate. So: draft RFQ with zero lines + one fabricated vendor quote → award → finalizer generates an **already-Approved** PO with no competitive trail, no invited vendors, no cost codes — and the direct-PO ceiling (which only guards `PurchaseOrders.Submit`) never runs on finalizer-generated POs. **Fix:** require `Status == Approved` (issued) to award; gate VQ creation on an issued RFQ; run the ceiling in the finalizer path too.

### H-5 · Generated award PO collapses multi-cost-code scope onto one code — **[code]**
`ApprovalFinalizer.cs:409-411` stamps **every** generated `PoLine` with the single `rec.CostCodeId`, discarding the per-line `RfqLine.CostCodeId` values that the V2 issue gate made mandatory. A multi-code award commits 100% against one code; the award budget gate also checks only that code, so the other codes are never gated and commitment/actual reporting is misattributed. `CostCodeId = rec.CostCodeId ?? 0` can also insert an FK-invalid 0 mid-finalize. **Fix:** carry each RfqLine's cost code onto its PoLine; gate per code.

### H-6 · PO / off-PO vendor-invoice lines don't validate cost code belongs to the project — **[code]**
`PurchaseOrdersController.cs:124-166` and `VendorInvoicesController.cs:38-46` never check `CostCodeId` is in the PO's project (contrast RFQ's `ApplyLinesAsync`). With no-budget=warn, a foreign project's code passes the gate → commitments/actuals post to the wrong project's spine. **Fix:** validate cost-code project membership on PO/VI create+update.

### H-7 · No PO cancel / close-short → commitments are immortal — **[code]**
An approved PO can only be relieved by fully invoicing it; there is no un-approve/close/void. A duplicate or abandoned PO permanently inflates Committed and EAC (`ProjectFinancials.cs:50-55`) and, in Block mode, permanently consumes cost-center availability, blocking legitimate spend. **Fix:** add a PO close-short/cancel that relieves the open commitment.

### H-8 · Two quotations from one BOQ can both win → duplicate projects — **[code]**
`QuotationsController.cs:453` / `ApprovalFinalizer.cs:531` guard is per-quotation only. Approve QTN-A and QTN-B off BOQ-1 → two live Projects for the same scope, contract double-counted, sibling quotations never marked Lost. **Fix:** on win, block/close sibling quotations of the same BOQ; mark them Lost.

### H-9 · Quotation margin & client PDF ignore the header discount — **[code]**
Margin/profit use `q.SubTotal` (pre-header-discount) at `QuotationsController.cs:61-65` & cost-sheet `:298-299`; the client PDF totals (`:180`) print Sub-total/VAT/Grand-Total with no discount row, so `SubTotal + VAT ≠ GrandTotal` on the printed document. Overstates margin and produces a client-facing document that doesn't add up. **Fix:** compute margin on the discounted net; add a discount line to the PDF totals (and a line-discount column).

### H-10 · Vendor-payment cap bypass on the no-matrix fallback → double-pay — **[code]**
`ProcurementDocsController.cs:131-148`: the fallback approve path calls `FinalizeAsync` **without** re-running the payment cap. Two draft payments each for the full invoice both pass (create-guard counts only Approved priors) → vendor paid 2×. PO and VendorInvoice fallbacks *do* call the gate; VendorPayment is the only money-out doc that doesn't. **Fix:** call the cap in the fallback path.

### H-11 · Custody debit is non-atomic with the rest of finalize — **[plausible]**
`ApprovalFinalizer.cs:280-303`: `ExecuteUpdateAsync` commits the `SpentAmount` debit in its own implicit transaction; status flip + CostEntry post in a later `SaveChanges`. No `BeginTransaction` anywhere. A concurrency 409/timeout/retry between the two → debit with no approved expense, or double-debit on retry. Same shape in sub-assign/top-up (`CustodyController.cs:187-243`) where a throw between two `ExecuteUpdate`s permanently inflates the parent with no child/ledger. **Fix:** wrap each finalize + balance move in one transaction; make the idempotency check part of the atomic update.

### H-12 · No reversal path for approved custody expense / timesheet / material consumption — **[code]**
`CostReversal.ReverseAsync` is wired for VendorInvoice/Expense/Fuel/Maintenance/EquipmentCost only. A mistaken approved custody expense can never be corrected — `SpentAmount` stays debited, the CostEntry stays in the ledger. Timesheet/material issue (which also moved stock) are likewise uncorrectable. **Fix:** add void/reversal for these three, writing the append-only negative mirror + `CustodyEntryType.Reversal`.

---

## 🟡 MEDIUM (condensed — full context in source)

- **M-1** Approved CO budget delta lost if project has no active budget, or wiped when `Budgets.UpdateLines` rebuilds `RevisedAmount = BudgetedAmount` (`ApprovalFinalizer.cs:509` / `BudgetsController.cs:132`). Contract moves, budget doesn't → margin/EAC drift. **[code]**
- **M-2** No over-billing check vs contract value — client-typed `ScheduledValue` is the only cap (`InvoicesController.cs:53`); cumulative billing can exceed `RevisedContractValue`. **[code]**
- **M-3** `ProjectFinancials.Outstanding` = ΣGrandTotal − Σpayments but payments cap at NetPayable → receivables permanently overstated by retention+advance (`ProjectFinancials.cs:60-66`). **[code]**
- **M-4** `RetentionHeldAsync` ignores approved RetentionReleases → dashboards overstate retention still held (`ProjectFinancials.cs:68`). **[code]**
- **M-5** Draft (unlocked) budget is the live BudgetGuard baseline; any Budgets.Edit user can rewrite the gate denominator until someone locks it, and nothing forces locking (`BudgetGuard.cs:80`). **[code]**
- **M-6** Equipment cost double-posting: approved FuelLog/MaintenanceOrder post CostEntries AND a manual monthly EquipmentCost (kind Fuel/Maintenance) for the same period posts again — no cross-source guard (`EquipmentOpsController` vs `ApprovalFinalizer.cs:468`). **[code]**
- **M-7** `EquipmentCost.FromUtilization` bills `ProjectId==input || null` hours with no dedup → same null-project hours billable to every project / twice. **[code]**
- **M-8** BOQ Revise nulls `BoqLineId` on ALL downstream lines incl. approved/won quotations → RFQ↔quotation cost sync and BOQ-vs-actual silently stop for that project (`BoqController.cs:186`). **[code]**
- **M-9** Inquiry Update lets any Inquiries.Edit user set Status=Won with no quotation and re-point ClientId, leaving BOQs' copied ClientId stale (`SalesController.cs:68`). **[code]**
- **M-10** Estimation/Quotation line `BoqLineId` never validated to the parent BOQ → award writeback can stamp a foreign award's price into this quotation; cost prefill silently 0 for mismatched ids (undersized budget) (`QuotationsController.cs:190`, `EstimationsController.cs:95`). **[code]**
- **M-11** Non-additive columns summed in report TOTALs: running `balance` (custody-ledger), `cumulative` (cash-flow), plus Age/Rank/Score/Turnaround/Decision-time etc. produce official-looking nonsense figures in XLSX/PDF (`ReportEngine.cs:105`, `PdfReportWriter.cs:84`). **[code]**
- **M-12** Cash-flow "Open PO commitments (future)" appended as a normal row → TOTAL mixes historical outflow with a future commitment; Group-by-Month treats the label as a month (`ReportsController.cs:1105`). **[code]**
- **M-13** Custody Cancel/TopUp race an in-flight expense approval (stale read + plain SaveChanges) → Cancelled custody with `SpentAmount>0`, parent double-refunded; TopUp can resurrect a Cancelled/Settled custody (`CustodyController.cs:239-270`). **[plausible]**
- **M-14** Idempotency guards on Expense/VendorInvoice/EquipmentCost finalize count reversed CostEntries (missing `!IsReversal`) — latent: a future resubmit-after-void approves with zero actuals posted (`ApprovalFinalizer.cs:266/312/468`). **[code]**
- **M-15** Deleting a Submitted quotation/BOQ/expense doesn't cancel its open ApprovalRequest → zombie request in approvers' inboxes (`QuotationsController.cs:363`, etc.). **[code]**
- **M-16** Schedule frequency change never recomputes `NextRunUtc` → Monthly→Daily still waits up to a month (`ReportSchedulesController.cs:104`). **[code]**
- **M-17** `SubAssignedAmount`/Cancel ledger rows use wrong `CustodyEntryType` for the column they move → rebuilding balances from the "append-only truth" reproduces wrong balances (`CustodyController.cs:266,591`). **[code]**

## 🟢 LOW (selected)
- Quotation `ContractValue = GrandTotal` is VAT-inclusive while margin treats VAT as pass-through → downstream revenue/retention inflated by VAT (`ApprovalFinalizer.cs:541`). **[code]**
- RFQ award writeback mutates approved-quotation UnitCost but never re-seeds the project budget → two "sources of truth" diverge silently. **[code]**
- `Math.Max(0, gross−relief)` clamps per-center, hiding per-code overshoot if the VI cost-code-match rule is ever relaxed (`BudgetGuard.cs:126`). **[code]**
- Quotation Vat/GrandTotal rounding can differ by 0.001 KD on printed docs. **[code]**
- SOV prior-billing key too coarse (per-project per-code, or exact description) → under/double-billing edge (`InvoicesController.cs:94`). **[code]**
