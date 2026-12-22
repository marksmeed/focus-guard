# Asks the questions install.ps1 needs, then runs it. Started by Install.cmd.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

# Files downloaded from the internet are marked as unsafe; clear that so Windows lets them run.
Get-ChildItem -Path $PSScriptRoot -Recurse -File | Unblock-File

Write-Host ''
Write-Host '=== FocusGuard setup ===' -ForegroundColor Cyan
Write-Host ''

function Read-Pin([string] $prompt) {
    $secure = Read-Host $prompt -AsSecureString
    $ptr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
    try { return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($ptr) }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($ptr) }
}

if (Get-Service FocusGuard -ErrorAction SilentlyContinue) {
    Write-Host 'FocusGuard is already installed. This will update it and keep your settings and apps list.'
    $pin = Read-Pin 'Parent PIN'
    & (Join-Path $PSScriptRoot 'install.ps1') -Pin $pin
    return
}

if (Test-Path (Join-Path $env:ProgramData 'FocusGuard\config.json')) {
    Write-Host 'Settings from an earlier FocusGuard install were found. They will be kept.'
    $pin = Read-Pin 'Parent PIN you used before'
    & (Join-Path $PSScriptRoot 'install.ps1') -Pin $pin
    return
}

$users = @(Get-LocalUser | Where-Object { $_.Enabled } | Select-Object -ExpandProperty Name)
Write-Host 'Which Windows account should FocusGuard apply to?'
for ($i = 0; $i -lt $users.Count; $i++) { Write-Host ("  {0}. {1}" -f ($i + 1), $users[$i]) }
Write-Host '  (If his account signs in with a Microsoft email, pick the name of his user folder in C:\Users.)'
$enforceUser = $null
while (-not $enforceUser) {
    $answer = Read-Host 'Type the number, or a user name'
    if ($answer -match '^\d+$' -and [int]$answer -ge 1 -and [int]$answer -le $users.Count) {
        $enforceUser = $users[[int]$answer - 1]
    }
    elseif ($answer.Trim().Length -gt 0) {
        $enforceUser = $answer.Trim()
    }
}

$pin = $null
while (-not $pin) {
    $first = Read-Pin 'Choose a parent PIN (4 to 12 digits)'
    if ($first -notmatch '^\d{4,12}$') { Write-Host 'The PIN must be 4 to 12 digits.' -ForegroundColor Yellow; continue }
    $second = Read-Pin 'Type the PIN again'
    if ($first -ne $second) { Write-Host 'Those did not match. Try again.' -ForegroundColor Yellow; continue }
    $pin = $first
}

Write-Host ''
Write-Host "FocusGuard will apply to: $enforceUser"
Write-Host 'It starts with blocking off: nothing is closed until you turn blocking on in the Parent panel.'
$go = Read-Host 'Install now? (Y/N)'
if ($go -notmatch '^[Yy]') { Write-Host 'Cancelled.'; return }

& (Join-Path $PSScriptRoot 'install.ps1') -Pin $pin -EnforceUser $enforceUser
