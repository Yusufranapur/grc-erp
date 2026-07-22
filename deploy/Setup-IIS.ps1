<#
  Setup-IIS.ps1 - creates the IIS site + app pool for G&R Construction ERP V2.1.
  RUN AS ADMINISTRATOR (right-click PowerShell -> Run as administrator, then run this script).
  Idempotent: safe to re-run; it updates the pool/site if they already exist.
#>

$ErrorActionPreference = 'Stop'

# ----------- settings (edit if needed) -----------
$SiteName     = 'GRC-ERP'
$AppPool      = 'GRC-ERP'
$Port         = 8081                       # change to 80 for the default site, or add an HTTPS binding (see README)
$PhysicalPath = 'D:\GRC-ERP\app'
# --------------------------------------------------

# 1) must be elevated
$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) { Write-Host "ERROR: run this in an ELEVATED PowerShell (Run as administrator)." -ForegroundColor Red; exit 1 }

# 2) IIS + ASP.NET Core Module present?
Import-Module WebAdministration -ErrorAction Stop
$ancm = Test-Path "$env:ProgramFiles\IIS\Asp.Net Core Module\V2\aspnetcorev2.dll"
if (-not $ancm) {
    Write-Host "WARNING: ASP.NET Core Module V2 not found. Install the ASP.NET Core 9 Hosting Bundle first:" -ForegroundColor Yellow
    Write-Host "  https://dotnet.microsoft.com/download/dotnet/9.0  (download 'Hosting Bundle'), then re-run this script." -ForegroundColor Yellow
    exit 1
}
if (-not (Test-Path "$PhysicalPath\GRC.Web.dll")) { Write-Host "ERROR: $PhysicalPath\GRC.Web.dll not found - run Publish.ps1 first." -ForegroundColor Red; exit 1 }

# 3) logs folder (stdout diagnostics)
New-Item -ItemType Directory -Force -Path "$PhysicalPath\logs" | Out-Null

# 4) app pool - No Managed Code (.NET Core), always running, ApplicationPoolIdentity
if (-not (Test-Path "IIS:\AppPools\$AppPool")) { New-WebAppPool -Name $AppPool | Out-Null }
Set-ItemProperty "IIS:\AppPools\$AppPool" -Name managedRuntimeVersion -Value ''
Set-ItemProperty "IIS:\AppPools\$AppPool" -Name startMode -Value 'AlwaysRunning'
Set-ItemProperty "IIS:\AppPools\$AppPool" -Name processModel.identityType -Value 'ApplicationPoolIdentity'

# 5) website
if (Test-Path "IIS:\Sites\$SiteName") {
    Set-ItemProperty "IIS:\Sites\$SiteName" -Name physicalPath -Value $PhysicalPath
    Set-ItemProperty "IIS:\Sites\$SiteName" -Name applicationPool -Value $AppPool
    Write-Host "Updated existing site '$SiteName'." -ForegroundColor Cyan
} else {
    New-Website -Name $SiteName -ApplicationPool $AppPool -PhysicalPath $PhysicalPath -Port $Port -Force | Out-Null
    Write-Host "Created site '$SiteName' on port $Port." -ForegroundColor Cyan
}

# 6) file permissions for the app-pool identity (read+execute on app, modify on logs)
$idn = "IIS APPPOOL\$AppPool"
& icacls "$PhysicalPath" /grant "${idn}:(OI)(CI)(RX)" /T /Q | Out-Null
& icacls "$PhysicalPath\logs" /grant "${idn}:(OI)(CI)(M)" /Q | Out-Null

# 7) start
Start-WebAppPool -Name $AppPool -ErrorAction SilentlyContinue
Start-Website -Name $SiteName -ErrorAction SilentlyContinue

Write-Host ""
Write-Host "DONE. Site '$SiteName' -> $PhysicalPath  (app pool '$AppPool', identity '$idn')." -ForegroundColor Green
Write-Host "Browse:  http://localhost:$Port/   (first request triggers DB migrate + seed; give it ~20s)" -ForegroundColor Green
Write-Host "If it errors, check $PhysicalPath\logs\stdout*.log" -ForegroundColor Green
