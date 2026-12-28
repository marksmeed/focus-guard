<#
.SYNOPSIS
  Checks that FocusGuard stays light with a lot open: about 150 more programs, many of them Microsoft-signed, with 24
  WebView2 parts among them, and blocking on. Fails if the service uses more of the processor than -Limit.
  It starts a lot of programs and turns blocking on, so only for a throwaway test machine.
.PARAMETER Build
  Folder with the published service and tray, plus install.ps1.
.PARAMETER Limit
  The most the service may use, as a percentage of one processor core.
.PARAMETER Blocking
  On; Off, with this account limited and no rules changed; or NobodyLimited, where this account isn't a limited one.
.PARAMETER Defender
  Turn Defender's live scanning on first: antivirus looks at every file FocusGuard opens.
.PARAMETER Trace
  Folder for a 20-second recording of what the service was doing. Leave it out to skip that.
#>
param([Parameter(Mandatory)] [string] $Build, [double] $Limit = 15, [int] $Seconds = 30, [string] $Trace,
    [ValidateSet('On', 'Off', 'NobodyLimited')] [string] $Blocking = 'On', [switch] $Defender)

$ErrorActionPreference = 'Stop'
$failures = @()
$Build = (Resolve-Path $Build).Path
function Check([string] $name, [bool] $ok, [string] $detail = '') {
    if ($ok) { Write-Host "PASS  $name $detail" } else { Write-Host "FAIL  $name $detail"; $script:failures += $name }
}
function Send([hashtable] $request) {
    $request.pin = '4821'
    $pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', 'FocusGuard', [System.IO.Pipes.PipeDirection]::InOut)
    $pipe.Connect(10000)
    try {
        $writer = New-Object System.IO.StreamWriter($pipe); $writer.AutoFlush = $true
        $reader = New-Object System.IO.StreamReader($pipe)
        $writer.WriteLine(($request | ConvertTo-Json -Compress -Depth 10))
        $line = $reader.ReadLineAsync()
        if (-not $line.Wait(180000)) { throw "No reply from FocusGuard to $($request.command) within 3 minutes" }
        return $line.Result | ConvertFrom-Json
    } finally { $pipe.Dispose() }
}

if ($Defender) {
    # The test machine leaves whole drives out of scanning. Only its own folders stay left out, or it stops answering.
    $apart = @(Get-ChildItem C:\ -Directory -Force | Where-Object Name -notin 'Program Files', 'Program Files (x86)', 'Windows' | ForEach-Object FullName) + 'D:\'
    $before = @((Get-MpPreference).ExclusionPath)
    Write-Host "NOTE  left out of scanning at first: $($before -join ', ')"
    Add-MpPreference -ExclusionPath $apart
    $before | Where-Object { $_ -and $apart -notcontains $_ } | ForEach-Object { Remove-MpPreference -ExclusionPath $_ }
    Set-MpPreference -DisableRealtimeMonitoring $false
    Start-Sleep 5
    Write-Host "NOTE  Defender's live scanning: $((Get-MpComputerStatus).RealTimeProtectionEnabled)"
}

# ---- Programs that just wait
# Node.js is one large signed file that runs under any name, so copies of it stand in for signed apps. PowerShell is signed
# by Microsoft and starts under any name too, so one copy stands in for WebView2. Copies of ping, which has no signature of
# its own, stand in for the rest.
$root = Join-Path $env:ProgramFiles 'FgMany'
New-Item -ItemType Directory -Force $root | Out-Null
$node = (Get-Command node.exe).Source
$waits = 'setInterval(()=>{},1e9)'
function New-Signed([string] $folder, [string] $name) {
    New-Item -ItemType Directory -Force "$root\$folder" | Out-Null
    Copy-Item $node "$root\$folder\$name.exe"
    return "$root\$folder\$name.exe"
}
function Start-Signed([string] $exe, [string] $script = $waits) { Start-Process $exe -ArgumentList '-e', "`"$script`"" -WindowStyle Hidden }

if ($Blocking -eq 'NobodyLimited') {
    # A child's account that isn't signed in. Without one FocusGuard would limit everybody.
    $child = New-Item -Force 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\S-1-5-21-1-2-3-1099'
    $child | New-ItemProperty -Name ProfileImagePath -Value 'C:\Users\someoneelse' | Out-Null
}
& (Join-Path $Build 'install.ps1') -Pin 4821 -EnforceUser $(if ($Blocking -eq 'NobodyLimited') { 'someoneelse' } else { $env:USERNAME })
Start-Sleep 8
if ($Blocking -ne 'Off') {
Send @{ command = 'setDefaultGroup'; group = 'Always' } | Out-Null # This machine's own programs must keep running.
Send @{ command = 'setAutoSort'; enabled = $false } | Out-Null
$reply = Send @{ command = 'setEnabled'; enabled = $true }
if (-not $reply.ok) { throw "Could not turn blocking on: $($reply.error)" }
}

$services = 'FocusGuard', 'FocusGuardGuard'
function Get-Used { foreach ($s in $services) { (Get-Process -Id (Get-CimInstance Win32_Service -Filter "Name='$s'").ProcessId).TotalProcessorTime.TotalSeconds } }
function Measure-Used([int] $seconds) {
    $clock = [Diagnostics.Stopwatch]::StartNew(); $before = @(Get-Used)
    Start-Sleep $seconds
    $after = @(Get-Used); $took = $clock.Elapsed.TotalSeconds
    return 0, 1 | ForEach-Object { [Math]::Round(100 * ($after[$_] - $before[$_]) / $took, 1) }
}
Start-Sleep 10
$quiet = Measure-Used 10
Write-Host "NOTE  before the extra programs: $($quiet[0])% of a core ($(@(Get-Process).Count) programs)"

# 4 apps with a WebView2 each, which starts 5 parts: 24 WebView2 programs from one file, as on a real PC.
$view = "$root\EdgeWebView\msedgewebview2.exe"
Copy-Item (Split-Path (Get-Command pwsh).Source) (Split-Path $view) -Recurse
Rename-Item "$(Split-Path $view)\pwsh.exe" 'msedgewebview2.exe'
$first = "1..5 | ForEach-Object { Start-Process '$view' -ArgumentList '-NoProfile -Command Start-Sleep 9999' -WindowStyle Hidden }; Start-Sleep 9999"
$first = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($first))
$path = $view -replace '\\', '/'
1..4 | ForEach-Object { Start-Signed (New-Signed "Host$_" "host$_") "require('child_process').spawn('$path',['-NoProfile','-EncodedCommand','$first'],{stdio:'ignore',windowsHide:true});$waits" }
# A browser-like app: 30 of the same program.
$many = New-Signed 'Tabs' 'tabs'
1..30 | ForEach-Object { Start-Signed $many }
# 40 different signed programs, and 52 different ones that aren't.
1..40 | ForEach-Object { Start-Signed (New-Signed "Signed$_" "signed$_") }
1..52 | ForEach-Object {
    New-Item -ItemType Directory -Force "$root\Plain$_" | Out-Null
    Copy-Item "$env:WINDIR\System32\ping.exe" "$root\Plain$_\plain$_.exe"
    Start-Process "$root\Plain$_\plain$_.exe" -ArgumentList '-n 9999 -w 1000 127.0.0.1' -WindowStyle Hidden
}
Start-Sleep 30 # Each new file is read once in full, to check who signed it.
function Get-Ours { @(Get-Process | Where-Object { $_.Path -like "$root\*" }) }
$open = Get-Ours
$views = @($open | Where-Object Name -eq 'msedgewebview2').Count
Check 'about 150 more programs are open' ($open.Count -ge 145 -and $views -eq 24) "$($open.Count) open, $views of them WebView2, $(@(Get-Process).Count) in all"

if ($Trace) {
    New-Item -ItemType Directory -Force $Trace | Out-Null
    $id = (Get-CimInstance Win32_Service -Filter "Name='FocusGuard'").ProcessId
    dotnet-trace collect -p $id --duration 00:00:00:20 --format speedscope -o "$Trace\service.nettrace" | Out-Host
}

function Get-Asked { (Get-CimInstance Win32_Process -Filter "ProcessId=$((Get-CimInstance Win32_Service -Filter "Name='FocusGuard'").ProcessId)").OtherOperationCount }
$asked = Get-Asked
$used = Measure-Used $Seconds
Write-Host "NOTE  about $([int](((Get-Asked) - $asked) / $Seconds)) small questions to Windows about files a second"
Check "the service uses little of the processor" ($used[0] -lt $Limit) "$($used[0])% of a core over $Seconds s, the limit is $Limit%"
Check "its guard uses little of the processor" ($used[1] -lt $Limit) "$($used[1])% of a core"
# It mustn't be light because it looked at nothing: a blocked app is still closed, and what was open still is.
Check 'the programs are still open' ((Get-Ours).Count -eq $open.Count) "$((Get-Ours).Count) of $($open.Count)"
if ($Blocking -eq 'On') {
    $blocked = "$root\Blocked\blocked.exe"
    New-Item -ItemType Directory -Force (Split-Path $blocked) | Out-Null
    Copy-Item "$env:WINDIR\System32\ping.exe" $blocked
    Send @{ command = 'setAppGroup'; exePath = $blocked; group = 'Blocked' } | Out-Null
    $app = Start-Process $blocked -ArgumentList '-n 9999 127.0.0.1' -WindowStyle Hidden -PassThru
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while (-not $app.HasExited -and $clock.Elapsed.TotalSeconds -lt 90) { Start-Sleep -Milliseconds 200 }
    Check 'a blocked app is still closed' $app.HasExited "after $([int]$clock.Elapsed.TotalSeconds) s, with its countdown"
}

Get-Ours | Stop-Process -Force -ErrorAction SilentlyContinue
if ($failures.Count) { Write-Host "$($failures.Count) check(s) failed: $($failures -join ', ')"; exit 1 }
Write-Host 'FocusGuard stays light with a lot open.'
exit 0
