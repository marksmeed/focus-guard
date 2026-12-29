# A fresh install that skips learning, as Setup does it: blocking starts once the running programs have been checked.
# Run on its own, after the other Windows checks: blocking is on here, and if it closes one of GitHub's own programs
# the runner can stop answering, which shows as this step never finishing rather than as a lost log for everything.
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
        $writer.WriteLine(($request | ConvertTo-Json -Compress -Depth 5))
        # A reply that never comes fails here, with the command named, rather than holding the job until GitHub stops it.
        $line = $reader.ReadLineAsync()
        if (-not $line.Wait(180000)) { throw "No reply from FocusGuard to $($request.command) within 3 minutes" }
        return $line.Result | ConvertFrom-Json
    } finally { $pipe.Dispose() }
}


$out = Resolve-Path 'out/FocusGuard'
$data = Join-Path $env:ProgramData 'FocusGuard'
$scan = Join-Path $env:ProgramFiles 'FgScan'
$shell = (Get-Process -Id $PID).Path

Check 'skipping learning: nothing left from earlier steps' (-not (Test-Path $data) -and -not (Test-Path 'HKLM:\SOFTWARE\FocusGuard') -and -not (Test-Path 'HKLM:\SOFTWARE\FocusGuardRecovery') -and -not (Get-ScheduledTask -TaskName 'FocusGuard Startup Check' -ErrorAction SilentlyContinue)) "data $(Test-Path $data), settings $(Test-Path 'HKLM:\SOFTWARE\FocusGuard'), copy $(Test-Path 'HKLM:\SOFTWARE\FocusGuardRecovery')"
New-Item -ItemType Directory -Force $scan | Out-Null
foreach ($name in 'kept', 'late') { Copy-Item (Join-Path $env:WINDIR 'System32\ping.exe') "$scan\$name.exe" }
$kept = Start-Process "$scan\kept.exe" -ArgumentList '-n 900 127.0.0.1' -PassThru -WindowStyle Hidden
'4821' | & "$out\FocusGuard.Service.exe" configure --pin - --enabled --send-unknown no
Check 'skipping learning: Setup writes the settings' ($LASTEXITCODE -eq 0) "exit $LASTEXITCODE"
# This script's own PowerShell and GitHub's programs are allowed from the start: closing one would end the whole job.
# Read through CIM, which also gives the file and folder of programs running as SYSTEM, such as GitHub's own agent.
$running = @(Get-CimInstance Win32_Process | Where-Object { $_.Name -notin 'kept.exe', 'late.exe' })
$needed = @($running | ForEach-Object { $_.Name }) + @(Get-Process | ForEach-Object { "$($_.Name).exe" } | Where-Object { $_ -notin 'kept.exe', 'late.exe' }) +
    'Runner.Worker.exe', 'Runner.Listener.exe', 'node.exe', 'git.exe', 'bash.exe', 'cmd.exe', 'conhost.exe', (Split-Path $shell -Leaf) | Sort-Object -Unique
# And every folder they run from, so a helper the test machine starts later from the same place stays open too.
$folders = @($running | Where-Object ExecutablePath | ForEach-Object { Split-Path $_.ExecutablePath -Parent } | Where-Object { -not "$scan\".StartsWith("$_\", [StringComparison]::OrdinalIgnoreCase) }) | Sort-Object -Unique
Write-Host "NOTE  left open for the test machine: $($needed -join ', ')"
Write-Host "NOTE  and anything in: $($folders -join ', ')"
$config = Get-Content "$data\config.json" -Raw | ConvertFrom-Json
$config.rules = @($config.rules) + [pscustomobject]@{ id = 'test-machine'; name = 'Test machine'; kind = 'App'; group = 'Always'; exeNames = @($needed) },
    [pscustomobject]@{ id = 'test-machine-folders'; name = 'Test machine folders'; kind = 'App'; group = 'Always'; pathContains = @($folders | ForEach-Object { "$_\" }) }
$config | ConvertTo-Json -Depth 20 | Set-Content "$data\config.json" -Encoding UTF8
Push-Location $out
.\install.ps1 -Pin 4821
Pop-Location
$row = $null
for ($i = 0; $i -lt 50 -and -not $row.unchecked; $i++) {
    Start-Sleep -Seconds 5
    try { $row = (Send-FocusGuard @{ command = 'whatWeFound'; pin = '4821' }).status.seenApps | Where-Object { $_.path -eq "$scan\kept.exe" } } catch { Write-Host "NOTE  $_" }
}
Check 'skipping learning: an unknown running program waits for a parent' ($row.unchecked -and -not $kept.HasExited) "after $($i * 5) s: $($row | ConvertTo-Json -Compress)"
$late = Start-Process "$scan\late.exe" -ArgumentList '-n 300 127.0.0.1' -PassThru -WindowStyle Hidden
for ($i = 0; $i -lt 60 -and -not $late.HasExited; $i++) { Start-Sleep 1 }
Check 'skipping learning: one started later is closed' ($late.HasExited -and -not $kept.HasExited) "late closed: $($late.HasExited), kept closed: $($kept.HasExited)"
# Setup with a Windows signature stays open, and a changed one with the same kind of signature doesn't. Only the release
# key can make FocusGuard's own mark, so this signs the live Setup (.github/actions/live-version puts it in live/).
$own = New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=FocusGuard test signing' -CertStoreLocation Cert:\LocalMachine\My
$root = New-Object Security.Cryptography.X509Certificates.X509Store('Root', 'LocalMachine')
$root.Open('ReadWrite'); $root.Add($own)
$setups = @{}
# The installed copy: blocking closes the one in out/, which is a program it doesn't know.
$installed = "$env:ProgramFiles\FocusGuard\FocusGuard.Service.exe"
foreach ($name in 'signed', 'changed') {
    $setups[$name] = "$scan\FocusGuard-Setup-$name.exe"
    Copy-Item live/FocusGuard-Setup.exe $setups[$name]
    if ($name -eq 'changed') {
        # A letter of "This program cannot be run in DOS mode", which Windows never reads, so it still opens.
        $file = [IO.File]::Open($setups[$name], 'Open', 'ReadWrite')
        try { $file.Position = 0x50; $byte = $file.ReadByte(); $file.Position = 0x50; $file.WriteByte($byte -bxor 1) } finally { $file.Dispose() }
    }
    Set-AuthenticodeSignature $setups[$name] -Certificate $own -HashAlgorithm SHA256 | Out-Null
    $status = (Get-AuthenticodeSignature $setups[$name]).Status
    $result = & $installed check-app $setups[$name]
    $code = $LASTEXITCODE
    Check "signed Setup: Windows accepts the signature ($name)" ($status -eq 'Valid') "$status"
    Check "signed Setup: known as FocusGuard's own only when unchanged ($name)" ($result -contains "setup=$($name -eq 'signed')") "exit $code $($result -join ' ')"
}
$signedSetup = Start-Process $setups.signed -PassThru
$changedSetup = Start-Process $setups.changed -PassThru
for ($i = 0; $i -lt 90 -and -not $changedSetup.HasExited; $i++) { Start-Sleep 1 }
$blocked = (Send-FocusGuard @{ command = 'status' }).status.recentBlocks
Write-Host "NOTE  closed so far: $(@($blocked | ForEach-Object { $_.itemName }) -join ', ')"
Check 'signed Setup: a changed one is closed' ($changedSetup.HasExited -and ($blocked | Where-Object { $_.itemName -like '*FocusGuard*' })) "closed: $($changedSetup.HasExited) after $i s, $($blocked | ConvertTo-Json -Compress)"
Start-Sleep -Seconds 10 # Several more looks at what is running.
Check 'signed Setup: stays open' (-not $signedSetup.HasExited -and $signedSetup.MainWindowHandle -ne 0) "closed: $($signedSetup.HasExited)"
$signedSetup, $changedSetup | Where-Object { -not $_.HasExited } | Stop-Process -Force
$root.Remove($own); $root.Close()
Remove-Item "Cert:\LocalMachine\My\$($own.Thumbprint)" -ErrorAction SilentlyContinue
# One that Windows starts by itself, like an updater at its set time, is closed without a pop-up of its own.
Copy-Item (Join-Path $env:WINDIR 'System32\ping.exe') "$scan\byitself.exe"
# It is here because the test machine's own programs are allowed by name and folder in this step.
# The start-up switch is off for this one, or FocusGuard may turn the task off before it starts.
Send-FocusGuard @{ command = 'setStartup'; pin = '4821'; enabled = $false } | Out-Null
$who = New-ScheduledTaskPrincipal -UserId "$env:USERDOMAIN\$env:USERNAME" -LogonType Interactive
Register-ScheduledTask -TaskName 'FgByItself' -Principal $who -Action (New-ScheduledTaskAction -Execute "$scan\byitself.exe" -Argument '-n 300 127.0.0.1') | Out-Null
Start-ScheduledTask -TaskName 'FgByItself'
$quiet = $null
for ($i = 0; $i -lt 30 -and -not $quiet; $i++) { Start-Sleep 1; $quiet = (Send-FocusGuard @{ command = 'status' }).status.recentBlocks | Where-Object { $_.itemName -eq 'byitself' } }
Check 'started by itself: closed quietly' ($quiet.quiet -eq $true) "$($quiet | ConvertTo-Json -Compress)"
Unregister-ScheduledTask -TaskName 'FgByItself' -Confirm:$false
Send-FocusGuard @{ command = 'setStartup'; pin = '4821'; enabled = $true } | Out-Null
Push-Location $out
.\uninstall.ps1 -Pin 4821
Pop-Location
Check 'skipping learning: removed again' (-not (Get-Service FocusGuard -ErrorAction SilentlyContinue) -and -not (Test-Path $data))
$kept, $late | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 1
Remove-Item $scan -Recurse -Force -ErrorAction SilentlyContinue


if ($failures.Count -gt 0) { Write-Host "$($failures.Count) check(s) failed: $($failures -join ', ')"; exit 1 }
Write-Host 'Skipping-learning checks passed.'
exit 0
