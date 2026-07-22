<#
  Publish.ps1 - (re)publish the app to the IIS site root and re-apply the production web.config.
  Run from a normal PowerShell (no admin needed) on the build machine.
  For an UPDATE to a live site: stop the app pool first (Stop-WebAppPool GRC-ERP) so files aren't locked,
  run this, then start it again (Start-WebAppPool GRC-ERP).
#>
$ErrorActionPreference = 'Stop'
$src    = 'D:\New G&R\src\GRC.Web\GRC.Web.csproj'
$out    = 'D:\GRC-ERP\app'
$deploy = 'D:\New G&R\deploy'

Write-Host "Publishing to $out ..." -ForegroundColor Cyan
dotnet publish $src -c Release -o $out --nologo
if ($LASTEXITCODE -ne 0) { Write-Host "publish FAILED" -ForegroundColor Red; exit 1 }

# 'dotnet publish' regenerates a plain web.config - re-apply the production one (Production env + logging).
Copy-Item "$deploy\web.config" "$out\web.config" -Force
Write-Host "Re-applied production web.config." -ForegroundColor Cyan

# Note: your server's appsettings.Production.json (real secrets) is left untouched.
if (-not (Test-Path "$out\appsettings.Production.json")) {
    Write-Host "NOTE: $out\appsettings.Production.json is missing - copy it from $deploy and fill in the values." -ForegroundColor Yellow
}
Write-Host "DONE." -ForegroundColor Green
