<#
  Undo-Subdomain-IIS.ps1
  ------------------------------------------------------------------
  Reverts everything Setup-Subdomain-IIS.ps1 may have created for the
  cms.mashayeikhconstruction.com publish. SAFE / idempotent: each step
  checks existence first, and it does NOT touch the existing :8081 prod
  site, the app files, or the GRC_ERP_Prod business data.

  Removes (if present):
    - IIS site  "GRC-CMS"
    - IIS app pool  "GRC-CMS"
    - Windows Firewall rules  "GRC-CMS HTTP 80" / "GRC-CMS HTTP 443"
    - SQL login/user  "IIS APPPOOL\GRC-CMS"  from GRC_ERP_Prod

  RUN AS ADMINISTRATOR. Only needed if you actually ran the setup script.
#>
#Requires -RunAsAdministrator
$ErrorActionPreference = 'Continue'
Import-Module WebAdministration

$SiteName = 'GRC-CMS'
$PoolName = 'GRC-CMS'
$SqlInst  = '.\SQLEXPRESS01'
$Db       = 'GRC_ERP_Prod'
$PoolSid  = "IIS APPPOOL\$PoolName"

# --- Site ---
if (Get-Website -Name $SiteName -ErrorAction SilentlyContinue) {
    Write-Host "Removing site $SiteName ..." -ForegroundColor Yellow
    Stop-Website -Name $SiteName -ErrorAction SilentlyContinue
    Remove-Website -Name $SiteName
} else { Write-Host "Site $SiteName not present." }

# --- App pool ---
if (Test-Path "IIS:\AppPools\$PoolName") {
    Write-Host "Removing app pool $PoolName ..." -ForegroundColor Yellow
    Stop-WebAppPool -Name $PoolName -ErrorAction SilentlyContinue
    Remove-WebAppPool -Name $PoolName
} else { Write-Host "App pool $PoolName not present." }

# --- Firewall rules ---
foreach ($r in 'GRC-CMS HTTP 80','GRC-CMS HTTP 443') {
    if (Get-NetFirewallRule -DisplayName $r -ErrorAction SilentlyContinue) {
        Remove-NetFirewallRule -DisplayName $r
        Write-Host "Removed firewall rule '$r'."
    }
}

# --- SQL login/user ---
Write-Host "Removing SQL login/user $PoolSid ..." -ForegroundColor Yellow
$sql = @"
USE [$Db];
IF USER_ID(N'$PoolSid') IS NOT NULL DROP USER [$PoolSid];
IF SUSER_ID(N'$PoolSid') IS NOT NULL DROP LOGIN [$PoolSid];
"@
& sqlcmd -S $SqlInst -E -b -Q $sql
if ($LASTEXITCODE -ne 0) { Write-Host "SQL cleanup returned exit $LASTEXITCODE (login may not have existed)." -ForegroundColor DarkYellow }

Write-Host "`nDone. Remaining sites:" -ForegroundColor Cyan
Get-Website | Format-Table Name,State,physicalPath,applicationPool -AutoSize
Write-Host "The original :8081 prod site is untouched." -ForegroundColor Green
