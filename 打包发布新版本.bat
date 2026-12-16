@echo off
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0release-update.ps1" %*
if errorlevel 1 (
    echo.
    echo [ERROR] Build failed.
    pause
    exit /b 1
)
echo.
pause
