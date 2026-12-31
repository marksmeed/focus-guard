<#
.SYNOPSIS
  Checks the cover for a blocked app that won't close, on real Windows. A DEBUG service build has a test hook
  (FOCUSGUARD_TEST_UNCLOSABLE) that makes one named app's close count as refused, so a PC with nothing stopping
  FocusGuard can still exercise the cover. A quick reopen of a stuck app skips the repeat warning by design
  (StuckWarnings.Again, 30 min) and a reprieve lasts 10 min, so the warning and the cover cannot both be driven in one
  short run; each gets its own run on its own runner, chosen by -Cover.
  Default (DEBUG build): the warning that names the app, then a parent clearing it with the PIN at the real tray window,
  and that the account's own lock still wins during the reprieve.
  -Cover (DEBUG build): the warning, the lock when the minute is up, the cover that names the app after signing in, and
  the cover going once the app is closed.
  -Released (RELEASE build): only that the test hook is ignored (the blocked app just closes, no cover).
  It locks the screen it runs on, so only for a throwaway test machine.
.PARAMETER Build
  Folder with the published service and tray, plus install.ps1 and uninstall.ps1.
.PARAMETER Released
  Pass this with a RELEASE build: it checks only that the test hook is ignored.
.PARAMETER Cover
  Pass this with a DEBUG build to drive the warning-lock-cover flow (the PIN flow is the default).
.PARAMETER Out
  Folder for pictures. They are also printed in the log as text (lines starting SHOT).
#>
param(
    [Parameter(Mandatory)] [string] $Build,
    [switch] $Released,
    [switch] $Cover,
    [Parameter(Mandatory)] [string] $Out)

$ErrorActionPreference = 'Stop'
$pin = '4821'
$failures = @()
$Build = (Resolve-Path $Build).Path
New-Item -ItemType Directory -Force $Out | Out-Null
Add-Type -AssemblyName System.Windows.Forms, System.Drawing, UIAutomationClient, UIAutomationTypes

# The one app the hook treats as unable to close. Matched by the rule's name, which for an app we have never seen is its
# file name without the extension. We set its group before starting it, so it stays unseen and that name is used.
$appName = 'FgStuckApp'
$appExe = Join-Path $env:ProgramFiles "FgStuck\$appName.exe"
$warnTitle = "Close $appName to carry on"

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
function Status { (Send @{ command = 'status' }).status }
function PcTime { (Status).pcTime }
function Check([string] $name, [int] $seconds, [scriptblock] $test) {
    $until = (Get-Date).AddSeconds($seconds)
    do { if (& $test) { Write-Host "PASS  $name"; return $true }; Start-Sleep -Milliseconds 500 } while ((Get-Date) -lt $until)
    Write-Host "FAIL  $name"; $script:failures += $name; return $false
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
Add-Type @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices;
public static class Win {
  [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] static extern void mouse_event(uint f, uint x, uint y, uint d, IntPtr e);
  delegate bool Each(IntPtr h, IntPtr p);
  [DllImport("user32.dll")] static extern bool EnumWindows(Each e, IntPtr p);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, System.Text.StringBuilder t, int max);
  public static void Click(int x, int y) { SetCursorPos(x, y); System.Threading.Thread.Sleep(150); mouse_event(2, 0, 0, 0, IntPtr.Zero); mouse_event(4, 0, 0, 0, IntPtr.Zero); }
  public static IntPtr Find(string title) { var all = FindAll(title); return all.Count > 0 ? all[0] : IntPtr.Zero; }
  // Every visible top-level window with this exact caption. Both the "locks soon" warning and the PIN prompt are
  // captioned "FocusCollie", so the caller picks the right one by what it contains.
  public static List<IntPtr> FindAll(string title) {
    var found = new List<IntPtr>();
    EnumWindows((h, p) => {
      var t = new System.Text.StringBuilder(200); GetWindowText(h, t, 200);
      if (IsWindowVisible(h) && t.ToString() == title) found.Add(h);
      return true; }, IntPtr.Zero);
    return found; }
}
'@
$ui = [System.Windows.Automation.AutomationElement]
$all = [System.Windows.Automation.Condition]::TrueCondition
function Until([int] $seconds, [scriptblock] $test) {
    $until = (Get-Date).AddSeconds($seconds)
    do { if (& $test) { return $true }; Start-Sleep -Milliseconds 500 } while ((Get-Date) -lt $until)
    return $false
}
# Searches every window with this caption for a control whose name matches, so the warning and the PIN prompt (both
# captioned "FocusCollie") don't get mixed up.
function Named([string] $title, [string] $like) {
    foreach ($window in [Win]::FindAll($title)) {
        $el = $ui::FromHandle($window).FindAll('Descendants', $all) | Where-Object { $_.Current.Name -like $like -and $_.Current.BoundingRectangle.Width -gt 0 } | Select-Object -First 1
        if ($el) { return $el }
    }
    return $null
}
function Press([string] $title, [string] $like, [int] $seconds = 20) {
    if (-not (Until $seconds { $script:hit = Named $title $like; $null -ne $script:hit })) { throw "There is no '$like' in '$title'" }
    $b = $script:hit.Current.BoundingRectangle
    [Win]::Click([int]($b.X + $b.Width / 2), [int]($b.Y + $b.Height / 2))
    Start-Sleep 1
}
# The PIN prompt is the "FocusCollie" window that has a text box; the warning behind it has none.
function PinBox {
    foreach ($window in [Win]::FindAll('FocusCollie')) {
        $edit = $ui::FromHandle($window).FindFirst('Descendants', (New-Object System.Windows.Automation.PropertyCondition($ui::ControlTypeProperty, [System.Windows.Automation.ControlType]::Edit)))
        if ($edit) { return $edit }
    }
    return $null
}
$session = (Get-Process -Id $PID).SessionId
function SessionState {
    $line = query session 2>$null | Where-Object { $_ -match "\s$session\s+(\w+)" } | Select-Object -First 1
    if ($line -match "\s$session\s+(\w+)") { $Matches[1] } else { 'gone' }
}
# Windows signs this session in again by itself after a lock, usually too fast to catch, so a watcher records every change.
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
function LocksSeen { @(Receive-Job $watch -Keep | Where-Object { $_ -match ' Disc$' }).Count }
function LockedSince([int] $before) { (SessionState) -notin 'Active', 'gone' -or (LocksSeen) -gt $before }
function SignIn {
    schtasks /create /tn FgSignIn /tr "$env:WINDIR\System32\tscon.exe $session /dest:console" /sc once /st 00:00 /ru SYSTEM /f | Out-Null
    schtasks /run /tn FgSignIn | Out-Null
}
# Set the hook before either service starts: the enforcer reads it once, as it loads.
[Environment]::SetEnvironmentVariable('FOCUSGUARD_TEST_UNCLOSABLE', $appName, 'Machine')
$env:FOCUSGUARD_TEST_UNCLOSABLE = $appName
# A long-running process under a name of our own, so the rule (and the hook) match it by that file name. The enforcer
# matches a program by its path, so a copy of PowerShell that just waits does the job and the copied name is what counts.
New-Item -ItemType Directory -Force (Split-Path $appExe) | Out-Null
Copy-Item "$env:WINDIR\System32\WindowsPowerShell\v1.0\powershell.exe" $appExe -Force
function StartApp { Start-Process $appExe -ArgumentList '-NoProfile', '-Command', 'Start-Sleep 3600' -WindowStyle Hidden -PassThru }

function Setup {
    & (Join-Path $Build 'install.ps1') -Pin $pin -EnforceUser $env:USERNAME
    Start-Sleep 8
    Send @{ command = 'setDefaultGroup'; group = 'Always' } | Out-Null # This machine's own programs must keep running.
    Send @{ command = 'setAutoSort'; enabled = $false } | Out-Null
    $reply = Send @{ command = 'setEnabled'; enabled = $true }
    if (-not $reply.ok) { throw "Could not turn blocking on: $($reply.error)" }
    # The rule is set before the app runs, so the app stays unseen and the hook matches it by its file name.
    Send @{ command = 'setAppGroup'; exePath = $appExe; group = 'Blocked' } | Out-Null
}
Setup

# ---- A released build ignores the hook: the blocked app is simply closed, no cover
if ($Released) {
    $app = StartApp
    Check 'A released build ignores the test hook: the blocked app is closed' 60 { $app.HasExited }
    Check 'A released build shows no stuck warning or cover' 1 { -not (PcTime).stuckApp }
    Stop-Job $watch -ErrorAction SilentlyContinue; Remove-Job $watch -Force -ErrorAction SilentlyContinue
    if ($failures.Count) { Write-Host "FAILURES: $($failures -join ', ')"; exit 1 }
    Write-Host 'The released build ignores the test hook.'
    exit 0
}

# ---- A DEBUG build: the blocked app refuses to close, so FocusGuard warns, then covers the screen.
# The warning and the cover cannot both be driven in one run (a quick reopen skips the repeat warning;
# StuckWarnings.Again, 30 min), so -Cover picks the flow and each runs on its own fresh runner.
if ($Cover) {
    # -- The warning, the lock, then the cover that names the app.
    $app = StartApp
    # ~30s of grace, then ~20 refused tries, bring the stuck state and its warning.
    Check 'A blocked app that will not close brings a warning that names it' 120 { $t = PcTime; $t.stuckApp -eq $appName -and -not $t.signedInOutside }
    Start-Sleep 3
    Picture 'stuck-warning'
    Check 'The warning window names the app' 5 { $null -ne (Named 'FocusCollie' $warnTitle) }
    Check 'The program keeps running meanwhile' 1 { -not $app.HasExited }
    $locks = LocksSeen
    Check 'The screen locks when the minute is up' 90 { LockedSince $locks }
    SignIn
    Check 'Signed back in: the screen is covered, naming the app' 20 { $t = PcTime; $t.signedInOutside -and $t.stuckApp -eq $appName -and -not $t.byParent }
    Start-Sleep 5
    Picture 'stuck-cover'
    Check 'It is in the activity list' 5 { (Send @{ command = 'activity' }).activity | Where-Object kind -eq 'Locked' }
    # Closing the app clears the cover.
    Get-Process $appName -ErrorAction SilentlyContinue | Stop-Process -Force
    Check 'The cover goes once the app is closed' 20 { $s = Status; $s.pcAllowed -and -not $s.pcTime }
    Start-Sleep 3
    Check 'The screen stays on once the app is gone' 1 { (SessionState) -eq 'Active' }
}
else {
    # -- A parent clears the warning with the PIN at the real tray window (no shortcut past IsTray).
    $app = StartApp
    Check 'A blocked app that will not close brings a warning that names it' 120 { $t = PcTime; $t.stuckApp -eq $appName -and -not $t.signedInOutside }
    Start-Sleep 3
    Picture 'stuck-warning'
    Check 'The warning window names the app' 5 { $null -ne (Named 'FocusCollie' $warnTitle) }
    Check 'The program keeps running meanwhile' 1 { -not $app.HasExited }

    $keysWork = $true
    try {
        Press 'FocusCollie' 'Parent is here'
        if (-not (Until 15 { $script:box = PinBox; $null -ne $script:box })) { throw 'The PIN was not asked for' }
        Start-Sleep 1
        $b = $script:box.Current.BoundingRectangle
        [Win]::Click([int]($b.X + $b.Width / 2), [int]($b.Y + $b.Height / 2)); Start-Sleep 1
        [System.Windows.Forms.SendKeys]::SendWait("$pin{ENTER}")
    } catch { $keysWork = $false; Write-Host "FAIL  could not drive the tray with keys: $_"; $script:failures += 'could not drive the tray with keys' }

    if ($keysWork) {
        # 1. The warning goes and no cover comes while the app is still stuck.
        Check 'The PIN clears the warning: free of the cover, the app still blocked' 15 { $s = Status; $s.pcAllowed -and -not $s.pcTime -and -not $app.HasExited }
        Start-Sleep 8
        Check 'No cover comes during the reprieve while the app is still stuck' 1 { -not (PcTime) }
        # 2. The account's own lock still wins during those minutes: at once, with the parent's reason, not the stuck one.
        $locks = LocksSeen
        Send @{ command = 'setParentLock'; enabled = $true } | Out-Null
        Check 'A parent lock during the reprieve locks at once' 10 { LockedSince $locks }
        SignIn
        Check 'Signed in: the parent cover shows, not the stuck one' 20 { $t = PcTime; $t.signedInOutside -and $t.byParent -and -not $t.stuckApp }
        Start-Sleep 3
        Picture 'stuck-then-parent-cover'
        # 3. The parent lock off leaves no stuck cover (the reprieve is still running).
        Send @{ command = 'setParentLock'; enabled = $false } | Out-Null
        Check 'Parent lock off: no stuck cover returns' 15 { $s = Status; $s.pcAllowed -and -not $s.pcTime }
        SignIn
        Check 'The screen stays on' 10 { (SessionState) -eq 'Active' -and -not (PcTime) }
    }
}
Get-Process $appName -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Stop-Job $watch -ErrorAction SilentlyContinue; Remove-Job $watch -Force -ErrorAction SilentlyContinue

if ($failures.Count) { Write-Host "FAILURES: $($failures -join ', ')"; exit 1 }
Write-Host 'All stuck-cover checks passed.'
