# SYSTEM_AUDIT_2026-07-11.md — Full Top-to-Bottom Audit

_Six parallel reviewers across the whole codebase (sales, procurement/cost spine, billing + approval engine, data/EF/concurrency, SPA frontend, operations/custody/users/docs) + a live prod DB integrity sweep. Report-only audit; verified highest-value findings against real code before listing. **No Critical defects. No active data-theft path.** The money paths (3-way match, SoD, idempotent posting, atomic custody debit, win-idempotency, anti-double-billing) are genuinely strong. Findings are integrity guards, concurrency races, and UX/robustness gaps — most are one-liner or one-index fixes._

## Prod integrity sweep — CLEAN
0 cross-project cost bleed · 0 bad budget lines · 0 double-budgets · every approved doc stamped · 0 stuck approvals · only the 2 known orphaned approval requests (already render "(deleted)").

---

## STATUS: Tier 1 + most of Tier 2 DEPLOYED TO PROD 2026-07-11 (13 fixes, backups predeploy_20260711_stabfix, migration CostEntryIdempotencyIndex → prod 51 migs). Remaining: concurrency-under-load (T2-A/B + money-in RowVersion), T2-H billing cap, Tier 3.

## TIER 1 — ✅ DEPLOYED 2026-07-11 (each bug reproduced then blocked on dev)

| ID | Area | Finding | Fix | Verified |
|----|------|---------|-----|----------|
| T1-A | Sales | **BOQ editable while Submitted** (`BoqController.Update:138` blocks only `Approved`). Maker can inflate a submitted BOQ before approval; engine bands on the stale amount. | Lock to `Draft or Returned` (match Quotation/Estimation). | ✅ code-read |
| T1-B | Sales | **Quotation Revise leaves the Pending approval request live** (`QuotationsController.Revise:340`). Revise→Draft→edit→resubmit reuses the old low-banded request → approve an inflated doc. | Block Revise (or cancel the request) when an open request exists. | ✅ code-read |
| T1-C | Procurement | **Vendor invoice can be raised/approved against a non-Approved PO** (`VendorInvoicesController` Create/Submit — no `po.Status==Approved`). Corrupts commitment relief in the budget ledger. | Reject when `po.Status != Approved`. | ✅ code-read |
| T1-D | Frontend | **Double-submit → duplicate records** on every Add/Edit form (`crud.js` save handler never disables the button). Duplicate drafts incl. money docs. | Disable Save on submit, re-enable in `finally`; same for site-survey/roles/cost-sheet savers. | ✅ code-read |
| T1-E | Sales | **Estimation write endpoints have no scope check (IDOR)** (`EstimationsController` Update/Delete/Submit). Any `Estimation.Edit` holder mutates any user's costing by id. | Add the `CanSeeBoqAsync` guard used in `Get`. | ✅ (audit) |
| T1-F | Sales | **Zero-line / zero-value quotation can be submitted → phantom 0-value Project + Won inquiry** (`QuotationsController.Submit` no line check). | Require ≥1 line and `GrandTotal>0` at Submit. | ✅ (audit) |

## TIER 2 — real, medium effort (concurrency + my-own-recent-code follow-ups + access)

| ID | Area | Finding | Fix |
|----|------|---------|-----|
| T2-A | Concurrency | **Idempotency indexes are non-unique** (`CostEntry(Source,SourceId)`, `StockTxn(RefType,RefId)`) — the `AnyAsync` guards aren't race-proof; two concurrent approvals can double-post cost/stock. Custody already does this right. | Add unique **filtered** indexes per source (mirror `UX_CostEntries_CustodyExpense_Once`); migration. |
| T2-B | Concurrency | **Inventory negative-stock race** (`MaterialConsumptionController.Approve`) — read-then-write on-hand, no atomic guard, no DB CHECK. | Atomic conditional decrement (mirror custody `ExecuteUpdateAsync`) + unique CostEntry index. |
| T2-C | Frontend/Auth | **Forced-password-change wedges a mid-session user** — the 403-gate modal submits an empty current password the server always rejects; non-dismissable (flaw in the M1 gate I shipped). | Add a current-password field for the mid-session case, or route the gate through logout→login. |
| T2-D | Data | **Interceptor's post-save auto-cancel/notify write is unguarded** (B2 work) — if the secondary save throws, a false error surfaces to the caller after the real save committed. | Wrap the final nested `SaveChanges` in try/catch (log-and-swallow). |
| T2-E | Access | **Document attachments over-readable** — non-project attachments downloadable by any `Documents.Read` holder; write endpoints don't validate `EntityType/EntityId` scope. | Scope by parent entity; require project on financial/HR attachments. |
| T2-F | Concurrency | **RowVersion protection may be a no-op for list-initiated edits** on aggregates whose **list** DTO doesn't emit the token (Payments/Advances/Retention never call `Concurrency.Stamp` at all). | Audit all 13 B3 aggregates; emit the token in every list DTO; add Stamp to money-in docs. |
| T2-G | Approval engine | **No rule for an amount band → legacy single-step, no ApprovalLimit** (latent: seeded matrix covers 0→1e9, only bites if an admin leaves a gap). | Fail-closed: reject submit of a Routable type with no matching rule. |
| T2-H | Billing | **Client billing not hard-capped to contract value**; change-order banding ignores its budget delta. | Cap Σ billed ≤ RevisedContractValue; band CO on `max(|contractΔ|,|budgetΔ|)`. |

## TIER 3 — Low / hardening / UX (batch later)
Estimation negative lines + no CHECK (add InputGuards); `FromBoq` should prefer the **Approved** estimation (defeats G2 today); header-discount excluded from margin math + missing from client PDF totals; delegate-to-user needs an approval-permission check; approve+finalize not in one transaction (custody over-submit surfaces as 500 not 409); Documents upload allow-list (block html/svg); equipment delete in-use message; inventory `Adjust` always positive; cross-tab logout leaves sibling tab visible; PDF/download path skips silent-refresh (401 fails once); date cells render in viewer TZ not Kuwait; i18n value-match can mistranslate data equal to a UI key; RestrictAllCascades overrides 3 intended cascades (+ dead `SurveyCascade` migration); inquiry Status free-input incl. Won; ClientId change doesn't re-sync BOQs/quotes; ContractValue seeded VAT-inclusive; deep-link list-scan caps at 1000.

## Verified SOLID (no action)
3-way match · win idempotency (unique index) · anti-double-billing (server-derived) · advance FIFO/LIFO lifecycle · custody atomic no-overdraw (+CHECK) · RBAC privilege-escalation lockdown · approval SoD depth (submitter/creator/cross-step/delegate) · idempotent finalizers · reverse-approval 14-table blocker · egress audit · scope model (NotFound on miss) · XSS hygiene in rendering · CSV formula-injection neutralized · session silent-refresh core · middleware order · migrations clean · append-only audit trail.
