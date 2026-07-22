# G&R Construction ERP V2.1 — System Gap Analysis & Scope Validation

**Environment:** DEV (`:5050/GRC_ERP`) · **Audit date:** 2026-06-30 · **Method:** Evidence-based static audit of source code (controllers, services, EF model, SPA JS), the live database schema and row counts, and the approved V2.1 architecture specification, cross-checked by an adversarial skeptic (claim re-verification) and a completeness critic (architecture-level blind spots). Every finding below is cited to file:line or `db_schema.txt` as the source recorded it; no claim is invented.

**Honest verdict.** This is a genuinely substantial, largely working ERP — not a CRUD shell. The Sales→Project funnel (approved Quotation auto-creates a Project with a DB-enforced 1:1 link), the 5-layer financial cost spine (Budget→Committed→Actual→EAC, centralized in `ProjectFinancials.cs`), the polymorphic approval engine with hard segregation-of-duties, and the centralized PDF/branding engine are real and exercised against live data. However, the system is **not production-ready for go-live** as it stands. Four blockers are confirmed: (1) the cost spine's headline promise — catching overruns at the PO/commitment stage — is unimplemented; (2) BOQ "approval" is a bare self-approvable status flip outside the engine; (3) the JWT signing key and super-admin password are hardcoded in committed source, enabling token forgery of any user; and (4) the revenue side (Client Invoice, Vendor Payment) and the entire time-driven layer (escalation, reminders, email) are missing or unrouted. Structurally, the spec's mandated Clean-Architecture/CQRS stack, background-worker layer, and automated test suite were never built. Treat Quotation/Client/Item/core-spine paths as ready; everything flagged Critical/High below must be addressed first.

---

## 1. Module Completion Matrix

| Module | Status | Completion % | Notes |
|---|---|---|---|
| Org / Designations | Partial | 60% | Master exists; `Designations` has no Code/Name unique index (PK only). |
| Users / Security (RBAC) | Partial | 70% | Dynamic module×action RBAC, per-endpoint `[HasPermission]`, matrix UI all solid; pulled down by auth-session lifecycle (no refresh rotation/logout/rate-limit) and hardcoded secrets. |
| Reporting & Approval-Manager structure | Partial | 60% | `ReportingManagerId`/`ApprovalManagerId` only drive routing when a matrix step has a null role (never, in seed). `ApprovalLimit` stored but **never enforced**. |
| Approval Engine | Partial | 70% | Polymorphic, amount-banded, SoD-hard, dual-step, delegation — all real for 7 routed doc types. Escalation non-functional; 5 spec doc-types bypass it; no auto-route-up. |
| Numbering | Partial | 80% | Atomic `UPDLOCK` sequence, unique index — concurrency-safe. But Yearly scope **never resets** (Year ignored in lookup); auto-create race unhandled. |
| Audit / Activity Log | Partial | 45% | AuditLog interceptor active (783 rows) but `BeforeJson`/`IpAddress` never populated; **ActivityLog is a dead empty table** (0 producers). |
| Notifications | Partial | 55% | In-app inbox + bell work end-to-end (20 rows). **No email/SMTP, no dispatch job; only approval engine emits — field-ops events notify no one.** |
| Settings / CompanyProfile | Complete | 100% | Full branding master (logo/stamp/signature/brand color/background/opacity), consumed at PDF render time, fully editable. |
| Client | Partial | 75% | Full gated CRUD, real 360° aggregation, delete-guarded. **ClientContact entity has no API/UI** (dead). |
| Inquiry | Partial | 80% | Full CRUD, auto-Won on quotation approval. Status is free-form with **no state-machine guard**; intermediate statuses cosmetic. |
| Site Survey | Partial | 60% | CRUD + inquiry link. **No attachments** (no upload UI/table); Measurements is plain textarea, not structured. |
| BOQ | Partial | 55% | Polished CRUD + revision control + item picker, **but approval is fake** (in-controller `Transition()`, no engine/SoD/matrix; self-approvable); CostCodeId-at-approval not enforced. |
| Estimation | Partial | 70% | CRUD + internal PDF. Dead-end branch (never feeds Quotation); no cost-code column or BOQ-pull in UI; no workflow. |
| Quotation | Complete | 90% | Full math (line/header discount + VAT), engine-routed submit/approve, revisions, auto-creates Project. Seed matrix collapses 4 spec bands into one catch-all. |
| Project / Team | Complete | 90% | Auto-create from quotation (DB-unique), membership scoping, closeout gate. Status transitions beyond Complete/Close are free-text. |
| WBS / Cost Codes | Partial | 65% | Real master + hierarchy field, but **templates never seed projects**; `ParentCostCodeId` stored but never used as hierarchy; no `(ProjectId,Code)` uniqueness. |
| Scheduling (Gantt/CPM/baselines/deps) | Missing | 25% | Server endpoints exist but have **zero SPA consumers**; no Gantt, no critical-path computation; WBS form omits dates/assignee. |
| Budget / BudgetLine | Complete | 85% | Generate/resync-from-BOQ, baseline lock, one-active-budget DB-enforced. Lock has no engine/SoD routing. |
| Cost Ledger (CostEntry) | Partial | 55% | Single ledger, auto-posted from all sources, idempotent **in app code only** (non-unique index → concurrent double-post risk); **reversal/void path vestigial** (no code sets `IsReversal`). |
| Change Orders | Complete | 90% | Full engine-routed workflow; applies contract + budget deltas correctly. CO can revise an unlocked baseline; `TimeImpactDays` unused. |
| Progress / EVM | Partial | 65% | S-curve + EVM rendered; but EV from single current `PhysicalProgressPct` (not a historical series); `ProgressLine` unimplemented; competing progress writers. |
| Vendor | Complete | 100% | Full gated CRUD, delete-guarded, auto-code. |
| Procurement — MR | Complete | 90% | Full CRUD + lines + PDF; approval is hardcoded status flip (acceptable per spec for MR). |
| Procurement — RFQ | Partial | 75% | Comparison + award→PO real and wired. **Vendor invitation unreachable from SPA** (form lacks multiselect); `Responded` never set. |
| Procurement — Vendor Quotation | Complete | 90% | Full CRUD + recalc; unit of comparison. |
| Procurement — PO | Complete | 90% | Engine-routed, real derived commitment with relief. **No budget-remaining gate** (see Critical). |
| Procurement — GRN | Partial | 75% | Writes stock-in + 3-way over-receipt guard, **but silently posts no stock when warehouse omitted**; auto-approved, no review. |
| Procurement — Vendor Invoice | Complete | 95% | Engine-routed, posts per-line Actual with commitment relief, idempotent. 3-way match uses PO ordered qty, not GRN received. |
| Procurement — Vendor Payment | Partial | 45% | **Single-step self-approvable `Move()`, no engine, no SoD — spec requires DUAL** (money-out blocker). |
| Vendor Contacts | Missing | 10% | Entity + table only, no API/UI. |
| Vendor Evaluation | Missing | 5% | Entity + table only, no API/UI. |
| Inventory (Material/Warehouse/StockTxn/Transfer/Consumption) | Complete | 90% | Masters, on-hand math, paired transfers, consumption→CostEntry with SoD/on-hand guards all real. Transfers carry UnitCost=0 (lose cost basis). |
| Custody | Partial | 80% | Computed balance, **real budget guard + over-budget engine routing**, CostEntry posting — strong. Replenishment auto-approves (no workflow); `ApprovalRequestId` dead field. |
| Expenses | Complete | 90% | Full engine-routed workflow (tiered PM/Finance), posts Actual. No entry-time budget warning. |
| Client Billing (Invoice/SOV) | Partial | 65% | SOV/retention/VAT/NetPayable math correct; **no engine/maker-checker**; cross-period continuity fully manual (`PreviouslyBilled` dead) → double-billing risk. |
| Collections (Payment) | Partial | 70% | Create-guarded (approved invoice, no overpay); **Update bypasses overpayment re-check**; auto-approved. |
| Retention Release | Partial | 45% | Free-form: no closeout gate, no held-amount cap, no workflow (0 rows). |
| Advance Payment | Partial | 55% | `RecoveryPct` decorative (recovery manual); single oldest advance only; auto-approved (0 rows). |
| Contracts + Milestones | Partial | 70% | Workflow + approved-lock + milestone editor, **but bypasses engine and has no SoD** (self-approvable). Milestones standalone (0 rows). |
| Equipment Master + Category | Complete | 92% | Full gated CRUD, auto-code, status lifecycle; categories not pre-seeded. |
| Equipment Allocation | Partial | 70% | Overlap guard works for trivial case only (edit-blind, false-positives); auto-approved. |
| Equipment Utilization | Complete | 85% | Captures hour buckets + utilization%; feeds hourly costing. |
| FuelLog / Maintenance → CostEntry | Complete | 88% | Both post idempotent Equipment CostEntry on approval **only if ProjectId+CostCodeId set** (silent drop otherwise); maintenance doesn't flip status. |
| EquipmentCost (canonical) | Complete | 90% | Full engine routing + SoD + hourly costing — the model of how it should be done. |
| EquipmentRequest | Partial | 45% | **Fake chain** — single status flip, no engine, no "Equipment Manager" role/tier; approval does nothing downstream (0 rows). |
| Daily Logs | Complete | 90% | CRUD + labour/equipment sub-tables persist + PDF. Equipment hours not fed to ledger. |
| RFI | Complete | 90% | Full lifecycle (answer/close) + PDF. No assignee notification. |
| Submittals | Missing | 10% | Entity + empty table only; no controller/route/UI. |
| Punch List | Partial | 65% | CRUD + mark-done. **No closeout/retention gate**; photo is free-text string. |
| Risk | Complete | 90% | Auto-computed severity, heat-ranked. **RiskActions has no SPA editor** (0 rows). |
| Resources / Timesheets | Complete | 88% | Timesheet approval posts Labour CostEntry with SoD + idempotency; controller-local maker-checker (not central engine). |
| Documents | Partial | 40% | Polymorphic metadata register only. **No binary upload, no storage, no download** (FilePath/SizeBytes hand-typed). |
| Dashboards / Analytics | Partial | 85% | 4 of 6 dashboards (Exec/Finance/Procurement/Equipment) real + gated; Project (hub) and Client (modal) mis-located/under-scoped; missing KPIs. |
| Reports / Exports | Missing | 30% | **No ReportsController, no `/reports` endpoint, no Reports menu**; Client Statement absent; only Executive has CSV; **no XLSX anywhere**. |
| Item Library | Complete | 90% | Catalog CRUD, auto-code, search picker, ItemId persisted across all 7 line tables. **Duplicate prevention unenforced** (no unique index). |
| Item Category/Subcategory master | Missing | 10% | Free-text only; no master table/screen. |
| PDF / Branding engine | Complete | 92% | Single centralized engine, 14 doc types, branding consumed at render, QR + anonymous verify, engine-driven approval stamp. |
| Arabic / RTL | Missing/Partial | 40% | Language switch + UI RTL work; **PDFs English/LTR-only (no Arabic font); dashboards untranslated; ar.json <50% coverage.** |
| **Cross-cutting: CQRS/MediatR/FluentValidation/AutoMapper** | Missing | 0% | Spec-mandated architecture **entirely absent**; logic in 48 fat controllers. |
| **Cross-cutting: Background/Hosted services** | Missing | 0% | **Zero `IHostedService`** — escalation, reminders, dispatch all structurally impossible. |
| **Cross-cutting: Automated tests (GRC.Tests)** | Missing | 0% | Empty shell — csproj only, **zero test files**. |

**Weighted overall completion: ≈ 62%.** (Strong: Sales funnel, core financial spine, approval engine for routed docs, PDF/branding, inventory. Weak: revenue/AR side, scheduling, reporting/exports, Arabic PDFs. Absent: CQRS architecture, background workers, tests, email.)

---

## 2. Missing Features Report

### Missing Modules
- **Submittals** — entity + empty table, no controller/route/UI.
- **Vendor Contacts**, **Vendor Evaluation** — entity + table only, no API/UI.
- **Client Contacts (ClientContact)** — entity + FK + collection, no API/UI (dead relationship producing recurring EF warning).
- **ActivityLog** — entity + DbSet + index, zero producers (dead table).
- **Item Category/Subcategory master** — free-text columns only, no master.
- **Reports module** — no ReportsController, no `/reports/{name}` endpoint, no Reports nav, no Client Statement.

### Missing Screens
- Gantt chart, critical-path view, dependency editor, baseline-capture (Scheduling REST has no front-end).
- RiskActions line editor; Estimation cost-code column + "from BOQ" action.
- RFQ vendor-invitation multiselect.
- WBS form fields for PlannedStart/End/AssignedTo.
- Export controls on Finance/Procurement/Equipment/Client dashboards.
- Revision compare/diff viewer (SnapshotJson stored but never rendered).

### Missing APIs
- `/auth/refresh` and `/auth/logout` (refresh rotation/revocation).
- `/api/projects/mine`.
- `/reports/{name}` (pdf/csv/xlsx).
- Document upload (`IFormFile`) and download (`return File`) endpoints.
- VendorContact/VendorEvaluation/Submittal controllers.
- Client Statement endpoint.

### Missing Workflows
- BOQ engine approval (currently bare status flip).
- Client Invoice engine routing (plain `Move()`; `DocTypes.Invoice` half-wired → would throw if routed).
- Vendor Payment dual approval (single-step, no SoD).
- EquipmentRequest multi-step chain (SiteEng→PM→EquipMgr); approved request creates no allocation.
- Contract approval via central engine (+ missing SoD).
- Approval escalation (no hosted service; `DueAtUtc` never read; `Escalate` not an action).
- Auto-route-up when computed approver = submitter.
- Custody replenishment / Payment / Advance / Retention submit-approve cycles (all auto-approve).

### Missing Business Logic
- **PO commitment-stage budget check** (the spine's headline promise).
- BOQ CostCodeId-required-at-approval enforcement.
- CostEntry reversal/void posting (advertised but vestigial).
- Yearly numbering reset (sequences never reset per year).
- Cross-period SOV continuity / cumulative %-complete cap.
- AdvancePayment RecoveryPct auto-calculation.
- RetentionRelease held-amount cap + closeout gate.
- Punch-list → retention closeout gating.
- ApprovalLimit enforcement.
- Cost-ledger inclusion of postings lacking a matching BudgetLine.
- DbUpdateConcurrencyException handling (RowVersion exists but never caught → unhandled 500).

### Missing Database Tables / Constraints
- **Zero CHECK constraints** across 136 tables (negative amounts/qty, out-of-range % all insertable).
- No unique index on `Items.ItemCode` or `CostCodes.Code` (both `nvarchar(max)`).
- No `(ProjectId, Code)` uniqueness on cost codes; no `(ProjectId, CostCodeId, CostType)` composite index on the reconciliation spine.
- `SurveyAttachment` table (specced) absent.
- Files/Email infrastructure directories absent.

### Missing Relationships
- CostEntry idempotency index is non-unique (no DB-level guarantee).
- Nullable `ProjectId` on valued tables: `StockTxns`, `StockTransfers`, `MaintenanceOrders`.
- ClientContact / VendorContact / VendorEvaluation relationships dead (no consumer).

### Priority Grouping

#### Critical (go-live blockers)
1. **PO/commitment-stage overrun check is unimplemented** — `PurchaseOrdersController` Create/Submit/Approve perform no budget-remaining comparison; only Custody has a gate. Contradicts spec §43 headline. *(Confirmed by skeptic.)*
2. **BOQ approval is a bare self-approvable status flip** — `BoqController.Transition()`, no engine/SoD/matrix; BOQ absent from `DocTypes.Routable`; source comment admits "engine arrives in Phase 7." *(Confirmed.)*
3. **JWT signing key + super-admin password hardcoded in committed `appsettings.json`** — anyone with repo access can forge a `superadmin:true` token; no env-override enforcement in non-Development. *(Confirmed — most serious finding.)*

#### High
4. **No background/hosted-service layer at all** (zero `IHostedService`) — single root cause of broken escalation, missing reminders, and no notification dispatch.
5. **Approval escalation entirely non-functional** — `DueAtUtc` never read, `Escalate` not an action, no timer.
6. **Vendor Payment**: single-step, self-approvable, no engine — money-out doc, spec requires DUAL.
7. **Client Invoice bypasses the engine**; `DocTypes.Invoice` half-wired (would throw if routed).
8. **Cross-period SOV continuity fully manual** (`PreviouslyBilled` dead) → double-billing risk.
9. **No email/SMTP** anywhere; notifications inbox-only.
10. **Document management is metadata-only** — no upload/storage/download.
11. **No Excel/XLSX export; no Reports module/`/reports` endpoint**; Client Statement absent.
12. **PDFs are English/LTR-only** — no Arabic font/RTL; Arabic data renders as tofu.
13. **Item duplicate prevention unenforced** + no unique index on ItemCode.
14. **Zero CHECK constraints** — schema cannot defend against bad financial values.
15. **CQRS/MediatR/FluentValidation/AutoMapper stack absent** (spec-mandated architecture not built).
16. **GRC.Tests empty** — 0% automated test coverage.
17. **Scheduling has no UI/CPM** — Gantt/critical-path/baselines unreachable.
18. **Vendor Contacts / Vendor Evaluation unbuilt**; RFQ vendor invitation unreachable.
19. **EquipmentRequest chain fake**; no Equipment Manager role/tier.
20. **Dashboards/exports**: only Executive exportable; Finance/Procurement/Equipment/Client have no export.

#### Medium
- Auto-route-up unimplemented; ApprovalRequest lacks RowVersion (double-finalize race).
- CostEntry idempotency app-only (non-unique index); reversal/void path vestigial.
- `Items.ItemCode`/`CostCodes.Code` unindexed `nvarchar(max)`; no `(ProjectId,Code)` uniqueness.
- Yearly numbering never resets.
- GRN skips stock when warehouse omitted; auto-approves.
- 3-way match validates PO ordered qty, not GRN received.
- Contract approval bypasses engine + no SoD.
- Finance dashboard missing custody balances + expense breakdown; Procurement missing RFQ status + vendor performance; Client dashboard lacks profitability and is mis-located.
- CostCode templates don't seed projects; child/line deletions are hard deletes with no audit.
- Nullable ProjectId on StockTxns/StockTransfers/MaintenanceOrders.
- DbUpdateConcurrencyException never caught.
- CORS wide-open (AllowAnyOrigin/Header/Method).
- Item Category/Subcategory uncontrolled free-text.
- AdvancePayment RecoveryPct / RetentionRelease cap / Punch-closeout gate unenforced.
- ActivityLog dead; AuditLog BeforeJson/IpAddress never populated.
- 80-char prose cap drops helper text from translation; no number/currency/date localization.
- Field-ops events emit no notifications.
- Five spec-catalog modules are entity+table-only dead stubs.

#### Low
- Hierarchical CostCode never rolled up; Budget lock no engine/SoD; CO can revise unlocked baseline.
- No composite spine index; numbering auto-create race unhandled.
- Forward action unreachable; Delegation.Module ignored.
- QR verify echoes revision without validating it; no attachment-embedding in PDFs.
- Approval Center menu gated by `ApprovalMatrix` (config perm) vs open decide API.
- No global FallbackPolicy (public-by-default for future endpoints).
- Estimation no cost-code column/BOQ-pull; revision compare/diff missing; revisioning limited to BOQ/Quotation.
- Status watermark removed by design (confirm vs spec).

---

## 3. Workflow Validation

Lifecycle chain: **Client → Inquiry → Survey → BOQ → Estimation → Quotation → Approval → Project → Budget → Procurement → Custody → Expenses → Billing → Collection**

| Link | Status | Evidence |
|---|---|---|
| Client → Inquiry | PASS | `InquiriesController.Create:43` validates ClientId; FK NOT NULL (`db_schema:1464`). |
| Inquiry → Site Survey | PASS | `SiteSurveysController.Create:107` validates InquiryId; FK present. |
| Inquiry → BOQ | PASS (manual) | FK + ClientId inherited (`BoqController.Create:94-96`), **but no prefill — every line re-keyed; survey measurements don't flow** (enter-once partial violation). |
| BOQ → Estimation | BROKEN (dead-end) | FK + soft-link exist, **but Estimation is never consumed downstream** — Quotation pulls from BOQ, not Estimation; no margin gate; no workflow. |
| BOQ → Quotation | PASS | `QuotationsController.FromBoq:127` copies lines (enter-once), ClientId inherited; SPA wired. |
| Quotation Approve → Project (pivotal) | PASS | `ApprovalFinalizer.FinalizeQuotation:160-189` — SourceQuotationId, ContractValue=GrandTotal, seeds team, marks Won, idempotent; DB-unique `IX_Projects_SourceQuotationId`. **Confirmed genuinely complete.** |
| Project → Budget (from BOQ) | PASS | `BudgetsController.ResolveSourceBoqAsync:94` resolves via SourceQuotationId→BoqId; rejects unpriced. |
| Project → PO (commitment) | PASS (derived) | Engine-routed; committed computed live with relief. **No materialized commitment CostEntry; no budget gate (see Critical).** |
| PO/VI/Custody/Expense → CostEntry actuals | PASS | All four post idempotent CostEntry on approval (`ApprovalFinalizer:85-129`). |
| Project → Client Invoice (Billing) | PASS (single-step) | FromBudget drafts SOV; **Approve is plain `Move()`, no engine, no cumulative %-complete validation.** |
| Invoice → Payment (Collection) | PASS | `PaymentsController.Create:45-47` requires approved invoice, blocks overpay. (Update bypasses re-check.) |

**Broken / missing links:** BOQ→Estimation is structurally present but functionally a dead-end (no consumer). No fully BROKEN/severed FK links found — the spine is wired.

**'Enter-once' violations:**
- Inquiry/Survey → BOQ: every BOQ line typed by hand into an empty grid; survey measurements (free-text) never carried into quantities. The only enter-once gap in an otherwise copy-driven funnel (BOQ→Quotation, Project→Budget, Project→Invoice all have generate/copy actions).

---

## 4. User Management Audit (RBAC, Roles, Permissions, Approval/Reporting Managers, Approval Limits, Project Access)

| Capability | Verified | Missing / Gap |
|---|---|---|
| Dynamic module×action RBAC | ✅ DB-driven, idempotent seed (`DbSeeder:67-69`); flows Role→RolePermission→JWT `perm` claim; enforced by `PermissionHandler` (exact code OR `module.FullControl` OR superadmin). | `RolePermission.Level` largely cosmetic (presence-checked, not depth). |
| Per-endpoint `[HasPermission]` | ✅ All 48 business controllers; only Auth/Health/Verify (anonymous by design) + Notifications/DevProgress (self-scoped) lack a code. | No `FallbackPolicy` → future un-attributed endpoints are public-by-default. |
| Roles CRUD + permission matrix UI | ✅ Real module×action checkbox grid; system-role + in-use delete guards. | Binary checkbox UI (no per-level granularity). |
| ReportingManagerId / ApprovalManagerId | ✅ Stored, editable, used as fallback. | Only drive routing when a matrix step has a null role — **never, in seed** → effectively dead. |
| ApprovalLimit | Stored + editable. | **Never read by the engine** — routing is amount-band→role only; per-user limit unenforced (silent control gap). |
| Project-based access | ✅ `IProjectScope` membership-based; IDOR-safe (NotFound on out-of-scope, verified in ExpensesController). | **Per-controller opt-in, not the spec-mandated global EF filter** — one forgotten call = cross-project leak; no `/projects/mine`. |
| IsSuperAdmin / Status | ✅ Fully wired bypass + login gating + last-super-admin guard. | `UserStatus.Locked` never set (no lockout path). |

---

## 5. Approval Matrix Audit

| Facet | Status | Notes |
|---|---|---|
| Dynamic polymorphic engine | ✅ Complete | One `ApprovalRequest/Step/Decision` model over (EntityType,EntityId); no per-doctype tables. |
| Amount-banded lookup | ✅ Complete | Project-specific beats global, narrowest band wins; 9 live rules / 7 doc types. Admin-editable (ProjectId field not exposed in UI). |
| Escalation | ❌ Missing | No hosted service; `DueAtUtc` write-only; `Escalate` not an action; `EscalatedToId`/`Escalated` status dead. |
| Delegation | ✅ Complete (85%) | Honored in inbox + eligibility within date window. `Delegation.Module` stored but never filtered. |
| Amount-based routing | ✅ Complete | Genuine dual-step bands for ChangeOrder/Expense>1000/PO>5000. |
| Self-approval prevention (SoD) | ✅ Complete | Engine blocks decider==submitter before superadmin override; legacy path uses `Sod.BlocksSelfApproval`. **Inconsistency:** engine keys on SubmittedById, legacy on CreatedById; legacy permits superadmin self-approve. |
| Concurrency | ⚠️ | `ApprovalRequest` has no RowVersion → concurrent double-finalize race (mitigated by per-source idempotency). |
| Detail endpoint security | ⚠️ | `GET /approvals/{id}` is `[Authorize]` only → IDOR: any user reads any approval trail. |

**Per-document-type engine coverage:**

| Doc Type | Engine-routed? | Spec requirement | Verdict |
|---|---|---|---|
| Quotation | ✅ RouteAsync (`:206`) | Banded escalation | Routed (seed collapses 4 bands→1) |
| Purchase Order | ✅ (`:141`) | PM→Director (large) | Routed; **no budget gate** |
| Expense | ✅ (`:133`) | Tiered PM/Finance | Routed (correct) |
| Vendor Invoice | ✅ (`:135`) | Approve | Routed (correct) |
| Change Order | ✅ (`:109`) | Dual | Routed (correct) |
| Equipment Cost | ✅ (`:133`) | PM | Routed (correct) |
| Custody Transaction | ✅ (over-budget only) | Manager on over-budget | Routed conditionally |
| **BOQ** | ❌ status flip | PM→Director | **Not routed (Critical)** |
| **Client Invoice** | ❌ `Move()` | PM→Finance dual | **Not routed; half-wired** |
| **Vendor Payment** | ❌ `Move()` | Finance→Director DUAL | **Not routed (High)** |
| **Material Request** | ❌ status flip | — | Acceptable per spec |
| **Equipment Request** | ❌ status flip | SiteEng→PM→EquipMgr | **Not routed; role missing** |
| **Contract** | ❌ `Move()` | Universal engine | **Not routed, no SoD** |

---

## 6. Client & Project Mapping Audit

- **Every project → client:** ✅ `Projects.ClientId` NOT NULL, inherited from quotation on auto-create.
- **Every transaction → project:** ✅ Most transactional tables carry NON-NULL `ProjectId` (Invoices, Payments, Expenses, PO, GRN, VendorInvoice, CostEntries, Custody, ChangeOrders, Budgets, MR, RFQ, EquipmentCost, DailyLogs, RFIs, Timesheets, etc.).
- **Traceability spine:** ✅ `(ProjectId, CostCodeId, CostType)` keys the ledger; SourceQuotationId enforces 1:1 project lineage at DB level.

**Tables with nullable / debatable ProjectId (carry cost yet can orphan):**
- `StockTxns.ProjectId` (carries UnitCost) — nullable.
- `StockTransfers.ProjectId` (valued moves) — nullable.
- `MaintenanceOrders.ProjectId` (carries Cost) — nullable.

**Spec-sanctioned nullable (master/config — not gaps):** CostCodes (templates), Warehouses, Documents, ApprovalRequests, VendorEvaluations, EquipmentUtilizations, FuelLogs, NumberSequences, ApprovalMatrixRules.

**Mapping weaknesses:** Cost-ledger only surfaces postings with a matching BudgetLine — CostEntries/PO commitments on an unbudgeted (CostCode,CostType) are dropped from per-code variance (still counted in project totals), so per-code overruns can hide.

---

## 7. BOQ / Estimation / Quotation Audit

| Concern | Status | Evidence |
|---|---|---|
| Item Master (catalog) | ✅ Complete (90%) | All spec fields, auto ITM-####, gated CRUD; matches DB 1:1. |
| Reusable catalog usage | ✅ | `/items/search` picker wired into all 7 line editors; ItemId persisted everywhere. |
| **Duplicate prevention** | ❌ Unenforced | `ItemsController.Create:88-106` has zero dup check; `/items/similar` is a bypassable client confirm() the main form skips; **no unique index on ItemCode** (`nvarchar(max)`). |
| Description reuse (override-friendly snapshot) | ✅ | Each line stores own editable Description/Unit/Rate + ItemId; editing line never mutates master. |
| Cost Codes (master) | ✅ (85%) | Real hierarchical master, gated CRUD, partial delete-guard. |
| `(ProjectId, Code)` uniqueness | ❌ | No unique index; duplicate cost codes per project possible on the reconciliation spine. |
| Categories master | ❌ Missing | `Items.Category/Subcategory` free-text, no master/dropdown — typos fragment catalog. |
| BOQ approval / cost-code-at-approval | ❌ | Fake approval (Critical); CostCodeId null-on-approval not enforced. |
| Estimation cost-code tagging / BOQ-pull | ❌ | Entity supports CostCodeId but UI exposes no column; no "from BOQ" action. |

---

## 8. Procurement Audit

| Stage | Status | Notes |
|---|---|---|
| Vendor master | ✅ 100% | Full gated CRUD, delete-guarded. |
| Vendor Contacts / Evaluation | ❌ Missing | Tables only, no API/UI (0 rows). |
| RFQ | ⚠️ 75% | Comparison + award→PO real; **vendor invitation unreachable from SPA**; `Responded` never set. |
| Comparison | ✅ | Cheapest-first + isLowest, side-by-side UI, Award→draft PO copying winning lines. |
| Vendor Quotation | ✅ 90% | Full CRUD + recalc. |
| PO | ✅ 90% | Engine-routed, derived commitment with relief. **No budget-remaining gate (Critical).** |
| GRN | ⚠️ 75% | Writes stock-in + over-receipt guard, **but no warehouse → no stock posted (silent)**; auto-approved. |
| Vendor Invoice | ✅ 95% | Posts per-line Actual with PoLineId relief, idempotent. 3-way match vs PO ordered qty (not GRN received). |
| Vendor Payment | ❌ 45% | Single-step self-approvable; **spec requires DUAL** + SoD (High). |

---

## 9. Custody Audit

| Concern | Status | Evidence |
|---|---|---|
| Creation + computed balance | ✅ | `AvailableBalance = AmountIssued − AmountUtilized`, maintained on approval (`FinalizeCustody:119-129`). |
| Allocation (issue) | ✅ | Auto-number CUS-####, 5 accounts live. |
| Expense recording | ✅ | Transaction posts CostEntry(Source=Custody) on approval (8 txns). |
| **Budget consumption guard** | ✅ Strong | Real remaining check per (Project,CostCode,CostType); over-budget routes to engine (seeded rule). **The only commitment-style budget gate in the whole system.** |
| Cash-balance guard | ✅ | Approve rejects Amount > AvailableBalance ("replenish first"). |
| **Replenishment approval** | ⚠️ | `/replenish` credits balance and writes Status=Approved immediately — **no workflow** despite `workflow:true` config. |
| Audit-trail link | ⚠️ | `ApprovalRequestId` never assigned (dead field). |

---

## 10. Heavy Machinery Audit

| Concern | Status | Evidence |
|---|---|---|
| Master + Category | ✅ 92% | Full gated CRUD, auto EQP-####, status lifecycle (free-edit). |
| Allocation | ⚠️ 70% | Overlap guard trivial-case only (edit-blind, false-positives — a never-returned allocation blocks all future bookings); auto-approved. |
| Fuel → ledger | ✅ 90% | Posts idempotent Equipment CostEntry **only if Project+CostCode set** (silent drop otherwise). |
| Maintenance → ledger | ✅ 88% | Same conditional posting; **does not flip Equipment.Status to UnderMaintenance**. |
| Utilization | ✅ 85% | Hour buckets + utilization%; feeds hourly costing. |
| EquipmentCost (canonical) | ✅ 90% | Full engine routing + SoD + hourly (WorkingHours×HourlyRate) costing — exemplary. |
| Cost tracking → project actuals | ✅ | All paths write CostType=Equipment into the shared ledger. **Double-counting risk** across Fuel/Maintenance/EquipmentCost (no cross-source guard). |
| EquipmentRequest chain | ❌ 45% | Fake single flip; no Equipment Manager role/tier; approval creates no allocation (0 rows). |
| Per-project profitability | ⚠️ | Dashboard is company-wide totals only; cost-only (no charge-out revenue). |

---

## 11. Document & PDF Audit

| Concern | Status | Evidence |
|---|---|---|
| Centralized PDF engine | ✅ 92% | Single `PdfDocumentEngine`; all 14 doc types funnel through it. |
| Branding master | ✅ 100% | CompanyProfile consumed at render (logo/stamp/signature/brand color/contact/tax). |
| Template engine | ⚠️ | Templates are **code-defined per controller**, not data-driven/admin-editable; "multi-template" = multiple hardcoded layouts. |
| Watermarks | ⚠️ | Status watermark removed by design; only static background logo + opacity remain (confirm vs spec). |
| Revision control | ⚠️ 65% | BOQ/Quotation snapshot+history real; **no compare/diff** (SnapshotJson never rendered); all other docs hardcode Rev=1. |
| QR | ✅ | VerifyUrl + QR embedded; resolves 11 doc types. **Rev echoed, not validated.** |
| Approval stamps | ✅ 90% | Engine-approval-driven (`StampAsync` returns null unless approved). |
| Multi-template | ⚠️ | No runtime layout variants. |
| **Exports (CSV/Excel)** | ❌ 15% | CSV on one dashboard only; **no XLSX anywhere** (no ClosedXML/EPPlus); no `/reports` endpoint; Client Statement absent. |
| Attachment embedding | ❌ | None; Documents is metadata-only with no upload/download. |

---

## 12. Arabic & RTL Audit

| Facet | Status | Evidence |
|---|---|---|
| Language switching | ✅ 95% | localStorage persist + reload; login + header wired. (Client-only, not per-user server-side.) |
| Layout (dir/direction) | ✅ 85% | `dir`/`direction` on html+body; rtl.css patches real Bootstrap gaps. Depends on unverified third-party theme; hand-curated utility mirror list. |
| Forms | ⚠️ 55% | DOM-translation works for in-dict strings; **80-char cap silently drops all helper prose**; interpolated strings never match. |
| Tables | ⚠️ | Labels translated if in ar.json — **<50% of UI surface covered** (161/384 config strings missing + hundreds of inline literals). |
| Dashboards | ❌ 15% | All 13 chart titles + all KPI labels missing from ar.json; chart canvas text structurally untranslatable; English even in Arabic mode. |
| **PDF** | ❌ 5% | **No Arabic font, no RTL** — Arabic data renders as tofu; all document chrome hardcoded English. No server-side RequestLocalization. |
| Number/currency/date | ❌ | "KD" hardcoded Latin; no Arabic-Indic digits; dates follow browser locale. |

**Net: ~40-45% — surface-credible, depth-deficient. Arabic PDFs are a Critical-severity gap for a GCC client/government-facing ERP.**

---

## 13. Dashboard Audit

| Dashboard | Status | Missing KPIs / Notes |
|---|---|---|
| Executive | ✅ 95% | Real KPIs + status/aging/cashflow/cost charts; CSV + Print export. |
| Finance | ✅ 95% | **Missing: custody balances, expense breakdown** (2 of 4 spec facets). |
| Procurement | ✅ 90% | **Missing: RFQ status; vendor performance reduced to spend ranking** (no on-time/quality). |
| Equipment | ✅ 95% | Profitability is cost-only (no charge-out); fuel/maint totals include unapproved rows. |
| Project | ⚠️ 80% | Real (hub) but drill-in only, not in Dashboards menu; S-curve EV is single snapshot, no export of ledger. |
| Client | ⚠️ 70% | Real 360° modal but eye-icon only (Clients.Read), not a menu dashboard; **no profitability/margin**; no export. |

Cross-cutting: only Executive is exportable; **no XLSX anywhere**; reporting layer ~30% vs spec.

---

## 14. Database Audit

| Concern | Status | Evidence |
|---|---|---|
| FK delete behavior | ✅ 100% | All 194 FKs NO_ACTION/Restrict (`RestrictAllCascades`); no cascade-to-null on Project (spec satisfied). |
| Relationships / indexes | ✅ 95% | Every FK indexed; polymorphic lookups indexed; filtered-unique on Budgets/Projects spine. |
| **CHECK constraints** | ❌ 0% | **Zero check constraints** — negative amounts/qty, %>100 all insertable; all integrity rests on app code (High). |
| Unique indexes on codes | ⚠️ 70% | 40+ codes bounded+unique, **but `Items.ItemCode` and `CostCodes.Code` are unindexed `nvarchar(max)`**; no `(ProjectId,Code)` uniqueness; Designations no unique index. |
| Numbering engine | ⚠️ 80% | Atomic UPDLOCK + unique index (concurrency-safe), **but Yearly never resets** (Year ignored in lookup); auto-create race unhandled. |
| RowVersion concurrency | ⚠️ | Columns present on aggregate roots, **but DbUpdateConcurrencyException never caught** anywhere → unhandled 500, not the spec's reload UX. ApprovalRequest has no RowVersion at all. |
| Audit columns + soft-delete filter | ✅ | Full audit columns + reflective global `IsDeleted` filter. **But child/line deletions are hard deletes with no audit.** |
| Decimal precision | ✅ | Global (18,3) for KD. |

**Design weaknesses:** no DB-level domain integrity (CHECK), unindexed natural codes on the very spine the costing reconciles against, year-counter that never resets, half-delivered optimistic concurrency, three valued tables allowing null ProjectId, no composite `(ProjectId,CostCodeId,CostType)` index.

---

## 15. Security Audit

| Facet | Status | Risk |
|---|---|---|
| Authentication | ⚠️ | PBKDF2 hashing + validated JWT solid. **No refresh rotation, no logout/revocation, no rate-limiting, no lockout** (`UserStatus.Locked` never set). 60-min hard expiry. |
| **Secrets** | ❌ Critical | **JWT signing key + super-admin password hardcoded in committed `appsettings.json`** → token forgery of any user incl. superadmin. CORS AllowAnyOrigin/Header/Method. |
| Authorization | ✅ | Per-endpoint `[HasPermission]` complete; SoD hard-enforced. **No FallbackPolicy** → public-by-default for future endpoints. |
| Audit logs | ⚠️ | Interceptor active (783 rows) but **BeforeJson/IpAddress never populated**; not DB-enforced append-only. |
| Activity logs | ❌ | **Dead empty table** (0 producers). |
| Data visibility | ⚠️ | Project-scope IDOR-safe where applied, **but per-controller opt-in, not the spec's global EF filter**; `GET /approvals/{id}` leaks any trail to any authenticated user. |

**Top risks:** (1) hardcoded signing key (Critical, token forgery); (2) no refresh/logout/rate-limit (High, brute-force + no revocation); (3) wide-open CORS (Medium); (4) approval-detail IDOR (Medium).

---

## Final Report

### Completed Features (genuinely done, with evidence)
- **Quotation → Project auto-creation funnel** — `ApprovalFinalizer.FinalizeQuotation:160-189` (SourceQuotationId, ContractValue=GrandTotal, team seeding, Inquiry=Won, idempotent); DB-enforced 1:1 `IX_Projects_SourceQuotationId`. *Skeptic-confirmed — strongest part of the system.*
- **5-layer financial cost spine** — `ProjectFinancials.cs` (Committed = approved PoLine − relief; Actual = non-reversal CostEntry; EAC formula exact). *Skeptic-confirmed.*
- **Budget generate/resync-from-BOQ + one-active-budget** (DB-enforced filtered unique index).
- **Approval engine for 7 routed doc types** — polymorphic, amount-banded, dual-step, delegation, hard SoD (engine blocks self-approval before superadmin override).
- **Cost actuals auto-posting** from Expense/VendorInvoice/Custody/Equipment/Timesheet/Consumption — idempotent, with PO commitment relief.
- **Change Order workflow** — engine-routed, applies contract + budget deltas.
- **Inventory** — masters, on-hand math, paired transfers, consumption→ledger with guards.
- **Custody budget guard + over-budget routing** — the only working commitment-style budget gate.
- **Centralized PDF engine + branding master + QR/anonymous verification + engine-driven approval stamp** (14 doc types).
- **Dynamic RBAC** — DB-driven module×action, per-endpoint gating, matrix UI, PBKDF2 hashing, global soft-delete filter, FK Restrict-everywhere.
- **Item Library** — catalog CRUD, search picker, ItemId persisted across all 7 line tables, override-friendly snapshots.
- **Serilog structured logging** — wired and actively producing log files (a met spec requirement).

### Partially Implemented Features
BOQ (CRUD/revisions yes, approval no) · Estimation (CRUD yes, dead-end) · Inquiry/Survey (CRUD yes, no state machine/attachments) · Client Invoice & Collections (math yes, no engine/continuity) · Retention/Advance (records yes, automation no) · RFQ (comparison yes, invitation no) · GRN (stock yes, conditional) · Custody replenishment (credit yes, workflow no) · Equipment Allocation/Request (records yes, chain/guards no) · Progress/EVM (snapshot yes, history no) · Scheduling (API yes, UI/CPM no) · Documents (metadata yes, files no) · Contracts (workflow yes, engine/SoD no) · Arabic/RTL (UI yes, PDF/dashboards no) · Dashboards (4 of 6) · Audit (after-state yes, before-state no) · Numbering (atomic yes, yearly reset no).

### Missing Features
Reports module & `/reports` endpoint · XLSX export · Client Statement · Submittals · Vendor Contacts · Vendor Evaluation · ClientContact UI · Item Category master · ActivityLog producers · Email/SMTP · file upload/download · Gantt/critical-path · refresh-token rotation/logout/rate-limit · escalation engine · background/hosted services · CQRS/MediatR/FluentValidation/AutoMapper stack · automated tests · DB CHECK constraints · DbUpdateConcurrencyException handling.

### Critical Issues (production blockers)
1. **No PO/commitment-stage budget check** — overruns escape until cash is spent (contradicts headline spec promise).
2. **BOQ approval is fake** — self-approvable, unauditable, outside the engine.
3. **Hardcoded JWT signing key + admin password in committed source** — token forgery of any user.
4. **Revenue + time-driven layer broken** — Client Invoice/Vendor Payment unrouted (Vendor Payment self-approvable money-out; spec requires dual), escalation/reminders/email structurally absent (no hosted services), SOV cross-period continuity manual (double-billing risk).
5. **Arabic PDFs unsupported** — client/government documents render Arabic data as tofu (Critical for a GCC ERP).

### Development Roadmap

#### Phase 1 — Critical Fixes (go-live blockers)
| Item | Priority | Effort |
|---|---|---|
| Rotate JWT key + move secrets to env/user-secrets; fail-fast on dev placeholder in prod | Critical | S |
| Add PO submit/approve budget-remaining gate (mirror Custody pattern) | Critical | M |
| Route BOQ through engine + enforce CostCodeId-at-approval + seed BOQ matrix rules | Critical | M |
| Route Vendor Payment (dual) + Client Invoice through engine; fix half-wired DocTypes.Invoice | Critical | M |
| Add DB CHECK constraints (amounts/qty ≥0, % 0–100) | High | S |
| Lock CORS to known origins; add FallbackPolicy | High | S |
| Auto-populate PreviousPct/PreviouslyBilled + cumulative %-complete cap (anti double-billing) | High | M |

#### Phase 2 — Core Missing Features
| Item | Priority | Effort |
|---|---|---|
| Background/hosted-service layer (escalation timer, reminders, dispatch) + `Escalate` action | High | L |
| Email/SMTP IEmailSender + config + dispatch job | High | M |
| Refresh-token rotation + `/auth/refresh` + `/auth/logout` + rate-limiting + lockout | High | M |
| Binary file upload/storage + download endpoints (Documents, Punch photos, Survey attachments) | High | M |
| Reports module + `/reports/{name}` (PDF/CSV/XLSX) + Client Statement; add ClosedXML/EPPlus | High | L |
| Arabic PDF: register Arabic font + ContentFromRightToLeft + RequestLocalization + resource strings | High | L |
| Unique indexes on ItemCode + (ProjectId,Code) + server-side dup-block; Item Category master | High | M |
| Vendor Contacts + Vendor Evaluation + RFQ vendor-invitation multiselect | High | M |
| EquipmentRequest engine chain + Equipment Manager role + allocation generation | High | M |
| Scheduling UI (Gantt + dependency editor + baseline screen) + CPM computation | High | L |

#### Phase 3 — Enhancements
| Item | Priority | Effort |
|---|---|---|
| Make project visibility a global EF filter; add `/projects/mine`; scope `GET /approvals/{id}` | Medium | M |
| Unique idempotency index on CostEntry + reversal/void posting path | Medium | M |
| Yearly numbering reset; DbUpdateConcurrencyException handler + ApprovalRequest RowVersion | Medium | M |
| Auto-route-up when approver=submitter; honor Delegation.Module; Contract via engine + SoD | Medium | M |
| GRN require-warehouse + review step; 3-way match vs GRN received qty | Medium | M |
| Finance dashboard custody+expense; Procurement RFQ status+performance; Client profitability dashboard; dashboard exports | Medium | M |
| AuditLog BeforeJson/IpAddress; implement or drop ActivityLog | Medium | S |
| RetentionRelease cap+closeout gate; Advance RecoveryPct auto-calc; Punch→retention gate | Medium | M |
| Enforce or remove ApprovalLimit; CostCode templates seed projects | Medium | M |
| Make nullable ProjectId non-null on StockTxn/Transfer/Maintenance (or document) | Medium | S |

#### Phase 4 — Nice-to-Have
| Item | Priority | Effort |
|---|---|---|
| Inquiry→BOQ prefill / survey-measurement carry (close enter-once gap) | Low | M |
| Estimation cost-code column + from-BOQ + margin guard vs Quotation | Low | M |
| Revision compare/diff viewer; extend revisioning to PO/Invoice | Low | M |
| Hierarchical CostCode roll-up; composite spine index | Low | S |
| Materialize PO commitment ledger row; transfer/consumption real unit-cost | Low | M |
| RiskActions SPA editor; Submittals module; ClientContact UI | Low | M |
| Number/currency/date Arabic localization; >80-char prose translation; per-user server-side language | Low | M |
| QR revision validation; PDF attachment embedding; status-watermark decision | Low | S |
| **Backfill automated test suite (GRC.Tests) for spine/engine/finalizers** | Medium | L |
| **(Strategic) Reconcile to spec's Clean-Architecture/CQRS or formally descope it** | Low | L |
