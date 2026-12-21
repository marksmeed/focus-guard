@echo off
rem Double-click to remove FocusGuard. Asks for administrator rights, then for your PIN.
setlocal
cd /d "%~dp0"
net session >nul 2>&1
if %errorlevel% neq 0 (
  powershell -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
  exit /b
)
powershell -NoProfile -ExecutionPolicy Bypass -Command "$pin = Read-Host 'Parent PIN'; & '%~dp0uninstall.ps1' -Pin $pin"
echo.
pause
