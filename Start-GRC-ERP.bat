@echo off
title G^&R Construction ERP - Server
cd /d "D:\New G&R"
set ASPNETCORE_ENVIRONMENT=Development
set ASPNETCORE_URLS=http://0.0.0.0:5050

echo ================================================================
echo   G^&R Construction ERP  -  starting server
echo.
echo   On this PC:        http://localhost:5050
echo   On your laptop:    http://192.168.102.5:5050
echo.
echo   (Sign in:  admin  /  ChangeMe!2026)
echo   Keep this window open. Close it to stop the server.
echo ================================================================
echo.

dotnet run --project "src\GRC.Web" --no-launch-profile
pause
