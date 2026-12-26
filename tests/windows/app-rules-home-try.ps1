<#
.SYNOPSIS
  A short try of Windows' own app rules (AppLocker) on a real PC, above all one with Windows Home.
  Blocks only a test file of its own (a copy of ping in C:\FgHomeTry), for the account that runs it, then takes the
  rule away. Run from an administrator PowerShell. The PC needs a restart afterwards: the Application Identity
  service it starts can't be stopped. -Undo only takes everything away again.
#>
param([switch] $Undo)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$work = 'C:\FgHomeTry'
$log = "$work\result.txt"
New-Item -ItemType Directory -Force $work | Out-Null
$game = "$work\FgTestGame.exe"
$me = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
function Note($text) { Write-Host "NOTE  $text"; Add-Content $log "NOTE  $text" }
function Part([string] $name, [scriptblock] $do) {
    Write-Host "`n=== $name"; Add-Content $log "`n=== $name"
    try { & $do } catch { Note "ERROR $name : $($_.Exception.Message)" }
}
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole('Administrators')) { throw 'Run this from an administrator PowerShell.' }

# ---- Starting something: 0 when it started, else Windows' own error number
function Try-Start([string] $path, [string] $arguments = '-n 1 127.0.0.1') {
    $info = New-Object Diagnostics.ProcessStartInfo $path, $arguments
    $info.UseShellExecute = $false; $info.CreateNoWindow = $true
    try { $p = [Diagnostics.Process]::Start($info); try { $p.Kill() } catch { }; $p.Dispose(); return 0 }
    catch { $e = $_.Exception; while ($e.InnerException) { $e = $e.InnerException }; $script:lastText = $e.Message; return $e.NativeErrorCode }
}

# ---- Rules. Everything is allowed for everyone; only the named files are refused, and only for the named account.
function New-Rules($deny, [string] $sid, [string] $appx = 'allow', [string] $extra = '') {
    $exe = '<FilePathRule Id="' + [guid]::NewGuid() + '" Name="All" Description="" UserOrGroupSid="S-1-1-0" Action="Allow"><Conditions><FilePathCondition Path="*" /></Conditions></FilePathRule>'
    foreach ($d in $deny) { $exe += '<FilePathRule Id="' + [guid]::NewGuid() + '" Name="No" Description="" UserOrGroupSid="' + $sid + '" Action="Deny"><Conditions><FilePathCondition Path="' + $d + '" /></Conditions></FilePathRule>' }
    $store = '<FilePublisherRule Id="' + [guid]::NewGuid() + '" Name="All" Description="" UserOrGroupSid="S-1-1-0" Action="Allow"><Conditions><FilePublisherCondition PublisherName="*" ProductName="*" BinaryName="*"><BinaryVersionRange LowSection="0.0.0.0" HighSection="*" /></FilePublisherCondition></Conditions></FilePublisherRule>'
    [pscustomobject]@{
        Exe = '<RuleCollection Type="Exe" EnforcementMode="Enabled">' + $exe + $extra + '</RuleCollection>'
        Appx = if ($appx -eq 'allow') { '<RuleCollection Type="Appx" EnforcementMode="Enabled">' + $store + '</RuleCollection>' } else { '' }
    }
}

# What runs as SYSTEM, the account FocusGuard's service has. It writes down when it began and ended.
@'
param($Method, $File)
$ErrorActionPreference = 'Stop'
$out = [ordered]@{ who = [Security.Principal.WindowsIdentity]::GetCurrent().Name }
try {
    $rules = Get-Content $File -Raw | ConvertFrom-Json
    if ($Method -eq 'local') {
        Import-Module AppLocker
        Set-Content "$File.xml" ('<AppLockerPolicy Version="1">' + $rules.Exe + $rules.Appx + '</AppLockerPolicy>') -Encoding UTF8
        $out.begun = [DateTime]::UtcNow.Ticks
        Set-AppLockerPolicy -XmlPolicy "$File.xml"
    } else {
        $ns = 'root\cimv2\mdm\dmmap'; $parent = './Vendor/MSFT/AppLocker/ApplicationLaunchRestrictions/FgTrial'
        $out.begun = [DateTime]::UtcNow.Ticks
        foreach ($kind in @(@('MDM_AppLocker_ApplicationLaunchRestrictions01_EXE03', 'EXE', $rules.Exe), @('MDM_AppLocker_ApplicationLaunchRestrictions01_StoreApps03', 'StoreApps', $rules.Appx))) {
            $there = Get-CimInstance -Namespace $ns -ClassName $kind[0] -ErrorAction Stop | Where-Object ParentID -eq $parent
            $text = [Net.WebUtility]::HtmlEncode($kind[2])
            if (-not $kind[2]) { if ($there) { $there | Remove-CimInstance } }
            elseif ($there) { $there.Policy = $text; Set-CimInstance -InputObject $there }
            else { New-CimInstance -Namespace $ns -ClassName $kind[0] -Property @{ ParentID = $parent; InstanceID = $kind[1]; Policy = $text } | Out-Null }
        }
    }
    $out.ended = [DateTime]::UtcNow.Ticks
} catch { $out.error = "$($_.Exception.Message)" }
$out | ConvertTo-Json | Set-Content "$File.tmp"
Move-Item -Force "$File.tmp" "$File.done"
'@ | Set-Content "$work\apply.ps1"

$script:turn = 0
function Start-Apply([string] $method, $rules) {
    $script:turn++
    $file = "$work\$($script:turn).json"
    $rules | ConvertTo-Json | Set-Content $file
    $action = New-ScheduledTaskAction -Execute powershell.exe -Argument "-NoProfile -ExecutionPolicy Bypass -File $work\apply.ps1 $method $file"
    Register-ScheduledTask -TaskName FgTrial -Action $action -User 'NT AUTHORITY\SYSTEM' -RunLevel Highest -Force | Out-Null
    Start-ScheduledTask FgTrial
    return "$file.done"
}
function Wait-Done([string] $done) {
    $until = (Get-Date).AddSeconds(90)
    while (-not (Test-Path $done)) { if ((Get-Date) -gt $until) { throw 'the SYSTEM step never ended' }; Start-Sleep -Milliseconds 100 }
    $r = Get-Content $done -Raw | ConvertFrom-Json
    if ($r.error) { throw "SYSTEM step: $($r.error)" }
    return $r
}
# Applies rules, and tries the app over and over to see when the change counts.
function Measure-Change([string] $method, $rules, [string] $path, [int] $want) {
    $done = Start-Apply $method $rules
    $until = (Get-Date).AddSeconds(60); $at = $null
    while ((Get-Date) -lt $until) {
        $got = Try-Start $path
        if (($want -eq 0) -eq ($got -eq 0)) { $at = [DateTime]::UtcNow.Ticks; break }
        if ((Test-Path $done) -and (Get-Content $done -Raw) -match '"error"') { break }
        Start-Sleep -Milliseconds 50
    }
    $r = Wait-Done $done
    if (-not $at) { return "never within 60 s (last answer $got); the call took $([math]::Round(($r.ended - $r.begun) / 1e4)) ms" }
    "answer $got, $([math]::Round(($at - $r.begun) / 1e4)) ms after the call began (the call itself took $([math]::Round(($r.ended - $r.begun) / 1e4)) ms)"
}

function Wait-For([string] $path, [int] $want) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while ($watch.Elapsed.TotalSeconds -lt 90) { if (((Try-Start $path) -eq 0) -eq ($want -eq 0)) { return "$($watch.ElapsedMilliseconds) ms" }; Start-Sleep -Milliseconds 100 }
    'not within 90 s'
}


$none = [pscustomobject]@{ Exe = ''; Appx = '' }
function Undo-All {
    Part 'Taking it all away' {
        $null = Wait-Done (Start-Apply 'mdm' $none)
        Unregister-ScheduledTask FgTrial -Confirm:$false -ErrorAction SilentlyContinue
        if (Test-Path "$work\service-before.txt") {
            $before = Get-Content "$work\service-before.txt"
            if ("$((Get-Service AppIDSvc).StartType)" -ne $before) {
                # Windows guards this service, so its setting is put back as SYSTEM, straight in the registry.
                $number = @{ Automatic = 2; Manual = 3; Disabled = 4 }[$before]
                $action = New-ScheduledTaskAction -Execute reg.exe -Argument "add HKLM\SYSTEM\CurrentControlSet\Services\AppIDSvc /v Start /t REG_DWORD /d $number /f"
                Register-ScheduledTask -TaskName FgTrialBack -Action $action -User 'NT AUTHORITY\SYSTEM' -RunLevel Highest -Force | Out-Null
                Start-ScheduledTask FgTrialBack; Start-Sleep 4
                Note ("put back as SYSTEM: result 0x{0:X}" -f (Get-ScheduledTaskInfo FgTrialBack).LastTaskResult)
                Unregister-ScheduledTask FgTrialBack -Confirm:$false
            }
            Note "service start was $before, is now $((Get-Service AppIDSvc).StartType)"
        }
        if (Test-Path $game) { Note "test file free again after: $(Wait-For $game 0)" }
        Note "rules left: $(Get-AppLockerPolicy -Effective -Xml)"
        Note "Application Identity: $((Get-Service AppIDSvc).Status), $((Get-Service AppIDSvc).StartType). It stops at the next restart."
    }
}
if ($Undo) { Undo-All; $global:LASTEXITCODE = 0; return }

Copy-Item "$env:windir\System32\ping.exe" $game -Force
$go = $false
Part 'This PC' {
    $os = Get-CimInstance Win32_OperatingSystem
    Note "$($os.Caption) build $($os.BuildNumber), edition $((Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').EditionID)"
    $service = Get-Service AppIDSvc
    Note "Application Identity: $($service.Status), $($service.StartType)"
    # Written once, and never over an older note, so the undo knows how the PC was found.
    if (-not (Test-Path "$work\service-before.txt")) { Set-Content "$work\service-before.txt" $service.StartType }
    $rules = Get-AppLockerPolicy -Effective -Xml
    Note "rules already here: $rules"
    $others = ($rules -match '<File(Path|Publisher|Hash)Rule') -or
        (Get-ChildItem 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\SrpV2' -Recurse -ErrorAction SilentlyContinue | Where-Object { $_.PSChildName -match '^\{?[0-9a-f-]{36}\}?$' })
    if ($others) { Note 'This PC has app rules of its own. Nothing was changed.'; return }
    $script:go = $true
}
if (-not $go) { return }
try {
    Part 'The rules service' {
        # Started as it is, without changing how it starts, so there is less to put back.
        $null = sc.exe start AppIDSvc; Start-Sleep 4
        if ((Get-Service AppIDSvc).Status -ne 'Running') {
            Note "didn't start as it is. Set to start by itself: $(sc.exe config AppIDSvc start= auto)"
            $null = sc.exe start AppIDSvc; Start-Sleep 4
        }
        Note "Application Identity: $((Get-Service AppIDSvc).Status), $((Get-Service AppIDSvc).StartType)"
    }
    Part 'Refused by its place' {
        Note "before: $(Try-Start $game)"
        Note "refused: $(Measure-Change 'mdm' (New-Rules @($game) $me) $game 1)"
        Note "what Windows says: $script:lastText"
        Note "ping itself, which has no rule: $(Try-Start "$env:windir\System32\ping.exe")"
        Note "allowed again: $(Measure-Change 'mdm' (New-Rules @() $me) $game 0)"
    }
    Part 'Refused by its maker, product and file name' {
        $pub = (Get-AppLockerFileInformation -Path $game).Publisher
        # hostname.exe is by the same maker and must stay free. Windows' own ping would be refused too, for these few seconds.
        $rule = '<FilePublisherRule Id="' + [guid]::NewGuid() + '" Name="Maker" Description="" UserOrGroupSid="' + $me + '" Action="Deny"><Conditions><FilePublisherCondition PublisherName="' + [Security.SecurityElement]::Escape($pub.PublisherName) + '" ProductName="' + [Security.SecurityElement]::Escape($pub.ProductName) + '" BinaryName="' + [Security.SecurityElement]::Escape($pub.BinaryName) + '"><BinaryVersionRange LowSection="*" HighSection="*" /></FilePublisherCondition></Conditions></FilePublisherRule>'
        $null = Wait-Done (Start-Apply 'mdm' (New-Rules @() $me 'allow' $rule))
        Note "refused after: $(Wait-For $game 1). Another program by the same maker: $(Try-Start "$env:windir\System32\hostname.exe" '')"
    }
    Part 'How soon Windows writes it down' {
        $found = Get-WinEvent -FilterHashtable @{ LogName = 'Microsoft-Windows-AppLocker/EXE and DLL'; Id = 8004; StartTime = (Get-Date).AddMinutes(-5) } -MaxEvents 1 -ErrorAction SilentlyContinue
        Note $(if ($found) { "written: $($found.Message)" } else { 'nothing written' })
    }
} finally { Undo-All }
Note 'Done. Please restart the PC when it suits.'
$global:LASTEXITCODE = 0
