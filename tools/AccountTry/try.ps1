<#
  Tries FocusGuard's account changes on this PC with made-up accounts, and removes them again. FocusGuard itself isn't
  touched, and no account that is on the PC already is changed. Needs AccountTry.exe beside it. Asks for administrator
  rights by itself, and writes account-try-result.txt beside this script.
#>
param([switch] $NoPause)
$ErrorActionPreference = 'Stop'
$me = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
if (-not $me.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Start-Process powershell.exe "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`"" -Verb RunAs
    return
}
$result = Join-Path $PSScriptRoot 'account-try-result.txt'
# Where only an administrator can change it, because Windows runs it with full rights, as it does FocusGuard's service.
$folder = Join-Path $env:ProgramFiles 'FgAccountTry'
$out = Join-Path $folder 'result.txt'
$task = 'FgAccountTry'
function Run([string] $more) {
    $action = New-ScheduledTaskAction -Execute "$folder\AccountTry.exe" -Argument "`"$out`" $more"
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Minutes 5)
    Register-ScheduledTask $task -Action $action -Settings $settings -User 'S-1-5-18' -RunLevel Highest -Force | Out-Null
    Start-ScheduledTask $task
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do { Start-Sleep 1 } while ((Get-ScheduledTask $task).State -ne 'Ready' -and $clock.Elapsed.TotalMinutes -lt 5)
    $code = (Get-ScheduledTaskInfo $task).LastTaskResult
    Unregister-ScheduledTask $task -Confirm:$false
    $code
}
$os = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
$lines = @("$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')  $($os.EditionID) build $($os.CurrentBuildNumber), ESET running: $([bool](Get-Process ekrn -ErrorAction SilentlyContinue))")
$had = @(Get-LocalUser | ForEach-Object { "$($_.Name) $($_.Enabled)" })
$code = $null
try {
    if (Test-Path $folder) { Remove-Item $folder -Recurse -Force }
    New-Item -ItemType Directory $folder | Out-Null
    Copy-Item (Join-Path $PSScriptRoot 'AccountTry.exe') $folder
    $code = Run ''
}
catch { $lines += "FAIL  $($_.Exception.Message)" }
finally {
    # In case something stopped it halfway. A code of 2 means that somebody else has an account with one of the names.
    if ($code -ne 2 -and (Get-LocalUser | Where-Object Name -like 'FgTry*')) { $null = Run 'cleanup' }
    if (Test-Path $out) { $lines += Get-Content $out }
    Remove-Item $folder -Recurse -Force -ErrorAction SilentlyContinue
}
$changed = Compare-Object $had @(Get-LocalUser | ForEach-Object { "$($_.Name) $($_.Enabled)" })
$lines += "Accounts the same as before: $(-not $changed)", "Exit code: $code"
$lines | Set-Content $result -Encoding utf8
$lines | Write-Host
if (-not $NoPause) { Read-Host 'Done. Press Enter to close' }
