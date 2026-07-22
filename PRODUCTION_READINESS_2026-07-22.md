# Production Readiness Review — Server Stability & Auto-Recovery
**Date:** 2026-07-22 · **Scope:** G&R ERP V2.1 prod (IIS :8081 → Cloudflare Tunnel → cms.mashayeikhconstruction.com)

## ✅ STATUS: IMPLEMENTED 2026-07-22 (user-approved, same day)
- R1 → **startup DB connect-gate** in Program.cs (12×5 s wait, then start anyway — watchdog revives) + `ConnectRetryCount=3;ConnectRetryInterval=5` in BOTH connection strings (repo appsettings + prod appsettings.Production.json). ⚠ `EnableRetryOnFailure` was tried first and **reverted before deploy**: the EF retry strategy throws on user-initiated transactions, and six money paths use `BeginTransactionAsync` (custody top-up/cancel/void ×4, inventory ops, ApprovalFinalizer). Do not re-add it without wrapping those in execution strategies.
- R2 → `preloadEnabled=true` on the GRC-ERP site (App-Init module was already installed).
- R3 → `sc failure` restart-60 s ×3 / 24 h reset on W3SVC and MSSQL$SQLEXPRESS01 (cloudflared already had it).
- R4 → `GR-ERP-AutoStart.vbs` DELETED from the user Startup folder (old V2.0 confirmed retired by Yusuf; the exe was not running).
- R5 → **GRC-Watchdog** scheduled task (SYSTEM, every 5 min): health probe ×3 → auto `Restart-WebAppPool` + Event Log (source `GRC-Watchdog`, id 1001) + throttled e-mail (1/h per check); SQL probe; cloudflared auto-start; disk <20 GB / RAM <1 GB / CPU ≥90 % alerts. Files: `D:\GRC-ERP\watchdog\Watch-GRC.ps1` + `watchdog.config.json` + rolling `watchdog.log`. **E-mail alerts are OFF until the SMTP app password is pasted into watchdog.config.json (`smtp.password`) and `smtp.enabled` set true** — Event Log + auto-heal work regardless.
- R6 → **GRC-NightlyBackup** task (SYSTEM, 02:30 daily): both DBs → `D:\GRC-ERP\backups\nightly`, 7-day retention, Event Log 1000/1002. `NT AUTHORITY\SYSTEM` was granted `db_backupoperator` on both DBs (it had NO backup rights — first run failed exactly as the script's failure path predicted, then succeeded: 48.9 MB prod + 40.6 MB dev).
- R8 → Fast Startup disabled (`HiberbootEnabled=0`).
- Deployed to prod (code-only, backup pair `*_20260722_stability`, backups pruned to stability+azsweep+pre_demo_cleanup). Health 200, public edge 200, clean logs.
- **GOTCHA for future scripts:** PS 5.1 reads BOM-less UTF-8 .ps1 as ANSI → an em-dash's bytes decode to a curly quote, which PowerShell treats as a real string delimiter → phantom "missing }" parse errors. Task-scheduler scripts must be written UTF-8 **with BOM**.
- **E-mail alerts LIVE (2026-07-22, later):** the ERP's stored SMTP password (SecretCipher) was decrypted server-side into watchdog.config.json; the file is ACL-locked to SYSTEM/Administrators/Yusuf. Test alert delivered to yranapurwala@gmail.com through the watchdog's exact send path.
- Open items: R7 (OVH migration — strategic, queued) · R9 optional deep-health endpoint.

---

## 1. Current architecture (verified live, not assumed)

```
Internet ──► Cloudflare edge (TLS terminates here; no local certificate)
                │  cloudflared  — WINDOWS SERVICE, Automatic, restart-on-failure ×3 ✅
                ▼
IIS 10 (W3SVC Automatic) ── site "GRC-ERP" :8081 (autoStart ✅, preload ❌)
                │  app pool GRC-ERP: AlwaysRunning ✅, idleTimeout 0 ✅,
                │  autoStart ✅, rapid-fail 10 crashes/5 min, recycle every 29 h
                ▼
ASP.NET Core 9 (in-process) — the APIs, the SPA, AND all 6 background jobs:
    ApprovalEscalation · CostRiskScan · NotificationEmail · CustodyReminder
    NotificationPush (FCM/APNs) · ReportSchedule
                ▼
SQL Server Express (MSSQL$SQLEXPRESS01) — service Automatic ✅
    SQL Agent: Disabled — NOT AVAILABLE on Express (by design; jobs live in-app)
```

**Session-dependence audit (the "runs only while logged in" check):**
- IIS, cloudflared, SQL Server: all real Windows services — survive logoff, RDP disconnect, locked screen, reboot. ✅
- **`GR-ERP-AutoStart.vbs` in the user Startup folder** — starts the OLD V2.0 app
  (`GR.ERP-App\GR.ERP.Web.exe`, ports 5001/7001, Development env) **at logon, in the user
  session**. This is the ONE session-dependent component found. It is NOT part of V2.1 prod.
  → Decision needed: still used? Remove it; or if genuinely needed, host it in IIS like Omah.
- Dev server (`Start-GRC-ERP.bat` :5050) is manual/session-bound **by design** — not prod.
- Power settings verified: sleep = never, hibernate = never on AC. ✅
- Real-world evidence: the machine rebooted this morning (11:54) and prod came back with
  no human action — site Started, tunnel up, health 200. The auto-start chain works today.

**Background-job framework verdict (Hangfire / Quartz.NET / Worker Services):**
Keep the current in-process `IHostedService` model. All six jobs are light periodic loops
(30 s–6 h), single-node, no fan-out, no retry-queue semantics, no dashboard requirement.
Hangfire/Quartz would add tables, dashboards and a second failure surface for zero
functional gain at this scale. A separate Windows Worker Service only pays off when jobs
must survive web-app recycles independently — with AlwaysRunning + preload (fix R2) the
in-process model gives the same effective uptime with fewer moving parts.
**Revisit when** the OVH/SaaS multi-tenant move happens (then: Quartz.NET clustered, or
Hangfire if a job dashboard is wanted).

---

## 2. Risks found (ranked) and required fixes

| # | Risk | Severity | Fix |
|---|------|----------|-----|
| R1 | **No DB connection retry** (`EnableRetryOnFailure` absent from `DependencyInjection.cs:26`). This is the exact mechanism of the 2026-07-16 outage: pool recycled while SQL was momentarily unreachable → startup crash → rapid-fail kept the site stopped (HTTP 500.30). The recorded TODO from that incident. | **HIGH** | Add `sql.EnableRetryOnFailure(maxRetryCount: 6, maxRetryDelay: 30 s)` — one line + deploy. Covers startup and every transient query fault. |
| R2 | **Site preload OFF** (`preloadEnabled=False`; the Application Initialization module IS installed, so it's just the flag). Consequence today: after every reboot/29-h recycle, the app — and all six background jobs — does not start until the first HTTP request arrives. Push/email/report/escalation jobs silently pause until someone visits. | **HIGH** | Set `preloadEnabled=true` on the GRC-ERP site/app. AlwaysRunning + preload = jobs run from second zero, traffic or not. |
| R3 | **No failure-recovery actions on W3SVC and SQL Server services** (`sc qfailure` empty; cloudflared already has restart ×3). | MED | `sc failure` on both: restart at 60 s / 60 s / 60 s, reset window 86 400 s — the exact first/second/third-failure ladder requested. |
| R4 | **`GR-ERP-AutoStart.vbs`** — old V2.0 app auto-started per user session (see above). | MED | Remove from Startup (preferred, if V2.0 is retired) — or host in IIS. **Needs Yusuf's call.** |
| R5 | **No external health monitoring / alerting.** The app can't report its own death; nothing watches it. | MED | Watchdog scheduled task (SYSTEM, every 5 min) — details in §3. |
| R6 | **No scheduled database backups.** Backups happen only at deploys. SQL Agent can't do it (Express). | MED | Nightly Task-Scheduler backup (SYSTEM) of GRC_ERP_Prod + GRC_ERP, 7-day retention, to D:\GRC-ERP\backups\nightly. |
| R7 | **Platform: prod runs on a Windows 11 Pro desktop** — client OS, 15 GB RAM shared with dev builds/emulator, single machine, single disk, same box the user works on daily. This is the structural risk no local config can fix. | MED (strategic) | The already-agreed OVH dedicated-server move ([[grc-erp-saas-idea]] / [[ovh-dedicated-server]]). Everything in this plan transfers 1:1 to that box. |
| R8 | Windows **Fast Startup** is enabled (hiberboot). After a shutdown+power-on (not a restart), services can resume from a stale kernel snapshot — a known source of "service didn't come up" weirdness on server workloads. | LOW | Disable Fast Startup (`HiberbootEnabled=0`). |
| R9 | Health endpoint `/api/v1/health` doesn't touch the DB — a "healthy" answer proves the process runs, not that the system works. | LOW | Watchdog does its own SQL probe (no app change needed). Optional later: a `/health/deep` endpoint. |

**Explicitly verified fine:** pool AlwaysRunning/idle-0/autoStart (07-16 hardening intact) ·
cloudflared service + recovery · SQL service Automatic · power never-sleep · App-Init module
installed · disk space (C: 142 GB, D: 811 GB free) · TLS is Cloudflare-managed (no local cert
to expire; expiry monitoring is a Cloudflare-dashboard concern, nothing local).

---

## 3. Implementation plan (awaiting approval — nothing applied yet)

**Phase 1 — resilience (code + config, ~the real fixes):**
1. `EnableRetryOnFailure` in `DependencyInjection.cs` (dev → verify → prod deploy; code-only).
2. `preloadEnabled=true` on the GRC-ERP site (IIS config; instant).
3. `sc failure W3SVC` / `sc failure MSSQL$SQLEXPRESS01`: restart 60 s ×3, reset 24 h.
4. Disable Fast Startup.
5. Delete (or convert) `GR-ERP-AutoStart.vbs` — after Yusuf confirms V2.0 status.

**Phase 2 — watchdog + alerting (new, small, self-contained):**
6. `D:\GRC-ERP\watchdog\Watch-GRC.ps1` + scheduled task (SYSTEM, every 5 min, runs
   logged-in or not):
   - probe `http://localhost:8081/api/v1/health` (3 tries) → if dead: `Restart-WebAppPool
     GRC-ERP`, log to Windows Event Log (source "GRC-Watchdog"), send alert email;
   - probe SQL (`SELECT 1` via sqlcmd) → alert if down (no auto-action — SQL restarts itself per #3);
   - check cloudflared service → start + alert if stopped;
   - thresholds: disk < 20 GB, RAM available < 1 GB, CPU > 90 % sustained → alert-only;
   - alert email via the same SMTP account the ERP uses (credentials in an ACL-protected
     config file readable by SYSTEM only); Event Log entry always written even if mail fails.
7. Nightly 02:30 backup task (SYSTEM): both DBs → D:\GRC-ERP\backups\nightly, keep 7 days.

**Phase 3 — recommendations only (no action now):**
- Logging: current model (per-process stdout logs in `app\logs` + structured app logs +
  audit tables + watchdog Event Log) is proportionate. **Serilog**: adopt only if log
  QUERYING becomes a need (single sink today, low volume). **Application Insights**: not
  recommended — cloud dependency + cost for a single-tenant on-prem system; the watchdog
  covers liveness. Event Viewer: covered via the watchdog source.
- OVH migration remains the strategic fix for R7 (already queued as a separate project).
- After migration: revisit Quartz.NET/Hangfire per §1 verdict.

**Mobile readiness (verified):** after reboot the tunnel + IIS + pool self-start (proven this
morning); phones reconnect on their own (single-flight token refresh + retry, offline outbox
drains on reconnect — live-tested during P3). The one genuine mobile gap is R2: push
notifications pause after recycle/reboot until the first web hit — fixed by preload.

---

## 4. Recovery ladder (as requested)

| Component | 1st failure | 2nd | 3rd | Window reset |
|---|---|---|---|---|
| cloudflared | restart 5 s ✅ (already) | restart 10 s ✅ | restart 30 s ✅ | 24 h |
| W3SVC (IIS) | restart 60 s (planned) | restart 60 s | restart 60 s | 24 h |
| SQL Express | restart 60 s (planned) | restart 60 s | restart 60 s | 24 h |
| w3wp (app pool) | IIS restarts it (rapid-fail allows 10/5 min) + watchdog restart every 5 min | | | 5 min |
| Background jobs | in-process → recover with the pool; each loop already catches its own exceptions per pass | | | — |
