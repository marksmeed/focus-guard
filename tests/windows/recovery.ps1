# Checks the startup check on a throwaway Windows machine (the CI runner): FocusGuard comes back with its settings when it
# is turned off or removed without the PIN, and stays away when it is removed with the PIN, by this or an older uninstaller.
$ErrorActionPreference = 'Stop'
$failures = @()
function Check([string] $name, [bool] $ok, [string] $detail = '') {
    if ($ok) { Write-Host "PASS  $name" } else { Write-Host "FAIL  $name $detail"; $script:failures += $name }
}

function Send-FocusGuard([hashtable] $request) {
    $pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', 'FocusGuard', [System.IO.Pipes.PipeDirection]::InOut)
    try {
        $pipe.Connect(5000)
        $writer = New-Object System.IO.StreamWriter($pipe); $writer.AutoFlush = $true
        $reader = New-Object System.IO.StreamReader($pipe)
        $writer.WriteLine(($request | ConvertTo-Json -Compress))
        return $reader.ReadLine() | ConvertFrom-Json
    } catch { return [pscustomobject]@{ ok = $false; error = "$_" } } finally { $pipe.Dispose() }
}

# Runs a script as SYSTEM, through a one-off task, and returns what it wrote.
function Invoke-AsSystem([string] $script) {
    $file = Join-Path $env:SystemDrive 'fgassystem.ps1'; $said = Join-Path $env:SystemDrive 'fgassystem.txt'
    Remove-Item $said -ErrorAction SilentlyContinue
    "& { $script } *>&1 | Out-File '$said.part' -Encoding utf8; Move-Item '$said.part' '$said' -Force" | Set-Content $file
    $action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument "-NoProfile -ExecutionPolicy Bypass -File `"$file`""
    Register-ScheduledTask -TaskName 'FocusGuardAsSystem' -Action $action -User 'SYSTEM' -RunLevel Highest -Force | Out-Null
    Start-ScheduledTask -TaskName 'FocusGuardAsSystem'
    for ($i = 0; $i -lt 120 -and -not (Test-Path $said); $i++) { Start-Sleep -Seconds 1 }
    Get-Content $said -ErrorAction SilentlyContinue
    Unregister-ScheduledTask -TaskName 'FocusGuardAsSystem' -Confirm:$false
    Remove-Item $file, $said -ErrorAction SilentlyContinue
}

function Wait-Until([int] $seconds, [scriptblock] $done) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while (-not (& $done)) { if ((Get-Date) -gt $deadline) { return $false }; Start-Sleep -Seconds 3 }
    return $true
}

$taskName = 'FocusGuard Startup Check'
$program = Join-Path $env:ProgramFiles 'FocusGuard'
$recovery = Join-Path $env:ProgramFiles 'FocusGuard Recovery'
$data = Join-Path $env:ProgramData 'FocusGuard'
$out = Resolve-Path 'out/FocusGuard'
function Test-Task([string] $name) { [bool](Get-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue) }
function Test-Running { @(Get-Service FocusGuard, FocusGuardGuard -ErrorAction SilentlyContinue | Where-Object Status -eq 'Running').Count -eq 2 }
function Install { Push-Location $out; .\install.ps1 -Pin 4821 -Harden; Pop-Location }
function Wait-Ready { Wait-Until 180 { (Test-Path "$recovery\recovery.json") -and (Test-Task $taskName) } }
function Show-Log { Invoke-AsSystem "Get-Content '$data\startup-check.log' -Tail 12 -ErrorAction SilentlyContinue" | ForEach-Object { Write-Host "LOG   $_" } }
function Get-Alerts([string] $like) { @((Send-FocusGuard @{ command = 'activity'; pin = '4821' }).activity | Where-Object { $_.detail -like $like }) }
# Stops both services at once, with everything that would start them again out of the way.
$stopAll = "schtasks.exe /Delete /TN 'FocusGuard Health Check' /F; foreach (`$n in 'FocusGuardGuard', 'FocusGuard') { sc.exe stop `$n | Out-Null }; Start-Sleep 1; Get-Process FocusGuard.Service, FocusGuard.Tray -ErrorAction SilentlyContinue | Stop-Process -Force; foreach (`$n in 'FocusGuardGuard', 'FocusGuard') { sc.exe config `$n start= disabled }; Start-Sleep 3;"
$allow = 'D:(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;SY)(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;BA)'
$unlock = "foreach (`$n in 'FocusGuardGuard', 'FocusGuard') { sc.exe sdset `$n '$allow' };"

Install
Check 'the second copy and its task are made' (Wait-Ready)
Check 'the second copy is locked' ((Get-Acl $recovery).Owner -match 'SYSTEM') (Get-Acl $recovery).Owner
Remove-Item "$recovery\FocusGuard.Recovery.exe" -Force -ErrorAction SilentlyContinue
Check 'an administrator cannot delete from it' (Test-Path "$recovery\FocusGuard.Recovery.exe")
Write-Host "NOTE  the second copy is $([int]((Get-ChildItem $recovery -Recurse -File | Measure-Object Length -Sum).Sum / 1MB)) MB"

# While FocusGuard runs, the check does nothing and ends at once.
Start-ScheduledTask -TaskName $taskName
Start-Sleep -Seconds 8
Check 'nothing to do while it runs' ((Get-ScheduledTask $taskName).State -ne 'Running' -and (Get-ScheduledTaskInfo $taskName).LastTaskResult -eq 0) "$((Get-ScheduledTaskInfo $taskName).LastTaskResult)"
Check 'and nothing is reported' ((Get-Alerts '*startup check*').Count -eq 0 -and (Get-Alerts '*second copy*').Count -eq 0)

# The task and part of the second copy are put back while FocusGuard runs.
Unregister-ScheduledTask -TaskName $taskName -Confirm:$false
Invoke-AsSystem "Remove-Item '$recovery\FocusGuard.Core.dll' -Force" | Out-Null
Check 'a file missing from the second copy is put back' (Wait-Until 100 { Test-Path "$recovery\FocusGuard.Core.dll" })

# Another build of the same version is installed over it with the PIN: its files are the right ones now, so nobody is told
# they were changed, and they aren't replaced by the first build's. A real change is still put back and reported.
function Get-Different([string] $from, [string] $to) {
    @(Get-ChildItem $from -Recurse -File | Where-Object { $there = Join-Path $to $_.FullName.Substring("$from".Length + 1); -not (Test-Path $there) -or (Get-FileHash $there).Hash -ne (Get-FileHash $_.FullName).Hash })
}
$second = Resolve-Path 'out/SameVersion'
$new = @(Get-Different $second $program | ForEach-Object Name)
Check 'same version: the second build differs' ($new -contains 'FocusGuard.Service.dll' -and $new -contains 'FocusGuard.Core.dll') "$new"
Wait-Until 60 { @(Get-Alerts '*second copy*').Count -gt 0 } | Out-Null # from the file deleted above
$before = @(Get-Alerts '*second copy*').Count
Push-Location $second; .\install.ps1 -Pin 4821; Pop-Location
Check 'same version: the second copy follows it' (Wait-Until 180 { -not (Get-Different $second $recovery) }) "$((Get-Different $second $recovery).Name -join ', ')"
Start-Sleep -Seconds 130 # The files are checked every minute.
Check 'same version: its files are kept' (-not (Get-Different $second $program)) "$((Get-Different $second $program).Name -join ', ')"
$told = @(Get-Alerts "*program files (*") + @(Get-Alerts "Files were added*")
Check 'same version: nothing is reported' ($told.Count -eq 0 -and @(Get-Alerts '*second copy*').Count -eq $before) (($told | ForEach-Object detail) -join ' / ')
$victim = "$program\FocusGuard.Tray.runtimeconfig.json"
Check 'same version: the file to delete is there' (Test-Path $victim)
$gone = Invoke-AsSystem "Remove-Item '$victim' -Force; -not (Test-Path '$victim')"
Check 'same version: a deleted file is still put back' ("$gone" -match 'True' -and (Wait-Until 100 { Test-Path $victim })) "deleted: $gone"
Check 'same version: and reported' (Wait-Until 30 { (Get-Alerts '*program files (FocusGuard.Tray.runtimeconfig.json*').Count -eq 1 })
# Back to the first build, which the checks below compare with.
Push-Location $out; .\install.ps1 -Pin 4821; Pop-Location
Check 'same version: back to the first build' (Wait-Until 180 { (Test-Running) -and -not (Get-Different $out $recovery) })

# Settings that change every .NET program are removed; one that only quietens a developer's tools is left.
$pcEnvironment = 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Environment'
Set-ItemProperty $pcEnvironment 'DOTNET_TieredPGO' '1'; Set-ItemProperty $pcEnvironment 'DOTNET_NOLOGO' '1'
Check 'a setting for every .NET program is removed' (Wait-Until 45 { -not (Get-ItemProperty $pcEnvironment).DOTNET_TieredPGO })
Check 'a harmless one is left' ((Get-ItemProperty $pcEnvironment).DOTNET_NOLOGO -eq '1')

# 1. Turned off: services disabled, a program file deleted, and Windows told to start something else instead.
$ifeo = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\FocusGuard.Service.exe'
Check 'a removed task is put back' (Wait-Until 330 { Test-Task $taskName })
Invoke-AsSystem "$unlock $stopAll Remove-Item '$program\FocusGuard.Core.dll' -Force; New-Item '$ifeo' -Force | Out-Null; Set-ItemProperty '$ifeo' Debugger 'C:\nothing.exe'; Set-Content '$program\extra.txt' 'x'; New-Item -ItemType Directory C:\fgoutside -Force | Out-Null; Set-Content C:\fgoutside\keep.txt x; New-Item -ItemType Junction '$program\link' -Target C:\fgoutside | Out-Null" | ForEach-Object { Write-Host "NOTE  $_" }
$off = @(Get-Service FocusGuard, FocusGuardGuard | Where-Object { $_.StartType -eq 'Disabled' -and $_.Status -eq 'Stopped' }).Count -eq 2 -and -not (Test-Path "$program\FocusGuard.Core.dll")
Start-ScheduledTask -TaskName $taskName
Check 'turned off: it comes back' ($off -and (Wait-Until 150 { Test-Running })) "was off: $off"
Show-Log
Check 'turned off: starts with Windows again' (@(Get-Service FocusGuard, FocusGuardGuard | Where-Object StartType -eq 'Automatic').Count -eq 2)
Check 'turned off: the file is back' (Test-Path "$program\FocusGuard.Core.dll")
Check 'turned off: a file that is not ours is moved out' (-not (Test-Path "$program\extra.txt"))
Check 'turned off: a file outside the folder is left' (Test-Path C:\fgoutside\keep.txt)
Check 'turned off: the PIN still works' (Wait-Until 60 { (Send-FocusGuard @{ command = 'makeReport'; pin = '4821' }).ok })
Check 'turned off: the parent is told once' ((Get-Alerts '*startup check put*').Count -eq 1) (Get-Alerts '*startup check*' | ForEach-Object detail)
Check 'turned off: the services are locked again' (Wait-Until 60 { (sc.exe sdshow FocusGuard) -join '' -match '\(A;;CCLCSWLOCRRC;;;BA\)' }) ((sc.exe sdshow FocusGuard) -join '')

# A file that is held the whole time doesn't keep the rest from coming back, or FocusGuard from starting.
$held = "$program\FocusGuard.Tray.runtimeconfig.json"
Invoke-AsSystem "$unlock $stopAll Add-Content '$held' ' '; Remove-Item '$program\FocusGuard.Core.dll' -Force" | ForEach-Object { Write-Host "NOTE  $_" }
$off = -not (Test-Running) -and -not (Test-Path "$program\FocusGuard.Core.dll")
$hold = [System.IO.File]::Open($held, 'Open', 'Read', 'Read')
try {
    Start-ScheduledTask -TaskName $taskName
    Check 'held file: FocusGuard still starts' ($off -and (Wait-Until 180 { Test-Running })) "was off: $off"
    Check 'held file: the other file is back' (Test-Path "$program\FocusGuard.Core.dll")
} finally { $hold.Dispose() }
Show-Log
Check 'held file: put back once it is free' (Wait-Until 150 { (Get-FileHash $held).Hash -eq (Get-FileHash "$out\FocusGuard.Tray.runtimeconfig.json").Hash })

# 2. Removed: services, program folder, settings folder and the other task all gone.
Invoke-AsSystem "$unlock $stopAll sc.exe delete FocusGuardGuard; sc.exe delete FocusGuard; Remove-Item '$program', '$data' -Recurse -Force" | ForEach-Object { Write-Host "NOTE  $_" }
$gone = -not (Get-Service FocusGuard, FocusGuardGuard -ErrorAction SilentlyContinue) -and -not (Test-Path $program) -and -not (Test-Path $data)
Start-ScheduledTask -TaskName $taskName
Check 'removed: it comes back' ($gone -and (Wait-Until 180 { Test-Running })) "was gone: $gone"
Show-Log
$source = Get-ChildItem $out -Recurse -File
$different = $source | Where-Object { $there = Join-Path $program $_.FullName.Substring("$out".Length + 1); -not (Test-Path $there) -or (Get-FileHash $there).Hash -ne (Get-FileHash $_.FullName).Hash }
Check 'removed: every program file is back' (-not $different) "$(@($different).Count) of $(@($source).Count) differ"
Check 'removed: the PIN still works' (Wait-Until 60 { (Send-FocusGuard @{ command = 'makeReport'; pin = '4821' }).ok })
Check 'removed: a new PIN can not be chosen' (-not (Send-FocusGuard @{ command = 'setPin'; newPin = '9999' }).ok)
Check 'removed: the parent is told' ((Get-Alerts '*removed from this PC without the parent PIN*').Count -eq 1)
Check 'removed: the health check is back' (Wait-Until 60 { Test-Task 'FocusGuard Health Check' })
Check 'removed: the tray icon starts at sign-in' ((Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run').FocusGuard -like '*FocusGuard.Tray.exe*')

# 3. Paused with the PIN: it is left alone.
$reply = Send-FocusGuard @{ command = 'maintenance'; pin = '4821'; minutes = 30 }
Check 'paused' ([bool]$reply.ok) "$($reply.error)"
Start-Sleep -Seconds 5
Stop-Service FocusGuardGuard -Force; Stop-Service FocusGuard -Force
Start-ScheduledTask -TaskName $taskName
Start-Sleep -Seconds 25
Check 'paused with the PIN: it is not started' ((Get-Service FocusGuard).Status -eq 'Stopped' -and (Get-ScheduledTask $taskName).State -ne 'Running')
Start-Service FocusGuard; Start-Service FocusGuardGuard
$ready = Wait-Until 60 { (Send-FocusGuard @{ command = 'endMaintenance'; pin = '4821' }).ok }
Check 'the pause ends' $ready
Check 'the second copy is still there' (Wait-Ready)

# A pause that was never ended doesn't keep FocusGuard off once it is over.
$reply = Send-FocusGuard @{ command = 'maintenance'; pin = '4821'; minutes = 1 }
Start-Sleep -Seconds 5
Stop-Service FocusGuardGuard -Force; Stop-Service FocusGuard -Force
foreach ($name in 'FocusGuardGuard', 'FocusGuard') { sc.exe config $name start= disabled | Out-Null }
Start-Sleep -Seconds 65
Start-ScheduledTask -TaskName $taskName
Check 'after the pause: it comes back' ($reply.ok -and (Wait-Until 90 { Test-Running }))
Check 'after the pause: the second copy is still there' (Wait-Ready)

# 4. Removed with the PIN by the live version's uninstaller, which may not know about the startup check.
# The hosting sometimes answers a test PC with a robot-check page instead of the feed. Try again for a minute, and say what came back.
function Get-LiveFeed {
    for ($try = 1; $try -le 6; $try++) {
        try {
            $text = (Invoke-WebRequest 'https://focusguard.uk/updates/latest.json' -Headers @{ 'Cache-Control' = 'no-cache' }).Content
            $feed = $text | ConvertFrom-Json -ErrorAction Stop
            if ($feed.url) { return $feed }
        } catch { $text = $_.Exception.Message }
        Write-Host "NOTE  try $try`: the update feed answered: $(([string]$text).Substring(0, [Math]::Min(200, ([string]$text).Length)))"
        Start-Sleep -Seconds 10
    }
    throw 'The update feed could not be read.'
}
$feed = Get-LiveFeed
Write-Host "Live version: $($feed.version)"
$old = 'C:\fgold'
New-Item -ItemType Directory -Force $old | Out-Null
Invoke-WebRequest $feed.url -OutFile "$old\old.zip"
Expand-Archive "$old\old.zip" "$old\files" -Force
Push-Location "$old\files"; .\uninstall.ps1 -Pin 4821 -KeepSettings; Pop-Location
if (Test-Task $taskName) { Start-ScheduledTask -TaskName $taskName }
Check 'older uninstaller: the startup check removes itself' (Wait-Until 60 { -not (Test-Task $taskName) })
Start-Sleep -Seconds 5
$left = @(if (Test-Path $recovery) { Get-ChildItem $recovery -Recurse -File })
Write-Host "NOTE  left until the next restart: $($left.Name -join ', ')"
$pending = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager' -Name PendingFileRenameOperations -ErrorAction SilentlyContinue).PendingFileRenameOperations -join "`n"
Check 'older uninstaller: what is left goes at the next restart' (-not ($left | Where-Object { -not $pending.Contains($_.FullName) }))
Check 'older uninstaller: FocusGuard stays removed' (-not (Get-Service FocusGuard, FocusGuardGuard -ErrorAction SilentlyContinue) -and -not (Test-Path $program))

# 5. Installed again with the settings kept, then removed with this version's uninstaller, keeping the settings and then not.
foreach ($keep in $true, $false) {
    $how = if ($keep) { 'keeping settings' } else { 'with settings' }
    Install
    Check "installed again ($how): running" (Test-Running)
    $status = (Send-FocusGuard @{ command = 'status' }).status
    Check "installed again ($how): not left paused" ($status -and -not $status.maintenanceUntil) "$($status.maintenanceUntil)"
    Check "installed again ($how): the second copy is made" (Wait-Ready)
    Check "installed again: nothing to report ($how)" ((Get-Alerts '*second copy*').Count -eq 0 -and (Get-Alerts '*startup check was*').Count -le 1)
    Push-Location $out; .\uninstall.ps1 -Pin 4821 -KeepSettings:$keep; Pop-Location
    Check "uninstalled ($how): task gone" (-not (Test-Task $taskName))
    Check "uninstalled ($how): second copy gone" (-not (Test-Path $recovery)) "$(if (Test-Path $recovery) { (Get-ChildItem $recovery -Recurse -File).Name -join ', ' })"
    Check "uninstalled ($how): services and program gone" (-not (Get-Service FocusGuard, FocusGuardGuard -ErrorAction SilentlyContinue) -and -not (Test-Path $program))
}
Check 'uninstalled: settings gone' (-not (Test-Path $data) -and -not (Test-Path 'HKLM:\SOFTWARE\FocusGuard') -and -not (Test-Path 'HKLM:\SOFTWARE\FocusGuardRecovery'))

if ($failures.Count -gt 0) { Write-Host "$($failures.Count) check(s) failed: $($failures -join ', ')"; exit 1 }
Write-Host 'All startup checks passed.'
