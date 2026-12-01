@echo off
setlocal EnableExtensions DisableDelayedExpansion
set "PAUSE_AT_END=1"
set "RESULT=0"
if /I "%~1"=="--no-pause" goto :no_pause
if /I "%~1"=="/no-pause" goto :no_pause
if /I "%~1"=="-nopause" goto :no_pause
goto :arguments
:no_pause
set "PAUSE_AT_END=0"
shift
:arguments
if not "%~1"=="" (
    echo Usage: clean.bat [--no-pause]
    set "RESULT=2"
    goto :finish
)
cd /d "%~dp0"
if errorlevel 1 (
    set "RESULT=1"
    goto :finish
)
powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "%~dp0tools\clean.ps1"
set "RESULT=%ERRORLEVEL%"
:finish
if not "%RESULT%"=="0" echo [FAIL] CLEAN. Exit code: %RESULT%
if "%PAUSE_AT_END%"=="1" pause
exit /b %RESULT%
