# Go-Live Checklist — G&R Construction ERP V2.1

Sign off each item. Order matters. Full detail in `README-DEPLOY.md`.

## Server prep
- [ ] IIS installed; **ASP.NET Core 9 Hosting Bundle** installed (then `iisreset`).
- [ ] App published to `D:\GRC-ERP\app` (run `deploy\Publish.ps1`).

## Configuration (edit before first start)
- [ ] `web.config` copied into `D:\GRC-ERP\app` (Production mode).
- [ ] `appsettings.Production.json` copied into `D:\GRC-ERP\app` and reviewed:
  - [ ] Connection string points to the right SQL instance / `GRC_ERP_Prod`.
  - [ ] `Jwt:Key` is the strong generated value (not the dev key).  ✅ pre-filled
  - [ ] `Seed:SuperAdminPassword` set — **initial admin password is `bdgvW-AQEnH-BAJJ5!7`** (pre-filled; change it after first login).
  - [ ] `AllowedHosts` set to the real host (optional but recommended).

## Database
- [ ] `Setup-SqlLogin.sql` executed in SSMS as admin → `GRC_ERP_Prod` created + app-pool login granted `db_owner`.
- [ ] Confirmed this is a **clean** DB (no dev/test data — the dev DB `GRC_ERP` is separate and untouched).

## IIS
- [ ] `Setup-IIS.ps1` run in **elevated** PowerShell → site `GRC-ERP` on port 8081, app pool started.

## First start & verification
- [ ] `http://localhost:8081/` loads the login screen.
- [ ] Logged in as `admin`; DB auto-migrated + seeded (roles/permissions/numbering present).
- [ ] **Changed the admin password** and created real user/role accounts.
- [ ] Spot-checked a core flow (Client → Inquiry → BOQ → Quotation → approve → Project).

## Local use over HTTP (no SSL — current plan)
- [ ] Same machine: `http://localhost:8081/` works (no further config).
- [ ] LAN access (optional): run `Open-Firewall-8081.ps1` (elevated), then browse `http://<pc-name-or-IP>:8081/`.
- [ ] `stdoutLogEnabled="false"` in `web.config` once healthy.
- [ ] Aware: HTTP = clear-text credentials/tokens (fine on localhost; acceptable on a trusted LAN). Add HTTPS only if exposing beyond the LAN.
- [ ] (Optional) SMTP configured if email notifications are wanted.

## Known scope at go-live (not blockers — business call)
- [ ] Aware these are still backlog: equipment hourly-rate cost, contracts & milestones, custody replenishment workflow, resource planning, scheduling/baselines; Procurement RFQ/comparison; general Notifications/SMTP. Core lifecycle + financials/procurement/inventory/equipment/approvals are complete & tested (~91%).

---
*Generated for the V2.1 deployment package — `D:\New G&R\deploy`.*
