' ==========================================================================
'  Start-GRC-ERP-Hidden.vbs
'  Launches the G&R Construction ERP DEV server on http://localhost:5050
'  with NO visible console/terminal window.
'  Double-click this file to start dev in the background.
'  To stop it: Task Manager -> end the "dotnet" process, or run Stop-GRC-ERP-Dev.
' ==========================================================================
Set sh = CreateObject("WScript.Shell")
sh.CurrentDirectory = "D:\New G&R"
' 0 = hidden window, False = don't wait. The dev server keeps running in the background.
sh.Run "cmd /c set ASPNETCORE_ENVIRONMENT=Development&& set ASPNETCORE_URLS=http://0.0.0.0:5050&& dotnet run --project ""src\GRC.Web"" --no-launch-profile", 0, False
