# API_DOCUMENTATION.md — G&R Construction ERP V2.1

> API endpoints, request/response models, auth. Keep synchronized with the controllers in `src/GRC.Web/Controllers`.

_Last updated: 2026-07-14_

## Conventions
- **Base URL:** `/api/v1`. JSON in/out.
- **Auth:** `POST /api/v1/auth/login { userName, password }` → `{ accessToken, user }`. Send `Authorization: Bearer <token>` on all other calls. A `401` means the session expired (client logs out). `GET /auth/me` returns the current user + permissions.
- **Authorization:** endpoints are guarded by `[HasPermission("Module.Action")]` (e.g. `Clients.Create`). `Module.FullControl` ⊇ all actions; super-admin bypasses. Project-scoped reads return `NotFound` outside the caller's visible projects.
- **List envelope:** `GET /<resource>?q=&page=&pageSize=` → `{ data: [...], page, pageSize, total }`.
- **Document workflow** (routable docs): `POST /<resource>/{id}/submit` · `/approve` · `/reject` · `/return`. Approval is matrix-routed with absolute SoD (cannot approve own submission).

## Module endpoints (by area)
Each resource below supports CRUD (`GET /`, `GET /{id}`, `POST /`, `PUT /{id}`, `DELETE /{id}`) unless noted. See the controller for exact DTOs.

- **Auth/Platform:** `/auth/*`, `/users`, `/roles` (+ `/roles/{id}/permissions`), `/permissions`, `/departments`, `/designations`, `/number-sequences`, `/audit-logs`, `/company-profile`, `/notifications` (+ `/count`, `/{id}/read`, `/read-all`).
- **Sales:** `/clients` (+ `/{id}/overview`), `/inquiries`, `/site-surveys`, `/boqs` (+ `/{id}/revise`, `/{id}/revisions`), `/estimations`, `/quotations` (+ `/from-boq/{id}`, `/{id}/approve` → creates Project, `/revise`).
- **Item Library (master):** `/items` CRUD + `GET /items/search?q=` (type-ahead for the BOQ/Estimation/Quotation picker) + `GET /items/similar?name=` (duplicate detection). Line inputs across BOQ, Estimation, Quotation, **Change Orders, Material Requests, Purchase Orders, and Vendor Quotations** accept an optional `itemId` per line (the line keeps its own Description/Unit/Rate snapshot for per-doc override).
- **Project & finance:** `/projects` (+ `/{id}/financials`, `/cost-ledger`, `/members`, `/s-curve`, `/closeout-readiness`, `/complete`, `/close`), `/cost-codes`, `/budgets` (`/generate-from-boq`, **`/{id}/resync-from-boq`**, `/{id}/lines`, `/{id}/lock`), `/change-orders`, `/progress-updates`, `/project-tasks` (+ `/wbs`), `/milestones`.
- **Procurement/inventory:** `/material-requests`, `/rfqs` (+ `/comparison`, `/award/{vq}`), `/vendor-quotations`, `/purchase-orders`, `/goods-receipts` (+ `/receive-po/{id}`), `/vendor-invoices` (+ `/from-po/{id}`), `/vendor-payments`, `/vendors`, `/materials`, `/warehouses`, `/stock` (+ `/low-stock`), `/stock-transfers` (+ `/{id}/post`), `/consumption` (+ `/{id}/approve`).
- **Custody/billing:** `/custody-accounts` (+ `/{id}/replenish`), `/custody-transactions`, `/custody-replenishments`, `/expenses`, `/expense-categories`, `/invoices` (+ `/from-budget/{projectId}`), `/payments`, `/retention-releases`, `/advances`, `/contracts`.
- **Equipment:** `/equipment`, `/equipment-categories`, `/equipment-allocations` (+ `/{id}/return`), `/equipment-utilization`, `/fuel-logs`, `/maintenance-orders`, `/equipment-costs` (+ `/from-utilization`), `/equipment-requests`.
- **Field:** `/rfis` (+ `/{id}/answer`), `/daily-logs`, `/risks`, `/punch-items` (+ `/{id}/done`), `/documents`.
- **Documents / PDF engine** (all auth, return `application/pdf`, rendered by the one centralized engine): `GET /{quotations|boqs|purchase-orders|estimations|material-requests|change-orders|rfis|invoices|daily-logs|progress-updates}/{id}/pdf`, and `GET /projects/{id}/certificate?kind=completion|handover|warranty`. `GET /api/v1/verify?type=&id=&rev=` — **anonymous** QR-target verification page (HTML) showing the document's live number/revision/status (resolves Quotation/Boq/PurchaseOrder/Estimation/MaterialRequest/ChangeOrder/Rfi/Invoice/DailyLog/Progress/Project).
- **Workflow/analytics:** `/approvals` (+ `/count`, `/{id}`, `/{id}/decide`), `/approval-rules`, `/analytics/{portfolio|finance|procurement|equipment|ar-aging|ap-aging|cash-flow}`, `/dev-progress`.

## Mobile facade — `/api/mobile/v1` (Mobile App M1, 2026-07-14)
Transport adapters for the phone app over the SAME services/rules as `/api/v1` (see [MOBILE_APP_ARCHITECTURE.md](MOBILE_APP_ARCHITECTURE.md)). **Feature-gated:** the whole surface answers `404` until `MobileApi:Enabled=true` (dev on, prod dormant until go-live).

- **Auth** `/api/mobile/v1/auth/*` — `login`, `otp/verify`, `otp/resend`, `refresh`, `logout`, `me`, `change-password`, `forgot-password`. Differences vs web: refresh + trusted-device tokens travel in the **JSON body** (no cookies; app stores them in Keystore/Keychain); every login/otp-verify carries `deviceId` (install GUID) + `platform` (`android|ios`) + model/os/app versions; no Turnstile (compensated by device registration + OTP + the shared per-IP rate limits). `refresh` returns a rotated `refreshToken` the app must store; `409` = concurrent rotation, retry with the same token.
- **Devices** `/api/mobile/v1/devices` — `GET` my installs (`X-Device-Id` header marks `isCurrent`), `PUT current { deviceId, fcmToken?, appVersion? }` (mirrors the FCM token into `DeviceTokens` so the existing push pipeline targets phones), `POST {deviceId}/revoke` (kills that install's refresh-token chain + Remember-Me + push in one action). Admin: `GET /api/v1/mobile-devices` (Users.Read) + `POST /api/v1/mobile-devices/{id}/revoke` (Users.Edit).
- **Version gate** `GET /api/mobile/v1/version?platform=&current=` — **anonymous**, rate-limited; returns `{ latest, minSupported, forceUpdate, releaseNotes(+Ar), storeUrl, updateAvailable, updateRequired }` from the newest ACTIVE `MobileAppVersion` row per platform. Admin CRUD: `/api/v1/mobile-app-versions` (Settings.*; SPA System → Mobile App Versions).
- **Dashboard** `GET /api/mobile/v1/dashboard` — one-round-trip personal aggregate: pending approvals (engine `PendingForAsync` + top 5), my open requests, unread notifications, my projects (scope-filtered, top 5), my custody balances, my month-to-date expenses.
- **Business data:** the app calls the existing `/api/v1/*` endpoints directly with the Bearer token (approvals decide, projects, custody, expenses, documents upload, reports) — no proxies, no duplicated logic.
- **Offline idempotency:** `POST /api/v1/expenses` and `POST /api/v1/custody-expenses` accept optional `clientRequestId` (GUID ≤64); replaying the same id (same creator) returns the already-created row instead of double-creating.

## Localization impact — NONE
Arabic/RTL is a **frontend-only** capability (resource files + DOM translation). It adds **no endpoints** and changes no request/response model. API responses remain in the single stored language; the UI translates **labels** client-side. (Backend notification-text localization is a planned enhancement — see [KNOWN_ISSUES.md](KNOWN_ISSUES.md) L2.)
