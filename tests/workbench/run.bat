@echo off
setlocal EnableExtensions DisableDelayedExpansion
set "EXE=%~dp0obj\publish\KeePassXCCardPrint.Workbench.exe"
if not exist "%EXE%" (
    echo [FAIL] Workbench executable not found:
    echo "%EXE%"
    echo Run build.bat and check for [PASS] before launching.
    pause
    exit /b 1
)
start "KPC Workbench" "%EXE%"
