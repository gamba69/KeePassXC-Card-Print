@echo off
setlocal EnableExtensions DisableDelayedExpansion
set "ROOT=%~dp0"
set "APP="
for /f "usebackq delims=" %%P in (`powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "%ROOT%tools\run-local.ps1"`) do set "APP=%ROOT%%%P"
if not defined APP goto :missing
if not exist "%APP%" goto :missing
start "" "%APP%" %*
exit /b %ERRORLEVEL%
:missing
echo No completed executable found. Run build.bat first.
pause
exit /b 1
