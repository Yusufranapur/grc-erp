# Business Intelligence & Reporting Center — Analysis and Redesign Proposal
_Prepared 2026-07-12 on user instruction: review reporting best practices (Primavera P6, Oracle ERP, SAP, D365, Procore, ACC, Odoo, Zoho Analytics, Power BI standards), compare with the current implementation, and redesign the Reporting Module into a full BI Center. Based on a full read of the live reporting code (ReportsController + ReportEngine + XlsxWriter, AnalyticsController dashboards, DeepLinks registry, UserListPreset, Activity Center, audit trail)._

---

## 1. Current state (honest inventory)

**What exists and is solid (reused, not rebuilt):**
- A catalog-driven report engine (`ReportsController` → `ReportResult` typed columns/rows) with **12 reports**: Project Financial Summary, Budget vs Actual (cost code), Cost Ledger, Client Invoice Register, AR Aging, Expense Register, PO Register, Vendor Invoice Register, AP Aging, RFQ Register & Aging, RFQ Savings, Vendor Performance Scorecard.
- **Branded Excel export** per report, CSV, print; per-report filters (project / status / date range); everything **scoped to the caller's visible projects**.
- **5 dashboards** (Executive portfolio, Finance, Procurement + RFQ cockpit, Equipment, Maintenance) with KPI tiles; a **deep-link registry** covering every entity; the Activity Center + append-only audit trail; saved-filter presets (on list pages).

**What is missing vs the requested BI standard (the gap list):**
| Gap | Detail |
|---|---|
| G1 No Reporting Center | One flat dropdown of 12 reports — no categories, no descriptions, no per-category landing |
| G2 No drill-down | Every report is a flat table; a number can't be opened into its breakdown (the core Power BI / Zoho behaviour) |
| G3 No hyperlinks in reports | Client/project/vendor/document numbers are plain text — dead ends (the deep-link registry exists but reports don't use it) |
| G4 Missing report families | Nothing for: company performance, project summary/cost-breakdown/profitability, BOQ variance, quotation margins, vendor comparison, PO delivery, cost-center budget/transactions, custody (0 reports!), equipment (0 reports!), revenue/cash-flow, approvals (avg time), user activity, audit |
| G5 No PDF export | Excel/CSV/print only — the QuestPDF engine exists but reports don't use it |
| G6 No group-by / summary strip | No subtotals, no summary→detail→transaction levels |
| G7 No saved report filters | Presets exist for LIST pages only |
| G8 No scheduled reports | No daily/weekly/monthly email delivery (SMTP is live) |
| G9 Dashboard KPIs don't open reports | Tiles link to module lists, not to a matching filtered report |

## 2. Industry pattern adopted (what P6/SAP/D365/Procore/Zoho/Power BI teach)
1. **Three levels for every subject:** Summary (KPIs/groups) → Detail (rows) → Transaction (the source document) — *never a dead-end number*.
2. **Drill = filtered navigation**, not new screens: clicking a summary row re-runs a child report with that row's key as the filter; clicking a document number opens the document. (Power BI drill-through, SAP report-report interface, Zoho drill.)
3. **A categorized catalog** with descriptions (Procore/ACC report library, D365 workspaces).
4. **Subscriptions**: any report + saved filters + frequency → email with attachment (Power BI subscriptions, Zoho schedules).
5. **Dashboards and reports share definitions**: a KPI is a saved summary of a report, so clicking it opens that report pre-filtered.

## 3. Architecture (one engine upgrade powers every report)

**Engine additions (generic — every current + future report inherits them):**
- **Hyperlinked cells:** `ReportColumn` gains `LinkSlug`; rows carry a hidden `{key}Id` — the renderer draws `#slug/{id}` links using the existing DeepLinks slugs. → G3, Hyperlink Integration requirement.
- **Drill-down:** a report definition gains `Drill = { childReport, paramFrom }`. Clicking a row runs the child report filtered by that row's key, with a **breadcrumb** (Company → Project → Cost Center → Transactions). Terminal level = document deep link. → G2, "every number clickable".
- **Group-by + summary strip:** optional `groupBy` request param (engine emits subtotal rows) + a per-report KPI strip above the table (the "Summary view"). → G6.
- **PDF export:** generic `PdfReportWriter` (QuestPDF, same branding as document PDFs) next to the existing XlsxWriter → every report gets PDF + Excel + CSV + Print. → G5.
- **Saved report filters:** reuse the `UserListPreset` mechanism with scope `report:{key}`. → G7.
- **Scheduled reports:** new `ReportSchedule` entity (report, saved filters, frequency daily/weekly/monthly/quarterly, recipients, format) + a background dispatcher (same pattern as the cost-risk scanner) that emails the export. Admin screen under System. → G8.
- **KPI↔report contract:** dashboard tiles get `reportKey + params` so every KPI opens its matching filtered report. → G9.

**Reporting Center UI (replaces the flat picker):** a dedicated page with 11 category cards → report list with plain-language descriptions → run panel (filters, group-by, saved filters) → summary strip → linked/drillable table → export bar. EN/AR.

## 4. Report coverage plan (category → reports; ✱ = new, ↻ = upgrade of existing)

- **Executive:** ✱Company Performance (projects counts incl. delayed [end-date passed, not completed], revenue, expenses, profit, AR, AP; drill Company→Project→Transactions); ↻Project Financial Summary (add links + drill).
- **Project:** ✱Project Summary (client, PM, site engineer, dates, status, progress, budget, actual, profitability); ✱Project Cost Breakdown (Project→Cost Center→Cost Code→Transactions w/ budget/actual/remaining/variance); ✱Project Profitability (contract + variations − procurement/expenses/equipment/labour = gross profit & margin %).
- **BOQ:** ✱BOQ vs Actual (BOQ qty & estimate vs actual procurement cost per line, variance) — uses the BoqLine↔RFQ↔PO↔quotation links already in the schema.
- **Quotation:** ✱Quotation Margin Register (value, cost, margin %, status, revision count; drill Quotation→Items→Cost Source [Manual/RFQ/Historical/Contract — already stored]).
- **Procurement:** ↻RFQ Register (add cost center + selected vendor + approval status + links); ✱Vendor Comparison (per RFQ: prices/delivery/warranty/rating/recommendation — the matrix as an exportable report); ↻PO Register (add cost center + **delivery status** from GRN quantities: Not delivered / Partial / Delivered).
- **Cost Center:** ✱Cost Center Budget (allocation, actual, remaining, utilization %); ✱Cost Center Transactions (unified ledger: POs, expenses, custody lines, equipment costs — the CostEntry spine already unifies these; drill to each source document).
- **Custody:** ✱Custody Summary (holder, assigned, spent, remaining); ✱Custody Breakdown (holder→project→cost center: allocation, top-ups/returns, available, spent, remaining; full drill); ✱Custody Transactions (date, expense, project, cost center, amount, approval status); ✱**Custody Spent Detail page** — per-assignment traceable view: every expense w/ category, receipts (attachments), approval history, **running balance after each transaction** (the CustodyEntry ledger already stores the trail).
- **Equipment:** ✱Equipment Utilization (equipment, project, utilization %, fuel, maintenance); ✱Equipment Cost (by project / by cost center).
- **Financial:** ✱Revenue (by client / project / month); ✱Expense (by project / cost center / category); ✱Cash Flow (money in, money out, outstanding AR/AP, **future commitments** = open PO balances); ↻Budget vs Actual (add cost-center level + drill + links).
- **Vendor:** ✱Vendor Spend (per vendor: POs, invoices, payments, outstanding); ↻Vendor Performance (links + drill to that vendor's RFQs/POs); delivery compliance & response rate come from the performance engine (already computed).
- **Approvals:** ✱Approval Register+ (pending/approved/rejected counts + **average approval time** from request→final decision, by user / doc type / project).
- **User Activity:** ✱User Activity (per user: logins [login events will start being audit-logged — small backend addition], documents created, approvals decided, changes made — all from the audit trail).
- **Audit:** ✱Audit Detail (filterable record changes / status changes / approval history — a report view over the existing Activity Center data, exportable).

**Total: ~22 new reports + 5 upgrades**, all on the one upgraded engine, all scoped by project visibility, all EN/AR.

## 5. Delivery phases (each independently shippable, dev-first, deploy only on approval)
- **R1 — Engine + Reporting Center (the foundation):** categorized center UI, hyperlinked cells, drill-down framework + breadcrumb, PDF export, group-by + summary strips, saved report filters; rewire the existing 12 reports with links/categories. *Everything after this is "just add report definitions".*
  **STATUS: DEPLOYED TO PROD 2026-07-12** (backup `predeploy_20260712_bi_r1.bak` + `appbackup_20260712_bi_r1`; no DB migration — prod stays at 57; analytics.js v=42, ar.json 1,491; edge verified). Tested on dev with admin + rajifaraj, EN/AR, drill chain, exports, presets.
- **R2 — Executive + Project + Financial pack** (company performance, project summary/cost-breakdown/profitability, BOQ variance, quotation margins, revenue, expense, cash flow, budget-vs-actual upgrade).
  **STATUS: BUILT + TESTED ON DEV 2026-07-12** — 8 new reports (catalog now 20) incl. 4-level drill Company → Cost Centers → Cost Codes → Ledger; budget-vs-actual gained a Cost Center column + center drill filter; no DB migration; analytics.js v=43, ar.json 1,547. ⏳ HOLD — awaiting approval for prod deploy.
- **R3 — Procurement + Cost Center + Custody + Equipment + Vendor pack** (incl. the Custody Spent Detail page).
  **STATUS: BUILT + TESTED ON DEV 2026-07-12** — 7 new reports (catalog now 27, 7 categories incl. Custody + Equipment cards): cost-center-transactions (per-row links to source documents via new "@" link convention), custody-summary → custody-ledger drill with running balance (delivers the Custody Spent Detail requirement inside the engine), equipment-utilization, equipment-cost, vendor-spend → po-register drill, vendor-comparison; upgrades: po-register + GRN delivery status (Not delivered/Partial/Delivered) + vendor filter, rfq-register + awarded-vendor link. No DB migration; analytics.js v=44, ar.json 1,597. ⏳ HOLD — awaiting approval for prod deploy.
- **R4 — Governance + automation:** approval-time analytics, user activity (incl. login auditing), audit report, **scheduled email reports**, dashboard KPI→report wiring.
  **STATUS: BUILT + TESTED ON DEV 2026-07-12** — Governance category (catalog now 30, 8 categories): approval-analytics (avg decision time + oldest pending per doc type), user-activity (logins/changes/decisions from the audit trail; Audit.Read sees all, others self-only), audit-detail (latest 10k entries w/ per-row record links). **Scheduled Reports** (System menu, Reports.FullControl): ReportSchedule entity + migration 58 `AddReportSchedule`, 5-min background dispatcher, per-frequency trailing date window, xlsx/pdf attachment via extended IEmailSender, "Send now" action, runs at 09:00 Kuwait. Dashboard KPI tiles now open matching reports via new `#reports/{key}` deep link (Contract→company-performance, Billed→revenue, AR→ar-aging, Actual cost→cost-center-transactions, Margin→profitability, AP→ap-aging). crud v=114, app v=58, analytics v=45, ar.json 1,636.
  **DEPLOYED TO PROD 2026-07-12** — migration 58 `AddReportSchedule` applied at warm-up (backups `predeploy_20260712_bi_r4.bak` + `appbackup_20260712_bi_r4`); versions + edge verified; dev = prod IN SYNC (58 migrations).

**ALL FOUR PHASES (R1–R4) ARE LIVE ON PRODUCTION — the BI programme in this proposal is complete.**

DB impact: **one small migration** (`ReportSchedule` table + login-event audit uses the existing AuditLogs). Nothing destructive.
