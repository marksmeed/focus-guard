<#
.SYNOPSIS
  Checks the homework list's web pages with blocking on, as in a family: the sign-in window stays open, the website is
  looked at afterwards, another program can't open the sign-in folder, and removing FocusGuard deletes the sign-in.
  It opens GO 4 Schools' public sign-in page and types nothing. A pretend one, on this machine, is signed in to. Only for a throwaway test machine, and the last thing on
  it, because blocking is on.
.PARAMETER Build
  Folder with the published service, tray, install.ps1 and uninstall.ps1.
#>
param([Parameter(Mandatory)] [string] $Build)

$ErrorActionPreference = 'Stop'
$pin = '4821'
$failures = @()
$Build = (Resolve-Path $Build).Path
$data = Join-Path $env:ProgramData 'FocusGuard'
$own = Join-Path $env:LOCALAPPDATA 'FocusGuard'
$scan = Join-Path $env:ProgramFiles 'FgScan'
$shell = (Get-Process -Id $PID).Path
Add-Type -AssemblyName System.Windows.Forms, System.Drawing, UIAutomationClient, UIAutomationTypes
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class Win {
  [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] static extern void mouse_event(uint f, uint x, uint y, uint d, IntPtr e);
  delegate bool Each(IntPtr h, IntPtr p);
  [DllImport("user32.dll")] static extern bool EnumWindows(Each e, IntPtr p);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, System.Text.StringBuilder t, int max);
  [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
  public static void Click(int x, int y) { SetCursorPos(x, y); System.Threading.Thread.Sleep(150); mouse_event(2, 0, 0, 0, IntPtr.Zero); mouse_event(4, 0, 0, 0, IntPtr.Zero); }
  public static void Close(IntPtr h) { PostMessage(h, 0x10, IntPtr.Zero, IntPtr.Zero); }
  public static IntPtr Find(string title) {
    var found = IntPtr.Zero;
    EnumWindows((h, p) => {
      var t = new System.Text.StringBuilder(200); GetWindowText(h, t, 200);
      if (!IsWindowVisible(h) || t.ToString() != title) return true;
      found = h; return false; }, IntPtr.Zero);
    return found; }
}
'@
$ui = [System.Windows.Automation.AutomationElement]
$all = [System.Windows.Automation.Condition]::TrueCondition
$day = "FocusCollie $([char]0x2013) Your day"
$signIn = 'Sign in to GO 4 Schools'

function Check([string] $name, [bool] $ok, [string] $detail = '') {
    if ($ok) { Write-Host "PASS  $name" } else { Write-Host "FAIL  $name $detail"; $script:failures += $name }
}
function Send([hashtable] $request) {
    if (-not $request.pin) { $request.pin = $pin }
    $pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', 'FocusGuard', [System.IO.Pipes.PipeDirection]::InOut)
    $pipe.Connect(5000)
    try {
        $writer = New-Object System.IO.StreamWriter($pipe); $writer.AutoFlush = $true
        $reader = New-Object System.IO.StreamReader($pipe)
        $writer.WriteLine(($request | ConvertTo-Json -Compress -Depth 10))
        $line = $reader.ReadLineAsync()
        if (-not $line.Wait(60000)) { throw "No reply from FocusGuard to $($request.command)" }
        $reply = $line.Result | ConvertFrom-Json
        if (-not $reply.ok) { throw "$($request.command) refused: $($reply.error)" }
        return $reply
    } finally { $pipe.Dispose() }
}
function Until([int] $seconds, [scriptblock] $test) {
    $until = (Get-Date).AddSeconds($seconds)
    do { if (& $test) { return $true }; Start-Sleep -Milliseconds 500 } while ((Get-Date) -lt $until)
    return $false
}
function School { (Send @{ command = 'status' }).status.homeworkToDo.sources | Where-Object { $_.provider.id -eq 'go4schools' } }
# The browser the tray started for its own pages.
function Browser {
    $tray = (Get-Process FocusGuard.Tray -ErrorAction SilentlyContinue).Id
    Get-CimInstance Win32_Process -Filter "Name = 'msedgewebview2.exe'" | Where-Object { $_.ParentProcessId -in $tray } | Select-Object -ExpandProperty ProcessId
}
$since = [DateTimeOffset]::MinValue
function ClosedPages { @((Send @{ command = 'status' }).status.recentBlocks | Where-Object { [DateTimeOffset] $_.at -gt $since -and "$($_ | ConvertTo-Json -Compress)" -match 'webview' }) }
function ClickMiddle($found) { $b = $found.Current.BoundingRectangle; [Win]::Click([int]($b.X + $b.Width / 2), [int]($b.Y + $b.Height / 2)); Start-Sleep 2 }
# Not the taskbar's button of a FocusGuard message that is open, which has the same name.
function ShieldIcon {
    $ui::RootElement.FindAll('Children', $all) | Where-Object { $_.Current.ClassName -in 'Shell_TrayWnd', 'NotifyIconOverflowWindow', 'TopLevelWindowForOverflowXamlIsland' } |
        ForEach-Object { $_.FindAll('Descendants', $all) } | Where-Object { $_.Current.Name -like '*FocusCollie*' -and $_.Current.Name -notlike '*running window*' -and $_.Current.BoundingRectangle.Width -gt 0 } | Select-Object -First 1
}
function OpenDay {
    if ([Win]::Find($day) -ne [IntPtr]::Zero) { return }
    # The taskbar can be busy with a message that has just opened or closed, and then says nothing about its icons.
    $script:icon = $null
    Until 20 {
        if ([Win]::Find('FocusCollie') -ne [IntPtr]::Zero) { [Win]::Close([Win]::Find('FocusCollie')); Start-Sleep 1 }
        $script:icon = ShieldIcon
        if (-not $script:icon) {
            $more = $ui::RootElement.FindAll('Descendants', (New-Object System.Windows.Automation.PropertyCondition($ui::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button))) |
                Where-Object { $_.Current.Name -match 'hidden icons|Notification Chevron' } | Select-Object -First 1
            if ($more) { ClickMiddle $more; $script:icon = ShieldIcon }
        }
        $null -ne $script:icon
    } | Out-Null
    $icon = $script:icon
    if (-not $icon) { throw 'The shield icon is not by the clock' }
    ClickMiddle $icon
    if (-not (Until 20 { [Win]::Find($day) -ne [IntPtr]::Zero })) { throw 'The child''s page did not open' }
}
function OpenSignIn {
    OpenDay
    $button = $null
    Until 20 { $script:button = $ui::FromHandle([Win]::Find($day)).FindFirst('Descendants', (New-Object System.Windows.Automation.PropertyCondition($ui::NameProperty, $signIn))); $null -ne $script:button } | Out-Null
    if (-not $script:button) { throw "There is no '$signIn' on the child's page" }
    ClickMiddle $script:button
    if (-not (Until 30 { [Win]::Find($signIn) -ne [IntPtr]::Zero -and (Browser) })) { throw 'The sign-in window did not open' }
}
function WholeScreen([string] $name) {
    try {
        $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
        $bmp = New-Object System.Drawing.Bitmap $b.Width, $b.Height
        [System.Drawing.Graphics]::FromImage($bmp).CopyFromScreen($b.X, $b.Y, 0, 0, $bmp.Size)
        $memory = New-Object IO.MemoryStream
        $bmp.Save($memory, [System.Drawing.Imaging.ImageFormat]::Png)
        Write-Host "PICTURE $name $([Convert]::ToBase64String($memory.ToArray()))"
    } catch { Write-Host "NOTE  no picture of $name`: $_" }
}
trap { Write-Host "STOPPED: $_ $($_.ScriptStackTrace)"; WholeScreen 'stopped'; exit 1 }

# These checks need that website. When it is down, they say nothing about FocusGuard.
$up = Until 60 { try { (Invoke-WebRequest 'https://www.go4schools.com/students/' -TimeoutSec 20).StatusCode -eq 200 } catch { Write-Host "NOTE  $_"; $false } }
if (-not $up) {
    Write-Host "::error title=GO 4 Schools' website is down::The homework checks can't run without it. This isn't a fault in FocusGuard: run this job again later."
    exit 1
}

# ---------- Install, with blocking on ----------
New-Item -ItemType Directory -Force $scan | Out-Null
foreach ($name in 'kept', 'late') { Copy-Item (Join-Path $env:WINDIR 'System32\ping.exe') "$scan\$name.exe" }
$kept = Start-Process "$scan\kept.exe" -ArgumentList '-n 1800 127.0.0.1' -PassThru -WindowStyle Hidden
$pin | & "$Build\FocusGuard.Service.exe" configure --pin - --enabled --send-unknown no
# The test machine's own programs are allowed by name and folder first: closing one would end the whole job. WebView2 is
# not one of them, because it is what this is about.
$running = @(Get-CimInstance Win32_Process | Where-Object { $_.Name -notin 'msedgewebview2.exe', 'kept.exe' })
$needed = @($running | ForEach-Object { $_.Name }) + @(Get-Process | Where-Object Name -notin 'msedgewebview2', 'kept' | ForEach-Object { "$($_.Name).exe" }) +
    'Runner.Worker.exe', 'Runner.Listener.exe', 'node.exe', 'git.exe', 'bash.exe', 'cmd.exe', 'conhost.exe', (Split-Path $shell -Leaf) | Sort-Object -Unique
$folders = @($running | Where-Object ExecutablePath | ForEach-Object { Split-Path $_.ExecutablePath -Parent } | Where-Object { $_ -notmatch '\\Microsoft\\Edge' -and -not "$scan\".StartsWith("$_\", [StringComparison]::OrdinalIgnoreCase) }) | Sort-Object -Unique
Write-Host "NOTE  left open for the test machine: $($needed -join ', ')"
Write-Host "NOTE  and anything in: $($folders -join ', ')"
$config = Get-Content "$data\config.json" -Raw | ConvertFrom-Json
$config.rules = @($config.rules) + [pscustomobject]@{ id = 'test-machine'; name = 'Test machine'; kind = 'App'; group = 'Always'; exeNames = @($needed) },
    [pscustomobject]@{ id = 'test-machine-folders'; name = 'Test machine folders'; kind = 'App'; group = 'Always'; pathContains = @($folders | ForEach-Object { "$_\" }) }
$config | ConvertTo-Json -Depth 20 | Set-Content "$data\config.json" -Encoding UTF8
Push-Location $Build; .\install.ps1 -Pin $pin; Pop-Location
# Programs that were already open wait for a parent. Once that check is done, others are closed.
$checked = Until 250 { Start-Sleep 4; try { ((Send @{ command = 'whatWeFound' }).status.seenApps | Where-Object { $_.path -eq "$scan\kept.exe" }).unchecked } catch { Write-Host "NOTE  $_" } }
$late = Start-Process "$scan\late.exe" -ArgumentList '-n 900 127.0.0.1' -PassThru -WindowStyle Hidden
$closing = Until 60 { $late.HasExited }
$status = (Send @{ command = 'status' }).status
Check 'blocking is on: a program on no list is closed' ($checked -and $closing -and -not $status.learning) "checked $checked, closed $closing, learning $($status.learning | ConvertTo-Json -Compress)"

# ---------- The sign-in window ----------
Send @{ command = 'setHomeworkList'; enabled = $true } | Out-Null
Send @{ command = 'addHomeworkSource'; homeworkSource = @{ id = 'go4schools' } } | Out-Null
$stamp = (School).stamp
$folder = Join-Path $own "Homework\$stamp"
# The message about the closed program doesn't always show, and would lie over the pages that are clicked below.
if (Until 10 { [Win]::Find('FocusCollie') -ne [IntPtr]::Zero }) { [Win]::Close([Win]::Find('FocusCollie')); Start-Sleep 1 }
OpenSignIn
$first = @(Browser)
Write-Host "NOTE  the tray's browser: $($first -join ', ')"
$steady = -not (Until 180 { [Win]::Find($signIn) -eq [IntPtr]::Zero -or "$(@(Browser))" -ne "$first" })
Check 'the sign-in window stays open for three minutes' ($steady -and -not (ClosedPages)) "window $([Win]::Find($signIn)), browser $(@(Browser)) was $first, closed: $(ClosedPages | ConvertTo-Json -Compress)"
WholeScreen 'sign-in'

# ---------- Another program ----------
function Other([string] $in, [bool] $alone) {
    $result = Join-Path $env:TEMP 'fg-other.json'
    Remove-Item $result -ErrorAction SilentlyContinue
    $with = @('-NoProfile', '-STA', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSScriptRoot\homework-other.ps1`"", '-Build', "`"$Build`"", '-Folder', "`"$in`"", '-Result', "`"$result`"")
    if ($alone) { $with += '-Alone' }
    $other = Start-Process $shell -ArgumentList $with -PassThru -WindowStyle Hidden
    if (-not $other.WaitForExit(120000)) { $other.Kill() }
    $said = if (Test-Path $result) { Get-Content $result -Raw | ConvertFrom-Json }
    Write-Host "NOTE  the other program: $($said | ConvertTo-Json -Compress)"
    return $said
}
# It can open a page in a folder of its own, or the checks after this one would show nothing.
$said = Other (Join-Path $env:TEMP 'fg-other-folder') $false
Check 'another program can open a page in its own folder' ($said.opened -eq $true) "$($said.error)"
foreach ($alone in $false, $true) {
    $said = Other $folder $alone
    Check "another program can't open the sign-in folder (alone: $alone)" ($said.step -eq 'page' -and -not $said.opened) "$($said | ConvertTo-Json -Compress)"
}
# The page it had in its own folder is closed once it has gone. That one isn't FocusGuard's.
Start-Sleep 5
$since = [DateTimeOffset]::Now
Check 'the sign-in window is still open after that' ([Win]::Find($signIn) -ne [IntPtr]::Zero -and "$(@(Browser))" -eq "$first") "browser $(@(Browser)) was $first"

# ---------- Looking at the website, without a window ----------
# Nobody is signed in here, so a look that works ends in "sign in". Before it, the list says the last look failed.
Send @{ command = 'homeworkFound'; homeworkFound = @{ source = 'go4schools'; stamp = $stamp; problem = 1 } } | Out-Null
$before = (School).problem
[Win]::Close([Win]::Find($signIn))
$seen = $false
$looked = Until 120 { if ([Win]::Find($signIn) -eq [IntPtr]::Zero -and (Browser)) { $script:seen = $true }; (School).problem -eq 0 }
Check 'the website is looked at after the window closes' ($before -eq 1 -and $looked -and $seen) "before $before, now $((School).problem), browser seen $seen"
Check 'no web page of FocusGuard''s own was closed' (-not (ClosedPages)) "$(ClosedPages | ConvertTo-Json -Compress)"
# With the list off, the sign-in goes too.
Send @{ command = 'setHomeworkList'; enabled = $false; confirmed = $true } | Out-Null
Check 'turning the list off deletes the sign-in' (Until 60 { -not (Test-Path (Join-Path $own 'Homework')) }) "$(Get-ChildItem $own -ErrorAction SilentlyContinue)"

Start-Sleep 3
Check 'and none of its web pages was closed by force' (-not (ClosedPages)) "$(ClosedPages | ConvertTo-Json -Compress)"

# ---------- Signing in, on a pretend school website ----------
# This machine now takes three addresses to be a server of its own, which signs a made-up child in the way the real ones do:
# through Microsoft, which asks to set up a second step, and with a sign-in that ends when the browser closes.
$names = 'www.go4schools.com', 'login.microsoftonline.com', 'mysignins.microsoft.com'
$hosts = Join-Path $env:WINDIR 'System32\drivers\etc\hosts'
$hostsBefore = Get-Content $hosts -Raw
$certificate = New-SelfSignedCertificate -DnsName $names -CertStoreLocation Cert:\LocalMachine\My
$file = Join-Path $env:TEMP 'fg-school.cer'
Export-Certificate -Cert $certificate -FilePath $file | Out-Null
Import-Certificate -FilePath $file -CertStoreLocation Cert:\LocalMachine\Root | Out-Null
netsh http add sslcert ipport=0.0.0.0:443 "certhash=$($certificate.Thumbprint)" "appid={$([Guid]::NewGuid())}" | Out-Host
$server = Start-Process $shell -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSScriptRoot\homework-school.ps1`"" -PassThru -WindowStyle Hidden
Add-Content $hosts "`r`n$(($names | ForEach-Object { "127.0.0.1 $_" }) -join "`r`n")`r`n"
Clear-DnsClientCache
function Site([string] $ask = 'state') { Invoke-RestMethod "https://www.go4schools.com/test/$ask" -SkipCertificateCheck -TimeoutSec 10 }
if (-not (Until 30 { try { $null -ne (Site).signIns } catch { $false } })) { throw 'The pretend school website did not start' }
function ClickPage([string] $page) {
    if (-not (Until 40 { (Site).page -eq $page })) { throw "The window did not get to '$page', but to '$((Site).page)'" }
    Start-Sleep 3
    # The message about the other program's page, closed earlier, can still lie over this one.
    if ([Win]::Find('FocusCollie') -ne [IntPtr]::Zero) { [Win]::Close([Win]::Find('FocusCollie')); Start-Sleep 1 }
    ClickMiddle ($ui::FromHandle([Win]::Find($signIn)))
}
function RestartTray {
    Get-Process FocusGuard.Tray -ErrorAction SilentlyContinue | Stop-Process -Force
    Until 30 { -not (Get-CimInstance Win32_Process -Filter "Name = 'msedgewebview2.exe'" | Where-Object CommandLine -match 'FocusGuard') } | Out-Null
    if (-not (Until 20 { Get-Process FocusGuard.Tray -ErrorAction SilentlyContinue })) { Start-Process (Join-Path $env:ProgramFiles 'FocusGuard\FocusGuard.Tray.exe') }
}
Send @{ command = 'setHomeworkList'; enabled = $true } | Out-Null
Send @{ command = 'addHomeworkSource'; homeworkSource = @{ id = 'go4schools' } } | Out-Null
Start-Sleep 5
OpenSignIn
ClickPage 'choose'
ClickPage 'microsoft'
ClickPage 'second step'
Check 'the window closes by itself after signing in' (Until 40 { [Win]::Find($signIn) -eq [IntPtr]::Zero }) "at '$((Site).page)'"
WholeScreen 'signed-in'
$got = Until 90 { (School).checkedAt }
$rows = @((Send @{ command = 'status' }).status.homeworkToDo.rows)
Check 'the homework is there after signing in' ($got -and $rows.Count -eq 2 -and $rows[0].title -eq 'Read chapter two') "$(School | ConvertTo-Json -Compress -Depth 5) $($rows | ConvertTo-Json -Compress) $(Site | ConvertTo-Json -Compress)"
# These come a little after the homework.
Until 60 { $script:lessons = @((Send @{ command = 'status' }).status.homeworkToDo.lessons); $lessons.Count -eq 1 -and $lessons[0].next.lessons.Count } | Out-Null
Check 'and the lessons, from the next week that has some' ($lessons.Count -eq 1 -and $lessons[0].next.lessons.Count -eq 1 -and $lessons[0].next.lessons[0].subject -eq 'Drama' -and $lessons[0].next.lessons[0].room -eq 'D1') "$($lessons | ConvertTo-Json -Compress -Depth 5)"
Check 'up to the end of next week' (@($lessons[0].days | Where-Object { $_.lessons.Count }).Count -eq 5) "$($lessons | ConvertTo-Json -Compress -Depth 5)"
Check 'without signing in twice' ((Site).signIns -eq 1) "$(Site | ConvertTo-Json -Compress)"
Start-Sleep 4
WholeScreen 'homework-read'
# A new browser is still signed in, although the website's sign-in ends with the browser.
$checked = [DateTimeOffset] (School).checkedAt
RestartTray
$again = Until 120 { [DateTimeOffset] (School).checkedAt -gt $checked }
Check 'the child is still signed in after the browser was closed' ($again -and (Site).signIns -eq 1 -and (Site).twice -eq 0) "read $again, $(School | ConvertTo-Json -Compress -Depth 5) $(Site | ConvertTo-Json -Compress)"
# The website ends it, and Microsoft still remembers the child.
Site 'forget' | Out-Null
$checked = [DateTimeOffset] (School).checkedAt
RestartTray
$again = Until 150 { [DateTimeOffset] (School).checkedAt -gt $checked }
Check 'when the website has ended the sign-in, Microsoft''s is used' ($again -and (Site).signIns -eq 2) "read $again, $(School | ConvertTo-Json -Compress -Depth 5) $(Site | ConvertTo-Json -Compress)"
# Microsoft has forgotten them too, so it is up to the child.
Site 'forget-all' | Out-Null
RestartTray
Check 'when both have, the child is asked to sign in' (Until 150 { (School).problem -eq 0 }) "$(School | ConvertTo-Json -Compress -Depth 5) $(Site | ConvertTo-Json -Compress)"
Check 'and the older homework stays on the list' (@((Send @{ command = 'status' }).status.homeworkToDo.rows).Count -eq 2)
Check 'no web page was closed while signing in' (-not (ClosedPages)) "$(ClosedPages | ConvertTo-Json -Compress)"
Send @{ command = 'setHomeworkList'; enabled = $false; confirmed = $true } | Out-Null
Check 'turning it off deletes that sign-in' (Until 60 { -not (Test-Path (Join-Path $own 'Homework')) })
Start-Sleep 3
Check 'without closing its web pages by force' (-not (ClosedPages)) "$(ClosedPages | ConvertTo-Json -Compress)"
Set-Content $hosts $hostsBefore -NoNewline
Clear-DnsClientCache
$server | Stop-Process -Force -ErrorAction SilentlyContinue

# ---------- Removing FocusGuard while the window is open ----------
Send @{ command = 'setHomeworkList'; enabled = $true } | Out-Null
Send @{ command = 'addHomeworkSource'; homeworkSource = @{ id = 'go4schools' } } | Out-Null
Start-Sleep 5
OpenSignIn
Start-Sleep 5
Check 'there is a sign-in to delete' (Test-Path (Join-Path $own 'Homework\*\EBWebView'))
Push-Location $Build; .\uninstall.ps1 -Pin $pin; Pop-Location
Check 'removing FocusGuard deletes the sign-in' (-not (Test-Path (Join-Path $own 'Homework'))) "$(Get-ChildItem $own -Recurse -Depth 2 -ErrorAction SilentlyContinue | Select-Object -First 10)"
Check 'and FocusGuard itself' (-not (Get-Service FocusGuard -ErrorAction SilentlyContinue) -and -not (Test-Path $data))
$kept, $late | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep 1
Remove-Item $scan -Recurse -Force -ErrorAction SilentlyContinue

if ($failures.Count -gt 0) { Write-Host "$($failures.Count) check(s) failed: $($failures -join ', ')"; exit 1 }
Write-Host 'Homework checks passed.'
exit 0
