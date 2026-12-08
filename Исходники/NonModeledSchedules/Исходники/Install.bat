@echo off
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Install.ps1"
set "exitCode=%errorlevel%"
if not "%exitCode%"=="0" echo Installation failed.
pause
exit /b %exitCode%
