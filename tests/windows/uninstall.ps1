<#
.SYNOPSIS
  Uninstalls apps from the Parent panel, as a parent would, with blocking on: an ordinary one, one whose uninstaller goes
  on from a temporary folder, and a Store app. The first two are made here and go by names FocusGuard has advice about.
  Only for a throwaway test machine, because blocking is on.
.PARAMETER Build
  Folder with the published service, tray, install.ps1 and uninstall.ps1.
#>
param([Parameter(Mandatory)] [string] $Build)

$ErrorActionPreference = 'Stop'
$pin = '4821'
$failures = @()
$Build = (Resolve-Path $Build).Path
$data = Join-Path $env:ProgramData 'FocusGuard'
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
  public static void CloseAll(string title) { for (var i = 0; i < 10 && Find(title) != IntPtr.Zero; i++) { Close(Find(title)); System.Threading.Thread.Sleep(700); } }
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
$panel = "FocusCollie $([char]0x2013) Parent"
$entries = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall'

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

# A window can close while it is being read. Then it is looked for again: a window that went says nothing about what's in the next.
function Is-Gone($e) {
    for (; $e; $e = $e.InnerException) { if ($e -is [System.Windows.Automation.ElementNotAvailableException]) { return $true } }
    return $false
}
function Named([string] $title, [string] $like) {
    for ($try = 1; ; $try++) {
        $window = [Win]::Find($title)
        if ($window -eq [IntPtr]::Zero) { return $null }
        try {
            return $ui::FromHandle($window).FindAll('Descendants', $all) | Where-Object { $_.Current.Name -like $like -and $_.Current.BoundingRectangle.Width -gt 0 } | Select-Object -First 1
        }
        catch { if ($try -eq 5 -or -not (Is-Gone $_.Exception)) { throw } }
        Start-Sleep -Milliseconds 300
    }
}
function Press([string] $title, [string] $like, [int] $seconds = 20) {
    if (-not (Until $seconds { $script:found = Named $title $like; $null -ne $script:found })) { throw "There is no '$like' in '$title'" }
    $b = $script:found.Current.BoundingRectangle
    [Win]::Click([int]($b.X + $b.Width / 2), [int]($b.Y + $b.Height / 2))
    Start-Sleep 1
}

# ---------- Two apps with uninstallers that take longer than a program on no list may stay open ----------
New-Item -ItemType Directory -Force $scan | Out-Null
Set-Content "$scan\remove.cs" @'
using System; using System.Diagnostics; using System.IO; using System.Windows.Forms;
public static class Remove
{
    // remove.exe <name of its key> [copy]: with "copy", goes on from a temporary folder, as many uninstallers do.
    [STAThread] public static void Main(string[] args)
    {
        if (args.Length > 1)
        {
            var folder = Path.Combine(Path.GetTempPath(), "~fgtest.tmp");
            Directory.CreateDirectory(folder);
            var copy = Path.Combine(folder, "Un_A.exe");
            File.Copy(Application.ExecutablePath, copy, true);
            Process.Start(new ProcessStartInfo(copy, args[0]) { UseShellExecute = false });
            return;
        }
        var form = new Form { Text = "Removing " + args[0], Width = 320, Height = 120, StartPosition = FormStartPosition.Manual };
        var timer = new Timer { Interval = 50000 };
        timer.Tick += (s, e) => { Microsoft.Win32.Registry.LocalMachine.DeleteSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + args[0], false); form.Close(); };
        timer.Start();
        Application.Run(form);
    }
}
'@
foreach ($app in @{ key = 'FgQuick'; name = 'QuickTime 7'; maker = 'Apple Inc.'; more = '' }, @{ key = 'FgPush'; name = 'Wondershare NativePush(Build 1.0)'; maker = 'Wondershare Software'; more = ' copy' }) {
    New-Item -ItemType Directory -Force "$scan\$($app.key)" | Out-Null
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe "/out:$scan\$($app.key)\remove.exe" "$scan\remove.cs" | Write-Host
    $key = New-Item "$entries\$($app.key)" -Force
    $key | New-ItemProperty -Name DisplayName -Value $app.name | Out-Null
    $key | New-ItemProperty -Name Publisher -Value $app.maker | Out-Null
    $key | New-ItemProperty -Name InstallLocation -Value "$scan\$($app.key)" | Out-Null
    $key | New-ItemProperty -Name UninstallString -Value "`"$scan\$($app.key)\remove.exe`" $($app.key)$($app.more)" | Out-Null
}
# A Store app that the list has advice about. The test machine has none of its own that can go.
$store = 'Clipchamp.Clipchamp'
if (-not (Get-AppxPackage $store)) {
    try { winget install --id 9P1J8S7CCWWT --source msstore --accept-package-agreements --accept-source-agreements --disable-interactivity 2>&1 | Select-Object -Last 5 | ForEach-Object { Write-Host "NOTE  $_" } }
    catch { Write-Host "NOTE  $_" }
}
$hasStore = [bool](Get-AppxPackage $store)

# ---------- Install, with blocking on ----------
Copy-Item (Join-Path $env:WINDIR 'System32\ping.exe') "$scan\kept.exe"
$kept = Start-Process "$scan\kept.exe" -ArgumentList '-n 1800 127.0.0.1' -PassThru -WindowStyle Hidden
$pin | & "$Build\FocusGuard.Service.exe" configure --pin - --enabled --send-unknown no
# The test machine's own programs are allowed by name and folder first: closing one would end the whole job.
$running = @(Get-CimInstance Win32_Process | Where-Object { $_.Name -ne 'kept.exe' })
$needed = @($running | ForEach-Object { $_.Name }) + @(Get-Process | Where-Object Name -ne 'kept' | ForEach-Object { "$($_.Name).exe" }) +
    'Runner.Worker.exe', 'Runner.Listener.exe', 'node.exe', 'git.exe', 'bash.exe', 'cmd.exe', 'conhost.exe', (Split-Path $shell -Leaf) | Sort-Object -Unique
$folders = @($running | Where-Object ExecutablePath | ForEach-Object { Split-Path $_.ExecutablePath -Parent } | Where-Object { $_ -notmatch '\\Temp$' -and -not "$scan\".StartsWith("$_\", [StringComparison]::OrdinalIgnoreCase) }) | Sort-Object -Unique
Write-Host "NOTE  left open for the test machine: $($needed -join ', ')"
Write-Host "NOTE  and anything in: $($folders -join ', ')"
$config = Get-Content "$data\config.json" -Raw | ConvertFrom-Json
$config.rules = @($config.rules) + [pscustomobject]@{ id = 'test-machine'; name = 'Test machine'; kind = 'App'; group = 'Always'; exeNames = @($needed) },
    [pscustomobject]@{ id = 'test-machine-folders'; name = 'Test machine folders'; kind = 'App'; group = 'Always'; pathContains = @($folders | ForEach-Object { "$_\" }) }
$config | ConvertTo-Json -Depth 20 | Set-Content "$data\config.json" -Encoding UTF8
Push-Location $Build; .\install.ps1 -Pin $pin; Pop-Location
# Programs that were already open wait for a parent. Once that check is done, others are closed.
$checked = Until 250 { Start-Sleep 4; try { ((Send @{ command = 'whatWeFound' }).status.seenApps | Where-Object { $_.path -eq "$scan\kept.exe" }).unchecked } catch { Write-Host "NOTE  $_" } }
# The same uninstaller, not started from the panel.
$byHand = Start-Process "$scan\FgQuick\remove.exe" -ArgumentList 'FgNothing' -PassThru
$closed = Until 45 { $byHand.HasExited }
Check 'blocking is on: an uninstaller that no parent started is closed' ($checked -and $closed) "checked $checked, closed $closed"
Start-Sleep 5
[Win]::CloseAll('FocusCollie')

# ---------- The Parent panel ----------
Set-Content "$data\tray\open-parent.flag" 'x'
if (-not (Until 30 { [Win]::Find('FocusCollie') -ne [IntPtr]::Zero })) { throw 'The PIN was not asked for' }
Start-Sleep 2
$box = $ui::FromHandle([Win]::Find('FocusCollie')).FindFirst('Descendants', (New-Object System.Windows.Automation.PropertyCondition($ui::ControlTypeProperty, [System.Windows.Automation.ControlType]::Edit)))
$b = $box.Current.BoundingRectangle
[Win]::Click([int]($b.X + $b.Width / 2), [int]($b.Y + $b.Height / 2)); Start-Sleep 1
[System.Windows.Forms.SendKeys]::SendWait("$pin{ENTER}")
if (-not (Until 30 { [Win]::Find($panel) -ne [IntPtr]::Zero })) { throw 'The Parent panel did not open' }
# It asks about the websites list the first time.
if (Until 15 { [Win]::Find('Websites visited') -ne [IntPtr]::Zero }) { [System.Windows.Forms.SendKeys]::SendWait('{ENTER}'); Start-Sleep 2 }
Press $panel 'Apps'
Press $panel 'Not needed?*'
if (-not (Until 150 { Named $panel 'Uninstall QuickTime 7' })) { throw 'QuickTime 7 is not under "Not needed?"' }
WholeScreen 'not-needed'

function UninstallFromPanel([string] $name, [string] $what, [scriptblock] $there) {
    Press $panel "Uninstall $name"
    if (-not (Until 15 { Named 'FocusCollie' "Uninstall $name`?" })) { throw "Nothing asked about $name" }
    WholeScreen "ask-$what"
    Press 'FocusCollie' 'Uninstall'
    Start-Sleep 8
    WholeScreen "during-$what"
    $told = Until 110 { Named 'FocusCollie' "$name has gone" }
    Check "${what}: the panel says that it has gone" $told
    Check "${what}: and it has" (-not (& $there))
    WholeScreen "after-$what"
    if ($told) { Press 'FocusCollie' 'OK' }
    $status = (Send @{ command = 'status' }).status
    $blocks = @($status.recentBlocks | Where-Object { "$($_.itemName) $($_.reason)" -match 'remove|Un_A' -and [DateTimeOffset] $_.at -gt $script:since })
    Check "${what}: nothing of it was closed" ($blocks.Count -eq 0) ($blocks | ConvertTo-Json -Compress)
    $notes = @((Send @{ command = 'activity' }).activity | Where-Object { $_.itemName -eq $name -and $_.detail -like 'Uninstall*' } | ForEach-Object { $_.detail })
    Check "${what}: Activity has its start and its end" ($notes.Count -eq 2 -and $notes -contains 'Uninstalled at this PC') ($notes -join ' | ')
    Check "${what}: it is off the list" (Until 60 { -not (Named $panel "Uninstall $name") })
}
$since = [DateTimeOffset]::Now
UninstallFromPanel 'QuickTime 7' 'ordinary' { Test-Path "$entries\FgQuick" }
UninstallFromPanel 'Wondershare NativePush' 'copy' { Test-Path "$entries\FgPush" }
if ($hasStore) {
    # What FocusGuard goes by, for when it isn't offered.
    Get-AppxPackage $store | ForEach-Object { Write-Host "NOTE  package $($_.PackageFullName) in $($_.InstallLocation): $((Get-ChildItem $_.InstallLocation -Filter *.exe -Recurse -ErrorAction SilentlyContinue).Name -join ', ')" }
    Get-ChildItem "$env:ProgramFiles\WindowsApps" -Filter "$store*" -ErrorAction SilentlyContinue | ForEach-Object { Write-Host "NOTE  folder $($_.Name), manifest $(Test-Path (Join-Path $_.FullName 'AppxManifest.xml'))" }
    Get-ChildItem 'HKCU:\Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages' | Where-Object PSChildName -like 'Clipchamp*' | ForEach-Object { Write-Host "NOTE  registered $($_.PSChildName)" }
    $reply = Send @{ command = 'whatWeFound' }
    $reply.found | Where-Object { $_.path -like '*Clipchamp*' } | ForEach-Object { Write-Host "NOTE  found $($_ | ConvertTo-Json -Compress)" }
    $reply.status.seenApps | Where-Object { $_.path -like '*WindowsApps*' } | ForEach-Object { Write-Host "NOTE  seen $($_.path)" }
    UninstallFromPanel 'Clipchamp' 'store' { Get-AppxPackage $store }
}
else { Write-Host 'SKIP  store: Clipchamp could not be installed from the Store on this machine' }

$kept | Stop-Process -Force -ErrorAction SilentlyContinue
if ($failures.Count -gt 0) { Write-Host "$($failures.Count) check(s) failed: $($failures -join ', ')"; exit 1 }
Write-Host 'Uninstall checks passed.'
exit 0
