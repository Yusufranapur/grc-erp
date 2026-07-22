# G&R Enterprise — Mobile Application: Phase 1 Architecture & Development Roadmap

> **Status: DRAFT — awaiting review & approval. No code has been written.**
> Prepared 2026-07-14 from a full analysis of the live ERP codebase (`D:\New G&R\src`, prod `cms.mashayeikhconstruction.com`).
> Companion docs: [PROJECT_CONTEXT.md](PROJECT_CONTEXT.md) · [BUSINESS_LOGIC.md](BUSINESS_LOGIC.md) · [WORKFLOWS.md](WORKFLOWS.md) · [API_DOCUMENTATION.md](API_DOCUMENTATION.md)

---

## 0. Executive summary

The mobile app is designed as a **secure extension of the existing ERP**, not a separate product:

- **Same backend, same database, same rules.** The mobile app talks to the existing ASP.NET Core 9 API. A thin `/api/mobile/v1/*` facade is added inside `GRC.Web` that **delegates to the exact same application services** (`IApprovalEngine`, `IApprovalFinalizer`, `IProjectScope`, `IProjectFinancials`, `CustodyAccess`, `RefreshTokenService`, `LoginOtpService`, `FcmPushSender`, `DeepLinks`). **Zero business logic is duplicated.**
- **Same security model.** JWT with `perm` claims, the fail-closed permission policy, project-scope filtering, SoD, approval-limit checks, and the financial pre-approve gates all apply unchanged — because mobile requests execute the same code paths.
- **Same identity of a record.** Deep links reuse the existing `DeepLinks` registry (`#slug/{id}`); push notifications reuse the existing FCM pipeline and Firebase project (`gnr-enterprise`).
- **Only four genuinely new backend pieces** are required: (1) a mobile-transport variant of the refresh-token flow (body/secure-storage instead of the `grc_rt` SameSite-Strict cookie, which a native app cannot use), (2) a mobile device registry + session admin, (3) one aggregate dashboard endpoint, (4) the app-version/update framework.

**Recommended client stack: Flutter** (single codebase for Android + iOS, first-class RTL/Arabic, offline SQLite, mature `firebase_messaging`). Decision point for you in §14.

Everything below follows the standing rules: **all work on dev only; nothing touches prod without explicit approval; full logic, no UI shells; tested with a non-admin user (rajifaraj).**

---

## 1. Analysis of the existing ERP (what the mobile app builds on)

Facts verified in code, with the mobile-relevant consequence of each:

| # | Area | What exists today | Consequence for mobile |
|---|------|-------------------|------------------------|
| 1 | **User management** | `User` entity with `ApprovalManagerId`, `ApprovalLimit`, `MustChangePassword`, `EmailNotificationsEnabled`; dynamic roles (`Role`/`UserRole`/`RolePermission`); 228 generated permission keys (`{Module}.{Action}`, 38 modules × 6 actions); permissions baked into JWT as `perm` claims (re-login needed after changes) | Mobile gates screens on **permission claims, not role names** — identical to the web SPA's `filterMenu`. `/auth/me` refresh keeps permissions live. |
| 2 | **Approval matrix** | `ApprovalMatrixRule` (DocType × amount band × project, 1–3 role steps, escalation hours); **15 routable doc types**; single unified `POST /api/v1/approvals/{id}/decide` with `Action ∈ {Approve, Reject, Return, Delegate, Forward}`; SoD (no self-approval, no creator approval, no cross-step repeat), personal `ApprovalLimit`, delegation, Super-Admin bypass (audited), financial pre-approve gates (budget/custody-balance) returning 409 | The mobile Approval Center is a **thin client over 5 existing endpoints** — pending / count / detail / decide / my-requests. All governance is server-side already. Approvals must be **online-only** (decisions depend on live engine state). |
| 3 | **Notification engine** | `Notification` (Title, Body, `Link` = `#slug/{id}`, Type, IsRead, IsArchived, EmailEligible, PushedAtUtc); list/count/read/read-all/archive endpoints; category & priority derived from the link slug | Mobile Notification Center maps 1:1. The `Link` field is the deep-link payload — no schema change needed. |
| 4 | **Push (FCM)** | `DeviceToken` table + idempotent register/unregister endpoints; `FcmPushSender` (FirebaseAdmin, data-payload, dead-token pruning); `NotificationPushHostedService` polls every 30 s; Firebase project **gnr-enterprise**; `CompanyProfile.PushEnabled` flag | **Reuse as-is.** Mobile registers its FCM token through the same endpoint. Only additions: Android/iOS app registrations in the same Firebase project + APNs key, and platform-specific message config. |
| 5 | **Dashboards** | `/analytics/portfolio` (exec KPIs incl. pendingApprovals), `/analytics/finance` (incl. custody card), `/analytics/procurement`, `/analytics/equipment` — all `Reports.Read`, all project-scoped | Mobile dashboard composes these + approvals/count + notifications/count into **one aggregate call** (the only new read endpoint). |
| 6 | **Project module** | `/projects` list/detail + `/financials` (budget/committed/actual/EAC/billed), `/cost-ledger`, `/s-curve` (EVM), `/related`, members, milestones, WBS; `/cost-centers?projectId=` figures; scope = PM or `ProjectMember` row | Project screens are pure consumers. "My Projects" = the scoped list itself. |
| 7 | **RFQ module** | Dual-mode RFQ; `/rfqs/{id}/comparison` = full bid-levelling matrix (ranked vendors, badges, per-line lowest); award routes through the approval engine as `RfqAward` | Phase 1 = read-only RFQ list/detail/comparison + PO list/detail. Award decisions arrive via the Approval Center anyway. |
| 8 | **Procurement** | `/purchase-orders` (list/detail/pdf), vendor invoices, GRNs, vendor payments — full maker-checker | Phase 1 read-only PO views; GRN/receiving is a strong Phase 2 field feature. |
| 9 | **Custody module** | Relationship-scoped visibility (assignee/assigner/funded subtree); `/custody-assignments` + **`/{id}/breakdown`** (bank-statement ledger, expenses w/ approval history & documents, groupings); custody expenses (multi-line, BOQ-linkable) with submit/approve; top-up, returns, settle; atomic balance guards | The custody workspace maps directly to mobile: balance card + statement + record-expense + request-top-up. Server enforces every balance rule. |
| 10 | **Expense module** | `/expenses` CRUD + submit/approve/reject/void; receipts via `POST /documents/upload` (multipart, 50 MB cap, extension blocklist, `entityType="Expense"`) | Create → attach receipt (camera) → submit → track = existing endpoints only. This is also the primary **offline** candidate. |
| 11 | **Reporting** | 34-report catalog (`/reports` → key + filters + drill), `/{key}` JSON (2 000-row cap), `/{key}/pdf`, `/{key}/xlsx`; scheduled reports admin | Mobile renders a curated subset natively (cards/tables) and hands PDF/XLSX to the OS share sheet. |
| 12 | **Deep linking** | `DeepLinks` registry (~45 slugs, `#slug/{id}` everywhere: notifications, emails, PDFs); SPA hash router resolves via `openRecordById` | Mobile ships a **route map keyed on the same slugs**. Unmapped slugs fall back to an authenticated in-app WebView of the SPA — nothing is ever a dead end. |
| 13 | **Auth** | JWT (HMAC-SHA256, 60-min, claims `sub/unique_name/fullName/superadmin/role*/perm*/pwd_change_required`); refresh token = 7-day rotating, reuse-detection, **HttpOnly `grc_rt` cookie, SameSite=Strict, Path=/api/v1/auth**; email OTP + trusted devices (`grc_td` cookie, browser+OS-family bound); Turnstile (web widget); per-IP rate limits; force-password-change gate; Microsoft Entra OIDC | **The one real gap:** a native app can't use the cookie transport, and Turnstile + trusted-device cookies are browser-bound. §8 designs the mobile transport around the *same* `RefreshTokenService`/`LoginOtpService` — different envelope, identical rules. |
| 14 | **API conventions** | `api/v1/*`, Bearer JWT, ProblemDetails errors (400/403/404/409), `{data,page,pageSize,total}` paging, `RowVersion` optimistic concurrency, UTC ISO-8601 dates, English-only server strings (i18n is client-side EN/AR) | Mobile SDK layer implements these conventions once: error mapper, paging, RowVersion passthrough, UTC→display conversion, and bundles its own EN/AR dictionary (can seed from `wwwroot/i18n/ar.json` since keys are English strings). |

### Gaps the analysis exposed (all addressed in this design)

1. **No mobile refresh-token transport** — cookie is SameSite=Strict and path-scoped (§8.2).
2. **No device registry / mobile session admin** beyond FCM tokens and refresh-token rows (§8.4).
3. **No version-check API** — nothing exists; net-new (§12).
4. **Requested roles don't all exist**: seeded roles are Super Admin, Admin, Finance Manager, Accountant, Project Manager, Site Engineer, Viewer. **Director, General Manager, Procurement Officer, Employee are not seeded** — but RBAC is fully dynamic, so they are created in the Roles admin with permission sets (§7), no code change.
5. **Turnstile cannot run natively** — compensating controls defined (§8.3).
6. **No single dashboard aggregate** — mobile gets one composed endpoint (§6).

---

## 2. Mobile vs web-only functionality split

**Principle:** mobile is for *deciding, capturing, and monitoring in the field*. Heavy authoring, configuration, and admin stay on the web.

| Suitable for mobile (Phase 1) | Mobile later (Phase 2) | Stays web-only |
|---|---|---|
| Dashboard KPIs | Create/manage RFQs | Approval-matrix, roles & permission admin |
| Notification center + push | Goods receiving (GRN) at site | BOQ / Estimation / Quotation authoring |
| Approval center (approve/reject/return/delegate) | Daily logs, punch lists, RFIs full module | Invoice / SOV / retention billing |
| Project overview, progress, budget, cost centers, team, documents | Site survey capture (GPS/photos) | PDF template & branding config |
| Custody: balances, breakdown, record expense, receipts, top-up request | Timesheets, equipment ops | Company profile, SMTP, numbering, integrations |
| Expenses: create, receipt upload, submit, track | Vendor invoice capture (photo → AP) | Gantt/scheduling authoring, WBS editing |
| RFQ / vendor comparison / PO **views** | Offline site activities | Scheduled-reports admin, Activity Center, audit console |
| 4 curated mobile reports + PDF/XLSX share | Client/CRM workspace | User admin (create/reset/unlock) |

---

## 3. Deliverable 1 — Mobile architecture diagram

```mermaid
flowchart TB
    subgraph DEVICE["Mobile App (Flutter — Android & iOS)"]
        UI["Presentation<br/>screens · EN/AR + RTL · theming"]
        STATE["State management<br/>(Riverpod/Bloc)"]
        DOMAINM["Domain layer<br/>models · permission gate (perm claims)"]
        SDK["API client SDK<br/>Bearer JWT · silent refresh single-flight<br/>ProblemDetails mapper · RowVersion · paging"]
        SEC["Secure storage<br/>Keychain / Keystore:<br/>refresh token · trusted-device token"]
        DB["Offline store (SQLite)<br/>read cache + outbox queue"]
        PUSHC["FCM client<br/>token · foreground/background handlers"]
        DL["Deep-link router<br/>#slug/{id} → native screen<br/>fallback: in-app WebView (SPA)"]
        UI --> STATE --> DOMAINM --> SDK
        DOMAINM --> DB
        SDK --> SEC
        PUSHC --> DL --> UI
    end

    subgraph EDGE["Edge"]
        CF["Cloudflare Tunnel + TLS<br/>cms.mashayeikhconstruction.com"]
    end

    subgraph SERVER["Existing ERP — ASP.NET Core 9 (GRC.Web), IIS :8081"]
        subgraph MOBILEAPI["NEW: /api/mobile/v1/* (thin facade — no business logic)"]
            MAUTH["auth<br/>(body-token transport)"]
            MDASH["dashboard<br/>(aggregate)"]
            MVER["version"]
            MDEV["devices"]
            MPROXY["projects · approvals · notifications<br/>custody · expenses · reports<br/>(delegating controllers)"]
        end
        subgraph EXISTING["Existing, unchanged"]
            V1["/api/v1/* controllers"]
            ENGINE["IApprovalEngine + IApprovalFinalizer"]
            SCOPE["IProjectScope · SalesScope · CustodyAccess"]
            FIN["IProjectFinancials"]
            AUTHSVC["RefreshTokenService · LoginOtpService<br/>JwtTokenService · PasswordPolicy"]
            NOTIF["Notification engine<br/>NotificationEmailer · FcmPushSender (30s)"]
            DEEP["DeepLinks registry"]
            RBAC["PermissionHandler (fail-closed)<br/>PasswordChangeGate · rate limiter"]
        end
        MAUTH --> AUTHSVC
        MDASH --> V1 & SCOPE & FIN
        MPROXY --> V1
        V1 --> ENGINE & SCOPE & FIN & NOTIF
        MOBILEAPI -.-> RBAC
        V1 -.-> RBAC
    end

    SQL[("SQL Server<br/>GRC_ERP / GRC_ERP_Prod<br/>+ NEW: MobileDevice · MobileAppVersion")]
    FCM["Firebase Cloud Messaging<br/>project: gnr-enterprise<br/>(+ Android & iOS apps, APNs key)"]

    SDK -->|HTTPS + Bearer JWT| CF --> MOBILEAPI
    SERVER --> SQL
    NOTIF --> FCM --> PUSHC
```

**Layer rules (enforced in review):**

1. Mobile facade controllers may contain *transport adaptation only* (DTO shaping, aggregation, device bookkeeping). Any rule about money, status, scope, or eligibility must come from an injected existing service.
2. The app never sees a permission decision made client-side as authoritative — client gating is UX; the server policy (`PERM:*`, fail-closed fallback) is the gate, exactly as for the SPA.
3. All mobile traffic rides the existing public HTTPS edge — no new ports, no direct DB access.

---

## 4. Deliverable 2 — Mobile navigation flow

```mermaid
flowchart TD
    START([App launch]) --> VER{Version check<br/>/api/mobile/v1/version}
    VER -->|force update| BLOCK[Update-required screen → store]
    VER -->|ok / optional| SESS{Valid refresh token<br/>in secure storage?}
    SESS -->|yes| REFRESH[Silent refresh → JWT] --> HOME
    SESS -->|no| LOGIN[Login: username + password]
    LOGIN -->|requiresOtp| OTP[Email OTP screen<br/>+ Remember this device]
    LOGIN -->|mustChangePassword| FORCE[Force change-password screen]
    OTP --> FORCE
    OTP -->|verified| HOME
    FORCE -->|changed| HOME

    HOME[["Dashboard (Home tab)"]]
    subgraph TABS["Bottom navigation (permission-gated)"]
        HOME
        APPR[["Approvals"]]
        PROJ[["Projects"]]
        NOTIF[["Notifications"]]
        MORE[["More"]]
    end

    HOME -->|Pending Approvals card| APPR
    HOME -->|My Projects card| PROJ
    HOME -->|Custody card| CUST[Custody list]
    HOME -->|Expense card| EXP[My Expenses]

    APPR --> ADET[Approval detail<br/>doc summary + steps + history]
    ADET -->|Approve / Reject / Return / Delegate| DECIDE[POST decide → result + refresh]
    ADET -->|View source document| DL{Deep-link router}

    PROJ --> PDET[Project 360<br/>Overview · Progress · Budget ·<br/>Cost Centers · Team · Documents]

    CUST --> CDET[Custody workspace<br/>balance · statement · breakdown]
    CDET --> CEXP[Record custody expense<br/>+ receipt camera] --> SUBMITC[Submit → approval flow]
    CDET --> TOPUP[Request top-up]

    EXP --> ENEW[New expense + receipt] --> SUBMITE[Submit] --> TRACK[Track status<br/>my-requests / steps]

    NOTIF -->|tap item| DL
    DL -->|mapped slug| NATIVE[Native screen<br/>approvals·projects·custody·expenses·rfqs·pos]
    DL -->|unmapped slug| WEB[In-app WebView → SPA #slug/id]

    MORE --> RFQV[RFQs & comparison view]
    MORE --> POV[Purchase orders view]
    MORE --> REP[Reports: 4 mobile reports + share PDF/XLSX]
    MORE --> PROF[Profile · sessions & devices ·<br/>language EN/AR · logout]

    PUSH([Push notification tap]) --> DL
```

Navigation rules:

- **Bottom tabs:** Dashboard · Approvals (badge = `/approvals/count`) · Projects · Notifications (badge = `/notifications/count`) · More. A tab hides if the user lacks every permission behind it (same logic as the SPA menu: `{perm}.Read` or `{Module}.FullControl`; `superadmin` sees all).
- **Push/deep-link entry** always routes through the deep-link router, after ensuring an authenticated session (login first if needed, then continue to the target).
- **Force-update and force-password-change are blocking screens** — mirrors `PasswordChangeGateMiddleware` (the API will 403 everything else anyway).

---

## 5. Deliverable 3 — Screen list (Phase 1)

41 screens/sheets. "Gate" = permission that must be present (server enforces the same one).

### 5.1 Auth & shell (8)
| # | Screen | Gate | Notes |
|---|--------|------|-------|
| S01 | Splash + version check | — | Calls `/version`; blocks on force update |
| S02 | Login | — | Username/password; error states incl. lockout & 429 |
| S03 | Email OTP | — | Masked email, countdown, resend (limits from server), "remember this device" toggle |
| S04 | Force change password | — | Policy hints (min length, complexity); on success re-login |
| S05 | Forgot password | — | Sends reset email; generic response (no enumeration) |
| S06 | Update required / optional update dialog | — | Release notes from server |
| S07 | Onboarding permission prompts | — | Push permission, camera (contextual, not upfront) |
| S08 | Profile & settings | — | Me info, language EN/AR (+ RTL), sessions & trusted devices (revoke), app version, logout |

### 5.2 Dashboard (2)
| # | Screen | Gate | Data |
|---|--------|------|------|
| S10 | Dashboard | (composed) | Cards: Pending Approvals (count+top 3), Active Projects, My Projects, My Tasks (my-requests in flight + assigned milestones), Notifications, Expense summary (my month), Custody summary (my balances). Each card deep-links. Cards hide per permission. |
| S11 | Dashboard detail sheets | varies | Tap-through bottom sheets for each card |

### 5.3 Notification center (2)
| # | Screen | Gate | Notes |
|---|--------|------|-------|
| S15 | Notifications list | any authed | Filters: unread / category (Approval, Sales, Financial, Procurement, Equipment, Project, User); mark read / read-all / archive; infinite scroll |
| S16 | (behavior) tap → deep-link router | — | Marks read then navigates |

### 5.4 Approval center (4)
| # | Screen | Gate | Notes |
|---|--------|------|-------|
| S20 | Pending approvals | any authed | Server already filters to eligibility; shows doc type, no, amount (KD 3dp), project, submitter, step x/y, age |
| S21 | Approval detail | `CanViewAsync` | Document summary (type-specific panel for all 15 doc types), amount, steps timeline, full decision history, link to source record |
| S22 | Decide sheet | server SoD/limit | Approve / Reject / **Return for correction** / Delegate (user picker) — comment box (required for reject/return); handles 403 (SoD/limit), 409 (budget/custody gate) with the server's ProblemDetails message verbatim |
| S23 | My requests | any authed | Submitted-by-me with live step status; withdraw (pre-first-approval); remind (1-h cooldown → 429 handling) |

### 5.5 Projects (6)
| # | Screen | Gate | Notes |
|---|--------|------|-------|
| S30 | Projects list | Projects.Read | Scoped automatically; search + status filter |
| S31 | Project overview | Projects.Read | Header (client, PM, dates, status, contract), physical/financial progress, related-records chips |
| S32 | Budget & financials | Projects.Read | Budget/Committed/Actual/EAC, pending exposure, billed/received/outstanding, retention; cost-ledger table |
| S33 | Cost centers | Budgets.Read | Allocated/Committed/Consumed/Available per center |
| S34 | Team members | Projects.Read | Members + role-on-project; call/email actions |
| S35 | Project documents | Documents.Read | List + preview/download; upload (camera/file) via `/documents/upload` |

### 5.6 Custody (5)
| # | Screen | Gate | Notes |
|---|--------|------|-------|
| S40 | My custody list | Custody.Read | Assigned/issued-by-me; status chips; available balance prominent |
| S41 | Custody workspace | Custody.Read | Header (holder, funder, scope projects, initial/top-ups/spent/returned/remaining) + bank-statement ledger with running balance |
| S42 | Spending breakdown | Custody.Read | By category / project / cost center / BOQ item (from `/breakdown`) |
| S43 | Record custody expense | Custody.Read (+server line validation) | Category, vendor, date, description; multi-line split (project, cost code, cost type, BOQ item, amount); receipt photos; save draft → submit |
| S44 | Request top-up / declare return | Custody.Create / Read | Top-up amount + justification; return declaration (funder approves) |

### 5.7 Expenses (4)
| # | Screen | Gate | Notes |
|---|--------|------|-------|
| S50 | My expenses | Expenses.Read | Filter status/date/project; monthly total header |
| S51 | New/edit expense | Expenses.Create/Edit | Project (scoped picker), category, cost code + type, amount, date; RowVersion on edit |
| S52 | Receipt capture | Documents.Create | Camera + gallery, client-side compression (target ≤ 2 MB/photo, cap 50 MB), multi-receipt |
| S53 | Expense detail / track | Expenses.Read | Status, approval steps + history, receipts gallery; submit / withdraw; void reason display |

### 5.8 Procurement views (4)
| # | Screen | Gate | Notes |
|---|--------|------|-------|
| S60 | RFQ list | Procurement.Read | Mode chip (Tender/Project), status |
| S61 | RFQ detail | Procurement.Read | Lines, vendors invited, clarifications (read) |
| S62 | Vendor comparison | Procurement.Read | Mobile rendering of the levelling matrix: ranked vendor cards (landed total, delivery, warranty, rating, badges) + per-line lowest highlighting |
| S63 | PO list + detail | Procurement.Read | Header/lines/status; open PDF (`/pdf`) in viewer/share |

### 5.9 Reports (2)
| # | Screen | Gate | Notes |
|---|--------|------|-------|
| S70 | Mobile reports home | Reports.Read | 4 curated reports: **Project Summary** (`project-summary`), **Custody Summary** (`custody-summary`), **Expense Summary** (`expenses`), **Approval Analytics** (`approval-analytics`) — with the standard filters (project, from/to, status) |
| S71 | Report viewer | Reports.Read | Native cards/table (JSON run, 2 000-row cap noted); Share as PDF/XLSX via existing export endpoints + OS share sheet |

### 5.10 System (4)
| # | Screen | Gate | Notes |
|---|--------|------|-------|
| S80 | In-app WebView | session | Authenticated fallback for unmapped deep links (loads SPA at `#slug/{id}`) |
| S81 | Offline queue / sync center | — | Pending outbox items, retry/discard, last-sync time |
| S82 | Error / empty / no-access states | — | Consistent 403/404/409/offline components |
| S83 | About / diagnostics | — | Version, device id, connectivity test to `/health` |

---

## 6. Deliverable 4 — API mapping

### 6.1 Mapping table

Legend: **REUSE** = delegates to existing endpoint/service unchanged · **COMPOSE** = new thin aggregate over existing services · **NEW** = net-new (no ERP equivalent).

| Mobile endpoint | Kind | Backed by (existing) |
|---|---|---|
| **`/api/mobile/v1/auth`** | | |
| `POST login` | REUSE± | Same checks/order as `AuthController.Login` (lockout, decoy hash, OTP challenge, audit) via shared service; **Turnstile replaced by mobile controls (§8.3); tokens returned in body** |
| `POST otp/verify` · `POST otp/resend` | REUSE± | `LoginOtpService` unchanged; on verify + rememberDevice → trusted-device token in **body** (stored in Keystore/Keychain), not `grc_td` cookie |
| `POST refresh` · `POST logout` | REUSE± | `RefreshTokenService.RotateAsync/RevokeAsync` unchanged (rotation, reuse-detection, family revoke, 409 retry); token in request body |
| `GET me` | REUSE | Same payload as `/api/v1/auth/me` (+ mobile additions: pwd-change flag, feature flags) |
| `POST change-password` · `POST forgot-password` · `POST reset-password` | REUSE | Existing services (policy, history, revocation cascade) |
| `GET sessions` · trusted-devices list/revoke | REUSE | `ListSessionsAsync`, trusted-device endpoints |
| **`/api/mobile/v1/devices`** | | |
| `POST register` / `DELETE {deviceId}` | NEW | `MobileDevice` registry (§8.4); links FCM token via existing `/notifications/device-token` semantics |
| **`/api/mobile/v1/dashboard`** | | |
| `GET` | COMPOSE | One call returning: `approvals/count`, portfolio KPIs subset (`AnalyticsController` logic, scoped), my projects (top N from scoped `/projects`), my open requests (`approvals/my-requests`), `notifications/count`, my expense month-to-date (`/expenses?createdById=me`), my custody balances (`CustodyAccess` visible set). Server-side parallel queries; one round-trip on mobile networks |
| **`/api/mobile/v1/projects`** | | |
| `GET` · `GET {id}` | REUSE | `/api/v1/projects` (scoped list, detail) |
| `GET {id}/financials` · `{id}/cost-ledger` · `{id}/members` | REUSE | Same endpoints |
| `GET {id}/cost-centers` | REUSE | `/api/v1/cost-centers?projectId=` |
| `GET {id}/documents` | REUSE | `/api/v1/documents?projectId=` |
| **`/api/mobile/v1/approvals`** | | |
| `GET pending` · `GET count` · `GET my-requests` · `GET {id}` | REUSE | `ApprovalsController` verbatim |
| `POST {id}/decide` · `{id}/withdraw` · `{id}/remind` | REUSE | Same engine calls — SoD, limits, pre-approve gates, IP/UA capture all apply (mobile UA identifies app+device) |
| **`/api/mobile/v1/notifications`** | | |
| `GET` · `GET count` · `POST {id}/read` · `read-all` · `{id}/archive` | REUSE | `NotificationsController` verbatim |
| `POST push-token` / `DELETE` | REUSE | `/api/v1/notifications/device-token` (idempotent by token) |
| **`/api/mobile/v1/custody`** | | |
| `GET assignments` · `GET {id}` · `GET {id}/breakdown` | REUSE | `CustodyAssignmentsController` (relationship scoping intact) |
| `POST expenses` · `PUT` · `POST {id}/submit` | REUSE | `CustodyExpensesController` (line validation, scope, earmarks) |
| `POST {id}/topup-request` · returns | REUSE | Top-up / `CustodyReturnsController` |
| **`/api/mobile/v1/expenses`** | | |
| `GET` · `POST` · `PUT {id}` · `POST {id}/submit` | REUSE | `ExpensesController` (+ optional `clientRequestId` idempotency for offline replay, §11) |
| `POST {id}/receipts` | REUSE | `/api/v1/documents/upload` multipart with `entityType=Expense` (50 MB cap, blocklist) |
| **`/api/mobile/v1/reports`** | | |
| `GET catalog` | REUSE± | `/api/v1/reports` filtered to the mobile-curated keys |
| `GET {key}` · `{key}/pdf` · `{key}/xlsx` | REUSE | `ReportsController` verbatim |
| **`/api/mobile/v1/version`** | | |
| `GET` (anonymous) | NEW | `MobileAppVersion` table (§12) |

### 6.2 Implementation approach (no logic duplication — enforced by design)

- The facade controllers live in `GRC.Web/Controllers/Mobile/` and **inject the same services** the v1 controllers use. Where a v1 endpoint is already perfect, the mobile controller is ~10 lines: authorize attribute + call shared query/mapper. Shared DTO mappers are extracted (not copied) where both v1 and mobile need them.
- **Why a facade at all** (vs. pointing the app straight at `/api/v1`): (a) auth transport differences are cleanly isolated; (b) one place for mobile response shaping/versioning so future server changes don't break deployed apps; (c) one place for mobile rate-limit partitions, device checks, and app-version headers; (d) the dashboard aggregate and device/version endpoints need a home anyway. The facade is *allowed to be boring* — that's the point.
- Mobile requests carry headers `X-App-Version`, `X-Device-Id`, `X-Platform` — logged into the existing audit context (UA string), used by the version gate.

---

## 7. Deliverable 5 — Role matrix

**How gating actually works:** the app never checks role names. It checks **permission claims** (`{Module}.{Action}` / `{Module}.FullControl` / `superadmin`) — identical to the web. The matrix below is therefore a **provisioning plan**: which permission sets to configure for each role in the existing Roles admin.

**Action required (admin task, no code):** create **Director, General Manager, Procurement Officer, Employee** roles in Roles admin. Existing seeded roles cover the rest (Super Admin, Finance Manager, Accountant, Project Manager, Site Engineer; "Admin" and "Viewer" also exist).

Legend: ✅ full module access on mobile · A = can approve (Approve) · C = create/submit (Create/Edit) · R = read-only · — = hidden. *(All project-scoped users see only their assigned projects — enforced server-side.)*

| Mobile module (gate) | Super Admin | Director | General Manager | Project Manager | Site Engineer | Procurement Officer | Finance Manager | Accountant | Employee |
|---|---|---|---|---|---|---|---|---|---|
| Dashboard (composed) | ✅ | ✅ portfolio | ✅ portfolio | ✅ my projects | ✅ my projects | ✅ procurement | ✅ finance | ✅ finance-R | ✅ personal |
| Notifications (any authed) | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| Approval center (eligibility via engine) | A (bypass, audited) | A | A | A | — | A (procurement docs) | A | — | — |
| Projects (`Projects.Read`, scope) | ✅ all | ✅ all* | ✅ all* | ✅ mine | R mine | R mine | R all* | R | — |
| Budget/financials (`Budgets.Read`) | ✅ | R | R | R mine | — | — | R | R | — |
| Custody (`Custody.*`, relationship-scoped) | ✅ | R | R | C mine | C mine | C mine | ✅ + A | R | C mine |
| Expenses (`Expenses.*`) | ✅ | R | R | C + A(band) | C | C | A | C/R | C own |
| RFQ/PO views (`Procurement.Read`) | ✅ | R | R | R mine | R mine | ✅ | R | R | — |
| Reports (`Reports.Read`) | ✅ all | ✅ | ✅ | mine | mine | procurement | ✅ | ✅ | — |
| Documents upload (`Documents.Create`) | ✅ | — | — | ✅ | ✅ | ✅ | ✅ | ✅ | receipts only |
| Web-only admin | web | — | — | — | — | — | — | — | — |

\* "all projects" requires `Projects.FullControl` (that's what makes Director/GM cross-project without super-admin), per `ProjectScope.IsAdmin`.

Notes:
- **Approval eligibility is not a permission** — it comes from the approval matrix (role steps), delegation, and `ApprovalLimit`. The Approval tab shows whatever `/approvals/pending` returns; the matrix rows above just set expectations per persona.
- Employee = minimal set: `Expenses.Read/Create`, `Custody.Read`, `Documents.Create/Read`. No Projects.Read → project picker in expense form uses their membership-scoped list (empty unless assigned; assign Employees as `ProjectMember` where relevant).

---

## 8. Deliverable 6 — Security design

### 8.1 Principles

1. **One security engine.** Mobile never gets a parallel rule set: same JWT issuer/claims, same `PermissionHandler`, same scoping services, same SoD/limits, same audit trail (every decision keeps capturing IP + UA — the mobile UA string is `GRC-Mobile/{version} ({platform}; {model}; {deviceId-prefix})`).
2. **Tokens degrade safely.** Access token 60 min in memory only; refresh token 7-day rotating in hardware-backed secure storage; reuse detection revokes the whole family (existing behavior).
3. **Everything revocable from the web admin**: sessions (refresh-token rows), trusted devices, mobile devices, FCM tokens.

### 8.2 Mobile auth flows (delta from web = transport only)

**Login:**
```
POST /api/mobile/v1/auth/login  { username, password, deviceId, deviceInfo }
 ├─ same order as web: rate limit → status checks → decoy-hash timing → password → lockout counters → audit
 ├─ OTP enabled & device not trusted → 200 { requiresOtp, challengeToken, maskedEmail, resendsLeft }
 └─ success → 200 { accessToken, refreshToken, expiresUtc, mustChangePassword, user{roles, permissions} }
```
- `refreshToken` returned **in the body** (mobile-only endpoints) and stored in Keychain (iOS) / EncryptedSharedPreferences+Keystore (Android). The web keeps its cookie flow untouched.
- `RefreshTokenService` is reused exactly: SHA-256-hashed storage, `MaxSessionsPerUser` cap, rotation with atomic winner, reuse-detection → family revoke, revoke on password change/reset/disable.
- OTP verify with `rememberDevice=true` returns a **trusted-device token in the body**; stored in secure storage; presented on later logins as `trustedDeviceToken`. Reuses the `TrustedDevice` table; the device-name binding check compares the app-device identity instead of browser family. Password change/reset revokes them (existing cascade).
- `MustChangePassword` → the existing gate middleware blocks everything but the allow-list; app shows S04.
- Microsoft Entra sign-in: **Phase 2** (system browser + PKCE against the existing `/auth/microsoft` flow with a mobile redirect handoff; the single-use exchange-code pattern already fits).

**Silent refresh:** single-flight on 401 (mirror of `app.js`), replay original request once; on refresh 409 (concurrent rotation) retry once; on 401/family-revoked → hard logout to S02.

### 8.3 CAPTCHA stance (Turnstile)

Cloudflare Turnstile is a browser widget with no supported native SDK. Options considered: (a) render the widget in an invisible WebView — brittle, poor UX; (b) skip on mobile. **Recommendation: (b) with compensating controls**, which are already stronger than the web's anonymous surface:

- Mobile login requires a **registered device id** in the payload; unknown device + OTP enabled ⇒ email OTP always challenges (this is the real bot-stopper).
- Existing per-IP rate limits (login 30/min, OTP 20/min) + per-account lockout (5 fails → 15 min) apply unchanged; add a **per-deviceId rate-limit partition** on the mobile login route.
- The decoy-hash anti-enumeration and generic 401s apply unchanged.
- The mobile login endpoint is separate, so the web's Turnstile threshold logic stays exactly as deployed.

### 8.4 Device registration & session management

New entity **`MobileDevice`** (Domain → migration): `DeviceId (GUID, client-generated once)`, `UserId`, `Platform (ios/android)`, `Model`, `OsVersion`, `AppVersion`, `FcmToken?`, `FirstSeenUtc`, `LastSeenUtc`, `RevokedAtUtc?`, `RevokedReason?`.

- Registered at first login; `LastSeenUtc`/`AppVersion` refreshed on refresh-token rotation.
- **Revoking a device** (user in S08, or admin in the web Users screen alongside the existing `/users/{id}/sessions` + `/revoke-sessions`) revokes its refresh tokens + trusted-device token + FCM token → next API call logs it out.
- Admin visibility: extend the existing user-sessions admin with a devices panel (web, `crud.js` pattern).

### 8.5 Client-side hardening

- No tokens, PII, or amounts in logs; crash reporting scrubbed.
- Offline cache (SQLite) encrypted (SQLCipher / OS file encryption) — it will contain financial figures.
- Screenshot obscuring on the app switcher for financial screens (standard flag), root/jailbreak **detection = warn + audit** (not block) — decision point §14.
- Certificate handling: standard TLS via Cloudflare; certificate pinning **deferred** (Cloudflare rotates certs; pin only if we later move to a dedicated cert) — decision point §14.
- Biometric unlock (FaceID/fingerprint) to open the app when a valid refresh token exists — convenience gate in front of secure storage, not a replacement for server auth.

### 8.6 Threat checklist (mobile-specific)

| Threat | Control |
|---|---|
| Stolen phone | Biometric/app lock + 60-min JWT + remote device revoke + trusted-device revoke |
| Token theft from device backup | Keystore/Keychain non-exportable storage; refresh reuse-detection kills cloned families |
| Replay of captured requests | TLS everywhere; JWT expiry; idempotency keys on offline replays |
| Malicious deep link (phishing into app) | Router accepts only registry slugs + numeric ids; WebView fallback restricted to the app's own origin |
| Rooted device data extraction | Encrypted cache; minimal data-at-rest; warn+audit posture |
| Brute force via mobile endpoint | Per-IP + per-device rate limits, lockout, OTP on untrusted devices |
| Off-store tampered APK | Signed releases; Play integrity / App Attest **Phase 2** |

---

## 9. Deliverable 7 — Push notification design

**Reuse the entire existing pipeline** — one new consumer, two config additions:

```mermaid
sequenceDiagram
    participant E as ERP event (engine/interceptor/reminders)
    participant N as Notification row (Link=#slug/id, EmailEligible)
    participant P as NotificationPushHostedService (30s)
    participant F as FcmPushSender (gnr-enterprise)
    participant D as Device (Android/iOS)
    E->>N: create (existing, unchanged)
    P->>N: sweep PushedAtUtc==null & EmailEligible
    P->>F: PushToUserAsync(userId, title, body, link)
    F->>D: data payload {title, body, url} to ALL DeviceTokens (web + mobile)
    D->>D: notification shown (native handler)
    D->>D: tap → deep-link router → native screen
```

- **Token registration:** the app calls the same idempotent `device-token` endpoint; `DeviceToken.DeviceName` becomes e.g. "iPhone 15 · iOS 18" (parsed from the mobile UA). Token removed on logout and device revoke.
- **Sender change (small):** `FcmPushSender` currently sends `WebpushConfig` only. Add `Android = { Priority = High, Notification/Data channel }` and `Apns = { aps: { alert, sound, badge, content-available } }` blocks to the same message so all three platforms render correctly. Badge count = `/approvals/count` + `/notifications/count` (sent in data; app sets badge).
- **Firebase console (user action at M5):** add Android app (package id) + iOS app (bundle id) to project `gnr-enterprise`; upload APNs auth key (requires Apple Developer account); download `google-services.json` / `GoogleService-Info.plist`. Server credentials (`fcm-service-account.json`) unchanged.
- **What pushes (unchanged policy):** approval-needed (to the designated approval manager), delegated approvals, decision notices (approved/rejected/returned), custody notices, escalations, alerts — i.e., exactly the `EmailEligible` set. In-app-only copies stay in-app. Per-category mobile mute preferences = **Phase 2**.
- **Requested categories map:** Approvals ✅ (engine) · RFQs ✅ (RFQ notices route as approvals/clarifications) · Expenses ✅ (decision notices) · Custody ✅ (top-up/spent/void/settle/reminders) · Project updates ✅ (interceptor status notices) · System alerts ✅ (lockouts, escalations).

---

## 10. Deep linking (mobile side of the existing framework)

- **Source of truth stays `DeepLinks.cs`.** The app ships `DeepLinkMap`: slug → native screen for Phase 1 slugs (`approvals`, `projects`, `custody`, `expenses`, `notifications`, `rfqs`, `purchase-orders`, `quotations` [read via approval detail], `material-requests` [approval detail]). The map is data, not logic — adding Phase 2 slugs is config.
- **Resolution flow** (mirrors the SPA's `openRecordById`): parse `#slug/{id}` from the push `url` / notification `Link` → if mapped, fetch the record (`GET {endpoint}/{id}`); 404/403 → "Record not found or no access" toast (never leaks existence — same as web). If unmapped → **in-app authenticated WebView** at `{PublicBaseUrl}/#slug/{id}` so every link in every notification/email always opens *something* useful.
- **OS-level links (Phase 2):** Android App Links / iOS Universal Links on `cms.mashayeikhconstruction.com` so links in ERP *emails* open the app directly. Phase 1 handles push-taps and in-app navigation only (email links keep opening the web SPA, which is correct behavior).
- Notification → approval special case: `#approvals/{requestId}` opens S21 directly (the id is the approval request id, as in the SPA's `viewTrail`).

---

## 11. Deliverable 8 — Offline strategy & sync architecture

### 11.1 Module classification

| Mode | Modules | Rationale |
|---|---|---|
| **Offline-capable (read cache + write outbox)** | Expense entry, receipt capture, custody expense entry, project notes* | Field capture must never lose data; creates are safe to queue |
| **Read-cache only (view stale, act online)** | Dashboard, projects, custody balances/statement, notifications list, RFQ/PO views, reports last-run | Useful on site with bad signal; clearly stamped "as of HH:mm" |
| **Online-only (hard requirement)** | **All approval decisions**, submits, top-up requests, withdraw/remind, login/OTP | Decisions depend on live engine state (eligibility, SoD, budget & custody-balance gates, RowVersion). Queuing a decision offline would fake a result the engine might reject. |

\* "Project notes" has no dedicated ERP entity — Phase 1 implements it as a queued **document upload** (note text/photo attached to the project via `/documents`); a first-class site-activities/daily-log offline module is Phase 2.

### 11.2 Sync architecture

```mermaid
flowchart LR
    subgraph APP["Device"]
        UI2[UI] --> REPO[Repository layer]
        REPO -->|read| CACHE[(SQLite read cache<br/>TTL + etag-style stamps)]
        REPO -->|write offline| OUTBOX[(Outbox queue<br/>op · payload · clientRequestId · files)]
        SYNC[Sync engine<br/>connectivity-triggered + foreground timer]
    end
    CACHE <-->|refresh on open + pull-to-refresh| API2[/api/mobile/v1/*/]
    OUTBOX -->|FIFO replay w/ backoff| SYNC --> API2
```

Rules:

1. **Reads:** cache-then-network. Every cached screen shows a staleness stamp; pull-to-refresh forces network. Cache is per-user, wiped on logout/device revoke.
2. **Writes:** an outbox row = `{operation, payloadJson, clientRequestId (GUID), attachments[], createdAt, attempts, lastError}`. Replayed FIFO per entity when connectivity returns.
3. **Idempotency (small server addition):** mobile create endpoints accept `clientRequestId`; server stores it on the row (nullable column on Expense/CustodyExpense or a small `MobileRequestLog` table) and returns the existing record on duplicate — replays after a lost response can't double-create. This is the **only schema-adjacent change** offline requires.
4. **Receipts chain:** create expense (queued) → on success, upload each receipt (multipart, compressed) referencing the returned id → only then offer Submit (online). Partial-failure states visible in S81 with per-item retry.
5. **Conflicts:** offline *edits* carry the cached `RowVersion`; a 409 on replay is surfaced as "changed on server — review & retry" (server copy shown side-by-side). Creates can't conflict. **No offline edits to approved/submitted docs** — the server would refuse anyway (submitted-locks).
6. **Sanity window:** outbox items older than 7 days require explicit user confirmation before replay (stale project/cost-code pickers).

---

## 12. App update framework

- **New entity `MobileAppVersion`**: `Platform (ios/android)`, `LatestVersion`, `MinSupportedVersion`, `ForceUpdate (bool)`, `ReleaseNotes`, `ReleaseNotesAr`, `StoreUrl`, `IsActive`, `PublishedAtUtc`.
- **`GET /api/mobile/v1/version?platform=android&current=1.2.0`** `[AllowAnonymous]` (like `/health`; rate-limited): returns `{ latest, minSupported, forceUpdate, releaseNotes, storeUrl, updateRequired, updateAvailable }`. Called on app launch and on foreground-resume (throttled). `current < minSupported` (semver compare) → blocking S06; else optional-update banner.
- Additionally, every mobile API response can carry an `X-Min-App-Version` header; the SDK checks it so a force-update also catches long-running sessions — the facade makes this a one-line middleware.
- **Managed from the ERP Admin Panel**: new "Mobile App Versions" screen following the exact `ReportSchedules` pattern — entity + migration, REST controller gated `Settings.Edit` (module already exists), declarative `crud.js` registration + System-menu entry. Release procedure: publish build to store/track first, then flip the version row.

---

## 13. Deliverable 9 — Development roadmap

All development on **dev** (`:5050`, `GRC_ERP`); nothing deploys to prod without your per-change approval (standing rule). Backend changes are additive (2 new tables + nullable idempotency column) — no changes to existing endpoints, so the web SPA is untouched. Estimates assume the current working setup (you + Claude), full-time equivalent weeks.

| Milestone | Scope | Exit criteria | Est. |
|---|---|---|---|
| **M0 — Approval of this document** | Review; decide §14 decision points | Signed-off architecture | — |
| **M1 — Backend mobile foundation** | `/api/mobile/v1/auth` (body-token transport reusing existing services) · `MobileDevice` registry + admin panel · `/version` + `MobileAppVersion` admin · dashboard aggregate · mobile rate-limit partitions · `clientRequestId` idempotency | Postman/integration tests green incl. **rajifaraj** (non-admin) flows: login+OTP, refresh rotation+reuse-detection, device revoke kills session; 2 EF migrations on dev | ~1.5 wk |
| **M2 — App skeleton** | Flutter project, flavors (dev/prod), design system (G&R brand #2E7BF6/#0A2540), EN/AR + RTL, secure storage, API SDK (auth, ProblemDetails mapper, paging, RowVersion), navigation shell + permission gating, S01–S08 | Login → OTP → forced-password-change → dashboard shell on Android + iOS simulators against dev | ~2 wk |
| **M3 — Decide & know (core value)** | Dashboard (S10–S11) · Notification center (S15–S16) · **Approval center (S20–S23)** with all 15 doc-type summary panels · deep-link router + WebView fallback | rajifaraj + an approver role complete a real approve/reject/return round-trip from the phone; SoD/limit/409 paths verified | ~2.5 wk |
| **M4 — Field capture** | Projects (S30–S35) · Custody (S40–S44) · Expenses + receipts (S50–S53) with camera & compression | End-to-end on dev: create expense w/ receipts → submit → approve on web → status visible on phone; custody expense against real breakdown | ~2.5 wk |
| **M5 — Views, reports, push** | RFQ/PO views (S60–S63) · reports (S70–S71) · FCM: Firebase app registrations (user action: Apple Dev account + APNs key), sender Android/APNs blocks, badge counts, push-tap deep links | Push received on physical Android + iOS devices from a real dev approval event, tap lands on the approval | ~1.5 wk |
| **M6 — Offline + hardening + UAT** | Outbox sync engine + S81 · read caches · biometric lock · error/empty states polish · security pass (per SECURITY standing practice) · UAT script with pilot users · store submission prep (or MDM/internal distribution) | Airplane-mode capture test passes; UAT sign-off; release candidate builds signed | ~2 wk |
| **Prod go-live** | Your explicit approval: deploy backend (migrations 63+), flip `MobileAppVersion` row, distribute app | First real approval decided from the field | — |

**Total: ~12 working weeks** to a production-ready Phase 1. Sequencing rationale: backend first (M1) unblocks everything; approvals before capture (M3 < M4) because approvals deliver the most daily value to managers; push late (M5) because it needs store/dev-account prerequisites that can run in parallel.

Risks & mitigations:
- **Apple Developer enrollment lead time** (D-U-N-S for org accounts can take weeks) → start enrollment at M0, not M5.
- **Dev/prod code coupling** — per the site-survey lesson (full-publish carries all dev code), backend M1 work must be **complete and approved before any other prod deploy happens**, or kept behind `MobileApi:Enabled=false` config flag so an unrelated prod publish ships it dormant. The flag is the plan of record.
- **Store review delays** (Apple 1–3 days typical, occasionally longer) → buffer inside M6; internal-distribution fallback (TestFlight/MDM) for the pilot.

---

## 14. Decision points for you (before M1 starts)

1. **Client framework — recommendation: Flutter.** Single codebase, excellent RTL/Arabic, SQLite offline, mature FCM plugin, fast UI iteration. Alternatives: React Native (equally viable, JS ecosystem), .NET MAUI (matches the C# stack but weaker ecosystem/community for this app shape). Say the word if you prefer MAUI for stack uniformity.
2. **Distribution:** public stores (Google Play + App Store), or internal-only (Play private track + Apple Business Manager/TestFlight)? Internal-only fits an ERP; still requires the Apple Developer account.
3. **Apple Developer account:** enroll as the company (needed for APNs + any iOS distribution). Should start immediately after approval.
4. **Turnstile-on-mobile stance:** accept the §8.3 recommendation (skip widget, compensate with device registration + OTP + rate limits)?
5. **Rooted/jailbroken devices:** warn-and-audit (recommended) or hard-block?
6. **Display timezone:** device-local (SPA parity) or fixed Kuwait UTC+3 (printed-document parity)? Recommendation: device-local, with document screens noting the Kuwait timestamp where it matters.
7. **Role provisioning:** confirm the §7 permission sets so the four new roles (Director, GM, Procurement Officer, Employee) can be created in the Roles admin during M1.

---

## 15. Deliverable 10 — Phase 1 vs Phase 2

| Capability | Phase 1 | Phase 2 |
|---|---|---|
| Dashboard (approvals, projects, tasks, expense/custody summaries) | ✅ | widgets, home-screen widget |
| Notification center + FCM push + deep links | ✅ | per-category mute, quiet hours, notification content localization |
| Approval center: approve / reject / return / delegate, my-requests, withdraw, remind | ✅ | batch approve, approval matrix insights |
| Projects: overview, progress, budget, cost centers/ledger, team, documents | ✅ | S-curve/EVM charts, Gantt view, milestones editing |
| Custody: balances, statement, breakdown, record expense, receipts, top-up, returns | ✅ | offline custody capture parity, settlement wizard |
| Expenses: create, receipts, submit, track (+offline outbox) | ✅ | recurring expenses, OCR receipt extraction |
| RFQ: list, detail, vendor comparison — **view** | ✅ | create RFQs, invite vendors, answer clarifications, award from mobile |
| Purchase orders — **view + PDF** | ✅ | GRN/receiving at site, vendor-invoice photo capture |
| Reports: 4 curated + PDF/XLSX share | ✅ | more reports, saved filters, drill-downs |
| Auth: JWT, refresh, OTP, remember-device, biometric, force-password-change | ✅ | Microsoft Entra sign-in (PKCE), Play Integrity / App Attest |
| Device registry + remote revoke + version framework (force/optional) | ✅ | remote config/feature flags per role |
| Offline: expense/custody/notes outbox + read caches | ✅ | daily logs, site activities, punch lists, site-survey offline capture |
| Deep links: push-tap + in-app + WebView fallback | ✅ | Universal/App Links from ERP emails |
| Localization EN/AR + RTL | ✅ | server-side notification content localization |
| Field ops: RFIs, daily logs, punch lists, timesheets, equipment | — | ✅ |
| Client/CRM workspace, collections follow-up | — | ✅ |

---

## 16. Impact statement (standing rule)

- **Code impact:** none yet — this is a planning document. M1 will add: `Controllers/Mobile/*` facade, `MobileDevice` + `MobileAppVersion` entities + 2 migrations (+1 nullable idempotency column), small additive edits to `FcmPushSender` (Android/APNs config) and rate-limiter partitions. No existing endpoint changes; web SPA untouched. New Flutter repository (suggest `D:\New G&R\mobile` or a sibling folder — to be confirmed).
- **Docs impact:** this file (new). On approval, PROJECT_CONTEXT.md §4 gains a Mobile row; API_DOCUMENTATION.md gains the `/api/mobile/v1` section at M1.
- **Business impact:** managers approve from the field (the #1 latency in every workflow today); site staff capture expenses/receipts at point-of-spend; custody holders see live balances. No process changes — same approvals, same gates.
- **DB impact:** none yet. M1: two new tables + one nullable column, additive, no changes to existing tables. Dev first; prod only with explicit approval.
