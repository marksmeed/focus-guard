<#
.SYNOPSIS
  Checks what FocusGuard does when this PC's own app rules (the ones Local Security Policy edits) refuse FocusGuard's
  programs: it takes those rules out again, leaves every other rule as it is, and tells the parent.
  It changes this machine's policy, so only for a throwaway test machine.
.PARAMETER Build
  Folder with the published service and tray, plus install.ps1 and uninstall.ps1.
.PARAMETER MainDown
  Only the case where the rules are set while the main service can't start. Needs a service built with DEBUG.
#>
param([Parameter(Mandatory)] [string] $Build, [switch] $MainDown)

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
        if (-not $line.Wait(60000)) { throw "No reply from FocusGuard to $($request.command) within a minute" }
        return $line.Result | ConvertFrom-Json
    } finally { $pipe.Dispose() }
}
# 0 when the program started, otherwise Windows' own error number. 1260 is "blocked by policy".
function Try-Start([string] $path) {
    $info = New-Object Diagnostics.ProcessStartInfo $path, '-n 9999 127.0.0.1'
    $info.UseShellExecute = $false; $info.CreateNoWindow = $true
    try { $p = [Diagnostics.Process]::Start($info); try { $p.Kill() } catch { }; $p.Dispose(); return 0 }
    catch { $e = $_.Exception; while ($e.InnerException) { $e = $e.InnerException }; return $e.NativeErrorCode }
}
function Wait-Start([string] $path, [int] $want, [int] $seconds) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while ($clock.Elapsed.TotalSeconds -lt $seconds) {
        if ((Try-Start $path) -eq $want) { return "after $([math]::Round($clock.Elapsed.TotalSeconds, 1)) s" }
        Start-Sleep -Milliseconds 300
    }
    ''
}
# The AppLocker commands are Windows PowerShell's.
function Old([string] $command) { & "$env:WINDIR\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -Command $command }
function Policy { (Old 'Get-AppLockerPolicy -Local -Xml') -join '' }
function Applied([string] $id) { $null -ne (Get-ChildItem 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\SrpV2\Exe' -ErrorAction SilentlyContinue | Where-Object { $_.PSChildName -like "*$id*" }) }
# What is there, for reading a failure.
function Show([string] $at) {
    Write-Host "NOTE  $at, applied: $((Get-ChildItem 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\SrpV2\Exe' -ErrorAction SilentlyContinue).PSChildName -join ' ')"
    Write-Host "NOTE  $at, in the PC's own policy: $(([regex]::Matches((Policy), ' Id="([^"]+)"') | ForEach-Object { $_.Groups[1].Value }) -join ' ')"
    Get-WinEvent -FilterHashtable @{ LogName = 'Application'; Level = 1, 2, 3; StartTime = (Get-Date).AddMinutes(-4) } -ErrorAction SilentlyContinue |
        Where-Object { $_.ProviderName -like '*FocusGuard*' -and $_.Message -match 'polic|app rules' } | Select-Object -First 6 |
        ForEach-Object { Write-Host "NOTE  $at, log $($_.TimeCreated.ToString('HH:mm:ss')): $(($_.Message -replace '\s+', ' ').Substring(0, [math]::Min(700, ($_.Message -replace '\s+', ' ').Length)))" }
}
function Wait-Gone([string[]] $ids, [int] $seconds) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while ($clock.Elapsed.TotalSeconds -lt $seconds) {
        if (-not ($ids | Where-Object { Applied $_ })) { return "after $([math]::Round($clock.Elapsed.TotalSeconds, 1)) s" }
        Start-Sleep -Milliseconds 300
    }
    ''
}

$root = Join-Path $env:ProgramFiles 'FgOwn'
New-Item -ItemType Directory -Force $root | Out-Null
$other = "$root\other.exe"
Copy-Item "$env:WINDIR\System32\ping.exe" $other

$noStart = Join-Path $env:TEMP 'fg-no-start'
if ($MainDown) { [Environment]::SetEnvironmentVariable('FOCUSGUARD_TEST_NO_START', $noStart, 'Machine') }
& (Join-Path $Build 'install.ps1') -Pin 4821 -EnforceUser $env:USERNAME
Start-Sleep 8
Send @{ command = 'setDefaultGroup'; group = 'Always' } | Out-Null # This machine's own programs must keep running.
Send @{ command = 'setAutoSort'; enabled = $false } | Out-Null
$reply = Send @{ command = 'setEnabled'; enabled = $true }
if (-not $reply.ok) { throw "Could not turn blocking on: $($reply.error)" }

$icon = "$env:ProgramFiles\FocusGuard\FocusGuard.Tray.exe"
$service = "$env:ProgramFiles\FocusGuard\FocusGuard.Service.exe"
Check 'before: the icon program starts' ((Try-Start $icon) -eq 0)
$hash = (Old "`$h = (Get-AppLockerFileInformation -Path '$service').Hash; `$h.HashDataString + '|' + `$h.SourceFileLength") -join ''
$data, $length = $hash.Split('|')
Write-Host "NOTE  Windows' fingerprint of the service program: $data, $length bytes"

$byPath = '22222222-0000-0000-0000-000000000001'; $byPrint = '22222222-0000-0000-0000-000000000002'; $others = '22222222-0000-0000-0000-000000000003'; $all = '22222222-0000-0000-0000-000000000004'
$file = Join-Path $env:TEMP 'own-rules.xml'
@"
<AppLockerPolicy Version="1">
  <RuleCollection Type="Exe" EnforcementMode="Enabled">
    <FilePathRule Id="$all" Name="Everything" Description="" UserOrGroupSid="S-1-1-0" Action="Allow"><Conditions><FilePathCondition Path="*" /></Conditions></FilePathRule>
    <FilePathRule Id="$byPath" Name="By place" Description="" UserOrGroupSid="S-1-1-0" Action="Deny"><Conditions><FilePathCondition Path="%PROGRAMFILES%\FocusGuard\FocusGuard.Tray.exe" /></Conditions></FilePathRule>
    <FileHashRule Id="$byPrint" Name="By fingerprint" Description="" UserOrGroupSid="S-1-1-0" Action="Deny"><Conditions><FileHashCondition><FileHash Type="SHA256" Data="$data" SourceFileName="renamed.exe" SourceFileLength="$length" /></FileHashCondition></Conditions></FileHashRule>
    <FilePathRule Id="$others" Name="Something else" Description="" UserOrGroupSid="S-1-1-0" Action="Deny"><Conditions><FilePathCondition Path="$other" /></Conditions></FilePathRule>
  </RuleCollection>
</AppLockerPolicy>
"@ | Set-Content $file -Encoding UTF8
function Set-Rules { $clock = [Diagnostics.Stopwatch]::StartNew(); Old "Set-AppLockerPolicy -XmlPolicy '$file'"; Write-Host "NOTE  the rules took $([math]::Round($clock.Elapsed.TotalSeconds, 1)) s to set" }
Start-Service AppIDSvc -ErrorAction SilentlyContinue
$class = 'HKLM:\SOFTWARE\Classes\CLSID\{F1ED7D4C-F863-4DE6-A1CA-7253EFDEE1F3}'
Write-Host "NOTE  Windows' handler for app rules: $(if (Test-Path $class) { "$((Get-Item $class).GetValue('')) in $((Get-Item "$class\InprocServer32" -ErrorAction SilentlyContinue).GetValue(''))" } else { 'not found under that id' })"

if ($MainDown) {
    # ---- The main service can't start, and the rules are set then: the guard service takes them out
    Check 'main down: the icon program starts beforehand' ((Try-Start $icon) -eq 0)
    Set-Content $noStart '1'
    Stop-Process -Id (Get-CimInstance Win32_Service -Filter "Name='FocusGuard'").ProcessId -Force
    Start-Sleep 5
    Check 'main down: the main service is not running' ((Get-Service FocusGuard).Status -ne 'Running') "$((Get-Service FocusGuard).Status)"
    Set-Rules
    $clock = [Diagnostics.Stopwatch]::StartNew(); $out = $false
    while ($clock.Elapsed.TotalSeconds -lt 90) {
        $policy = Policy
        if ($policy -like "*$others*" -and $policy -notlike "*$byPath*" -and $policy -notlike "*$byPrint*" -and -not (Applied $byPath) -and -not (Applied $byPrint)) { $out = $true; break }
        Start-Sleep 1
    }
    Show 'main down'
    Check 'main down: both rules on its own programs are taken out' $out "after $([math]::Round($clock.Elapsed.TotalSeconds, 1)) s"
    Check 'main down: the main service was not running meanwhile' ((Get-Service FocusGuard).Status -ne 'Running') "$((Get-Service FocusGuard).Status)"
    Check 'main down: the other rules are still there' ((Applied $others) -and (Applied $all))
    # Newly set rules count after a minute or two. These never should.
    Start-Sleep 150
    Check 'main down: the icon program still starts three minutes on' ((Try-Start $icon) -eq 0) "$(Try-Start $icon)"
    Check 'main down: the other program is refused by then' ((Try-Start $other) -eq 1260) "$(Try-Start $other)"
    Remove-Item $noStart
    foreach ($try in 1..60) { if ((Get-Service FocusGuard).Status -eq 'Running') { break }; Start-Sleep 1 }
    Start-Sleep 5
    $told = (Send @{ command = 'activity' }).activity | Where-Object { $_.itemName -eq 'Windows is set to block FocusCollie' -and $_.detail -like '*removed*' }
    Check 'main down: Activity says what was removed' ($null -ne $told) "$(@($told)[-1].detail)"
    Old "'<AppLockerPolicy Version=`"1`" />' | Set-Content `$env:TEMP\none.xml; Set-AppLockerPolicy -XmlPolicy `$env:TEMP\none.xml"
    [Environment]::SetEnvironmentVariable('FOCUSGUARD_TEST_NO_START', $null, 'Machine')
    & (Join-Path $Build 'uninstall.ps1') -Pin 4821
    if ($failures) { Write-Host "`n$($failures.Count) failed: $($failures -join '; ')"; exit 1 }
    Write-Host "`nAll passed"
    exit 0
}

# ---- While FocusGuard is paused for an update it changes nothing, so here the rules are seen to work
Send @{ command = 'maintenance'; minutes = 15 } | Out-Null
Set-Rules
$took = Wait-Start $icon 1260 150
Check 'paused: Windows refuses the icon program' ($took -ne '') $took
$took = Wait-Start $other 1260 30
Check 'paused: and the other program' ($took -ne '') $took
Show 'paused'
Check 'paused: FocusGuard leaves the rules as they are' ((Applied $byPath) -and (Applied $byPrint))

# ---- Back from the pause: the rules on its own programs go, at once
Send @{ command = 'endMaintenance' } | Out-Null
$took = Wait-Gone $byPath, $byPrint 30
Check 'back: both rules on its own programs are taken out' ($took -ne '') $took
$took = Wait-Start $icon 0 120
Check 'back: the icon program starts again' ($took -ne '') $took
Show 'back'
$policy = Policy
Check "back: they are out of the PC's own policy too" ($policy -notlike "*$byPath*" -and $policy -notlike "*$byPrint*")
Check 'back: the other rules are still there' ($policy -like "*$others*" -and $policy -like "*$all*" -and (Applied $others) -and (Applied $all))
Check 'back: the other program is still refused' ((Try-Start $other) -eq 1260) "$(Try-Start $other)"
$told = $null
foreach ($try in 1..15) { $told = (Send @{ command = 'activity' }).activity | Where-Object { $_.itemName -eq 'Windows is set to block FocusCollie' -and $_.detail -like '*removed*' }; if ($told) { break }; Start-Sleep 2 }
Check 'back: the parent is told what was removed, and that other rules remain' ("$(@($told)[-1].detail)" -like '*removed 2 app rules*' -and "$(@($told)[-1].detail)" -like '*Other app rules are still set*' -and "$(@($told)[-1].detail)" -notlike '*may put them back*') "$(@($told)[-1].detail)"

# ---- Windows applies its policy afresh: they stay out
gpupdate /force | Out-Null
Start-Sleep 20
Show 'afresh'
Check 'policy applied afresh: the rules have not come back' (-not (Applied $byPath) -and -not (Applied $byPrint))
Check 'policy applied afresh: the icon program starts' ((Try-Start $icon) -eq 0) "$(Try-Start $icon)"
Check 'policy applied afresh: the other program is still refused' ((Try-Start $other) -eq 1260) "$(Try-Start $other)"

# ---- Set again while FocusGuard runs
Set-Rules
# Windows applies newly set rules a moment after the command returns, so the wait is for FocusGuard's word that it took them out.
$clock = [Diagnostics.Stopwatch]::StartNew(); $times = 0
while ($clock.Elapsed.TotalSeconds -lt 60) {
    $times = @((Send @{ command = 'activity' }).activity | Where-Object { $_.itemName -eq 'Windows is set to block FocusCollie' -and $_.detail -like '*removed*' }).Count
    if ($times -ge 2) { break }
    Start-Sleep -Milliseconds 500
}
Check 'set again: taken out again, and Activity has both times' ($times -ge 2) "$times entries after $([math]::Round($clock.Elapsed.TotalSeconds, 1)) s"
$took = Wait-Gone $byPath, $byPrint 10
Check 'set again: they are gone' ($took -ne '' -and (Policy) -notlike "*$byPath*") $took
$took = Wait-Start $icon 0 30
Check 'set again: the icon program starts' ($took -ne '') $took
Show 'set again'
$heard = (Send @{ command = 'activity' }).activity | Where-Object { $_.detail -like '*Windows refused to start FocusGuard.Tray.exe*' }
Check 'when Windows itself reports refusing the icon program, the parent is told' ($null -ne $heard) "$(@($heard).Count) entries"

# ---- The key that holds all the rules can't be read by Windows' own account
function Unread { @((Send @{ command = 'activity' }).activity | Where-Object { $_.detail -like "*can't read or can't change*" }).Count }
$holder = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\SrpV2'
$deny = New-Object Security.AccessControl.RegistryAccessRule('NT AUTHORITY\SYSTEM', 'FullControl', 'None', 'None', 'Deny')
$acl = Get-Acl $holder; $acl.AddAccessRule($deny); Set-Acl $holder $acl
New-Item -Force 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\FgOwnTest' | Out-Null # A change, so FocusGuard looks.
foreach ($try in 1..45) { if ((Unread) -gt 0) { break }; Start-Sleep 2 }
Check 'the key that holds the rules cannot be read: the parent is told' ((Unread) -gt 0)
$acl = Get-Acl $holder; $null = $acl.RemoveAccessRule($deny); Set-Acl $holder $acl
Remove-Item 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\FgOwnTest' -Force
Write-Host "NOTE  the holder's permissions afterwards: $((Get-Acl $holder).Sddl)"

# ---- The service comes back after being ended
Stop-Process -Id (Get-CimInstance Win32_Service -Filter "Name='FocusGuard'").ProcessId -Force -ErrorAction SilentlyContinue
Start-Sleep 20
Check 'service back: it runs' ((Get-Service FocusGuard).Status -eq 'Running') "$((Get-Service FocusGuard).Status)"
Show 'service back'
Check 'service back: the rules on its own programs are still out' (-not (Applied $byPath) -and -not (Applied $byPrint) -and (Policy) -notlike "*$byPath*")
Check 'service back: the icon program starts' ((Try-Start $icon) -eq 0) "$(Try-Start $icon)"
Check 'service back: the other rules are still there' ((Applied $others) -and (Applied $all) -and (Policy) -like "*$others*")
Check 'service back: the other program is still refused' ((Try-Start $other) -eq 1260) "$(Try-Start $other)"

# ---- One rule that Windows' own account can't read, beside one that refuses the icon program
# The service has started afresh since the check above, so it says it again.
$unreadBefore = Unread
$exe = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\SrpV2\Exe'
$locked = "$exe\33333333-0000-0000-0000-000000000001"; $plain = "$exe\33333333-0000-0000-0000-000000000002"
New-Item -Force $locked | Out-Null
Set-ItemProperty $locked -Name Value -Value '<FilePathRule Id="33333333-0000-0000-0000-000000000001" Name="x" Description="" UserOrGroupSid="S-1-1-0" Action="Deny"><Conditions><FilePathCondition Path="C:\nowhere\x.exe" /></Conditions></FilePathRule>'
$acl = Get-Acl $locked
$acl.SetAccessRuleProtection($true, $false)
$acl.SetAccessRule((New-Object Security.AccessControl.RegistryAccessRule('BUILTIN\Administrators', 'FullControl', 'Allow')))
$acl.AddAccessRule((New-Object Security.AccessControl.RegistryAccessRule('NT AUTHORITY\SYSTEM', 'FullControl', 'Deny')))
Set-Acl $locked $acl
Write-Host "NOTE  the locked rule's permissions: $((Get-Acl $locked).Sddl)"
New-Item -Force $plain | Out-Null
Set-ItemProperty $plain -Name Value -Value '<FilePathRule Id="33333333-0000-0000-0000-000000000002" Name="x" Description="" UserOrGroupSid="S-1-1-0" Action="Deny"><Conditions><FilePathCondition Path="%PROGRAMFILES%\FocusGuard\*" /></Conditions></FilePathRule>'
foreach ($try in 1..45) { if ((Unread) -gt $unreadBefore) { break }; Start-Sleep 2 }
Show 'locked'
Check 'a rule that cannot be read: the parent is told' ((Unread) -gt $unreadBefore) "$(Unread) entries, $unreadBefore before"
Check 'a rule that cannot be read: the one beside it that refuses the icon program is still taken out' (-not (Test-Path $plain))
Check 'a rule that cannot be read: it is left as it is' (Test-Path $locked)
Remove-Item $locked -Recurse -Force

# ---- Rules that refuse nothing by name but allow only other programs: told, and left
# Administrators may start everything, as in Windows' own starting rules; this test runs as one, FocusGuard's icon doesn't.
$admins = '<FilePathRule Id="22222222-0000-0000-0000-000000000005" Name="Administrators" Description="" UserOrGroupSid="S-1-5-32-544" Action="Allow"><Conditions><FilePathCondition Path="*" /></Conditions></FilePathRule>'
$only = ((Get-Content $file -Raw) -replace ('(?s)\s*<FilePathRule Id="' + $byPath + '.*?</FileHashRule>'), '').Replace('Path="*"', 'Path="%WINDIR%\*"').Replace('</RuleCollection>', "$admins</RuleCollection>")
$only | Set-Content $file -Encoding UTF8
Set-Rules
$told = $null
foreach ($try in 1..45) { $told = (Send @{ command = 'activity' }).activity | Where-Object { $_.detail -like '*only let listed programs start*' }; if ($told) { break }; Start-Sleep 2 }
Check 'only other programs allowed: the parent is told' ($null -ne $told) "$(@($told)[0].detail)"
Check 'only other programs allowed: the rules are left as they are' ((Applied $all) -and (Applied $others))

Old "'<AppLockerPolicy Version=`"1`" />' | Set-Content `$env:TEMP\none.xml; Set-AppLockerPolicy -XmlPolicy `$env:TEMP\none.xml"
& (Join-Path $Build 'uninstall.ps1') -Pin 4821

if ($failures) { Write-Host "`n$($failures.Count) failed: $($failures -join '; ')"; exit 1 }
Write-Host "`nAll passed"
