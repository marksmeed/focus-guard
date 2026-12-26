<#
.SYNOPSIS
  A trial of Windows' own app rules (AppLocker): does Windows refuse to start an app for one account only, how fast does a
  change count, and what is left alone? Changes the machine's app rules, so only for a throwaway test machine.
#>
param([switch] $Second)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$work = 'C:\FgTrial'
New-Item -ItemType Directory -Force $work, "$env:ProgramFiles\FgTrialApps" | Out-Null
$game = "$env:ProgramFiles\FgTrialApps\Game.exe"
$other = "$env:ProgramFiles\FgTrialApps\Other.exe"
Copy-Item "$env:windir\System32\ping.exe" $game
Copy-Item "$env:windir\System32\ping.exe" $other
$me = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
function Note($text) { Write-Host "NOTE  $text" }
function Part([string] $name, [scriptblock] $do) {
    Write-Host "`n=== $name"
    try { & $do } catch { Write-Host "ERROR $name : $($_.Exception.Message)" }
}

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

Part 'This machine' {
    $os = Get-CimInstance Win32_OperatingSystem
    Note "$($os.Caption) build $($os.BuildNumber), edition $((Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').EditionID), $env:PROCESSOR_ARCHITECTURE"
    Get-Service AppIDSvc, AppID -ErrorAction SilentlyContinue | ForEach-Object { Note "$($_.Name): $($_.Status), $($_.StartType)" }
    Note "files kept by Windows for app rules: $((Get-ChildItem "$env:windir\System32\AppLocker" -Recurse -Force -File -ErrorAction SilentlyContinue | ForEach-Object { "$($_.FullName.Substring($env:windir.Length)) ($($_.Length))" }) -join ', ')"
    Note "rules before: $((Get-AppLockerPolicy -Effective -Xml))"
}
Part 'The rules service' {
    Note "start by itself: $(sc.exe config AppIDSvc start= auto)"
    Note "start now: $(sc.exe start AppIDSvc)"
    Start-Sleep 3
    Get-Service AppIDSvc | ForEach-Object { Note "$($_.Name): $($_.Status), $($_.StartType)" }
}

$long = $null
foreach ($method in $(if ($Second) { @() } else { 'mdm', 'local' })) {
    Part "Method '$method': refuse one app for this account" {
        Note "before: $(Try-Start $game)"
        $script:long = Start-Process $game '-n 400 127.0.0.1' -WindowStyle Hidden -PassThru
        Note "first time: $(Measure-Change $method (New-Rules @('%PROGRAMFILES%\FgTrialApps\Game.exe') $me) $game 1)"
        Note "what Windows says: $script:lastText"
        Note "another app beside it: $(Try-Start $other)"
        Note "the one already open is still open: $(-not $script:long.HasExited)"
        Note "FocusGuard-like SYSTEM steps go on running (this one ran as SYSTEM)"
        foreach ($i in 1..2) {
            Note "allowed again: $(Measure-Change $method (New-Rules @() $me) $game 0)"
            Note "refused again: $(Measure-Change $method (New-Rules @('%PROGRAMFILES%\FgTrialApps\Game.exe') $me) $game 1)"
        }
        $script:long | Stop-Process -Force -ErrorAction SilentlyContinue
    }
    Part "Method '$method': 500 refused apps" {
        $many = @('%PROGRAMFILES%\FgTrialApps\Game.exe') + (1..499 | ForEach-Object { "%PROGRAMFILES%\Somewhere $_\App$_.exe" })
        Note "allowed first: $(Measure-Change $method (New-Rules @() $me) $game 0)"
        $watch = [Diagnostics.Stopwatch]::StartNew(); foreach ($i in 1..40) { $null = Try-Start $other }; Note "40 starts with few rules: $($watch.ElapsedMilliseconds) ms"
        Note "with 500: $(Measure-Change $method (New-Rules $many $me) $game 1)"
        $watch.Restart(); foreach ($i in 1..40) { $null = Try-Start $other }; Note "40 starts with 500 rules: $($watch.ElapsedMilliseconds) ms"
    }
    Part "Method '$method': only one account, an administrator's too" {
        $password = 'Fg-' + [guid]::NewGuid().ToString('N').Substring(0, 12) + '!A1'
        if (Get-LocalUser fgchild -ErrorAction SilentlyContinue) { Remove-LocalUser fgchild }
        $user = New-LocalUser fgchild -Password (ConvertTo-SecureString $password -AsPlainText -Force)
        Add-LocalGroupMember -Group Administrators -Member fgchild
        $null = Wait-Done (Start-Apply $method (New-Rules @('%PROGRAMFILES%\FgTrialApps\Game.exe') $user.SID.Value))
        Start-Sleep 5
        Note "this account: $(Try-Start $game)"
        foreach ($level in 'Limited', 'Highest') {
            foreach ($app in $game, $other) {
                $action = New-ScheduledTaskAction -Execute $app -Argument '-n 1 127.0.0.1'
                Register-ScheduledTask -TaskName FgChild -Action $action -User fgchild -Password $password -RunLevel $level -Force | Out-Null
                Start-ScheduledTask FgChild; Start-Sleep 4
                Note ("the other account, {0}, {1}: result 0x{2:X}" -f $level, (Split-Path $app -Leaf), (Get-ScheduledTaskInfo FgChild).LastTaskResult)
            }
        }
        Unregister-ScheduledTask FgChild -Confirm:$false
    }
    Part "Method '$method': Store apps, with and without a rule for them" {
        $app = 'Microsoft.WindowsCalculator', 'Microsoft.WindowsNotepad', 'Microsoft.Paint' | ForEach-Object { Get-AppxPackage -Name $_ } | Select-Object -First 1
        if (-not $app) { Note 'no Store app here to try'; return }
        $id = (Get-AppxPackageManifest $app).Package.Applications.Application | Select-Object -First 1
        $exe = [IO.Path]::GetFileNameWithoutExtension($id.Executable)
        function Try-Store { Start-Process "shell:AppsFolder\$($app.PackageFamilyName)!$($id.Id)" -ErrorAction SilentlyContinue; Start-Sleep 8; $n = @(Get-Process $exe -ErrorAction SilentlyContinue).Count; Get-Process $exe -ErrorAction SilentlyContinue | Stop-Process -Force; $n }
        Note "$($app.Name) with everything from the Store allowed: $(Try-Store) running"
        $null = Wait-Done (Start-Apply $method (New-Rules @() $me 'none')); Start-Sleep 5
        Note "with rules for programs only: $(Try-Store) running"
    }
    Part "Method '$method': how soon Windows writes it down" {
        $null = Wait-Done (Start-Apply $method (New-Rules @('%PROGRAMFILES%\FgTrialApps\Game.exe') $me)); Start-Sleep 5
        $t = [DateTime]::UtcNow; Note "start: $(Try-Start $game)"
        $found = $null
        while (-not $found -and ([DateTime]::UtcNow - $t).TotalSeconds -lt 15) {
            $found = Get-WinEvent -FilterHashtable @{ LogName = 'Microsoft-Windows-AppLocker/EXE and DLL'; Id = 8004; StartTime = $t.ToLocalTime().AddMilliseconds(-50) } -MaxEvents 1 -ErrorAction SilentlyContinue
            Start-Sleep -Milliseconds 30
        }
        if ($found) { Note "in the list after $([math]::Round(([DateTime]::UtcNow - $t).TotalMilliseconds)) ms: $($found.Message)" ; Note $found.ToXml() } else { Note 'nothing written within 15 s' }
    }
    if ($method -eq 'mdm') {
        Part 'What the person sees' {
            Start-Process explorer.exe $game; Start-Sleep 5
            Add-Type -AssemblyName System.Windows.Forms, System.Drawing
            $b = [Windows.Forms.Screen]::PrimaryScreen.Bounds
            $full = New-Object Drawing.Bitmap $b.Width, $b.Height
            [Drawing.Graphics]::FromImage($full).CopyFromScreen(0, 0, 0, 0, $full.Size)
            $small = New-Object Drawing.Bitmap $full, ([int]($b.Width * 0.8)), ([int]($b.Height * 0.8))
            $codec = [Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object MimeType -eq 'image/jpeg'
            $p = New-Object Drawing.Imaging.EncoderParameters 1; $p.Param[0] = New-Object Drawing.Imaging.EncoderParameter ([Drawing.Imaging.Encoder]::Quality), 55L
            $m = New-Object IO.MemoryStream; $small.Save($m, $codec, $p)
            Write-Host "PICTURE-BEGIN"; [Convert]::ToBase64String($m.ToArray()) -split '(.{4000})' | Where-Object { $_ } | ForEach-Object { Write-Host "PIC $_" }; Write-Host "PICTURE-END"
        }
    }
    Part "Method '$method': rules that were there before" {
        # Someone else's rules, set the usual way, that refuse Other.exe. Ours come after and must not undo them.
        if ($method -ne 'mdm') { return }
        $null = Wait-Done (Start-Apply 'local' (New-Rules @('%PROGRAMFILES%\FgTrialApps\Other.exe') $me))
        Note "theirs count after: $(Wait-For $other 1)"
        Note "both sets on. Game (ours): $(Try-Start $game), Other (theirs): $(Try-Start $other)"
        Note "their rules still read the same: $((Get-AppLockerPolicy -Local -Xml) -match 'Other.exe')"
        $null = Wait-Done (Start-Apply 'mdm' ([pscustomobject]@{ Exe = ''; Appx = '' }))
        Note "ours gone after: $(Wait-For $game 0)"
        Note "ours taken away. Game: $(Try-Start $game), Other: $(Try-Start $other)"
    }
    Part "Method '$method': cleaned up" {
        $null = Wait-Done (Start-Apply $method ([pscustomobject]@{ Exe = ''; Appx = '' }))
        if ($method -eq 'mdm') { $null = Wait-Done (Start-Apply 'local' ([pscustomobject]@{ Exe = ''; Appx = '' })) }
        Note "Game free after: $(Wait-For $game 0). Other free after: $(Wait-For $other 0)"
        Note "files left: $((Get-ChildItem "$env:windir\System32\AppLocker" -Recurse -Force -File -ErrorAction SilentlyContinue | ForEach-Object { "$($_.Name) ($($_.Length))" }) -join ', ')"
        Note "rules left: $(Get-AppLockerPolicy -Effective -Xml)"
    }
}

if (-not $Second) { return }

# ---- Second look: naming an app by its maker, refusing a Store app, and someone else's "only these may run" rules.
$none = [pscustomobject]@{ Exe = ''; Appx = '' }
function Run-As([string] $user, [string] $password, [string] $app) {
    $action = New-ScheduledTaskAction -Execute $app -Argument '-n 1 127.0.0.1'
    Register-ScheduledTask -TaskName FgChild -Action $action -User $user -Password $password -Force | Out-Null
    Start-ScheduledTask FgChild; Start-Sleep 3
    '0x{0:X}' -f (Get-ScheduledTaskInfo FgChild).LastTaskResult
}
function Wait-As([string] $user, [string] $password, [string] $app, [string] $want) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    do { $got = Run-As $user $password $app } while ($got -ne $want -and $watch.Elapsed.TotalSeconds -lt 120)
    "$got after $([int]$watch.Elapsed.TotalSeconds) s"
}

Part 'By maker, product and file name' {
    $moved = "$work\Moved.exe"; Copy-Item $game $moved
    $third = "$env:ProgramFiles\FgTrialApps\Third.exe"; Copy-Item "$env:windir\System32\hostname.exe" $third
    $sign = Get-AppLockerFileInformation -Path $game
    Note "Windows reads it as: $($sign.Publisher)"
    $pub = $sign.Publisher
    $rule = '<FilePublisherRule Id="' + [guid]::NewGuid() + '" Name="Maker" Description="" UserOrGroupSid="' + $me + '" Action="Deny"><Conditions><FilePublisherCondition PublisherName="' + [Security.SecurityElement]::Escape($pub.PublisherName) + '" ProductName="' + [Security.SecurityElement]::Escape($pub.ProductName) + '" BinaryName="' + [Security.SecurityElement]::Escape($pub.BinaryName) + '"><BinaryVersionRange LowSection="*" HighSection="*" /></FilePublisherCondition></Conditions></FilePublisherRule>'
    $null = Wait-Done (Start-Apply 'mdm' (New-Rules @() $me 'allow' $rule))
    Note "renamed copy refused after: $(Wait-For $game 1)"
    Note "renamed copy: $(Try-Start $game). Moved copy: $(Try-Start $moved). Another program by the same maker: $(Try-Start $third '')"
    $null = Wait-Done (Start-Apply 'mdm' $none)
    Note "free again after: $(Wait-For $game 0)"
}

Part 'A Store app refused, another left alone' {
    $apps = @('Microsoft.WindowsCalculator', 'Microsoft.WindowsNotepad', 'Microsoft.Paint', 'Microsoft.WindowsTerminal' | ForEach-Object { Get-AppxPackage -Name $_ } | Where-Object { $_ })
    if (-not $apps) { Note 'no Store app here to try'; return }
    function Try-Store($app) {
        $id = (Get-AppxPackageManifest $app).Package.Applications.Application | Select-Object -First 1
        $exe = [IO.Path]::GetFileNameWithoutExtension($id.Executable)
        Get-Process $exe -ErrorAction SilentlyContinue | Stop-Process -Force
        Start-Process "shell:AppsFolder\$($app.PackageFamilyName)!$($id.Id)" -ErrorAction SilentlyContinue; Start-Sleep 8
        $n = @(Get-Process $exe -ErrorAction SilentlyContinue).Count; Get-Process $exe -ErrorAction SilentlyContinue | Stop-Process -Force; "$($app.Name): $n running"
    }
    Note "before: $(($apps | ForEach-Object { Try-Store $_ }) -join '; ')"
    $a = $apps[0]
    $rules = New-Rules @() $me
    $deny = '<FilePublisherRule Id="' + [guid]::NewGuid() + '" Name="No" Description="" UserOrGroupSid="' + $me + '" Action="Deny"><Conditions><FilePublisherCondition PublisherName="' + [Security.SecurityElement]::Escape($a.Publisher) + '" ProductName="' + $a.Name + '" BinaryName="*"><BinaryVersionRange LowSection="*" HighSection="*" /></FilePublisherCondition></Conditions></FilePublisherRule>'
    $rules.Appx = $rules.Appx.Replace('</RuleCollection>', $deny + '</RuleCollection>')
    $null = Wait-Done (Start-Apply 'mdm' $rules); Start-Sleep 5
    Note "with $($a.Name) refused: $(($apps | ForEach-Object { Try-Store $_ }) -join '; ')"
    $null = Wait-Done (Start-Apply 'mdm' $none); Start-Sleep 5
    Note "after: $(($apps | ForEach-Object { Try-Store $_ }) -join '; ')"
}

Part 'Someone else has "only these may run" rules' {
    $password = 'Fg-' + [guid]::NewGuid().ToString('N').Substring(0, 12) + '!A1'
    if (Get-LocalUser fgkid -ErrorAction SilentlyContinue) { Remove-LocalUser fgkid }
    $kid = New-LocalUser fgkid -Password (ConvertTo-SecureString $password -AsPlainText -Force)
    Add-LocalGroupMember -Group 'Backup Operators' -Member fgkid   # May run tasks, but is no administrator.
    Note "before any rules. Game: $(Run-As fgkid $password $game), Other: $(Run-As fgkid $password $other)"
    # Theirs: administrators may run anything; everyone else only Windows and Other.exe.
    function Allow($sid, $path) { '<FilePathRule Id="' + [guid]::NewGuid() + '" Name="Yes" Description="" UserOrGroupSid="' + $sid + '" Action="Allow"><Conditions><FilePathCondition Path="' + $path + '" /></Conditions></FilePathRule>' }
    $theirs = [pscustomobject]@{ Appx = ''; Exe = '<RuleCollection Type="Exe" EnforcementMode="Enabled">' + (Allow 'S-1-5-32-544' '*') + (Allow 'S-1-1-0' '%WINDIR%\*') + (Allow 'S-1-1-0' '%PROGRAMFILES%\FgTrialApps\Other.exe') + '</RuleCollection>' }
    $null = Wait-Done (Start-Apply 'local' $theirs)
    Note "theirs alone. Game: $(Wait-As fgkid $password $game '0x800704EC'), Other: $(Run-As fgkid $password $other)"
    # Ours: everything may run, nothing refused.
    $null = Wait-Done (Start-Apply 'mdm' (New-Rules @() $kid.SID.Value)); Start-Sleep 20
    Note "theirs and ours (ours refuses nothing). Game: $(Run-As fgkid $password $game), Other: $(Run-As fgkid $password $other)"
    $null = Wait-Done (Start-Apply 'mdm' (New-Rules @('%PROGRAMFILES%\FgTrialApps\Other.exe') $kid.SID.Value))
    Note "ours now refuses Other. Other: $(Wait-As fgkid $password $other '0x800704EC'), Game: $(Run-As fgkid $password $game)"
    $null = Wait-Done (Start-Apply 'mdm' $none); Start-Sleep 20
    Note "ours taken away. Game: $(Run-As fgkid $password $game), Other: $(Run-As fgkid $password $other)"
    Unregister-ScheduledTask FgChild -Confirm:$false
}
