@echo off
if /i "%~1"=="-ValidateOnly" goto validate
chcp 65001 >nul
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0uninstall.ps1"
set "RESULT=%ERRORLEVEL%"
echo.
if not "%RESULT%"=="0" echo Удаление завершилось с ошибкой.
pause
exit /b %RESULT%
:validate
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0uninstall.ps1" -ValidateOnly
exit /b %ERRORLEVEL%
