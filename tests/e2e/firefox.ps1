<#
.SYNOPSIS
  Installs FocusGuard and checks the website rules in a real Firefox. Only for a throwaway test machine: it changes the hosts
  file, browser policies and services.
.PARAMETER Firefox
  A Firefox that can be told to take an extension Mozilla hasn't signed: the ESR one.
.PARAMETER Build
  FocusGuard as built with DEBUG, which has the setting this needs to use such an extension.
.PARAMETER Newer
  The same, with a higher version number, to update to while Firefox is open.
.PARAMETER Setup
  FocusGuard-Setup.exe with a version above that inside.
.PARAMETER Released
  Build is as released. Then Firefox has to refuse the extension, and FocusGuard has to close that Firefox.
.PARAMETER Signed
  Build is as released and has the extension signed by Mozilla, and Firefox is the ordinary one. Real websites are looked at too.
.PARAMETER Old
  With Signed: a Firefox from before version 140, which can't use the extension.
#>
param([Parameter(Mandatory)] [string] $Build, [Parameter(Mandatory)] [string] $Firefox, [string] $Newer, [string] $Setup, [switch] $Released, [switch] $Signed, [string] $Old)

$ErrorActionPreference = 'Stop'
$pin = '4821'; $port = 8123; $failed = 0
$policies = 'HKLM:\SOFTWARE\Policies\Mozilla\Firefox'
$id = 'websites@focusguard.uk'
$link = 'HKLM:\SOFTWARE\Mozilla\NativeMessagingHosts\uk.focusguard.websites'

function Send([hashtable] $request) {
    $request.pin = $pin
    $pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', 'FocusGuard', [System.IO.Pipes.PipeDirection]::InOut)
    $pipe.Connect(5000)
    try {
        $writer = New-Object System.IO.StreamWriter($pipe); $writer.AutoFlush = $true
        $reader = New-Object System.IO.StreamReader($pipe)
        $writer.WriteLine(($request | ConvertTo-Json -Compress -Depth 10))
        $reply = $reader.ReadLine() | ConvertFrom-Json
        if (-not $reply.ok) { throw "$($request.command) refused: $($reply.error)" }
        return $reply
    }
    finally { $pipe.Dispose() }
}
function Status { (Send @{ command = 'status' }).status }
function Title { (Get-Process firefox -ErrorAction SilentlyContinue | Where-Object MainWindowTitle | Select-Object -First 1).MainWindowTitle }
function Shows([string] $title) { (Title) -like "$title*" }
function Links { @(Get-CimInstance Win32_Process -Filter "Name='FocusGuard.Service.exe'" | Where-Object CommandLine -match 'firefox-link') }
function TabNames {
    Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
    $window = Get-Process firefox -ErrorAction SilentlyContinue | Where-Object MainWindowTitle | Select-Object -First 1
    if (-not $window) { return @() }
    $tab = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::TabItem)
    @([System.Windows.Automation.AutomationElement]::FromHandle($window.MainWindowHandle).FindAll('Descendants', $tab) | ForEach-Object { $_.Current.Name })
}
# The words on the page.
function Elements([string] $kind) {
    Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
    $window = Get-Process firefox -ErrorAction SilentlyContinue | Where-Object MainWindowTitle | Select-Object -First 1
    if (-not $window) { return @() }
    $is = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::$kind)
    @([System.Windows.Automation.AutomationElement]::FromHandle($window.MainWindowHandle).FindAll('Descendants', $is))
}
# The address bar shows only the words of a search, so this comes from Firefox's own history.
function Visited([string] $part) {
    $copy = New-Item -ItemType Directory (Join-Path $env:TEMP "history-$(Get-Random)")
    Copy-Item "$profileDir\places.sqlite*" $copy
    "import sqlite3,sys`nfor (u,) in sqlite3.connect(sys.argv[1]).execute('select url from moz_places where instr(url, ?) order by id desc limit 5', (sys.argv[2],)): print(u)" | Set-Content "$copy\read.py"
    @(python "$copy\read.py" "$copy\places.sqlite" $part)
}
function Words { (Elements 'Text' | ForEach-Object { $_.Current.Name } | Where-Object { $_.Trim() }) -join ' | ' }
function Check([string] $what, [int] $seconds, [scriptblock] $test) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    do {
        $ok = try { [bool](& $test) } catch { $false }
        if ($ok) { Write-Host ("PASS  {0} ({1:n1}s)" -f $what, $watch.Elapsed.TotalSeconds) -ForegroundColor Green; return }
        Start-Sleep -Milliseconds 500
    } while ($watch.Elapsed.TotalSeconds -lt $seconds)
    Write-Host "FAIL  $what (waited ${seconds}s)" -ForegroundColor Red
    Write-Host "      window: $(Title)"
    Write-Host "      tabs: $((TabNames) -join ' | ')"
    Write-Host "      links: $((Links | ForEach-Object { "$($_.ProcessId) from $($_.ParentProcessId)" }) -join ', ')"
    Write-Host "      activity: $((Send @{ command = 'activity' }).activity | Select-Object -First 5 | ForEach-Object { "$($_.kind) $($_.itemName): $($_.detail)" } | Join-String -Separator ' | ')"
    Shot "fail-$($script:failed)"
    $script:failed++
}
function Shot([string] $name) {
    # Printed in the log as text, because the log is what can be read from outside.
    Add-Type -AssemblyName System.Windows.Forms, System.Drawing
    $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $bmp = New-Object System.Drawing.Bitmap $b.Width, $b.Height
    try { [System.Drawing.Graphics]::FromImage($bmp).CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size) } catch { Write-Host "No screenshot: $_"; return }
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Jpeg)
    Write-Host "SHOT $name $([Convert]::ToBase64String($ms.ToArray()))"
}
function VideoTimes([bool] $allowed) {
    [array] $schedule = @()
    if ($allowed) { $schedule = @(@{ days = @(0..6); start = '00:00:00'; end = '00:00:00' }) }
    Send @{ command = 'saveGroup'; appGroup = @{ id = 'videos'; name = 'Videos'; schedule = $schedule } } | Out-Null
}
function NewProfile {
    $script:profileDir = (New-Item -ItemType Directory (Join-Path $env:TEMP "fox-$(Get-Random)")).FullName
    # No welcome pages in the way.
    'user_pref("browser.aboutwelcome.enabled", false);', 'user_pref("datareporting.policy.dataSubmissionPolicyBypassNotification", true);',
    'user_pref("termsofuse.bypassNotification", true);', 'user_pref("browser.shell.checkDefaultBrowser", false);', 'user_pref("browser.startup.page", 0);',
    'user_pref("dom.security.https_first", false);' | Set-Content (Join-Path $script:profileDir 'user.js')
}
function Open([string[]] $url, [string[]] $how = @()) { Start-Process $Firefox (@('-profile', $script:profileDir) + $how + $url) }
function Version { (Status).appVersion }
# Every kind of process Firefox has now, by the start of its command line.
function Kinds { Get-CimInstance Win32_Process -Filter "Name='firefox.exe'" | ForEach-Object { ($_.CommandLine -replace '^("[^"]*"|\S+)\s*', '') -replace '^(.{0,40}).*', '$1' } | Group-Object | ForEach-Object { Write-Host "      firefox x$($_.Count): $($_.Name)" } }
function CloseFirefox { Get-Process firefox -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue; Start-Sleep 2 }
function ServiceLog {
    Get-Service FocusGuard* | ForEach-Object { Write-Host "$($_.Name): $($_.Status)" }
    Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = (Get-Date).AddMinutes(-20) } -ErrorAction SilentlyContinue |
        Where-Object { $_.ProviderName -match 'FocusGuard|\.NET Runtime|Application Error' } | Sort-Object TimeCreated |
        Select-Object -Last 50 | ForEach-Object { Write-Host "$($_.TimeCreated.ToString('HH:mm:ss')) $($_.LevelDisplayName) $($_.Message)" }
}
trap { Write-Host "STOPPED: $_ $($_.ScriptStackTrace)"; ServiceLog; exit 1 }

# Made-up sites, all served from this machine.
"`n127.0.0.1 school.test video.test other.test" | Add-Content "$env:SystemRoot\System32\drivers\etc\hosts"
$server = Join-Path $env:TEMP 'site.py'
@"
from http.server import *
class H(BaseHTTPRequestHandler):
    def do_GET(self):
        host = self.headers['Host'].split(':')[0]
        article = '<article>' + '<p>Some words to read, enough of them for reader view to take this as an article, and then a few more.</p>' * 20 + '</article>'
        body = ('<title>Real ' + host + '</title><h1>' + host + '</h1>' + (article if 'article' in self.path else '')).encode()
        self.send_response(200); self.send_header('Content-Type', 'text/html'); self.send_header('Content-Length', str(len(body))); self.end_headers(); self.wfile.write(body)
    def log_message(self, *a): pass
ThreadingHTTPServer(('127.0.0.1', $port), H).serve_forever()
"@ | Set-Content $server
Start-Process python "`"$server`"" -WindowStyle Hidden

# This PC has settings of its own for Firefox, which have to be left alone. The first lets the Firefox for companies take the
# extension before Mozilla has signed it. The ordinary one never does.
$signing = "$policies\Preferences\xpinstall.signatures.required"
New-Item $signing -Force | Out-Null
Set-ItemProperty $signing -Name Value -Value 0 -Type DWord
Set-ItemProperty $signing -Name Type -Value 'boolean'
Set-ItemProperty $signing -Name Status -Value 'locked'
Set-ItemProperty $policies -Name DisableTelemetry -Value 1 -Type DWord
Set-ItemProperty $policies -Name DisableDeveloperTools -Value 0 -Type DWord

if (-not $Released -and -not $Signed) { [Environment]::SetEnvironmentVariable('FOCUSGUARD_TEST_UNSIGNED', '1', 'Machine'); $env:FOCUSGUARD_TEST_UNSIGNED = '1' }
& (Join-Path $Build 'install.ps1') -Pin $pin -EnforceUser $env:USERNAME
Start-Sleep 5
Write-Host "Firefox $((Get-Item $Firefox).VersionInfo.ProductVersion)"
Send @{ command = 'setDefaultGroup'; group = 'Always' } | Out-Null # This machine's own programs must keep running.
Send @{ command = 'setSiteGroup'; site = 'school.test'; group = 'Always' } | Out-Null
Send @{ command = 'setSiteGroup'; site = 'video.test'; group = 'Scheduled'; groupId = 'videos' } | Out-Null
VideoTimes $true
Send @{ command = 'setEnabled'; enabled = $true } | Out-Null

NewProfile
Open "http://school.test:$port/"
Start-Sleep 5
Check 'Firefox stays blocked until a parent allows it' 40 { -not (Get-Process firefox -ErrorAction SilentlyContinue) }
Check 'Firefox did start, and was closed' 10 { (Send @{ command = 'activity' }).activity | Where-Object { $_.itemName -match 'Firefox' -and $_.kind -eq 'Blocked' } }
Send @{ command = 'setAppGroup'; exePath = $Firefox; group = 'Always' } | Out-Null
Start-Sleep 3

if ($Released) {
    Send @{ command = 'setWebsites'; enabled = $true } | Out-Null
    Check 'Released: Firefox is told to take only signed extensions' 10 { (Get-Item $signing).GetValue('Value') -eq 1 }
    foreach ($more in @(), @('contentproc')) {
        NewProfile
        Open (@("http://other.test:$port/") + $more)
        Check 'Released: a Firefox without the extension opens' 40 { Shows 'Real other.test' }
        Kinds
        Check 'Released: it is closed' 60 { -not (Get-Process firefox -ErrorAction SilentlyContinue) }
    }
    Send @{ command = 'setWebsites'; enabled = $false } | Out-Null
    Check 'Released: off again, this PC has its own setting back' 10 { (Get-Item $signing).GetValue('Value') -eq 0 }
    ServiceLog
    if ($failed) { Write-Host "$failed failed"; exit 1 }
    Write-Host 'All passed'; exit 0
}

Open "http://other.test:$port/"
Check 'Rules off: every website opens' 40 { Shows 'Real other.test' }
Check 'Rules off: nothing is put into Firefox' 1 { -not (Test-Path "$policies\ExtensionSettings") -and -not (Test-Path $link) }
Send @{ command = 'setWebsites'; enabled = $true } | Out-Null
Check 'On: the extension is put into Firefox' 10 { (Get-Item "$policies\ExtensionSettings\$id").GetValue('installation_mode') -eq 'force_installed' -and (Test-Path $link) }
Check 'On: a Firefox that was open without it is closed' 60 { -not (Get-Process firefox -ErrorAction SilentlyContinue) }
Check 'On: the parent can read why' 10 { (Send @{ command = 'activity' }).activity | Where-Object { ($_ | ConvertTo-Json) -match 'Firefox was closed' } }

Open "http://school.test:$port/"
Check 'An allowed website opens' 40 { Shows 'Real school.test' }
Check 'The extension reaches FocusGuard' 20 { Links }
Start-Sleep 40
Check 'Firefox stays open with the extension' 1 { Shows 'Real school.test' }
Kinds
# Time on a revision website counts while Firefox is in front, and not while another program is. A key is pressed now and then.
Add-Type -Namespace Win32 -Name Keys -MemberDefinition '[DllImport("user32.dll")] public static extern void keybd_event(byte key, byte scan, uint flags, System.IntPtr extra); public static void Press(byte key) { keybd_event(key, 0, 0, System.IntPtr.Zero); keybd_event(key, 0, 2, System.IntPtr.Zero); }'
function InFront([string] $name) {
    $window = Get-Process $name -ErrorAction SilentlyContinue | Where-Object MainWindowTitle | Select-Object -First 1
    [Win32.Keys]::Press(0x10)
    if ($window) { (New-Object -ComObject WScript.Shell).AppActivate($window.Id) | Out-Null }
}
function Revised { [int](Status).day.reward.doneMinutes }
Send @{ command = 'setRewards'; rewards = @{ on = $true; sites = @('school.test'); earnMinutes = 30; rewardMinutes = 10; maxMinutesADay = 20; groupId = 'videos' } } | Out-Null
Check 'Revision in Firefox counts while its window is in front' 110 { InFront 'firefox'; (Revised) -ge 1 }
$other = Start-Process cmd -ArgumentList '/k title Another program' -PassThru
Start-Sleep 2
InFront 'cmd'; InFront 'WindowsTerminal'
Start-Sleep 8
$revised = Revised
foreach ($i in 1..13) { InFront 'cmd'; InFront 'WindowsTerminal'; Start-Sleep 5 }
Write-Host "      $revised minutes, then $(Revised)"
Check 'It does not while another program is in front' 1 { (Revised) -eq $revised }
Stop-Process -Id $other.Id -Force -ErrorAction SilentlyContinue
Send @{ command = 'setRewards'; rewards = @{ on = $false } } | Out-Null
Open "http://other.test:$port/?x=$('a' * 8000)"
Check 'A website on no list is blocked with a long address too' 20 { Shows 'other.test is blocked' }
Open "http://other.test:$port/"
Check 'A website on no list is blocked' 20 { Shows 'other.test is blocked' }
Start-Sleep 2; Shot 'blocked'
Check 'It is on the parent''s list' 20 { (Status).sites | Where-Object site -eq 'other.test' }
Check 'It is on the Activity page' 20 { (Send @{ command = 'activity' }).activity | Where-Object { $_.itemName -eq 'other.test' -and $_.kind -eq 'Blocked' } }
CloseFirefox
Open "http://other.test:$port/" @('-private-window')
Check 'It is blocked in a private window too' 40 { (Title) -match 'other.test is blocked.*Private' }
Write-Host "      window: $(Title)"
CloseFirefox

Open "http://video.test:$port/"
Check 'A website opens inside its times, right after Firefox starts' 40 { Shows 'Real video.test' }
$before = [int](Status).usedToday.videos
Check 'Its daily time is counted' 40 { [int](Status).usedToday.videos -ge $before + 8 }
VideoTimes $false
Check 'Times end: the child gets a countdown' 15 { (Status).closingSoon | Where-Object { $_.itemName -eq 'video.test' -and $_.grace } }
Check 'Times end: it stays open during the countdown' 1 { Shows 'Real video.test' }
Check 'Times end: it is then blocked' 75 { Shows 'video.test is blocked' }
$rule = (Status).sites | Where-Object site -eq 'video.test'
Send @{ command = 'startOverride'; kind = 'UnlockItem'; ruleId = $rule.ruleId; minutes = 10 } | Out-Null
Check 'Unlocked by a parent: it loads by itself' 20 { Shows 'Real video.test' }
Start-Sleep 4
Open "http://school.test:$port/"
Check 'Another tab is showing' 15 { Shows 'Real school.test' }
Write-Host "      tabs: $((TabNames) -join ' | ')"
Send @{ command = 'clearOverrides' } | Out-Null
Check 'A hidden tab whose time is up is blocked too' 75 { (TabNames) -match 'video.test is blocked' }
Check 'The tab showing is left alone' 1 { Shows 'Real school.test' }

Links | ForEach-Object { Stop-Process -Id $_.ProcessId -Force }
Open "http://other.test:$port/"
Check 'Tampering: nothing opens without FocusGuard''s answer' 10 { Shows 'other.test is blocked' }
Check 'Tampering: the extension reaches FocusGuard again' 20 { Links }
Open "http://school.test:$port/"
Check 'Tampering: then allowed websites open' 20 { Shows 'Real school.test' }
Remove-Item -Recurse -Force "$policies\ExtensionSettings", $link
Check 'Tampering: deleted settings come back' 5 { (Get-Item "$policies\ExtensionSettings\$id").GetValue('installation_mode') -and (Test-Path $link) }

$others = 'HKLM:\SOFTWARE\WOW6432Node\Mozilla\NativeMessagingHosts\uk.focusguard.websites', 'HKCU:\Software\Mozilla\NativeMessagingHosts\uk.focusguard.websites'
foreach ($locked in $false, $true) {
    foreach ($key in $others) {
        New-Item $key -Force | Out-Null
        Set-ItemProperty $key -Name '(default)' -Value 'C:\other.json'
        if ($locked) {
            $acl = Get-Acl $key
            $acl.AddAccessRule((New-Object System.Security.AccessControl.RegistryAccessRule('SYSTEM', 'SetValue, Delete, CreateSubKey', 'Deny')))
            Set-Acl $key $acl
        }
    }
    Check "Tampering: only FocusGuard's own link stays$(if ($locked) { ', locked ones too' })" 5 { -not ($others | Where-Object { Test-Path $_ }) -and (Test-Path $link) }
}
Check 'Tampering: the parent can read about it' 10 { (Send @{ command = 'activity' }).activity | Where-Object { ($_ | ConvertTo-Json) -match 'It was taken out' } }

# Two updates while Firefox is open and using FocusGuard's program.
function AfterUpdate([string] $name, [string] $version) {
    Check "$name`: the new version runs" 60 { (Version) -eq $version }
    Check "$name`: Firefox is still open and reaches it" 40 { (Links) -and (Title) }
    # The page in front before this is the allowed one, so the other goes first.
    Open "http://other.test:$port/"
    Check "$name`: others are blocked" 20 { Shows 'other.test is blocked' }
    Open "http://school.test:$port/"
    Check "$name`: allowed websites open" 30 { Shows 'Real school.test' }
    Start-Sleep 40
    Check "$name`: Firefox stays open" 1 { Shows 'Real school.test' }
}
$installed = Join-Path $env:ProgramFiles 'FocusGuard'
Check 'Before the updates Firefox is using FocusGuard' 20 { Links }
Send @{ command = 'maintenance'; minutes = 10 } | Out-Null
Start-Sleep 4
# As the service does it, and as SYSTEM.
$new = (Resolve-Path $Newer).Path
$began = Get-Date
Register-ScheduledTask 'FocusGuardUpdateTest' -Action (New-ScheduledTaskAction -Execute "$new\FocusGuard.Service.exe" -Argument "apply-update `"$new`" `"$installed`"") -User 'SYSTEM' -RunLevel Highest -Force | Out-Null
Start-ScheduledTask 'FocusGuardUpdateTest'
do { Start-Sleep 2 } while ((Get-ScheduledTask 'FocusGuardUpdateTest').State -eq 'Running' -and ((Get-Date) - $began).TotalMinutes -lt 5)
Write-Host "      took $([int]((Get-Date) - $began).TotalSeconds) s"
Check 'Update: it installs' 1 { (Get-ScheduledTaskInfo 'FocusGuardUpdateTest').LastTaskResult -eq 0 }
AfterUpdate 'Update' '9.8.0'
$code = Join-Path $env:TEMP 'setup-update.ps1' # Setup is a .NET Framework program.
@'
param($Setup, $Pin)
[Console]::InputEncoding = New-Object Text.UTF8Encoding $false
$all = [Reflection.BindingFlags] 'Public, NonPublic, Instance, Static'
$type = [Reflection.Assembly]::LoadFrom($Setup).GetType('FocusGuard.Setup.Installer', $true)
$installer = [Activator]::CreateInstance($type)
$type.GetEvent('Log', $all).AddEventHandler($installer, [Action[string]] { param($message) Write-Host "SETUP $(Get-Date -Format HH:mm:ss) $message" })
try { $type.GetMethod('Update', $all).Invoke($installer, @($Pin)) | Out-Null } catch { Write-Host "SETUP stopped: $($_.Exception)"; exit 1 }
'@ | Set-Content $code
powershell.exe -NoProfile -ExecutionPolicy Bypass -File $code (Resolve-Path $Setup).Path $pin | Out-Host
$result = $LASTEXITCODE
Check 'Setup: its update installs' 1 { $result -eq 0 }
AfterUpdate 'Setup' '9.9.0'

Send @{ command = 'setWebsites'; enabled = $false } | Out-Null
Check 'Off again: a website on no list opens' 20 { Open "http://other.test:$port/"; Start-Sleep 2; Shows 'Real other.test' }
function OwnSettingsLeft {
    $own = Get-Item $policies
    $own.GetValue('DisableTelemetry') -eq 1 -and $own.GetValue('DisableDeveloperTools') -eq 0 -and $null -eq $own.GetValue('DisableSafeMode') -and (Test-Path $signing) -and
        -not (Test-Path "$policies\ExtensionSettings") -and -not (Test-Path "$policies\3rdparty") -and -not (Test-Path $link)
}
Check 'Off again: only this PC''s own settings are left' 10 { OwnSettingsLeft }
CloseFirefox
Open "http://other.test:$port/"
Check 'Off again: Firefox opens without FocusGuard' 40 { Shows 'Real other.test' }
Start-Sleep 10

Send @{ command = 'setWebsites'; enabled = $true } | Out-Null
Check 'On again: a Firefox without the extension is closed' 60 { -not (Get-Process firefox -ErrorAction SilentlyContinue) }
Open "http://other.test:$port/"
Check 'On again: the extension is back' 40 { Shows 'other.test is blocked' }
Open "http://school.test:$port/"
Check 'On again: allowed websites open' 20 { Shows 'Real school.test' }
CloseFirefox

if ($Signed) {
    Open "about:reader?url=$([uri]::EscapeDataString("http://school.test:$port/article"))"
    Start-Sleep 6
    Check 'Reader view: an allowed page opens' 20 { (Words) -match 'enough of them for reader view' }
    Open "about:reader?url=$([uri]::EscapeDataString("http://other.test:$port/article"))"
    Check 'Reader view: a page on no list is blocked' 20 { Shows 'other.test is blocked' }

    # The real websites. A search website can show this machine a robot check, but its address then still has the search in it.
    foreach ($site in 'google.com', 'bing.com', 'duckduckgo.com', 'youtube.com') { Send @{ command = 'setSiteGroup'; site = $site; group = 'Always' } | Out-Null }
    Start-Sleep 3
    foreach ($search in @('Google', 'https://www.google.com/search?q=flowers', 'google\.com/.*safe(=|%3D)active'), @('Bing', 'https://www.bing.com/search?q=flowers', 'bing\.com/.*adlt=strict'), @('DuckDuckGo', 'https://duckduckgo.com/?q=flowers', 'duckduckgo\.com/.*kp=1')) {
        Open $search[1]
        Start-Sleep 8
        Check "Safe search: $($search[0])" 20 { (Visited 'flowers') -match $search[2] }
        Write-Host "      $(Title): $((Visited 'flowers') -join ' ')"
        Shot "search-$($search[0])"
    }
    Open 'https://www.youtube.com/check_content_restrictions'
    Start-Sleep 10
    Check 'YouTube gets the setting that keeps restricted mode on' 20 { (Words) -match 'HTTP header.{0,80}(Moderate|restricted)' }
    Write-Host "      $(Title): $(Words)"
    Shot 'youtube'

    # Two at once: each is judged by itself, also when one was opened from the other.
    Add-Type @"
using System; using System.ComponentModel; using System.Runtime.InteropServices;
public static class From {
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct Info { public int cb; public string a, b, c; public int d, e, f, g, h, i, j, k; public short l, m; public IntPtr n, o, p, q, list; }
    [StructLayout(LayoutKind.Sequential)] struct Made { public IntPtr process, thread; public int pid, tid; }
    [DllImport("kernel32", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32", SetLastError = true)] static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);
    [DllImport("kernel32", SetLastError = true)] static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr which, IntPtr value, IntPtr size, IntPtr a, IntPtr b);
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool CreateProcessW(string app, System.Text.StringBuilder line, IntPtr a, IntPtr b, bool inherit, uint flags, IntPtr env, string dir, ref Info info, out Made made);
    public static int Start(int parent, string line) {
        var size = IntPtr.Zero;
        InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
        var list = Marshal.AllocHGlobal(size);
        var value = Marshal.AllocHGlobal(IntPtr.Size);
        var owner = OpenProcess(0x80, false, parent);
        if (owner == IntPtr.Zero) throw new Win32Exception();
        Marshal.WriteIntPtr(value, owner);
        if (!InitializeProcThreadAttributeList(list, 1, 0, ref size) || !UpdateProcThreadAttribute(list, 0, (IntPtr)0x20000, value, (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero)) throw new Win32Exception();
        var info = new Info { cb = Marshal.SizeOf(typeof(Info)), list = list };
        Made made;
        if (!CreateProcessW(null, new System.Text.StringBuilder(line), IntPtr.Zero, IntPtr.Zero, false, 0x80000, IntPtr.Zero, null, ref info, out made)) throw new Win32Exception();
        return made.pid;
    }
}
"@
    function Windows([string] $exe) { @(Get-Process firefox -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowTitle -and $_.Path -eq $exe }) }
    Send @{ command = 'setAppGroup'; exePath = $Old; group = 'Always' } | Out-Null
    Open "http://school.test:$port/"
    Check 'Two at once: the first is open' 30 { Shows 'Real school.test' }
    $first = (Windows $Firefox)[0].Id
    $firstProfile = $profileDir
    # As Firefox's own page for it does, and with a copy from another folder.
    NewProfile
    Start-Process -Wait $Firefox "-CreateProfile `"second $profileDir`""
    $script:profileDir = $firstProfile
    Open 'about:profiles'
    Start-Sleep 5
    $buttons = @(Elements 'Button' | Where-Object { $_.Current.Name -match 'Launch profile in new browser' })
    Write-Host "      $($buttons.Count) buttons"
    if ($buttons) { $buttons[-1].GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
    Check 'Two at once: Firefox opens a second one' 40 { (Windows $Firefox).Count -eq 2 }
    Kinds; Shot 'two'
    Start-Sleep 40
    Check 'Two at once: both stay open' 1 { (Windows $Firefox).Count -eq 2 -and @(Links).Count -eq 2 }
    Windows $Firefox | Where-Object Id -ne $first | Stop-Process -Force
    $another = 'C:\FirefoxCopy\firefox.exe'
    Copy-Item -Recurse (Split-Path $Firefox) 'C:\FirefoxCopy'
    Send @{ command = 'setAppGroup'; exePath = $another; group = 'Always' } | Out-Null
    NewProfile
    [From]::Start($first, "`"$another`" -no-remote -profile `"$profileDir`" http://other.test:$port/") | Out-Null
    Check 'Two at once: the rules work in the second' 40 { (Windows $another).MainWindowTitle -like 'other.test is blocked*' }
    Start-Sleep 40
    Check 'Two at once: a copy stays open too' 1 { (Windows $another) -and (Windows $Firefox) }
    Windows $another | Stop-Process -Force
    NewProfile
    [From]::Start($first, "`"$Old`" -no-remote -profile `"$profileDir`" http://school.test:$port/") | Out-Null
    Check 'Two at once: one too old for the extension opens' 40 { Windows $Old }
    Write-Host "      it is $((Get-Item $Old).VersionInfo.ProductVersion), from $((Get-CimInstance Win32_Process -Filter "ParentProcessId=$first and Name='firefox.exe'" | Where-Object ExecutablePath -eq $Old).ProcessId)"
    Check 'Two at once: it is closed' 60 { -not (Windows $Old) }
    Check 'Two at once: the first stays open' 1 { (Windows $Firefox).Id -contains $first }
    $script:profileDir = $firstProfile
    CloseFirefox
}

ServiceLog
if ($failed) { Write-Host "$failed failed"; exit 1 }
Write-Host 'All passed'
