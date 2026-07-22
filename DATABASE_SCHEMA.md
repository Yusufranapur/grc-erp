# DATABASE_SCHEMA.md — G&R Construction ERP V2.1

> Database architecture, tables, relationships, constraints, indexes. Update whenever the schema changes.
> **Authoritative companion with full conventions + migration history:** [DATABASE_RULES.md](DATABASE_RULES.md).

_Last updated: 2026-06-29_

## Architecture
- **EF Core 9 code-first**, SQL Server 2025 on `.\SQLEXPRESS01`. Dev DB `GRC_ERP`, prod DB `GRC_ERP_Prod`. Migrations auto-apply on app startup (`DbSeeder.MigrateAsync`).
- ~97 tables, ~184 FKs, ~145 unique indexes covering all modules (the full ~85-entity domain).
- Clean architecture: entities in `GRC.Domain`, `AppDbContext` in `GRC.Infrastructure`.

## Conventions (see DATABASE_RULES.md for detail)
- **Decimals `(18,3)`** everywhere (KD, 3 dp).
- **All FKs `DeleteBehavior.Restrict`** — no cascade deletes/orphans; replacing a child collection requires `RemoveRange` before clearing.
- **Soft delete** on `AuditableEntity` (`IsDeleted` + global query filter); child/line tables are hard-deleted.
- **Concurrency** via `RowVersion`; **UTC** datetimes; **audit** stamped + `AuditLog` rows by interceptor.
- **Numbering** via `NumberSequence` + atomic `UPDLOCK` generator.

## Key relationships (client-centric chain, no orphans)
```
Client → Inquiry → Boq → Quotation → Project
Project → { Budget(+BudgetLine), CostCode, CostEntry, ChangeOrder, Invoice, Payment, Expense,
            Custody(+Transaction/Replenishment), PurchaseOrder, VendorInvoice, GoodsReceipt,
            MaterialRequest, Equipment*, Rfi, DailyLog, Risk, PunchItem, Milestone, ProjectTask, ... }
```
- **Cost spine:** `CostEntry` keyed by `(ProjectId, CostCodeId, CostType)`, idempotent by `(Source, SourceId)`.
- **Approval engine:** `ApprovalMatrixRule`, `ApprovalRequest`, `ApprovalStep`, `ApprovalDecision`, `Delegation`.
- **WBS:** `ProjectTask.ParentTaskId` self-reference (Restrict).
- **Master Item Library:** `Item` (`ItemCode` auto `ITM-####`, Name, Description, Category, Subcategory, Unit, DefaultRate?, IsActive). Nullable `ItemId` FK (Restrict) on **seven** line tables — `BoqLine`, `EstimationLine`, `QuotationLine`, `ChangeOrderLine`, `MaterialRequestLine`, `PoLine`, `VendorQuotationLine` — each keeps its **own snapshot** of Description/Unit/Rate (per-doc override). No duplicate per-module item fields; single source of truth.

## Localization impact — NONE
The Arabic/RTL feature is **UI-only**. There are **no Arabic columns, no duplicate fields, no schema change**. All business data (client/project/vendor names, descriptions, etc.) remains in its single existing field. Translations live in `wwwroot/i18n/<lang>.json` resource files. Adding a language never touches the database.

## Migration history
See [DATABASE_RULES.md §6](DATABASE_RULES.md). Latest: `InitialCreate → FilterUserUniqueIndexes → WbsHierarchy → EquipmentFuelMaintCostCode → EquipmentHourlyRate → ItemLibrary` (Items table + `ItemId` FK on BoqLine/EstimationLine/QuotationLine) `→ LineItemRefProcurement` (`ItemId` FK on ChangeOrderLine/MaterialRequestLine/PoLine/VendorQuotationLine) `→ ItemLibrary`'s sibling + `BrandingMaster` (`CompanyProfile` += Phone/Email/Website/BrandColor/StampImage/SignatureImage; images base64 `nvarchar(max)` — the branding master, read by the PDF engine) `→ BrandBackgroundLogo` (`CompanyProfile.BackgroundLogo` — optional faint background logo on documents; the status watermark was removed). Numbering seeding is now idempotent (top-up missing keys on existing DBs).
