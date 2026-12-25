# Checks what Setup does when a file is in use or FocusGuard hangs, on a throwaway Windows machine (the CI runner).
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
$why = Invoke-Setup 'Update' @($pin) 'Stopping FocusGuard'
Check 'both services hung for the update' (@($hung -like '*: 0').Count -eq 2) "$hung"
Check 'the update installs although FocusGuard hangs' ($why -eq '' -and (Test-Running)) $why
Check 'Setup ended what hung' (@($said -like '*so Setup ended it*').Count -ge 1)
$took = [int]((Get-Date) - $began).TotalSeconds
Check 'and in a few minutes, well inside the pause' ($took -lt 240) "$took s"
$after = Get-Ids
Check 'nothing that hung is left' ($after.Count -eq 2 -and -not ($after | Where-Object { $_ -in $before })) "before $before, after $after"
Start-Sleep 60

# ---- Removing while both services hang
$why = Invoke-Setup 'Uninstall' @($pin, $false) 'Stopping and removing'
Check 'both services hung for the removal' (@($hung -like '*: 0').Count -eq 2) "$hung"
Check 'FocusGuard is removed although it hangs' ($why -eq '' -and -not (Test-Path $program)) $why
Start-Sleep 10
Check 'no service and no program is left' (-not (Get-Service FocusGuard, FocusGuardGuard -ErrorAction SilentlyContinue) -and (Get-Ids).Count -eq 0) "$(Get-Ids)"

# What Windows says about the services, to tell who ended them.
Get-WinEvent -FilterHashtable @{ LogName = 'System'; ProviderName = 'Service Control Manager'; Id = 7000, 7009, 7011, 7031, 7034 } -ErrorAction SilentlyContinue |
    Where-Object Message -like '*FocusGuard*' | Sort-Object TimeCreated | ForEach-Object { Write-Host "EVENT $($_.TimeCreated.ToString('HH:mm:ss')) $($_.Id) $(($_.Message -split "`n")[0])" }

if ($failures) { Write-Host "$($failures.Count) check(s) failed: $($failures -join '; ')"; exit 1 }
Write-Host 'All checks passed.'
