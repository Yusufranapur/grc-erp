' ==========================================================================
'  Stop-GRC-ERP-Dev.vbs  -  stops the hidden DEV server running on :5050
'  (no window). Double-click to stop dev.
' ==========================================================================
Set sh = CreateObject("WScript.Shell")
sh.Run "powershell -NoProfile -WindowStyle Hidden -Command ""Get-NetTCPConnection -LocalPort 5050 -State Listen -ErrorAction SilentlyContinue | ForEach-Object { Stop-Process -Id $_.OwningProcess -Force -ErrorAction SilentlyContinue }""", 0, True
