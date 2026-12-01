@echo off
setlocal EnableExtensions DisableDelayedExpansion
cd /d "%~dp0" || exit /b 1
set "MODE=both"
if /I "%~1"=="--no-pause" goto run
if not "%~1"=="" set "MODE=%~1"
:run
powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "%~dp0run.ps1" -Mode "%MODE%"
set "RESULT=%ERRORLEVEL%"
if /I "%~1"=="--no-pause" exit /b %RESULT%
if /I not "%~2"=="--no-pause" pause
exit /b %RESULT%
