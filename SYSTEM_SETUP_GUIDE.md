# G&R Enterprise ERP — Full System Setup Guide

> **Complete production runbook** for the G&R Enterprise ERP: the application, MS SQL Server, IIS, the public subdomain (DNS), and the Cloudflare Tunnel + Turnstile.
> Reflects the **actual live configuration** as of **2026-07-07**. Public URL: **https://cms.mashayeikhconstruction.com**
>
> Companion docs: [README-DEPLOY.md](deploy/README-DEPLOY.md) · [CHANGELOG.md](CHANGELOG.md) · [PROJECT_STATUS](PROJECT_STATUS.md)

---

## 0. Architecture at a glance

```
                         Internet (users)
                               │  HTTPS (443)
                               ▼
                 ┌───────────────────────────────┐
                 │   Cloudflare edge  (DNS + WAF) │   cms.mashayeikhconstruction.com
                 │   • Public TLS cert (edge)     │   proxied "orange cloud"
                 │   • Turnstile challenge (login)│
                 └───────────────┬───────────────┘
                                 │  Cloudflare Tunnel (outbound-only, encrypted)
                                 │  no inbound ports opened on the server
                                 ▼
                 ┌───────────────────────────────┐
                 │  cloudflared  (Windows service)│   D:\GRC-ERP\cloudflared
                 │  LocalSystem · Auto-start      │   tunnel c7ed2fde…7f32
                 └───────────────┬───────────────┘
                                 │  http://localhost:8081   (plain HTTP, loopback only)
                                 ▼
                 ┌───────────────────────────────┐
                 │  IIS site "GRC-ERP" : 8081     │   D:\GRC-ERP\app
                 │  AppPool "GRC-ERP" (No Managed │   ASP.NET Core Module V2 (in-process)
                 │  Code, ApplicationPoolIdentity)│
                 └───────────────┬───────────────┘
                                 │  Windows / integrated auth
                                 ▼
                 ┌───────────────────────────────┐
                 │  SQL Server 2025 Express       │   .\SQLEXPRESS01
                 │  DB: GRC_ERP_Prod              │   login: IIS APPPOOL\GRC-ERP (db_owner)
                 └───────────────────────────────┘
```

**Design choices**
- The server opens **no inbound ports** to the internet. Cloudflared makes an **outbound** connection to Cloudflare; all public traffic returns through that tunnel. This is safer than a port-forward + A-record.
- **TLS terminates at Cloudflare's edge** (public certificate managed by Cloudflare). The origin hop (tunnel → IIS) is plain HTTP on `localhost:8081`, which never leaves the machine.
- **Dev stays LAN-only** — only production is published through the tunnel.

---

## 1. Server prerequisites (once per machine)

| Requirement | This server | Notes |
|---|---|---|
| OS | Windows 11 Pro (26200) | Windows Server works identically |
| IIS | Installed (Windows feature) | "Internet Information Services" + Management Console |
| ASP.NET Core Hosting Bundle | **.NET 9** (runtime `9.0.17` present) | https://dotnet.microsoft.com/download/dotnet/9.0 → **Hosting Bundle** → install → `iisreset` |
| .NET SDK | 9.x (for building/publishing) | Only needed on the build machine |
| SQL Server | **2025 Express** (`17.0.1115.1`), instance `.\SQLEXPRESS01` | Any edition works; Express is free with a 10 GB/db cap |
| cloudflared | `D:\GRC-ERP\cloudflared\cloudflared.exe` (52 MB) | Bundled; installed as a Windows service |
| Cloudflare account | Domain `mashayeikhconstruction.com` on Cloudflare NS | Nameservers: `rajeev.ns.cloudflare.com`, `kiki.ns.cloudflare.com` |

> **This machine's quirk:** scripted UAC elevation does not work here. The privileged steps (IIS site creation, SQL login, service install, firewall) must be run from a **manually elevated** PowerShell / SSMS ("Run as administrator"). Day-to-day app updates do **not** need elevation (see §6).

---

## 2. MS SQL Server

**Instance:** `.\SQLEXPRESS01` · **Auth:** Windows / integrated (no SQL passwords in config) · **Edition:** SQL Server 2025 Express.

| Database | Purpose | Recovery |
|---|---|---|
| `GRC_ERP_Prod` | **Production** (live data) | SIMPLE |
| `GRC_ERP` | Dev / testing (business data wiped) | SIMPLE |

**How the app authenticates to SQL** — it runs as the IIS app-pool identity `IIS APPPOOL\GRC-ERP`, which is granted `db_owner` on `GRC_ERP_Prod`. That grant is done once by [deploy/Setup-SqlLogin.sql](deploy/Setup-SqlLogin.sql) (or automatically by `Deploy-Local.ps1`). The connection string uses `Trusted_Connection=True`, so **no password is stored**.

Connection string (in `appsettings.Production.json`):
```
Server=.\SQLEXPRESS01;Database=GRC_ERP_Prod;Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=True;Encrypt=False
```

**Schema management** — the app applies **EF Core migrations automatically on startup** (first request). There is no manual migration step in production; deploying new app code that contains a new migration applies it on the next start. Current schema: **32 migrations**, latest `20260707072923_TurnstileSecurity`.

**First-boot seeding** — on a clean DB, `DbSeeder` creates the super-admin (`admin`) using `Seed:SuperAdminPassword` from `appsettings.Production.json`, plus roles/permissions/catalog. After the admin exists, changing that seed value has no effect.

### 2.1 Backups (do this before every prod change)

Backups are written to `D:\GRC-ERP\*.bak`. SQL **Express does not support `COMPRESSION`** — omit that option.

```powershell
$ts  = Get-Date -Format 'yyyyMMdd_HHmmss'
$bak = "D:\GRC-ERP\GRC_ERP_Prod_predeploy_$ts.bak"
sqlcmd -S ".\SQLEXPRESS01" -E -b -Q "BACKUP DATABASE [GRC_ERP_Prod] TO DISK=N'$bak' WITH INIT, STATS=25;"
```

**Restore** (overwrites the live DB — take a fresh backup first):
```powershell
# stop the app first (app_offline — see §6) so it releases the DB, then:
sqlcmd -S ".\SQLEXPRESS01" -E -b -Q "ALTER DATABASE [GRC_ERP_Prod] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
RESTORE DATABASE [GRC_ERP_Prod] FROM DISK=N'D:\GRC-ERP\<file>.bak' WITH REPLACE;
ALTER DATABASE [GRC_ERP_Prod] SET MULTI_USER;"
```

> **Recommended:** schedule a nightly backup (Task Scheduler → the `sqlcmd` line above) and keep ~14 days. Express has no SQL Agent, so use Windows Task Scheduler.

---

## 3. The application

**Stack:** ASP.NET Core 9 (in-process on IIS), EF Core, SQL Server, a config-driven vanilla-JS SPA (the "Omah" theme). Display timezone **Kuwait UTC+3** (storage stays UTC).

| Item | Path / value |
|---|---|
| Source solution | `D:\New G&R` (projects: `GRC.Domain`, `GRC.Application`, `GRC.Infrastructure`, `GRC.Web`) |
| Web project | `D:\New G&R\src\GRC.Web\GRC.Web.csproj` |
| Published prod app | `D:\GRC-ERP\app` (entry `GRC.Web.dll`) |
| Prod environment | `Production` (set in `web.config`) |
| Prod port (origin) | `8081` |
| Dev | `http://localhost:5050` via `D:\New G&R\Start-GRC-ERP.bat` (DB `GRC_ERP`, env `Development`) |
| Preview | `http://localhost:5098` (`.claude/launch.json` → `grc-preview`) |
| Front-end asset versions | `app.css?v=28` · `crud.js?v=77` · `app.js?v=45` · `analytics.js?v=31` · `gantt.js?v=31` |

### 3.1 Publish a build

```powershell
& 'D:\New G&R\deploy\Publish.ps1'      # dotnet publish -c Release -o D:\GRC-ERP\app  +  re-applies web.config
```
`Publish.ps1` publishes straight into the live folder, so **stop the app pool first** (or use the zero-downtime swap in §6). It re-copies the production `web.config` because `dotnet publish` overwrites it with a plain one. It does **not** touch `appsettings.Production.json`.

### 3.2 Production configuration & secrets

`D:\GRC-ERP\app\appsettings.Production.json` is **not in source control**, is **preserved across re-publish**, and overrides `appsettings.json`. Keys:

| Key | Meaning | Sensitivity |
|---|---|---|
| `ConnectionStrings:Default` | SQL connection (Windows auth) | low (no password) |
| `Jwt:Key` | JWT signing key — rotating it logs everyone out | **SECRET** — do not share |
| `Seed:SuperAdminUserName` / `Email` | first-boot admin identity (`admin`) | low |
| `Seed:SuperAdminPassword` | first-boot admin password (already rotated in-app; value now inert) | **SECRET** |
| `AllowedHosts` | host-header allow-list (currently `*`) | low — see §7 hardening |

> Turnstile keys, SMTP settings, and Microsoft-SSO settings are **not** in this file — they live in the database (`CompanyProfiles`) and are edited in-app under **System → Company & Branding** (secret fields are write-only).

---

## 4. IIS

Created (idempotently) by [deploy/Setup-IIS.ps1](deploy/Setup-IIS.ps1) — **run elevated**.

| Setting | Value |
|---|---|
| Site name | `GRC-ERP` |
| App pool | `GRC-ERP` |
| .NET CLR version | **No Managed Code** (`managedRuntimeVersion=''`) — required for .NET Core |
| Pipeline / identity | Integrated · `ApplicationPoolIdentity` (`IIS APPPOOL\GRC-ERP`) |
| Start mode | `AlwaysRunning` |
| Binding | `http://*:8081` |
| Physical path | `D:\GRC-ERP\app` |
| Hosting model | **in-process** (`AspNetCoreModuleV2`) |

`web.config` (in `D:\GRC-ERP\app`, re-applied by `Publish.ps1`) sets: Production env, in-process hosting, `X-Powered-By` removed, **50 MB** max upload (`maxAllowedContentLength=52428800`), and stdout logging to `.\logs\stdout` for first-boot diagnostics.

**File permissions** — `Setup-IIS.ps1` grants `IIS APPPOOL\GRC-ERP` read+execute on the app and modify on `\logs` (via `icacls`).

**One-time create (elevated):**
```powershell
# after the Hosting Bundle is installed and Publish.ps1 has populated D:\GRC-ERP\app
& 'D:\New G&R\deploy\Deploy-Local.ps1'   # creates pool+site (port 8081) THEN the SQL login (order matters)
```
`Deploy-Local.ps1` runs IIS setup and the SQL grant together, because the SQL login `IIS APPPOOL\GRC-ERP` can only be created **after** the app pool exists.

---

## 5. Subdomain / DNS (Cloudflare)

The domain **`mashayeikhconstruction.com`** uses **Cloudflare nameservers**, so all DNS is managed in the Cloudflare dashboard (not at the registrar).

| Record | Type | Value | Proxy |
|---|---|---|---|
| `cms` | CNAME → tunnel | `c7ed2fde-e79a-4393-839d-85016c0e7f32.cfargotunnel.com` | **Proxied (orange cloud)** |

Because it's proxied, public lookups return Cloudflare edge IPs (e.g. `104.21.10.137`, `172.67.131.126`), **not** the server's IP — the origin stays hidden. The `cms` DNS record is created automatically by `cloudflared tunnel route dns` (see §6.1); you normally never edit it by hand.

**Cloudflare dashboard settings that matter**
- **SSL/TLS mode:** *Full* (edge serves HTTPS; origin is HTTP over the private tunnel).
- **Always Use HTTPS:** on (redirect http→https at the edge).
- **Turnstile:** a widget is registered for `cms.mashayeikhconstruction.com` (see §7).

---

## 6. Cloudflare Tunnel (`cloudflared`)

Everything for the tunnel lives in **`D:\GRC-ERP\cloudflared\`**:

| File | Role | Sensitivity |
|---|---|---|
| `cloudflared.exe` | the tunnel client | — |
| `config.yml` | ingress rules (below) | low |
| `c7ed2fde-…7f32.json` | **tunnel credentials** (connects this machine to the tunnel) | **SECRET** — back up, never share/commit |
| `cert.pem` | Cloudflare origin cert (account login for `cloudflared`) | **SECRET** |
| `Install-Tunnel-Service.ps1` | installs cloudflared as a Windows service | — |
| `start-tunnel.vbs` | legacy hidden-launch helper (superseded by the service) | — |

**Tunnel ID:** `c7ed2fde-e79a-4393-839d-85016c0e7f32`
**Config** (`D:\GRC-ERP\cloudflared\config.yml`):
```yaml
tunnel: c7ed2fde-e79a-4393-839d-85016c0e7f32
credentials-file: D:\GRC-ERP\cloudflared\c7ed2fde-e79a-4393-839d-85016c0e7f32.json
ingress:
  - hostname: cms.mashayeikhconstruction.com
    service: http://localhost:8081
  - service: http_status:404
```

**Windows service** (makes the tunnel permanent + auto-start on boot):
- Service name: **`Cloudflared`** · Account: **`LocalSystem`** · Start: **Automatic**
- Binary path: `D:\GRC-ERP\cloudflared\cloudflared.exe --no-autoupdate --config D:\GRC-ERP\cloudflared\config.yml tunnel run`

```powershell
Get-Service Cloudflared                     # status
Restart-Service Cloudflared                 # apply a config.yml change (elevated)
Get-Content D:\GRC-ERP\cloudflared\*.log    # if a log file is configured
```

### 6.1 Re-create the tunnel from scratch (disaster recovery)

Only needed if the tunnel/credentials are lost. Run elevated, `cd D:\GRC-ERP\cloudflared`, and use `.\cloudflared.exe`:
```powershell
.\cloudflared.exe tunnel login                              # opens browser; pick the zone → writes cert.pem
.\cloudflared.exe tunnel create grc-erp                     # creates tunnel + <id>.json credentials
.\cloudflared.exe tunnel route dns grc-erp cms.mashayeikhconstruction.com   # creates the proxied CNAME
# put the tunnel id + credentials path into config.yml (as above), then:
& '.\Install-Tunnel-Service.ps1'                            # (re)installs the Cloudflared service
```

---

## 7. Login security — Turnstile (bot protection)

- **Where configured:** in-app, **System → Company & Branding** (stored in `CompanyProfiles`). Site key is public; secret key is **write-only** (never returned by the API).
- **Current state (prod):** **ENABLED**, public site key `0x4AAAAAADxK4oiErOz8ULqH`, mode **always-challenge** (`captchaAlways=true`) — every login shows the Cloudflare challenge.
- **To soften:** set "Require CAPTCHA after N failed sign-ins" to e.g. `3` (only challenges after repeated failures) instead of always-on.
- Layered on the existing **5-fail account lockout** + **login rate-limit**. Also present but currently off: **Sign in with Microsoft** (Entra ID OIDC, opt-in).

> **Host hardening (recommended):** once stable, change `AllowedHosts` in `appsettings.Production.json` from `*` to `cms.mashayeikhconstruction.com;localhost` to reject host-header spoofing, then restart the app pool.

---

## 8. First start & smoke test

1. Browse `http://localhost:8081/` on the server → first request migrates + seeds (~10–20 s).
2. Then verify the public path: `https://cms.mashayeikhconstruction.com/` → **200** (branded G&R Enterprise login).
3. Sign in as `admin` (with the seed password) → **immediately change it** (top-right menu) → create real users.

Quick health probe (any time):
```powershell
[Net.ServicePointManager]::SecurityProtocol=[Net.SecurityProtocolType]::Tls12
(Invoke-WebRequest 'https://cms.mashayeikhconstruction.com/' -UseBasicParsing).StatusCode          # 200 (public path)
(Invoke-WebRequest 'http://localhost:8081/api/v1/auth/security-config' -UseBasicParsing).Content    # DB-backed API
```

---

## 9. Updating the app (routine redeploy)

### Option A — zero-downtime swap (no admin needed) ← used for the latest deploys
```powershell
# 1) publish to a staging folder (not the live one)
dotnet publish 'D:\New G&R\src\GRC.Web\GRC.Web.csproj' -c Release -o 'D:\GRC-ERP\_stage' --nologo
Copy-Item 'D:\New G&R\deploy\web.config' 'D:\GRC-ERP\_stage\web.config' -Force

# 2) take the app offline so it releases the DLL lock (graceful)
Set-Content 'D:\GRC-ERP\app\app_offline.htm' '<html><body>Updating…</body></html>'
Start-Sleep 3

# 3) copy staging over the live app, KEEPING the prod secrets file (separate command from robocopy!)
robocopy 'D:\GRC-ERP\_stage' 'D:\GRC-ERP\app' /E /XF appsettings.Production.json app_offline.htm /R:3 /W:2 /NFL /NDL /NP

# 4) bring it back online + warm up
Remove-Item 'D:\GRC-ERP\app\app_offline.htm' -Force
Invoke-WebRequest 'http://localhost:8081/' -UseBasicParsing | Out-Null
Remove-Item 'D:\GRC-ERP\_stage' -Recurse -Force
```
> Always back up the DB first (§2.1) if the release includes an EF migration. Migrations apply automatically on the first start after the swap.

### Option B — app-pool stop + publish (needs admin)
```powershell
Stop-WebAppPool GRC-ERP
& 'D:\New G&R\deploy\Publish.ps1'
Start-WebAppPool GRC-ERP
```

**Static-only changes** (HTML/CSS/JS/images, like the branding rebrand) still change `GRC.Web.dll` only if you edited C#; if you truly changed only `wwwroot`, you can robocopy just `wwwroot` without `app_offline`. When in doubt, use Option A. Always **bump the `?v=` asset version** so browsers pick up CSS/JS changes.

---

## 10. Start / stop / restart cheat-sheet

| Component | Start | Stop | Status |
|---|---|---|---|
| App (IIS) | `Start-WebAppPool GRC-ERP` | `Stop-WebAppPool GRC-ERP` | `Get-WebAppPoolState GRC-ERP` |
| App (graceful, no admin) | remove `app_offline.htm` | create `app_offline.htm` | `Invoke-WebRequest http://localhost:8081/` |
| Tunnel | `Start-Service Cloudflared` | `Stop-Service Cloudflared` | `Get-Service Cloudflared` |
| SQL | `Start-Service 'MSSQL$SQLEXPRESS01'` | `Stop-Service 'MSSQL$SQLEXPRESS01'` | `Get-Service 'MSSQL$SQLEXPRESS01'` |
| Dev server | `D:\New G&R\Start-GRC-ERP.bat` | close its console | `:5050` |

*(WebAppPool cmdlets need an elevated shell + `Import-Module WebAdministration`.)*

---

## 11. Troubleshooting

| Symptom | Likely cause / fix |
|---|---|
| Public site down, `localhost:8081` **up** | Tunnel issue → `Get-Service Cloudflared`; `Restart-Service Cloudflared`; check Cloudflare dashboard tunnel status. |
| `localhost:8081` **down** too | App/IIS → read `D:\GRC-ERP\app\logs\stdout*.log`; `Start-WebAppPool GRC-ERP`. |
| **HTTP 500.30** on start | Hosting Bundle missing (§1), or DB login not granted (§2), or bad `appsettings.Production.json`. Read stdout log. |
| "Login failed for user 'IIS APPPOOL\GRC-ERP'" | SQL grant step didn't run, or app-pool name changed → re-run `deploy/Setup-SqlLogin.sql` (elevated). |
| Everyone logged out unexpectedly | `Jwt:Key` changed. Restore the original key. |
| CSS/JS changes not showing | Browser cache — the `?v=` asset version wasn't bumped, or a proxy cache. Hard-refresh; bump version. |
| Backup fails: "COMPRESSION not supported" | Express edition — remove `COMPRESSION` from the `BACKUP` command (§2.1). |
| `cloudflared` command "not recognized" | It's not on PATH — run it as `D:\GRC-ERP\cloudflared\cloudflared.exe` (or `.\cloudflared.exe` from that folder). |

---

## 12. Quick reference — names, paths, ports

| Thing | Value |
|---|---|
| Public URL | `https://cms.mashayeikhconstruction.com` |
| Origin (loopback) | `http://localhost:8081` |
| IIS site / app pool | `GRC-ERP` / `GRC-ERP` |
| App folder | `D:\GRC-ERP\app` |
| Source | `D:\New G&R` |
| Deploy scripts | `D:\New G&R\deploy` |
| Backups | `D:\GRC-ERP\*.bak` |
| SQL instance / prod DB | `.\SQLEXPRESS01` / `GRC_ERP_Prod` |
| SQL login (app) | `IIS APPPOOL\GRC-ERP` (`db_owner`) |
| Tunnel folder | `D:\GRC-ERP\cloudflared` |
| Tunnel ID | `c7ed2fde-e79a-4393-839d-85016c0e7f32` |
| Tunnel service | `Cloudflared` (LocalSystem, Automatic) |
| Turnstile site key | `0x4AAAAAADxK4oiErOz8ULqH` (public) |
| Dev / Preview ports | `5050` / `5098` |

---

## 13. Secrets inventory (keep these safe — never commit or share)

| Secret | Location | If lost |
|---|---|---|
| `Jwt:Key` | `D:\GRC-ERP\app\appsettings.Production.json` | set a new key → everyone re-logs in |
| Super-admin password | in the DB (already rotated from the seed) | reset via another super-admin, or re-seed on a clean DB |
| Turnstile **secret** key | DB `CompanyProfiles` (write-only) | re-enter from the Cloudflare dashboard |
| SMTP password | DB `CompanyProfiles` (write-only) | re-enter in Company & Branding |
| Tunnel credentials `…7f32.json` + `cert.pem` | `D:\GRC-ERP\cloudflared` | re-create the tunnel (§6.1) |
| SQL data | Windows auth — no stored password | — |

> Back up `D:\GRC-ERP\app\appsettings.Production.json` and the whole `D:\GRC-ERP\cloudflared\` folder to a secure location. With those two plus a `.bak`, the entire production environment can be rebuilt.

---

*Document generated 2026-07-07 from the live configuration. Keep it updated when ports, paths, keys, or the deploy flow change.*

---

## Incident 2026-07-16 — prod down (HTTP 500.30), "can't log in"

**Symptom:** users (web + mobile app build 7) could not log in; site returned **HTTP 500.30 "ASP.NET Core app failed to start"**.

**Root cause (NOT code, NOT data):** at 10:35 the IIS app pool `GRC-ERP` recycled and, during that cold-start, could not reach SQL Server (`MSSQL$SQLEXPRESS01`) — `SqlException: server was not found or was not accessible`. The startup DB/migration check threw, the worker crashed, and IIS **rapid-fail protection** stopped the pool after repeated fast crashes. SQL recovered on its own but IIS did not retry, so the app stayed down. (App + SQL share one box, so a momentary SQL blip at recycle time takes the app down.)

**Fix / recovery:**
1. Confirm SQL up: `Get-Service MSSQL$SQLEXPRESS01` → Running; open a test connection.
2. `Import-Module WebAdministration; Restart-WebAppPool -Name 'GRC-ERP'` → warms up, 200.

**Hardening applied to app pool `GRC-ERP`** (reduces recurrence):
- `processModel.idleTimeout = 00:00:00` (never idle-shutdown → no cold start on the next request)
- `startMode = AlwaysRunning` (worker stays warm)
- `failure.rapidFailProtectionMaxCrashes = 10` (more startup headroom; protection still on)

**Still recommended (not yet done):** add a startup retry around the DB connection / `Database.Migrate()` in Program.cs so a transient SQL blip at boot self-heals instead of crashing. Optionally set SQL service **Automatic (Delayed Start)** is already effectively fine since it was Running.
