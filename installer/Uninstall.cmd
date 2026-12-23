@echo off
rem Double-click to remove FocusGuard. Asks for administrator rights, then for your PIN.
setlocal
cd /d "%~dp0"
net session >nul 2>&1
if %errorlevel% neq 0 (
  powershell -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
  exit /b
)
powershell -NoProfile -ExecutionPolicy Bypass -Command "$typed = Read-Host 'Parent PIN' -AsSecureString; $pin = (New-Object System.Management.Automation.PSCredential('parent', $typed)).GetNetworkCredential().Password; $wipe = Read-Host 'Also delete your settings and apps list? Only say Y if you will not install FocusGuard again (Y/N)'; if ($wipe -match '^[Yy]') { & '%~dp0uninstall.ps1' -Pin $pin } else { & '%~dp0uninstall.ps1' -Pin $pin -KeepSettings }"
echo.
pause
