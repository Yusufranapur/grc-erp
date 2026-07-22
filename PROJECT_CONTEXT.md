# PROJECT_CONTEXT.md — G&R Construction ERP V2.1

> **Source of truth for project scope, architecture, and module inventory.**
> Update this file whenever a **new module** is added or the architecture changes.
> Companion docs: [BUSINESS_LOGIC.md](BUSINESS_LOGIC.md) · [DATABASE_RULES.md](DATABASE_RULES.md) · [CHANGELOG.md](CHANGELOG.md)

## 1. Vision
A greenfield, enterprise-grade **Construction ERP & Project Management System** (inspired by Primavera P6, Oracle Construction, Procore) that manages the full lifecycle of a construction project — **from inquiry to financial closure and profitability** — for a company running many projects at once. The design is **Client-Centric and Primavera-inspired**: every operational, financial, procurement, custody, progress, and reporting transaction is traceable back to a **Client** and **Project** through enforced FK relationships and workflow controls.

Built from scratch (no code reuse from the legacy G&R system) using the **same tech stack**.

## 2. Tech stack & architecture
- **.NET 9 / ASP.NET Core 9** Web API + a **config-driven SPA** (vanilla JS over the Omah Bootstrap 5 theme).
- **EF Core 9 / SQL Server 2025** (code-first migrations).
- **JWT** auth (claims: `sub`, `unique_name`, `superadmin`, `Role`, `perm`).
- **Clean architecture**, SOLID, layered:
  - `GRC.Domain` — entities + enums (no dependencies).
  - `GRC.Application` — abstractions/interfaces (`IAppDbContext`, `ICurrentUser`, `INumberGenerator`, `IApprovalEngine`, `IApprovalFinalizer`, `IProjectFinancials`, `IProjectScope`).
  - `GRC.Infrastructure` — `AppDbContext`, interceptors, numbering, seeding, migrations.
  - `GRC.Web` — controllers, services (engine/finalizer/scope/financials), `wwwroot` SPA.
  - `GRC.Tests`.
- **Hosting (dev):** `dotnet run` on `0.0.0.0:5050`. Public access via port-forward (`37.34.244.99:5050`). Admin: `admin` / `ChangeMe!2026` (change in prod).
- **Hosting (production):** IIS in-process, ASP.NET Core 9 Hosting Bundle. Published to `D:\GRC-ERP\app`; deploy package + scripts in `D:\New G&R\deploy\` (`README-DEPLOY.md`, `GO-LIVE-CHECKLIST.md`, `Setup-IIS.ps1`, `Setup-SqlLogin.sql`, `Publish.ps1`, prod `web.config` + `appsettings.Production.json`). Prod runs **Production** env on a clean DB **`GRC_ERP_Prod`** (separate from the dev `GRC_ERP`), app-pool identity `IIS APPPOOL\GRC-ERP` with integrated SQL auth, secrets in `appsettings.Production.json` (strong JWT key + admin password pre-generated). **Not yet deployed** — the package is prepared; SQL + IIS steps are run by the user (elevated).

## 3. Frontend structure (`wwwroot`)
- `index.html` — shell (login overlay + Omah deznav). **Asset links are cache-busted `?v=N` — bump N on every css/js change.**
- `js/crud.js` — config-driven engine; `G.modules` registry renders list/form/workflow screens + custom renderers (`approvalCenter`, `executive`, `wbs`, `roles`, `projects`).
- `js/app.js` — auth, hash routing, mobile nav.
- `js/hub.js` — Project Hub (financials, cost ledger, S-curve/EVM, closeout).
- `js/analytics.js` — Executive Dashboard + **Finance / Procurement / Equipment dashboards** (Chart.js) + CSV/print helpers.
- `css/app.css` — overrides + responsive layer (mobile/tablet/desktop).
- **Icons: use FontAwesome (`fa fa-*`).** The theme's `flaticon-381-*` glyph set is BROKEN in this build (renders in body font) — do not use it.

## 4. Module inventory & status
Phases tracked live in the dashboard (`/api/v1/dev-progress`). Status: ✅ done · ⚠️ partial · ❌ planned.

| Area | Modules | Status |
|---|---|---|
| **Security/Platform (P1)** | Users, Roles & Permissions (RBAC), Departments, Designations, Numbering, Audit Log, Company Settings, **Notifications (bell + inbox) ✅** | ✅ |
| **Sales (P2)** | Clients (+360 overview), Inquiries, Site Surveys, BOQ, Estimation, Quotations | ✅ |
| **Project & Finance spine (P3)** | Projects & Team, WBS/Cost Codes, Budget (from BOQ), Cost Ledger, Change Orders, Progress/EVM | ✅ |
| **Procurement & Inventory (P4)** | Material Requests, **RFQ → Vendor Quotations → compare → award→PO ✅**, Purchase Orders, Goods Receipts, Vendor Invoices & Payments, Vendors, Materials, Warehouses, Stock, Stock Transfers, Low-Stock Alerts | ✅ |
| **Custody/Expenses/Billing (P5)** | Custody (+ over-budget routing), Expenses, Client Invoices (SOV/retention/advance), Payments, Retention Releases, Advances | ✅ |
| **Equipment (P6)** | Equipment Master (+ **hourly rate ✅**), Categories, Allocations, Utilization, Fuel & Maintenance (→ cost ledger on approval), Equipment Cost → ledger (+ **from-utilization hours×rate ✅**), Equipment Requests | ✅ |
| **Workflow & Field (P7)** | **Approval Engine** (matrix-routed), Approval Center, Notifications/bell, RFI, Daily Logs, Risk Register, Punch List, Documents | ✅ |
| **Analytics & Closeout (P8)** | Executive Dashboard, **Finance Dashboard ✅**, **Procurement Dashboard ✅**, **Equipment Dashboard ✅**, S-Curve & EVM, Reports/Exports (CSV/print), Project Closure | ✅ |
| **Mobile App (P10)** | Phase 1 per [MOBILE_APP_ARCHITECTURE.md](MOBILE_APP_ARCHITECTURE.md) (Flutter, internal distribution). **M1 backend foundation ✅ on dev, ships DORMANT** (`MobileApi:Enabled` flag): `/api/mobile/v1` auth facade (body tokens, device-bound sessions), MobileDevice registry + admin screens, MobileAppVersion update gate, dashboard aggregate, offline `clientRequestId` idempotency — migration 63. **M2 Flutter skeleton ✅** (repo `D:\GRC-Mobile`: flavors, EN/AR+RTL, secure auth S01–S08, shell + live dashboard + profile/devices). **M3 Approval + Notification centers ✅** (approve/reject/return/delegate + withdraw/remind, deep links, badges; live round-trip verified). **M4 field capture ✅** (projects 360, custody workspace w/ statement + record-expense, expenses w/ receipt camera → compressed upload → submit; live e2e CUX-2026-0010 w/ receipt DOC-0001 routed to approval; 27 tests). **M5 ✅** (RFQ/PO read views + vendor comparison + 4 mobile reports; **FCM push LIVE — verified on the owner's iPhone**). **M6 ✅** (offline outbox + sync center, pre-save receipts, read/options cache for cold offline start, biometric lock, version gate armed on prod). **PHASE 1 FEATURE-COMPLETE — backend live on prod (migration 63), app runs prod-first, distributed via TestFlight.** Remaining before wider rollout: "Mobile Pilot" quarantine project + UAT with pilot users. | ✅ |
| **Hardening & Backlog (P9)** | WBS hierarchy + weighted progress; project-scope (IDOR) hardening; Finance/Procurement/Equipment dashboards; BOQ/Quotation revisions; stock transfers + min-stock alerts; equipment fuel/maint + hourly-rate cost roll-up; **Contracts & milestones ✅**; **Custody replenishment workflow ✅**; **Resources + Timesheets (labour actuals) ✅**; **Scheduling: task dependencies + baselines ✅** (Gantt UI pending) | ✅ |

## 5. Cross-cutting mandatory rules (enforced)
1. **Client-centric / no orphans** — every transaction links to a Project (and Client through it); global FK `Restrict`.
2. **Global auto-numbering** — all documents auto-numbered, unique, non-editable, concurrency-safe.
3. **Segregation of duties** — a user can NEVER approve their own request; never appears in their own approver dropdown.
4. **Project-scoped visibility** — non-admins (not super-admin / `Projects.FullControl`) see and act on **only** their assigned projects, enforced on **every** single-record endpoint (List, GET-by-id, Create, Update, Delete, Submit) returning `NotFound` outside scope; approval authority is intentionally cross-project (engine-governed). See BUSINESS_LOGIC §7 Security.
5. **Audit** — entity changes + approval actions are logged.

## 6. Known gaps / backlog
See `QA-Report-Phase0-8.md` and `QA-BugHunt-Findings.txt` for the live gap list. **All planned phases/modules are now complete** (P1–P9): the IDOR class + bug #12, dashboards, revisions, stock transfers/min-stock, equipment fuel/maint + hourly cost, RFQ→award, contracts, custody-replenishment workflow, resources/timesheets, scheduling deps+baselines, and notifications are all built & verified. **Remaining refinements (non-blocking):** a visual **Gantt/critical-path UI** for the scheduling dependencies (the API + baselines are done); binary file upload for Documents; richer email/SMTP delivery for notifications (currently in-app inbox only). Roadmap dashboard ~99%.
