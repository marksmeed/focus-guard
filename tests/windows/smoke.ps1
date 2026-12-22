# Installs FocusGuard on a throwaway Windows machine (the CI runner) and checks the parts that can only be
# checked on real Windows: services start, the data folder and settings copy are locked down, signatures are
# read, Chrome is recognised, and uninstall cleans up. Blocking stays off (setup mode), so nothing is closed.
$ErrorActionPreference = 'Stop'
$failures = @()
function Check([string] $name, [bool] $ok, [string] $detail = '') {
    if ($ok) { Write-Host "PASS  $name" } else { Write-Host "FAIL  $name $detail"; $script:failures += $name }
}

function Send-FocusGuard([hashtable] $request) {
    $pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', 'FocusGuard', [System.IO.Pipes.PipeDirection]::InOut)
    $pipe.Connect(5000)
    try {
        $writer = New-Object System.IO.StreamWriter($pipe); $writer.AutoFlush = $true
        $reader = New-Object System.IO.StreamReader($pipe)
        $writer.WriteLine(($request | ConvertTo-Json -Compress))
        return $reader.ReadLine() | ConvertFrom-Json
    } finally { $pipe.Dispose() }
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

# Programs outside the Windows folder that Windows needs, as they really are on this machine.
$webview = Get-ChildItem "${env:ProgramFiles(x86)}\Microsoft\EdgeWebView\Application\*\msedgewebview2.exe" -ErrorAction SilentlyContinue | Select-Object -First 1
if ($webview) {
    $result = & $service check-app $webview.FullName
    Check 'WebView2 is left open' ($result -contains 'helper=True') ($result -join ' ')
    $fake = "${env:ProgramFiles(x86)}\Microsoft\EdgeWebView\Application\fgtest.exe"
    Copy-Item "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe" $fake
    $result = & $service check-app $fake
    Check 'Edge copied into its folder is not' ($result -contains 'helper=False') ($result -join ' ')
    Remove-Item $fake
} else { Write-Host 'SKIP  WebView2 is not installed on this machine' }
$updater = "${env:ProgramFiles(x86)}\Microsoft\EdgeUpdate\MicrosoftEdgeUpdate.exe"
if (Test-Path $updater) {
    $result = & $service check-app $updater
    Check 'Edge updater is left open' ($result -contains 'helper=True') ($result -join ' ')
}
# Who owns the programs in WindowsApps: FocusGuard warns about ones a person put there.
Get-ChildItem "$env:ProgramFiles\WindowsApps\*\*.exe" -ErrorAction SilentlyContinue | Select-Object -First 15 |
    ForEach-Object { Write-Host "OWNER $((Get-Acl $_.FullName).Owner)  $($_.FullName)" }

$reply = Send-FocusGuard @{ command = 'makeReport' }
Check 'report needs the PIN' (-not $reply.ok)
$reply = Send-FocusGuard @{ command = 'makeReport'; pin = '4821' }
Check 'report made' ($reply.ok -and $reply.report -like 'FocusGuard *') "$($reply.error)"

# Leaving maintenance must not look like a frozen service: the same processes keep running and nothing is alerted.
$ids = (Get-Process FocusGuard.Service | Where-Object { $_.SessionId -eq 0 } | Sort-Object Id).Id -join ','
$alerts = (Send-FocusGuard @{ command = 'status' }).status.alertsToday
$reply = Send-FocusGuard @{ command = 'maintenance'; pin = '4821'; minutes = 10 }
Check 'maintenance accepted' ([bool]$reply.ok) "$($reply.error)"
Start-Sleep -Seconds 90
$reply = Send-FocusGuard @{ command = 'endMaintenance'; pin = '4821' }
Check 'maintenance ended' ([bool]$reply.ok) "$($reply.error)"
Start-Sleep -Seconds 60
$after = (Get-Process FocusGuard.Service | Where-Object { $_.SessionId -eq 0 } | Sort-Object Id).Id -join ','
Check 'same services after maintenance' ($ids -eq $after) "before $ids, after $after"
$alertsAfter = (Send-FocusGuard @{ command = 'status' }).status.alertsToday
Check 'no alerts after maintenance' ($alertsAfter -eq $alerts) "before $alerts, after $alertsAfter"

# The protected settings copy is put back if it is removed.
Remove-Item -Recurse -Force 'HKLM:\SOFTWARE\FocusGuard\Settings' -ErrorAction SilentlyContinue
Start-Sleep -Seconds 40
Check 'protected copy put back' ($null -ne (Get-ItemProperty 'HKLM:\SOFTWARE\FocusGuard\Settings' -Name Config -ErrorAction SilentlyContinue))

# A frozen or ended service comes back.
$before = (Get-Service FocusGuard).Status
Get-Process FocusGuard.Service | Where-Object { $_.SessionId -eq 0 } | Select-Object -First 1 | Stop-Process -Force
Start-Sleep -Seconds 15
Check 'services come back after End task' (((Get-Service FocusGuard).Status -eq 'Running') -and ((Get-Service FocusGuardGuard).Status -eq 'Running'))

# The service log must have no unhandled errors.
$errors = Get-WinEvent -FilterHashtable @{ LogName = 'Application'; Level = 1, 2; StartTime = (Get-Date).AddMinutes(-10) } -ErrorAction SilentlyContinue |
    Where-Object { $_.ProviderName -like '*FocusGuard*' -or $_.Message -like '*FocusGuard*' }
foreach ($e in $errors) { Write-Host "EVENT $($e.ProviderName): $($e.Message)" }
# Warnings are shown but don't fail the run (for example what the hosting sent when a signature check failed).
Get-WinEvent -FilterHashtable @{ LogName = 'Application'; Level = 3; StartTime = (Get-Date).AddMinutes(-10) } -ErrorAction SilentlyContinue |
    Where-Object { $_.ProviderName -like '*FocusGuard*' } | ForEach-Object { Write-Host "WARNING $($_.Message)" }
Check 'no FocusGuard errors in the event log' (-not $errors)

Push-Location $out
.\uninstall.ps1 -Pin 4821
Pop-Location
Check 'services removed' (-not (Get-Service FocusGuard -ErrorAction SilentlyContinue))
Check 'settings copy removed' (-not (Test-Path 'HKLM:\SOFTWARE\FocusGuard'))
Check 'Safe Mode entries removed' (-not (Test-Path 'HKLM:\SYSTEM\CurrentControlSet\Control\SafeBoot\Minimal\FocusGuard'))

if ($failures.Count -gt 0) { Write-Host "$($failures.Count) check(s) failed: $($failures -join ', ')"; exit 1 }
Write-Host 'All Windows checks passed.'
