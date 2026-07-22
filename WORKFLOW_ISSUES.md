# WORKFLOW_ISSUES — Process gaps & broken/incomplete flows
_G&R Enterprise ERP V2.1 · QA 2026-07-12. Focus: the end-to-end business process, status transitions, approval routing, and record hand-offs._

---

## End-to-end process — what was driven live (dev)

```
Client ✅ → Inquiry ✅ → BOQ ✅ → Estimation ✅ → Quotation ✅ → Approval ✅ → Project ✅
  → Budget ✅ → Cost Center ✅ → RFQ ✅ → Vendor Quotation ✅ → Award ✅ → PO ✅
  → GRN ✅(tested) → Vendor Invoice ✅(tested) → Vendor Payment ⚠️ → Actuals/CostEntry ✅(tested)
Custody Allocation ✅ → Custody Expense 🔴(submit crashes) → Actuals ✅(via super-admin only)
Client Invoice ⚠️(untested live) → Collection ⚠️(untested live) → Project Closure ✅
```

The **BOQ→RFQ→Award→PO→GRN→Vendor Invoice→Actuals** chain was driven to completion for the first time in this review and posts correct financials (commitment relieved, actual booked, EAC correct). The **billing→collection** tail and **project closure** were validated by code, not driven live (no client invoice exists on dev or prod).

---

## 🔴 Blocking workflow break

### W-1 · Custody-expense submit is dead-ended for normal users
Root cause is **C-1** (`ApprovalEngine.cs:61` NRE on unbanded amount). Live: submit → HTTP 500, document stuck `Submitted` with no approval request. A non-super-admin holder cannot get a custody expense approved at all. Because custody has no configured approval-matrix band, **100% of custody expenses hit this.** This is the difference between "custody module exists" and "custody module works."
→ Fix C-1 **and** seed a catch-all custody-expense approval band, then re-run the custody expense flow as `rajifaraj`.

---

## 🟠 High-impact process gaps

### W-2 · Award can run before an RFQ is issued
A `Draft` RFQ can be awarded (H-4). The intended flow — issue → invite vendors → collect bids → compare → recommend → approve → PO — can be short-circuited to a one-click PO with no competitive trail. The "guided" issue gate (≥1 vendor, ≥1 line, cost codes) is only enforced on the *issue* transition, which award doesn't require.

### W-3 · No way to unwind a commitment or a mistaken approval
- **No PO cancel/close** (H-7): an abandoned or duplicate approved PO stays committed forever; the only "exit" is to invoice it fully.
- **No reversal for approved custody expense / timesheet / material consumption** (H-12): a wrong approval in these three is permanent.
Real operations need a correction path. Today the workarounds distort actuals (a fake "return", a fake offsetting entry).

### W-4 · Deleting a submitted document orphans its approval request
Delete a `Submitted` quotation/BOQ/expense and the open `ApprovalRequest` is not cancelled (M-15). Approvers keep a phantom task; deciding it runs the finalizer against a soft-deleted document. → On delete of a routable doc, cancel its open request.

### W-5 · Sibling quotations never close on win
Winning one quotation off a BOQ leaves other quotations of the same BOQ live and separately approvable → duplicate projects (H-8). The "Won/Lost" lifecycle is incomplete: there is a Won path but no automatic Lost path for siblings.

---

## 🟡 Medium process gaps

- **W-6** Approval request is persisted `Approved` **before** `FinalizeAsync` runs (`ApprovalEngine.cs:165`). If finalize throws (balance consumed since the pre-gate, FK, timeout), the request shows Approved while the document stays Submitted and nothing posted — the approval audit trail disagrees with the ledger. Pair the status flip and finalize in one transaction.
- **W-7** BOQ Revise resets an approved/won chain's line lineage (M-8) — revising a BOQ for a new bid silently breaks the *existing* project's RFQ↔quotation cost sync. Revise should snapshot without touching already-won descendants.
- **W-8** Inquiry can be flipped to Won with no quotation, or Client re-pointed after BOQs copied the old client (M-9) — status is a free field, not a consequence of the workflow.
- **W-9** Change-order approval routes on the wrong amount (H-1) — the process lets a low-authority approver pass a large *budget* change because the *contract* delta was zero.
- **W-10** Custody Cancel/Settle/TopUp are not serialized against in-flight expense approvals (M-13) — concurrent actions can leave inconsistent balances/refunds.

---

## Approval-workflow coverage (Phase 6 matrix)

| Action | Quotation | RFQ/Award | PO | Custody Exp | Expense | Budget Change |
|---|---|---|---|---|---|---|
| Submit | ✅ | ✅ | ✅ | 🔴 crash | ✅ | ✅ |
| Approve | ✅ | ⚠️ band-evadable | ✅ | ✅ (super-admin only) | ✅ | ⚠️ wrong band |
| Reject | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| Return for correction | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| Escalate | ✅ (hosted service) | ✅ | ✅ | ✅ | ✅ | ✅ |
| Delegate | ✅ (≤3mo, scoped, SoD-safe) | ✅ | ✅ | ✅ | ✅ | ✅ |
| History retained | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |

Approval **history, SoD, delegation, escalation and mutation-lock are solid** across doc types. The failures are the **unbanded-amount crash** (all types, config-dependent) and **RFQ-award band evasion**.

---

## Data hand-off integrity (Phase 3)
Verified live + by prod sweep: Client→Project, Project→BOQ/Budget/CostCenter/RFQ/PO/Custody/CostEntry, RFQ→VendorQuotation→PO, Quotation→Project all resolve with **zero orphans on production**. The only lineage break is the **BOQ-Revise-nulls-approved-links** logic bug (W-7/M-8), not a stored orphan.
