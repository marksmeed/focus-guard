<#
.SYNOPSIS
  Installs FocusGuard on this PC, or updates it in place if it is already installed (settings are kept). Run from an administrator PowerShell, in the folder that holds the built files.

.EXAMPLE
  .\install.ps1 -Pin 4821 -EnforceUser Sam -Harden

.PARAMETER Pin
  The parent PIN (4 to 12 digits). Needed for overrides at the PC and for uninstalling.
.PARAMETER EnforceUser
  Windows user name(s) to apply the rules to, e.g. your son's account. Leave out to apply to every account.
.PARAMETER Harden
  Lock the services so that even an administrator can't stop them from Services or Task Manager.
.PARAMETER StartEnabled
  Start blocking straight away. Without it, FocusGuard starts with blocking off: nothing is closed, it only
  lists the apps that run so you can sort them in the Parent panel, then turn blocking on with your PIN.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [ValidatePattern('^\d{4,12}$')] [string] $Pin,
    [string[]] $EnforceUser = @(),
    [switch] $Harden,
    [switch] $StartEnabled
)

$ErrorActionPreference = 'Stop'

$principal = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this script from an administrator PowerShell window.'
}

$installDir = Join-Path $env:ProgramFiles 'FocusGuard'
$dataDir = Join-Path $env:ProgramData 'FocusGuard'
$serviceExe = Join-Path $installDir 'FocusGuard.Service.exe'
$trayExe = Join-Path $installDir 'FocusGuard.Tray.exe'
$source = $PSScriptRoot

if (-not (Test-Path (Join-Path $source 'FocusGuard.Service.exe'))) {
    throw "FocusGuard.Service.exe was not found next to this script ($source)."
}
function Send-FocusGuard([hashtable] $request) {
    $pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', 'FocusGuard', [System.IO.Pipes.PipeDirection]::InOut)
    $pipe.Connect(5000)
    try {
        $writer = New-Object System.IO.StreamWriter($pipe)
        $writer.AutoFlush = $true
        $reader = New-Object System.IO.StreamReader($pipe)
        $writer.WriteLine(($request | ConvertTo-Json -Compress))
        return $reader.ReadLine() | ConvertFrom-Json
    }
    finally {
        $pipe.Dispose()
    }
}

if (Get-Service FocusGuard -ErrorAction SilentlyContinue) {
    # Update in place: pause FocusGuard with the PIN, swap the files, start it again. Settings stay as they are.
    Write-Host 'FocusGuard is already installed: updating it and keeping your settings...'
    $reply = Send-FocusGuard @{ command = 'maintenance'; pin = $Pin; minutes = 15 }
    if (-not $reply.ok) { throw "FocusGuard refused: $($reply.error)" }
    Start-Sleep -Seconds 4 # Let the watchdogs see maintenance mode.

    Get-Process FocusGuard.Tray -ErrorAction SilentlyContinue | Stop-Process -Force
    Stop-Service FocusGuardGuard -Force
    Stop-Service FocusGuard -Force
    Start-Sleep -Seconds 2

    # FocusGuard locks its program folder; take it back first (it is locked again when FocusGuard starts).
    if (Test-Path $installDir) { takeown /F $installDir /R /A /D Y | Out-Null; icacls $installDir /reset /T /C /Q | Out-Null }
    Copy-Item -Path (Join-Path $source '*') -Destination $installDir -Recurse -Force

    Start-Service FocusGuard
    Start-Service FocusGuardGuard
    Start-Sleep -Seconds 2
    $reply = Send-FocusGuard @{ command = 'endMaintenance'; pin = $Pin }
    if (-not $reply.ok) { Write-Warning "Could not end maintenance mode ($($reply.error)); it ends by itself within 15 minutes." }
    Start-Process $trayExe

    Write-Host ''
    Write-Host 'FocusGuard has been updated. Your settings and apps list are unchanged.' -ForegroundColor Green
    return
}

Write-Host 'Copying files...'
New-Item -ItemType Directory -Force -Path $installDir | Out-Null
# FocusGuard locks its program folder; take it back first (it is locked again when FocusGuard starts).
if (Test-Path $installDir) { takeown /F $installDir /R /A /D Y | Out-Null; icacls $installDir /reset /T /C /Q | Out-Null }
Copy-Item -Path (Join-Path $source '*') -Destination $installDir -Recurse -Force

Write-Host 'Creating settings...'
$configPath = Join-Path $dataDir 'config.json'
if (-not (Test-Path $configPath)) {
    New-Item -ItemType Directory -Force -Path $dataDir | Out-Null
    # Open to SYSTEM and Administrators while the first settings are written (groups by SID, for any language).
    # The service locks the folder when it starts, so after that only FocusGuard can change it.
    icacls $dataDir /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' /Q | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not set permissions on the settings folder.' }
}

$keptSettings = Test-Path $configPath
if ($keptSettings) {
    # Settings kept from an earlier install: keep them as they are, but only with the PIN that goes with them.
    Write-Host 'Found your settings from before; keeping them.'
    $Pin | & $serviceExe verify-pin - | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'That is not the PIN for the settings kept from before. Use your old PIN.' }
}
else {
    & $serviceExe init-config
    if ($LASTEXITCODE -ne 0) { throw 'Could not write the default settings.' }
    & $serviceExe set-pin $Pin
    if ($LASTEXITCODE -ne 0) { throw 'Could not set the parent PIN.' }

    $config = Get-Content $configPath -Raw | ConvertFrom-Json
    $config.enforcedUsers = @($EnforceUser)
    $config.hardenServices = [bool]$Harden
    $config.enabled = [bool]$StartEnabled
    $config | ConvertTo-Json -Depth 10 | Set-Content -Path $configPath -Encoding UTF8
}

Write-Host 'Creating the two services...'
foreach ($svc in @(
        @{ Name = 'FocusGuard'; Role = 'enforcer'; Display = 'FocusGuard'; Description = 'Limits which apps and websites can be used, and when.' },
        @{ Name = 'FocusGuardGuard'; Role = 'guard'; Display = 'FocusGuard Guard'; Description = 'Keeps the FocusGuard service running.' })) {
    New-Service -Name $svc.Name -BinaryPathName "`"$serviceExe`" --role $($svc.Role)" `
        -DisplayName $svc.Display -Description $svc.Description -StartupType Automatic | Out-Null
    sc.exe failure $svc.Name reset= 60 actions= restart/1000/restart/1000/restart/1000 | Out-Null
}

Start-Service FocusGuard
Start-Service FocusGuardGuard
if ($keptSettings) {
    # Removing FocusGuard paused it, and that is in the settings kept: end it now rather than when it runs out.
    Start-Sleep -Seconds 2
    try { $reply = Send-FocusGuard @{ command = 'endMaintenance'; pin = $Pin } }
    catch { $reply = @{ ok = $false; error = "$_" } }
    if (-not $reply.ok) { Write-Warning "Could not end maintenance mode ($($reply.error)); it ends by itself within 30 minutes." }
}
# With -Harden, the FocusGuard service locks both services' permissions itself within a few seconds.

Write-Host 'Starting the tray icon for every user at sign-in...'
New-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run' -Name 'FocusGuard' `
    -Value "`"$trayExe`"" -PropertyType String -Force | Out-Null
Start-Process $trayExe

Write-Host ''
Write-Host 'FocusGuard is installed and running.' -ForegroundColor Green
if (-not $StartEnabled) {
    Write-Host 'Blocking is off: nothing will be closed until you turn blocking on in the Parent panel.' -ForegroundColor Yellow
}
Write-Host "Settings: $configPath"
