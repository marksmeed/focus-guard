# Checks what Setup does when a file is in use, or FocusGuard hangs or can't start other programs, on a throwaway Windows machine (the CI runner).
# It runs the code behind the Setup wizard's buttons, without the wizard. Needs Windows PowerShell, as Setup is a .NET
# Framework program, and an administrator.
param([Parameter(Mandatory)] [string] $Setup)
$ErrorActionPreference = 'Stop'
$failures = @()
function Check([string] $name, [bool] $ok, [string] $detail = '') {
    if ($ok) { Write-Host "PASS  $name" } else { Write-Host "FAIL  $name $detail"; $script:failures += $name }
}

$pin = '4821'
$program = Join-Path $env:ProgramFiles 'FocusGuard'
$all = [Reflection.BindingFlags] 'Public, NonPublic, Instance, Static'
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path $Setup).Path)
$type = $assembly.GetType('FocusGuard.Setup.Installer', $true)

# PowerShell turns this right on for itself, but Setup is started without it.
[Diagnostics.Process]::LeaveDebugMode()
# This machine's console adds a mark before the PIN that Setup hands on, in a code page the service's own console doesn't use.
[Console]::InputEncoding = New-Object Text.UTF8Encoding $false

# Suspends both services' processes, from another program so that this one's rights stay as Setup's are.
$suspend = Join-Path $env:TEMP 'suspend.ps1'
@'
Add-Type 'using System; using System.Runtime.InteropServices; public static class Nt { [DllImport("ntdll.dll")] public static extern int NtSuspendProcess(IntPtr p); }'
[Diagnostics.Process]::EnterDebugMode()
foreach ($p in Get-Process FocusGuard.Service | Where-Object SessionId -eq 0) { "suspended $($p.Id): $([Nt]::NtSuspendProcess($p.Handle))" }
'@ | Set-Content $suspend

# Runs one of Setup's steps. $hangAt is the start of the message at which the services are made to hang.
function Invoke-Setup([string] $method, [object[]] $arguments, [string] $hangAt = '') {
    $installer = [Activator]::CreateInstance($type)
    $script:said = New-Object Collections.Generic.List[string]
    $script:hangAt = $hangAt
    $script:hung = @()
    $log = [Action[string]] {
        param($message)
        $script:said.Add($message); Write-Host "SETUP $(Get-Date -Format HH:mm:ss) $message"
        if ($script:hangAt -and $message.StartsWith($script:hangAt)) {
            $script:hangAt = ''
            $script:hung = @(& powershell.exe -NoProfile -ExecutionPolicy Bypass -File $suspend)
            $script:hung | ForEach-Object { Write-Host "NOTE  $_" }
        }
    }
    for ($i = 0; $i -lt $arguments.Count; $i++) { $arguments[$i] = $arguments[$i].PSObject.BaseObject }
    $type.GetEvent('Log', $all).AddEventHandler($installer, $log)
    try { $type.GetMethod($method, $all).Invoke($installer, $arguments) | Out-Null; return '' }
    catch {
        $ex = $_.Exception
        while ($ex.InnerException -and $ex -isnot [InvalidOperationException]) { $ex = $ex.InnerException }
        Write-Host "SETUP stopped: $($ex.Message)"
        return $ex.Message
    }
}
function Test-Running { @(Get-Service FocusGuard, FocusGuardGuard -ErrorAction SilentlyContinue | Where-Object Status -eq 'Running').Count -eq 2 }
function Get-Ids { @(Get-Process FocusGuard.Service -ErrorAction SilentlyContinue | Where-Object SessionId -eq 0 | ForEach-Object Id | Sort-Object) }
function Send-FocusGuard([string] $command) {
    # Written before connecting: the service hangs up after 10 quiet seconds, and the first ConvertTo-Json can take that long on a busy PC.
    $request = @{ command = $command; pin = $pin; minutes = 15 } | ConvertTo-Json -Compress
    $pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', 'FocusGuard', [System.IO.Pipes.PipeDirection]::InOut)
    $pipe.Connect(5000)
    try {
        $writer = New-Object System.IO.StreamWriter($pipe); $writer.AutoFlush = $true
        $writer.WriteLine($request)
        $line = (New-Object System.IO.StreamReader($pipe)).ReadLine()
        if ($line) { return $line | ConvertFrom-Json } # Nothing, when the request is dropped.
    } finally { $pipe.Dispose() }
}
# Which of the two saved copies of the settings an administrator can open.
function Get-OpenCopies {
    @('SOFTWARE\FocusGuard\Settings', 'SOFTWARE\FocusGuardRecovery' | Where-Object {
        try { $key = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey($_); if ($key) { $key.Dispose(); $true } else { $false } }
        catch [Security.SecurityException] { $false }
    })
}
function Test-Copies { $type.GetMethod('SettingsCopyExists', $all).Invoke($null, @()) }

$options = [Activator]::CreateInstance($assembly.GetType('FocusGuard.Setup.InstallOptions', $true), $all, $null, [object[]]($pin, $null, $false, $true, $null, $false, $false), $null)

# ---- A first install with one file in use
New-Item -ItemType Directory -Force $program | Out-Null
$held = [IO.File]::Open((Join-Path $program 'FocusGuard.Service.exe'), 'OpenOrCreate', 'ReadWrite', 'None')
$why = Invoke-Setup 'Install' @($options, $false)
Check 'an install names the file that is in use' ($why -like '*stopped FocusGuard.Service.exe from being replaced*') $why
Check 'and makes no services' (-not (Get-Service FocusGuard -ErrorAction SilentlyContinue))
$held.Dispose()
$why = Invoke-Setup 'Install' @($options, $false)
Check 'it installs once the file is free' ($why -eq '' -and (Test-Running)) $why
if ($failures) { exit 1 } # The rest needs it.
Start-Sleep 60 # The services settle, and make their second copy.

# ---- An update while both services hang
$before = Get-Ids
$began = Get-Date
$why = Invoke-Setup 'Update' @($pin) 'Stopping FocusCollie'
Check 'both services hung for the update' (@($hung -like '*: 0').Count -eq 2) "$hung"
Check 'the update installs although FocusGuard hangs' ($why -eq '' -and (Test-Running)) $why
Check 'Setup ended what hung' (@($said -like '*so Setup ended it*').Count -ge 1)
$took = [int]((Get-Date) - $began).TotalSeconds
Check 'and in a few minutes, well inside the pause' ($took -lt 240) "$took s"
$after = Get-Ids
Check 'nothing that hung is left' ($after.Count -eq 2 -and -not ($after | Where-Object { $_ -in $before })) "before $before, after $after"
Start-Sleep 10
Check 'the copies of the settings are locked after the update' ((Test-Copies) -and @(Get-OpenCopies).Count -eq 0) "open: $(Get-OpenCopies)"
Start-Sleep 60

# ---- Removing while both services hang
$why = Invoke-Setup 'Uninstall' @($pin, $false, $false) 'Stopping and removing'
Check 'both services hung for the removal' (@($hung -like '*: 0').Count -eq 2) "$hung"
Check 'FocusGuard is removed although it hangs' ($why -eq '' -and -not (Test-Path $program)) $why
Start-Sleep 10
Check 'no service and no program is left' (-not (Get-Service FocusGuard, FocusGuardGuard -ErrorAction SilentlyContinue) -and (Get-Ids).Count -eq 0) "$(Get-Ids)"

Check 'no copy of the settings is left' (-not (Test-Copies))
Check 'and Setup sees a PC without FocusGuard' ("$($type.GetMethod('DetectState', $all).Invoke($null, @()))" -eq 'Fresh')

# ---- Installing again asks for no old PIN
$firstPin = $pin
$pin = '7395'
$options = [Activator]::CreateInstance($assembly.GetType('FocusGuard.Setup.InstallOptions', $true), $all, $null, [object[]]($pin, $null, $false, $true, $null, $false, $false), $null)
$why = Invoke-Setup 'Install' @($options, $false)
Check 'it installs again with a new PIN' ($why -eq '' -and (Test-Running)) $why
Start-Sleep 30

# ---- A pause goes on when Windows starts the service again
function Get-ServiceId { [int](Get-CimInstance Win32_Service -Filter "Name='FocusGuard'").ProcessId }
$reply = Send-FocusGuard 'maintenance'
Check 'the pause opens the copies of the settings' ($reply.ok -and @(Get-OpenCopies).Count -eq 2) "open: $(Get-OpenCopies)"
$first = Get-ServiceId
& powershell.exe -NoProfile -Command "[Diagnostics.Process]::EnterDebugMode(); Stop-Process -Id $first -Force"
$second = 0
for ($i = 0; $i -lt 60 -and ($second -eq 0 -or $second -eq $first); $i++) { Start-Sleep 1; $second = Get-ServiceId }
Check 'Windows starts the service again' ($second -ne 0 -and $second -ne $first) "$first, then $second"
Start-Sleep 10
Check 'it is still paused' ($null -ne (Send-FocusGuard 'status').status.maintenanceUntil)
Check 'and the copies are still open' (@(Get-OpenCopies).Count -eq 2) "open: $(Get-OpenCopies)"
Send-FocusGuard 'endMaintenance' | Out-Null
Start-Sleep 3
Check 'they are locked when the pause ends' ((Test-Copies) -and @(Get-OpenCopies).Count -eq 0) "open: $(Get-OpenCopies)"

$why = Invoke-Setup 'Uninstall' @($firstPin, $false, $false)
Check 'the old PIN is refused' ($why -ne '' -and (Test-Running)) $why
$why = Invoke-Setup 'Uninstall' @($pin, $false, $false)
Check 'and the new one removes it' ($why -eq '' -and -not (Test-Path $program)) $why
$pin = $firstPin

# ---- The live version can't start Windows' own tools. Up to 0.9.5 it then pauses without an answer.
function Invoke-AsSystem([string] $script, [scriptblock] $done) {
    $action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument "-NoProfile -Command `"$script`""
    Register-ScheduledTask -TaskName 'FgAsSystem' -Action $action -User 'SYSTEM' -RunLevel Highest -Force | Out-Null
    Start-ScheduledTask -TaskName 'FgAsSystem'
    for ($i = 0; $i -lt 30 -and -not (& $done); $i++) { Start-Sleep 1 }
    Start-Sleep 2
    Unregister-ScheduledTask -TaskName 'FgAsSystem' -Confirm:$false
}
# Windows looks for a tool beside the program that starts it first, so these stop only FocusGuard. Its folder is locked: SYSTEM puts them there.
$tools = 'sc.exe', 'icacls.exe', 'schtasks.exe'
function Block-Tools {
    $script = ($tools | ForEach-Object { "Set-Content -LiteralPath '$program\$_' -Value 'not a program'" }) -join '; '
    $there = { @($tools | Where-Object { Test-Path "$program\$_" }).Count -eq 3 }
    Invoke-AsSystem $script $there
    return (& $there)
}
$live = 'C:\fglive'
Expand-Archive live/live.zip $live -Force
Push-Location $live
.\install.ps1 -Pin $pin -Harden
Pop-Location
Start-Sleep 60
$version = (Send-FocusGuard 'status').status.appVersion
Write-Host "Live version: $version"
function Test-Locked { "$(& "$env:windir\System32\sc.exe" sdshow FocusGuard)" -like '*(A;;CCLCSWLOCRRC;;;BA)*' }
function Test-FolderLocked([string] $folder) {
    $acl = Get-Acl $folder
    $admins = $acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier]) | Where-Object { $_.IdentityReference.Value -eq 'S-1-5-32-544' }
    return $acl.AreAccessRulesProtected -and -not ($admins | Where-Object { $_.FileSystemRights -band [Security.AccessControl.FileSystemRights]'WriteData, Delete, ChangePermissions, TakeOwnership' })
}
Check 'the live version has locked its services' (Test-Locked)
Check 'the tools are blocked for the live version' (Block-Tools)
if ([version]$version -le [version]'0.9.5') {
    $reply = Send-FocusGuard 'maintenance'
    Check 'the live version drops the request to pause' ($null -eq $reply) "$($reply | ConvertTo-Json -Compress -Depth 1)"
    Check 'and is paused all the same' ($null -ne (Send-FocusGuard 'status').status.maintenanceUntil)
    Send-FocusGuard 'endMaintenance' | Out-Null
    Start-Sleep 15
    $why = Invoke-Setup 'Uninstall' @($pin, $true, $false)
    Check 'a removal that can not go on says so' ($why -like '*choose Update*') $why
    Check 'and leaves nothing paused' ($null -eq (Send-FocusGuard 'status').status.maintenanceUntil -and (Test-Running))
}
if ([version]$version -le [version]'0.9.5') {
    $held = [IO.File]::Open("$program\FocusGuard.Tray.dll", 'Open', 'Read', 'Read')
    $why = Invoke-Setup 'Update' @($pin)
    $held.Dispose()
    Check 'with a file in use the old version stays' ($why -like '*from being replaced*' -and (Test-Running)) $why
    Check 'and Setup locks its services again' (Test-Locked)
}
$why = Invoke-Setup 'Update' @($pin)
Check 'Setup updates it although its tools are blocked' ($why -eq '' -and (Test-Running)) $why
Start-Sleep 30
$status = (Send-FocusGuard 'status').status
Check 'the new version runs, and is not paused' ($status.appVersion -eq (Get-Item "$program\FocusGuard.Service.exe").VersionInfo.ProductVersion.Split('+')[0] -and $null -eq $status.maintenanceUntil) "$($status.appVersion), paused until $($status.maintenanceUntil)"
Check 'its services are locked, with its tools blocked' (Test-Locked)
Check 'and so is its program folder' (Test-FolderLocked $program) "$((Get-Acl $program).Sddl)"
Check 'no task of Setup''s is left' (-not (Get-ScheduledTask -TaskName 'FocusGuard Setup' -ErrorAction SilentlyContinue))

# ---- This version, with its tools blocked, pauses and answers by itself
Check 'the tools are blocked for this version' (Block-Tools)
$why = Invoke-Setup 'Update' @($pin)
Check 'this version pauses without help' ($why -eq '' -and (Test-Running) -and -not ($said -like '*Setup is doing that*')) $why
Start-Sleep 30
Check 'and locks everything again' ((Test-Locked) -and (Test-FolderLocked $program) -and (Test-FolderLocked "$env:ProgramData\FocusGuard")) "$((Get-Acl $program).Sddl) $((Get-Acl "$env:ProgramData\FocusGuard").Sddl)"
$tray = (Get-Acl "$env:ProgramData\FocusGuard\tray").GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])
Check 'users can read the tray folder' (@($tray | Where-Object { $_.IdentityReference.Value -eq 'S-1-5-32-545' }).Count -eq 1)
$phone = $true
try { Get-ChildItem "$env:ProgramData\FocusGuard\phone" -ErrorAction Stop | Out-Null } catch [UnauthorizedAccessException] { $phone = $false }
Check 'and administrators can not open the phone keys' (-not $phone)
Block-Tools | Out-Null
# FocusGuard starts one of the tools every five minutes, and says so the second time.
$told = $null
for ($i = 0; $i -lt 52 -and -not $told; $i++) { Start-Sleep 15; $told = Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'FocusGuard.Service' } -ErrorAction SilentlyContinue | Where-Object Message -like "*can't start Windows tools*" | Select-Object -First 1 }
Check 'and the parent is told that something blocks them' ($null -ne $told)
$why = Invoke-Setup 'Uninstall' @($pin, $false, $false)
Check 'it can be removed with its tools blocked' ($why -eq '' -and -not (Test-Path $program)) $why

# What Windows says about the services, to tell who ended them.
Get-WinEvent -FilterHashtable @{ LogName = 'System'; ProviderName = 'Service Control Manager'; Id = 7000, 7009, 7011, 7031, 7034 } -ErrorAction SilentlyContinue |
    Where-Object Message -like '*FocusGuard*' | Sort-Object TimeCreated | ForEach-Object { Write-Host "EVENT $($_.TimeCreated.ToString('HH:mm:ss')) $($_.Id) $(($_.Message -split "`n")[0])" }

if ($failures) { Write-Host "$($failures.Count) check(s) failed: $($failures -join '; ')"; exit 1 }
Write-Host 'All checks passed.'
