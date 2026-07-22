# G&R Construction ERP V2.1 — Architecture Blueprint

**Status:** DRAFT FOR APPROVAL · architecture only — **no application code until this is signed off** (per spec).
**Author:** Claude (Opus 4.8) · **Date:** 2026-06-28
**Build decision (confirmed):** **Greenfield from scratch** — brand-new solution, brand-new database, **zero code reuse** from the existing G&R ERP. Same **technology stack and architecture patterns** only. **Full scope** (all ~24 modules) architected up front, built in phases.

> This single document delivers all **nine artifacts** the spec requires before coding:
> 1. ERD · 2. Database Schema · 3. Entity Relationships · 4. RBAC Matrix · 5. Approval Matrix · 6. Navigation Structure · 7. API Design · 8. Folder Structure · 9. Development Roadmap.
> Read §0 for the summary and the decisions I need approved (§17). Sections §4–§16 are the artifacts.

---

## Table of Contents

0. Executive summary
1. Solution identity, technology stack & non-negotiable principles
2. Module catalog (full scope, ~24 modules) with phase tags
3. The financial spine — Cost Code + 5-layer cost model
4. **Artifact 1 — Entity Relationship Diagram (ERD)**
5. **Artifact 3 — Entity relationships (cardinalities & rules)**
6. **Artifact 2 — Database schema (tables & key columns)**
7. Global numbering & reference system
8. Project lifecycle & status model
9. **Artifact 4 — RBAC matrix (roles × modules × actions)**
10. **Artifact 5 — Approval matrix & the dynamic workflow engine**
11. Cross-cutting concerns (audit, visibility, concurrency, soft-delete, security rules)
12. **Artifact 6 — Navigation structure (sitemap)**
13. **Artifact 7 — API design**
14. **Artifact 8 — Solution / folder structure**
15. **Artifact 9 — Development roadmap (phased)**
16. Reporting & dashboards
17. Decisions I need you to approve

---

## 0. Executive Summary

This is a **client-centric, project-centric Construction ERP** modeled on Primavera P6, Oracle Construction, and Procore. Every operational, financial, procurement, custody, progress, and reporting record is traceable through enforced foreign keys back to a **Project** and ultimately a **Client** — no orphan records.

Five design pillars hold the whole system together:

1. **Project is the aggregate root.** If a record costs money, earns money, consumes a resource, or reports progress, it carries `ProjectId`. Master data (Clients, Vendors, Materials, Equipment, Users, Cost Codes) does not.
2. **Cost Code + Cost Type is the financial spine.** Estimate (BOQ) → Budget → Committed (PO/Subcontract) → Actual (Expense/Bill/Custody/Material/Equipment) → Forecast (EAC) all reference the *same* `(ProjectId, CostCodeId, CostType)` key, so every figure reconciles automatically. This is what makes the spec's requirement — *"actual cost must automatically update budget consumption"* — actually function, and it catches overruns at the **commitment** stage, not after the cash is gone.
3. **Auto-generated, concurrency-safe document numbers** for every entity, with configurable prefixes and year/project scoping. Manual reference entry is forbidden.
4. **One dynamic, polymorphic approval engine** routes every money/scope movement by an amount-banded matrix, enforces segregation of duties ("never approve your own"), supports approve/reject/return/delegate/forward/escalate, and writes an immutable audit trail. No hardcoded approvals.
5. **Project-scoped visibility.** Non-admin users see only the projects they are assigned to; every project dropdown in the system is filtered to the logged-in user.

The build is **clean architecture** (Domain / Application / Infrastructure / Web) on **ASP.NET Core 9 + EF Core 9 + SQL Server 2025**, fronted by a **configuration-driven SPA**, deployed under **IIS/Kestrel** — the same stack and standards as the existing G&R system, but **not one line of its code, schema, or business logic is reused**.

---

## 1. Solution Identity, Technology Stack & Principles

### 1.1 Identity (proposed — see Decision D0)
| Item | Proposed value | Note |
|---|---|---|
| Product name | **G&R Construction ERP** (internal: GRC ERP V2.1) | distinct from "G&R ERP" |
| Solution file | `GRC.sln` | |
| Root namespace | `GRC` (e.g. `GRC.Domain`, `GRC.Web`) | deliberately **not** `GR.ERP.*` to guarantee zero collision/reuse |
| Database | `GRC_ERP` (new, empty) | separate server login; existing `GR_ERP` untouched |
| Default port (dev) | Kestrel `:5050`; IIS site later | avoids the existing `:8080/:8090/:5000` |

### 1.2 Technology stack (same as existing G&R — by instruction)
- **Runtime/Framework:** .NET 9 / ASP.NET Core 9 (Web API + static SPA host).
- **ORM:** EF Core 9, **code-first** migrations, SQL Server 2025 (SQLEXPRESS instance, as on this machine).
- **Auth:** ASP.NET Core Identity + **JWT bearer** tokens; refresh-token rotation.
- **Validation:** FluentValidation. **Mapping:** AutoMapper. **Logging:** Serilog (file + console).
- **UI:** Configuration-driven Single-Page Application (vanilla JS + a metadata map that auto-renders list/detail/forms from per-entity config) served from `wwwroot` — the same proven pattern as the current system, rebuilt fresh. Responsive / mobile-first.
- **PDF/Export:** server-side document generation for invoices, POs, certificates, reports; CSV/Excel export.
- **Background jobs:** hosted services for numbering pre-warm, overdue/maintenance reminders, escalation timers, notification dispatch.

### 1.3 Architectural principles (every module obeys these)
1. **Aggregate root = Project** for all transactions; **Client-centric** traceability end-to-end.
2. **Enter once, reuse everywhere.** Selecting a Project pre-fills Client/Property/Unit/Budget/Cost Codes/Vendors/Team and defaults on every child form. Values are typed in exactly one place.
3. **Cost Code is the spine.** Estimate/Budget/Commitment/Actual share `(ProjectId, CostCodeId, CostType)`.
4. **Derive, don't duplicate.** Totals are computed; Client is derived from the Project chain, not re-stored on every child.
5. **No orphan records.** Mandatory FKs enforce Project (and through it, Client) on every transactional table.
6. **Money moves in defined stages** — Budget → Committed → Actual → Paid — each with one owning document and one budget impact (no double counting).
7. **Everything that moves money or scope is approvable & audited** through one engine; SoD enforced; audit immutable.
8. **Auto-number everything**; manual reference entry blocked; concurrency-safe generation at the service/DB layer.
9. **Simple by default, powerful when needed.** The core lifecycle path is one obvious flow; advanced tools (RFI, Change Orders, Cost Ledger detail, Timesheets) are progressively disclosed.
10. **SOLID, repository + service layer, modular** — clean architecture boundaries; no business logic in controllers or the UI.

---

## 2. Module Catalog (full scope) with Phase Tags

Legend: **P1** foundation · **P2** sales→project · **P3** financial spine · **P4** procurement/inventory · **P5** custody/expenses/billing · **P6** equipment · **P7** field/controls · **P8** analytics/closeout.

| # | Module | Phase | Core entities |
|---|---|---|---|
| 1 | Organization (Departments, Designations) | P1 | Department, Designation |
| 2 | Users & Security (RBAC) | P1 | User, Role, Permission, RolePermission, UserRole |
| 3 | Reporting & Approval Structure | P1 | ReportingLine, ApprovalAuthority |
| 4 | **Workflow / Approval Engine** | P1 | ApprovalMatrixRule, ApprovalRequest, ApprovalStep, ApprovalDecision, Delegation |
| 5 | Numbering & Reference System | P1 | NumberSequence |
| 6 | Audit & Activity Log | P1 | AuditLog, ActivityLog |
| 7 | Notifications | P1 | Notification, NotificationPreference |
| 8 | Settings / Configuration | P1 | AppSetting, CompanyProfile |
| 9 | **Client Management** | P2 | Client, ClientContact, (Property, Unit — optional real-estate hierarchy) |
| 10 | Inquiry Management | P2 | Inquiry |
| 11 | Site Survey | P2 | SiteSurvey, SurveyAttachment |
| 12 | **BOQ Management** | P2 | Boq, BoqLine, BoqRevision |
| 13 | Estimation (internal costing) | P2 | Estimation, EstimationLine |
| 14 | **Quotation Management** | P2 | Quotation, QuotationLine, QuotationRevision |
| 15 | **Project Management & Team** | P2 | Project, ProjectMember |
| 16 | WBS & Scheduling | P3 | CostCode (WBS), Milestone, ProjectTask, Baseline |
| 17 | **Budget Management** | P3 | Budget, BudgetLine |
| 18 | Cost Ledger / Cost Control | P3 | CostEntry (ledger), roll-up views |
| 19 | Change Orders / Variations | P3 | ChangeOrder, ChangeOrderLine |
| 20 | Project Progress (S-curve/EVM-lite) | P3/P7 | ProgressUpdate, ProgressLine |
| 21 | Vendor Management | P4 | Vendor, VendorContact, VendorEvaluation |
| 22 | **Procurement** (MR→RFQ→PO→GRN→Bill→Pay) | P4 | MaterialRequest, Rfq, RfqVendor, VendorQuotation, PurchaseOrder, PoLine, GoodsReceipt, GrnLine, VendorInvoice, VendorPayment |
| 23 | Inventory & Warehouse | P4 | Warehouse, Material, StockTxn, StockTransfer, MaterialConsumption |
| 24 | **Custody Management** | P5 | CustodyAccount, CustodyTransaction, CustodyReplenishment |
| 25 | Project Expenses | P5 | Expense (→ CostEntry) |
| 26 | **Client Billing & Collections** | P5 | Invoice, InvoiceLine (SOV), Payment, RetentionRelease, AdvancePayment |
| 27 | Contract Management | P5 | Contract, ContractMilestone (often = Project + terms) |
| 28 | **Heavy Machinery & Equipment** | P6 | Equipment, EquipmentAllocation, EquipmentUtilization, FuelLog, MaintenanceOrder, EquipmentCost, EquipmentRequest |
| 29 | Daily Site Reports | P7 | DailyLog, DailyLogLabour, DailyLogEquipment |
| 30 | RFI | P7 | Rfi |
| 31 | Submittals (optional) | P7 | Submittal |
| 32 | Punch List / Snagging | P7/P8 | PunchItem |
| 33 | Risk Management | P7 | Risk, RiskAction |
| 34 | Document Management | P2+ | Document (polymorphic link) |
| 35 | **Dashboards & Analytics** | P8 | read models / views (Executive, Project, Client, Finance, Procurement, Equipment) |
| 36 | Reports & Exports | P8 | report endpoints (PDF/CSV/Excel) |

(Numbered 1–36 as discrete buildable units; they roll up to the ~24 functional areas the spec names.)

---

## 3. The Financial Spine — Cost Code + 5-Layer Cost Model

One key — `(ProjectId, CostCodeId, CostType)` — ties five layers together so every number reconciles:

```mermaid
flowchart LR
    A["① ESTIMATE<br/>BOQ / Estimation line"] -->|generate| B["② BUDGET<br/>Budget line (baseline)"]
    CO["Change Order (approved)"] -->|±| B
    B -->|approved PO / Subcontract| C["③ COMMITTED"]
    C -->|GRN / Vendor Bill| D["④ ACTUAL"]
    EXP["Expense · Material Purchase · Custody spend · Equipment cost"] --> D
    B --> F["⑤ FORECAST (EAC)<br/>= Actual + Committed + remaining budget"]
    C --> F
    D --> F
    B -. variance .-> D
```

- **CostType** is an enum: `Material=1, Labour=2, Equipment=3, Subcontract=4, Overhead=5, Other=6` (matches the spec's estimation categories).
- **CostCode** is a hierarchical WBS node (`Code`, `ParentCostCodeId`) — doubles as the Primavera-style WBS.
- Per cost code the system always knows: **Budget · Committed · Actual · Remaining (= Budget − Committed − Actual) · EAC · Variance (= Budget − EAC)**.
- **Equipment costs flow in as Actuals** (fuel + maintenance + operator + rental + insurance) keyed to `CostType=Equipment`, so the spec's requirement that *"equipment costs must be included in actual project cost and profitability"* is satisfied by the same ledger.

This spine is the single highest-leverage decision; everything financial depends on it (Decision **D1**).

---

## 4. Artifact 1 — Entity Relationship Diagram (ERD)

### 4.1 Core ERD (sales → project → cost → cash)

```mermaid
erDiagram
    CLIENT ||--o{ CLIENT_CONTACT : has
    CLIENT ||--o{ INQUIRY : raises
    CLIENT ||--o{ PROJECT : contracts

    INQUIRY ||--o{ SITE_SURVEY : "surveyed by"
    INQUIRY ||--o{ BOQ : "scoped as"
    BOQ ||--o{ BOQ_LINE : contains
    BOQ ||--o{ ESTIMATION : "costed by"
    ESTIMATION ||--o{ ESTIMATION_LINE : contains
    BOQ ||--o{ QUOTATION : "priced as"
    QUOTATION ||--o{ QUOTATION_LINE : contains
    QUOTATION ||--|| PROJECT : "approved → creates"

    PROJECT ||--o{ PROJECT_MEMBER : "team"
    PROJECT_MEMBER }o--|| USER : is
    PROJECT ||--o{ COST_CODE : "WBS"
    PROJECT ||--|| BUDGET : "has active"
    BUDGET ||--o{ BUDGET_LINE : contains
    BUDGET_LINE }o--|| COST_CODE : "keyed to"

    PROJECT ||--o{ CHANGE_ORDER : "scope change"
    CHANGE_ORDER ||--o{ CHANGE_ORDER_LINE : adjusts
    CHANGE_ORDER_LINE }o--|| COST_CODE : "re-budgets"

    PROJECT ||--o{ PURCHASE_ORDER : commits
    PURCHASE_ORDER ||--o{ PO_LINE : contains
    PO_LINE }o--|| COST_CODE : "committed to"
    PURCHASE_ORDER }o--|| VENDOR : with

    PROJECT ||--o{ COST_ENTRY : "actual cost ledger"
    COST_ENTRY }o--|| COST_CODE : "posted to"
    COST_ENTRY }o--o| VENDOR : from
    COST_ENTRY }o--o| PURCHASE_ORDER : against
    EXPENSE ||--|| COST_ENTRY : "posts"
    MATERIAL_CONSUMPTION ||--|| COST_ENTRY : "posts"
    CUSTODY_TRANSACTION ||--|| COST_ENTRY : "posts"
    VENDOR_INVOICE ||--|| COST_ENTRY : "posts"
    EQUIPMENT_COST ||--|| COST_ENTRY : "posts"

    PROJECT ||--o{ CUSTODY_ACCOUNT : "petty cash"
    CUSTODY_ACCOUNT ||--o{ CUSTODY_TRANSACTION : moves
    CUSTODY_ACCOUNT }o--|| USER : "held by"

    PROJECT ||--o{ INVOICE : "bills client"
    INVOICE ||--o{ INVOICE_LINE : "SOV lines"
    INVOICE ||--o{ PAYMENT : receives
    INVOICE ||--o{ RETENTION_RELEASE : releases

    PROJECT ||--o{ PROGRESS_UPDATE : "% updates"
    PROJECT ||--o{ PROJECT_TASK : "work items"
    PROJECT ||--o{ MILESTONE : "key dates"
    PROJECT ||--o{ RFI : questions
    PROJECT ||--o{ DAILY_LOG : "site diary"
    PROJECT ||--o{ RISK : risks
    PROJECT ||--o{ PUNCH_ITEM : snags
    PROJECT ||--o{ DOCUMENT : files

    USER }o--|| ROLE : has
    ROLE ||--o{ ROLE_PERMISSION : grants
    USER }o--o| USER : "reports to"

    APPROVAL_REQUEST }o--o| PROJECT : context
    APPROVAL_REQUEST ||--o{ APPROVAL_STEP : "routes through"
    APPROVAL_STEP ||--o{ APPROVAL_DECISION : "decided by"
    %% APPROVAL_REQUEST is polymorphic (EntityType, EntityId) → any document
```

### 4.2 Procurement & Inventory ERD

```mermaid
erDiagram
    PROJECT ||--o{ MATERIAL_REQUEST : raises
    MATERIAL_REQUEST ||--o{ MATERIAL_REQUEST_LINE : contains
    MATERIAL_REQUEST ||--o{ RFQ : "sourced via"
    RFQ ||--o{ RFQ_VENDOR : invites
    RFQ_VENDOR }o--|| VENDOR : to
    RFQ ||--o{ VENDOR_QUOTATION : receives
    VENDOR_QUOTATION ||--o{ VENDOR_QUOTATION_LINE : contains
    VENDOR_QUOTATION ||--o| PURCHASE_ORDER : "awarded → PO"
    PURCHASE_ORDER ||--o{ GOODS_RECEIPT : "received via"
    GOODS_RECEIPT ||--o{ GRN_LINE : contains
    PURCHASE_ORDER ||--o{ VENDOR_INVOICE : billed
    VENDOR_INVOICE ||--o{ VENDOR_PAYMENT : paid

    WAREHOUSE ||--o{ STOCK_TXN : holds
    MATERIAL ||--o{ STOCK_TXN : "of"
    GOODS_RECEIPT ||--o{ STOCK_TXN : "stock-in"
    MATERIAL_CONSUMPTION ||--o{ STOCK_TXN : "stock-out"
    WAREHOUSE ||--o{ STOCK_TRANSFER : moves
    PROJECT ||--o{ MATERIAL_CONSUMPTION : consumes
```

### 4.3 Heavy Machinery & Equipment ERD

```mermaid
erDiagram
    EQUIPMENT_CATEGORY ||--o{ EQUIPMENT : classifies
    EQUIPMENT ||--o{ EQUIPMENT_ALLOCATION : "assigned via"
    EQUIPMENT_ALLOCATION }o--|| PROJECT : to
    EQUIPMENT_ALLOCATION }o--o| USER : "operator"
    EQUIPMENT ||--o{ EQUIPMENT_UTILIZATION : logs
    EQUIPMENT ||--o{ FUEL_LOG : fuels
    FUEL_LOG }o--o| PROJECT : "charged to"
    EQUIPMENT ||--o{ MAINTENANCE_ORDER : services
    EQUIPMENT ||--o{ EQUIPMENT_COST : accrues
    EQUIPMENT_COST }o--|| PROJECT : "→ cost ledger"
    EQUIPMENT_REQUEST }o--|| PROJECT : for
    EQUIPMENT_REQUEST }o--o| EQUIPMENT : requests
```

---

## 5. Artifact 3 — Entity Relationships (cardinalities & integrity rules)

| Parent | Child | Cardinality | Rule |
|---|---|---|---|
| Client | Inquiry | 1 : N | Inquiry.ClientId **required** |
| Client | Project | 1 : N | Project.ClientId **required** (derivable but stored for query speed) |
| Inquiry | SiteSurvey | 1 : N | survey optional, but if present must link an inquiry |
| Inquiry | BOQ | 1 : N | BOQ.InquiryId required |
| BOQ | BoqLine | 1 : N | cascade; line.CostCodeId optional at draft, required at approval |
| BOQ | Quotation | 1 : N | quotation derived from a BOQ |
| Quotation | Project | **1 : 1** | a Project is created **only** from an **Approved** Quotation; `Project.SourceQuotationId` unique |
| Project | ProjectMember | 1 : N | only members (or admins) may access the project |
| Project | CostCode | 1 : N | project-scoped WBS; CostCode may self-reference (ParentCostCodeId) |
| Project | Budget | **1 : 1 active** | one active baseline; revisions tracked |
| Budget | BudgetLine | 1 : N | each line keyed to (CostCode, CostType) |
| Project | ChangeOrder | 1 : N | approved CO adjusts RevisedContract + Budget |
| Project | PurchaseOrder | 1 : N | PO.ProjectId required; approved PO = Committed |
| Project | CostEntry | 1 : N | the actuals ledger; every spend posts here |
| Project | CustodyAccount | 1 : N | petty-cash float held by a user |
| Project | Invoice | 1 : N | client billing; SOV lines |
| Invoice | Payment | 1 : N | collections |
| Project | Equipment(via Allocation) | N : N (time-boxed) | equipment cannot be double-allocated unless `AllowOverlap` |
| User | User | self 1 : N | reporting hierarchy (ReportingManagerId, ApprovalManagerId) |
| Role | RolePermission | 1 : N | dynamic RBAC; no hardcoded grants |
| ApprovalRequest | ApprovalStep | 1 : N | polymorphic over any document |

**Global integrity guarantees**
- Every transactional table has a **non-nullable `ProjectId`** FK (except master data). → *no orphan records* (spec mandate).
- Every table carries the audit base: `Id (GUID or bigint), CreatedAtUtc, CreatedById, UpdatedAtUtc, UpdatedById, IsDeleted, DeleteReason, RowVersion`.
- Soft delete via `IsDeleted` global query filter; hard delete only by Super Admin with reason.
- Optimistic concurrency via `RowVersion` (rowversion/timestamp) on every aggregate root.
- Document numbers are **unique** (unique index per sequence) and **immutable** after insert.

---

## 6. Artifact 2 — Database Schema (tables & key columns)

> Types are SQL Server. Every table also has the audit base from §5. Only **distinguishing** columns are listed. `→ CostCode` means the line participates in the financial spine.

### 6.1 Security & Organization
```
Department            Id, Code(auto), Name, ParentDepartmentId?, IsActive
Designation           Id, Name, Level, IsActive
User                  Id, EmployeeId(auto), UserName, Email, PasswordHash, FullName,
                      DepartmentId?, DesignationId?, ReportingManagerId?, ApprovalManagerId?,
                      ApprovalLimit (decimal), Status(Active|Disabled|Locked), IsSuperAdmin
Role                  Id, Name, Description, IsSystem, IsCheckerRole
Permission            Id, Module, Action(NoAccess|Read|Create|Edit|Delete|Approve|FullControl), Code
RolePermission        RoleId, PermissionId, Level
UserRole              UserId, RoleId
ReportingLine         UserId, ManagerId, Type(Reporting|Approval)
```

### 6.2 Numbering, Audit, Notifications, Settings
```
NumberSequence        Id, Key (e.g. "PROJECT","PO"), Prefix, Pad(int), NextValue(bigint),
                      Scope(Global|Yearly|Project), Year?, ProjectId?, Format, IsActive
                      -- UNIQUE(Key, Year, ProjectId)
AuditLog              Id, UserId, Module, Action, EntityType, EntityId, WhenUtc,
                      BeforeJson, AfterJson, IpAddress           -- append-only
ActivityLog           Id, UserId, EntityType, EntityId, Message, WhenUtc
Notification          Id, UserId, Title, Body, Link, IsRead, CreatedAtUtc, Type
AppSetting            Id, Key, Value, Category                  -- incl. SMTP, company profile
CompanyProfile        Id, Name, Logo, Address, TaxNumber, DefaultRetentionPct, DefaultVatPct
```

### 6.3 Client → Project chain
```
Client                Id, ClientCode(auto: CLT-####), Name, CompanyName, ContactPerson,
                      Email, Mobile, Address, TaxNumber, Status
ClientContact         Id, ClientId, Name, Role, Email, Mobile
Inquiry               Id, InquiryNo(auto: INQ-YYYY-####), ClientId, ProjectName, Location,
                      InquiryDate, AssignedPmId?, AssignedSiteEngineerId?,
                      Status(New|SiteVisit|BoqPrep|QuotationPrep|Submitted|Won|Lost)
SiteSurvey            Id, SurveyNo(auto: SRV-####), InquiryId, SurveyDate, Measurements(json),
                      Notes  + SurveyAttachment(Id, SurveyId, DocumentId)
Boq                   Id, BoqNo(auto: BOQ-YYYY-####), InquiryId, ClientId, Revision, Status(workflow)
BoqLine               Id, BoqId, ItemNo, Description, Unit, Quantity, Rate?, Amount?,
                      CostCodeId? → CostCode, CostType?
BoqRevision           Id, BoqId, Revision, SnapshotJson, Reason, CreatedAtUtc
Estimation            Id, EstimationNo(auto: EST-####), BoqId, Status   -- INTERNAL, hidden from client
EstimationLine        Id, EstimationId, BoqLineId?, CostType, Description, Qty, UnitCost, Total
Quotation             Id, QuotationNo(auto: QTN-YYYY-####), BoqId, ClientId, Revision,
                      VatPct, DiscountType(Fixed|Percent), DiscountValue, SubTotal, Vat,
                      GrandTotal, Terms, Status(Draft|Submitted|UnderReview|Approved|Rejected)
QuotationLine         Id, QuotationId, BoqLineId?, Description, Qty, Unit, Rate, Amount,
                      DiscountType, DiscountValue
QuotationRevision     Id, QuotationId, Revision, SnapshotJson, Reason
```

### 6.4 Project, WBS, Budget, Cost spine
```
Project               Id, ProjectNo(auto: PRJ-#####), ClientId, SourceQuotationId (unique),
                      Name, Location, ContractValue, RevisedContractValue(computed),
                      RetentionPct, AdvancePct, StartDate, EndDate, ScopeOfWork,
                      Status(Planning|Approved|InProgress|OnHold|Completed|Closed|Cancelled),
                      ProjectManagerId?, PhysicalProgressPct, FinancialProgressPct
ProjectMember         Id, ProjectId, UserId, RoleOnProject(PM|SiteEngineer|QS|Procurement|
                      Accountant|FinanceController|Viewer)
CostCode              Id, ProjectId?, Code, Name, ParentCostCodeId?, IsTemplate, IsActive
                      -- templates (ProjectId NULL) seed new projects; project copies are scoped
Milestone             Id, ProjectId, Name, PlannedDate, ActualDate?, Weightage, Status
ProjectTask           Id, ProjectId, CostCodeId?, Name, PlannedStart, PlannedEnd, ActualStart?,
                      ActualEnd?, PercentComplete, Predecessors(json), AssignedToId?
Baseline              Id, ProjectId, Version, SnapshotJson, LockedAtUtc
Budget                Id, BudgetNo(auto: BUD-#####), ProjectId (1 active), Revision,
                      BaselineLockedAtUtc?, Status
BudgetLine            Id, BudgetId, CostCodeId → CostCode, CostType, Description,
                      BudgetedAmount, RevisedAmount(computed = Budgeted + Σ approved CO lines)
ChangeOrder           Id, ChangeOrderNo(auto: CO-YYYY-####), ProjectId, Title,
                      Type(Client|Internal), ContractValueDelta, BudgetDelta, Reason,
                      Status(workflow), ApprovedDate?
ChangeOrderLine       Id, ChangeOrderId, CostCodeId, CostType, Description, Amount
CostEntry             Id, ProjectId, CostCodeId, CostType, EntryDate, Amount,
                      Source(Expense|MaterialConsumption|Custody|VendorInvoice|Equipment),
                      SourceId, VendorId?, PurchaseOrderId?, Description
                      -- the single actuals ledger; see Decision D2 (table vs view)
ProgressUpdate        Id, ProgressNo(auto: PRG-####), ProjectId, AsOfDate,
                      PhysicalPct, FinancialPct, Notes
ProgressLine          Id, ProgressUpdateId, CostCodeId?, BoqLineId?, PercentComplete
```

### 6.5 Procurement & Vendor
```
Vendor                Id, VendorCode(auto: VND-####), Name, ContactPerson, Email, Mobile,
                      Address, TaxNumber, Category, Rating, Status
VendorEvaluation      Id, VendorId, ProjectId?, Score, OnTimePct, QualityScore, Notes
MaterialRequest       Id, MrNo(auto: MR-YYYY-####), ProjectId, RequestedById,
                      RequiredDate, Status(workflow)
MaterialRequestLine   Id, MaterialRequestId, MaterialId?, Description, Qty, Unit, CostCodeId?
Rfq                   Id, RfqNo(auto: RFQ-YYYY-####), ProjectId, MaterialRequestId?, DueDate, Status
RfqVendor             Id, RfqId, VendorId, Sent, Responded
VendorQuotation       Id, VendorQuoteNo(auto: VQ-####), RfqId, VendorId, ValidUntil, Total, Status
VendorQuotationLine   Id, VendorQuotationId, Description, Qty, Unit, UnitPrice, Amount
PurchaseOrder         Id, PoNo(auto: PO-YYYY-####), ProjectId, VendorId, VendorQuotationId?,
                      CommitmentType(PO|Subcontract), SubTotal, Vat, Total, Status(workflow)
PoLine                Id, PurchaseOrderId, MaterialId?, Description, Qty, Unit, UnitPrice,
                      Amount, CostCodeId → CostCode, CostType   -- approved = Committed
GoodsReceipt          Id, GrnNo(auto: GRN-YYYY-####), PurchaseOrderId, ProjectId, ReceivedDate,
                      WarehouseId?, Status
GrnLine               Id, GoodsReceiptId, PoLineId, QtyReceived, QtyAccepted, QtyRejected
VendorInvoice         Id, VendorInvNo(auto: VINV-YYYY-####), PurchaseOrderId, VendorId, ProjectId,
                      InvoiceDate, Amount, Vat, Total, Status(workflow)  -- posts CostEntry on approve
VendorPayment         Id, PaymentNo(auto: VPAY-####), VendorInvoiceId, Amount, Method, PaidDate,
                      Status(workflow, dual-approval eligible)
```

### 6.6 Inventory & Warehouse
```
Warehouse             Id, Code, Name, Location, IsSite, ProjectId?
Material              Id, MaterialCode(auto: MAT-####), Name, Unit, Category, MinStockLevel,
                      StandardCost
StockTxn              Id, MaterialId, WarehouseId, Type(In|Out|Adjust|TransferIn|TransferOut),
                      Qty, UnitCost, RefType, RefId, TxnDate
StockTransfer         Id, TransferNo(auto: TRN-####), FromWarehouseId, ToWarehouseId, Status
MaterialConsumption   Id, ProjectId, MaterialId, WarehouseId, Qty, UnitCost, CostCodeId,
                      CostType=Material, ConsumedDate   -- posts CostEntry
```

### 6.7 Custody & Expenses
```
CustodyAccount        Id, CustodyNo(auto: CUS-####), ProjectId, HolderUserId,
                      AmountIssued, AmountUtilized(computed), AvailableBalance(computed), Status
CustodyTransaction    Id, CustodyAccountId, ProjectId, CostCodeId, CostType, Amount,
                      TxnDate, Description, BudgetExceeded(bool), Status(workflow)  -- posts CostEntry
CustodyReplenishment  Id, CustodyAccountId, Amount, Status(workflow), RequestedDate
Expense               Id, ExpenseNo(auto: EXP-YYYY-####), ProjectId, CategoryId, CostCodeId,
                      CostType, Amount, ExpenseDate, PaidById, Status(workflow) -- posts CostEntry
ExpenseCategory       Id, Name (Site|Transport|Fuel|Accommodation|PettyCash|Misc)
```

### 6.8 Client Billing & Collections
```
Invoice               Id, InvoiceNo(auto: INV-YYYY-####), ProjectId, ClientId,
                      BillingType(Advance|Progress|Final), InvoiceDate, RetentionPct,
                      RetentionAmount(computed), PreviouslyBilled, ThisPeriodBilled,
                      SubTotal, Vat, GrandTotal, NetPayable(computed), Status(workflow)
InvoiceLine           Id, InvoiceId, CostCodeId?, Description, ScheduledValue, PercentComplete,
                      PreviousPct, AmountThisPeriod(computed)         -- Schedule of Values
Payment               Id, PaymentNo(auto: PAY-YYYY-####), InvoiceId, ProjectId, ClientId,
                      Amount, Method, ReceivedDate, Reference
RetentionRelease      Id, ProjectId, InvoiceId?, Amount, ReleasedDate, Status(workflow)
AdvancePayment        Id, ProjectId, ClientId, Amount, RecoveryPct, RecoveredToDate
```

### 6.9 Heavy Machinery & Equipment
```
EquipmentCategory     Id, Name (Excavator|Crane|Forklift|DumpTruck|Generator|Vehicle|…)
Equipment             Id, EquipmentCode(auto: EQP-####), Name, CategoryId, AssetNo, SerialNo,
                      RegistrationNo, Brand, Model, Year, PurchaseDate, PurchaseCost,
                      CurrentValue, OwnershipType(Owned|Rented|Leased), SupplierVendorId?,
                      Status(Available|Assigned|UnderMaintenance|OutOfService|Sold|Retired)
EquipmentAllocation   Id, EquipmentId, ProjectId, OperatorUserId?, AllocationDate,
                      ExpectedReturnDate?, ActualReturnDate?, RentalRate?  -- no overlap unless allowed
EquipmentUtilization  Id, EquipmentId, ProjectId?, LogDate, WorkingHours, IdleHours,
                      DowntimeHours, BreakdownHours, OperatorUserId?
FuelLog               Id, FuelNo(auto: FUEL-####), EquipmentId, ProjectId?, Date, Quantity,
                      UnitCost, TotalCost, SupplierVendorId?   -- posts CostEntry (Equipment)
MaintenanceOrder      Id, MaintNo(auto: MNT-####), EquipmentId, Type(Preventive|Corrective|
                      Emergency), ServiceDate, ServiceProvider, Cost, NextServiceDate, Status
EquipmentCost         Id, EquipmentId, ProjectId, CostKind(Fuel|Maintenance|Operator|Rental|
                      Insurance), Amount, PeriodFrom, PeriodTo  -- aggregates → CostEntry
EquipmentRequest      Id, ReqNo(auto: EQR-####), ProjectId, RequestedById, EquipmentId?,
                      CategoryId?, FromDate, ToDate, Status(workflow: SiteEng→PM→EquipMgr)
```

### 6.10 Field operations, risk, documents
```
DailyLog              Id, LogNo(auto: DL-YYYY-####), ProjectId, LogDate, Weather, Notes
DailyLogLabour        Id, DailyLogId, Trade, HeadCount, Hours
DailyLogEquipment     Id, DailyLogId, EquipmentId, Hours
Rfi                   Id, RfiNo(auto: RFI-YYYY-####), ProjectId, Subject, Question,
                      AssignedToId, DueDate, Status(Open|Answered|Closed), Answer, AnsweredById
Submittal             Id, SubmittalNo(auto: SUB-####), ProjectId, Title, Status, DueDate
PunchItem             Id, ProjectId, Description, Location, AssignedToId?, Status(Open|Done), Photo
Risk                  Id, RiskNo(auto: RSK-####), ProjectId, Description, Likelihood, Impact,
                      Severity(computed), MitigationPlan, OwnerId, Status
Document              Id, DocNo(auto: DOC-####), ProjectId?, EntityType, EntityId, Category,
                      FileName, FilePath, ContentType, SizeBytes, UploadedById
```

### 6.11 Approval engine
```
ApprovalMatrixRule    Id, Module/DocType, MinAmount, MaxAmount, ProjectScope?, RequiredSteps(1|2),
                      Step1RoleId/UserSelector, Step2RoleId?, EscalationHours?, IsActive
ApprovalRequest       Id, EntityType, EntityId, ProjectId?, SubmittedById, Amount,
                      CurrentStep, Status(Pending|Approved|Rejected|Returned|Cancelled), CreatedAtUtc
ApprovalStep          Id, ApprovalRequestId, StepNo, ApproverRoleId?, ApproverUserId?,
                      Status, DueAtUtc, EscalatedToId?
ApprovalDecision      Id, ApprovalStepId, DeciderId, Action(Approve|Reject|Return|Delegate|Forward),
                      Comments, DecidedAtUtc, DelegatedToId?
Delegation            Id, FromUserId, ToUserId, FromDate, ToDate, Module?, IsActive
```

---

## 7. Global Numbering & Reference System

**Requirement:** every document number is system-generated, unique, sequential, non-editable, with configurable prefixes and optional year/project scoping. Manual entry is blocked.

**Design — `NumberSequence` + `INumberGenerator` service:**
- One row per `(Key, Scope, Year?, ProjectId?)`. `Format` e.g. `"{prefix}-{year}-{seq:0000}"`.
- Generation is **concurrency-safe** using a single atomic UPDATE that increments and returns the new value:
  ```sql
  UPDATE NumberSequence WITH (ROWLOCK, UPDLOCK)
     SET NextValue = NextValue + 1
   OUTPUT inserted.NextValue
   WHERE [Key]=@key AND ISNULL(Year,0)=@year AND ISNULL(ProjectId,0)=@proj;
  ```
  (Alternative: native SQL `SEQUENCE` objects per key — Decision **D3**. The table approach wins because it supports year/project scoping and runtime-configurable prefixes/format from the Settings screen.)
- The number is assigned **inside the same transaction** that inserts the document, so a rolled-back insert never burns a number gap that matters, and duplicates are impossible (backed by a UNIQUE index on the generated value per key).
- Formats are **admin-configurable** (prefix, padding, yearly reset) — no redeploy to change `PO` → `PUR`.

Example outputs: `CLT-0007`, `INQ-2026-0001`, `PRJ-00045`, `PO-2026-0012`, `INV-2026-0089`.

---

## 8. Project Lifecycle & Status Model

```mermaid
stateDiagram-v2
    [*] --> Inquiry
    Inquiry --> SiteSurvey : assign inspector
    SiteSurvey --> BOQ : measured
    BOQ --> Estimation : internal cost
    BOQ --> Quotation : priced (+markup, VAT, discount)
    Quotation --> Approval : submit
    Approval --> Quotation : return/reject
    Approval --> ProjectCreated : approved (client wins)
    ProjectCreated --> Planning : budget from BOQ + team assigned
    Planning --> InProgress : start
    InProgress --> InProgress : progress %, costs, POs, custody, COs, RFIs, billing
    InProgress --> OnHold
    OnHold --> InProgress
    InProgress --> Completion : 100% + punch list clear
    Completion --> FinalBilling : final invoice + retention release
    FinalBilling --> Closed : paid in full
    Closed --> [*]
```

On **Quotation approval**, the system **auto-creates the Project** and inherits Client, BOQ (→ generates Budget), Approved Contract Value, Scope, and Documents — satisfying *"projects can only be created from an approved quotation."*

---

## 9. Artifact 4 — RBAC Matrix

Permissions are **dynamic and DB-driven** (`module × action`), never hardcoded. Levels: `NoAccess · Read · Create · Edit · Delete · Approve · FullControl`. The seven seeded roles below are a starting set; admins can create more and reassign permissions at runtime.

| Module group | Super Admin | Admin / Operations | Finance Mgr | Accountant | Project Mgr | Site Engineer | Viewer |
|---|---|---|---|---|---|---|---|
| Master data (Client/Vendor/Material/Equipment) | Full | Create+Edit | Read | Read | Read | Read | Read |
| Inquiry / Survey / BOQ / Quotation | Full | Full | Read | Read | **Create+Submit** | Create Inquiry/Survey | Read |
| Estimation (internal) | Full | Edit | Read | Read | Edit | NoAccess | NoAccess |
| Project / WBS / Team / Progress | Full | Full | Read | Read | **CRUD (own)** | Update progress (own) | Read (own) |
| Budget / Cost Codes / Change Orders | Full | Edit | **Approve** | Read | Create+Submit | Read | Read |
| Procurement (MR/RFQ/PO/GRN) | Full | Edit | Read | Read | Create+Submit | Create MR | Read |
| Vendor Invoice / Vendor Payment | Full | Edit | **Approve** | Create+Submit | Read | NoAccess | NoAccess |
| Inventory / Warehouse | Full | Edit | Read | Read | Read | Stock-out (site) | Read |
| Custody / Expenses | Full | Edit | **Approve** | Create+Submit | Create+Submit | Create (field) | Read |
| Client Billing / Payments / Retention | Full | Edit | **Approve** | Create+Submit | Read | NoAccess | NoAccess |
| Equipment / Fuel / Maintenance | Full | Edit | Read | Read | Request | Request + log hours | Read |
| RFI / Daily Log / Risk / Punch | Full | Full | Read | Read | CRUD (own) | Create (own) | Read |
| Dashboards & Reports | All | All | Finance + Project | Finance | Project (own) | Project (own) | Assigned only |
| System (Users/Roles/Matrix/Settings/Audit) | **Full** | partial (no role-edit) | NoAccess | NoAccess | NoAccess | NoAccess | NoAccess |

**Visibility rule (cross-cutting):** every role except Super Admin/Admin is **filtered to assigned projects** — enforced in the data layer (a global project filter), not just the UI.

---

## 10. Artifact 5 — Approval Matrix & Workflow Engine

### 10.1 Amount-banded matrix (seed example, fully configurable)
| Document type | Band (KD) | Step 1 | Step 2 (dual) |
|---|---|---|---|
| Quotation | 0–5,000 | Project Manager | — |
| | 5,001–20,000 | Senior PM | — |
| | 20,001–100,000 | Director | — |
| | 100,001+ | Director | CEO |
| Purchase Order / Subcontract | 0–5,000 | PM | — |
| | 5,001–50,000 | PM | Finance Mgr |
| | 50,001+ | Director | Finance Mgr |
| Vendor Payment | any | Finance Mgr | Director (dual) |
| Expense / Custody txn | 0–500 | PM | — |
| | 501+ | PM | Finance Mgr |
| Custody over-budget spend | any | Holder's Reporting Manager | — |
| Change Order | by ContractValueDelta | (same bands as Quotation) | |
| Client Invoice | any | PM | Finance Mgr |
| BOQ | by BOQ total | PM | Director (large) |
| Equipment Request | any | PM | Equipment Manager |

Bands key off **the document's own amount within its project** (a small PO on a big project does not escalate to CEO).

### 10.2 The engine

```mermaid
flowchart TD
    SUB["Submit document"] --> ROUTE{Matrix lookup<br/>DocType + Amount + Project}
    ROUTE --> S1[Step 1 approver]
    S1 --> SOD{Approver ≠ submitter?<br/>(SoD)}
    SOD -->|no| BLOCK[Blocked / reroute up hierarchy]
    SOD -->|yes| DEC{Decision}
    DEC -->|Approve| NEXT{More steps?}
    NEXT -->|yes| S2[Step 2 approver]
    NEXT -->|no| POST[Status=Approved → posts to ledger / creates project / etc.]
    DEC -->|Reject| REJ[Rejected + reason]
    DEC -->|Return| REV[Returned for correction → resubmit]
    DEC -->|Delegate/Forward| DLG[Reassign approver]
    S1 -. no action by DueAt .-> ESC[Escalate to next level]
    POST --> AUD[(Immutable Audit Log)]
    REJ --> AUD
    REV --> AUD
    POST --> NOTE[Notify submitter + next approver]
```

**Guarantees (spec-critical security rules):**
- **Users never approve their own requests**, and **never appear in their own approver dropdown** — enforced engine-side (SoD), not just hidden in UI.
- Routing uses the **Reporting Manager / Approval Manager hierarchy** + the amount matrix; if the computed approver is the submitter, it auto-routes upward.
- Actions supported: **Approve · Reject · Return · Delegate · Forward · Escalate**.
- **Dual approval** for sensitive docs (vendor payment, large POs).
- **Delegation** windows (vacation cover) with date ranges.
- **Escalation** when an approver is idle past `DueAt`.
- One **polymorphic engine** (`EntityType`,`EntityId`) serves every module — zero hardcoded approvals.
- Every decision is **audited immutably**; an **Approval Center** lists each user's pending items.

---

## 11. Cross-Cutting Concerns

- **Audit trail:** interceptor on `SaveChanges` writes before/after JSON to `AuditLog` for every create/update/delete; approval decisions logged separately; both append-only.
- **Project-scoped visibility:** an EF global query filter + an `IProjectAccessService` restrict all transactional queries to the user's `ProjectMember` set unless `IsSuperAdmin`/Admin. Project dropdowns call a single `GET /api/projects/mine`.
- **Concurrency:** `RowVersion` on aggregate roots → `DbUpdateConcurrencyException` surfaced as a friendly "record changed, reload" message.
- **Soft delete:** `IsDeleted` global filter; restore + hard-delete (with reason) are Super-Admin only and audited.
- **Validation:** FluentValidation per command; DB constraints as the backstop (FKs, unique indexes, check constraints e.g. `Amount >= 0`).
- **Security:** JWT with short-lived access + rotating refresh; password hashing (Identity); per-endpoint policy authorization mapped to RBAC permissions; anti-forgery on cookie flows; rate-limiting on auth; secrets in env vars / user-secrets, never in source.
- **Numbering concurrency:** as §7.
- **No orphan records:** non-nullable `ProjectId` FKs + no cascade-to-null on Project.

---

## 12. Artifact 6 — Navigation Structure

```
Dashboard         Executive · My Projects · Approvals (Center) · Notifications
Sales             Clients · Inquiries · Site Surveys · BOQ · Estimation · Quotations
Projects          Projects ─┐  (Project Hub tabs: Overview/Financials · Team ·
                  Tasks      │   WBS & Schedule · Budget & Cost · Change Orders ·
                  Milestones │   Progress · Billing · Custody · RFI · Daily Log ·
                  Progress  ─┘   Risk · Documents · Equipment · Punch List)
Procurement       Material Requests · RFQs · Vendor Quotations · Purchase Orders ·
                  Goods Receipts · Vendor Invoices · Vendor Payments · Vendors
Inventory         Materials · Warehouses · Stock · Transfers · Consumption
Finance           Budgets · Client Invoices · Payments/Collections · Expenses ·
                  Custody · Retention · Advances
Equipment         Equipment Master · Allocations · Utilization · Fuel ·
                  Maintenance · Equipment Requests · Equipment Dashboard
Reports           Cost Report · Budget vs Actual · Profitability · S-Curve ·
                  Procurement · Equipment · Client Statement · Exports
System            Users · Roles & Permissions · Approval Matrix · Numbering ·
                  Departments/Designations · Settings · Audit Log · Company Profile
```

The **Project Hub** is the heart: pick a project once, and every tab is that project's data — enter-once made visible. Advanced tools (RFI, Change Orders, Risk) live inside the hub, not the top nav, to keep it simple for non-technical staff.

---

## 13. Artifact 7 — API Design

**Conventions**
- Base: `/api/v1/`. JSON. JWT bearer. Kebab/lower resource names, plural.
- Standard resource verbs: `GET /resource` (paged/filtered), `GET /resource/{id}`, `POST /resource`, `PUT /resource/{id}`, `DELETE /resource/{id}` (soft).
- Workflow actions as sub-resources: `POST /resource/{id}/submit`, `/approve`, `/reject`, `/return`, `/delegate`.
- Project scoping: list endpoints honor the caller's project access automatically; `?projectId=` filters further. `GET /projects/mine` powers all project dropdowns.
- Paging/filter/sort: `?page=&pageSize=&sort=&q=&status=&from=&to=`. Envelope: `{ data, page, pageSize, total }`.
- Errors: RFC-7807 `ProblemDetails` with a `code` and field errors.
- Idempotency: numbering + create wrapped in one transaction; `POST` returns the generated number.

**Endpoint catalog (representative)**
```
Auth         POST /auth/login · /auth/refresh · /auth/logout · GET /auth/me
Security     /users · /roles · /permissions · /roles/{id}/permissions · /departments · /designations
Numbering    /number-sequences (CRUD, admin)
Clients      /clients · /clients/{id}/dashboard · /client-contacts
Sales        /inquiries · /site-surveys · /boqs · /boqs/{id}/lines · /boqs/{id}/revise
             /estimations · /quotations · /quotations/{id}/submit|approve|reject
Projects     /projects · /projects/mine · /projects/{id}/dashboard · /projects/{id}/members
             /projects/{id}/cost-ledger · /projects/{id}/financials
WBS/Sched    /cost-codes · /milestones · /project-tasks · /baselines
Budget       /budgets · /budgets/generate-from-boq · /budgets/{id}/lock · /budget-lines
Change       /change-orders · /change-orders/{id}/submit|approve
Procurement  /material-requests · /rfqs · /rfqs/{id}/vendors · /vendor-quotations
             /purchase-orders · /purchase-orders/{id}/approve · /goods-receipts
             /vendor-invoices · /vendor-payments · /vendors
Inventory    /materials · /warehouses · /stock-txns · /stock-transfers · /consumption
Custody      /custody-accounts · /custody-transactions · /custody/{id}/replenish
Expenses     /expenses · /expense-categories
Billing      /invoices · /invoices/{id}/lines · /payments · /retention-releases · /advances
Equipment    /equipment · /equipment-categories · /allocations · /utilization · /fuel-logs
             /maintenance-orders · /equipment-requests · /equipment/dashboard
Field        /rfis · /daily-logs · /risks · /punch-items · /submittals
Documents    /documents (multipart upload, polymorphic link)
Approvals    /approvals/pending · /approvals/{id}/decide · /approval-matrix (admin) · /delegations
Reports      /reports/{name} (pdf|csv|xlsx) · Dashboards: /dashboards/{executive|finance|procurement|equipment}
Audit        /audit-logs (read-only, admin)
```

---

## 14. Artifact 8 — Solution / Folder Structure

Clean architecture, 5 projects (mirrors the existing stack's layering, with brand-new namespaces):

```
GRC.sln
 ├─ src/
 │   ├─ GRC.Domain/                 (no dependencies)
 │   │   ├─ Common/                 BaseEntity, AuditableEntity, enums (CostType, DocumentStatus…)
 │   │   ├─ Entities/               Client, Project, Boq, Budget, CostEntry, Equipment, …
 │   │   ├─ Events/                 QuotationApprovedEvent, PoApprovedEvent, …
 │   │   └─ Interfaces/             IAggregateRoot, repository contracts
 │   ├─ GRC.Application/            (depends on Domain)
 │   │   ├─ Common/                 Result<T>, PagedList, Mapping profiles, behaviors
 │   │   ├─ Abstractions/           INumberGenerator, IApprovalEngine, IProjectAccess, ICurrentUser
 │   │   ├─ Features/<Module>/      Commands, Queries, Handlers, DTOs, Validators
 │   │   └─ Services/               domain services (BudgetFromBoq, CostLedgerRollup, Financials)
 │   ├─ GRC.Infrastructure/         (depends on Application)
 │   │   ├─ Persistence/            AppDbContext, EntityConfigurations, Migrations, Interceptors(Audit)
 │   │   ├─ Identity/               JWT, password, user store
 │   │   ├─ Numbering/              NumberGenerator (UPDLOCK)
 │   │   ├─ Approvals/              ApprovalEngine, matrix resolver, escalation hosted service
 │   │   ├─ Files/ Email/ Pdf/      storage, SMTP, document generation
 │   │   └─ Reporting/              query read-models
 │   ├─ GRC.Web/                    (host; depends on Infrastructure)
 │   │   ├─ Controllers/Api/        thin controllers per module
 │   │   ├─ Middleware/             exception → ProblemDetails, request logging
 │   │   ├─ Program.cs              DI, auth, Serilog, Swagger
 │   │   └─ wwwroot/                config-driven SPA (index.html, app.js, modules config, css, assets)
 │   └─ GRC.Tests/                  unit (handlers/services) + integration (API, EF in-memory/SQL)
 ├─ docs/                           this blueprint + ERD exports + API (Swagger) + runbooks
 └─ build/                          publish/deploy scripts (IIS/Kestrel), DB backup scripts
```

---

## 15. Artifact 9 — Development Roadmap (phased)

Each phase = a backed-up, migrated, built, deployed, **tested** increment. Phases are ordered so the system is usable as early as possible and each builds on a stable spine.

| Ph | Milestone | Delivers |
|---|---|---|
| **0** | **Scaffold** | Solution + 5 projects, DbContext, Identity+JWT, Serilog, base entity/audit/soft-delete/concurrency, ProblemDetails, Swagger, SPA shell + login, CI build. **Empty `GRC_ERP` DB.** |
| **1** | **Security & platform** | Departments/Designations, Users, dynamic Roles/Permissions (RBAC), Reporting/Approval hierarchy, **Numbering service**, Audit/Activity log, Notifications, Settings/Company profile, seed Super Admin + 7 roles. |
| **2** | **Workflow engine** | Approval matrix (config screen), polymorphic ApprovalRequest/Step/Decision, SoD, dual approval, delegation, escalation, Approval Center. (Wired into every later module.) |
| **3** | **Client → Quotation** | Clients (+dashboard), Inquiries, Site Surveys, BOQ (+revisions+approval), Estimation (internal), Quotations (+VAT/discount/revisions/approval). |
| **4** | **Project & financial spine** | Auto-create Project from approved Quotation; Project Hub; Team; **Cost Codes/WBS**; **Budget generate-from-BOQ** + baseline; **Cost Ledger** (CostEntry) + Budget-vs-Committed-vs-Actual-vs-EAC; Milestones/Tasks; Progress. |
| **5** | **Procurement & inventory** | Material Requests, RFQ, Vendor Quotations + comparison, Purchase Orders (→Committed), GRN, Vendor Invoices (→Actual), Vendor Payments (dual), Vendors; Materials/Warehouses/Stock/Consumption. |
| **6** | **Custody, expenses, billing** | Custody accounts + transactions (budget guard + over-budget approval) + replenishment; Expenses; Client Invoices (Advance/Progress/Final + SOV + Retention); Payments/Collections; Retention release; Advances; Change Orders. |
| **7** | **Heavy machinery & equipment** | Equipment master, Allocation (no double-book), Utilization, Fuel, Maintenance, Equipment cost → Cost Ledger, Equipment Requests (approval), Equipment dashboard. |
| **8** | **Field, controls & analytics** | Daily Logs, RFI, Risk, Punch List/closeout + retention release gate, Submittals(opt); Executive/Project/Client/Finance/Procurement/Equipment dashboards; Reports + PDF/CSV/Excel exports; project closure & profitability. |

Phases 3–4 give the first end-to-end usable slice (win work → run a project → see live cost control). 5–6 complete the money loop. 7–8 add fleet and analytics.

---

## 16. Reporting & Dashboards

- **Executive:** total/running/delayed projects, contract value, revenue, profitability, pending approvals, cash flow.
- **Project:** Budget vs Actual (by cost code), Committed/EAC, progress vs planned (S-curve), cost & schedule variance, billed/received/outstanding, retention held.
- **Client:** total projects, revenue, collections, outstanding, profitability (360° view).
- **Finance:** AR aging, payments due, custody balances, expense breakdown.
- **Procurement:** PO pipeline, vendor performance, RFQ status.
- **Equipment:** fleet status, utilization %, fuel & maintenance cost, per-project equipment profitability.
- All exportable (PDF/CSV/Excel); all respect project-scoped visibility.

---

## 17. Decisions I Need You to Approve

| # | Decision | My recommendation |
|---|---|---|
| **D0** | **Naming/identity** — solution `GRC.sln`, namespace `GRC.*`, DB `GRC_ERP`, dev port `:5050`. OK, or prefer different names? | Accept (clearly distinct from `GR.ERP`/`GR_ERP`). |
| **D1** | **Cost Code + Cost Type financial spine** as the backbone wired through BOQ/Budget/PO/Cost/Equipment. | **Yes** — it's the linchpin that makes budget-vs-actual real. |
| **D2** | **Cost Ledger** as a real `CostEntry` table written on each post, **or** a SQL VIEW union of the sources. | Real **table** (cleaner for a greenfield build + indexable for dashboards). |
| **D3** | **Numbering**: configurable `NumberSequence` table (UPDLOCK) vs native SQL `SEQUENCE` objects. | **NumberSequence table** (supports year/project scope + runtime-editable formats). |
| **D4** | **Billing depth in v1**: progress billing + Schedule of Values + retention now (Phase 6), or flat invoices first? | **Full** (SOV + progress + retention) — it's core to construction billing. |
| **D5** | **Real-estate hierarchy**: include Client→Property→Unit, or keep Project linked directly to Client only? | **Client-only** for v1 (the specs center on Client→Project); add Property/Unit later if needed. |
| **D6** | **Roles**: seed the 7 canonical roles in §9 (admins can add more at runtime). | **Yes.** |
| **D7** | **Currency/locale**: default **KD (Kuwaiti Dinar)**, 3 decimals, VAT configurable. | Confirm currency + default VAT %. |
| **D8** | **Phase ordering** in §15 (security → workflow → sales → project/spine → procurement → finance → equipment → analytics). | Accept, or re-prioritize (e.g. Equipment earlier)? |

> **On your approval** (with any edits to D0–D8), I'll begin **Phase 0 (scaffold)**: create the `GRC` solution, the five projects, the DbContext with the base entity/audit/concurrency/soft-delete plumbing, JWT auth, the SPA shell, and the empty `GRC_ERP` database — then proceed phase by phase, each as a backed-up, tested increment, exactly as the spec demands (production-ready, no placeholders).
