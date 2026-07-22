# G&R Construction ERP V2.1 — Deployment Guide (IIS + SQL Server)

This package takes the app from the dev build to a production IIS site. Do the steps in order.
Everything lives under the site root **`D:\GRC-ERP\app`** (the published app) with scripts in **`D:\New G&R\deploy`**.

> Heads-up for this machine: scripted admin elevation doesn't work here, so the two privileged steps
> (SQL and IIS) must be run **manually** — open SSMS / PowerShell with **Run as administrator**.

---

## 0. Prerequisite (once per server)
Install the **ASP.NET Core 9.0 Hosting Bundle** on the server (gives IIS the ASP.NET Core Module + the .NET runtime):
- https://dotnet.microsoft.com/download/dotnet/9.0 → **Hosting Bundle** → install → reboot or `iisreset`.
- IIS itself must be installed (Windows feature "Internet Information Services").

## 1. App files (already published)
`dotnet publish` has placed the app in `D:\GRC-ERP\app`. To re-publish later, run `deploy\Publish.ps1`.

## 2. Production config (edit secrets) — 2 files into the site root
Copy these two files from `D:\New G&R\deploy` into `D:\GRC-ERP\app`:
- **`web.config`** — sets Production mode + logging (already correct, just copy).
- **`appsettings.Production.json`** — open it and confirm/edit:
  - `ConnectionStrings:Default` — leave as-is if your SQL instance is `.\SQLEXPRESS01`; else change Server/Database.
  - `Seed:SuperAdminPassword` — the **initial admin password** (a strong one is pre-filled; see the checklist). You log in with it, then change it in-app.
  - `AllowedHosts` — optionally set to your real hostname/IP.
  - `Jwt:Key` — a strong key is pre-filled; keep it secret.

*(Both files are preserved across re-publish; `Publish.ps1` re-applies `web.config` automatically.)*

## 3. Deploy — ONE elevated script (does IIS + SQL together)
Open **PowerShell as administrator** (Start → type "PowerShell" → right-click → *Run as administrator*) and run:
```
& 'D:\New G&R\deploy\Deploy-Local.ps1'
```
This creates the `GRC-ERP` app pool + site on **port 8081**, then (now that the app pool exists) creates the SQL login `IIS APPPOOL\GRC-ERP` and grants it `db_owner` on **`GRC_ERP_Prod`**, sets permissions, and starts the site. Idempotent — safe to re-run.

> Why one script: the SQL login can only be created **after** the IIS app pool exists, so they must run in that order. `Deploy-Local.ps1` does both. (The standalone `Setup-IIS.ps1` + `Setup-SqlLogin.sql` are still there if you prefer to run them separately — IIS first, then SQL.)
>
> The `GRC_ERP_Prod` database has already been created for you; the script's `CREATE DATABASE` is a harmless no-op. Requires the elevating user to be a SQL **sysadmin** (the current user already is).

## 4. First start + smoke test
Browse **http://localhost:8081/**. The first request migrates + seeds the DB (~10–20s).
Log in as **`admin`** with the `SuperAdminPassword` from step 2 → **immediately change the password** (top-right menu) and create real user accounts.

## 6. Local use over HTTP (no SSL) — current setup
This deployment runs over **plain HTTP on port 8081** — fine for local/LAN use; no certificate needed.
- **Same machine only:** `http://localhost:8081/` works as-is. Nothing else to configure.
- **Other PCs on your LAN:** run `deploy\Open-Firewall-8081.ps1` once in **elevated** PowerShell — it opens TCP 8081 and prints the exact `http://<ip-or-name>:8081/` URLs to use on the other machines.
- Once the site is confirmed healthy, set `stdoutLogEnabled="false"` in `web.config` (step 2) to stop verbose logging.

> Security note (HTTP, accepted for local): logins/tokens travel **unencrypted**. On `localhost` that never leaves the machine — no real exposure. On a LAN it's clear-text to anyone sniffing that network — acceptable for a trusted internal network. The strong admin password + JWT key still apply. If you later expose it beyond the LAN, add an HTTPS binding first (ask and I'll generate a self-signed-cert script).

## Updating the app later
1. `Stop-WebAppPool GRC-ERP` (elevated) — releases the files.
2. `& 'D:\New G&R\deploy\Publish.ps1'`
3. `Start-WebAppPool GRC-ERP`
New EF migrations apply automatically on the next start.

## Troubleshooting
- 500.30 / won't start → read `D:\GRC-ERP\app\logs\stdout*.log`. Usually: Hosting Bundle missing (step 0), or the DB login (step 3) wasn't run / app-pool name mismatch.
- "Login failed for user 'IIS APPPOOL\GRC-ERP'" → step 3 didn't run, or you changed the app-pool name without updating `Setup-SqlLogin.sql`.
