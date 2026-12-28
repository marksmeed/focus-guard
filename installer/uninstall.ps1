<#
.SYNOPSIS
  Removes FocusGuard. Needs the parent PIN. Run from an administrator PowerShell.
.EXAMPLE
  .\uninstall.ps1 -Pin 4821
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Pin,
    [switch] $KeepSettings,
    # Make the child's Windows account an administrator again, if FocusGuard made it an ordinary one.
    [switch] $RestoreAccounts
)

$ErrorActionPreference = 'Stop'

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

# Gives a folder FocusGuard has locked back to administrators. One level at a time, because Windows can't look inside a
# folder before it has been taken back.
function Restore-Folder([string] $folder) {
    takeown /F $folder /A | Out-Null
    icacls $folder /reset /C /Q | Out-Null
    Get-ChildItem $folder -File -Force -ErrorAction SilentlyContinue | ForEach-Object {
        takeown /F $_.FullName /A | Out-Null
        icacls $_.FullName /reset /C /Q | Out-Null
    }
    Get-ChildItem $folder -Directory -Force -ErrorAction SilentlyContinue |
        Where-Object { -not ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) } | ForEach-Object { Restore-Folder $_.FullName }
}

if (Get-Service FocusGuard -ErrorAction SilentlyContinue) {
    if ($RestoreAccounts) {
        $reply = Send-FocusGuard @{ command = 'undoParentAccount'; pin = $Pin }
        if (-not $reply.ok) { throw "FocusGuard refused: $($reply.error)" }
    }
    Write-Host 'Asking FocusGuard to pause so it can be removed...'
    $reply = Send-FocusGuard @{ command = 'maintenance'; pin = $Pin; minutes = 30 }
    if (-not $reply.ok) { throw "FocusGuard refused: $($reply.error)" }
    Start-Sleep -Seconds 4 # Let the watchdogs see maintenance mode.

    foreach ($name in 'FocusGuardGuard', 'FocusGuard') {
        Stop-Service $name -Force -ErrorAction SilentlyContinue
        sc.exe delete $name | Out-Null
    }
}

# Take FocusGuard's website rules out of the browsers, and put back any lists this PC had before.
$service = Join-Path $env:ProgramFiles 'FocusGuard\FocusGuard.Service.exe'
if (Test-Path $service) { & $service remove-website-rules }

Get-Process FocusGuard.Tray -ErrorAction SilentlyContinue | Stop-Process -Force
Remove-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run' -Name 'FocusGuard' -ErrorAction SilentlyContinue
schtasks.exe /Delete /TN 'FocusGuard Health Check' /F 2>$null | Out-Null
# What puts FocusGuard back when it is removed without the PIN: a scheduled task, and the second copy it runs from.
schtasks.exe /End /TN 'FocusGuard Startup Check' 2>$null | Out-Null
schtasks.exe /Delete /TN 'FocusGuard Startup Check' /F 2>$null | Out-Null
Start-Sleep -Seconds 2
$recovery = Join-Path $env:ProgramFiles 'FocusGuard Recovery'
if (Test-Path $recovery) { takeown /F $recovery /R /A /D Y | Out-Null; icacls $recovery /reset /T /C /Q | Out-Null }
Remove-Item -Recurse -Force $recovery -ErrorAction SilentlyContinue
# FocusGuard locks its program folder; take it back first (it is locked again when FocusGuard starts).
if (Test-Path (Join-Path $env:ProgramFiles 'FocusGuard')) { takeown /F (Join-Path $env:ProgramFiles 'FocusGuard') /R /A /D Y | Out-Null; icacls (Join-Path $env:ProgramFiles 'FocusGuard') /reset /T /C /Q | Out-Null }
Remove-Item -Recurse -Force (Join-Path $env:ProgramFiles 'FocusGuard') -ErrorAction SilentlyContinue
# The record of Windows starts goes even when settings are kept, or a reinstall would report every start in between.
$boots = Join-Path $env:ProgramData 'FocusGuard\boots.json'
if (Test-Path $boots) {
    # Only this file is unlocked: the rest of the folder stays locked when settings are kept.
    takeown /F $boots /A | Out-Null
    icacls $boots /grant '*S-1-5-32-544:F' /Q | Out-Null
    Remove-Item -Force $boots -ErrorAction SilentlyContinue
}
if (-not $KeepSettings) {
    # The service keeps its folder locked; take it back before deleting it.
    $data = Join-Path $env:ProgramData 'FocusGuard'
    if (Test-Path $data) { Restore-Folder $data }
    Remove-Item -Recurse -Force (Join-Path $env:ProgramData 'FocusGuard') -ErrorAction SilentlyContinue
    Remove-Item -Recurse -Force 'HKLM:\SOFTWARE\FocusGuard', 'HKLM:\SOFTWARE\FocusGuardRecovery' -ErrorAction SilentlyContinue
}
# The sign-ins to homework websites, in each account's own folder. A link there could point anywhere, so it is left alone.
Get-ChildItem 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList' -ErrorAction SilentlyContinue | ForEach-Object {
    $profileFolder = $_.GetValue('ProfileImagePath')
    if (-not $profileFolder) { return }
    $own = Join-Path $profileFolder 'AppData\Local\FocusGuard'
    $signIns = Join-Path $own 'Homework'
    if ((Test-Path $signIns) -and -not (@($own, $signIns) | Where-Object { (Get-Item $_ -Force).Attributes -band [IO.FileAttributes]::ReparsePoint })) {
        # Its browser can take a few seconds to close after the tray has.
        for ($try = 0; $try -lt 10 -and (Test-Path $signIns); $try++) {
            if ($try) { Start-Sleep -Seconds 1 }
            try { [IO.Directory]::Delete($signIns, $true) } catch { }
        }
        if (Test-Path $signIns) { Write-Warning "Windows wouldn't delete $signIns. Restart the PC, then delete that folder yourself." }
    }
}
foreach ($mode in 'Minimal', 'Network') {
    foreach ($name in 'FocusGuard', 'FocusGuardGuard') {
        Remove-Item -Recurse -Force "HKLM:\SYSTEM\CurrentControlSet\Control\SafeBoot\$mode\$name" -ErrorAction SilentlyContinue
    }
}

Write-Host 'FocusGuard has been removed.' -ForegroundColor Green
