@echo off
rem Double-click to install FocusGuard. Asks for administrator rights, then for your PIN and your son's account.
setlocal
cd /d "%~dp0"
net session >nul 2>&1
if %errorlevel% neq 0 (
  powershell -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
  exit /b
)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install-wizard.ps1"
echo.
pause
