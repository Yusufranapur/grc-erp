# DATABASE_RULES.md — G&R Construction ERP V2.1

> **Source of truth for the database schema and EF Core conventions.**
> Update this file whenever the **schema changes** (entity added/changed, FK, index, migration).
> Companion: [PROJECT_CONTEXT.md](PROJECT_CONTEXT.md) · [BUSINESS_LOGIC.md](BUSINESS_LOGIC.md) · [CHANGELOG.md](CHANGELOG.md)

## 1. Global EF Core conventions (`AppDbContext`)
- **Decimals: `(18,3)`** everywhere (KD uses 3 dp). Set via `ConfigureConventions`.
- **All FKs are `DeleteBehavior.Restrict`** (reflection-driven `RestrictAllCascades`) → **no orphan records, no cascade deletes**. Deleting a parent with children fails unless children are removed first (load + `RemoveRange` the children, e.g. Risk→RiskActions, then delete). **The same applies to *replacing* a child collection** (editing a document's line-items): call `_db.Set<XLine>().RemoveRange(parent.Lines)` **before** clearing/re-adding — a bare `parent.Lines.Clear()` makes EF try to null the required child FK and throw "association severed".
- **Soft delete:** entities deriving from `AuditableEntity` get `IsDeleted`/`DeleteReason`; a hard-delete is converted to a soft-delete by `AuditableEntityInterceptor`, and a **global query filter** hides soft-deleted rows. Entities deriving from `BaseEntity` (child/line tables, ApprovalStep/Decision) are **hard-deleted** — mind FK Restrict when clearing them.
- **Concurrency:** `AuditableEntity.RowVersion` (SQL `rowversion`).
- **UTC:** all `DateTime` stored/compared as UTC (converter).
- **Audit:** `AuditableEntityInterceptor` stamps `CreatedAt/By`, `UpdatedAt/By` in `SavingChanges` and writes `AuditLog` rows in `SavedChanges` (real keys). Approval decisions write their own `AuditLog` rows from `ApprovalEngine`.

## 2. Base entities
- `BaseEntity` { `Id` (bigint identity) }.
- `AuditableEntity : BaseEntity` { CreatedAtUtc, CreatedById?, UpdatedAtUtc?, UpdatedById?, IsDeleted, DeleteReason?, RowVersion? }.

## 3. The client-centric FK chain (no orphans)
```
Client → Inquiry → Boq → Quotation → Project
Project → { Budget, CostCode, ChangeOrder, CostEntry, Milestone, ProjectTask, ProgressUpdate,
            Custody, Expense, Invoice, Payment, PurchaseOrder, VendorInvoice, GoodsReceipt,
            MaterialRequest, EquipmentCost/Allocation/Fuel/Maintenance/Request, Rfi, DailyLog, Risk, PunchItem, ... }
```
Every transactional entity carries a `ProjectId` (some nullable where genuinely cross-project, e.g. EquipmentUtilization/FuelLog/MaintenanceOrder, Document). Client linkage is transitive through Project.

## 4. Numbering (concurrency-safe)
- `NumberSequence` { Key, Prefix, Pad, NextValue, Scope (Global/Yearly/Project), Year?, Format, IsActive }.
- `INumberGenerator.NextAsync(key, projectId?)` atomically increments via a single `UPDATE … WITH (ROWLOCK, UPDLOCK) … OUTPUT INSERTED.NextValue` (must `.ToListAsync()`, not `.FirstAsync()` — the OUTPUT update is non-composable). Sequences seeded idempotently in `DbSeeder`.

## 5. Notable schema specifics
- **Permissions** are seeded **idempotently** (any missing `Module.Action` is added on startup; super-admin gets all FullControl, viewer gets all Read). Adding a module = append to `DbSeeder.Modules[]`.
- **Filtered unique indexes:** `User.UserName` (`[IsDeleted]=0`) and `User.Email` (`[Email] IS NOT NULL AND [IsDeleted]=0`) — so soft-deleted users don't block reuse and many email-less users are allowed.
- **Polymorphic links** (plain indexed columns, never relationships): `Document(EntityType, EntityId)`, `ApprovalRequest(EntityType, EntityId)`, `CostEntry(Source, SourceId)`.
- **WBS self-reference:** `ProjectTask.ParentTaskId → ProjectTask` (`WithMany(Children)`, `OnDelete Restrict`). Carries `WbsCode`, `Weightage`.
- **Approval engine tables:** `ApprovalMatrixRule`, `ApprovalRequest` (Auditable), `ApprovalStep`/`ApprovalDecision` (BaseEntity), `Delegation`.
- **CostEntry** is the canonical Actual ledger; idempotent by `(Source, SourceId)`; carries `PoLineId` for commitment relief, `IsReversal` flag. `CostEntrySource` = Expense / MaterialConsumption / Custody / VendorInvoice / Equipment / **Fuel** / **Maintenance** / **Timesheet** (each distinct so the idempotency key `(Source, SourceId)` never collides across feeders).
- **StockTransfer** (`TRN-####`, From/ToWarehouseId, MaterialId, Quantity, nullable ProjectId, Status) — posting it writes a paired `StockTxn` TransferOut+TransferIn, idempotent by `(RefType="StockTransfer", RefId)`; on-hand is `Σ In/TransferIn/Adjust − Σ Out/TransferOut` per (material, warehouse). `Material.MinStockLevel` = reorder level for low-stock alerts. (All shipped in `InitialCreate` — no migration.)
- **Revision history:** `Boq.Revision`/`Quotation.Revision` (int on the live record) + `BoqRevision`/`QuotationRevision` tables (BoqId/QuotationId, Revision, `SnapshotJson`, Reason, CreatedAtUtc). `/revise` writes a JSON snapshot of the prior version, bumps `Revision`, returns the doc to Draft. In-place model (same record advances) → preserves the downstream FK chain; no migration (tables shipped in `InitialCreate`).
- **Budget ↔ BOQ cost-code mapping:** generating/re-syncing a budget from a BOQ resolves each BOQ line's cost code (`BoqLine.CostCodeId`, nullable) and **back-stamps it onto the BOQ line** so a later re-sync/regenerate reuses the same `CostCode` rather than creating a duplicate. When a BOQ line is unstamped, the resolver first reuses an existing **project** cost code matched by `Code` (= `ItemNo` zero-padded) or `Name` (= description) before inserting a new one. `Budget`/`BudgetLine` keep the canonical `BudgetedAmount`/`RevisedAmount`; the cost spine reads the active budget line's `RevisedAmount`. No migration (the `CostCodeId`/`CostType` columns on `BoqLine` shipped in `InitialCreate`).

## 6. Migrations
Code-first; applied on startup via `DbSeeder.MigrateAsync`. Key migrations (chronological): `InitialCreate` → `FilterUserUniqueIndexes` → `WbsHierarchy` → `EquipmentFuelMaintCostCode` (nullable `CostCodeId` FK on `FuelLog` + `MaintenanceOrder`, `Restrict`) → `EquipmentHourlyRate` (`Equipment.HourlyRate` decimal). **Add a migration for any entity/FK/index change**; never edit a shipped migration. Permission modules `Contracts` and `Resources` were appended to `DbSeeder.Modules[]` (idempotently seeded — no migration). The RFQ/VendorQuotation, Contract/ContractMilestone, CustodyReplenishment, Resource/Timesheet, TaskDependency/Baseline tables all shipped in `InitialCreate` — only the controllers were added.

> EF gotcha: `dotnet ef` targets the **dev DB via the configured connection string** — verify `ConnectionStrings:Default` / `EFCORE_CONNECTION` before `database update`.
