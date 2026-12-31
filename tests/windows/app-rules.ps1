<#
.SYNOPSIS
  Checks "Stop blocked apps from opening": once FocusGuard has closed a blocked app, Windows itself refuses to start it
  until it is allowed again, and nothing of that is left when it is turned off, paused or uninstalled.
  It changes this machine's app rules, so only for a throwaway test machine.
.PARAMETER Build
  Folder with the published service and tray, plus install.ps1 and uninstall.ps1.
#>
param([Parameter(Mandatory)] [string] $Build)

$ErrorActionPreference = 'Stop'
$failures = @()
$Build = (Resolve-Path $Build).Path
function Check([string] $name, [bool] $ok, [string] $detail = '') {
    if ($ok) { Write-Host "PASS  $name $detail" } else { Write-Host "FAIL  $name $detail"; $script:failures += $name }
}
function Send([hashtable] $request, [switch] $NoPin) {
    if (-not $NoPin) { $request.pin = '4821' }
    $pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', 'FocusGuard', [System.IO.Pipes.PipeDirection]::InOut)
    $pipe.Connect(10000)
    try {
        $writer = New-Object System.IO.StreamWriter($pipe); $writer.AutoFlush = $true
        $reader = New-Object System.IO.StreamReader($pipe)
        $writer.WriteLine(($request | ConvertTo-Json -Compress -Depth 10))
        $line = $reader.ReadLineAsync()
        if (-not $line.Wait(60000)) { throw "No reply from FocusGuard to $($request.command) within a minute" }
        return $line.Result | ConvertFrom-Json
    } finally { $pipe.Dispose() }
}
# 0 when the program started, otherwise Windows' own error number. 1260 is "blocked by policy".
function Try-Start([string] $path, [switch] $Keep) {
    $info = New-Object Diagnostics.ProcessStartInfo $path, '-n 9999 127.0.0.1'
    $info.UseShellExecute = $false; $info.CreateNoWindow = $true
    try { $p = [Diagnostics.Process]::Start($info); if ($Keep) { $script:kept = $p } else { try { $p.Kill() } catch { }; $p.Dispose() }; return 0 }
    catch { $e = $_.Exception; while ($e.InnerException) { $e = $e.InnerException }; return $e.NativeErrorCode }
}
# Tries until the answer is the wanted one. Says how long it took, or '' when it never came.
function Wait-Start([string] $path, [int] $want, [int] $seconds) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while ($clock.Elapsed.TotalSeconds -lt $seconds) {
        if ((Try-Start $path) -eq $want) { return "after $([math]::Round($clock.Elapsed.TotalSeconds, 1)) s" }
        Start-Sleep -Milliseconds 200
    }
    ''
}
function Wait-Closed($process, [int] $seconds) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while (-not $process.HasExited -and $clock.Elapsed.TotalSeconds -lt $seconds) { Start-Sleep -Milliseconds 200 }
    $process.HasExited
}
function Note { "$((Send @{ command = 'appRulesNote' }).appRulesNote)" }

$root = Join-Path $env:ProgramFiles 'FgRules'
New-Item -ItemType Directory -Force "$root\Blocked", "$root\Free" | Out-Null
$blocked = "$root\Blocked\blocked.exe"; $free = "$root\Free\free.exe"
Copy-Item "$env:WINDIR\System32\ping.exe" $blocked
Copy-Item "$env:WINDIR\System32\ping.exe" $free
$later = "$root\Blocked\later.exe" # Blocked too, but not started until the service has come back.
Copy-Item "$env:WINDIR\System32\ping.exe" $later

& (Join-Path $Build 'install.ps1') -Pin 4821 -EnforceUser $env:USERNAME
Start-Sleep 8
Send @{ command = 'setDefaultGroup'; group = 'Always' } | Out-Null # This machine's own programs must keep running.
Send @{ command = 'setAutoSort'; enabled = $false } | Out-Null
Send @{ command = 'setAppGroup'; exePath = $blocked; group = 'Blocked' } | Out-Null
Send @{ command = 'setAppGroup'; exePath = $later; group = 'Blocked' } | Out-Null
$reply = Send @{ command = 'setEnabled'; enabled = $true }
if (-not $reply.ok) { throw "Could not turn blocking on: $($reply.error)" }

# ---- Off: closing only, as it always was
$on = $false; foreach ($try in 1..15) { $on = (Send @{ command = 'status' }).status.stopAppsOpening; if ($on) { break }; Start-Sleep 1 }
Check 'a new install has the setting turned on for it' $on
$said = (Send @{ command = 'activity' }).activity | Where-Object { $_.detail -like 'Turned on by FocusCollie*' }
Check 'a new install: Activity says FocusGuard turned it on, and where to turn it off' ("$(@($said)[0].detail)" -like '*Rules for apps*') "$(@($said)[0].detail)"
$reply = Send @{ command = 'setAppRules'; enabled = $false }
Start-Sleep 3
Check "a parent's off is kept" (-not (Send @{ command = 'status' }).status.stopAppsOpening)
$app = Start-Process $blocked -ArgumentList '-n 9999 127.0.0.1' -WindowStyle Hidden -PassThru
Check 'off: a blocked app is closed' (Wait-Closed $app 90)
Start-Sleep 3
Check 'off: Windows still starts it' ((Try-Start $blocked) -eq 0)
Check 'off: nothing is said about app rules' ((Note) -eq '') (Note)

# ---- On
$reply = Send @{ command = 'setAppRules'; enabled = $true }
Check 'the setting turns on' ($reply.ok -and $reply.status.stopAppsOpening) "$($reply.error)"
$app = Start-Process $blocked -ArgumentList '-n 9999 127.0.0.1' -WindowStyle Hidden -PassThru
Check 'on: a blocked app is closed' (Wait-Closed $app 90)
$took = Wait-Start $blocked 1260 20
Check 'on: Windows then refuses to start it' ($took -ne '') $took
Check 'an app with no rule starts' ((Try-Start $free) -eq 0)
Check "Windows' own programs start" ((Try-Start "$env:WINDIR\System32\ping.exe") -eq 0)
Check 'the Parent panel names it' ((Note) -like '*blocked*') (Note)
$reply = Send @{ command = 'status' } -NoPin
$plain = $reply.status | ConvertTo-Json -Depth 20 -Compress
Check 'without the PIN nothing says how it is going' ($plain -like '*stopAppsOpening*' -and -not $reply.appRulesNote -and $plain -notlike '*appRulesNote*' -and $plain -notlike "*Windows won't open*") "$("$plain".Length) characters of status"
Start-Sleep 3
$activity = (Send @{ command = 'activity' }).activity | Where-Object { $_.detail -like "*Windows didn't let it open*" }
Check 'Activity says Windows refused it' ($null -ne $activity) "$(@($activity).Count) entries"

# ---- A Store app has no rule and must still open (Windows Server has none)
$store = 'Microsoft.WindowsCalculator', 'Microsoft.WindowsNotepad', 'Microsoft.Paint' | ForEach-Object { Get-AppxPackage -Name $_ } | Select-Object -First 1
if ($store) {
    $id = @((Get-AppxPackageManifest $store).Package.Applications.Application)[0].Id
    $before = @(Get-Process | Where-Object { $_.Path -like "$($store.InstallLocation)*" }).Count
    Start-Process "shell:AppsFolder\$($store.PackageFamilyName)!$id"
    $opened = $false
    foreach ($try in 1..40) { if (@(Get-Process | Where-Object { $_.Path -like "$($store.InstallLocation)*" }).Count -gt $before) { $opened = $true; break }; Start-Sleep -Milliseconds 500 }
    Check 'a Store app still opens' $opened $store.Name
    # Blocked, a Store app is closed like any other, but its file stays off Windows' list: Windows judges those another way.
    $storeExe = Get-Process | Where-Object { $_.Path -like "$($store.InstallLocation)*" } | Select-Object -First 1 -ExpandProperty Path
    if ($storeExe) {
        $noteBefore = Note
        Send @{ command = 'setAppGroup'; exePath = $storeExe; group = 'Blocked' } | Out-Null
        $gone = $false
        foreach ($try in 1..180) { if (@(Get-Process | Where-Object { $_.Path -like "$($store.InstallLocation)*" }).Count -le $before) { $gone = $true; break }; Start-Sleep -Milliseconds 500 }
        Check 'a blocked Store app is closed' $gone $storeExe
        Start-Sleep 5
        Check "a blocked Store app is not put on Windows' list" ((Note) -eq $noteBefore) (Note)
        Send @{ command = 'setAppGroup'; exePath = $storeExe; group = 'Always' } | Out-Null
    } else { Write-Host 'NOTE  the Store app had no program file to block, so that step was not run' }
    Get-Process | Where-Object { $_.Path -like "$($store.InstallLocation)*" } | Stop-Process -Force -ErrorAction SilentlyContinue
} else { Write-Host 'NOTE  no Store app on this machine, so that step was not run' }

# ---- Allowed by a parent: Windows lets go at once
Send @{ command = 'startOverride'; kind = 'FreeTime'; minutes = 10 } | Out-Null
$took = Wait-Start $blocked 0 5
Check 'free time: it starts within 5 seconds' ($took -ne '') $took
$null = Try-Start $blocked -Keep
Start-Sleep 5
Check 'free time: it stays open' (-not $kept.HasExited)
Send @{ command = 'clearOverrides' } | Out-Null
Check 'free time over: it is closed again' (Wait-Closed $kept 90)
$took = Wait-Start $blocked 1260 20
Check 'free time over: Windows refuses it again' ($took -ne '') $took

# ---- An update or a removal pauses FocusGuard: nothing of ours stays in Windows meanwhile
Send @{ command = 'maintenance'; minutes = 10 } | Out-Null
$took = Wait-Start $blocked 0 5
Check 'paused: Windows starts it within 5 seconds' ($took -ne '') $took
Send @{ command = 'endMaintenance' } | Out-Null
$took = Wait-Start $blocked 1260 20
Check 'pause over: Windows refuses it again, without it being closed first' ($took -ne '') $took

# ---- The main service gone: its guard takes the list away
Stop-Process -Id (Get-CimInstance Win32_Service -Filter "Name='FocusGuard'").ProcessId -Force -ErrorAction SilentlyContinue
$took = Wait-Start $blocked 1260 10
Check 'service ended: back within seconds, and the app is still refused' ($took -ne '' -and (Get-Service FocusGuard).Status -eq 'Running') "$took, service $((Get-Service FocusGuard).Status)"

# The service that came back still closes a blocked app that Windows hasn't been told about.
$app = Start-Process $later -ArgumentList '-n 9999 127.0.0.1' -WindowStyle Hidden -PassThru
Check 'service back: FocusGuard closes it' (Wait-Closed $app 90)
$took = Wait-Start $later 1260 20
Check 'service back: and Windows then refuses it too' ($took -ne '') $took

# ---- Rules of someone else's on this PC: FocusGuard leaves app rules alone
$theirs = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\SrpV2\Exe\{11111111-2222-3333-4444-555555555555}'
New-Item -Force $theirs | Out-Null
$took = Wait-Start $blocked 0 80
Check "someone else's rules: FocusGuard takes its list away" ($took -ne '') $took
Check "someone else's rules: the Parent panel says why" ((Note) -like '*rules of its own*') (Note)
Check "someone else's rules: theirs are untouched" (Test-Path $theirs)
# One of them refuses a program of FocusGuard's own: it is taken out again and the parent is told (more in own-rules.ps1).
$onUs = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\SrpV2\Exe\{11111111-2222-3333-4444-666666666666}'
New-Item -Force $onUs | Out-Null
Set-ItemProperty $onUs -Name Value -Value '<FilePathRule Id="11111111-2222-3333-4444-666666666666" Name="x" Description="" UserOrGroupSid="S-1-1-0" Action="Deny"><Conditions><FilePathCondition Path="%PROGRAMFILES%\FocusGuard\FocusGuard.Tray.exe" /></Conditions></FilePathRule>'
$told = $null
foreach ($try in 1..45) { $told = (Send @{ command = 'activity' }).activity | Where-Object { $_.itemName -eq 'Windows is set to block FocusCollie' }; if ($told) { break }; Start-Sleep 2 }
Check "a rule that refuses FocusGuard's own program: the parent is told" ($null -ne $told) "$(@($told)[0].detail)"
Check "a rule that refuses FocusGuard's own program: it is taken out again" (-not (Test-Path $onUs))
$app = Start-Process $blocked -ArgumentList '-n 9999 127.0.0.1' -WindowStyle Hidden -PassThru
Check "someone else's rules: a blocked app is still closed" (Wait-Closed $app 90)
Remove-Item 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\SrpV2' -Recurse -Force
$took = Wait-Start $blocked 1260 90
Check "their rules gone: Windows refuses it again" ($took -ne '') $took

# ---- Fifty apps on the list: all refused, and the service stays light
function Service-Share([int] $seconds) {
    $service = Get-Process -Id (Get-CimInstance Win32_Service -Filter "Name='FocusGuard'").ProcessId
    $cpu = $service.TotalProcessorTime; $clock = [Diagnostics.Stopwatch]::StartNew()
    Start-Sleep $seconds
    $service.Refresh()
    [math]::Round(100 * ($service.TotalProcessorTime - $cpu).TotalSeconds / $clock.Elapsed.TotalSeconds, 1)
}
$baseline = Service-Share 45
function New-Many([string] $folder) {
    $paths = 1..50 | ForEach-Object { $dir = "$root\$folder\M$_"; New-Item -ItemType Directory -Force $dir | Out-Null; Copy-Item "$env:WINDIR\System32\ping.exe" "$dir\many.exe"; "$dir\many.exe" }
    foreach ($path in $paths) { Send @{ command = 'setAppGroup'; exePath = $path; group = 'Blocked' } | Out-Null }
    $paths
}
# Started one by one while the first are already being closed. Gives the open ones, the starts that failed at the
# first try with Windows' error number, and the failed starts of an app with no rule in between.
function Start-Many($paths) {
    $open = @(); $odd = @(); $freeFailed = @()
    foreach ($path in $paths) {
        $script:kept = $null
        $code = Try-Start $path -Keep
        if ($code -ne 0) { $odd += "$(Split-Path (Split-Path $path) -Leaf): $code"; Start-Sleep -Milliseconds 300; $code = Try-Start $path -Keep }
        if ($script:kept) { $open += $script:kept }
        $code = Try-Start $free
        if ($code -ne 0) { $freeFailed += $code }
    }
    @{ Open = $open; Odd = $odd; Free = $freeFailed }
}
function Wait-AllClosed($open) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while (@($open | Where-Object { -not $_.HasExited }).Count -gt 0 -and $clock.Elapsed.TotalSeconds -lt 150) { Start-Sleep -Milliseconds 500 }
    @($open | Where-Object { -not $_.HasExited }).Count
}
# First with the setting off, to know what this machine does by itself when fifty blocked apps are started in a row.
Send @{ command = 'setAppRules'; enabled = $false } | Out-Null
$without = Start-Many (New-Many 'Before')
$null = Wait-AllClosed $without.Open
Write-Host "NOTE  fifty with the setting off: $($without.Odd.Count) starts failed at the first try ($($without.Odd -join ', ')), $($without.Free.Count) of an app with no rule"
Send @{ command = 'setAppRules'; enabled = $true } | Out-Null
Start-Sleep 3
$many = New-Many 'Many'
$started = Start-Many $many
$open = $started.Open; $odd = $started.Odd; $freeFailed = $started.Free
# A blocked app can be closed while Windows is still starting it, and Windows then calls the start refused. That says
# nothing about the list, so it is only noted, with what Activity has about that app.
Write-Host "NOTE  fifty with the setting on: $($odd.Count) starts failed at the first try ($($odd -join ', '))"
if ($odd.Count -gt 0) {
    (Send @{ command = 'activity' }).activity | Where-Object { $_.itemName -like 'many*' } | Select-Object -Last 12 | ForEach-Object { Write-Host "NOTE    Activity: $($_.at) $($_.itemName): $($_.detail)" }
}
Check 'fifty: an app with no rule starts every time meanwhile' ($freeFailed.Count -eq 0) "$($freeFailed.Count) of 50 failed: $($freeFailed -join ', ')"
$left = Wait-AllClosed $open
Check 'fifty: all are closed' ($left -eq 0) "$left still open"
Start-Sleep 5
$refused = @($many | Where-Object { (Try-Start $_) -eq 1260 }).Count
Check 'fifty: Windows refuses every one' ($refused -eq 50) "$refused of 50"
$share = Service-Share 60
# Whether that is the fifty refusals just made or the list itself: the minute after, with nothing being started.
Write-Host "NOTE  fifty: $share% over a minute with the list, $(Service-Share 60)% the minute after, $baseline% before the fifty were known, $(@(Get-Process).Count) programs open"
Send @{ command = 'startOverride'; kind = 'FreeTime'; minutes = 10 } | Out-Null
Start-Sleep 2
$started = @($many | Where-Object { (Try-Start $_) -eq 0 }).Count
Check 'fifty: free time lets every one start within seconds' ($started -eq 50) "$started of 50"
Send @{ command = 'clearOverrides' } | Out-Null

# ---- By hand, for a FocusGuard that doesn't answer
$app = Start-Process $blocked -ArgumentList '-n 9999 127.0.0.1' -WindowStyle Hidden -PassThru
$null = Wait-Closed $app 90
$took = Wait-Start $blocked 1260 20
Check 'by hand: refused beforehand' ($took -ne '') $took
& "$env:ProgramFiles\FocusGuard\FocusGuard.Service.exe" clear-app-rules
Check 'by hand: the command reports success' ($LASTEXITCODE -eq 0)
$took = Wait-Start $blocked 0 3
Check 'by hand: Windows starts it straight away' ($took -ne '') $took
Check 'by hand: no task is left behind' (-not (Get-ScheduledTask -TaskName 'FocusGuard Clear App Rules' -ErrorAction SilentlyContinue))
Check 'the Application Identity service still starts by hand only' ((Get-CimInstance Win32_Service -Filter "Name='AppIDSvc'").StartMode -eq 'Manual') (Get-CimInstance Win32_Service -Filter "Name='AppIDSvc'").StartMode

# ---- Turned off: Windows lets go, closing stays
$reply = Send @{ command = 'setAppRules'; enabled = $false }
$took = Wait-Start $blocked 0 5
Check 'turned off: Windows starts it within 5 seconds' ($took -ne '') $took
$app = Start-Process $blocked -ArgumentList '-n 9999 127.0.0.1' -WindowStyle Hidden -PassThru
Check 'turned off: a blocked app is still closed' (Wait-Closed $app 90)
# The fair comparison: the same apps and rules known to FocusGuard, with the setting off.
$off = Service-Share 60
Check 'fifty: the list adds under 3% of one core to the service' ($share - $off -lt 3) "$share% over a minute with the list, $off% with the setting off"

# ---- Uninstalled with the list in force: nothing left
Send @{ command = 'setAppRules'; enabled = $true } | Out-Null
$app = Start-Process $blocked -ArgumentList '-n 9999 127.0.0.1' -WindowStyle Hidden -PassThru
$null = Wait-Closed $app 90
$took = Wait-Start $blocked 1260 20
Check 'before uninstalling: Windows refuses it' ($took -ne '') $took
& (Join-Path $Build 'uninstall.ps1') -Pin 4821
$took = Wait-Start $blocked 0 5
Check 'uninstalled: Windows starts it' ($took -ne '') $took
Start-Sleep 20
Check 'uninstalled: and still does a little later' ((Try-Start $blocked) -eq 0)

if ($failures) { Write-Host "`n$($failures.Count) failed: $($failures -join '; ')"; exit 1 }
Write-Host "`nAll passed"
