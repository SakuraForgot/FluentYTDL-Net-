@echo off
rem Builds and opens the desktop dev instance. Options: see README.md.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\run-dev.ps1" %*
set "RUN_DEV_EXIT=%ERRORLEVEL%"
if "%RUN_DEV_EXIT%"=="0" goto done
echo.
echo [run-dev] Failed with exit code %RUN_DEV_EXIT%. See the messages above.
rem Keep the window open when started by double-click; set RUN_DEV_NO_PAUSE=1 in automation.
if not defined RUN_DEV_NO_PAUSE pause
:done
exit /b %RUN_DEV_EXIT%
