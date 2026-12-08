@echo off
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Uninstall.ps1"
set "exitCode=%errorlevel%"
pause
exit /b %exitCode%
