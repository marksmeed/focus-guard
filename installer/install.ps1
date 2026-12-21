<#
.SYNOPSIS
  Installs FocusGuard on this PC. Run from an administrator PowerShell, in the folder that holds the built files.

.EXAMPLE
  .\install.ps1 -Pin 4821 -EnforceUser Sam -Harden

.PARAMETER Pin
  The parent PIN (4 to 12 digits). Needed for overrides at the PC and for uninstalling.
.PARAMETER EnforceUser
  Windows user name(s) to apply the rules to, e.g. your son's account. Leave out to apply to every account.
.PARAMETER Harden
  Lock the services so that even an administrator can't stop them from Services or Task Manager.
.PARAMETER StartEnabled
  Start blocking straight away. Without it, FocusGuard starts in setup mode: nothing is closed, it only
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
if (Get-Service FocusGuard -ErrorAction SilentlyContinue) {
    throw 'FocusGuard is already installed. Run uninstall.ps1 first to update it.'
}

Write-Host 'Copying files...'
New-Item -ItemType Directory -Force -Path $installDir | Out-Null
Copy-Item -Path (Join-Path $source '*') -Destination $installDir -Recurse -Force

Write-Host 'Creating settings...'
New-Item -ItemType Directory -Force -Path $dataDir | Out-Null
# SYSTEM and Administrators can change settings; everyone else can only read them.
icacls $dataDir /inheritance:r /grant:r 'SYSTEM:(OI)(CI)F' 'Administrators:(OI)(CI)F' 'Users:(OI)(CI)RX' | Out-Null

& $serviceExe init-config
if ($LASTEXITCODE -ne 0) { throw 'Could not write the default settings.' }
& $serviceExe set-pin $Pin
if ($LASTEXITCODE -ne 0) { throw 'Could not set the parent PIN.' }

$configPath = Join-Path $dataDir 'config.json'
$config = Get-Content $configPath -Raw | ConvertFrom-Json
$config.enforcedUsers = @($EnforceUser)
$config.hardenServices = [bool]$Harden
$config.enabled = [bool]$StartEnabled
$config | ConvertTo-Json -Depth 10 | Set-Content -Path $configPath -Encoding UTF8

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
# With -Harden, the FocusGuard service locks both services' permissions itself within a few seconds.

Write-Host 'Starting the tray icon for every user at sign-in...'
New-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run' -Name 'FocusGuard' `
    -Value "`"$trayExe`"" -PropertyType String -Force | Out-Null
Start-Process $trayExe

Write-Host ''
Write-Host 'FocusGuard is installed and running.' -ForegroundColor Green
if (-not $StartEnabled) {
    Write-Host 'It is in setup mode: nothing will be closed until you turn blocking on in the Parent panel.' -ForegroundColor Yellow
}
Write-Host "Settings: $configPath"
