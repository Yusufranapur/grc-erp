# Mobile backend prod deploy — state (2026-07-15, user approved "yes deploy")

GOAL: publish dev build (M1 mobile backend, migration 62→63 additive, shared-signin
refactor, admin screens crud v121/app v60/ar 1777) to prod; set MobileApi:Enabled=true
in prod config; verify health + /api/mobile/v1/version 200 + web login on edge; then
repoint app repo (main.dart→prod flavor, remove iOS ATS block, update runbooks +
codemagic API_BASE_URL=https://cms.mashayeikhconstruction.com, -t lib/main_prod.dart),
clean dev demo data (CUX-2026-0010, test devices). Follow-up: "Mobile Pilot" project on
prod (with user, via UI) to quarantine phone testing from real records.

STEPS (mark DONE as completed):
[ ] 1. Release build green
[ ] 2. Backup pair predeploy_20260715_mobile (DB GRC_ERP_Prod + app folder), prune old
[ ] 3. MobileApi:Enabled=true into deploy appsettings.Production.json (+ live copy)
[ ] 4. Stop pool GRC-ERP → Publish.ps1 → start pool
[ ] 5. Warm-up: :8081/api/v1/health 200 (migration 63 applies), /api/mobile/v1/version?platform=android → 200, unauth /api/v1/projects → 401, edge https health, web login OK
[ ] 6. App repoint + docs + dev-data cleanup + commit
