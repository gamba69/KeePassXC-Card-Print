@echo off
setlocal EnableExtensions DisableDelayedExpansion
cd /d "%~dp0" || exit /b 1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1"
set "RESULT=%ERRORLEVEL%"
if not "%RESULT%"=="0" echo [FAIL] Workbench failed. Exit code: %RESULT%
if /I not "%~1"=="--no-pause" pause
exit /b %RESULT%
