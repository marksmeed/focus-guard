# Installs FocusGuard on a throwaway Windows machine (the CI runner) and checks the parts that can only be
# checked on real Windows: services start, the data folder and settings copy are locked down, signatures are
# read, Chrome is recognised, and uninstall cleans up. Blocking stays off (setup mode), so nothing is closed.
$ErrorActionPreference = 'Stop'
$failures = @()
function Check([string] $name, [bool] $ok, [string] $detail = '') {
    if ($ok) { Write-Host "PASS  $name" } else { Write-Host "FAIL  $name $detail"; $script:failures += $name }
}

$out = Resolve-Path 'out/FocusGuard'
Push-Location $out
.\install.ps1 -Pin 4821
Pop-Location
Start-Sleep -Seconds 25

foreach ($name in 'FocusGuard', 'FocusGuardGuard') {
    $svc = Get-Service $name -ErrorAction SilentlyContinue
    Check "service $name running" ($svc -and $svc.Status -eq 'Running') "$($svc.Status)"
}

$data = Join-Path $env:ProgramData 'FocusGuard'
$acl = (Get-Acl $data).Access | ForEach-Object { $_.IdentityReference.Translate([Security.Principal.SecurityIdentifier]).Value }
Check 'data folder: no Users entry' (-not ($acl -contains 'S-1-5-32-545')) ($acl -join ',')
Check 'data folder: SYSTEM entry' ($acl -contains 'S-1-5-18')
$configAcl = (Get-Acl (Join-Path $data 'config.json')).Access | ForEach-Object { $_.IdentityReference.Translate([Security.Principal.SecurityIdentifier]).Value }
Check 'config.json: no Users entry' (-not ($configAcl -contains 'S-1-5-32-545')) ($configAcl -join ',')
$trayAcl = (Get-Acl (Join-Path $data 'tray')).Access | ForEach-Object { $_.IdentityReference.Translate([Security.Principal.SecurityIdentifier]).Value }
Check 'tray folder: Users can read' ($trayAcl -contains 'S-1-5-32-545')

$vault = Get-ItemProperty 'HKLM:\SOFTWARE\FocusGuard\Settings' -Name Config -ErrorAction SilentlyContinue
Check 'protected settings copy exists' ($null -ne $vault)
foreach ($mode in 'Minimal', 'Network') {
    Check "Safe Mode entry ($mode)" (Test-Path "HKLM:\SYSTEM\CurrentControlSet\Control\SafeBoot\$mode\FocusGuard")
}

$service = Join-Path $env:ProgramFiles 'FocusGuard\FocusGuard.Service.exe'
$chrome = @("$env:ProgramFiles\Google\Chrome\Application\chrome.exe", "${env:ProgramFiles(x86)}\Google\Chrome\Application\chrome.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if ($chrome) {
    $result = & $service check-app $chrome
    Write-Host ($result -join ' | ')
    Check 'real Chrome is Chrome' ($result -contains 'rule=chrome') ($result -join ' ')
    Check 'Chrome signature read' (($result | Where-Object { $_ -like 'publisher=*Google*' }).Count -gt 0)
    $fake = 'C:\fgtest\Google\Chrome\Application'
    New-Item -ItemType Directory -Force $fake | Out-Null
    Copy-Item (Join-Path $env:WINDIR 'System32\notepad.exe') (Join-Path $fake 'chrome.exe')
    $result = & $service check-app (Join-Path $fake 'chrome.exe')
    Check 'look-alike Chrome is not Chrome' ($result -contains 'rule=(none)') ($result -join ' ')
} else { Write-Host 'SKIP  Chrome is not installed on this machine' }
$result = & $service check-app (Join-Path $env:WINDIR 'explorer.exe')
Check 'explorer is exempt' ($result -contains 'essential=True') ($result -join ' ')
$result = & $service check-app (Join-Path $env:WINDIR 'System32\mshta.exe')
Check 'mshta is not exempt' ($result -contains 'essential=False') ($result -join ' ')

# A frozen or ended service comes back.
$before = (Get-Service FocusGuard).Status
Get-Process FocusGuard.Service | Where-Object { $_.SessionId -eq 0 } | Select-Object -First 1 | Stop-Process -Force
Start-Sleep -Seconds 15
Check 'services come back after End task' (((Get-Service FocusGuard).Status -eq 'Running') -and ((Get-Service FocusGuardGuard).Status -eq 'Running'))

# The service log must have no unhandled errors.
$errors = Get-WinEvent -FilterHashtable @{ LogName = 'Application'; Level = 1, 2; StartTime = (Get-Date).AddMinutes(-10) } -ErrorAction SilentlyContinue |
    Where-Object { $_.ProviderName -like '*FocusGuard*' -or $_.Message -like '*FocusGuard*' }
foreach ($e in $errors) { Write-Host "EVENT $($e.ProviderName): $($e.Message)" }
Check 'no FocusGuard errors in the event log' (-not $errors)

Push-Location $out
.\uninstall.ps1 -Pin 4821
Pop-Location
Check 'services removed' (-not (Get-Service FocusGuard -ErrorAction SilentlyContinue))
Check 'settings copy removed' (-not (Test-Path 'HKLM:\SOFTWARE\FocusGuard'))

if ($failures.Count -gt 0) { Write-Host "$($failures.Count) check(s) failed: $($failures -join ', ')"; exit 1 }
Write-Host 'All Windows checks passed.'
