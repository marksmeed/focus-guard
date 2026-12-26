<#
.SYNOPSIS
  Signs a second account in to real Windows (over Remote Desktop to the same machine) and out again, and checks that the
  Activity list says so once each, also when FocusGuard is ended in between. Only for a throwaway test machine.
.PARAMETER Build
  Folder with the published service, tray and install.ps1.
#>
param([Parameter(Mandatory)] [string] $Build)

$ErrorActionPreference = 'Stop'
$pin = '4821'
$failures = @()

function Send([hashtable] $request) {
    $request.pin = $pin
    $pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', 'FocusGuard', [System.IO.Pipes.PipeDirection]::InOut)
    $pipe.Connect(5000)
    try {
        $writer = New-Object System.IO.StreamWriter($pipe); $writer.AutoFlush = $true
        $reader = New-Object System.IO.StreamReader($pipe)
        $writer.WriteLine(($request | ConvertTo-Json -Compress -Depth 10))
        return $reader.ReadLine() | ConvertFrom-Json
    } finally { $pipe.Dispose() }
}
function Check([string] $name, [int] $seconds, [scriptblock] $test) {
    $until = (Get-Date).AddSeconds($seconds)
    do { if (& $test) { Write-Host "PASS  $name"; return }; Start-Sleep -Milliseconds 500 } while ((Get-Date) -lt $until)
    Write-Host "FAIL  $name"; $script:failures += $name
}
function Noted([string] $kind) { @((Send @{ command = 'activity' }).activity | Where-Object { $_.kind -eq $kind }) }
function SamsSession {
    $line = query session 2>$null | Where-Object { $_ -match '\ssam\s+(\d+)\s' } | Select-Object -First 1
    if ($line -match '\ssam\s+(\d+)\s') { [int] $Matches[1] }
}
function SignSamIn {
    Start-Process mstsc.exe -ArgumentList '/v:127.0.0.2', '/w:800', '/h:600'
    $until = (Get-Date).AddSeconds(90)
    while (-not (SamsSession) -and (Get-Date) -lt $until) { Start-Sleep 1 }
    if (-not (SamsSession)) {
        query session | ForEach-Object { Write-Host "NOTE  $_" }
        Get-Process | Where-Object MainWindowTitle | ForEach-Object { Write-Host "NOTE  window: $($_.ProcessName) '$($_.MainWindowTitle)'" }
        throw 'The second account could not be signed in, so nothing was checked'
    }
}
function SignSamOut {
    logoff (SamsSession)
    $until = (Get-Date).AddSeconds(60)
    while ((SamsSession) -and (Get-Date) -lt $until) { Start-Sleep 1 }
    Get-Process mstsc -ErrorAction SilentlyContinue | Stop-Process -Force
}

$password = 'Fg-' + [guid]::NewGuid().ToString('N').Substring(0, 12) + '-9Z'
New-LocalUser sam -Password (ConvertTo-SecureString $password -AsPlainText -Force) | Out-Null
Add-LocalGroupMember Administrators -Member sam
Set-ItemProperty 'HKLM:\System\CurrentControlSet\Control\Terminal Server' fDenyTSConnections 0
Start-Service TermService
$client = 'HKCU:\Software\Microsoft\Terminal Server Client'
New-Item $client -Force | Out-Null
Set-ItemProperty $client AuthenticationLevelOverride 0 -Type DWord # Without asking about this machine's own certificate.
cmdkey /generic:TERMSRV/127.0.0.2 /user:"$env:COMPUTERNAME\sam" /pass:$password | Out-Null

& (Join-Path $Build 'install.ps1') -Pin $pin -EnforceUser $env:USERNAME
Start-Sleep 8
Check 'Whoever was here when FocusGuard was installed is not noted' 1 { -not (Noted 'SignedIn') -and -not (Noted 'SignedOut') }

SignSamIn
Check 'Signing in is noted' 20 { $n = Noted 'SignedIn'; $n.Count -eq 1 -and $n[0].itemName -eq 'sam' -and -not $n[0].detail }
Check 'Nobody has signed out yet' 1 { -not (Noted 'SignedOut') }

# FocusGuard ended and back, with the same people here.
Start-Sleep 3
$before = (Get-CimInstance Win32_Process -Filter "Name='FocusGuard.Service.exe'" | Where-Object CommandLine -match 'enforcer').ProcessId
Stop-Process -Id $before -Force
Check 'FocusGuard is back' 60 { try { $now = (Get-CimInstance Win32_Process -Filter "Name='FocusGuard.Service.exe'" | Where-Object CommandLine -match 'enforcer').ProcessId; $now -and $now -ne $before -and (Send @{ command = 'status' }).ok } catch { $false } }
Start-Sleep 10
Check 'FocusGuard starting again notes nobody' 1 { (Noted 'SignedIn').Count -eq 1 -and -not (Noted 'SignedOut') }

# Leaving the session signed in, the same as locking it or changing to another account.
tsdiscon (SamsSession)
Get-Process mstsc -ErrorAction SilentlyContinue | Stop-Process -Force
Check 'Leaving the screen is noted' 20 { $n = Noted 'ScreenLocked'; $n.Count -eq 1 -and $n[0].itemName -eq 'sam' }
Start-Process mstsc.exe -ArgumentList '/v:127.0.0.2', '/w:800', '/h:600'
Check 'Coming back is noted' 60 { $n = Noted 'ScreenUnlocked'; $n.Count -eq 1 -and $n[0].itemName -eq 'sam' }
Check 'Neither is signing in or out' 1 { (Noted 'SignedIn').Count -eq 1 -and -not (Noted 'SignedOut') }

$left = Get-Date
SignSamOut
Check 'Signing out is noted' 20 { $n = Noted 'SignedOut'; $n.Count -eq 1 -and $n[0].itemName -eq 'sam' }
Check 'With the right time' 1 { [Math]::Abs(([DateTimeOffset] (Noted 'SignedOut')[0].at - [DateTimeOffset] $left).TotalSeconds) -lt 45 }

SignSamIn
Check 'Signing in again is noted again' 20 { (Noted 'SignedIn').Count -eq 2 }
SignSamOut
Check 'And signing out again' 20 { (Noted 'SignedOut').Count -eq 2 }

Check 'In the right order' 1 { "$((Send @{ command = 'activity' }).activity | Where-Object kind -in 'SignedIn', 'SignedOut' | ForEach-Object kind)" -eq 'SignedOut SignedIn SignedOut SignedIn' }

(Send @{ command = 'activity' }).activity | ForEach-Object { Write-Host "ACTIVITY $($_.at) $($_.kind) $($_.itemName) $($_.detail)" }
if ($failures) { Write-Host "$($failures.Count) check(s) failed: $($failures -join ', ')"; exit 1 }
Write-Host 'All sign-in checks passed.'
exit 0 # Not the code that query session left behind.
