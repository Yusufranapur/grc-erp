# Custody Module — Current-State Audit & Hierarchical Redesign

> **Status:** DESIGN — nothing implemented yet. Verified against the real code (16-agent audit, 2026-07-01) and the live databases (dev `GRC_ERP`, prod `GRC_ERP_Prod`).
> **Stack:** .NET 9 / EF Core 9 / SQL Server 2025 (SQLEXPRESS01) / vanilla-JS SPA (`crud.js`), existing ApprovalEngine + AuditLog interceptor + NumberSequence conventions.

---

## PART A — CURRENT STATE (what exists today, verified)

### A.1 Current model (flat, per-project petty cash)

```
CustodyAccount (CUS-####)              ← ONE project, ONE holder, NO parent/child
 ├─ AmountIssued / AmountUtilized / AvailableBalance (denormalized)
 ├─ Status: Active=1 | Suspended=2 | Closed=3   ← 2 and 3 are NEVER set anywhere
 ├─ CustodyTransaction (spend)  Draft→Submit→Approve → CostEntry posted, balance -=
 │    └─ budget check at CREATE (BudgetExceeded snapshot) → over-budget routes to ApprovalMatrix (PM step)
 └─ CustodyReplenishment (top-up) — maker-checker endpoints exist, BUT /custody-accounts/{id}/replenish
      auto-approves instantly (docs promise maker-checker → BROKEN promise)
```

- **No hierarchy** of custody (only CostCodes have parent-child). **No return / settlement / closure flow at all.**
- Access = permission codes (`Custody.*`, `CustodyTransactions.*` since 2026-07-01) + project membership. **No creator-vs-holder distinction** — any project member with the permission sees and acts on ANY holder's account in that project.
- Balance math: in-memory `acc.AmountUtilized += t.Amount` inside `ApprovalFinalizer.FinalizeCustody` — **read-modify-write race** (RowVersion exists on every row but conflicts aren't handled → 500, not prevention).
- Audit: **automatic** `AuditableEntityInterceptor` writes an `AuditLog` row for every create/update/soft-delete of every custody entity (this already exists) — but `BeforeJson` is always null and no IP/device is captured.
- Money: `decimal(18,3)` everywhere (KD = 1000 fils, so 3 dp is *correct* for KD). Only one CHECK constraint: `AmountIssued >= 0`.

### A.2 Verdicts on the 12 reported loopholes (against the real code)

| # | Claim | Verdict | Reality |
|---|-------|---------|---------|
| 1 | Assign more than available balance | **PARTIAL** | Spending IS blocked at approve (`Amount > AvailableBalance → 400`). But issuance/replenishment have **no source pool** — there's no "assigner's balance" concept at all, so the hierarchical version of this check simply doesn't exist. |
| 2 | No concurrent-transaction handling | **CONFIRMED** | `FinalizeCustody` + both `Replenish` endpoints are unguarded read-modify-write. Two simultaneous approvals lose updates (balance overstated). RowVersion exists but unhandled → 500. |
| 3 | Assignee can edit parent custody | **PARTIAL** | No edit endpoint exists for accounts, BUT `/replenish` mutates the account gated only by `Custody.Approve` — zero creator/holder distinction anywhere. |
| 4 | Deactivated user → orphaned custody | **CONFIRMED** | `UsersController.Delete` has no custody check. FK is Restrict → either a 500 or an orphaned soft-deleted holder. No report, no transfer flow. |
| 5 | No audit trail | **NOT A BUG** (mostly) | The global interceptor already logs every custody mutation (who/what/when/AfterJson). Gaps: no BeforeJson, no IP/device. |
| 6 | Expense can exceed project allocation | **PARTIAL** | Custody balance is enforced at approve; *budget* is checked at create and routed if exceeded — but **not re-checked at approve**, and "project allocation" as you define it (custody split per project) doesn't exist as a concept. |
| 7 | No circular-assignment prevention | **CONFIRMED (moot)** | There is no assignment hierarchy at all, so nothing to be circular — but the new design must prevent it. |
| 8 | Back-dated expenses allowed | **CONFIRMED** | `TxnDate` accepted verbatim from the client; posted to the cost ledger as-is. Any past/future date. |
| 9 | Project changeable after expense recorded | **NOT A BUG** (app level) | No update endpoint exists for custody transactions; approved ones can't be deleted. (Finalize should still re-validate/snapshot — hardening item.) |
| 10 | No auto-settlement at zero balance | **CONFIRMED** | Status never changes automatically; `Suspended`/`Closed` are never set by any code path. |
| 11 | No partial-return flow | **CONFIRMED** | Spend-only module. No return, no reversal, no reconciliation, no closure. |
| 12 | Fractional amounts | **CONFIRMED (nuanced)** | Any 3-dp amount accepted. Note: **KD legally has 3 decimals** (fils) — 333.333 is a valid KD amount. The fix is a configurable amount step, not banning decimals. |

**Bottom line:** the current module is a sound *flat petty-cash* tracker with working budget-gating and automatic audit — but your business flow is a **hierarchical delegation chain**, which is a different data model. Retrofitting is the wrong move; below is the redesign that keeps every existing convention (ApprovalEngine, AuditLog, NumberSequence, DocumentStatus, permission modules) and migrates the existing data.

---

## PART B — REDESIGN

### B.0 Core concept

Two building blocks:

1. **`CustodyAssignment`** — a node in a tree. "X gives Y an amount to be accountable for."
   - Assignee is a **User** (delegation: Chairman→CEO) or a **Project bucket** (earmarking: Accountant→Project A).
   - `ParentAssignmentId` chains the tree; root nodes (parent NULL) are funded from the company treasury.
2. **`CustodyEntry`** — an **append-only ledger** of every fils that moves: ASSIGN, SUB-ASSIGN, EXPENSE, RETURN, ADJUSTMENT. Never updated, never deleted; corrections are reversing entries. The ledger IS the traceability + financial audit trail; the denormalized balances on the node are a cache that the ledger can always rebuild.

Money conservation invariant (holds at every node, enforced transactionally):

```
AvailableBalance = AmountAssigned − AmountSubAssigned − AmountSpent − AmountReturned   ≥ 0
```

### B.1 Database schema

```sql
-- ── Enums (int columns, C# enums) ─────────────────────────────────────────────
-- CustodyAssignmentStatus: Active=1, Exhausted=2, Settled=3, Cancelled=4, Suspended=5
-- CustodyAssigneeType:     User=1, Project=2
-- CustodyEntryType:        Assign=1, SubAssign=2, Expense=3, Return=4, Adjustment=5, Reversal=6
-- (Expenses + Returns keep the existing DocumentStatus enum: Draft=1..Cancelled=7)

CREATE TABLE CustodyAssignments (
    Id                 BIGINT IDENTITY PRIMARY KEY,
    AssignmentNo       NVARCHAR(32)  NOT NULL,             -- CUA-YYYY-#### (NumberSequence, yearly)
    ParentAssignmentId BIGINT        NULL REFERENCES CustodyAssignments(Id),  -- NULL = root (treasury-funded)
    RootAssignmentId   BIGINT        NOT NULL,             -- denormalized root for whole-chain queries
    Depth              INT           NOT NULL DEFAULT 0,   -- root=0
    AssigneeType       INT           NOT NULL,             -- 1=User, 2=Project
    AssigneeUserId     BIGINT        NULL REFERENCES Users(Id),
    ProjectId          BIGINT        NULL REFERENCES Projects(Id),
    Purpose            NVARCHAR(500) NULL,
    -- денormalized balance cache (ledger is source of truth):
    AmountAssigned     DECIMAL(18,3) NOT NULL DEFAULT 0,   -- Σ ASSIGN in (incl. top-ups)
    AmountSubAssigned  DECIMAL(18,3) NOT NULL DEFAULT 0,   -- Σ live children’s AmountAssigned
    AmountSpent        DECIMAL(18,3) NOT NULL DEFAULT 0,   -- Σ APPROVED expenses
    AmountReturned     DECIMAL(18,3) NOT NULL DEFAULT 0,   -- Σ confirmed returns to parent
    AvailableBalance AS (AmountAssigned - AmountSubAssigned - AmountSpent - AmountReturned) PERSISTED,
    Status             INT           NOT NULL DEFAULT 1,
    -- AuditableEntity standard columns:
    CreatedAtUtc DATETIME2 NOT NULL, CreatedById BIGINT NULL,
    UpdatedAtUtc DATETIME2 NULL,     UpdatedById BIGINT NULL,
    IsDeleted BIT NOT NULL DEFAULT 0, DeleteReason NVARCHAR(400) NULL,
    RowVersion ROWVERSION,

    CONSTRAINT CK_CA_Amounts      CHECK (AmountAssigned >= 0 AND AmountSubAssigned >= 0
                                     AND AmountSpent >= 0 AND AmountReturned >= 0),
    CONSTRAINT CK_CA_Balance      CHECK (AmountAssigned - AmountSubAssigned - AmountSpent - AmountReturned >= 0),
    CONSTRAINT CK_CA_NotSelf      CHECK (ParentAssignmentId IS NULL OR ParentAssignmentId <> Id),
    CONSTRAINT CK_CA_Depth        CHECK (Depth BETWEEN 0 AND 10),
    CONSTRAINT CK_CA_AssigneeShape CHECK (
        (AssigneeType = 1 AND AssigneeUserId IS NOT NULL AND ProjectId IS NULL) OR
        (AssigneeType = 2 AND ProjectId IS NOT NULL)),          -- project bucket keeps AssigneeUserId = recorder
    CONSTRAINT UQ_CA_No UNIQUE (AssignmentNo)
);
CREATE INDEX IX_CA_Parent   ON CustodyAssignments(ParentAssignmentId) WHERE IsDeleted = 0;
CREATE INDEX IX_CA_Root     ON CustodyAssignments(RootAssignmentId)   WHERE IsDeleted = 0;
CREATE INDEX IX_CA_Assignee ON CustodyAssignments(AssigneeUserId, Status) WHERE IsDeleted = 0;
CREATE INDEX IX_CA_Project  ON CustodyAssignments(ProjectId) WHERE IsDeleted = 0;
CREATE INDEX IX_CA_Creator  ON CustodyAssignments(CreatedById) WHERE IsDeleted = 0;

CREATE TABLE CustodyEntries (                                -- APPEND-ONLY ledger
    Id               BIGINT IDENTITY PRIMARY KEY,
    AssignmentId     BIGINT  NOT NULL REFERENCES CustodyAssignments(Id),
    CounterpartyId   BIGINT  NULL REFERENCES CustodyAssignments(Id), -- e.g. child on SubAssign, parent on Return
    EntryType        INT     NOT NULL,                       -- CustodyEntryType
    Amount           DECIMAL(18,3) NOT NULL,
    SignedEffect     DECIMAL(18,3) NOT NULL,                 -- effect on AssignmentId’s AvailableBalance (±)
    ExpenseId        BIGINT  NULL,                           -- FK → CustodyExpenses when EntryType=Expense
    ReturnId         BIGINT  NULL,                           -- FK → CustodyReturns  when EntryType=Return
    ReversesEntryId  BIGINT  NULL REFERENCES CustodyEntries(Id),
    TxnDate          DATETIME2 NOT NULL,
    Notes            NVARCHAR(500) NULL,
    CreatedAtUtc     DATETIME2 NOT NULL,
    CreatedById      BIGINT NULL,
    CONSTRAINT CK_CE_Amount CHECK (Amount > 0)
);
CREATE INDEX IX_CE_Assignment ON CustodyEntries(AssignmentId, CreatedAtUtc);
CREATE INDEX IX_CE_Expense    ON CustodyEntries(ExpenseId) WHERE ExpenseId IS NOT NULL;
-- No UPDATE/DELETE endpoints exist for this table, ever. Corrections = Reversal entries.

CREATE TABLE CustodyExpenses (                                -- replaces CustodyTransactions
    Id                     BIGINT IDENTITY PRIMARY KEY,
    ExpenseNo              NVARCHAR(32) NOT NULL,            -- CUX-YYYY-####
    AssignmentId           BIGINT NOT NULL REFERENCES CustodyAssignments(Id), -- MUST be AssigneeType=Project
    ProjectId              BIGINT NOT NULL REFERENCES Projects(Id),           -- snapshot = assignment.ProjectId
    CostCodeId             BIGINT NOT NULL REFERENCES CostCodes(Id),
    CostType               INT NOT NULL,
    Amount                 DECIMAL(18,3) NOT NULL,
    TxnDate                DATETIME2 NOT NULL,
    Description            NVARCHAR(500) NULL,
    BudgetExceeded         BIT NOT NULL DEFAULT 0,
    BudgetRemainingAtEntry DECIMAL(18,3) NOT NULL DEFAULT 0,
    ApprovalRequestId      BIGINT NULL,
    Status                 INT NOT NULL DEFAULT 1,           -- DocumentStatus
    -- Auditable columns + RowVersion as above
    CONSTRAINT CK_CUX_Amount CHECK (Amount > 0)
);
CREATE UNIQUE INDEX UX_CostEntry_CustodySource ON CostEntries(Source, SourceId)
    WHERE Source = 3 /* Custody */;                          -- DB-level double-posting guard (was app-only)

CREATE TABLE CustodyReturns (                                 -- maker-checker return of unspent cash
    Id            BIGINT IDENTITY PRIMARY KEY,
    ReturnNo      NVARCHAR(32) NOT NULL,                     -- CUR-YYYY-####
    AssignmentId  BIGINT NOT NULL REFERENCES CustodyAssignments(Id), -- the node returning money
    Amount        DECIMAL(18,3) NOT NULL,
    Notes         NVARCHAR(500) NULL,
    Status        INT NOT NULL DEFAULT 1,                    -- Draft→Submitted→Approved (parent/creator confirms cash received)
    -- Auditable columns + RowVersion
    CONSTRAINT CK_CUR_Amount CHECK (Amount > 0)
);
```

**How the parent-child chain is maintained:** `ParentAssignmentId` is set once at creation and immutable. `RootAssignmentId` + `Depth` are computed at insert (parent's values +1) so "whole chain" queries never need recursive CTEs on the hot path (a recursive CTE is still used for the `/chain` endpoint display). The `CK_CA_Balance` CHECK is the last-line DB backstop; the atomic UPDATE (B.4) is the real enforcement.

**AuditLog upgrade (one migration):** add `Ip NVARCHAR(45) NULL`, `UserAgent NVARCHAR(200) NULL` to `AuditLog`; enhance `AuditableEntityInterceptor` to capture `BeforeJson` (original values snapshot) and fill Ip/UserAgent from `IHttpContextAccessor`. This benefits every module, not just custody.

### B.2 API endpoints

All under `/api/v1/custody-assignments` unless noted. Permission model = **permission code** (module gate) **+ relationship check** (B.3) — both must pass. New permission module: `CustodyAssignments` (auto-seeds via `DbSeeder.Modules`).

| # | Method & path | Body → Response | Codes | Permission + relationship |
|---|---------------|-----------------|-------|---------------------------|
| 1 | `POST /custody-assignments` (root) | `{assigneeUserId, amount, purpose, txnDate?}` → AssignmentDto | 200/400/403 | `Custody.Create` (CFO/mgmt only — treasury funding) |
| 2 | `POST /custody-assignments/{id}/sub-assignments` | `{assigneeType, assigneeUserId?, projectId?, amount, purpose}` → AssignmentDto | 200/400(balance/circular/step)/404/409(concurrent) | `CustodyAssignments.Create` + caller is **assignee** of `{id}` (or its creator, or super-admin) |
| 3 | `GET /custody-assignments` | → paged AssignmentDto list, **relationship-filtered** (B.3) | 200 | `CustodyAssignments.Read` |
| 4 | `GET /custody-assignments/{id}` | → AssignmentDto + `allowedActions[]` + children (only those visible to caller) | 200/404 | `CustodyAssignments.Read` + relationship ≠ NONE (else **404**, never 403 — don't leak existence) |
| 5 | `PUT /custody-assignments/{id}` | `{purpose}` (only mutable field; amounts NEVER editable — use top-up/return) | 200/400/404 | `CustodyAssignments.Edit` + caller is **creator** |
| 6 | `POST /custody-assignments/{id}/topup` | `{amount}` → AssignmentDto | 200/400/404/409 | creator of `{id}`; if `{id}` has a parent, debits parent balance atomically (same guard as sub-assign) |
| 7 | `POST /custody-assignments/{id}/cancel` | `{reason}` → AssignmentDto (Status=Cancelled) | 200/400(spent>0 downstream)/404 | caller is **creator**; refunds `AmountAssigned` to parent atomically |
| 8 | `POST /custody-assignments/{id}/expenses` | `{costCodeId, costType, amount, txnDate, description}` → ExpenseDto (Draft) | 200/400/404 | `CustodyTransactions.Create` + caller is **assignee** of the project-type node `{id}` |
| 9 | `POST /custody-expenses/{id}/submit` | → ExpenseDto | 200/400/404 | recorder; over-budget routes via ApprovalEngine (unchanged matrix DocType) |
| 10 | `POST /custody-expenses/{id}/approve` / `reject` | → ExpenseDto | 200/400/403(SoD)/404 | `CustodyTransactions.Approve`; SoD blocks self-approve; finalize = atomic (B.4) |
| 11 | `POST /custody-assignments/{id}/returns` | `{amount, notes}` → ReturnDto (Draft→submit) | 200/400/404 | caller is **assignee**; amount ≤ AvailableBalance |
| 12 | `POST /custody-returns/{id}/approve` | → ReturnDto | 200/400/403/404 | caller is **creator of the returning node** (they confirm cash physically received); posts mirrored ledger entries atomically |
| 13 | `GET /custody-assignments/{id}/balance` | → `{amountAssigned, subAssigned, spent, returned, available, childrenSummary[]}` | 200/404 | relationship ≠ NONE |
| 14 | `GET /custody-assignments/{id}/chain` | → full ancestor path + subtree + every ledger entry (recursive CTE), **pruned to caller's visibility** | 200/404 | relationship ≠ NONE |
| 15 | `POST /custody-assignments/{id}/settle` | → AssignmentDto (Status=Settled) | 200/400(open children / balance≠0)/404 | creator (or auto — see B.4) |
| 16 | `POST /custody-assignments/{id}/transfer` | `{newAssigneeUserId, reason}` → AssignmentDto | 200/400/404 | creator or super-admin — used before deactivating a holder |

DTO sketch: `AssignmentDto { id, assignmentNo, parentAssignmentId, depth, assigneeType, assigneeUserId, assigneeName, projectId, projectName, purpose, amountAssigned, amountSubAssigned, amountSpent, amountReturned, availableBalance, status, createdByName, createdAtUtc, allowedActions: ["subAssign","expense","return","cancel","topup","settle","transfer","edit"] }` — the SPA renders buttons from `allowedActions`, so the UI can't drift from the server rules.

### B.3 Permission / relationship check (pseudocode)

```text
enum Relation { NONE, CREATOR, ANCESTOR_CREATOR, ASSIGNEE, SUPER }

Relation GetRelation(userId, node):
    if user.IsSuperAdmin:                return SUPER
    if node.CreatedById == userId:       return CREATOR
    // walk up: creator of ANY ancestor manages the whole subtree under their node
    p = node.Parent
    while p != null:                      # Depth ≤ 10 → bounded walk
        if p.CreatedById == userId:      return ANCESTOR_CREATOR
        p = p.Parent
    if node.AssigneeUserId == userId:    return ASSIGNEE
    return NONE

AllowedActions(rel, node):
    SUPER / CREATOR / ANCESTOR_CREATOR →
        view, viewSubtree, edit(purpose), topup, cancel(if nothing spent downstream),
        settle(if closable), transfer, confirmReturn
    ASSIGNEE →
        view (own node only, NOT siblings), subAssign (within balance),
        expense (only on project-type nodes assigned to them), return, viewOwnSubtree
    NONE → nothing; API answers 404

List filter (endpoint #3):
    WHERE CreatedById = @me
       OR AssigneeUserId = @me
       OR Id IN (subtree of any node I created)        -- precomputed via RootAssignmentId + creator join
    -- sibling isolation falls out naturally: an assignee never matches siblings by any clause
```

Implemented as `ICustodyAccessService` (request-scoped, cached per request like `ProjectScope`), called by every endpoint after the `[HasPermission]` gate. **All failures return 404** (matches the ERP's existing scope-fail convention).

### B.4 Balance calculation & concurrency

**Source of truth = ledger.** Node columns are a cache. `AvailableBalance` is a persisted computed column, so it can never drift from its four components; the components are only ever changed via the atomic statements below.

**The one pattern that fixes loopholes #1 + #2 (already proven in this codebase — same as the NumberGenerator UPDLOCK and the refresh-token atomic claim):**

```csharp
// SUB-ASSIGN / TOPUP-from-parent / EXPENSE finalize / RETURN confirm all use this shape,
// inside ONE BeginTransaction():
var rows = await _db.Database.ExecuteSqlAsync($@"
    UPDATE CustodyAssignments WITH (ROWLOCK, UPDLOCK)
    SET AmountSubAssigned = AmountSubAssigned + {amount}          -- (or AmountSpent / AmountReturned)
    WHERE Id = {parentId}
      AND Status = 1  /* Active */
      AND AmountAssigned - AmountSubAssigned - AmountSpent - AmountReturned >= {amount}", ct);
if (rows == 0) → 409 "Insufficient available balance (or custody not active) — refresh and retry.";
// then: INSERT child row / ledger entries / CostEntry — same transaction → all-or-nothing.
```

- The **balance check and the debit are one statement** → two users racing for the last 100 KD: exactly one wins, the other gets 409. No lost updates, no negative balances. The `CK_CA_Balance` CHECK is the belt-and-braces backstop.
- **Expense finalize** (`FinalizeCustodyExpense`): re-check `Status ∈ {Submitted, UnderReview}` with a conditional `UPDATE ... SET Status=Approved WHERE Status IN (2,3)` first (idempotency — approve can't double-fire), then the atomic balance debit, then `CostEntry` (now protected by the **unique filtered index** too), then ledger row, then auto-status (below). One transaction.
- **Auto-status:** after every debit/credit in the same transaction:
  - `AvailableBalance == 0` and node has no non-terminal children → `Exhausted`.
  - `Exhausted` + every child `Settled/Cancelled` + `AmountSpent + AmountReturned == AmountAssigned` → `Settled` (bubbles up: settling a child re-evaluates the parent).
  - A `topup`/confirmed return-received flips `Exhausted → Active` again.

**Balance at any level** (for reports/verification, straight off the ledger):

```
available(node) = Σ ledger(node).SignedEffect
   where ASSIGN→ +amount, SUBASSIGN→ −amount, EXPENSE→ −amount, RETURN→ −amount,
         RETURN-received (as counterparty credit)→ +amount, REVERSAL→ −original effect
A nightly (or on-demand) reconciliation job asserts cache == ledger and reports drift.
```

### B.5 Validation rules

**Before creating a root assignment (#1):** amount > 0, multiple of `Custody.AmountStep` (AppSetting, default `0.001` = 1 fils; set `1.000` to force whole KD); assignee is an Active user; assignee ≠ caller *optional* policy (`Custody.AllowSelfRoot`, default false); purpose length ≤ 500.

**Before sub-assignment (#2):** parent Status = Active; caller relationship = ASSIGNEE (or creator/super); amount > 0 + step check; **atomic balance guard** (B.4); **circular check** — walk ancestors: new assignee must not be `AssigneeUserId` **or** `CreatedById` of any ancestor node (blocks A→B→A and A→B→C→A); depth + 1 ≤ 10; if `assigneeType=Project`: project exists, is not Closed, and the caller has visibility of it; a User-type target must be an Active user.

**Before recording an expense (#8):** node is Project-type, Status=Active, caller is its assignee; amount > 0 + step; amount ≤ node AvailableBalance (soft check for instant UX feedback — the hard check is at finalize); `TxnDate` ∈ [node.CreatedAtUtc.Date − 0, today + 0] with grace `Custody.BackdateGraceDays` (AppSetting, default 7) → fixes loophole #8; cost code belongs to the project (or global); budget check as today (snapshot + over-budget routing).

**Before approving an expense:** Status ∈ {Submitted, UnderReview}; SoD (approver ≠ recorder, super-admin exempt); atomic conditional status flip; atomic balance debit (409 if the balance has since been consumed); budget **re-checked** at finalize (fixes loophole #6's re-check gap) — over-run at finalize → reject back with message.

**Before cancelling (#7):** caller is creator; `AmountSpent == 0` **for the whole subtree** (`SELECT SUM(AmountSpent) over subtree == 0`); all children must be cancelled first (cascade-cancel offered in UI); refund credited to parent atomically; Status → Cancelled (terminal).

**Before return (#11/12):** amount ≤ returning node's AvailableBalance (atomic at confirm); confirm only by the node's creator (they physically receive the cash); after confirm — mirrored ledger rows: child `RETURN −amount`, parent `RETURN-received +amount` (parent's `AmountSubAssigned` decreases OR `AmountReturned` on child increases — the parent regains spendable balance).

**Before settlement (#15):** AvailableBalance == 0; every child terminal (Settled/Cancelled); `AmountSpent + AmountReturned == AmountAssigned` (i.e. every fils accounted for). Auto-settlement runs the same predicate after every mutation.

**Before user deactivation/deletion (UsersController — cross-module):** block if the user is assignee of any Active/Exhausted-but-unsettled assignment or has non-terminal recorded expenses → error lists the assignment numbers → admin uses `/transfer` (#16) or settles first. Add an **orphan report** (`GET /custody-assignments?orphaned=true`: assignee inactive) for visibility — fixes loophole #4.

### B.6 Audit trail

Three layers (two already exist):

1. **`CustodyEntries` ledger** (new) — the financial audit: every movement, who, when, counterparty, immutable, reversals only.
2. **`AuditLog` via interceptor** (exists) — row-level who/what/when for every entity, **upgraded** with: `BeforeJson` (snapshot of original values on updates), `Ip` + `UserAgent` (nullable columns; filled from `IHttpContextAccessor` in the interceptor). Retention: existing table, indexed on `(EntityType, EntityId)`.
3. **ApprovalRequests/Steps/Decisions** (exists) — who approved what, with comments, already linked via `ApprovalRequestId`.

The `/chain` endpoint (#14) surfaces all three merged chronologically — "full transaction chain" per custody, one call.

### B.7 Worked example (exact rows)

Users: Chairman(C), CEO(E), Accountant(A). Projects: PA, PB, PC. (Balance line = `Assigned − SubAssigned − Spent − Returned = Available`.)

**Step 1 — Chairman assigns CEO 1000** → `POST /custody-assignments`
```
CustodyAssignments: #1 CUA-2026-0001 parent=NULL root=1 depth=0 type=User assignee=E
                     Assigned=1000 Sub=0 Spent=0 Ret=0 Avail=1000 Active created_by=C
CustodyEntries:      e1 (A#1, ASSIGN, 1000, +1000, by C)
Balances: #1: 1000
```
**Step 2 — CEO sub-assigns Accountant 1000** → `POST /custody-assignments/1/sub-assignments` (guard: #1 avail 1000 ≥ 1000 ✓)
```
#1: Sub=1000 → Avail=0 → Status=Exhausted (no open children? has child #2 → stays Active*)   *Exhausted only when no capacity AND children terminal → stays Active as a conduit
#2 CUA-2026-0002 parent=1 root=1 depth=1 type=User assignee=A Assigned=1000 Avail=1000 created_by=E
Entries: e2 (A#1, SUBASSIGN, 1000, −1000, cp=#2, by E); e3 (A#2, ASSIGN, 1000, +1000, cp=#1, by E)
Balances: #1: 0 | #2: 1000
```
**Steps 3–5 — Accountant earmarks PA 500, PB 200, PC 300** (three sub-assign calls; guards: 1000≥500 ✓, 500≥200 ✓, 300≥300 ✓)
```
#3 parent=2 type=Project project=PA Assigned=500 created_by=A (assignee=A: recorder)
#4 parent=2 type=Project project=PB Assigned=200
#5 parent=2 type=Project project=PC Assigned=300
#2: Sub=1000 → Avail=0
Entries: e4..e9 (three SUBASSIGN −, three ASSIGN + pairs)
Balances: #1: 0 | #2: 0 | #3: 500 | #4: 200 | #5: 300
```
**Step 6 — Expense 100 on PA** → create(Draft) → submit → approve → finalize (atomic: #3 avail 500 ≥ 100 ✓)
```
CustodyExpenses: x1 CUX-2026-0001 assignment=#3 amount=100 Status=Approved
#3: Spent=100 → Avail=400
Entries: e10 (A#3, EXPENSE, 100, −100, expense=x1, by approver)
CostEntries: (+1 row, Source=Custody, SourceId=x1 — posts to project PA actuals as today)
Balances: #1: 0 | #2: 0 | #3: 400 | #4: 200 | #5: 300
```
**Step 7 — Expense 50 on PA** → same flow
```
#3: Spent=150 → Avail=350       Balances: #1: 0 | #2: 0 | #3: 350 | #4: 200 | #5: 300
```
**(Your loophole-#11 scenario) — PA work done, 400 spent total, 100 left** → Accountant `POST /custody-assignments/3/returns {100}` → submits → **Accountant’s creator on #3 is A himself** — for project buckets the confirmer is the *parent node's* creator (E)… no: #3 was created by A, so A confirms his own bucket fold-back — the money returns to **#2 (A's node)**, so it is A recovering his own float: allowed directly. Returning from **#2 up to E** is the maker-checker case: A submits, **E confirms cash received**.
```
After PA return 100:  #3: Ret=100, Spent=400 → Avail=0 → Exhausted → (400+100==500) → Settled
                      #2: Sub=900 → Avail=100   (regained)
After A returns 100 to E (E confirms): #2: Ret=100 → Avail=0; #1 regains 100 → Avail=100
```

### B.8 Edge cases

| Scenario | Outcome |
|----------|---------|
| CEO assigns 600 to Acct-A then 500 to Acct-B from a 1000 custody | 2nd call hits the atomic guard: `1000−600 ≥ 500` false → **409 “Insufficient available balance (400 left)”**. Nothing written. |
| Accountant records 600 KD expense on Project A (500 allocated) | Soft check at create warns; hard atomic check at finalize: `500 ≥ 600` false → **409**, expense stays Submitted/Returned. Ledger untouched. |
| Chairman deletes CEO's account while custody active | `UsersController` guard → **400 “Raji holds active custody CUA-2026-0001 (…): transfer or settle first”**. Admin uses `/transfer` to move assignee → ledger `ADJUSTMENT` + AuditLog trail. Orphan report catches any legacy cases. |
| Two accountants assign from CEO's custody at the same millisecond | Both fire the single-statement conditional UPDATE; SQL Server serializes on the row lock; first wins, second gets rows=0 → **409 retry**. Balance can never double-spend. |
| Expense recorded, then its project bucket is cancelled | Cancel requires subtree `AmountSpent == 0` → **400** while any approved expense exists. Draft/rejected expenses don't block (they never moved money); they are auto-Cancelled with the node. |
| Back-dated expense | `TxnDate < today − BackdateGraceDays` → **400**; > today → **400**. |
| 333.333 KD assignment | Legal KD (3 fils-decimals) — allowed by default. Set AppSetting `Custody.AmountStep = 0.500` or `1.000` and it's **400 “Amount must be a multiple of …”**. |

### B.9 Migration from the current module

1. New tables + AuditLog columns in one EF migration (`CustodyHierarchy`). Old tables untouched.
2. Guarded seeder step `Backfill.CustodyHierarchy.v1`: each `CustodyAccount` → root `CustodyAssignment` (creator=CreatedById, assignee=holder, type=Project — they were per-project floats; Assigned=AmountIssued, Spent=AmountUtilized); each approved `CustodyTransaction` → `CustodyExpense` (Approved) + EXPENSE ledger row; replenishments → ASSIGN top-up ledger rows. Old tables then read-only (endpoints 410/hidden), kept for history. Prod data today: **1 account, 1 transaction** on prod — trivial migration; dev has 5/8/4.
3. SPA: `custody-assignments` module (tree view: indented like the WBS screen, `allowedActions`-driven buttons), keep `custody-transactions` history screen read-only during transition.
4. Permission mapping: root-create = `Custody.Create` (CFO/mgmt — matches your rule "custody created and assigned by CFO or higher"); sub-assign/read = new `CustodyAssignments.*`; expenses keep `CustodyTransactions.*` (rajifaraj already has these); returns-confirm = relationship-based (creator), no extra code needed.
5. Tests before deploy: harness already exists (`GRC.Tests`) — add `CustodyHierarchyTests` (balance guard, circular, concurrency via parallel finalize, cancel/settle/return, back-date, step validation) + the walkthrough of B.7 as an end-to-end test.

### B.10 Assumptions made (flag if wrong)

1. **KD 3-decimal money stays** (`decimal(18,3)`); “fractional” control = configurable step, not 2dp.
2. Root custody is **treasury-funded** (no upstream pool above the Chairman) — root creation limited by permission, not balance.
3. A **project bucket keeps the assigner as recorder** (Accountant splits to Project A and records expenses himself). If a project bucket should be assignable to a *different* recorder, type=Project + a different `AssigneeUserId` already supports it.
4. Expense approval stays on the existing ApprovalMatrix (`CustodyTransaction` DocType, PM step, over-budget routing) — the redesign changes *who can record where*, not *who approves*.
5. Returns need the **creator’s confirmation** (cash physically changes hands); no approval-matrix routing for returns v1.
6. Sibling isolation applies to **assignees only**; creators always see their whole subtree; super-admins see everything (existing ERP convention).
