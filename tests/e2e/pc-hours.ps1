<#
.SYNOPSIS
  Checks the PC's hours on real Windows: the warning, the lock (with programs left running), the covered screen after
  signing back in, and a parent allowing more time. It locks the screen it runs on, so only for a throwaway test machine.
.PARAMETER Build
  Folder with the published service, tray and install.ps1.
.PARAMETER Out
  Folder for pictures. They are also printed in the log as text (lines starting SHOT).
#>
param([Parameter(Mandatory)] [string] $Build, [Parameter(Mandatory)] [string] $Out)

$ErrorActionPreference = 'Stop'
$pin = '4821'
$failures = @()
New-Item -ItemType Directory -Force $Out | Out-Null
Add-Type -AssemblyName System.Windows.Forms, System.Drawing

function Send([hashtable] $request) {
    if (-not $request.ContainsKey('pin')) { $request.pin = $pin }
    $pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', 'FocusGuard', [System.IO.Pipes.PipeDirection]::InOut)
    $pipe.Connect(5000)
    try {
        $writer = New-Object System.IO.StreamWriter($pipe); $writer.AutoFlush = $true
        $reader = New-Object System.IO.StreamReader($pipe)
        $writer.WriteLine(($request | ConvertTo-Json -Compress -Depth 10))
        return $reader.ReadLine() | ConvertFrom-Json
    } finally { $pipe.Dispose() }
}
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class FgWindow {
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string type, string title);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
  public static bool Showing(string title) { var w = FindWindow(null, title); return w != IntPtr.Zero && IsWindowVisible(w); }
}
'@
function Status { (Send @{ command = 'status' }).status }
function Check([string] $name, [int] $seconds, [scriptblock] $test) {
    $until = (Get-Date).AddSeconds($seconds)
    do { if (& $test) { Write-Host "PASS  $name"; return }; Start-Sleep -Milliseconds 500 } while ((Get-Date) -lt $until)
    Write-Host "FAIL  $name"; $script:failures += $name
}
function Picture([string] $name) {
    try {
        $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
        $bmp = New-Object System.Drawing.Bitmap $b.Width, $b.Height
        [System.Drawing.Graphics]::FromImage($bmp).CopyFromScreen($b.X, $b.Y, 0, 0, $bmp.Size)
        $file = Join-Path $Out "$name.png"
        $bmp.Save($file, [System.Drawing.Imaging.ImageFormat]::Png)
        Write-Host "SHOT $name $([Convert]::ToBase64String([IO.File]::ReadAllBytes($file)))"
    } catch { Write-Host "NOTE  no picture of $name`: $_" }
}
$session = (Get-Process -Id $PID).SessionId
function SessionState {
    $line = query session 2>$null | Where-Object { $_ -match "\s$session\s+(\w+)" } | Select-Object -First 1
    if ($line -match "\s$session\s+(\w+)") { $Matches[1] } else { 'gone' }
}

Write-Host "This is session $session, $(SessionState)"
# Every change of the session's state, with its time, to compare with FocusGuard's own log at the end.
$watch = Start-Job -ArgumentList $session {
    param($session)
    $last = ''
    while ($true) {
        $line = query session 2>$null | Where-Object { $_ -match "\s$session\s+(\w+)" } | Select-Object -First 1
        $state = if ($line -match "\s$session\s+(\w+)") { $Matches[1] } else { 'gone' }
        if ($state -ne $last) { "$(Get-Date -Format 'HH:mm:ss.f') $state"; $last = $state }
        Start-Sleep -Milliseconds 200
    }
}
& (Join-Path $Build 'install.ps1') -Pin $pin -EnforceUser $env:USERNAME
Start-Sleep 8
Send @{ command = 'setDefaultGroup'; group = 'Always' } | Out-Null # This machine's own programs must keep running.
Send @{ command = 'setAutoSort'; enabled = $false } | Out-Null
$reply = Send @{ command = 'setEnabled'; enabled = $true }
if (-not $reply.ok) { throw "Could not turn blocking on: $($reply.error)" }

$soon = (Get-Date).AddHours(2)
[array] $later = @(@{ days = 0..6; start = $soon.ToString('HH:00:00'); end = $soon.AddHours(1).ToString('HH:00:00') })
Check 'Setting the hours needs the PIN' 1 { -not (Send @{ command = 'setPcHours'; pin = ''; pcHours = @{ on = $true; schedule = $later } }).ok }
Check 'Hours without any time are refused' 1 { -not (Send @{ command = 'setPcHours'; pcHours = @{ on = $true; schedule = @() } }).ok }
Check 'Asking for time on the account needs hours to be on' 1 { -not (Send @{ command = 'askForTime'; ruleId = '*pc*'; minutes = 30 }).ok }
Send @{ command = 'setPcHours'; pcHours = @{ on = $false; schedule = $later } } | Out-Null
Start-Sleep 3
Check 'Hours that are off do nothing' 1 { $s = Status; $s.pcAllowed -and -not $s.pcTime }

# ---- Someone is using the PC when the hours don't allow it any more
$work = Start-Process ping.exe -ArgumentList '-n 600 127.0.0.1' -PassThru -WindowStyle Hidden
$reply = Send @{ command = 'setPcHours'; pcHours = @{ on = $true; schedule = $later } }
Write-Host "NOTE  $($reply.confirm)"
Check 'The only account on the PC is limited: it asks first' 1 { -not $reply.ok -and $reply.confirm -like "*$env:USERNAME*" -and (Status).pcAllowed }
Send @{ command = 'setPcHours'; confirmed = $true; pcHours = @{ on = $true; schedule = $later } } | Out-Null
Check 'A minute of warning comes first' 5 { $t = (Status).pcTime; $t -and $t.secondsLeft -gt 40 -and -not $t.signedInOutside -and $t.opensAt }
Start-Sleep 4
Picture 'warning'
Check 'The time left shows in the corner of the screen' 3 { [FgWindow]::Showing('FocusCollie time left') }
Check 'The child can ask for more time' 1 { (Send @{ command = 'askForTime'; ruleId = '*pc*'; minutes = 30; pin = '' }).ok }
Check 'The parent sees the request' 3 { (Status).pendingRequests | Where-Object { $_.ruleId -eq '*pc*' -and $_.itemName -eq 'Time on the account' } }
Check 'The screen locks when the minute is up' 75 { (SessionState) -notin 'Active', 'gone' }
Write-Host "NOTE  the session is now $(SessionState)"
Check 'Programs keep running' 1 { -not $work.HasExited }
Check 'It is in the activity list' 5 { (Send @{ command = 'activity' }).activity | Where-Object kind -eq 'Locked' }

# ---- Signing back in, which Windows' own tscon does here without a password when SYSTEM runs it
# This machine can sign in again by itself within half a second of being locked, too quick for a look now and then, so
# what the watcher above saw counts as well.
function LocksSeen { @(Receive-Job $watch -Keep | Where-Object { $_ -match ' Disc$' }).Count }
function LockedSince([int] $before) { (SessionState) -notin 'Active', 'gone' -or (LocksSeen) -gt $before }
function SignIn {
    schtasks /create /tn FgSignIn /tr "$env:WINDIR\System32\tscon.exe $session /dest:console" /sc once /st 00:00 /ru SYSTEM /f | Out-Null
    schtasks /run /tn FgSignIn | Out-Null
}
SignIn
Check 'Signed back in: the screen is covered' 15 { (Status).pcTime.signedInOutside }
Start-Sleep 5
Picture 'cover'
Send @{ command = 'startOverride'; kind = 'UnlockItem'; ruleId = '*pc*'; minutes = 30 } | Out-Null
Check 'A parent allows time: no more countdown' 5 { $s = Status; $s.pcAllowed -and -not $s.pcTime -and -not $s.pendingRequests }
Start-Sleep 5
Check 'The screen stays on' 1 { (SessionState) -eq 'Active' }
Picture 'allowed'

# ---- Asked for before the time is up: more time comes after what is left, so 15 minutes and then 30 is about 45
Send @{ command = 'startOverride'; kind = 'UnlockItem'; ruleId = '*pc*'; minutes = 15 } | Out-Null
Check 'The child asks with 15 minutes left' 1 { (Send @{ command = 'askForTime'; ruleId = '*pc*'; minutes = 30; pin = '' }).ok }
Send @{ command = 'startOverride'; kind = 'UnlockItem'; ruleId = '*pc*'; minutes = 30 } | Out-Null
Check 'A yes comes after the time that was left' 5 {
    $until = (Status).activeOverrides | Where-Object ruleId -eq '*pc*' | ForEach-Object { ([DateTimeOffset] $_.until - [DateTimeOffset]::Now).TotalMinutes }
    $until -gt 43 -and $until -lt 46
}

# ---- A parent locks it by hand: at once, with no hours set, and with blocking off
# Before the parts below, which leave Windows' own lock on, where there is nothing left to lock.
Send @{ command = 'clearOverrides' } | Out-Null
Send @{ command = 'setPcHours'; pcHours = @{ on = $false; schedule = $later } } | Out-Null
Send @{ command = 'setEnabled'; enabled = $false } | Out-Null
Check 'Signed in, unlocked, with no hours set' 15 { (SessionState) -eq 'Active' -and -not (Status).pcTime -and -not (Get-Process LogonUI -ErrorAction SilentlyContinue | Where-Object SessionId -eq $session) }
Check 'Locking it needs the PIN' 1 { -not (Send @{ command = 'setParentLock'; pin = ''; enabled = $true }).ok }
Check 'Turning the PIN off can only be done from a phone' 1 { -not (Send @{ command = 'setPinAtPc'; enabled = $false }).ok -and -not (Status).pinOff }
$locks = LocksSeen
Send @{ command = 'setParentLock'; enabled = $true } | Out-Null
Check 'A parent locks it: no notice, also with blocking off' 10 { LockedSince $locks }
Check 'The child cannot ask for time instead' 1 { -not (Send @{ command = 'askForTime'; ruleId = '*pc*'; minutes = 30; pin = '' }).ok }
SignIn
Check 'Signed back in: the screen is covered again' 15 { $t = (Status).pcTime; $t.signedInOutside -and $t.byParent }
Start-Sleep 5
Picture 'cover-by-parent'
Send @{ command = 'setParentLock'; enabled = $false } | Out-Null
Check 'Unlocked with the PIN: the cover goes' 5 { $s = Status; $s.pcAllowed -and -not $s.pcTime -and -not $s.parentLock }
Start-Sleep 5
Check 'The screen stays on after unlocking' 1 { (SessionState) -eq 'Active' }
# A lock with an end time
Send @{ command = 'setParentLock'; enabled = $true; endMinutes = 1 } | Out-Null
Check 'Locked again, with an end time' 5 { $s = Status; $s.parentLock.until -and $s.pcOpensAt -and -not $s.pcAllowed }
Check 'The lock ends by itself' 75 { $s = Status; $s.pcAllowed -and -not $s.parentLock }
$lastCover = Get-Date # At the latest.
SignIn
Check 'Signed in after it ended: nothing covers the screen' 15 { (SessionState) -eq 'Active' -and -not (Status).pcTime }
# Back to how it was.
Send @{ command = 'setEnabled'; enabled = $true } | Out-Null
Send @{ command = 'setPcHours'; confirmed = $true; pcHours = @{ on = $true; schedule = $later } } | Out-Null
Send @{ command = 'startOverride'; kind = 'UnlockItem'; ruleId = '*pc*'; minutes = 30 } | Out-Null
Check 'Hours are back on, with time allowed' 5 { $s = Status; $s.pcAllowed -and -not $s.pcTime }

# ---- Ending FocusGuard during the minute of notice doesn't give another one
Send @{ command = 'clearOverrides' } | Out-Null
Check 'Extra time ended early: a warning again' 5 { (Status).pcTime }
$locks = LocksSeen
Get-CimInstance Win32_Process -Filter "Name='FocusGuard.Service.exe'" | Where-Object CommandLine -match 'enforcer' | ForEach-Object { Stop-Process -Id $_.ProcessId -Force }
Check 'FocusGuard ended: it locks as soon as it is back' 35 { LockedSince $locks }

# ---- Ending the cover, with Windows' own ways to lock turned off
$policies = 'Software\Microsoft\Windows\CurrentVersion\Policies\System'
New-Item "HKCU:\$policies" -Force | Out-Null
Set-ItemProperty "HKLM:\$policies" HideFastUserSwitching 1 -Type DWord
Set-ItemProperty "HKCU:\$policies" DisableLockWorkstation 1 -Type DWord
# After three covers, and FocusGuard ended, the screen locks at once without a cover, until five minutes after the last one.
# So there is time allowed until then, less the minute of notice.
Send @{ command = 'startOverride'; kind = 'UnlockItem'; ruleId = '*pc*'; minutes = 30 } | Out-Null
SignIn
Check 'Allowed meanwhile: signed in and unlocked' 15 { (SessionState) -eq 'Active' -and -not (Status).pcTime -and -not (Get-Process LogonUI -ErrorAction SilentlyContinue | Where-Object SessionId -eq $session) }
$wait = [int][Math]::Max(0, ($lastCover.AddSeconds(245) - (Get-Date)).TotalSeconds)
Write-Host "NOTE  waiting $wait seconds, so that signing in gives a cover again"
Start-Sleep $wait
$locks = LocksSeen
Send @{ command = 'clearOverrides' } | Out-Null
Check 'It locks with locking turned off' 75 { LockedSince $locks }
SignIn
Check 'Signed in again with locking turned off: the screen is covered' 15 { (SessionState) -eq 'Active' -and (Status).pcTime.signedInOutside }
$signedIn = Get-Date
$script:steps = ''
$locks = LocksSeen
# This cover is for 30 seconds, and a missing one is noticed after 20. So there must have been time left on it: at 0 it ends by itself.
# (It is that short because three were used by now. That needs this machine to have signed itself in during the lock with an end time.)
$script:lastLeft = 0
Check 'Without the cover it locks early' 25 { Get-Process FocusGuard.Tray -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue; $left = (Status).pcTime.secondsLeft; if ($left) { $script:lastLeft = $left }; $script:steps += " $([int]((Get-Date) - $signedIn).TotalSeconds)s:$left"; (LockedSince $locks) -and $script:lastLeft -gt 4 }
Write-Host "NOTE  time since signing in, and seconds the cover had left:$steps"
Write-Host "NOTE  locked after $([int]((Get-Date) - $signedIn).TotalSeconds) s; HideFastUserSwitching is now '$((Get-ItemProperty "HKLM:\$policies").HideFastUserSwitching)', DisableLockWorkstation '$((Get-ItemProperty "HKCU:\$policies").DisableLockWorkstation)'"

# ---- Something signs the account in again after every lock, so FocusGuard locks it from inside, after taking out the settings that prevent that
Send @{ command = 'startOverride'; kind = 'UnlockItem'; ruleId = '*pc*'; minutes = 30 } | Out-Null
SignIn
Check 'Allowed again: signed in' 15 { (SessionState) -eq 'Active' }
$winlogon = Get-ItemProperty 'HKLM:\Software\Microsoft\Windows NT\CurrentVersion\Winlogon'
Write-Host "NOTE  this machine signs in by itself: AutoAdminLogon '$($winlogon.AutoAdminLogon)', ForceAutoLogon '$($winlogon.ForceAutoLogon)'"
$again = Join-Path $env:RUNNER_TEMP 'again.cmd'
Set-Content $again "@echo off`r`n:again`r`n%WINDIR%\System32\tscon.exe $session /dest:console`r`nping -n 2 127.0.0.1 >nul`r`ngoto again"
schtasks /create /tn FgAgain /tr $again /sc once /st 00:00 /ru SYSTEM /f 2>$null | Out-Null
schtasks /run /tn FgAgain | Out-Null
Send @{ command = 'clearOverrides' } | Out-Null
Check 'Signed in again after every lock: FocusGuard turns locking the screen back on' 160 { -not (Get-ItemProperty "HKCU:\$policies").DisableLockWorkstation -and -not (Get-ItemProperty "HKLM:\$policies").HideFastUserSwitching }
Start-Sleep 5
# Locked from inside, the session stays connected behind Windows' lock screen. A lock that doesn't hold shows as Disc.
$states = 1..30 | ForEach-Object { SessionState; Start-Sleep -Milliseconds 300 }
Write-Host "NOTE  the session over 10 seconds: $states"
Check 'It then stays locked, without locking again and again' 1 { -not (Status).pcTime -and -not ($states | Where-Object { $_ -ne 'Active' }) }
Check 'Apps were not closed instead' 1 { -not ((Send @{ command = 'activity' }).activity | Where-Object { $_.detail -like "Windows didn't let*" }) }
schtasks /end /tn FgAgain | Out-Null
schtasks /delete /tn FgAgain /f | Out-Null

Send @{ command = 'setPcHours'; pcHours = @{ on = $false; schedule = $later } } | Out-Null

# ---- A parent's lock is still there after FocusGuard was ended
Send @{ command = 'setParentLock'; enabled = $true } | Out-Null
Get-CimInstance Win32_Process -Filter "Name='FocusGuard.Service.exe'" | Where-Object CommandLine -match 'enforcer' | ForEach-Object { Stop-Process -Id $_.ProcessId -Force }
Start-Sleep 2
Check "FocusGuard ended: a parent's lock is still on when it is back" 35 { try { $s = Status; $s.parentLock -and -not $s.pcAllowed } catch { $false } }
Send @{ command = 'setParentLock'; enabled = $false } | Out-Null

# Not the locks before that one: this machine signs in again within a second, and those are too short to be noted. Unlocking is checked in sign-ins.ps1.
Check "Windows' own lock, which held, is noted" 1 { @((Send @{ command = 'activity' }).activity | Where-Object kind -eq 'ScreenLocked').Count -ge 1 }
Check 'Locking and unlocking was never taken for signing in or out' 1 { -not ((Send @{ command = 'activity' }).activity | Where-Object kind -in 'SignedIn', 'SignedOut') }
Stop-Process -Id $work.Id -Force -ErrorAction SilentlyContinue
Stop-Job $watch
Receive-Job $watch | ForEach-Object { Write-Host "STATE $_" }
(Send @{ command = 'activity' }).activity | ForEach-Object { Write-Host "ACTIVITY $($_.at) $($_.kind) $($_.itemName) $($_.detail)" }
Get-WinEvent -FilterHashtable @{ LogName = 'Application'; Level = 1, 2, 3; StartTime = (Get-Date).AddMinutes(-10) } -ErrorAction SilentlyContinue |
    Where-Object { $_.ProviderName -like '*FocusGuard*' } | Sort-Object TimeCreated | ForEach-Object { Write-Host "EVENT $($_.TimeCreated.ToString('HH:mm:ss.f')) $($_.LevelDisplayName) $($_.Message -replace '\s+', ' ')" }
if ($failures) { Write-Host "$($failures.Count) check(s) failed: $($failures -join ', ')"; exit 1 }
Write-Host 'All PC hours checks passed.'
