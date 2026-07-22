# PERFORMANCE_REPORT — scalability & query review
_G&R Enterprise ERP V2.1 · QA 2026-07-12 · static analysis of EF Core query patterns + SPA render cost. Impact estimated at a realistic 3-year scale: ~50 projects, ~100k CostEntries, ~500k AuditLogs, ~300 vendors._

**Today (single project, <1k rows) everything is fast.** The concern is trajectory: several hot paths are O(all-rows) or O(n²) and will degrade as history accumulates. None are hard to fix; most are "push the GroupBy server-side" or "add an index / a Take()".

Severity = impact at 3-year scale.

---

## 🟠 HIGH — will hurt within the first year of real use

### P-1 · `UserActivityAsync` loads every AuditLog into memory — `ReportsController.cs:1590`
Default run (no date filter) does `await q.Select(...).ToListAsync()` over **all** AuditLogs with a UserId, then groups client-side. At 500k rows: multi-second query + hundreds of MB transient allocation per report open. → Server-side `GroupBy`; default to a bounded window (e.g. last 90 days).

### P-2 · AuditLogs has no index on `WhenUtc` or `UserId` — `AppDbContext.cs:321`
Only `(EntityType, EntityId)` is indexed; `AuditLog` has no nav property so EF made no FK index. Every date-ranged Activity feed, the `Contains(q)` leading-wildcard LIKE, the Activity Center Summary's **~13 sequential COUNTs**, and both new Governance reports full-scan 500k rows. → `HasIndex(WhenUtc)`, `HasIndex(UserId)`. **Highest ROI fix in this report** (one migration, touches every audit consumer). Also add a Notifications purge/archive job.

### P-3 · Report builders fetch all rows before the 2,000-row display cap — `ReportsController.cs:110`
`Preview` caps *display* but the builder already materialized everything; XLSX/PDF also load all rows. Unbounded at scale: cost-ledger, cost-center-transactions (~100k CostEntries w/ joins), custody-ledger, client/vendor-invoices, po-register, expenses, revenue, rfq-register, vendor-comparison, quotation-margins. Only audit-detail is capped (`Take(10000)`). → `Take(cap+1)` when previewing; stream/paginate exports.

### P-4 · RFQ comparison matrix calls the vendor-performance engine once per bidder — `RfqController.cs:343`
Each call = ~6 queries; 6 bidders = ~36 sequential round-trips on the hottest sourcing screen. The engine already accepts a vendor set. → one call with all vendor IDs (~6 queries total).

### P-5 (correctness+perf) · `ActivityController.Feed` & `NotificationsController` filter after pagination — `ActivityController.cs:110`, `NotificationsController.cs:58`
Category/priority filter applied **in-memory after Skip/Take**; `total` is the unfiltered count. With a filter active the pager lies and later pages drop/duplicate rows. Same class of bug in two places. → Filter in the query before paging; return the filtered count.

---

## 🟡 MEDIUM

- **P-6** `BudgetVsActualAsync` / `ProjectCostBreakdownAsync` fetch BudgetLine/PoLine/CostEntry **twice** at row level and group client-side (~200k rows/run at scale) + O(n²) `FirstOrDefault` map lookups inside Selects (`ReportsController.cs:261,802`). → server `GroupBy` + dictionary maps.
- **P-7** `VendorPerformanceEngine.ComputeAsync(null)` loads all invites/quotes/POs then `Where(...)` per vendor inside a foreach = O(vendors×rows); 300 vendors × 20k invites ≈ 6M scans/run (`VendorPerformanceEngine.cs:29`). → pre-group into dictionaries by VendorId.
- **P-8** `BudgetGuard.CheckAsync` runs on every money doc: loads full budget + 3 aggregate queries **per cost-center group** with `Contains(...)` IN-lists of hundreds of code ids (`BudgetGuard.cs:80`). Multi-center doc = 3N round-trips; >2100 params breaks on very large projects. → batch the aggregates.
- **P-9** `AnalyticsController.CashFlow` is O(months×rows) re-scanning lists with `.ToString("yyyy-MM")` inside `Where` — 36×30k ≈ 1M date-formats per Executive dashboard load (`AnalyticsController.cs:158`). → pre-group once.
- **P-10** Dashboard round-trips: Procurement ≈12, Equipment ≈11 sequential awaits on one DbContext (incl. awaits inside the response object) — both breach a >10 round-trip budget (`AnalyticsController.cs:211,272`). → combine counts/sums into grouped queries.
- **P-11** Equipment dashboard + equipment-utilization report materialize all EquipmentUtilization daily logs (~100k at scale) with no date bound (`AnalyticsController.cs:294`, `ReportsController.cs:1310`).
- **P-12** Arabic-only: the i18n MutationObserver re-walks every added subtree; a 2,000-row report ≈ 30k text nodes each running the 6-regex lookup + 4-attr `querySelectorAll("*")` → hundreds of ms of main-thread jank per render (`i18n.js:105`). English unaffected. → cache lookups; skip already-translated subtrees.

## 🟢 LOW
- Custody assignment list unpaged (`CustodyController.cs:93`); CSV export refetches `pageSize=100000`; deep-link fallback fetches `pageSize=1000`; `audit-detail` `users.FirstOrDefault` in a 10k Select (use the dict it already builds); Notification dedupe compares `nvarchar(max)` equality per notify.

---

## ✅ Already good
- `CostRiskAnalyzer` (grouped one-shot aggregates, 6-hour background cadence) — exemplary.
- `ProjectsController.CostLedger`, `BudgetGuard.FiguresAsync`, Notifications list, Approvals stamps — server-side GroupBy, paged, batched.
- Money-spine indexes present: `(ProjectId,Status)` on Invoice/PO/VendorInvoice, `(ProjectId,CostCodeId,CostType)` on CostEntry, custody child-table indexes.
- Frontend hygiene: server-paged lists (20/page), row-menu listeners removed on close, Chart.js destroyed before re-render, single `[data-nav]` delegate.

---

## Recommended order (highest ROI first)
1. **P-2** add AuditLog indexes (one migration, fixes many consumers).
2. **P-5** fix Feed/Notifications pagination (correctness, not just speed).
3. **P-1 / P-3** bound the report builders (default window + `Take(cap+1)` preview).
4. **P-4** batch the RFQ comparison engine call.
5. **P-6…P-11** server-side GroupBy on the heavy reports/dashboards as a hardening sprint.
