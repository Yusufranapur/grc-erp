<#
  Deploy-Local.ps1 - ONE-CLICK local deploy for G&R Construction ERP V2.1 (HTTP, no SSL).
  RUN AS ADMINISTRATOR (right-click PowerShell -> Run as administrator, then run this script).
  Does everything that needs elevation in one shot: IIS app pool + site, then the SQL login
  (which can only be created once the app pool exists), permissions, and start.
  Idempotent: safe to re-run. Assumes the elevating user is a SQL sysadmin on the instance.
#>

$ErrorActionPreference = 'Stop'

# ----------- settings (match Setup-IIS.ps1) -----------
$SiteName     = 'GRC-ERP'
$AppPool      = 'GRC-ERP'
$Port         = 8081
$PhysicalPath = 'D:\GRC-ERP\app'
$SqlInstance  = '.\SQLEXPRESS01'
# ------------------------------------------------------

# 1) elevation
$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) { Write-Host "ERROR: run this in an ELEVATED PowerShell (Run as administrator)." -ForegroundColor Red; exit 1 }

# 2) prerequisites
Import-Module WebAdministration -ErrorAction Stop
if (-not (Test-Path "$env:ProgramFiles\IIS\Asp.Net Core Module\V2\aspnetcorev2.dll")) {
    Write-Host "ERROR: ASP.NET Core 9 Hosting Bundle not installed. Get it from https://dotnet.microsoft.com/download/dotnet/9.0 (Hosting Bundle), then re-run." -ForegroundColor Red; exit 1
}
if (-not (Test-Path "$PhysicalPath\GRC.Web.dll")) { Write-Host "ERROR: $PhysicalPath\GRC.Web.dll not found - run Publish.ps1 first." -ForegroundColor Red; exit 1 }
if (-not (Get-Command sqlcmd -ErrorAction SilentlyContinue)) { Write-Host "ERROR: sqlcmd not found (install SQL command-line tools)." -ForegroundColor Red; exit 1 }

# 3) logs folder
New-Item -ItemType Directory -Force -Path "$PhysicalPath\logs" | Out-Null

# 4) app pool (No Managed Code / in-process, always running, ApplicationPoolIdentity)
if (-not (Test-Path "IIS:\AppPools\$AppPool")) { New-WebAppPool -Name $AppPool | Out-Null }
Set-ItemProperty "IIS:\AppPools\$AppPool" -Name managedRuntimeVersion -Value ''
Set-ItemProperty "IIS:\AppPools\$AppPool" -Name startMode -Value 'AlwaysRunning'
Set-ItemProperty "IIS:\AppPools\$AppPool" -Name processModel.identityType -Value 'ApplicationPoolIdentity'
Write-Host "App pool '$AppPool' ready." -ForegroundColor Cyan

# 5) website
if (Test-Path "IIS:\Sites\$SiteName") {
    Set-ItemProperty "IIS:\Sites\$SiteName" -Name physicalPath -Value $PhysicalPath
    Set-ItemProperty "IIS:\Sites\$SiteName" -Name applicationPool -Value $AppPool
    Write-Host "Site '$SiteName' updated." -ForegroundColor Cyan
} else {
    New-Website -Name $SiteName -ApplicationPool $AppPool -PhysicalPath $PhysicalPath -Port $Port -Force | Out-Null
    Write-Host "Site '$SiteName' created on port $Port." -ForegroundColor Cyan
}

# 6) permissions for the app-pool identity
$idn = "IIS APPPOOL\$AppPool"
& icacls "$PhysicalPath" /grant "${idn}:(OI)(CI)(RX)" /T /Q | Out-Null
& icacls "$PhysicalPath\logs" /grant "${idn}:(OI)(CI)(M)" /Q | Out-Null

# 7) SQL: DB + login for the (now-existing) app-pool identity + db_owner. Runs the companion .sql.
$sql = Join-Path $PSScriptRoot 'Setup-SqlLogin.sql'
Write-Host "Configuring SQL ($SqlInstance) via $sql ..." -ForegroundColor Cyan
& sqlcmd -S $SqlInstance -E -b -i "$sql"
if ($LASTEXITCODE -ne 0) { Write-Host "ERROR: SQL setup failed (are you a sysadmin on $SqlInstance?)." -ForegroundColor Red; exit 1 }

# 8) start
Restart-WebAppPool -Name $AppPool -ErrorAction SilentlyContinue
Start-WebAppPool   -Name $AppPool -ErrorAction SilentlyContinue
Start-Website      -Name $SiteName -ErrorAction SilentlyContinue

Write-Host ""
Write-Host "DEPLOYED. Browse http://localhost:$Port/  (first request migrates + seeds the DB, ~15s)." -ForegroundColor Green
Write-Host "Login: admin / (the SuperAdminPassword in $PhysicalPath\appsettings.Production.json) - then change it." -ForegroundColor Green
Write-Host "For other PCs on the LAN, run Open-Firewall-8081.ps1 (elevated)." -ForegroundColor Green
Write-Host "If the page errors, check $PhysicalPath\logs\stdout*.log" -ForegroundColor Green
