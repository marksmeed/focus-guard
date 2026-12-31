# A PC with a rule from an older version for a program by an individual open source developer: the first start moves the
# rule over to the developer's own name, says so once in Activity, and the program stays open with blocking on.
# The build it checks trusts this test's own certificate, so it is made here and must go nowhere else.
# For a throwaway test machine: it ends with blocking on.
$ErrorActionPreference = 'Stop'
$failures = @()
function Check([string] $name, [bool] $ok, [string] $detail = '') {
    if ($ok) { Write-Host "PASS  $name" } else { Write-Host "FAIL  $name $detail"; $script:failures += $name }
}
function Send([hashtable] $request) {
    $request.pin = '4821'
    $pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', 'FocusGuard', [System.IO.Pipes.PipeDirection]::InOut)
    $pipe.Connect(5000)
    try {
        $writer = New-Object System.IO.StreamWriter($pipe); $writer.AutoFlush = $true
        $reader = New-Object System.IO.StreamReader($pipe)
        $writer.WriteLine(($request | ConvertTo-Json -Compress -Depth 5))
        $line = $reader.ReadLineAsync()
        if (-not $line.Wait(180000)) { throw "No reply to $($request.command) within 3 minutes" }
        return $line.Result | ConvertFrom-Json
    } finally { $pipe.Dispose() }
}
function Get-Notes([string] $like) {
    try { @((Send @{ command = 'activity' }).activity | Where-Object { $_.itemName -like $like }) } catch { Write-Host "NOTE  $_"; @() }
}
function Wait-Notes([string] $like) {
    for ($i = 0; $i -lt 40; $i++) {
        $found = @(Get-Notes $like)
        if ($found.Count -gt 0) { return $found }
        Start-Sleep -Seconds 3
    }
}

# The certificate, trusted by Windows here and by the build made below.
$made = New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=Open Source Developer Test Person, O=Open Source Developer' -CertStoreLocation Cert:\LocalMachine\My
$root = New-Object Security.Cryptography.X509Certificates.X509Store('Root', 'LocalMachine')
$root.Open('ReadWrite'); $root.Add($made); $root.Close()
Add-Content src/FocusGuard.Core/code-signing-roots.txt "$($made.GetCertHashString([Security.Cryptography.HashAlgorithmName]::SHA256)) Test Person"
$out = 'C:\fgdevelopers'
foreach ($project in 'Service', 'Tray') {
    dotnet publish "src/FocusGuard.$project" -c Release -o $out | Out-Null
    if ($LASTEXITCODE) { throw "$project didn't build" }
}
Copy-Item installer/*.ps1, installer/*.cmd $out
$service = "$out\FocusGuard.Service.exe"

$apps = Join-Path $env:ProgramFiles 'FgDevelopers'
$paint = "$apps\paintpal.exe"; $early = "$apps\early.exe"; $late = "$apps\late.exe"
New-Item -ItemType Directory -Force $apps | Out-Null
foreach ($file in $paint, $early, $late) { Copy-Item (Join-Path $env:WINDIR 'System32\ping.exe') $file }
Set-AuthenticodeSignature $paint -Certificate $made -HashAlgorithm SHA256 | Out-Null
# A file that was changed a moment ago may not be readable at once.
for ($i = 1; $i -le 10; $i++) {
    $result = & $service check-app $paint
    if ($result -match '^publisher=.*Test Person') { break }
    Start-Sleep -Seconds 2
}
Write-Host "NOTE  Windows says $((Get-AuthenticodeSignature $paint).Status), look number $i"
Check 'the test program counts as signed by its developer' ([bool]($result -match '^publisher=.*Test Person')) ($result -join ' ')

'4821' | & $service configure --pin - --enabled --send-unknown no
Check 'the settings are written' ($LASTEXITCODE -eq 0) "exit $LASTEXITCODE"
# The test machine's own programs are left open, as in skip-learning.ps1: closing one would end the whole job.
$running = @(Get-CimInstance Win32_Process)
$needed = @($running | ForEach-Object { $_.Name }) + @(Get-Process | ForEach-Object { "$($_.Name).exe" }) +
    'Runner.Worker.exe', 'Runner.Listener.exe', 'node.exe', 'git.exe', 'bash.exe', 'cmd.exe', 'conhost.exe', (Split-Path (Get-Process -Id $PID).Path -Leaf) | Sort-Object -Unique
$folders = @($running | Where-Object ExecutablePath | ForEach-Object { Split-Path $_.ExecutablePath -Parent } | Where-Object { -not "$apps\".StartsWith("$_\", [StringComparison]::OrdinalIgnoreCase) }) | Sort-Object -Unique
$data = Join-Path $env:ProgramData 'FocusGuard'
$config = Get-Content "$data\config.json" -Raw | ConvertFrom-Json
# The last two are as an older version saved them. The program of the second isn't on this PC any more.
$config.rules = @($config.rules) + [pscustomobject]@{ id = 'test-machine'; name = 'Test machine'; kind = 'App'; group = 'Always'; exeNames = @($needed) },
    [pscustomobject]@{ id = 'test-machine-folders'; name = 'Test machine folders'; kind = 'App'; group = 'Always'; pathContains = @($folders | ForEach-Object { "$_\" }) },
    [pscustomobject]@{ id = 'paint'; name = 'Paint Pal'; kind = 'App'; group = 'Always'; exeNames = @('paintpal.exe'); folders = @("$apps\"); signedBy = @('O=Open Source Developer') },
    [pscustomobject]@{ id = 'notes'; name = 'Note Pal'; kind = 'App'; group = 'Always'; exeNames = @('notepal.exe'); folders = @("$apps\"); signedBy = @('O=Open Source Developer') }
$config | ConvertTo-Json -Depth 20 | Set-Content "$data\config.json" -Encoding UTF8

$before = Start-Process $paint -ArgumentList '-n 1500 127.0.0.1' -PassThru -WindowStyle Hidden
$unlisted = Start-Process $early -ArgumentList '-n 1500 127.0.0.1' -PassThru -WindowStyle Hidden
Push-Location $out
.\install.ps1 -Pin 4821
Pop-Location

$notes = @(Wait-Notes 'Checked who made*')
Check 'the rule is moved at the first start' ($notes.Count -eq 1 -and $notes[0].itemName -eq 'Checked who made Paint Pal') ($notes | ConvertTo-Json -Compress)
Check 'and Activity names FocusCollie' ($notes[0].detail -like 'FocusCollie now goes by*') "$($notes[0].detail)"
$gone = @(Wait-Notes '*choosing again')
Check 'a rule whose program is gone needs choosing again' ($gone.Count -eq 1 -and $gone[0].itemName -eq 'Note Pal needs choosing again') ($gone | ConvertTo-Json -Compress)

# Blocking starts once the running programs have been checked: an unlisted one then waits for a parent, and one that is
# opened later is closed.
$row = $null
for ($i = 0; $i -lt 60 -and -not $row.unchecked; $i++) {
    Start-Sleep -Seconds 5
    try { $row = (Send @{ command = 'whatWeFound' }).status.seenApps | Where-Object { $_.path -eq $early } } catch { Write-Host "NOTE  $_" }
}
Check 'the running programs have been checked' ([bool]$row.unchecked) "after $($i * 5) s: $($row | ConvertTo-Json -Compress)"
$closed = Start-Process $late -ArgumentList '-n 600 127.0.0.1' -PassThru -WindowStyle Hidden
for ($i = 0; $i -lt 90 -and -not $closed.HasExited; $i++) { Start-Sleep -Seconds 1 }
Check 'blocking is on: an unlisted program is closed' $closed.HasExited "after $i s"
$after = $null
try { $after = Start-Process $paint -ArgumentList '-n 1500 127.0.0.1' -PassThru -WindowStyle Hidden } catch { Write-Host "NOTE  $_" }
Start-Sleep -Seconds 20 # Several looks at what is running.
$row = (Send @{ command = 'status' }).status.seenApps | Where-Object { $_.path -eq $paint }
Check 'the program is still on its rule' ($row.ruleId -eq 'paint') ($row | ConvertTo-Json -Compress)
Check 'and it stays open' (-not $before.HasExited) 'the one from before the start was closed'
Check 'and it can be opened again' ($after -and -not $after.HasExited) 'the one opened afterwards was closed'

$pause = Send @{ command = 'maintenance'; minutes = 10 }
Check 'pausing is accepted' ([bool]$pause.ok) "$($pause.error)"
Start-Sleep -Seconds 4
Restart-Service FocusGuard -Force
Start-Sleep -Seconds 25
$notes = @(Get-Notes 'Checked who made*'); $gone = @(Get-Notes '*choosing again')
Check 'the next start says nothing more' ($notes.Count -eq 1 -and $gone.Count -eq 1) "$($notes.Count) and $($gone.Count)"

Push-Location $out
.\uninstall.ps1 -Pin 4821
Pop-Location
$before, $after, $unlisted, $closed | Where-Object { $_ -and -not $_.HasExited } | Stop-Process -Force -ErrorAction SilentlyContinue
$root.Open('ReadWrite'); $root.Remove($made); $root.Close()
Remove-Item "Cert:\LocalMachine\My\$($made.Thumbprint)" -ErrorAction SilentlyContinue

if ($failures.Count -gt 0) { Write-Host "$($failures.Count) check(s) failed: $($failures -join ', ')"; exit 1 }
Write-Host 'Individual developers checks passed.'
exit 0
