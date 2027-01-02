<#
.SYNOPSIS
  Installs FocusGuard with its Setup wizard, fills it with a made-up child ("Sam") and made-up apps, and takes a picture
  of every screen, for checking the look and for the user guide. Only for a throwaway test machine.
.PARAMETER Setup
  FocusGuard-Setup.exe with the app inside.
.PARAMETER Out
  Folder for the pictures. They are also printed in the log as text (lines starting SHOT).
#>
param([Parameter(Mandatory)] [string] $Setup, [Parameter(Mandatory)] [string] $Out)

$ErrorActionPreference = 'Stop'
$pin = '4821'
New-Item -ItemType Directory -Force $Out | Out-Null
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
  [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out R r);
  [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int c);
  public struct R { public int L, T, Rt, B; }
  public static void Click(int x, int y) { SetCursorPos(x, y); System.Threading.Thread.Sleep(150); mouse_event(2, 0, 0, 0, IntPtr.Zero); mouse_event(4, 0, 0, 0, IntPtr.Zero); }
  public static void Wheel(int x, int y, int d) { SetCursorPos(x, y); System.Threading.Thread.Sleep(150); mouse_event(0x800, 0, 0, unchecked((uint)d), IntPtr.Zero); }
  // The front-most visible window with exactly this title.
  public static IntPtr Find(string title) {
    var found = IntPtr.Zero;
    EnumWindows((h, p) => {
      var t = new System.Text.StringBuilder(200); GetWindowText(h, t, 200);
      if (!IsWindowVisible(h) || t.ToString() != title || Rect(h)[2] < 100) return true;
      found = h; return false; }, IntPtr.Zero);
    return found; }
  public static void MoveAway() { SetCursorPos(2, 2); }
  public static int[] Rect(IntPtr h) { R r; GetWindowRect(h, out r); return new[] { r.L, r.T, r.Rt - r.L, r.B - r.T }; }
  [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
  public static void Close(IntPtr h) { PostMessage(h, 0x10, IntPtr.Zero, IntPtr.Zero); }
  public static void CloseStarting(string start) {
    EnumWindows((h, p) => {
      var t = new System.Text.StringBuilder(200); GetWindowText(h, t, 200);
      if (IsWindowVisible(h) && t.ToString().StartsWith(start)) { Console.WriteLine("Closing: " + t); Close(h); }
      return true; }, IntPtr.Zero); }
  public static void Hide(IntPtr h) { ShowWindow(h, 6); }
  [DllImport("user32.dll")] static extern bool MoveWindow(IntPtr h, int x, int y, int w, int ht, bool paint);
  public static void SetWidth(IntPtr h, int w) { var r = Rect(h); MoveWindow(h, r[0], r[1], w, r[3], true); }
  [StructLayout(LayoutKind.Sequential)] public struct P { public int X, Y; }
  [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(P p);
  [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
  // The front-most visible window of a class, whoever owns it.
  public static IntPtr FindClass(string name) {
    var found = IntPtr.Zero;
    EnumWindows((h, p) => {
      var t = new System.Text.StringBuilder(200); GetClassName(h, t, 200);
      if (!IsWindowVisible(h) || t.ToString() != name) return true;
      found = h; return false; }, IntPtr.Zero);
    return found; }
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, System.Text.StringBuilder t, int max);
  // The text a control in another program shows.
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h, uint m, IntPtr w, System.Text.StringBuilder t);
  public static string TextOf(IntPtr h) { var t = new System.Text.StringBuilder(200); SendMessage(h, 0x0D, (IntPtr)200, t); return t.ToString(); }
  // Changes the size of the screen until the PC restarts. 0 when it worked.
  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct Mode {
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device; public short Spec, Driver, Size, Extra; public int Fields, X, Y, Turned, Output;
    public short Colour, Duplex, YRes, TT, Collate; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Form;
    public short LogPixels; public int Bits, Width, Height, Flags, Hertz, A, B, C, D, E, F, G, H; }
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettings(string d, int n, ref Mode m);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int ChangeDisplaySettings(ref Mode m, int f);
  public static int Resolution(int w, int h) {
    var m = new Mode(); m.Size = (short)Marshal.SizeOf(typeof(Mode)); EnumDisplaySettings(null, -1, ref m);
    m.Width = w; m.Height = h; m.Fields = 0x80000 | 0x100000; return ChangeDisplaySettings(ref m, 0); }
  // This script measures and draws in real pixels, also when Windows makes things bigger.
  [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);
  public static void RealPixels() { SetThreadDpiAwarenessContext((IntPtr)(-4)); }
  [DllImport("user32.dll")] static extern bool SystemParametersInfo(uint a, int n, IntPtr p, uint f);
  [DllImport("user32.dll")] static extern int GetDpiForWindow(IntPtr h);
  // Steps above the size Windows suggests: 1 is 125% and 2 is 150% where it suggests 100%.
  public static void Scaling(int steps) { SystemParametersInfo(0x9F, steps, IntPtr.Zero, 1); }
  public static int Percent(IntPtr h) { return GetDpiForWindow(h) * 100 / 96; }
  // What resizing answer the window a mouse meets at this screen point gives (WM_NCHITTEST).
  public static int HitTest(int x, int y) {
    var h = WindowFromPoint(new P { X = x, Y = y });
    return (int)SendMessage(h, 0x84, IntPtr.Zero, (IntPtr)((y << 16) | (x & 0xFFFF))); }
}
'@
$panel = "FocusCollie $([char]0x2013) Parent"
$ui = [System.Windows.Automation.AutomationElement]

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

# FocusGuard's own window that is showing, by its title. Pop-ups share the title "FocusCollie", so the newest wins.
function Window([string] $title, [int] $seconds = 20) {
    $until = (Get-Date).AddSeconds($seconds)
    do {
        $h = [Win]::Find($title)
        if ($h -ne [IntPtr]::Zero) { return $h }
        Start-Sleep -Milliseconds 300
    } while ((Get-Date) -lt $until)
    throw "No window called '$title'"
}

function Picture([string] $name, [int[]] $r) {
    [Win]::MoveAway(); Start-Sleep -Milliseconds 700
    $bmp = New-Object System.Drawing.Bitmap $r[2], $r[3]
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($r[0], $r[1], 0, 0, $bmp.Size)
    $file = Join-Path $Out "$name.png"
    $bmp.Save($file, [System.Drawing.Imaging.ImageFormat]::Png)
    Write-Host "SHOT $name $([Convert]::ToBase64String([IO.File]::ReadAllBytes($file)))"
}
function Shot([string] $name, [string] $title) { Picture $name ([Win]::Rect((Window $title))) }
function WholeScreen([string] $name) { $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds; Picture $name @($b.X, $b.Y, $b.Width, $b.Height) }

# $right and $down click that far from the middle of it, for parts that are drawn and have no name of their own.
function Press([string] $title, [string] $name, [int] $right = 0, [int] $down = 0) {
    # A part can be missed while the window is being redrawn, so it is looked for more than once.
    foreach ($try in 1..3) {
        $root = $ui::FromHandle((Window $title))
        $found = $root.FindFirst('Descendants', (New-Object System.Windows.Automation.PropertyCondition($ui::NameProperty, $name)))
        if ($found) { break }
        Start-Sleep -Milliseconds 500
    }
    # A filter with a count, such as "New (5)".
    if (-not $found) { $found = $root.FindAll('Descendants', [System.Windows.Automation.Condition]::TrueCondition) | Where-Object { $_.Current.Name -like "$name (*" } | Select-Object -First 1 }
    if (-not $found) {
        $all = $root.FindAll('Descendants', [System.Windows.Automation.Condition]::TrueCondition) | ForEach-Object { $_.Current.Name }
        WholeScreen "missing-$name"
        throw "'$name' isn't in '$title'. It has: $($all -join ' | ')"
    }
    $b = $found.Current.BoundingRectangle
    # Further down or up a page that scrolls: a click there would miss it.
    if ($title -eq $panel) {
        $w = [Win]::Rect((Window $title))
        foreach ($try in 1..12) {
            $middle = $b.Y + $b.Height / 2
            $turn = if ($middle -gt $w[1] + $w[3] - 40) { -240 } elseif ($middle -lt $w[1] + 30 -or ($found.Current.IsOffscreen -and $middle -lt $w[1] + $w[3] / 2)) { 240 } else { 0 }
            if ($turn -eq 0) { break }
            [Win]::Wheel($w[0] + 550, $w[1] + 450, $turn); Start-Sleep -Milliseconds 400
            $now = $found.Current.BoundingRectangle
            if ($now.Y -eq $b.Y) { break }
            $b = $now
        }
    }
    [Win]::Click([int]($b.X + $b.Width / 2 + $right), [int]($b.Y + $b.Height / 2 + $down))
    Start-Sleep -Milliseconds 900
}
# A date box, by its name: a label can have the same one.
function DateBox([string] $title, [string] $name) {
    $box = $ui::FromHandle((Window $title)).FindAll('Descendants', (New-Object System.Windows.Automation.PropertyCondition($ui::NameProperty, $name))) |
        Where-Object { $_.Current.ClassName -like '*SysDateTimePick32*' } | Select-Object -First 1
    if (-not $box) { throw "There is no date box '$name' in '$title'" }
    return $box
}
function DateIn($box) {
    $text = [Win]::TextOf([IntPtr] $box.Current.NativeWindowHandle)
    return [DateTime]::ParseExact($text, 'ddd d MMM yyyy', [Globalization.CultureInfo]::CurrentCulture)
}
# The calendar that is open under a date box, or 0.
function OpenCalendar { [Win]::FindClass('DropDown') }
# Opens the calendar with its button, goes on a month, and clicks the Wednesday in the third line. Gives the day the box then shows.
function PickNextMonth([string] $title, [string] $name) {
    $box = DateBox $title $name
    $before = DateIn $box
    $b = $box.Current.BoundingRectangle
    [Win]::Click([int]($b.Right - 14), [int]($b.Y + $b.Height / 2)); Start-Sleep 1
    $calendar = OpenCalendar
    if ($calendar -eq [IntPtr]::Zero) { WholeScreen "no-calendar-$($name.ToLower().Replace(' ', '-'))"; throw "The calendar of '$name' didn't open" }
    $c = [Win]::Rect($calendar)
    [Win]::Click(($c[0] + 212), ($c[1] + 16)); Start-Sleep 1
    Picture "calendar-$($name.ToLower().Replace(' ', '-'))" @([int]$b.X, [int]($b.Y - 10), 260, 220)
    [Win]::Click(($c[0] + 112), ($c[1] + 84)); Start-Sleep 1
    if ((OpenCalendar) -ne [IntPtr]::Zero) { throw "The calendar of '$name' stayed open after a day was picked" }
    $after = DateIn $box
    Write-Host "${name}: $($before.ToString('yyyy-MM-dd')), then $($after.ToString('yyyy-MM-dd')) picked in the calendar"
    $next = $before.AddMonths(1)
    if ($after.DayOfWeek -ne 'Wednesday' -or $after.Month -ne $next.Month -or $after.Year -ne $next.Year) { throw "'$name' doesn't show the day picked" }
    return $after
}
# Closes whatever pop-ups are showing.
function ClosePopUps {
    foreach ($n in 1..5) {
        $h = [Win]::Find('FocusCollie')
        if ($h -eq [IntPtr]::Zero) { return }
        [Win]::Close($h)
        Start-Sleep 1
    }
}
function Keys([string] $keys) { [System.Windows.Forms.SendKeys]::SendWait($keys); Start-Sleep -Milliseconds 400 }
trap { Write-Host "STOPPED: $_ $($_.ScriptStackTrace)"; WholeScreen 'stopped'; exit 1 }

try { Set-DisplayResolution -Width 1600 -Height 1000 -Force } catch { Write-Host "Screen size unchanged: $_" }
# Out of the way: whatever console windows are open.
Get-Process | Where-Object MainWindowTitle | ForEach-Object { [Win]::Hide($_.MainWindowHandle) }

# Out of the lists: the developer programs this machine comes with.
New-Item -ItemType Directory -Force C:\StartMenuAside | Out-Null
foreach ($menu in "$env:ProgramData\Microsoft\Windows\Start Menu\Programs", "$env:APPDATA\Microsoft\Windows\Start Menu\Programs") {
    Get-ChildItem $menu -Recurse -Filter *.lnk -ErrorAction SilentlyContinue | Where-Object Name -notmatch 'Chrome|Edge' |
        ForEach-Object { Move-Item $_.FullName (Join-Path C:\StartMenuAside "$([guid]::NewGuid()).lnk") -ErrorAction SilentlyContinue }
}
[Win]::CloseStarting('System') # A message Windows shows on this machine.

# ---- Setup
New-Item -ItemType Directory -Force C:\Users\Sam, C:\Users\Parent | Out-Null
$wizard = 'FocusCollie Setup'
Start-Process $Setup
Window $wizard 60 | Out-Null
Start-Sleep 2
Shot 'setup-1-welcome' $wizard
Press $wizard 'Next'
Press $wizard 'Sam'
Shot 'setup-2-account' $wizard
Press $wizard 'Next'
Keys $pin; Keys '{TAB}'; Keys $pin
Shot 'setup-3-pin' $wizard
Press $wizard 'Next'
Shot 'setup-4-learning' $wizard
Press $wizard 'Next'
Shot 'setup-5-unknown-programs' $wizard
Press $wizard 'Next' # Neither answer is chosen yet, so this must not carry on.
if ($ui::FromHandle((Window $wizard)).FindFirst('Descendants', (New-Object System.Windows.Automation.PropertyCondition($ui::NameProperty, 'Install')))) { throw 'Setup went on without an answer about unknown programs' }
Press $wizard 'No, send nothing'
Press $wizard 'Next'
Shot 'setup-5-unknown-websites' $wizard
Press $wizard 'Next' # The same here.
if ($ui::FromHandle((Window $wizard)).FindFirst('Descendants', (New-Object System.Windows.Automation.PropertyCondition($ui::NameProperty, 'Install')))) { throw 'Setup went on without an answer about unknown websites' }
Press $wizard 'No, thank you'
Press $wizard 'Next'
Shot 'setup-6-ready' $wizard
Press $wizard 'Install'
Shot 'setup-7-installing' $wizard
function WaitFor([string] $name, [int] $seconds) {
    $until = (Get-Date).AddSeconds($seconds)
    while (-not ($ui::FromHandle((Window $wizard)).FindFirst('Descendants', (New-Object System.Windows.Automation.PropertyCondition($ui::NameProperty, $name))))) {
        if ((Get-Date) -gt $until) { throw "Setup never showed '$name'" }
        Start-Sleep 1
    }
}
WaitFor 'Not now' 90
Shot 'setup-8-phone' $wizard
Press $wizard 'Show the code'
Start-Sleep 35 # The code, and the first look at the installed apps.
Shot 'setup-8-phone-code' $wizard
Press $wizard 'Not now'
WaitFor 'See it work' 60 # Only there once the service has said what works.
Shot 'setup-9-done' $wizard
Press $wizard 'See it work'
Shot 'setup-example' 'FocusCollie'
[Win]::Close((Window 'FocusCollie'))
Start-Sleep 1
Press $wizard 'Finish'
Start-Sleep 8 # The Parent panel opens by itself after Setup, and asks for the PIN.
ClosePopUps

# ---- Made-up apps, each with a plain coloured icon of its own
function FakeApp([string] $path, [string] $name, [string] $colour) {
    New-Item -ItemType Directory -Force (Split-Path $path) | Out-Null
    $bmp = New-Object System.Drawing.Bitmap 48, 48
    $g = [System.Drawing.Graphics]::FromImage($bmp); $g.SmoothingMode = 'AntiAlias'; $g.TextRenderingHint = 'AntiAlias'
    $g.FillRectangle((New-Object System.Drawing.SolidBrush ([System.Drawing.ColorTranslator]::FromHtml($colour))), 2, 2, 44, 44)
    $format = New-Object System.Drawing.StringFormat; $format.Alignment = 'Center'; $format.LineAlignment = 'Center'
    $g.DrawString($name.Substring(0, 1), ([System.Drawing.Font]::new('Segoe UI', [single]20, [System.Drawing.FontStyle]::Bold)), [System.Drawing.Brushes]::White, [System.Drawing.RectangleF]::new(0, 0, 48, 48), $format)
    $ms = New-Object System.IO.MemoryStream; $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $png = $ms.ToArray()
    $ico = Join-Path $env:TEMP 'app.ico'
    [IO.File]::WriteAllBytes($ico, [byte[]](0, 0, 1, 0, 1, 0, 48, 48, 0, 0, 1, 0, 32, 0) + [BitConverter]::GetBytes([int]$png.Length) + [BitConverter]::GetBytes(22) + $png)
    $code = Join-Path $env:TEMP 'app.cs'
    @"
using System.Reflection; using System.Windows.Forms;
[assembly: AssemblyTitle("$name")] [assembly: AssemblyProduct("$name")]
static class P { static void Main() { Application.Run(new Form { Text = "$name", Width = 700, Height = 460, StartPosition = FormStartPosition.CenterScreen }); } }
"@ | Set-Content $code
    & "$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe "/win32icon:$ico" /r:System.Windows.Forms.dll "/out:$path" $code
    if ($LASTEXITCODE) { throw "Could not make $name" }
}
$apps = [ordered]@{
    'Minecraft' = @('C:\Games\Minecraft\Minecraft.exe', '#5B8C3A'); 'Roblox' = @('C:\Games\Roblox\RobloxPlayerBeta.exe', '#44546A')
    'Steam' = @('C:\Games\Steam\steam.exe', '#1B2838'); 'Steam Client WebHelper' = @('C:\Games\Steam\steamwebhelper.exe', '#1B2838'); 'Racing Game' = @('C:\Games\Racing\racing.exe', '#9F1239')
    'Word' = @('C:\Apps\Word\WINWORD.EXE', '#2B579A'); 'Spotify' = @('C:\Apps\Spotify\Spotify.exe', '#1E8E4E'); 'Paint' = @('C:\Apps\Paint\Paint.exe', '#C2571A')
}
if (-not (Send @{ command = 'status' }).status.learning) { throw 'Setup did not start learning' }
Send @{ command = 'setDefaultGroup'; group = 'Always' } | Out-Null   # This machine's own programs must keep running.
Send @{ command = 'setAutoSort'; enabled = $false } | Out-Null
foreach ($name in $apps.Keys) { FakeApp $apps[$name][0] $name $apps[$name][1]; Start-Process $apps[$name][0] }
Start-Sleep 6
Get-Process Minecraft, RobloxPlayerBeta, steam, steamwebhelper, racing, WINWORD, Spotify, Paint -ErrorAction SilentlyContinue | Where-Object Path -match '^C:\\(Games|Apps)\\' | Stop-Process -Force

$days = 1..5
Send @{ command = 'setAppGroup'; exePath = $apps['Word'][0]; group = 'Always' } | Out-Null
Send @{ command = 'setAppGroup'; exePath = $apps['Minecraft'][0]; group = 'Scheduled'; groupId = 'games' } | Out-Null
Send @{ command = 'setAppGroup'; exePath = $apps['Roblox'][0]; group = 'Blocked' } | Out-Null
foreach ($name in 'Steam', 'Steam Client WebHelper', 'Racing Game') { Send @{ command = 'setAppGroup'; exePath = $apps[$name][0]; group = 'Blocked' } | Out-Null }
# Only made-up apps are left as new. This machine starts more of its own programs later, so it's done again before the panel opens.
function SortOwnApps {
    foreach ($app in (Send @{ command = 'status' }).status.seenApps) {
        if (-not $app.ruleId -and $app.path -notmatch '^C:\\(Games|Apps)\\') { try { Send @{ command = 'setAppGroup'; exePath = $app.path; group = 'Always' } | Out-Null } catch { Write-Host $_ } }
    }
}
SortOwnApps
[array] $times = @(@{ days = $days; start = '17:00:00'; end = '19:00:00' }, @{ days = @(0, 6); start = '10:00:00'; end = '12:00:00' })
Send @{ command = 'saveGroup'; appGroup = @{ id = 'games'; name = 'Games'; schedule = $times; dailyLimitMinutes = 60 } } | Out-Null
Send @{ command = 'setSiteGroup'; site = 'mathswebsite.example'; group = 'Always' } | Out-Null
Send @{ command = 'setWebsites'; enabled = $true } | Out-Null
Send @{ command = 'setEnabled'; enabled = $true } | Out-Null

# ---- The child's side: a blocked app, then asking for time
# This machine starts Firefox by itself, so allow it, or its pop-up covers the others.
Get-CimInstance Win32_Process -Filter "Name='firefox.exe'" | ForEach-Object { Write-Host "Firefox: $($_.CommandLine)" }
Send @{ command = 'setAppGroup'; exePath = "$env:ProgramFiles\Mozilla Firefox\firefox.exe"; group = 'Always' } | Out-Null
Start-Sleep 3
ClosePopUps
Start-Process $apps['Roblox'][0]
Start-Sleep 7
WholeScreen 'child-desktop'
Shot 'closing-soon' 'FocusCollie'
Press 'FocusCollie' 'Ask a parent'
Start-Sleep 1
Shot 'asked' 'FocusCollie'
Press 'FocusCollie' 'OK'
Get-Process RobloxPlayerBeta -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep 3
Start-Process $apps['Roblox'][0]
Start-Sleep 5
WholeScreen 'blocked-desktop'
ClosePopUps

# ---- Several apps opening together: one pop-up, and one request
foreach ($name in 'Steam', 'Steam Client WebHelper', 'Racing Game') { Start-Process $apps[$name][0]; Start-Sleep 1 }
Start-Sleep 5
Shot 'several-closing' 'FocusCollie'
Press 'FocusCollie' 'Ask a parent'
Start-Sleep 1
Shot 'several-asked' 'FocusCollie'
Press 'FocusCollie' 'OK'
$at = (Send @{ command = 'status' }).status.pendingRequests | Where-Object itemName -in 'Steam', 'Steam Client WebHelper', 'Racing Game' | ForEach-Object at
if (@($at).Count -ne 3 -or @($at | Select-Object -Unique).Count -ne 1) { throw "The three apps were not asked for in one go: $at" }
Get-Process steam, steamwebhelper, racing -ErrorAction SilentlyContinue | Stop-Process -Force

# ---- The Parent panel
Send @{ command = 'setSiteHistory'; enabled = $true } | Out-Null # Answers the question the panel asks once.
Start-Process "$env:ProgramFiles\Google\Chrome\Application\chrome.exe" "--user-data-dir=$env:TEMP\visits", '--no-first-run', '--no-default-browser-check', 'https://www.bbc.co.uk/bitesize'
Start-Sleep 25
Start-Process "$env:ProgramFiles\Google\Chrome\Application\chrome.exe" "--user-data-dir=$env:TEMP\visits", 'https://en.wikipedia.org/wiki/Volcano'
Start-Sleep 15
Get-Process chrome -ErrorAction SilentlyContinue | Stop-Process -Force
Get-Process FocusGuard.Tray | Stop-Process -Force
Start-Process 'C:\Program Files\FocusGuard\FocusGuard.Tray.exe'
Start-Sleep 6
ClosePopUps
Set-Content "$env:ProgramData\FocusGuard\tray\open-parent.flag" 'x'
Start-Sleep 7
Shot 'pin' 'FocusCollie'
$r = [Win]::Rect((Window 'FocusCollie'))
[Win]::Click($r[0] + 120, $r[1] + 150)
Keys $pin; Keys '{ENTER}'
Window $panel | Out-Null
Start-Sleep 4
Shot 'now' $panel
# The panel can still be resized by its edges, now it has no outline: left 10, right 11, top 12, bottom 15.
$e = [Win]::Rect((Window $panel)); $midX = $e[0] + [int]($e[2] / 2); $midY = $e[1] + [int]($e[3] / 2)
$edges = @(@('left', $e[0], $midY, 10), @('right', ($e[0] + $e[2] - 1), $midY, 11), @('top', $midX, $e[1], 12), @('bottom', $midX, ($e[1] + $e[3] - 1), 15))
foreach ($edge in $edges) {
    $got = [Win]::HitTest($edge[1], $edge[2])
    if ($got -ne $edge[3]) { throw "The Parent panel's $($edge[0]) edge answers $got, not $($edge[3]), so it can't be resized there" }
}
Write-Host 'Parent panel edges resize'
SortOwnApps
Press $panel 'Apps'
Start-Sleep 20 # It looks at every program the first time.
Press $panel 'Unsorted'
foreach ($tab in 'Suggestions', 'No suggestion') { Press $panel $tab; Shot "unsorted-$($tab.ToLower() -replace ' ', '-')" $panel }
foreach ($page in 'Apps', 'Websites', 'Group times', 'Account hours', 'Requests', 'Activity', 'Settings', 'About') {
    Press $panel $page
    Start-Sleep 2
    Shot $page.ToLower().Replace(' ', '-') $panel
    if ($page -eq 'Activity') { Press $panel 'Websites visited'; Start-Sleep 2; Shot 'activity-websites' $panel; Press $panel 'What happened' }
    if ($page -in 'Apps', 'Websites') {
        foreach ($filter in 'Allowed', 'Unsorted') { Press $panel $filter; Shot "$($page.ToLower())-$($filter.ToLower())" $panel }
    }
}
# The lists' own check: its button waits, then the line under the lists says what it found.
Press $panel 'Check lists now'
Shot 'about-lists-checking' $panel
Start-Sleep 15
Shot 'about-lists-checked' $panel
# The rest of the About page.
$r = [Win]::Rect((Window $panel))
[Win]::Wheel($r[0] + 550, $r[1] + 450, -1200)
Start-Sleep 1
Shot 'about-bottom' $panel

# ---- The pages and windows behind the menu's pages. One that can't be opened doesn't stop the rest.
$missed = @()
function Extra([string] $name, [scriptblock] $open, [string] $title = $panel) {
    try { & $open; Start-Sleep 1; Shot $name $title }
    catch { Write-Host "MISSED ${name}: $_"; $script:missed += $name }
    ClosePopUps
}
# A list has no names for its parts. From the middle of the "All" filter above it, this far to the first row's coloured
# label, which opens its menu, and to its tick box.
$rowMenu = 430; $rowTick = -2; $firstRow = 90

Press $panel 'Now'
Extra 'now-unlock-one-thing' { Press $panel 'Unlock one thing' }
Keys '{ESC}'
Press $panel 'Apps'
foreach ($filter in 'All', 'Blocked') { Extra "apps-$($filter.ToLower())" { Press $panel $filter } }
Extra 'apps-app-menu' { Press $panel 'All' $rowMenu $firstRow }
Keys '{ESC}'
Extra 'apps-selected' { Press $panel 'All' $rowTick $firstRow }
Press $panel 'All' $rowTick $firstRow
Extra 'apps-rules' { Press $panel 'Change' }
Extra 'apps-rules-bottom' { [Win]::Wheel($r[0] + 550, $r[1] + 450, -1200) }

Press $panel 'Websites'
Extra 'websites-rules' { Press $panel 'Change' }
Press $panel 'Websites'
Press $panel 'All'
Extra 'websites-site-menu' { Press $panel 'All' $rowMenu $firstRow }
Keys '{ESC}'
Extra 'websites-selected' { Press $panel 'All' $rowTick $firstRow }
Press $panel 'All' $rowTick $firstRow
Extra 'websites-add-menu' { Press $panel "Add$([char]0x2026)" -150; Keys 'example.com'; Press $panel "Add$([char]0x2026)" }
Keys '{ESC}'

# What is in a ready-made group. "See what's in it" follows the small line of the group's row, so it starts further left after
# a shorter line.
function OpenSiteGroup([string] $name, [int] $right) {
    Press $panel 'Websites'
    Press $panel 'Search websites'
    Keys '^a'; Keys $name
    Press $panel 'All' $right 101
    Start-Sleep 1
}
Extra 'websites-group-row' { Press $panel 'Search websites'; Keys 'AI helpers' }
Extra 'site-group-short' { OpenSiteGroup 'AI helpers' 260 }
Extra 'site-group-short-menu' { Press $panel 'Search this group'; Keys 'chatgpt'; Press $panel 'Search this group' 310 52 }
Keys '{ESC}'
Extra 'site-group-short-own' {
    Send @{ command = 'setSiteGroup'; site = 'claude.ai'; group = 'Always' } | Out-Null
    OpenSiteGroup 'AI helpers' 260
}
Extra 'site-group-long' { OpenSiteGroup 'Dating' 205 }
Extra 'site-group-long-found' { Press $panel 'Type a website, e.g. example.com'; Keys 'tinder.com'; Press $panel 'Check' }
Extra 'site-group-long-not' { Press $panel 'Type a website, e.g. example.com'; Keys '^a'; Keys 'chess.com'; Press $panel 'Check' }
Extra 'site-group-long-own' { OpenSiteGroup 'Social media' 200; Press $panel 'Type a website, e.g. example.com'; Keys 'facebook.com'; Press $panel 'Check' }
Press $panel 'Websites'
Press $panel 'Search websites'; Keys '^a'; Keys '{DEL}'

Press $panel 'Group times'
Extra 'schedule-custom-limit' { Press $panel 'School days' 525 } 'FocusCollie'
Extra 'schedule-unsaved' { Press $panel 'After school' }
Press $panel 'Homework'
Extra 'homework' { Press $panel 'Times' }
Extra 'homework-what-works' { Press $panel 'What works' }
Extra 'homework-add-more' { Press $panel 'Add more' }
Extra 'homework-list-off' { Press $panel 'Homework list' }
Extra 'homework-list' {
    Send @{ command = 'setHomeworkList'; enabled = $true } | Out-Null
    Send @{ command = 'addHomeworkSource'; homeworkSource = @{ id = 'sparxmaths'; day = 3 } } | Out-Null
    Send @{ command = 'addHomeworkSource'; homeworkSource = @{ id = 'googleclassroom' } } | Out-Null
    Send @{ command = 'addHomeworkSource'; homeworkSource = @{ id = 'go4schools' } } | Out-Null
    Start-Sleep 5
}
function AddBen {
    Press $panel 'Add another child'
    Keys 'Ben'
    Press 'FocusCollie' 'Name of the child already on the list' 0 28 # The box is below its label.
    Keys 'Sam'
}
Extra 'homework-list-add-child' { AddBen } 'FocusCollie'
# What the parent sees straight afterwards.
Extra 'homework-list-children' {
    if ([Win]::Find('FocusCollie') -eq [IntPtr]::Zero) { AddBen }
    Press 'FocusCollie' 'Add'
    Start-Sleep 5
    $list = (Send @{ command = 'status' }).status.homeworkToDo
    $ben = $list.children | Where-Object name -eq 'Ben'
    $websites = @($list.sources | Where-Object child -eq $ben.id)
    if (@($list.children).Count -ne 2 -or $websites.Count -ne 3) { throw "Ben has $($websites.Count) websites, and there are $(@($list.children).Count) children" }
}
# Their page opens on them, and the panel locks, as they may sit down to sign in.
$yourDay = "FocusCollie $([char]0x2013) Your day"
Extra 'homework-list-open-page' {
    Press $panel "Open Ben$([char]0x2019)s page"
    Window $yourDay | Out-Null
    if ([Win]::Find($panel) -ne [IntPtr]::Zero) { throw 'The panel stayed open' }
} $yourDay
if ([Win]::Find($yourDay) -ne [IntPtr]::Zero) { [Win]::Close([Win]::Find($yourDay)) }
if ([Win]::Find($panel) -eq [IntPtr]::Zero) {
    Set-Content "$env:ProgramData\FocusGuard\tray\open-parent.flag" 'x'
    Window 'FocusCollie' | Out-Null
    Start-Sleep 1
    Keys "$pin{ENTER}"
    Window $panel | Out-Null
}
# Working, as it is once they have signed in.
Extra 'homework-list-working' {
    foreach ($s in (Send @{ command = 'status' }).status.homeworkToDo.sources | Where-Object { $_.provider.id -eq 'go4schools' }) {
        Send @{ command = 'homeworkFound'; homeworkFound = @{ source = 'go4schools'; stamp = $s.stamp; tasks = @() } } | Out-Null
    }
    Start-Sleep 5
}
Extra 'homework-list-six-children' {
    foreach ($name in 'Alexandra-Charlotte', 'Bartholomew James', 'Christopher-Robin', 'Wilhelmina Margaret') { Send @{ command = 'setHomeworkChild'; childName = $name } | Out-Null }
    Start-Sleep 5
}
Send @{ command = 'setHomeworkList'; enabled = $false; confirmed = $true } | Out-Null
Extra 'holidays-empty' { Press $panel 'Holidays' }
# The date is one piece of text, so the arrow keys and the calendar must still change it: the last day moves on by one.
Extra 'holidays-next-day' { Press $panel 'Last day' 0 24; Keys '{UP}' }
Extra 'holidays-calendar' { Press $panel 'Last day' 0 24; Keys '{F4}' }
Keys '{ESC}'
# A day picked by clicking is the day shown, and the day saved.
Extra 'holidays-picked' {
    $first = PickNextMonth $panel 'First day'
    $last = PickNextMonth $panel 'Last day'
    Press $panel 'Add'
    Start-Sleep 2
    $saved = (Send @{ command = 'status' }).status.specialDays
    if (@($saved).Count -ne 1 -or $saved.from -ne $first.ToString('yyyy-MM-dd') -or $saved.to -ne $last.ToString('yyyy-MM-dd')) { throw "Saved: $($saved | ConvertTo-Json -Compress)" }
}
foreach ($d in (Send @{ command = 'status' }).status.specialDays) { Send @{ command = 'removeSpecialDay'; specialDay = $d } | Out-Null }
$today = (Get-Date).ToString('yyyy-MM-dd')
Extra 'holidays' {
    Send @{ command = 'addSpecialDay'; specialDay = @{ name = 'Christmas holidays'; from = $today; to = (Get-Date).AddDays(12).ToString('yyyy-MM-dd') } } | Out-Null
    Send @{ command = 'addSpecialDay'; specialDay = @{ name = 'Birthday'; from = (Get-Date).AddDays(40).ToString('yyyy-MM-dd'); to = (Get-Date).AddDays(40).ToString('yyyy-MM-dd') } } | Out-Null
    Start-Sleep 5
}
# The smallest the panel goes: the dates line must still fit.
$wide = [Win]::Rect((Window $panel))[2]
Extra 'holidays-smallest' { [Win]::SetWidth((Window $panel), 760); Start-Sleep 2 }
[Win]::SetWidth((Window $panel), $wide); Start-Sleep 2
# A website's own daily limit, typed in and added.
Extra 'website-limits' {
    Press $panel 'Website limits'
    Press $panel 'Website' 0 28
    Keys 'youtube.com'
    Press $panel 'Add limit'
    Start-Sleep 2
    $saved = @((Send @{ command = 'status' }).status.siteLimits)
    if ($saved.Count -ne 1 -or $saved.name -ne 'YouTube' -or $saved.dailyLimitMinutes -ne 60) { throw "Saved: $($saved | ConvertTo-Json -Compress)" }
}
Extra 'website-limits-change' { Press $panel 'Change YouTube' }
Extra 'website-limits-removed' {
    Press $panel 'Cancel'
    Press $panel 'Remove YouTube'
    Start-Sleep 2
    if (@((Send @{ command = 'status' }).status.siteLimits).Count -ne 0) { throw 'The limit is still there' }
}
# Rewards, turned on with the choices the page starts with.
Extra 'rewards' {
    Press $panel 'Rewards'
    Press $panel 'Rewards on or off'
    Start-Sleep 3
    Shot 'rewards' $panel
    $saved = (Send @{ command = 'status' }).status.rewards
    if (-not $saved.on -or $saved.sites -ne 'go4schools.com' -or -not $saved.groupId) { throw "Saved: $($saved | ConvertTo-Json -Compress)" }
}
Send @{ command = 'setRewards'; rewards = @{ on = $false } } | Out-Null
Press $panel 'Now'
Extra 'now-holiday' { Start-Sleep 4 }
Extra 'phones' { Press $panel 'Phones' }
Press $panel 'Activity'
Extra 'activity-report' { Press $panel "Send a report$([char]0x2026)"; Window 'FocusCollie' 120 | Out-Null } 'FocusCollie'

Press $panel 'Settings'
Extra 'settings-change-pin' { Press $panel "Change PIN$([char]0x2026)" } 'FocusCollie'
Extra 'settings-email' { Press $panel "Add email$([char]0x2026)" } 'FocusCollie'
Extra 'settings-authenticator' { Press $panel "Set up$([char]0x2026)"; Start-Sleep 2 } 'FocusCollie'
Extra 'settings-memorable-word' { Press $panel "Set$([char]0x2026)" } 'FocusCollie'
Extra 'settings-bottom' { [Win]::Wheel($r[0] + 550, $r[1] + 450, -1200) }
Extra 'settings-websites-sent' { Press $panel 'See the names of the websites that were sent' } 'FocusCollie'
Extra 'settings-see-the-names' { Press $panel "See what$([char]0x2019)s sent" }

# Forgot PIN, from the box that asks for it. No email is set, so nothing is sent.
Press $panel 'Close parent panel'
Start-Sleep 2
Set-Content "$env:ProgramData\FocusGuard\tray\open-parent.flag" 'x'
Start-Sleep 7
Extra 'forgot-pin' { Press 'FocusCollie' 'Forgot PIN?'; Start-Sleep 3 } 'FocusCollie'

# The child's day, opened the way a child does: a click on the shield icon.
$day = "FocusCollie $([char]0x2013) Your day"
function ShieldIcon {
    $ui::RootElement.FindAll('Children', [System.Windows.Automation.Condition]::TrueCondition) |
        Where-Object { $_.Current.ClassName -in 'Shell_TrayWnd', 'NotifyIconOverflowWindow', 'TopLevelWindowForOverflowXamlIsland' } |
        ForEach-Object { $_.FindAll('Descendants', [System.Windows.Automation.Condition]::TrueCondition) } |
        Where-Object { $_.Current.Name -like '*FocusCollie*' -and $_.Current.BoundingRectangle.Width -gt 0 } | Select-Object -First 1
}
function TrayNames {
    $ui::RootElement.FindAll('Children', [System.Windows.Automation.Condition]::TrueCondition) |
        Where-Object { $_.Current.ClassName -in 'Shell_TrayWnd', 'NotifyIconOverflowWindow', 'TopLevelWindowForOverflowXamlIsland' } |
        ForEach-Object { $_.FindAll('Descendants', [System.Windows.Automation.Condition]::TrueCondition) } |
        Where-Object { $_.Current.Name } | ForEach-Object { "$($_.Current.ClassName) '$($_.Current.Name)' offscreen=$($_.Current.IsOffscreen)" }
}
function ClickMiddle($found) { $b = $found.Current.BoundingRectangle; [Win]::Click([int]($b.X + $b.Width / 2), [int]($b.Y + $b.Height / 2)); Start-Sleep 2 }
function OpenDay {
    $icon = ShieldIcon
    if (-not $icon) {
        $more = $ui::RootElement.FindAll('Descendants', (New-Object System.Windows.Automation.PropertyCondition($ui::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button))) |
            Where-Object { $_.Current.Name -match 'hidden icons|Notification Chevron' } | Select-Object -First 1
        if ($more) { ClickMiddle $more; $icon = ShieldIcon }
    }
    if (-not $icon) { WholeScreen 'missing-shield-icon'; Write-Host ('Near the clock: ' + ((TrayNames) -join ' | ')); throw 'The shield icon is not by the clock' }
    ClickMiddle $icon
}
Extra 'day-holiday' { OpenDay } $day
Extra 'day-ask' { Press $day 'Ask for more time' } $day
Keys '{ESC}'
Extra 'day-parent-sign-in' { Press $day 'Parent sign-in' } 'FocusCollie'
Extra 'day' {
    foreach ($d in (Send @{ command = 'status' }).status.specialDays) { Send @{ command = 'removeSpecialDay'; specialDay = $d } | Out-Null }
    Start-Sleep 5
} $day
Extra 'day-homework' { Send @{ command = 'startOverride'; kind = 'HomeworkMode'; minutes = 60 } | Out-Null; Start-Sleep 5 } $day
Send @{ command = 'clearOverrides' } | Out-Null
# The homework list, with made-up homework as if it had been read. Nothing is looked at on a real website here.
Extra 'day-homework-list-sign-in' {
    Send @{ command = 'setHomeworkList'; enabled = $true } | Out-Null
    Send @{ command = 'addHomeworkSource'; homeworkSource = @{ id = 'sparxmaths'; day = 3 } } | Out-Null
    Send @{ command = 'addHomeworkSource'; homeworkSource = @{ id = 'googleclassroom' } } | Out-Null
    $script:source = (Send @{ command = 'addHomeworkSource'; homeworkSource = @{ id = 'go4schools' } }).status.homeworkToDo.sources | Where-Object { $_.provider.id -eq 'go4schools' }
    Start-Sleep 5
} $day
# Only that the window opens, on the school website's own sign-in page. Nothing is typed.
Extra 'homework-sign-in' {
    Press $day 'Sign in to GO 4 Schools'
    Start-Sleep 15
    # The service must know this web page as FocusGuard's own, or it would close it.
    $service = [Reflection.Assembly]::LoadFrom((Resolve-Path out/FocusGuard/FocusGuard.Service.dll))
    [Reflection.Assembly]::LoadFrom((Resolve-Path out/FocusGuard/FocusGuard.Core.dll)) | Out-Null
    $find = [Reflection.BindingFlags]'Static, Public, NonPublic'
    function Service([string] $type, [string] $method, [object[]] $with) { , $service.GetType("FocusGuard.Service.$type").GetMethod($method, $find).Invoke($null, $with) }
    $isWebView = [Func[string, bool]] { param($path) $path -like '*\msedgewebview2.exe' }
    $parts = @(Get-CimInstance Win32_Process -Filter "Name = 'msedgewebview2.exe'" | Where-Object { $_.CommandLine -match 'FocusGuard' })
    if (-not $parts) { throw 'no web page is open' }
    foreach ($part in $parts) {
        $first = Service 'ProgramFiles' 'FirstPart' @([int] $part.ProcessId, $isWebView)
        $words = [string[]] (Service 'NativeMethods' 'CommandLineParts' @([int] $first))
        $own = [FocusGuard.Core.ChildHomework]::IsOwnBrowser($words, [string[]] @($source.stamp))
        Write-Host "Web page: $($part.ProcessId), first part $first with $($words.Count) words, own: $own"
        if (-not $own) { throw "FocusGuard doesn't know its own web page: $($words -join ' | ')" }
    }
} 'Sign in to GO 4 Schools'
[Win]::Close([Win]::Find('Sign in to GO 4 Schools'))
Start-Sleep 2
Extra 'day-homework-list' {
    function On([int] $days) { (Get-Date).AddDays($days).ToString('yyyy-MM-dd') }
    Send @{ command = 'homeworkFound'; homeworkFound = @{ source = 'go4schools'; stamp = $source.stamp; tasks = @(
        @{ key = '1'; subject = 'Science'; title = 'Revise for the forces test'; due = (On 1) }, @{ key = '3'; subject = 'Geography'; title = 'Label the map of rivers'; due = (On -2) }, @{ key = '2'; subject = 'History'; title = 'Finish the poster about castles'; due = (On 9) }) } } | Out-Null
    Send @{ command = 'addHomework'; homeworkTask = @{ subject = 'French'; title = 'Learn the words on page 12'; due = (On 3) } } | Out-Null
    Start-Sleep 5
} $day
# Lessons, on whichever days this runs: today and tomorrow.
function Lessons([int] $days, [object[]] $list) {
    @{ date = (Get-Date).AddDays($days).ToString('yyyy-MM-dd'); closed = $false; lessons = @($list | ForEach-Object { @{ from = "$($_[0]):00"; to = "$($_[1]):00"; subject = $_[2]; room = $_[3] } }) }
}
function Found([object[]] $days, [object[]] $more = @()) {
    Send @{ command = 'homeworkFound'; homeworkFound = @{ source = 'go4schools'; stamp = $source.stamp; lessons = $days; tasks = @(
        @{ key = '1'; subject = 'Science'; title = 'Revise for the forces test'; due = (Get-Date).AddDays(1).ToString('yyyy-MM-dd') }) + $more } } | Out-Null
    Start-Sleep 5
}
$monday = @(@('08:50', '09:50', 'Maths', 'M4'), @('09:50', '10:50', 'Science', 'S2'), @('11:10', '12:10', 'English', 'E7'), @('12:10', '13:10', 'History', 'H1'), @('22:00', '23:00', 'Physical Education', 'Sports hall'))
$tuesday = @(@('08:50', '09:50', 'French', 'L3'), @('09:50', '10:50', 'Maths', 'M4'), @('11:10', '12:10', 'Art and Design', 'A1'), @('12:10', '13:10', 'Geography', 'H3'), @('14:00', '15:00', 'Computing', 'IT2'))
Extra 'day-lessons-holiday' { Found @(@{ date = (Get-Date).ToString('yyyy-MM-dd'); closed = $true; lessons = @() }, (Lessons 11 $tuesday)) } $day
Extra 'day-lessons' { Found @((Lessons 0 $monday), (Lessons 1 $tuesday), (Lessons 2 $monday), (Lessons 8 $tuesday[0..2])) } $day
Extra 'day-lessons-later' { Press $day 'Later school day' } $day
Extra 'day-lessons-last' { Press $day 'Later school day' } $day
Extra 'day-homework-children' {
    $ben = (Send @{ command = 'setHomeworkChild'; childName = 'Ben'; firstChildName = 'Sam' }).status.homeworkToDo.children[1]
    Send @{ command = 'addHomeworkSource'; homeworkSource = @{ id = 'go4schools'; child = $ben.id } } | Out-Null
    Start-Sleep 5
} $day
# The wide page needs a wider screen than the test machine starts with.
function Resolution([int] $width, [int] $height) {
    $answer = [Win]::Resolution($width, $height)
    if ($answer -ne 0) { throw "The screen can't be $width x $height ($answer)" }
    Start-Sleep 3
}
function DayIs([int] $width, [int] $most) {
    $r = [Win]::Rect((Window $day))
    Write-Host "Your day is $($r[2]) x $($r[3]) at $($r[0]), $($r[1])"
    if ($r[2] -ne $width -or $r[3] -gt $most) { throw "Your day is $($r[2]) x $($r[3]), not $width wide and at most $most tall" }
}
$usual = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
Extra 'day-wide-closed' {
    Resolution 1920 1080
    Found @(@{ date = (Get-Date).ToString('yyyy-MM-dd'); closed = $true; lessons = @() }, (Lessons 10 $monday), (Lessons 11 $tuesday), (Lessons 12 $monday))
    DayIs 1080 1040
} $day
Extra 'day-wide-closed-later' { Press $day 'Later school day' } $day
Extra 'day-wide' {
    Send @{ command = 'startOverride'; kind = 'HomeworkMode'; minutes = 60 } | Out-Null
    # Late, with the longest words there are for when it was due.
    Found @((Lessons 0 $monday), (Lessons 1 $tuesday), (Lessons 2 $monday)) @(@{ key = '3'; subject = 'Geography'; title = 'Label the map of rivers and mountains'; due = (Get-Date).AddDays(-2).ToString('yyyy-MM-dd') })
    DayIs 1080 1040
} $day
Extra 'day-wide-ask' { Press $day 'Ask for more time' } $day
Keys '{ESC}'
# A small laptop: everything still fits, and what is too long scrolls in its own card.
Extra 'day-wide-laptop' {
    Resolution 1366 768
    Send @{ command = 'clearOverrides' } | Out-Null
    Start-Sleep 5
    DayIs 1080 728
} $day
Extra 'day-narrow-again' {
    Resolution $usual.Width $usual.Height
    Found @((Lessons 0 $monday), (Lessons 1 $tuesday))
    DayIs 780 $usual.Height
} $day
# Screens where Windows makes everything bigger. The tray keeps the size it started with, as after signing in, so it is
# started again each time, and Windows is told to give it the size of that moment.
$tray = 'C:\Program Files\FocusGuard\FocusGuard.Tray.exe'
$layers = 'HKCU:\Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers'
function Scaled([int] $width, [int] $height, [int] $steps) {
    Resolution $width $height
    [Win]::Scaling($steps)
    Start-Sleep 4
    Get-Process FocusGuard.Tray -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Process $tray
    Start-Sleep 8
    OpenDay
    Start-Sleep 4
    $percent = [Win]::Percent((Window $day))
    if ($percent -ne 100 + 25 * $steps) { throw "The page is drawn at $percent%, not at $(100 + 25 * $steps)%" }
}
# At the page's edge, where no card scrolls by itself.
function ScrollDay([int] $by) { $r = [Win]::Rect((Window $day)); [Win]::Wheel($r[0] + 8, $r[1] + 200, $by); Start-Sleep 1 }
[Win]::RealPixels()
New-Item -Force $layers | Out-Null
Set-ItemProperty $layers $tray '~ PERPROCESSSYSTEMDPIFORCEON'
Extra 'day-125-laptop' { Scaled 1366 768 1; DayIs 1350 768 } $day
Extra 'day-125-laptop-bottom' { ScrollDay -2400 } $day
Extra 'day-150' { Scaled 1920 1080 2; DayIs 1620 1080 } $day
Extra 'day-150-bottom' { ScrollDay -2400 } $day
Extra 'pin-150' { Set-Content "$env:ProgramData\FocusGuard\tray\open-parent.flag" 'x'; Start-Sleep 5 } 'FocusCollie'
Extra 'now-150' {
    if ([Win]::Find('FocusCollie') -eq [IntPtr]::Zero) { Set-Content "$env:ProgramData\FocusGuard\tray\open-parent.flag" 'x'; Start-Sleep 5 }
    Window 'FocusCollie' | Out-Null
    Keys "$pin{ENTER}"
    Window $panel | Out-Null
    Start-Sleep 4
} $panel
Remove-ItemProperty $layers $tray
Extra 'day-100-again' { Scaled $usual.Width $usual.Height 0; DayIs 780 $usual.Height } $day
# As many children as there can be, with long names: they must all fit.
Extra 'day-homework-six-children' {
    foreach ($name in 'Alexandra-Charlotte', 'Bartholomew James', 'Christopher-Robin', 'Wilhelmina Margaret') {
        Send @{ command = 'setHomeworkChild'; childName = $name } | Out-Null
    }
    Start-Sleep 5
} $day
Extra 'day-homework-list-add' { Press $day 'Add your own' } 'FocusCollie'
# The due date: unticked saves no date, and ticked saves the day shown.
function SavedDue([string] $subject) {
    $row = (Send @{ command = 'status' }).status.homeworkToDo.rows | Where-Object subject -eq $subject
    if (-not $row) { throw "'$subject' wasn't saved" }
    if (-not $row.title) { throw "The Tab key didn't go from Subject to What to do" }
    return $row.due
}
function TickDue { $b = (DateBox 'FocusCollie' 'Due').Current.BoundingRectangle; [Win]::Click([int]($b.X + 11), [int]($b.Y + $b.Height / 2)); Start-Sleep 1 }
Extra 'day-homework-due-unticked' { Press $day 'Add your own'; Keys 'No date'; Keys '{TAB}'; Keys 'Unticked'; TickDue } 'FocusCollie'
Extra 'day-homework-due-none' {
    Press $day 'Add your own'; Keys 'No date'; Keys '{TAB}'; Keys 'Unticked'; TickDue
    Press 'FocusCollie' 'Add'
    Start-Sleep 2
    $due = SavedDue 'No date'
    if ($due) { throw "Unticked, but saved as: $due" }
} $day
Extra 'day-homework-due-picked' {
    Press $day 'Add your own'; Keys 'Picked'; Keys '{TAB}'; Keys 'Ticked again'; TickDue; TickDue
    $before = DateIn (DateBox 'FocusCollie' 'Due')
    Keys '{UP}'
    $after = DateIn (DateBox 'FocusCollie' 'Due')
    if ($after -ne $before.AddDays(1)) { throw "Up changed $before to $after" }
    $picked = PickNextMonth 'FocusCollie' 'Due'
    Shot 'day-homework-due-ticked' 'FocusCollie'
    Press 'FocusCollie' 'Add'
    Start-Sleep 2
    $due = SavedDue 'Picked'
    $shown = $picked.ToString('d MMMM', [Globalization.CultureInfo]::GetCultureInfo('en-GB'))
    if ($due -ne "Due $shown") { throw "The box showed $shown, but it was saved as: $due" }
} $day
# The child's day goes away for a parent signing in: behind the PIN box, back if they cancel, and closed once they are in.
function DayShows([bool] $want, [string] $when) {
    $until = (Get-Date).AddSeconds(8)
    while (([Win]::Find($day) -ne [IntPtr]::Zero) -ne $want) {
        if ((Get-Date) -gt $until) { throw "Your day $(if ($want) { 'is gone' } else { 'still shows' }) $when" }
        Start-Sleep -Milliseconds 300
    }
}
Extra 'day-parent-pin-only' { Press $day 'Parent sign-in'; Window 'FocusCollie' | Out-Null; DayShows $false 'behind the PIN box'; WholeScreen 'day-parent-pin-screen' } 'FocusCollie'
Extra 'day-parent-cancelled' {
    if ([Win]::Find('FocusCollie') -ne [IntPtr]::Zero) { Keys '{ESC}' }
    DayShows $true 'after cancelling'
} $day
# Asked for from outside the day, as the shield's menu does, with a wrong PIN first.
Extra 'day-parent-signed-in' {
    Set-Content "$env:ProgramData\FocusGuard\tray\open-parent.flag" 'x'
    Window 'FocusCollie' | Out-Null
    Start-Sleep 1
    Keys '9999{ENTER}'
    Start-Sleep 3
    Window 'FocusCollie' | Out-Null
    DayShows $false 'after a wrong PIN'
    Keys "$pin{ENTER}"
    Window $panel | Out-Null
    DayShows $false 'after signing in'
    WholeScreen 'day-parent-signed-in-screen'
} $panel
foreach ($left in $panel, $day) { if ([Win]::Find($left) -ne [IntPtr]::Zero) { [Win]::Close([Win]::Find($left)) } }
# ---- Setup removes FocusGuard, with a sign-in to a homework website still there
$signIns = Join-Path $env:LOCALAPPDATA 'FocusGuard\Homework'
if (-not (Test-Path "$signIns\*\EBWebView")) { throw 'There is no sign-in for Setup to delete' }
Start-Process $Setup
Window $wizard 60 | Out-Null
Start-Sleep 2
Press $wizard 'Remove FocusCollie'
Press $wizard 'Keep my settings and apps list, in case I install it again'
Shot 'setup-remove' $wizard
Press $wizard 'Next'
Keys $pin
Press $wizard 'Remove'
WaitFor 'FocusCollie is removed' 120
Shot 'setup-removed' $wizard
$left = @($signIns, "$env:ProgramData\FocusGuard", "$env:ProgramFiles\FocusGuard") | Where-Object { Test-Path $_ }
if ($left) { throw "Setup left behind: $($left -join ', ')" }
Write-Host 'Setup removed FocusGuard, and the sign-in.'
if ($missed) { throw "Pictures missing: $($missed -join ', ')" }
Write-Host 'All pictures taken.'
