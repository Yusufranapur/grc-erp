# RFQ Module Redesign V2 — Analysis, Findings & Architecture Proposal
_Prepared 2026-07-12 on user instruction: "stop development, analyze the entire RFQ architecture, redesign — no small fixes." Based on a full read of the live code (Rfq/RfqLine/RfqVendor/VendorQuotation(+Line)/RfqRecommendation/RfqClarification, Boq/BoqLine, Quotation(+Line +CostSource), Project, PurchaseOrder, ApprovalEngine/Finalizer, BudgetGuard, VendorPerformanceEngine, DeepLinks) plus a hands-on walkthrough of the flow on a clean database._

---

## 1. The one architectural finding that explains everything else

**The system today only allows an RFQ on a WON project.** `Rfq.ProjectId` is required; a project only exists after a quotation is approved (won). So the real-world sequence the business needs —

> get supplier prices for the approved BOQ **first**, cost the client quotation from those real prices, **then** bid the client

— is impossible. Today you must quote the client using estimates, win, and only then ask vendors. Vendor prices flow back into the quotation *after the fact* (the writeback we built), which is useful for margin truth but is the reverse of procurement best practice for contractors.

Every system you named treats sourcing as valid **before** any project exists:
- **Procore Bid Management / Autodesk BuildingConnected** — bid packages are created from the estimate/BOQ at **tender stage**; supplier pricing feeds the client bid.
- **SAP Ariba** — a Sourcing Event (RFP/RFQ) lives in a sourcing project independent of execution; award results feed downstream contracts/POs.
- **Oracle Procurement Cloud** — "Negotiations" exist standalone; award lines optionally become POs.
- **Dynamics 365** — an RFQ "case" collects vendor "replies"; *accepting a reply generates the PO* (approval before PO — exactly your requirement).
- **Odoo** — Alternative RFQs are compared line-by-line and confirmed into a PO; can start from a blanket order, no project needed.
- **NetSuite / Zoho** — RFQ→vendor responses→award→transform to PO, standalone.

**Therefore the centerpiece of this redesign is a dual-mode RFQ:**
- **Mode A — Tender Sourcing (new):** RFQ created from an **Approved BOQ** (no project yet). Award feeds the **quotation costing** before you bid the client.
- **Mode B — Project Procurement (existing, corrected):** RFQ created on a won project. Award feeds the PO and consumes budget.

---

## 2. Current RFQ problems (verified in code + live walkthrough)

| # | Problem | Severity | Evidence |
|---|---------|----------|----------|
| P1 | RFQ impossible at tender stage (`Rfq.ProjectId` required) — sourcing can't inform the client quotation before bidding | **Architectural** | `Rfq` entity; RfqController requires visible project |
| P2 | The BOQ→Quotation line link (`QuotationLine.BoqLineId`) is created **only** via the BOQ row's "Create quotation" action. Quotations → Add silently produces **unlinked** lines → every downstream mapping (estimate baseline, cost writeback, compare) dies quietly | **High** | Verified in walkthrough: user's QTN had `BoqLineId = null` |
| P3 | Award mechanics create the PO **before** award approval (a Submitted PO is the approval vehicle). Requirement: *no PO without RFQ approval* | **High (workflow)** | `RfqController.Award` creates PO then routes it |
| P4 | Cost-center mapping not enforced — `RfqLine.CostCodeId` optional even at issue | **High (policy)** | `ApplyLinesAsync` validates only when provided |
| P5 | The RFQ lifecycle is scattered across 5+ modals (record quote / compare / clarifications / attachments / seed) with no single place to see scope + vendors + responses + status. This caused most of the trial confusion | **High (UX)** | crud.js rowActions |
| P6 | Comparison matrix lacks Vendor Rating, computed Performance score and a compliance column — the data exists (`Vendor.Rating`, `VendorPerformanceEngine`) but isn't surfaced where the decision is made | Medium | `Comparison` endpoint |
| P7 | No lifecycle presentation: status jumps Draft→Submitted→Approved with no "Bidding / Evaluation / Awaiting award approval / Awarded" story (dates exist: SentAt/RespondedAt/AckAt) | Medium | DocumentStatus only |
| P8 | RFQ header has **no BOQ reference** (only line-level `BoqLineId`) → no RFQ→BOQ navigation, no header-level provenance | Medium | `Rfq` entity |
| P9 | Item identity weak: BOQ lines allow free text (`ItemId` optional) → duplicate item names possible across BOQ/RFQ/quotes; "no duplicate item creation" needs Item Library nudging | Medium | `BoqLine.ItemId?` |
| P10 | Found in walkthrough, already fixed on dev (recorded for completeness): editing a quotation/RFQ severed hidden links (fixed, crud v111); RFQ could be issued with zero vendors (gate added); Inquiry date had no default | Fixed | — |

## 3. Database mapping review

**What exists and is correct (keep):**
```
Client ← Inquiry ← Boq ← BoqLine(ItemId?, CostCodeId?, Qty, Unit)
Boq ← Quotation ← QuotationLine(BoqLineId?, UnitCost, Rate, CostSource, CostSourceRef)
Quotation ←(1:1 on win)→ Project(SourceQuotationId)
Project ← CostCenter ← CostCode ← BudgetLine   (BudgetGuard gates all money paths)
Rfq(ProjectId!, MaterialRequestId?) ← RfqLine(BoqLineId?, MRLineId?, ItemId?, CostCodeId?, EstimatedUnitCost)
Rfq ← RfqVendor(SentAt, RespondedAt, AckAt, InvitationToken, DeclinedReason, ReminderCount)
Rfq ← VendorQuotation(terms: delivery/warranty/payment/discount/freight/tax → GrandTotal landed)
       ← VendorQuotationLine(RfqLineId → apples-to-apples)
Rfq ← RfqRecommendation(VendorQuotationId, Justification, CostCodeId, PurchaseOrderId)
Rfq ← RfqClarification(VendorId?, Q/A, authors, timestamps)
PurchaseOrder(VendorQuotationId?, MaterialRequestId?) → GRN → VendorInvoice → VendorPayment
VendorPerformanceEngine (computed: response %, turnaround, win %, price index, on-time, score)
DeepLinks registry (all entities routable)
```

**Missing relationships (the complete list):**
| Missing link | Why it matters | Fix |
|---|---|---|
| `Rfq.BoqId` (header) | Tender-stage RFQs have no project; also powers RFQ→BOQ navigation and provenance | Add nullable FK + index |
| `Rfq.ProjectId` nullable | Mode A cannot exist otherwise | Alter + CHECK `(ProjectId IS NOT NULL OR BoqId IS NOT NULL)` |
| Award as a first-class approval | Today the PO stands in for the award approval | `DocTypes.RfqAward` routable; approval bands seeded from PO bands (admin-editable) |
| Enforced `RfqLine.CostCodeId` (Mode B) | "No RFQ without cost-center mapping" | Gate at **issue** (drafts may be incomplete) |
| Quotation→RFQ costing at tender stage | Writeback currently routes only via `Project.SourceQuotationId` | Mode A writeback targets the BOQ's live draft quotation; compare/apply screen covers the rest |
| BoqLine → Item Library nudging | Duplicate-item prevention | Item picker already exists on BOQ lines; add soft warning when free-texting |

*(No other relationship gaps found: vendor terms, per-line bid binding, clarifications, attachments, comms trail, portal tokens, recommendation, cost-source audit all exist from Phases 1–4 + the costing loop.)*

## 4. Recommended workflow (the redesigned end-to-end)

```
Client → Inquiry → BOQ (items from Item Library, qty, unit, cost code) → BOQ APPROVAL
   │
   ├─ MODE A · TENDER SOURCING (new — before you bid the client)
   │    RFQ from Approved BOQ (no project) → issue to N vendors (gates: ≥1 vendor, ≥1 item)
   │    → vendor quotes (unit price, delivery, warranty, payment, landed total)
   │    → comparison matrix (+ rating + performance + compliance)
   │    → recommendation (justification required)
   │    → RFQ AWARD APPROVAL (approval matrix, money bands)      ── no budget gate: budget doesn't exist yet
   │    → winning costs AUTO-FLOW into the quotation costing (CostSource = RFQ)
   │    → client quotation submitted/approved with REAL margins → WIN → Project + budget seeded from real costs
   │    → (optional, one click) convert the awarded tender RFQ into the project's PO
   │
   └─ MODE B · PROJECT PROCUREMENT (existing, corrected)
        RFQ from the project (auto-loads its approved BOQ items; or from MR; or manual)
        → same collection / comparison / recommendation steps (cost code REQUIRED per line at issue)
        → RFQ AWARD APPROVAL — BUDGET GATE runs HERE (Block = approval refused when insufficient)
        → on approval the PURCHASE ORDER IS GENERATED (not before — D365 "accept reply" pattern)
        → PO = committed budget → GRN → 3-way match → invoice → payment (existing spine, unchanged)
        → awarded costs sync into the source quotation costing (existing writeback, kept)
```
**Validation at every step (existing engines reused):** BOQ approval bands · quotation approval = win · issue gates · SoD/maker-checker on award (recommender ≠ approver) · personal approval limits · budget Block/Advisory/Track modes · append-only audit + decision IP/UA.

## 5. Database changes required

One migration (`RfqSourcingV2`) — all additive except one nullability change:
1. `Rfqs.ProjectId` → nullable; new `Rfqs.BoqId` (nullable FK, indexed); CHECK constraint: at least one of the two.
2. Seed `ApprovalMatrixRules` for DocType **RfqAward** (copies of the PO bands; admin-editable in Approval Matrix).
3. `Rfqs.AwardedAtUtc` (nullable) — closes the lifecycle timeline (Created→Issued→Responses→Awarded already have dates elsewhere).
4. **No table drops, no data loss.** Existing prod RFQs remain valid Mode-B records.
   App-level (no schema): cost code required at issue (Mode B); engine wiring `Routable += RfqAward`, `AmountOf = winning landed total`, `FinalizeRfqAward` = (budget gate Mode B) → generate PO → cost writeback → statuses.

## 6. UI/UX redesign (benchmarked on Ariba events, Oracle negotiations, Procore bid boards, Zoho RFx)

1. **RFQ Workspace — the flagship change.** Opening an RFQ leaves the list and lands on a full page (like the Project Hub): status ribbon `Draft → Issued → Collecting quotes (n/m responded) → Evaluation → Awaiting award approval → Awarded`, header chips deep-linking **BOQ · Project · Vendors · PO**, and tabs: **Scope** (BOQ-loaded items) · **Vendors & Quotes** (invite state, record/edit each quote) · **Comparison** (matrix + award panel) · **Clarifications** · **Attachments** · **Activity** (full audit trail). This replaces the five scattered modals — the single biggest confusion-remover.
2. **Creation wizard:** step 1 pick the source — *Approved BOQ (tender)* / *Project* / *Material Request* / *Blank* — then the item checklist (select all/some, edit qty) you already have.
3. **Comparison matrix upgrade:** add Vendor Rating (manual), Performance score 0–5 (computed engine), compliance note column; keep lowest/fastest badges; recommendation justification stays mandatory.
4. **Quotations → Add fixed properly:** selecting a BOQ in the form loads its lines **linked** (same loader pattern), killing the silent-unlinked-lines trap (P2). The BOQ-row "Create quotation" button stays.
5. **Hard gates with friendly text:** issue requires vendors + items (done) + cost codes (Mode B); award requires justification; approval blocked on budget (Block mode).
6. Bilingual EN/AR throughout, as everywhere else.

## 7. Reporting & audit (mostly exists — consolidated in the workspace Activity tab)
Created/issued/sent per vendor (SentAtUtc) · responses (RespondedAtUtc) · clarifications Q&A · recommendation + justification · award approval trail (decider, IP/UA, comments) · cost changes (`RfqCostSync` audit rows + CostSource/Ref per quotation line) · existing reports (rfq-register, rfq-savings, vendor-performance) gain a Mode column.

## 8. Delivery plan (on approval — dev first, single deploy)
- **D1 (schema+engine):** migration, RfqAward routing/finalizer, Mode A creation path, PO-after-approval flip, cost-code issue gate, tender writeback targeting.
- **D2 (workspace UI):** RFQ Workspace page + wizard + matrix upgrade + Quotations-Add linked loader.
- **D3:** EN/AR, full dual-mode test scripts (clean-DB walkthrough for both modes, admin + rajifaraj), docs.
Estimated: one focused build session; one migration; prod deploy only on your word.
