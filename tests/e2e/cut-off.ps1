<#
.SYNOPSIS
  Checks on real Windows, with the installed services, the warnings a parent gets when FocusGuard couldn't get online and
  when its main service can't start. The relay and the phone are made up (fake-relay.mjs).
.PARAMETER Build
  Folder with the published service (built with DEBUG), tray and install.ps1.
#>
param([Parameter(Mandatory)] [string] $Build)

$ErrorActionPreference = 'Stop'
$temp = Join-Path $env:RUNNER_TEMP 'cut-off'
New-Item -ItemType Directory -Force $temp | Out-Null
$fake = Join-Path $PSScriptRoot 'fake-relay.mjs'
$noStart = Join-Path $temp 'no-start'
$service = Join-Path $env:ProgramFiles 'FocusGuard\FocusGuard.Service.exe'
$failures = @()
function Alerts { if (Test-Path "$temp\alerts.jsonl") { @(Get-Content "$temp\alerts.jsonl" -Encoding utf8 | ForEach-Object { $_ | ConvertFrom-Json }) } }
function Check([string] $name, [int] $seconds, [scriptblock] $test) {
    $until = (Get-Date).AddSeconds($seconds)
    do { if (& $test) { Write-Host "PASS  $name"; return }; Start-Sleep 1 } while ((Get-Date) -lt $until)
    Write-Host "FAIL  $name. Alerts: $(Alerts | ConvertTo-Json -Compress)"; $script:failures += $name
}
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
$relay = Start-Process node -ArgumentList $fake, 'run', $temp -PassThru -WindowStyle Hidden
try {
    Check 'Once back online, the phone hears that FocusGuard was cut off, and why' 180 { Alerts | Where-Object { $_.body -like "This PC was online, but FocusGuard couldn't reach*firewall rule*" } }

    # ---- The main service can't start
    Set-Content $noStart '1'
    $main = (Get-CimInstance Win32_Service -Filter "Name='FocusGuard'").ProcessId
    Stop-Process -Id $main -Force
    Check 'The guard service tells the phone that the main service can''t start' 240 { Alerts | Where-Object { $_.body -like "FocusGuard's main service can't start*" } }
    Remove-Item $noStart
    Check 'The main service comes back by itself' 60 { (Get-Service FocusGuard).Status -eq 'Running' }
    Alerts | ForEach-Object { Write-Host "ALERT $($_.title): $($_.body)" }
}
finally {
    Stop-Process -Id $relay.Id -Force -ErrorAction SilentlyContinue
    Remove-NetFirewallRule -DisplayName 'fg cut off' -ErrorAction SilentlyContinue
}
if ($failures.Count) { exit 1 }
