@echo off
REM ============================================================
REM  Opens Windows Firewall for the G&R Construction ERP (port 5050)
REM  so other devices on your network (e.g. your laptop) can connect.
REM  Run this ONCE. It will ask for administrator permission.
REM ============================================================

net session >nul 2>&1
if %errorlevel% neq 0 (
  echo Requesting administrator permission...
  powershell -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
  exit /b
)

netsh advfirewall firewall delete rule name="GRC ERP 5050" >nul 2>&1
netsh advfirewall firewall add rule name="GRC ERP 5050" dir=in action=allow protocol=TCP localport=5050

echo.
echo ============================================================
echo  Done. Port 5050 is now allowed through the firewall.
echo  Your laptop can reach the ERP at:  http://192.168.102.5:5050
echo ============================================================
echo.
pause
