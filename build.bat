@echo off
setlocal EnableExtensions DisableDelayedExpansion
set "PAUSE_AT_END=1"
set "RESULT=0"
set "BUILD_MODE=fast"
set "MODE_SET=0"

:arguments
if "%~1"=="" goto :start
if /I "%~1"=="dev" goto :dev
if /I "%~1"=="fast" goto :fast
if /I "%~1"=="release" goto :release
if /I "%~1"=="clean" goto :clean
if /I "%~1"=="--no-pause" goto :no_pause
if /I "%~1"=="/no-pause" goto :no_pause
if /I "%~1"=="-nopause" goto :no_pause
goto :unknown

:dev
if "%MODE_SET%"=="1" goto :unknown
set "MODE_SET=1"
set "BUILD_MODE=dev"
shift
goto :arguments

:fast
if "%MODE_SET%"=="1" goto :unknown
set "MODE_SET=1"
set "BUILD_MODE=fast"
shift
goto :arguments

:release
if "%MODE_SET%"=="1" goto :unknown
set "MODE_SET=1"
set "BUILD_MODE=release"
shift
goto :arguments

:clean
if "%MODE_SET%"=="1" goto :unknown
set "MODE_SET=1"
set "BUILD_MODE=clean"
shift
goto :arguments

:no_pause
set "PAUSE_AT_END=0"
shift
goto :arguments

:unknown
echo [FAIL] BUILD. Unknown argument: %~1
echo Usage: build.bat [dev ^| fast ^| release ^| clean] [--no-pause]
set "RESULT=2"
goto :finish

:start
cd /d "%~dp0"
if errorlevel 1 goto :directory_failed
powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "%~dp0tools\build.ps1" -Mode "%BUILD_MODE%"
set "RESULT=%ERRORLEVEL%"
goto :finish

:directory_failed
echo [FAIL] BUILD. Cannot switch to the source directory.
set "RESULT=1"
goto :finish

:finish
echo.
if not "%RESULT%"=="0" goto :failed
echo [PASS] BUILD completed successfully.
goto :pause_or_exit

:failed
echo [FAIL] BUILD. Exit code: %RESULT%

:pause_or_exit
echo.
if "%PAUSE_AT_END%"=="1" pause
exit /b %RESULT%
