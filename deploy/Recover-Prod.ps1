<#
  Recover-Prod.ps1
  ------------------------------------------------------------------
  Brings the production ERP back online after the subdomain attempt
  left its app pool stopped (503 Service Unavailable on :8081).

  Does, safely/idempotently:
    1. Removes the leftover GRC-CMS site + app pool (if they exist).
    2. Starts EVERY stopped IIS app pool and website (this restarts the
       prod "GRC-ERP" site + its pool -> clears the 503).
    3. Removes the GRC-CMS firewall rules + SQL login (cleanup).
    4. Probes http://localhost:8081/ to confirm it's serving again.

  It does NOT touch app files or GRC_ERP_Prod business data.

  >>> RIGHT-CLICK this file > "Run with PowerShell" (accept the admin
      prompt), OR in an elevated PowerShell run:
      powershell -ExecutionPolicy Bypass -File "D:\New G&R\deploy\Recover-Prod.ps1"
#>
#Requires -RunAsAdministrator
$ErrorActionPreference = 'Continue'
Import-Module WebAdministration

Write-Host "=== BEFORE ===" -ForegroundColor Cyan
Get-Website | Select-Object Name,State,applicationPool | Format-Table -AutoSize
Get-ChildItem IIS:\AppPools | Select-Object Name,State | Format-Table -AutoSize

# 1. Remove leftover GRC-CMS site + pool
if (Get-Website -Name 'GRC-CMS' -ErrorAction SilentlyContinue) {
    Write-Host "Removing leftover site GRC-CMS ..." -ForegroundColor Yellow
    Stop-Website -Name 'GRC-CMS' -ErrorAction SilentlyContinue
    Remove-Website -Name 'GRC-CMS'
}
if (Test-Path 'IIS:\AppPools\GRC-CMS') {
    Write-Host "Removing leftover app pool GRC-CMS ..." -ForegroundColor Yellow
    Stop-WebAppPool -Name 'GRC-CMS' -ErrorAction SilentlyContinue
    Remove-WebAppPool -Name 'GRC-CMS'
}

# 2. Start every stopped pool, then every stopped site  (this revives prod)
foreach ($p in Get-ChildItem IIS:\AppPools) {
    if ($p.State -ne 'Started') {
        Write-Host "Starting app pool '$($p.Name)' ..." -ForegroundColor Green
        try { Start-WebAppPool -Name $p.Name } catch { Write-Host "  ! $($_.Exception.Message)" -ForegroundColor Red }
    }
}
foreach ($s in Get-Website) {
    if ($s.State -ne 'Started') {
        Write-Host "Starting site '$($s.Name)' ..." -ForegroundColor Green
        try { Start-Website -Name $s.Name } catch { Write-Host "  ! $($_.Exception.Message)" -ForegroundColor Red }
    }
}

# 3. Remove GRC-CMS firewall rules + SQL login (cleanup, harmless if absent)
foreach ($r in 'GRC-CMS HTTP 80','GRC-CMS HTTP 443') {
    if (Get-NetFirewallRule -DisplayName $r -ErrorAction SilentlyContinue) { Remove-NetFirewallRule -DisplayName $r; Write-Host "Removed firewall rule '$r'." }
}
& sqlcmd -S ".\SQLEXPRESS01" -E -b -Q "USE [GRC_ERP_Prod]; IF USER_ID(N'IIS APPPOOL\GRC-CMS') IS NOT NULL DROP USER [IIS APPPOOL\GRC-CMS]; IF SUSER_ID(N'IIS APPPOOL\GRC-CMS') IS NOT NULL DROP LOGIN [IIS APPPOOL\GRC-CMS];" 2>$null

Start-Sleep -Seconds 3
Write-Host "`n=== AFTER ===" -ForegroundColor Cyan
Get-Website | Select-Object Name,State,applicationPool | Format-Table -AutoSize
Get-ChildItem IIS:\AppPools | Select-Object Name,State | Format-Table -AutoSize

Write-Host "=== Probe http://localhost:8081/ ===" -ForegroundColor Cyan
try { $r = Invoke-WebRequest "http://localhost:8081/" -UseBasicParsing -TimeoutSec 20; Write-Host ("  -> HTTP " + $r.StatusCode + " (prod is UP)") -ForegroundColor Green }
catch { Write-Host ("  -> " + $_.Exception.Message) -ForegroundColor Red; Write-Host "  If still 503, the pool may be crashing on start; check D:\GRC-ERP\app\logs\stdout*.log" -ForegroundColor Yellow }
