# WORKFLOW_GAP_ANALYSIS.md — G&R Enterprise ERP V2.1

_Stabilization audit — 2026-07-10. Report only. Validates the end-to-end lifecycle, status transitions, parent-child mapping, approval routing, and budget/cost flow against live data + code._

## Expected lifecycle vs. actual

```
Client → Inquiry → Site Survey → BOQ → Estimation → Quotation → Approval →
Project → Budget → Cost Centers → Procurement → Custody → Expenses →
Progress → Billing → Collections → Closure
```

| Stage | Wired? | Parent → child | Status / routing | Notes |
|-------|--------|----------------|------------------|-------|
| Client → Inquiry | ✅ | `Inquiry.ClientId` (FK, 0 orphans) | Inquiry status enum | Solid. |
| Inquiry → Site Survey | ✅ (optional) | `SiteSurvey.InquiryId` | Draft → Approved (signed-off, GPS+dual signature, locks) — **upgraded 2026-07-09** | **G1**: Survey is optional, not a hard gate before BOQ (by design). 0 surveys on prod yet. |
| Inquiry → BOQ | ✅ | `Boq.InquiryId` + `Boq.ClientId` | Draft→Submitted→Approved (engine-routed, amount-banded) | Solid. |
| BOQ → Estimation | ✅ | `Estimation.BoqId` | **No approval workflow** | **G2 (D6)**: Estimation is a Draft-only worksheet. It drives Quotation UnitCost prefill but nothing certifies which estimate is authoritative. |
| Estimation/BOQ → Quotation | ✅ | `Quotation.BoqId` | Draft→Submitted→Approved; cost+rate on one screen; cost-sheet extras | Solid; margin now truthful (incl. landed-cost extras). |
| Quotation → Approval | ✅ | `ApprovalRequest(EntityType='Quotation')` | Amount-banded 1/2/3-step; SoD; escalation | Solid (see B2 orphan-cleanup gap). |
| Approval (won) → Project | ✅ | `Project.SourceQuotationId` (0 orphans) | On win: project + General cost center + budget auto-seed from line costs | **Verified**: 4 prod projects each trace to an Approved quotation. |
| Project → Budget | ✅ | `Budget.ProjectId`, `BudgetLine.CostCodeId` | Active baseline; revisions | 6 budgets, integrity clean. |
| Project → Cost Centers | ✅ | `CostCenter.ProjectId`; codes attach to centers | Block / Advisory / Track modes | 9 centers; **0 cross-project code/center** — clean. |
| Project → Procurement | ✅ | PO→Project; 3-way match vs approved GRNs | Engine-routed; DirectPoCeiling | Off-PO ceiling gap (B4). No prod POs yet. |
| Project → Custody | ✅ | Custody→Project (+ multi-project scope) | Atomic debit, DB no-overdraw CHECK | Solid. Custody expenses can't be voided (D8, by design). |
| Project → Expenses | ✅ | Expense→Project→CostCode | Approval → posts CostEntry | Budget gate central. |
| Progress tracking | ✅ | WBS roll-up = single physical-progress writer | Milestones informational (D7) | Per P5 policy. |
| Billing → Collections | ✅ | Invoice→Project; Payment→Invoice | Maker-checker; retention/advance | Net-of-retention AR. No prod invoices yet. |
| Closure | ✅ | Project state machine | Planning→InProgress→Completed→Closed; terminal read-only | **G3**: all 4 prod projects sit at **Planning** — expected (work not started), but nothing has exercised the InProgress→Closed path on real data yet. |

## Gaps & observations

| # | Sev | Gap | Detail | Recommendation |
|---|-----|-----|--------|----------------|
| G1 | 🟢 | Site Survey not a gate | A BOQ can be created straight from an inquiry without a survey. | Intentional for fast quoting; optionally warn "no survey on record" when creating a BOQ. |
| G2 | 🟢 | Estimation unapproved (D6) | No status/approval on the estimate that feeds quotation costs. | Add a light Approve step if the estimate must be authoritative. |
| G3 | ⚪ | Downstream chain unexercised on prod | No POs / expenses / invoices / cost-entries exist on prod yet — money-out logic validated on dev only. | Run one real end-to-end project (PO→GRN→invoice→expense→billing→collection→closure) on prod when ready, then re-audit with real money data. |
| G4 | 🟡 | Orphan approval requests on delete | Deleting a source doc leaves its `ApprovalRequests` behind (B2). | Cascade-clean on delete or tolerate missing entities in readers. |
| G5 | 🟢 | Sales funnel not project-scoped (D5) | Inquiry/BOQ/Estimation/Quotation are visible to any holder of the module Read permission (pre-project docs). | Add a Sales-role scoping design if leakage between salespeople matters. |

## Routing / SoD spot-checks (verified in code + data)
- **Self-approval blocked** for non-super-admins (creator-SoD via `CreatedByOfAsync`; a decider who approved an earlier step can't approve a later one). ✅
- **Delegation** can't target the submitter or the document creator. ✅
- **Approval gate runs at the FINAL step** and inside the engine (approving from the inbox can't bypass the budget/payment gate). ✅
- **Caveat**: all of the above are **bypassed by Super Admin** — and 5/6 prod users are super-admin (B1). This is the single biggest workflow-correctness risk in production today: not a code defect, a **role-assignment** one.
