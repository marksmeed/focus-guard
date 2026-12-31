<#
.SYNOPSIS
  Installs FocusGuard and checks the website rules in the real Chrome and Edge. Only for a throwaway test machine:
  it changes the hosts file, browser policies and services.
#>
param([Parameter(Mandatory)] [string] $Build)

$ErrorActionPreference = 'Stop'
$pin = '4821'
$port = 8123
$failed = 0

# Runs a script as SYSTEM, through a one-off task, and returns what it wrote.
function Invoke-AsSystem([string] $script) {
    $file = Join-Path $env:SystemDrive 'fgassystem.ps1'; $said = Join-Path $env:SystemDrive 'fgassystem.txt'
    Remove-Item $said -ErrorAction SilentlyContinue
    "& { $script } *>&1 | Out-File '$said.part' -Encoding utf8; Move-Item '$said.part' '$said' -Force" | Set-Content $file
    $action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument "-NoProfile -ExecutionPolicy Bypass -File `"$file`""
    Register-ScheduledTask -TaskName 'FocusGuardAsSystem' -Action $action -User 'SYSTEM' -RunLevel Highest -Force | Out-Null
    Start-ScheduledTask -TaskName 'FocusGuardAsSystem'
    for ($i = 0; $i -lt 60 -and -not (Test-Path $said); $i++) { Start-Sleep -Seconds 1 }
    Get-Content $said -ErrorAction SilentlyContinue
    Unregister-ScheduledTask -TaskName 'FocusGuardAsSystem' -Confirm:$false
    Remove-Item $file, $said -ErrorAction SilentlyContinue
}

# Only the service can read FocusGuard's data folder.
function Read-Locked([string] $path) { Invoke-AsSystem "Get-Content '$path' -ErrorAction SilentlyContinue" }

function Send([hashtable] $request) {
    if (-not $request.pin) { $request.pin = $pin }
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

function Check([string] $what, [int] $seconds, [scriptblock] $test) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    do {
        $ok = try { [bool](& $test) } catch { $false }
        if ($ok) { Write-Host ("PASS  {0} ({1:n1}s)" -f $what, $watch.Elapsed.TotalSeconds) -ForegroundColor Green; return }
        Start-Sleep -Milliseconds 500
    } while ($watch.Elapsed.TotalSeconds -lt $seconds)
    Write-Host "FAIL  $what (waited ${seconds}s)" -ForegroundColor Red
    Write-Host "      tabs: $((Tabs | ForEach-Object { $_.title }) -join ' | ')"
    Write-Host "      windows: $((Get-Process chrome, msedge -ErrorAction SilentlyContinue | Where-Object MainWindowTitle | ForEach-Object MainWindowTitle) -join ' | ')"
    Write-Host "      tab names: $(TabNames)"
    Write-Host "      the tray said:"; TraySaid | Select-Object -Last 30 | ForEach-Object { Write-Host "        $_" }
    $script:failed++
}
# What the browser tells screen readers its tabs are called, which is what FocusGuard sees.
function TabNames {
    Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
    $tab = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::TabItem)
    (Get-Process chrome, msedge -ErrorAction SilentlyContinue | Where-Object MainWindowTitle | ForEach-Object {
        [System.Windows.Automation.AutomationElement]::FromHandle($_.MainWindowHandle).FindAll('Descendants', $tab) | ForEach-Object { $_.Current.Name }
    }) -join ' | '
}

# What FocusGuard can see of the page showing: the address bar, whether it has the keyboard, and the page's own address.
function AddressBar {
    Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
    $automation = [System.Windows.Automation.AutomationElement]
    $process = Get-Process chrome, msedge -ErrorAction SilentlyContinue | Where-Object MainWindowTitle | Select-Object -First 1
    if (-not $process) { Write-Host '      no browser window'; return }
    $window = $automation::FromHandle($process.MainWindowHandle)
    foreach ($type in 'Edit', 'Document') {
        $found = $window.FindFirst('Descendants', (New-Object System.Windows.Automation.PropertyCondition($automation::ControlTypeProperty, [System.Windows.Automation.ControlType]::$type)))
        $value = $null
        if ($found -and $found.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern, [ref] $value)) { $value = $value.Current.Value } else { $value = '(none)' }
        if ($found) { Write-Host "      ${type}: '$value', keyboard: $($found.Current.HasKeyboardFocus)" }
    }
    $buttons = $window.FindAll('Descendants', (New-Object System.Windows.Automation.PropertyCondition($automation::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)))
    Write-Host "      buttons: $(($buttons | ForEach-Object { "$($_.Current.ClassName) [$($_.Current.Name)]" }) -join ' | ')"
}

Add-Type -Name Keys -Namespace Win32 -MemberDefinition @'
[DllImport("user32.dll")] static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
public static void Press(byte hold, byte key) { keybd_event(hold, 0, 0, UIntPtr.Zero); keybd_event(key, 0, 0, UIntPtr.Zero); keybd_event(key, 0, 2, UIntPtr.Zero); keybd_event(hold, 0, 2, UIntPtr.Zero); }
'@

function Tabs { try { (Invoke-RestMethod "http://127.0.0.1:$debug/json" -TimeoutSec 3) | Where-Object type -eq 'page' } catch { @() } }
function HasTab([string] $title) { [bool](Tabs | Where-Object title -eq $title) }
function Open([string] $url) { & $browser "--user-data-dir=$userData" $url }
function StartBrowser([string] $exe, [int] $debugPort, [string[]] $urls) {
    $script:browser = $exe
    $script:debug = $debugPort
    $script:userData = Join-Path $env:TEMP "fg-$debugPort"
    Start-Process $exe (@("--user-data-dir=$userData", "--remote-debugging-port=$debugPort", '--no-first-run', '--no-default-browser-check', '--autoplay-policy=no-user-gesture-required') + $urls)
}
function Shot([string] $name) {
    # Printed in the log as text, because the log is what can be read from outside.
    Add-Type -AssemblyName System.Windows.Forms, System.Drawing
    $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $bmp = New-Object System.Drawing.Bitmap $b.Width, $b.Height
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    try { $g.CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size) } catch { Write-Host "No screenshot: $_"; return }
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Jpeg)
    Write-Host "SHOT $name $([Convert]::ToBase64String($ms.ToArray()))"
}
function VideoTimes([bool] $allowed) {
    $days = 'Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday' | ForEach-Object { [int][DayOfWeek]$_ }
    [array] $schedule = @()
    if ($allowed) { $schedule = @(@{ days = $days; start = '00:00:00'; end = '00:00:00' }) }
    Send @{ command = 'saveGroup'; appGroup = @{ id = 'videos'; name = 'Videos'; schedule = $schedule } } | Out-Null
}

# What the tray says about tabs, through Windows' own channel for debug messages, which has one listener at a time.
Add-Type -TypeDefinition @'
using System; using System.Collections.Concurrent; using System.Runtime.InteropServices; using System.Text; using System.Threading;
public static class DebugMessages {
    public static readonly ConcurrentQueue<string> Lines = new ConcurrentQueue<string>();
    public static void Listen() {
        // Open to everyone, because the tray has fewer rights than this script.
        IntPtr rights;
        if (!ConvertStringSecurityDescriptorToSecurityDescriptor("D:(A;;GA;;;WD)S:(ML;;NW;;;LW)", 1, out rights, IntPtr.Zero)) throw new System.ComponentModel.Win32Exception();
        var security = new Security { Length = Marshal.SizeOf(typeof(Security)), Descriptor = rights };
        var ready = CreateEvent(ref security, false, false, "DBWIN_BUFFER_READY");
        var sent = CreateEvent(ref security, false, false, "DBWIN_DATA_READY");
        var view = MapViewOfFile(CreateFileMapping(new IntPtr(-1), ref security, 4, 0, 4096, "DBWIN_BUFFER"), 4, 0, 0, UIntPtr.Zero);
        if (ready == IntPtr.Zero || sent == IntPtr.Zero || view == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
        new Thread(() => {
            var bytes = new byte[4092];
            while (true) {
                SetEvent(ready);
                if (WaitForSingleObject(sent, 1000) != 0) continue;
                Marshal.Copy(IntPtr.Add(view, 4), bytes, 0, bytes.Length);
                var end = Array.IndexOf(bytes, (byte)0);
                var text = Encoding.Default.GetString(bytes, 0, end < 0 ? bytes.Length : end).Trim();
                if (text.StartsWith("FocusGuard") || text.StartsWith("FocusCollie")) Lines.Enqueue(DateTime.UtcNow.ToString("HH:mm:ss.f ") + text);
            }
        }) { IsBackground = true }.Start();
    }
    [StructLayout(LayoutKind.Sequential)] struct Security { public int Length; public IntPtr Descriptor; public int Inherit; }
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string text, int revision, out IntPtr descriptor, IntPtr size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateEvent(ref Security security, bool manual, bool set, string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateFileMapping(IntPtr file, ref Security security, uint protect, uint high, uint low, string name);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr MapViewOfFile(IntPtr mapping, uint access, uint high, uint low, UIntPtr size);
    [DllImport("kernel32.dll")] static extern bool SetEvent(IntPtr handle);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
}
'@
[DebugMessages]::Listen()
function TraySaid { [DebugMessages]::Lines.ToArray() }

# What the service said, for when something goes wrong.
function ServiceLog {
    Write-Host '--- FocusGuard log'
    Get-Service FocusGuard* | ForEach-Object { Write-Host "$($_.Name): $($_.Status)" }
    Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = (Get-Date).AddMinutes(-25) } -ErrorAction SilentlyContinue |
        Where-Object { $_.ProviderName -match 'FocusGuard|\.NET Runtime|Application Error' } | Sort-Object TimeCreated |
        Select-Object -Last 60 | ForEach-Object { Write-Host "$($_.TimeCreated.ToString('HH:mm:ss')) $($_.LevelDisplayName) $($_.Message)" }
}
trap { Write-Host "STOPPED: $_ $($_.ScriptStackTrace)"; ServiceLog; exit 1 }

# Three made-up sites, all served from this machine.
"`n127.0.0.1 school.test www.school.test video.test other.test private.test hidden.test sites.google.com" | Add-Content "$env:SystemRoot\System32\drivers\etc\hosts"
$server = Join-Path $env:TEMP 'site.py'
@"
from http.server import *
class H(BaseHTTPRequestHandler):
    def do_GET(self):
        host = self.headers['Host'].split(':')[0]
        body = ('<title>Song - ' + host + '</title><script>const a=new AudioContext(),o=a.createOscillator();o.connect(a.destination);o.start()</script>').encode() if self.path == '/play' else ('<title>Welcome - Real ' + host + '</title><script>setTimeout(()=>document.title="Later - Renamed page",15000)</script>').encode() if self.path == '/renamed' else ('<title>Welcome - Real ' + host + '</title><h1>' + host + '</h1>').encode()
        self.send_response(200); self.send_header('Content-Type', 'text/html'); self.send_header('Content-Length', str(len(body))); self.end_headers(); self.wfile.write(body)
    def log_message(self, *a): pass
ThreadingHTTPServer(('127.0.0.1', $port), H).serve_forever()
"@ | Set-Content $server
Start-Process python "`"$server`"" -WindowStyle Hidden
# Google Sites is played by this machine too, over https, with a certificate the browsers here trust.
$openssl = Join-Path $env:ProgramFiles 'Git\usr\bin\openssl.exe'
$cert = Join-Path $env:TEMP 'sites.crt'; $certKey = Join-Path $env:TEMP 'sites.key'
& $openssl req -x509 -newkey rsa:2048 -nodes -days 2 -subj '/CN=sites.google.com' -addext 'subjectAltName=DNS:sites.google.com' -keyout $certKey -out $cert 2>$null
Import-Certificate -FilePath $cert -CertStoreLocation Cert:\LocalMachine\Root | Out-Null
$secureServer = Join-Path $env:TEMP 'secure-site.py'
@"
import ssl
from http.server import *
class H(BaseHTTPRequestHandler):
    def do_GET(self):
        body = ('<title>Site ' + self.path.split('/')[-1] + '</title><h1>' + self.path + '</h1>').encode()
        self.send_response(200); self.send_header('Content-Type', 'text/html'); self.send_header('Content-Length', str(len(body))); self.end_headers(); self.wfile.write(body)
    def log_message(self, *a): pass
s = ThreadingHTTPServer(('127.0.0.1', 443), H)
c = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER); c.load_cert_chain(r'$cert', r'$certKey')
s.socket = c.wrap_socket(s.socket, server_side=True)
s.serve_forever()
"@ | Set-Content $secureServer
Start-Process python "`"$secureServer`"" -WindowStyle Hidden

Write-Host "User $env:USERNAME, session $((Get-Process -Id $PID).SessionId)"
# This PC already has a list of its own, which has to be there again at the end.
$ownList = 'HKLM:\SOFTWARE\Policies\Microsoft\Edge\URLBlocklist'
New-Item $ownList -Force | Out-Null
Set-ItemProperty $ownList -Name 1 -Value 'already-blocked.test'
Set-ItemProperty (Split-Path $ownList) -Name ProxySettings -Value '{"ProxyMode":"direct"}'
Set-ItemProperty (Split-Path $ownList) -Name AllowSurfGame -Value 1 -Type DWord
function EdgeProxy { (Get-Item (Split-Path $ownList)).GetValue('ProxySettings') }
function HasOwnList { $key = Get-Item $ownList; $key.ValueCount -eq 1 -and $key.GetValue('1') -eq 'already-blocked.test' }

& (Join-Path $Build 'install.ps1') -Pin $pin -EnforceUser $env:USERNAME
Start-Sleep 5

# This machine's own programs must keep running: only websites are being tested.
Send @{ command = 'setDefaultGroup'; group = 'Always' } | Out-Null
Send @{ command = 'setSiteGroup'; site = 'http://school.test/x'; group = 'Always' } | Out-Null
Send @{ command = 'setSiteGroup'; site = 'video.test'; group = 'Scheduled'; groupId = 'videos' } | Out-Null
VideoTimes $true
Send @{ command = 'setEnabled'; enabled = $true } | Out-Null

$chrome = "$env:ProgramFiles\Google\Chrome\Application\chrome.exe"
$edge = "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe"
Write-Host "Chrome $((Get-Item $chrome).VersionInfo.ProductVersion), Edge $((Get-Item $edge).VersionInfo.ProductVersion)"
$blockKey = 'HKLM:\SOFTWARE\Policies\Google\Chrome\URLBlocklist'

# A page inside a browser extension. Google's own Chrome no longer loads one from a folder, so this uses its build for
# testing, which goes by the same rules.
Send @{ command = 'setWebsites'; enabled = $true } | Out-Null
$builds = Invoke-RestMethod 'https://googlechromelabs.github.io/chrome-for-testing/last-known-good-versions-with-downloads.json'
$zip = Join-Path $env:TEMP 'chrome-test.zip'
Invoke-WebRequest ($builds.channels.Stable.downloads.chrome | Where-Object platform -eq 'win64').url -OutFile $zip
Expand-Archive $zip (Join-Path $env:TEMP 'chrome-test')
$extension = 'acfbjnkalimfiagghhfaaocinccagikk'
$game = "chrome-extension://$extension/game.html"
function ChromeOpen { [bool](Get-Process chrome -ErrorAction SilentlyContinue | Where-Object MainWindowTitle) }
function OpenTabs { Write-Host "      open: $((Tabs | ForEach-Object { "$($_.url) [$($_.title)]" }) -join ' | ')" }
StartBrowser (Join-Path $env:TEMP 'chrome-test\chrome-win64\chrome.exe') 9444 @("--load-extension=$PSScriptRoot\extension")
Check 'Extension: Chrome opens' 30 { ChromeOpen }
Start-Sleep 5
# Chrome can be quicker than the extension the first time, so open another new tab the way a child would.
# The keys go to whichever window is in front, and that isn't always Chrome yet, so bring it forward and try again.
foreach ($try in 1..5) {
    $window = Get-Process chrome -ErrorAction SilentlyContinue | Where-Object MainWindowTitle | Select-Object -First 1
    if ($window) { (New-Object -ComObject WScript.Shell).AppActivate($window.Id) | Out-Null }
    Start-Sleep -Milliseconds 500
    [Win32.Keys]::Press(0x11, 0x54)
    Start-Sleep 3
    if (HasTab 'Tidy new tab') { break }
    Write-Host "      no new tab of the extension's after try $try"
}
Check 'Extension: its own new tab page shows' 15 { HasTab 'Tidy new tab' }
Tabs | Where-Object title -ne 'Tidy new tab' | ForEach-Object { Invoke-RestMethod "http://127.0.0.1:$debug/json/close/$($_.id)" | Out-Null }
AddressBar
Start-Sleep 15
OpenTabs
AddressBar
Check 'Extension: its new tab page is left alone' 1 { HasTab 'Tidy new tab' }
$others = @(Tabs)
$page = (Invoke-RestMethod -Method Put "http://127.0.0.1:$debug/json/new?$game").id
$others | ForEach-Object { Invoke-RestMethod "http://127.0.0.1:$debug/json/close/$($_.id)" | Out-Null }
OpenTabs
AddressBar
Check 'Extension: a page opened on purpose is closed' 40 { -not (Tabs | Where-Object id -eq $page) }
Start-Sleep 10
OpenTabs
Check 'Extension: Chrome itself stays open' 1 { (ChromeOpen) -and @(Tabs).Count -gt 0 }
$row = (Send @{ command = 'status' }).status.sites | Where-Object site -eq "$extension.extension-pages.local"
Check 'Extension: it has a row of its own in the parent''s list' 1 { $row }
Write-Host "      in the list as: $($row.name)"
Send @{ command = 'setSiteGroup'; site = "$extension.extension-pages.local"; group = 'Always' } | Out-Null
Start-Sleep 3
$page = (Invoke-RestMethod -Method Put "http://127.0.0.1:$debug/json/new?$game").id
Start-Sleep 15
Check 'Extension: its page stays open once a parent allows it' 1 { Tabs | Where-Object id -eq $page }
TraySaid | ForEach-Object { Write-Host "        $_" }
Get-Process chrome -ErrorAction SilentlyContinue | Stop-Process -Force
Send @{ command = 'setWebsites'; enabled = $false } | Out-Null
Start-Sleep 5

# The browsers' own games, with website rules off. A browser reads this setting when it starts.
function EdgeGame { (Get-Item (Split-Path $ownList)).GetValue('AllowSurfGame') }
function GameTitle([string] $exe, [int] $debugPort, [string] $address) {
    StartBrowser $exe $debugPort @('about:blank')
    for ($i = 0; $i -lt 30 -and -not (Tabs); $i++) { Start-Sleep 1 }
    Start-Sleep 2
    $id = (Invoke-RestMethod -Method Put "http://127.0.0.1:$debug/json/new?$address").id
    Start-Sleep 6
    $title = (Tabs | Where-Object id -eq $id).title
    Shot "game-$debugPort"
    Get-Process chrome, msedge -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep 2
    Write-Host "      ${address}: '$title'"
    $title
}
$dinosaur = GameTitle $chrome 9223 'chrome://dino'
$surf = GameTitle $edge 9334 'edge://surf'
Check 'Browser games: they work until a parent blocks them' 1 { $dinosaur -match 'Dino game' -and $surf }
Send @{ command = 'setBrowserGamesOff'; enabled = $true } | Out-Null
Check 'Browser games: the setting reaches Chrome and Edge' 10 { (Get-Item 'HKLM:\SOFTWARE\Policies\Google\Chrome' -ErrorAction SilentlyContinue).GetValue('AllowDinosaurEasterEgg') -eq 0 -and (EdgeGame) -eq 0 }
$blocked = GameTitle $chrome 9223 'chrome://dino'
Check 'Browser games: Chrome''s dinosaur is blocked' 1 { $blocked -and $blocked -notmatch 'Dino game' }
$blocked = GameTitle $edge 9334 'edge://surf' # A refused page has the address as its title, with a slash at the end.
Check 'Browser games: Edge''s surfing game is blocked' 1 { $blocked -eq 'edge://surf/' -and $surf -ne $blocked }
Send @{ command = 'setBrowserGamesOff'; enabled = $false } | Out-Null
Check 'Browser games: allowing them puts back what the PC had' 10 { $null -eq (Get-Item 'HKLM:\SOFTWARE\Policies\Google\Chrome' -ErrorAction SilentlyContinue)?.GetValue('AllowDinosaurEasterEgg') -and (EdgeGame) -eq 1 }
Send @{ command = 'setBrowserGamesOff'; enabled = $true } | Out-Null # Left on, so that removal has something to put back.

StartBrowser $chrome 9222 @("http://other.test:$port/")
Check 'Off: an unlisted site opens' 30 { HasTab 'Welcome - Real other.test' }
Check 'Off: the opened site is on the parent''s list' 20 { (Send @{ command = 'status' }).status.sites | Where-Object { $_.site -eq 'other.test' -and -not $_.ruleId } }
Check 'Off: no policies are set' 1 { -not (Test-Path $blockKey) }
Check 'Off: the PC''s own list is left alone' 1 { HasOwnList }

# Browsers the rules can't reach are blocked with website rules off too, until a parent says otherwise.
$firefox = "$env:ProgramFiles\Mozilla Firefox\firefox.exe"
function OpenFirefox { & $firefox -no-remote -profile (New-Item -ItemType Directory -Force (Join-Path $env:TEMP "fox-$(Get-Random)")).FullName about:blank }
function FirefoxOpen { [bool](Get-Process firefox -ErrorAction SilentlyContinue | Where-Object MainWindowTitle) }
Send @{ command = 'setOtherBrowsers'; enabled = $false } | Out-Null
OpenFirefox
Check 'Other browsers: Firefox opens when they are not blocked' 40 { FirefoxOpen }
Start-Sleep 10
Check 'Other browsers: it stays open' 1 { FirefoxOpen }
Send @{ command = 'setOtherBrowsers'; enabled = $true } | Out-Null
Check 'Other browsers: blocking them closes it' 60 { -not (Get-Process firefox -ErrorAction SilentlyContinue) }
OpenFirefox
Start-Sleep 5
Check 'Other browsers: it can''t be opened again' 40 { -not (Get-Process firefox -ErrorAction SilentlyContinue) }
Check 'Other browsers: Chrome stays open' 1 { HasTab 'Welcome - Real other.test' }

Send @{ command = 'setWebsites'; enabled = $true } | Out-Null
Check 'On: policies are written' 5 { Test-Path $blockKey }
function SafeSetting([string] $name) { (Get-Item 'HKLM:\SOFTWARE\Policies\Google\Chrome' -ErrorAction SilentlyContinue)?.GetValue($name) }
Check 'Safe search: on with the website rules' 10 { (SafeSetting 'ForceGoogleSafeSearch') -eq 1 -and (SafeSetting 'ForceYouTubeRestrict') -eq 1 -and (Get-Item 'HKLM:\SOFTWARE\Policies\Microsoft\Edge').GetValue('ForceBingSafeSearch') -eq 2 }
Send @{ command = 'setSafeSearch'; enabled = $false } | Out-Null
Check 'Safe search: a parent can turn it off' 10 { $null -eq (SafeSetting 'ForceGoogleSafeSearch') }
Send @{ command = 'setSafeSearch'; enabled = $true } | Out-Null
Check 'Safe search: and on again' 10 { (SafeSetting 'ForceGoogleSafeSearch') -eq 1 }
Check 'On: what the PC already blocked stays blocked' 5 { $key = Get-Item $ownList; $key.ValueCount -gt 5 -and ($key.GetValueNames() | Where-Object { $key.GetValue($_) -eq 'already-blocked.test' }) }
Check 'On: an open unlisted page counts as blocked and is closed' 60 { HasTab 'other.test' }
Open "http://www.school.test:$port/"
Check 'On: an always allowed site opens' 15 { HasTab 'Welcome - Real www.school.test' }
# With a space in its address, the way some games have.
Open "http://video.test:$port/my%20game%3F"
Check 'On: a site opens inside its times' 15 { HasTab 'Welcome - Real video.test' }
Shot 'open'
Start-Sleep 5 # The countdown is for a page FocusGuard has seen open while it was allowed.

VideoTimes $false
Check 'Times end: the child gets a countdown' 10 { (Send @{ command = 'status' }).status.closingSoon | Where-Object { $_.itemName -eq 'video.test' -and $_.grace } }
Check 'Times end: the page stays open during the countdown' 1 { HasTab 'Welcome - Real video.test' }
Shot 'countdown'
Check 'Times end: the page is then blocked' 60 { HasTab 'video.test' }
Check 'Times end: it is in the activity list' 10 { (Send @{ command = 'activity' }).activity | Where-Object { $_.itemName -eq 'video.test' -and $_.kind -eq 'Blocked' } }
Start-Sleep 3
Write-Host "      tab names: $(TabNames)"
Shot 'blocked'

$rule = (Send @{ command = 'status' }).status.sites | Where-Object site -eq 'video.test'
Send @{ command = 'startOverride'; kind = 'UnlockItem'; ruleId = $rule.ruleId; minutes = 10 } | Out-Null
Check 'Unlocked by a parent: the page loads by itself' 40 { HasTab 'Welcome - Real video.test' }
Start-Sleep 5

Open "http://school.test:$port/"
Check 'Background: another tab is showing' 15 { HasTab 'Welcome - Real school.test' }
Start-Sleep 4
Send @{ command = 'clearOverrides' } | Out-Null
Check 'Background: a hidden tab whose time is up is blocked too' 60 { HasTab 'video.test' }
Check 'Background: the allowed tabs are untouched' 1 { (HasTab 'Welcome - Real school.test') -and (HasTab 'Welcome - Real www.school.test') }

Check 'Only the tray can say which websites are open' 1 { try { Send @{ command = 'sitesOpen'; sites = @() } | Out-Null; $false } catch { $true } }

Send @{ command = 'askForTime'; ruleId = 'site:other.test'; minutes = 15 } | Out-Null
Check 'Asking: one unlisted site can be asked for' 5 { (Send @{ command = 'status' }).status.pendingRequests | Where-Object itemName -eq 'other.test' }
Send @{ command = 'startOverride'; kind = 'UnlockItem'; ruleId = 'site:other.test'; minutes = 10 } | Out-Null
# The browser needs a moment to hear about the change, so keep trying the way a child would.
Check 'Asking: once approved it opens' 30 { Open "http://other.test:$port/"; Start-Sleep 1; HasTab 'Welcome - Real other.test' }
Send @{ command = 'clearOverrides' } | Out-Null

Remove-Item -Recurse -Force 'HKLM:\SOFTWARE\Policies\Google\Chrome'
Check 'Tampering: deleted policies come back' 5 { (Get-Item $blockKey).ValueCount -gt 5 }
Get-Process FocusGuard.Tray | Stop-Process -Force
Check 'Tampering: a closed tray comes back' 25 { Get-Process FocusGuard.Tray }
Check 'Tampering: the page approved earlier is closed by the new tray' 60 { -not (HasTab 'Welcome - Real other.test') }

# The key's permissions changed so that the service can't write to it.
& {
    $path = 'HKLM:\SOFTWARE\Policies\Google\Chrome'
    $acl = Get-Acl $path
    $acl.AddAccessRule((New-Object System.Security.AccessControl.RegistryAccessRule('SYSTEM', 'SetValue,CreateSubKey,Delete', 'ContainerInherit', 'None', 'Deny')))
    Set-Acl $path $acl
    Remove-Item -Recurse -Force "$path\URLBlocklist"
}
Check 'Tampering: policies come back after their permissions change' 8 { (Get-Item $blockKey).ValueCount -gt 5 }

$page = Join-Path $env:TEMP 'saved game.html'
Set-Content $page '<title>Saved game</title>'
Open $page
Check 'Saved web page: it opens' 10 { HasTab 'Saved game' }
Check 'Saved web page: it is closed as an unlisted site' 40 { -not (HasTab 'Saved game') }

# A tray that is there but frozen. This debug-port browser stays open meanwhile.
Add-Type -Name Nt -Namespace Win32 -MemberDefinition '[DllImport("ntdll.dll")] public static extern int NtSuspendProcess(IntPtr h);'
Open "http://www.school.test:$port/"
$frozen = Get-Process FocusGuard.Tray
$frozen | ForEach-Object { [Win32.Nt]::NtSuspendProcess($_.Handle) | Out-Null }
Check 'Tampering: a frozen tray is replaced' 40 { $now = Get-Process FocusGuard.Tray; $now -and -not ($now | Where-Object Id -in $frozen.Id) }
Start-Sleep 50
Check 'Tampering: the new tray answers, so the browser stays open' 1 { HasTab 'Welcome - Real www.school.test' }

VideoTimes $true
Start-Sleep 6
# A video or song playing in a tab that isn't showing counts towards the daily limit.
Open "http://video.test:$port/play"
Check 'Playing: the page opens' 20 { HasTab 'Song - video.test' }
Start-Sleep 5
Open "http://school.test:$port/"
Start-Sleep 10
Write-Host "      tab names: $(TabNames)"
function VideoSeconds { [int](Send @{ command = 'status' }).status.usedToday.videos }
$before = VideoSeconds
Check 'Playing: a hidden tab uses the daily time' 40 { (VideoSeconds) -ge $before + 10 }

# Rewards and a website's own daily limit, on a website that is always allowed. Somebody is there: a key is pressed now and then.
function BrowserInFront {
    $window = Get-Process chrome -ErrorAction SilentlyContinue | Where-Object MainWindowTitle | Select-Object -First 1
    if ($window) { (New-Object -ComObject WScript.Shell).AppActivate($window.Id) | Out-Null }
    [Win32.Keys]::Press(0x10, 0x10)
}
function Reward { (Send @{ command = 'status' }).status.day.reward }
Send @{ command = 'setRewards'; rewards = @{ on = $true; sites = @('school.test'); earnMinutes = 5; rewardMinutes = 10; maxMinutesADay = 20; groupId = 'videos' } } | Out-Null
Check 'Rewards: the child sees them' 5 { (Reward).group -eq 'Videos' }
Check 'Rewards: time on the page in front counts' 110 { BrowserInFront; (Reward).doneMinutes -ge 1 }
# The service starts again with other numbers in its state file, and goes by its own.
$done = (Reward).doneMinutes
Invoke-AsSystem @'
$path = "$env:ProgramData\FocusGuard\state.json"
Get-Process FocusGuard.Service -ErrorAction SilentlyContinue | Where-Object SessionId -eq 0 | Stop-Process -Force
$state = Get-Content $path -Raw | ConvertFrom-Json
$state.reward.readyMinutes = 90
$state.reward.readyDay = $state.usage.day
$state.usage.seconds.'*revision*' = 270
$state | ConvertTo-Json -Depth 20 | Set-Content $path -Encoding UTF8
'numbers written'
'@ | ForEach-Object { Write-Host "NOTE  $_" }
Start-Sleep 20
Check 'Rewards: the numbers are the same after FocusGuard restarts' 20 { $now = Reward; Write-Host "NOTE  $($now.doneMinutes) done, $($now.readyMinutes) ready"; $now.readyMinutes -eq 0 -and $now.doneMinutes -ge $done -and $now.doneMinutes -le $done + 1 }
Send @{ command = 'setSiteLimit'; siteLimit = @{ site = 'school.test'; dailyLimitMinutes = 1 } } | Out-Null
Check 'Website limit: the page closes once its time is used up' 150 { BrowserInFront; HasTab 'school.test' }
Shot 'site-limit'
$limited = (Send @{ command = 'status' }).status.siteLimitsToday | Where-Object site -eq 'school.test'
Check 'Website limit: other websites stay open' 1 { HasTab 'Song - video.test' }
Send @{ command = 'startOverride'; kind = 'UnlockItem'; ruleId = $limited.ruleId; minutes = 10 } | Out-Null
Check 'Website limit: a parent can give it more time' 40 { -not (HasTab 'school.test') -and (HasTab 'Welcome - Real school.test') }
Send @{ command = 'clearOverrides' } | Out-Null
Send @{ command = 'removeSiteLimit'; siteLimit = @{ site = 'school.test' } } | Out-Null
Check 'Website limit: without it the website works as before' 40 { Open "http://school.test:$port/"; Start-Sleep 1; HasTab 'Welcome - Real school.test' }
# A whole reward: earned, allowed by a parent, and used while its group is closed. FocusGuard restarts twice on the way.
function RestartService { Invoke-AsSystem 'Get-Process FocusGuard.Service -ErrorAction SilentlyContinue | Where-Object SessionId -eq 0 | Stop-Process -Force' | Out-Null; Start-Sleep 20 }
function Waiting { @((Send @{ command = 'status' }).status.pendingRequests | Where-Object ruleId -eq 'reward:videos') }
Send @{ command = 'setRewards'; rewards = @{ on = $true; sites = @('school.test'); earnMinutes = 5; rewardMinutes = 2; maxMinutesADay = 2; groupId = 'videos' } } | Out-Null
Check 'Rewards: a parent is asked once enough is done' 330 { BrowserInFront; Start-Sleep 5; (Waiting).Count -eq 1 }
RestartService
Check 'Rewards: the request is there once after FocusGuard restarts' 20 { (Waiting).Count -eq 1 -and (Waiting)[0].minutes -eq 2 -and (Reward).readyMinutes -eq 0 }
VideoTimes $false
Check 'Rewards: the group is closed' 90 { Open "http://video.test:$port/"; Start-Sleep 4; -not (HasTab 'Welcome - Real video.test') -and -not (HasTab 'Song - video.test') }
Send @{ command = 'startOverride'; kind = 'UnlockItem'; ruleId = 'reward:videos'; minutes = 2 } | Out-Null
RestartService
Check 'Rewards: the time is ready once after FocusGuard restarts' 20 { (Reward).readyMinutes -eq 2 -and (Waiting).Count -eq 0 }
Check 'Rewards: nothing opens until the child starts it' 1 { -not (HasTab 'Welcome - Real video.test') }
Send @{ command = 'useReward' } | Out-Null
Check 'Rewards: the group opens when the child starts it' 40 { Open "http://video.test:$port/"; Start-Sleep 2; HasTab 'Welcome - Real video.test' }
Check 'Rewards: it closes again when the time runs out' 200 { (Reward).readyMinutes -eq 0 -and -not (Reward).until -and -not (HasTab 'Welcome - Real video.test') }
Send @{ command = 'setRewards'; rewards = @{ on = $false } } | Out-Null
VideoTimes $true
Start-Sleep 6

& $browser "--user-data-dir=$userData" "--app=http://video.test:$port/"
Check 'Web app window: opens inside its times' 20 { HasTab 'Welcome - Real video.test' }
Start-Sleep 5
VideoTimes $false
Check 'Web app window: closed when its time ends' 75 { -not (HasTab 'Welcome - Real video.test') }

# A page that changes its title during the countdown, in a tab that is then hidden.
VideoTimes $true
Start-Sleep 6
Open "http://video.test:$port/renamed"
Check 'Changed title: the page opens' 20 { HasTab 'Welcome - Real video.test' }
Start-Sleep 5
VideoTimes $false
Check 'Changed title: it has a new title in the countdown' 20 { HasTab 'Later - Renamed page' }
Start-Sleep 3
Open "http://school.test:$port/"
Start-Sleep 2
Check 'Changed title: the hidden tab is blocked when the countdown ends' 75 { -not (HasTab 'Later - Renamed page') }

# The ready-made groups, with real websites because the lists are real.
function Sites { (Send @{ command = 'status' }).status.siteLists }
# A page that hasn't loaded has its address as its title. A real title can start with the site's name too.
function OpenPage([string] $site) { [bool](Tabs | Where-Object { $_.url -match "^https?://([a-z0-9-]+\.)*$([regex]::Escape($site))/" -and $_.title -and $_.title -notmatch "^(www\.)?$([regex]::Escape($site))(/|$)" }) }
function BlockedPage([string] $site) { [bool](Tabs | Where-Object { $_.title -match "^(www\.)?$([regex]::Escape($site))$" }) }
function InPage([string] $url, [string] $script) { Write-Host "      $(FromPage $url $script)" }
function FromPage([string] $url, [string] $script) {
    $tab = Tabs | Where-Object { $_.url -like $url } | Select-Object -First 1
    if (-not $tab) { return "no tab at $url" }
    $socket = New-Object System.Net.WebSockets.ClientWebSocket
    try {
        $none = [Threading.CancellationToken]::None
        $socket.ConnectAsync($tab.webSocketDebuggerUrl, $none).Wait(5000) | Out-Null
        $bytes = [Text.Encoding]::UTF8.GetBytes((@{ id = 1; method = 'Runtime.evaluate'; params = @{ expression = $script; returnByValue = $true } } | ConvertTo-Json -Compress -Depth 5))
        $socket.SendAsync([ArraySegment[byte]]::new($bytes), 'Text', $true, $none).Wait(5000) | Out-Null
        $answer = New-Object byte[] 65536
        $got = $socket.ReceiveAsync([ArraySegment[byte]]::new($answer), $none)
        if ($got.Wait(5000)) { [Text.Encoding]::UTF8.GetString($answer, 0, $got.Result.Count) }
    }
    finally { $socket.Dispose() }
}
Check 'Groups: the lists are downloaded' 120 { -not (Sites | Where-Object count -eq 0) }
Sites | ForEach-Object { Write-Host "      $($_.name): $($_.group) $($_.groupName), $($_.count) websites" }
$chromeKey = 'HKLM:\SOFTWARE\Policies\Google\Chrome'
Check 'Groups: nothing to check while unlisted sites are blocked' 5 { (Get-Item $chromeKey).GetValue('ProxySettings') -match '/safe\.pac' }
# The picture a parent gets of a website that is blocked here. It opens in a browser nobody sees, which these rules must leave alone.
function Preview([string] $address) {
    $made = (Send @{ command = 'previewSite'; site = $address }).preview
    if ($made.picture) { Write-Host "SHOT preview-$($made.site) $($made.picture)" } else { Write-Host "      no picture of ${address}: $($made.problem)" }
    $made
}
Check 'Preview: a picture of a blocked website is made' 100 { (Preview 'https://www.iana.org/').picture }
Check 'Preview: another one' 100 { (Preview 'https://example.com/').picture }
Check 'Preview: none of a gambling website' 1 { $made = Preview 'https://www.bet365.com/'; $made.problem -and -not $made.picture }
Check 'Preview: the website itself stays blocked' 40 { Open 'https://www.iana.org/'; Start-Sleep 3; BlockedPage 'iana.org' }
Check 'Preview: its browser and files are gone afterwards' 60 { -not (Get-ChildItem (Join-Path $env:LOCALAPPDATA 'FocusGuard\Preview') -ErrorAction SilentlyContinue) }
$allDay = @(@{ days = @(0..6); start = '00:00:00'; end = '00:00:00' })
Send @{ command = 'saveGroup'; appGroup = @{ id = 'games'; name = 'Games'; schedule = $allDay } } | Out-Null
Start-Sleep 10 # The hidden tab from before is being blocked.
Open 'https://www.chess.com/'
Check 'Groups: a game site on the list opens by itself at Games times' 60 { OpenPage 'chess.com' }
Send @{ command = 'saveGroup'; appGroup = @{ id = 'games'; name = 'Games'; schedule = @() } } | Out-Null
# Social starts with after-school times, which this test can run in.
Send @{ command = 'saveGroup'; appGroup = @{ id = 'social'; name = 'Social'; schedule = @() } } | Out-Null
Send @{ command = 'setSiteDefault'; group = 'Always' } | Out-Null
Check 'Groups: the browser is told to check' 5 { (Get-Item $chromeKey).GetValue('ProxySettings') -match '127\.0\.0\.1.*(?<!/safe)\.pac' }
Start-Sleep 10
Open 'https://example.com/'
Check 'Groups: a site on no list opens' 30 { OpenPage 'example.com' }
Open 'https://www.google.com/search?q=volcano'
Check 'Safe search: Google is told to be safe' 30 { Tabs | Where-Object { $_.url -match '^https://www\.google\.com/.*safe(=|%3D)active' } }
foreach ($search in 'www.bing.com/search?q=volcano', 'duckduckgo.com/?q=volcano') {
    $engine = $search.Split('/')[0]
    Open "https://$search"
    Check "Safe search: $engine opens at its safe address" 40 { OpenPage ($engine -replace '^www\.') }
    Check "Safe search: $engine shows results" 60 { (FromPage "https://$engine/*" "document.body.innerText.length > 800") -match 'true' }
    InPage "https://$engine/*" "document.title + ' | ' + document.body.innerText.replace(/\s+/g, ' ').slice(0, 700)"
}
Shot 'safe-search'
Open 'https://html.duckduckgo.com/html/?q=volcano'
Check 'Safe search: an address without a safe one is blocked' 30 { BlockedPage 'html.duckduckgo.com' }
Open 'https://www.bet365.com/'
Check 'Groups: a gambling site is blocked' 30 { BlockedPage 'bet365.com' }
Shot 'group-blocked'
Check 'Groups: a game site is blocked when Games time ends' 90 { BlockedPage 'chess.com' }
# After the check above, so the two real websites don't get in each other's way.
Open 'https://www.ecosia.org/search?q=volcano'
Check 'Safe search: a search engine it can''t reach is blocked' 30 { BlockedPage 'ecosia.org' }
Send @{ command = 'setSiteGroup'; site = 'ecosia.org'; group = 'Always' } | Out-Null
Start-Sleep 10
Open 'https://www.ecosia.org/'
Check 'Safe search: unless a parent allows it' 40 { OpenPage 'ecosia.org' }
# Social starts out allowed from 16:00, so without this the answer depends on when the check runs.
Send @{ command = 'saveGroup'; appGroup = @{ id = 'social'; name = 'Social'; schedule = @() } } | Out-Null
Open 'https://www.flickr.com/'
Check 'Groups: a social site is blocked outside its times' 30 { BlockedPage 'flickr.com' }
Send @{ command = 'setSiteGroup'; site = 'group:social'; group = 'Always' } | Out-Null
Check 'Groups: allowing the group opens it' 60 { Open 'https://www.flickr.com/'; Start-Sleep 3; OpenPage 'flickr.com' }
Send @{ command = 'setSiteDefault'; group = 'Blocked' } | Out-Null
Send @{ command = 'startOverride'; kind = 'FreeTime'; minutes = 10 } | Out-Null
Start-Sleep 10
Check 'Groups: free time opens other sites' 30 { Open 'https://www.iana.org/'; Start-Sleep 3; OpenPage 'iana.org' }
Open 'https://www.betfair.com/'
Check 'Groups: gambling stays blocked in free time' 30 { BlockedPage 'betfair.com' }
Send @{ command = 'startOverride'; kind = 'UnlockItem'; ruleId = 'site:betfair.com'; minutes = 10 } | Out-Null
Check 'Groups: a parent can still allow one site' 40 { -not (BlockedPage 'betfair.com') }
Send @{ command = 'clearOverrides' } | Out-Null
Send @{ command = 'setSiteGroup'; site = 'paddypower.com'; group = 'Blocked' } | Out-Null
Send @{ command = 'startOverride'; kind = 'FreeTime'; minutes = 10 } | Out-Null
Start-Sleep 10
Open 'https://www.paddypower.com/'
Check 'Groups: a gambling site also blocked by hand stays blocked in free time' 30 { BlockedPage 'paddypower.com' }
Send @{ command = 'clearOverrides' } | Out-Null
Restart-Service FocusGuard -Force -ErrorAction SilentlyContinue
Start-Sleep 8
Check 'Groups: the lists are kept when FocusGuard restarts' 20 { -not (Sites | Where-Object count -eq 0) }

# AI helpers, with everything else allowed: open until homework mode starts, and none of them in it. These are the real sites.
Send @{ command = 'setSiteDefault'; group = 'Always' } | Out-Null
$aiSettings = @{ GeminiSettings = 1; AIModeSettings = 1; SearchContentSharingSettings = 1; HelpMeWriteSettings = 2 }
function AiButtonsOff { $key = Get-Item $chromeKey; -not ($aiSettings.Keys | Where-Object { $key.GetValue($_) -ne $aiSettings[$_] }) }
function AiModeShowing { [bool](Tabs | Where-Object { $_.url -match 'google\.com/search\?.*udm=50' -and $_.title -notmatch '^(www\.)?google\.com' }) }
Start-Sleep 8
Check 'AI: the browser''s own AI buttons are left alone at other times' 10 { $null -eq (Get-Item $chromeKey).GetValue('GeminiSettings') }
Open 'https://gemini.google.com/app'
Check 'AI: Gemini opens at other times' 40 { Tabs | Where-Object { $_.url -match '^https://(gemini|accounts)\.google\.com/' -and $_.title -and $_.title -notmatch '^gemini\.google\.com' } }
# An AI helper's own program goes with the websites.
$claude = Join-Path $env:LOCALAPPDATA 'AnthropicClaude\claude.exe'
New-Item -ItemType Directory -Force (Split-Path $claude) | Out-Null
Copy-Item "$env:windir\System32\ping.exe" $claude
Start-Process $claude -ArgumentList '-n 600 127.0.0.1' -WindowStyle Hidden
Start-Sleep 8
Check 'AI: a helper''s own program runs at other times' 5 { Get-Process claude -ErrorAction SilentlyContinue }
Send @{ command = 'startOverride'; kind = 'HomeworkMode'; minutes = 20 } | Out-Null
Check 'AI: homework mode turns off the browser''s own AI buttons' 10 { AiButtonsOff }
Check 'AI: homework mode closes a helper''s own program' 90 { -not (Get-Process claude -ErrorAction SilentlyContinue) }
Check 'AI: Gemini is closed when homework mode starts' 90 { BlockedPage 'gemini.google.com' }
foreach ($site in 'chatgpt.com', 'claude.ai', 'copilot.microsoft.com') {
    Open "https://$site/"
    Check "AI: $site is blocked in homework mode" 30 { BlockedPage $site }
}
Open 'https://www.google.com/search?q=volcano&udm=50'
Check 'AI: Google''s AI Mode is blocked in homework mode' 30 { (Tabs | Where-Object { $_.url -match 'udm=50' }) -and -not (AiModeShowing) }
Shot 'ai-mode-blocked'
Open 'https://www.google.com/'
Check 'AI: Google itself still opens' 40 { HasTab 'Google' }
# Google changes the address of the page that is open, without loading a new one.
InPage 'https://www.google.com/' "history.pushState(null, '', '/search?q=glacier&udm=50'); document.title = 'glacier - AI'"
Check 'AI: AI Mode started inside a page is closed' 60 { -not (HasTab 'glacier - AI') }
OpenTabs
Open 'chrome://policy'
Invoke-RestMethod -Method Put "http://127.0.0.1:$debug/json/new?chrome://policy" | Out-Null
Start-Sleep 4
Shot 'ai-policies'
Send @{ command = 'clearOverrides' } | Out-Null
Check 'AI: the browser''s own AI buttons are back after homework mode' 20 { $null -eq (Get-Item $chromeKey).GetValue('GeminiSettings') }
Start-Sleep 10 # Until the browser has read its new rules. A page it blocked before that stays on screen.
Open 'https://chatgpt.com/'
Check 'AI: chatgpt.com is back after homework mode' 40 { Tabs | Where-Object { $_.url -match '^https://chatgpt\.com/' -and $_.title -and $_.title -notmatch '^chatgpt\.com' } }

# With sites on no list blocked, a school site opens by itself. This one is on the public list of games as well.
Send @{ command = 'setSiteDefault'; group = 'Blocked' } | Out-Null
Start-Sleep 8
# These are the real sites, so one of them being slow or down is no failure. One that is blocked is.
$homework = 'mathsgenie.co.uk', 'corbettmaths.com', 'educake.co.uk'
$homework | ForEach-Object { Open "https://www.$_/"; Start-Sleep 3 }
Check 'School: homework sites open with nothing set up' 40 { [bool]($homework | Where-Object { OpenPage $_ }) }
# A page that is still loading has its address as the title, like a blocked one. A blocked one keeps it.
Check 'School: none of them is blocked' 20 { -not ($homework | Where-Object { BlockedPage $_ }) }
Open 'https://www.phonicsplay.co.uk/'
Check 'School: one that is also on the list of games opens' 40 { OpenPage 'phonicsplay.co.uk' }
OpenTabs

# One Google Site is allowed by itself. The browser goes by the start of an address, so it lets one through whose name starts
# the same, and the tray has to close that.
Send @{ command = 'setSiteGroup'; site = 'https://sites.google.com/view/focusguard-test/home'; group = 'Always' } | Out-Null
Start-Sleep 8
function GoogleSite([string] $name) { HasTab "Site $name" }
Open 'https://sites.google.com/view/focusguard-test'
Check 'Google Sites: the one a parent allowed opens' 40 { GoogleSite 'focusguard-test' }
Open 'https://sites.google.com/view/focusguard-test-games'
$seen = $false
Check 'Google Sites: one whose name starts the same is closed' 60 {
    $open = GoogleSite 'focusguard-test-games'
    if ($open) { $script:seen = $true }
    $script:seen -and -not $open
}
Write-Host "      it was open first: $seen"
Check 'Google Sites: the allowed one stays open' 1 { GoogleSite 'focusguard-test' }
OpenTabs
# When a tab's close button can't be used, the browser is asked itself, by the number of its "Close tab" command.
Add-Type -Name Ask -Namespace Win32 -MemberDefinition '[DllImport("user32.dll")] public static extern bool PostMessage(IntPtr window, uint message, IntPtr w, IntPtr l);'
$before = @(Tabs | ForEach-Object id)
Open 'about:blank'
Check 'Closing a tab: another one opens' 20 { @(Tabs | Where-Object id -notin $before).Count -eq 1 }
Start-Sleep 2
Get-Process chrome | Where-Object MainWindowTitle | Select-Object -First 1 | ForEach-Object { [Win32.Ask]::PostMessage($_.MainWindowHandle, 0x111, [IntPtr] 34015, [IntPtr]::Zero) | Out-Null }
Check 'Closing a tab: the browser closes only the one showing when asked' 20 { $now = @(Tabs | ForEach-Object id); $now.Count -eq $before.Count -and -not ($now | Where-Object { $_ -notin $before }) }

# The parent's list of websites visited, with one opened in a private window.
Send @{ command = 'setSiteGroup'; site = 'private.test'; group = 'Always' } | Out-Null
Start-Sleep 8
& $browser "--user-data-dir=$userData" --incognito "http://private.test:$port/secret-page"
function Visits { (Send @{ command = 'siteVisits' }).siteVisits }
# Searches are only kept once a parent turns that on.
Open 'https://www.bing.com/search?q=first+words&form=QBLH'
Start-Sleep 12
Check 'Searches: not kept to start with' 1 { -not (Visits | Where-Object search) }
Send @{ command = 'setSearchWords'; enabled = $true } | Out-Null
Open 'https://www.bing.com/search?q=second+words&form=QBLH'
Check 'Searches: the words are listed once a parent turns that on' 30 { Visits | Where-Object { $_.search -eq 'second words' } }
OpenTabs
Visits | Where-Object search | ForEach-Object { Write-Host "      $($_.name): $($_.search)" }
Check 'Visited: a site in a private window is listed' 40 { Visits | Where-Object { $_.site -eq 'private.test' -and $_.seconds -ge 5 } }
Visits | ForEach-Object { Write-Host "      $($_.at) $($_.name), $($_.seconds) s" }
Check 'Visited: an allowed site is listed' 1 { Visits | Where-Object { $_.site -eq 'school.test' -and $_.seconds -ge 5 } }
Check 'Visited: a blocked site isn''t' 1 { -not (Visits | Where-Object site -eq 'bet365.com') }
& $browser "--user-data-dir=$userData" --incognito "http://hidden.test:$port/"
Check 'Private window: an unlisted site is blocked there too' 20 { HasTab 'hidden.test' }
Start-Sleep 65
Check 'Visited: only names are kept, never pages' 1 { $kept = Read-Locked "$env:ProgramData\FocusGuard\site-visits.jsonl"; $kept -and -not ($kept -match 'secret-page|/play|my game|renamed') }

Send @{ command = 'deleteSiteVisits' } | Out-Null
Check 'Visited: deleting the list removes what was kept' 1 { -not ((Read-Locked "$env:ProgramData\FocusGuard\site-visits.jsonl") -match 'school|words') }

# A browser window that doesn't answer.
Get-Process chrome | Where-Object MainWindowTitle | ForEach-Object { [Win32.Nt]::NtSuspendProcess($_.Handle) | Out-Null }
Check 'Tampering: a browser that can''t be read is closed' 150 { -not (Get-Process chrome -ErrorAction SilentlyContinue | Where-Object MainWindowHandle -ne 0) }

Get-Process chrome -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep 2

VideoTimes $true
Start-Sleep 4
StartBrowser $edge 9333 @("http://other.test:$port/")
Check 'Edge: an unlisted site is blocked' 40 { HasTab 'other.test' }
Write-Host "      tab names: $(TabNames)"
Start-Sleep 4 # FocusGuard reloads the blocked page once. A tab opened at that very moment would get the reload instead and stay empty.
# Opened as a child would, so its tab is the one showing. (A tab never looked at is dealt with when it is.)
Open "http://video.test:$port/"
Check 'Edge: a site opens inside its times' 20 { HasTab 'Welcome - Real video.test' }
Start-Sleep 6
VideoTimes $false
Check 'Edge: the page is blocked when its time ends' 75 { HasTab 'video.test' }
# With unlisted sites allowed, so that only the ready-made groups and Edge's own game are blocked.
Send @{ command = 'setSiteDefault'; group = 'Always' } | Out-Null
Start-Sleep 10
Open 'https://www.bet365.com/'
Check 'Edge: a gambling site is blocked' 40 { BlockedPage 'bet365.com' }
Open 'https://example.com/'
Check 'Edge: a site on no list opens' 30 { OpenPage 'example.com' }
# Opened through the browser itself, because it ignores its own pages on the command line.
Invoke-RestMethod -Method Put "http://127.0.0.1:$debug/json/new?edge://surf" | Out-Null
Check 'Edge: its own game is blocked' 15 { Tabs | Where-Object { $_.url -eq 'edge://surf/' -and $_.title -match '^edge://surf' } }
Write-Host "      surf: $(Tabs | ForEach-Object { "$($_.url) [$($_.title)]" })"
Shot 'surf'
Send @{ command = 'setSiteDefault'; group = 'Blocked' } | Out-Null
Open "http://www.school.test:$port/"
# A locked PC: nothing on the screen can be read, and that's no reason to close the browser.
$tabsBefore = @(Tabs).Count
rundll32.exe user32.dll,LockWorkStation
Start-Sleep 10
Write-Host "      locked: $([bool](Get-Process LogonUI -ErrorAction SilentlyContinue))"
Start-Sleep 110
Check 'Locked for two minutes: the browser stays open' 1 { @(Tabs).Count -ge $tabsBefore -and $tabsBefore -gt 0 }
Check 'Tampering: ending the tray again and again closes the browser' 90 { Get-Process FocusGuard.Tray -ErrorAction SilentlyContinue | Stop-Process -Force; -not (Get-Process msedge -ErrorAction SilentlyContinue | Where-Object MainWindowTitle) }
Get-Process msedge -ErrorAction SilentlyContinue | Stop-Process -Force

# Google without AI answers, with our own extension from Chrome's store.
$forced = (Get-Content (Join-Path $PSScriptRoot '../../src/FocusGuard.Core/ai-sites.json') -Raw | ConvertFrom-Json).extension
$installKey = 'HKLM:\SOFTWARE\Policies\Google\Chrome\ExtensionInstallForcelist'
$forcedKey = "HKLM:\SOFTWARE\Policies\Google\Chrome\3rdparty\extensions\$forced\policy"
function ForcedInstalled { [bool](Get-ChildItem (Join-Path $userData "Default\Extensions\$forced") -ErrorAction SilentlyContinue) }
New-Item $installKey -Force | Out-Null
Set-ItemProperty $installKey -Name 1 -Value 'ghbmnnjooekpmoecnnnilnnbdlolhkhi' # An extension this PC installs by itself, which has to stay.
Send @{ command = 'setSiteDefault'; group = 'Always' } | Out-Null
Send @{ command = 'setNoAiAnswers'; enabled = $true } | Out-Null
Check 'No AI answers: Chrome is told to install the extension, beside the PC''s own' 10 { $key = Get-Item $installKey; $key.ValueCount -eq 2 -and ($key.GetValueNames() | Where-Object { $key.GetValue($_) -like "$forced;*" }) }
Check 'No AI answers: the extension''s own switch is set' 5 { (Get-Item $forcedKey).GetValue('WebResultsOnly') -eq 1 }
Check 'No AI answers: Incognito and Guest windows are off' 5 { (SafeSetting 'IncognitoModeAvailability') -eq 1 -and (SafeSetting 'BrowserGuestModeEnabled') -eq 0 }
StartBrowser $chrome 9225 @('https://example.com/')
# Chrome's own profiles are where FocusGuard looks for the extension, so they get one too, in a window of their own.
$ownData = Join-Path $env:LOCALAPPDATA 'Google\Chrome\User Data'
Check 'No AI answers: Google''s results are blocked until the extension is there' 5 { $key = Get-Item $blockKey; $key.GetValueNames() | Where-Object { $key.GetValue($_) -eq 'www.google.com' } }
function PlainAllowed { $key = Get-Item 'HKLM:\SOFTWARE\Policies\Google\Chrome\URLAllowlist'; [bool]($key.GetValueNames() | Where-Object { $key.GetValue($_) -eq 'www.google.com/search' }) }
if (-not (Test-Path (Join-Path $ownData "Default\Extensions\$forced"))) { Check 'No AI answers: and not allowed yet' 1 { -not (PlainAllowed) } }
Start-Process $chrome @('--no-first-run', '--no-default-browser-check', 'about:blank')
Check 'No AI answers: Google opens once the extension is there' 90 { PlainAllowed }
Check 'No AI answers: Chrome opens' 30 { OpenPage 'example.com' }
Check 'No AI answers: Chrome installs the extension by itself' 90 { ForcedInstalled }
Open 'https://www.bing.com/search?q=volcano'
Check 'No AI answers: Bing''s results are blocked' 30 { BlockedPage 'bing.com' }
# The setting is written first and Windows tells Chrome about it afterwards. A page opened in between is blocked, and stays so until it's opened again.
Start-Sleep 10
Check 'No AI answers: Google stays open to Chrome' 1 { PlainAllowed }
Open 'https://www.google.com/search?q=volcano'
Check 'No AI answers: Google opens in Chrome' 40 { Tabs | Where-Object { $_.url -match '^https://www\.google\.com/' -and $_.title -and $_.title -notmatch '^(www\.)?google\.com$' } }
Check 'No AI answers: Google shows its plain list of websites' 5 { Tabs | Where-Object url -match '^https://www\.google\.com/.*udm(=|%3D|%253D)14' }
OpenTabs
Set-ItemProperty (Split-Path $installKey) -Name ExtensionSettings -Value "{`"$forced`":{`"installation_mode`":`"blocked`"}}"
Check 'No AI answers: changed settings for extensions are put right' 5 { (SafeSetting 'ExtensionSettings') -match 'force_installed' -and (SafeSetting 'ExtensionSettings') -notmatch 'blocked' }
Remove-ItemProperty $forcedKey -Name WebResultsOnly
Check 'No AI answers: a deleted setting comes back' 5 { (Get-Item $forcedKey).GetValue('WebResultsOnly') -eq 1 }
& $browser "--user-data-dir=$userData" --incognito 'https://example.org/'
Start-Sleep 5
Shot 'incognito'
Write-Host "      tabs: $(Tabs | ForEach-Object { "$($_.url) [$($_.title)]" })"
Send @{ command = 'setNoAiAnswers'; enabled = $false } | Out-Null
Check 'No AI answers: turning it off puts back what the PC had' 10 { $key = Get-Item $installKey; $key.ValueCount -eq 1 -and $key.GetValue('1') -like 'ghbm*' -and $null -eq (SafeSetting 'IncognitoModeAvailability') -and $null -eq (SafeSetting 'ExtensionSettings') -and $null -eq (Get-Item $forcedKey -ErrorAction SilentlyContinue)?.GetValue('WebResultsOnly') }
Check 'No AI answers: Chrome takes the extension out again' 60 { -not (ForcedInstalled) }
Send @{ command = 'setNoAiAnswers'; enabled = $true } | Out-Null # Left on, so that removal has something to put back.
Check 'No AI answers: and on again' 10 { (Get-Item $forcedKey).GetValue('WebResultsOnly') -eq 1 }
Get-Process chrome, msedge -ErrorAction SilentlyContinue | Stop-Process -Force
# Edge can't have the extension on a home PC.
StartBrowser $edge 9335 @('https://www.google.com/search?q=volcano')
Check 'No AI answers: Edge doesn''t search Google' 40 { BlockedPage 'google.com' }
Get-Process msedge -ErrorAction SilentlyContinue | Stop-Process -Force

& (Join-Path $Build 'uninstall.ps1') -Pin $pin
Check 'Removal: no policies are left behind' 10 { -not (Test-Path $blockKey) }
Check 'Removal: the extension''s settings are gone' 5 { (Get-Item $installKey).ValueCount -eq 1 -and $null -eq (Get-Item $forcedKey -ErrorAction SilentlyContinue)?.GetValue('WebResultsOnly') -and $null -eq (SafeSetting 'IncognitoModeAvailability') }
Check 'Removal: the PC''s own list is back' 5 { HasOwnList }
Check 'Removal: the PC''s own setting for Edge''s game is back' 5 { (EdgeGame) -eq 1 }
Check 'Removal: the PC''s own proxy setting is back' 5 { (EdgeProxy) -eq '{"ProxyMode":"direct"}' }

if ($failed) { ServiceLog; throw "$failed check(s) failed" }
Write-Host 'All website checks passed.' -ForegroundColor Green
