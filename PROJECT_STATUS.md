# PROJECT_STATUS.md — G&R Construction ERP V2.1

> **Primary source of truth for "where the project is right now."** Update after every major session.
> Companions: [CHANGELOG.md](CHANGELOG.md) · [KNOWN_ISSUES.md](KNOWN_ISSUES.md) · [WORKFLOWS.md](WORKFLOWS.md) · [API_DOCUMENTATION.md](API_DOCUMENTATION.md) · [DATABASE_SCHEMA.md](DATABASE_SCHEMA.md) · [BUSINESS_LOGIC.md](BUSINESS_LOGIC.md) · [PROJECT_CONTEXT.md](PROJECT_CONTEXT.md)

_Last updated: 2026-06-29_

## Environments (IMPORTANT)
| Env | URL | DB | Build | Use |
|---|---|---|---|---|
| **Development** | http://localhost:5050 | `GRC_ERP` | Debug (`dotnet run`) | **ALL development happens here** |
| **Production** | http://localhost:8081 (IIS) | `GRC_ERP_Prod` | Release | Live, real data — **changes require testing + explicit approval** |

**Rule:** never modify production directly. Flow = Develop (5050) → test → user approval → deploy to prod. Static-only changes deploy by copying files into `D:\GRC-ERP\app\wwwroot` (classic `UseStaticFiles`, no restart); backend changes use `deploy\Publish.ps1` + app-pool restart (or the `app_offline.htm` swap). _Dev and prod are currently in sync (Arabic/RTL + Dashboards grouping deployed 2026-06-29)._

## Current development status
Core ERP (Phases 0–9) **built, verified, and deployed to production**. **Arabic localization + RTL (UI-only)** and the grouped **"Dashboards"** menu are now **deployed to production** too (2026-06-29, user-approved). Remaining localization items (notification-text, PDF, chart-axis RTL) are enhancements — see Pending.

## Completed modules
- **P0–P1** Platform: clean architecture, auth/JWT, RBAC, users/roles/permissions, departments/designations, numbering, audit, settings, notifications.
- **P2** Sales: clients, inquiries, site surveys, BOQ, estimation, quotations (→ auto-create project).
- **P3** Project & financial spine: projects, WBS/cost codes, budgets (from BOQ + re-sync), cost ledger, change orders, progress/EVM.
- **P4** Procurement & inventory: material requests, RFQ→award, POs, goods receipts, vendor invoices/payments, vendors, materials, warehouses, stock, transfers, low-stock.
- **P5** Custody, expenses, billing: custody accounts/transactions/replenishments, expenses, client invoices (SOV/retention/advance), payments, retention.
- **P6** Equipment: master, allocation/utilization, fuel/maintenance→ledger, hourly cost, requests.
- **P7** Workflow & field: approval engine (matrix/SoD/delegation/escalation), approval center, RFI, daily logs, risk, punch list, documents.
- **P8** Analytics & closeout: executive/finance/procurement/equipment dashboards, S-curve/EVM, exports, closeout.
- **P9** Hardening/backlog: WBS hierarchy, project-scope IDOR closure, BOQ/quotation revisions, stock transfers, contracts, resources/timesheets, scheduling.

## Recently shipped (dev + prod, 2026-06-29)
- **"Dashboards" menu group** — Executive / Finance / Procurement / Equipment Dashboard consolidated under one collapsible sidebar group (home "Dashboard" + "Approvals" stay top-level).
- **Arabic + RTL localization (UI-only)** — shipped to dev **and** prod:
  - ✅ i18n engine (`wwwroot/js/i18n.js`): English-string→`/i18n/<lang>.json` dictionary + DOM-translation layer (text nodes + MutationObserver) — translates the whole config-driven SPA without per-screen edits.
  - ✅ Resource files `wwwroot/i18n/en.json` (identity) + `ar.json` (~250 terms: menu, titles, columns, fields, buttons, statuses, messages).
  - ✅ Full RTL: `<html dir/direction="rtl">` activates the Omah theme's native RTL + `wwwroot/css/rtl.css` (utilities, mobile, badges) + `deznav-init.js` drives theme direction from `grc.lang` + a JS content-margin mirror.
  - ✅ Language switch on **login** and **header** (globe dropdown); choice persisted (`localStorage.grc.lang`); applied on reload.
  - ✅ Verified on dev: login/menu/titles/table-headers/form-labels/buttons/statuses translate; sidebar flips right; LTR↔RTL switching clean; no console errors.
  - 🔜 See "Pending".

## In review on dev — NOT yet on prod (2026-06-29)
- **Centralized PDF / Document Engine (Phase 1)** — `IDocumentEngine`/`PdfDocumentEngine` (QuestPDF) as a core platform service: branded PDFs with company-master branding, diagonal **status watermark**, **approval stamp** (from the approval engine), **QR verification** (+ anonymous `/verify` page), metadata, line table, totals, signature area, page numbering. **Phase 1 + 2 done — 13 document templates** via the one engine: Quotation, BOQ, Purchase Order, Estimation, Material Request, Variation Order, RFI, Payment Certificate, Daily Site Report, Progress Report, and Project Completion/Handover/Warranty Certificates. Engine supports table, prose (certificates) and multi-table (daily report) layouts. *Download PDF* buttons on each list + a Certificate dropdown on the project hub. **Branding Master done** — a "Company & Branding" screen (logo/stamp/signature upload as base64, brand colour, phone/email/website) whose changes flow automatically into every future PDF (verified). Verified on dev (valid PDFs; Quotation + Completion Certificate inspected). **Awaiting your review before prod.** Follow-on (KNOWN_ISSUES I5–I11): RFQ + Vendor Comparison templates (quick), NCR + Site Inspection (need modules), email delivery + tracking, print/email history, template versioning, revision-compare, attachment embedding, branding-master UI.
- **Master Item & Description Library** — a centralized, reusable item catalogue (code/name/detailed-description/category/subcategory/unit/default-rate) referenced by **BOQ / Estimation / Quotation / Change Orders (Variation) / Material Requests / Purchase Orders / Vendor Quotations** line editors via an autocomplete that **auto-fills** description+unit+rate, stays **override-editable per line**, and supports **inline-create** with a **duplicate-similarity warning**. New `Items` table + nullable `ItemId` on **seven** line tables (migrations `ItemLibrary` + `LineItemRefProcurement`); `ItemsController` (CRUD + `/search` + `/similar`). Built + **verified on dev (5050)** across the full chain; **awaiting your review before any prod deploy** (fully reversible). Next (optional): **AI-assisted BOQ generation** off the library; fuzzy duplicate matching.

## Pending tasks / next steps
1. Extend `ar.json` to cover the long tail of rare labels (current misses fall back to English — graceful).
2. Localize **backend-generated notification text** (store a message key + params, translate on render) — currently stored in English.
3. **Print/PDF in Arabic** (RTL page direction + Arabic-capable font embedding).
4. Deeper **charts RTL** (axis mirroring; legend/tooltip RTL already set).
5. Add more languages later by dropping in `/i18n/<code>.json` (no code/DB change) — architecture supports it.
6. After review + approval: deploy the localization to production.
7. Carryover: Gantt/critical-path UI, Documents binary upload, email/SMTP delivery for notifications.

## Known issues
See [KNOWN_ISSUES.md](KNOWN_ISSUES.md).
