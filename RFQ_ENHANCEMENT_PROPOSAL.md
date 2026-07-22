# RFQ Module — Enhancement & Modern Procurement Workflow Upgrade
### Analysis + Architecture Proposal (for approval — no code written yet)
_Prepared 2026-07-11. Based on a full read of the live code: `Rfq`/`RfqVendor`/`VendorQuotation`/`VendorQuotationLine` in Procurement.cs, `RfqController` + `VendorQuotationsController`, `Vendor`, `MaterialRequest(Line)`, and the existing Budget/CostCentre/Approval/DeepLink/Notification/Document engines._

---

## 1. Current RFQ — Gap Analysis (what exists today)

**Data model (all that exists):**
- `Rfq`: RfqNo, ProjectId, **single** optional MaterialRequestId, DueDate, Status (Draft/Submitted/Approved) — nothing else.
- `RfqVendor`: VendorId + two booleans `Sent`, `Responded`. No dates, no acknowledgement, no expiry, no clarifications.
- `VendorQuotation`: VendorQuoteNo, RfqId, VendorId, ValidUntil, Total, Status + free-typed lines (Description/Qty/Unit/UnitPrice). **No delivery time, warranty, payment terms, freight/tax, or attachments as structured fields.**
- `Vendor`: has a single `Rating` number but **no performance history** behind it, and no compliance/prequalification data.

**Behaviour that exists:** create RFQ → invite vendors → mark issued (`submit` sets every vendor `Sent=true`) → record each vendor's quote → `comparison` (price-only, "cheapest" flag) → `award` a quote → generates a **draft PO** and flips RFQ + winning quote to Approved.

**The 12 material gaps:**
1. **No RFQ line items / scope.** The RFQ has no items of its own — so every vendor invents their own lines and you cannot compare like-for-like. *This is the root problem.* Every industry system quotes vendors against **one shared line set**.
2. **No cost-centre / budget / BOQ linkage on the RFQ or its items.** Your cost spine (Project→CostCentre→CostCode→Budget) is completely bypassed until the PO stage. No budget validation before award.
3. **No structured commercial terms** on a quote (delivery period, warranty, payment terms, validity, freight, tax, discount) — only a bare total.
4. **Price-only comparison.** No weighted, multi-criteria bid-levelling matrix; no "best delivery / highest rated / recommended" logic.
5. **No recommendation step.** Award is a single click by anyone with `Procurement.Approve` — no documented justification, no maker-checker, **and it does not route through your Approval Matrix / ApprovalLimit engine** (unlike POs, invoices, etc.). A 500,000 KD award has weaker control than a 500 KD expense.
6. **No communication/audit trail** — sent date, response date, expiry, acknowledgement, vendor questions/clarifications are absent.
7. **No vendor performance model** — `Rating` is a static field with nothing computing it (on-time %, price accuracy, quality, response rate).
8. **No RFQ attachments workflow** (specs, drawings, BOQ docs, catalogs) — the generic Document entity *could* attach but nothing wires it or shows history on the RFQ.
9. **No notifications** for any RFQ event (created/sent/response/award).
10. **No RFQ dashboard / KPIs / reports / aging.**
11. **No vendor-portal architecture** — quotes are entered internally on the vendor's behalf; there's no token/identity model to let a vendor self-submit later.
12. **No deep-linking** from RFQ to Project / Vendor / MR / PO (your DeepLinks engine isn't wired for RFQ).

**What is already solid (keep):** RfqNo generation, project scoping (NotFound on miss), the award→draft-PO hand-off pattern, the vendor-quotation line recompute, and the fact the whole thing already sits on your Item Library + Vendor master.

---

## 2. Industry Best-Practice Comparison

| Capability | Oracle Proc. Cloud / SAP Ariba | D365 / NetSuite / Odoo / Zoho | Procore / Autodesk Construction Cloud | **G&R today** |
|---|---|---|---|---|
| Shared line scope vendors bid against | ✅ (negotiation lines) | ✅ (RFQ item lines) | ✅ (bid package scopes) | ❌ |
| Multi-vendor single event | ✅ | ✅ | ✅ invitations | ✅ (vendors) |
| Structured commercial terms | ✅ | ✅ | ✅ | ❌ |
| Bid-levelling / weighted scoring | ✅ (scoring, cost factors) | partial | ✅ (bid levelling sheet) | ❌ price only |
| Recommendation + tiered approval | ✅ | ✅ | ✅ | ❌ single click |
| Budget/commitment check pre-award | ✅ | ✅ | ✅ (budget/commitments) | ❌ |
| Supplier portal self-submit | ✅ (Supplier Portal) | ✅ | ✅ (bid portal) | ❌ (architecture only, proposed) |
| Vendor performance/prequal | ✅ | ✅ | ✅ (prequal, compliance) | ❌ static rating |
| Multi-round / sealed bids | ✅ | partial | ✅ | ❌ |
| Comms/clarifications log | ✅ | ✅ | ✅ (RFI-style) | ❌ |
| Savings analytics | ✅ | ✅ | ✅ | ❌ |

**Construction-specific patterns worth adopting** (Procore/ACC + construction ERPs): **bid packages by BOQ scope**, **bid levelling sheet** (normalise inclusions/exclusions), **prequalification + insurance/compliance expiry tracking**, **invitation-to-bid with reminders**, and **coverage analysis** (did we get enough bids to award defensibly?).

---

## 3. Proposed RFQ Architecture

**Guiding principle:** the RFQ becomes a first-class sourcing document with its own **line scope**, seeded from BOQ / Material Request / Item Library, that every invited vendor quotes against — enabling true comparison, budget control, matrix approval, and (later) a vendor portal, all reusing engines you already have.

**New/upgraded entities:**
- `Rfq` (+ fields): ClientId (via project), CostCentreId (default), RequestingDepartment, RequestingUserId, **BudgetId ref**, Priority (Low/Normal/High/Urgent), RequiredDeliveryDate, IssueDate, ExpiryDate, ClosedDate, Status expanded (Draft → Issued → Responses-In → Under-Evaluation → Recommended → Awarded → Cancelled).
- **`RfqLine` (NEW — the key addition):** ItemId / Mr line ref / BoqLineId, Description, Quantity, Unit, CostCodeId (cost-centre/budget mapping per line), RequiredDeliveryDate, EstimatedUnitCost (from estimation/budget, for savings baseline). *Vendors quote against these.*
- `RfqVendor` (+ fields): SentAtUtc, AcknowledgedAtUtc, RespondedAtUtc, DeclinedReason, invitation token (for the future portal), reminder count.
- `VendorQuotation` (+ fields): DeliveryPeriodDays, WarrantyMonths, PaymentTerms, ValidityDays, Freight, TaxPct, DiscountPct, Notes, Revision (version), IsWinner.
- `VendorQuotationLine` (+ field): **RfqLineId** (binds a vendor's price to the shared scope line) — this is what makes the comparison matrix real.
- **`RfqClarification` (NEW):** RfqId, VendorId (nullable = broadcast), Question, Answer, timestamps, author — the communication centre.
- **`RfqRecommendation` (NEW):** RfqId, recommended VendorQuotationId, justification text, recommendedById, then routed through the Approval engine.
- **`VendorPerformance` (NEW, or derived view):** per-vendor rolling metrics — on-time delivery %, price-variance %, quality score, RFQ response rate, last-12-month award value — feeding the comparison and the vendor rating.

---

## 4. Database Changes Required
- **Migration 1 — RFQ scope & terms:** add RfqLine table; add the new Rfq columns; add commercial-term columns to VendorQuotation; add RfqLineId to VendorQuotationLine; add the new RfqVendor columns. Backfill: existing RFQs get no lines (legacy, read-only compatible).
- **Migration 2 — collaboration & governance:** RfqClarification, RfqRecommendation tables.
- **Migration 3 — performance:** VendorPerformance table (or a keyed read-model refreshed by a background job, mirroring CostRiskScan).
- Indexes: RfqLine(RfqId), VendorQuotationLine(RfqLineId), RfqVendor(RfqId,VendorId) unique, RfqClarification(RfqId). All additive; **no destructive changes**; reuses `AuditableEntity` (soft-delete, RowVersion, audit) conventions.

---

## 5. Workflow Improvements (validated end-to-end)

Current chain is sound; the fixes are **where control happens**:

```
Material Request ─(seed lines)→ RFQ (with line scope + cost codes)
      → Issue to N vendors (dates, expiry, notifications, [portal])
      → Vendor Quotations vs shared lines (structured terms, versions)
      → Bid-levelling comparison matrix (auto lowest/best/recommended)
      → Recommendation (justification)  ← NEW documented step
      → BUDGET VALIDATION (project + cost-centre available)  ← NEW gate
      → Approval Matrix routing (amount/dept/project tiers)  ← reuse engine
      → Award → draft PO (already exists) → GRN → Vendor Invoice → Payment
```
Key weaknesses fixed: (a) award now goes through the **Approval Matrix + ApprovalLimit** like every other money document; (b) **budget is checked before award**, not first seen at the PO; (c) every RFQ line carries a **cost code** so the spine is intact from day one; (d) a defensible **paper trail** (recommendation + comparison snapshot) is stored.

---

## 6. Vendor Comparison Design (bid-levelling matrix)
Rows = RFQ lines (+ commercial-term rows); columns = vendors. Per line: unit price, extended, and delta vs the lowest / vs the budget estimate. Term rows: delivery days, warranty, payment terms, validity. Footer per vendor: landed total (incl. freight/tax/discount), vendor rating, on-time %, compliance status. **Auto-badges:** 🟢 Lowest price · ⚡ Best delivery · ⭐ Highest rated · ✅ Recommended (configurable weighting: price / delivery / rating). Export to PDF (audience-aware, reuses the doc engine) + XLSX. Partial awards (line-level split across vendors) as a phase-2 option.

---

## 7. Approval Flow Design
Add `Rfq`/`RfqAward` to `DocTypes.Routable`; on **recommend**, route through the existing `ApprovalEngine` at the **awarded amount**, honouring the same matrix bands you already seed (0–1k Dept Mgr → 1k–10k PM → 10k–50k Director → 50k+ CEO — configurable in the Approval Matrix screen, incl. department- and project-scoped rules). ApprovalLimit + SoD (recommender ≠ approver) apply automatically. Award executes **only** after final approval; the draft-PO generation moves to the finalizer so it can't happen without sign-off.

---

## 8. Dashboard Requirements (RFQ cockpit)
Tiles: Open RFQs · Awaiting vendor responses · Awaiting evaluation · Awaiting approval · Vendor response rate % · Avg procurement cycle time (issue→award) · Realised savings (awarded vs budget estimate) · RFQ aging buckets. Exec widget: value in the sourcing pipeline. Reuses the shared KPI helper + the Executive/Procurement dashboards.

---

## 9. API Requirements
RFQ line CRUD + "seed from MR/BOQ/Items"; issue (with notifications); clarifications CRUD; comparison (multi-criteria); recommend; approve/return (engine); award (finalizer→PO); dashboard + reports (status, response, savings, performance, aging); attachments (reuse Documents with `EntityType=Rfq`). All JSON/JWT, project-scoped, deep-link enabled — **mobile-ready by default** (same API the future app + vendor portal consume).

---

## 10. Mobile App & Vendor Portal Readiness
Every endpoint is REST/JWT and returns deep-link slugs, so the planned mobile app consumes RFQ approvals/notifications with no rework. **Vendor portal readiness:** the `RfqVendor` invitation token + a scoped "vendor" identity are laid down now (data model only) so a future external portal (vendor logs in → sees invited RFQs → submits a quote/attachments → answers clarifications) needs **no schema redesign** — just the external auth surface and screens.

---

## Proposed phased delivery (dev-first, each phase tested + deploy-approved)
- **Phase 1 — Core scope & integrity:** RfqLine (seed from MR/BOQ/Items) + cost-code per line + budget validation + expanded status + deep-linking. *Unlocks true comparison and cost-spine integrity.*
- **Phase 2 — Evaluation & governance:** structured quote terms + bid-levelling comparison matrix + recommendation + Approval-Matrix routing + award-via-finalizer.
- **Phase 3 — Collaboration & visibility:** clarifications log + RFQ attachments + notifications + RFQ dashboard/KPIs + reports.
- **Phase 4 — Intelligence & portal-readiness:** vendor performance model + savings analytics + vendor-portal data scaffolding (tokens/identity, no external UI yet).

Recommendation: build in this order — Phase 1 is the foundation everything else needs. Each phase is independently shippable.
