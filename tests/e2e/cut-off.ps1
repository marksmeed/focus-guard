<#
.SYNOPSIS
  Checks on real Windows, with the installed services, the warnings a parent gets when FocusGuard couldn't get online and
  when its main service can't start. The relay and the phone are made up (fake-relay.mjs).
.PARAMETER Build
  Folder with the published service (built with DEBUG), tray and install.ps1.
.PARAMETER Hang
  The main service starts and never gets ready, in place of ending at once. Windows then waits for it each time.
#>
param([Parameter(Mandatory)] [string] $Build, [switch] $Hang)

$ErrorActionPreference = 'Stop'
$temp = Join-Path $env:RUNNER_TEMP 'cut-off'
New-Item -ItemType Directory -Force $temp | Out-Null
$fake = Join-Path $PSScriptRoot 'fake-relay.mjs'
$noStart = Join-Path $temp 'no-start'
$service = Join-Path $env:ProgramFiles 'FocusGuard\FocusGuard.Service.exe'
$failures = @()
$began = Get-Date
function Alerts { if (Test-Path "$temp\alerts.jsonl") { @(Get-Content "$temp\alerts.jsonl" -Encoding utf8 | ForEach-Object { $_ | ConvertFrom-Json }) } }
function Check([string] $name, [int] $seconds, [scriptblock] $test) {
    $until = (Get-Date).AddSeconds($seconds)
    do { if (& $test) { Write-Host "PASS  $name"; return }; Start-Sleep 1 } while ((Get-Date) -lt $until)
    Write-Host "FAIL  $name. Alerts: $(Alerts | ConvertTo-Json -Compress)"; $script:failures += $name
    Write-Trail
}
# Where it stopped: what both services wrote in Windows' log, and what the made-up relay was asked.
function Write-Trail {
    Write-Host "TRAIL relay $(if ($relay.HasExited) { "ended at $($relay.ExitTime.ToString('HH:mm:ss')) with $($relay.ExitCode)" } else { 'still runs' })"
    Get-Content "$temp\relay.log", "$temp\relay-errors.log" -Tail 40 -ErrorAction SilentlyContinue | ForEach-Object { Write-Host "TRAIL $_" }
    Get-CimInstance Win32_Service -Filter "Name like 'FocusGuard%'" | ForEach-Object { Write-Host "TRAIL $($_.Name) is $($_.State), process $($_.ProcessId), since $((Get-Process -Id $_.ProcessId -ErrorAction SilentlyContinue).StartTime)" }
    Get-WinEvent -FilterHashtable @{ LogName = 'System'; ProviderName = 'Service Control Manager'; Level = 1, 2, 3; StartTime = $began } -ErrorAction SilentlyContinue | Where-Object Message -like '*FocusGuard*' |
        Sort-Object TimeCreated | Group-Object Id | ForEach-Object { Write-Host "TRAIL $($_.Group[0].TimeCreated.ToString('HH:mm:ss')) to $($_.Group[-1].TimeCreated.ToString('HH:mm:ss')), $($_.Count) times: $($_.Group[-1].Message -replace '\s+', ' ')" }
    Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'FocusGuard.Service'; StartTime = $began } -ErrorAction SilentlyContinue |
        Sort-Object TimeCreated | Group-Object { ($_.Message -replace '\s+', ' ').Substring(0, [Math]::Min(500, ($_.Message -replace '\s+', ' ').Length)) } |
        ForEach-Object { Write-Host "TRAIL $($_.Group[0].TimeCreated.ToString('HH:mm:ss')) to $($_.Group[-1].TimeCreated.ToString('HH:mm:ss')), $($_.Count) times: $($_.Name)" }
}
function ProcessOf([string] $service) { (Get-CimInstance Win32_Service -Filter "Name='$service'").ProcessId }
# FocusGuard keeps the phones where only Windows itself can write.
function AsSystem([string] $command) {
    schtasks /create /tn FgTest /tr "cmd /c $command" /sc once /st 00:00 /ru SYSTEM /f | Out-Null
    schtasks /run /tn FgTest | Out-Null
    foreach ($i in 1..20) { Start-Sleep 1; if ((schtasks /query /tn FgTest /fo csv | ConvertFrom-Csv).Status -eq 'Ready') { break } }
    schtasks /delete /tn FgTest /f | Out-Null
}

foreach ($set in @{ FOCUSGUARD_RELAY = 'http://localhost:8080/api/relay.php'; FOCUSGUARD_TEST_NO_START = $noStart }.GetEnumerator()) { [Environment]::SetEnvironmentVariable($set.Key, $set.Value, 'Machine') }
& (Join-Path $Build 'install.ps1') -Pin 4821 -EnforceUser $env:USERNAME
Start-Sleep 5
Stop-Service FocusGuardGuard, FocusGuard -Force
$phones = Join-Path $env:ProgramData 'FocusGuard\phone\phones.json'
& node $fake seed $temp
AsSystem "copy /y $temp\phones.json $phones"

# ---- Online, but the relay doesn't answer. A firewall rule about FocusGuard was added, for a port nothing uses.
New-NetFirewallRule -DisplayName 'fg cut off' -Direction Outbound -Program $service -Action Block -Protocol TCP -RemotePort 9 | Out-Null
Write-Host "NOTE  $((& $service why-stopped) -join ' ')"
Start-Service FocusGuard
Start-Service FocusGuardGuard
Start-Sleep 60
$relay = Start-Process node -ArgumentList $fake, 'run', $temp -PassThru -WindowStyle Hidden -RedirectStandardOutput "$temp\relay.log" -RedirectStandardError "$temp\relay-errors.log"
$null = $relay.Handle # Or its exit code can't be read later.
try {
    Check 'Once back online, the phone hears that FocusGuard was cut off, and why' 180 { Alerts | Where-Object { $_.body -like "This PC was online, but FocusCollie couldn't reach*firewall rule*" } }

    # ---- The main service can't start
    Set-Content $noStart $(if ($Hang) { 'hang' } else { 'end' })
    $guard = ProcessOf 'FocusGuardGuard'
    Stop-Process -Id (ProcessOf 'FocusGuard') -Force
    $ended = Get-Date
    Check 'The guard service tells the phone that the main service can''t start' 240 { Alerts | Where-Object { $_.body -like "FocusCollie's main service can't start*" } }
    # The health check looks every minute, and ends a service at its second look without a sign of life.
    Start-Sleep ([Math]::Max(0, 190 - ((Get-Date) - $ended).TotalSeconds))
    Check 'The guard service itself keeps running meanwhile' 0 { (ProcessOf 'FocusGuardGuard') -eq $guard }
    Check 'and tells it once' 0 { @(Alerts | Where-Object { $_.body -like "FocusCollie's main service can't start*" }).Count -eq 1 }
    Remove-Item $noStart
    Check 'The main service comes back by itself' $(if ($Hang) { 180 } else { 60 }) { (Get-Service FocusGuard).Status -eq 'Running' }
    Alerts | ForEach-Object { Write-Host "ALERT $($_.title): $($_.body)" }
}
finally {
    Stop-Process -Id $relay.Id -Force -ErrorAction SilentlyContinue
    Remove-NetFirewallRule -DisplayName 'fg cut off' -ErrorAction SilentlyContinue
}
if ($failures.Count) { exit 1 }
