<#
  Open-Firewall-8081.ps1 - allow other PCs on your LAN to reach the ERP at http://<this-pc>:8081
  RUN AS ADMINISTRATOR (right-click PowerShell -> Run as administrator).
  Not needed if you only use the app on this same machine (localhost).
  Idempotent: safe to re-run. To undo: Remove-NetFirewallRule -DisplayName 'GRC-ERP 8081'.
#>

$ErrorActionPreference = 'Stop'
$Port     = 8081                 # must match the IIS site port in Setup-IIS.ps1
$RuleName = 'GRC-ERP 8081'

# must be elevated
$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) { Write-Host "ERROR: run this in an ELEVATED PowerShell (Run as administrator)." -ForegroundColor Red; exit 1 }

if (Get-NetFirewallRule -DisplayName $RuleName -ErrorAction SilentlyContinue) {
    Set-NetFirewallRule -DisplayName $RuleName -LocalPort $Port -Protocol TCP -Direction Inbound -Action Allow -Enabled True | Out-Null
    Write-Host "Updated existing firewall rule '$RuleName' (TCP $Port inbound, allow)." -ForegroundColor Cyan
} else {
    New-NetFirewallRule -DisplayName $RuleName -Direction Inbound -Protocol TCP -LocalPort $Port -Action Allow -Profile Any | Out-Null
    Write-Host "Created firewall rule '$RuleName' (TCP $Port inbound, allow)." -ForegroundColor Green
}

# show this PC's LAN addresses so you know what to type on the other machines
$ips = (Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue |
        Where-Object { $_.IPAddress -notlike '127.*' -and $_.IPAddress -notlike '169.254.*' }).IPAddress
Write-Host ""
Write-Host "Other PCs on the LAN can now open:" -ForegroundColor Green
foreach ($ip in $ips) { Write-Host ("   http://{0}:{1}/" -f $ip, $Port) -ForegroundColor Green }
Write-Host ("   http://{0}:{1}/   (by name)" -f $env:COMPUTERNAME, $Port) -ForegroundColor Green
