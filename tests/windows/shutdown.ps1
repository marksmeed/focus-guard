<#
.SYNOPSIS
  Runs inside a virtual Windows PC (see .github/workflows/shutdown.yml): installs FocusGuard, then restarts Windows and turns it
  off again and again, in each of the ways Windows has. The made-up relay outside notes whether FocusGuard said goodbye.
.PARAMETER Install
  The first run, by Windows' setup. The later ones are a task of Windows itself.
#>
param([switch] $Install)

$relay = 'http://172.17.0.1:8080/api/relay.php'
$state = 'C:\OEM\round.txt'
function Note([string] $text) {
    foreach ($i in 1..10) {
        try { Invoke-RestMethod $relay -Method Post -Body (@{ op = "note $text" } | ConvertTo-Json) -TimeoutSec 5 | Out-Null; return } catch { Start-Sleep 2 }
    }
}

if ($Install) {
    Note 'installing'
    try {
        [Environment]::SetEnvironmentVariable('FOCUSGUARD_RELAY', $relay, 'Machine')
        # Fast startup, as Windows has it by itself.
        powercfg /hibernate on
        reg add 'HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Power' /v HiberbootEnabled /t REG_DWORD /d 1 /f | Out-Null
        Note "sleep states: $((powercfg /a) -join ' ')"
        # So that a round's services see the variable: services read it when Windows starts.
        & C:\OEM\FocusGuard\install.ps1 -Pin 4821 -EnforceUser $env:USERNAME *>&1 | Out-File C:\OEM\install.log
        Start-Sleep 5
        Stop-Service FocusGuardGuard, FocusGuard -Force
        # FocusGuard keeps the phones where only Windows itself can write.
        schtasks /create /tn FgPhones /tr 'cmd /c copy /y C:\OEM\phones.json C:\ProgramData\FocusGuard\phone\phones.json' /sc once /st 00:00 /ru SYSTEM /f | Out-Null
        schtasks /run /tn FgPhones | Out-Null
        Start-Sleep 5
        Set-Content $state 0
        schtasks /create /tn FgRounds /tr 'powershell -NoProfile -ExecutionPolicy Bypass -File C:\OEM\shutdown.ps1' /sc onstart /ru SYSTEM /f | Out-Null
        Note 'installed'
        shutdown /r /t 0
    }
    catch { Note "install failed: $_ $(Get-Content C:\OEM\install.log -Tail 5)" }
    return
}

# The third value: the network goes as soon as the person's programs are closed, as Wi-Fi can (1), or was gone already (-1).
$ways = @(@('restart', '/r /f /t 0'), @('fast', '/s /hybrid /f /t 0'), @('fast-offline', '/s /hybrid /f /t 0', 1), @('hibernate', '/h'), @('off-offline', '/s /f /t 0', 1), @('off', '/s /f /t 0'), @('no-network', '/s /f /t 0', -1))
while ($true) {
    $round = [int](Get-Content $state)
    foreach ($i in 1..60) { if ((Get-Service FocusGuard).Status -eq 'Running') { break }; Start-Sleep 2 }
    Note "back $round, $(Get-Content C:\OEM\off.log -ErrorAction SilentlyContinue)"
    Note "unclean $(@(Select-String -Path C:\ProgramData\FocusGuard\activity.jsonl -Pattern 'without closing properly').Count)"
    if ($round -le 1) { Note "$((powercfg /a) -join ' ' -replace '\s+', ' ') $((reg query 'HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Power') -join ' ' -replace '\s+', ' ')" }
    # What Windows and FocusGuard wrote around the last time it went off.
    foreach ($query in @{ LogName = 'System'; Id = 1074, 109, 42, 107, 6006, 6005, 187, 27, 29, 41, 7031, 7034, 7043 }, @{ LogName = 'Application'; ProviderName = 'FocusGuard.Service' }) {
        $query.StartTime = (Get-Date).AddMinutes(-4)
        Get-WinEvent -FilterHashtable $query -ErrorAction SilentlyContinue | Sort-Object TimeCreated | Select-Object -Last 14 | ForEach-Object {
            $text = $_.Message -replace '\s+', ' '
            Note "  $($_.TimeCreated.ToUniversalTime().ToString('HH:mm:ss.fff')) $($_.ProviderName) $($_.Id): $($text.Substring(0, [Math]::Min(300, $text.Length)))"
        }
    }
    Note "tray: $(@(Get-Process FocusGuard.Tray -ErrorAction SilentlyContinue).Count), signed in: $((Get-CimInstance Win32_ComputerSystem).UserName)"
    if ($round -ge $ways.Count) { Note 'finished'; return }
    Start-Sleep 45
    Set-Content $state ($round + 1)
    Note "going $($ways[$round][0])"
    # In the session of the person who is signed in, as from the Start menu.
    schtasks /create /tn FgOff /tr "cmd /c shutdown $($ways[$round][1]) > C:\OEM\off.log 2>&1" /sc once /st 00:00 /ru (Get-CimInstance Win32_ComputerSystem).UserName /it /f | Out-Null
    if ($null -ne $ways[$round][2] -and $ways[$round][2] -lt 0) { # An empty one counts as below 0 otherwise.
        ipconfig /release | Out-Null; Start-Sleep 3 }
    $began = Get-Date
    schtasks /run /tn FgOff | Out-Null
    if ($ways[$round][2] -gt 0) {
        while ((Get-Process FocusGuard.Tray -ErrorAction SilentlyContinue) -and (Get-Date) -lt $began.AddSeconds(20)) { Start-Sleep -Milliseconds 50 }
        ipconfig /release | Out-Null
    }
    # With fast startup this program sleeps too, and carries on here.
    Start-Sleep 100
    if ($ways[$round][2]) { ipconfig /renew | Out-Null }
}
