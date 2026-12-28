# Installs FocusGuard on a throwaway Windows machine (the CI runner) and checks the parts that can only be
# checked on real Windows: services start, the data folder and settings copy are locked down, signatures are
# read, Chrome is recognised, and uninstall cleans up. Blocking stays off for most of it, so nothing is closed.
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


# Runs a script as SYSTEM, through a one-off task, and returns what it wrote.
function Invoke-AsSystem([string] $script) {
    $file = Join-Path $env:SystemDrive 'fgassystem.ps1'; $said = Join-Path $env:SystemDrive 'fgassystem.txt'
    Remove-Item $said -ErrorAction SilentlyContinue
    "& { $script } *>&1 | Out-File '$said.part' -Encoding utf8; Move-Item '$said.part' '$said' -Force" | Set-Content $file
    $action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument "-NoProfile -ExecutionPolicy Bypass -File `"$file`""
    Register-ScheduledTask -TaskName 'FocusGuardAsSystem' -Action $action -User 'SYSTEM' -RunLevel Highest -Force | Out-Null
    Start-ScheduledTask -TaskName 'FocusGuardAsSystem'
    for ($i = 0; $i -lt 60 -and -not (Test-Path $said); $i++) { Start-Sleep -Seconds 1 }
    Get-Content $said -ErrorAction SilentlyContinue
    Unregister-ScheduledTask -TaskName 'FocusGuardAsSystem' -Confirm:$false
    Remove-Item $file, $said -ErrorAction SilentlyContinue
}

# Only the service can read FocusGuard's data folder.
function Read-Locked([string] $path) { Invoke-AsSystem "Get-Content '$path' -ErrorAction SilentlyContinue" }

# The list of authorities against Microsoft's list today, and against the programs on this machine. For information.
$ours = Get-Content 'src/FocusGuard.Core/code-signing-roots.txt' | Where-Object { $_ -notlike '#*' } | ForEach-Object { ($_ -split ' ')[0] }
try {
    $theirs = & ./tools/code-signing-roots.ps1 | Where-Object { $_ -notlike '#*' }
    Write-Host "NOTE  authorities: ours $(@($ours).Count), Microsoft's $(@($theirs).Count)"
    $theirs | Where-Object { $ours -notcontains ($_ -split ' ')[0] } | ForEach-Object { Write-Host "ROOT+ $_" }
    $prints = $theirs | ForEach-Object { ($_ -split ' ')[0] }
    $ours | Where-Object { $prints -notcontains $_ } | ForEach-Object { Write-Host "ROOT- $_" }
} catch { Write-Host "NOTE  Microsoft's list could not be read: $_" }
$tops = @{}
Get-ChildItem $env:ProgramFiles, ${env:ProgramFiles(x86)} -Recurse -Filter *.exe -ErrorAction SilentlyContinue | Get-Random -Count 60 | ForEach-Object {
    $signature = Get-AuthenticodeSignature -LiteralPath $_.FullName
    if ($signature.Status -ne 'Valid' -or $signature.SignatureType -ne 'Authenticode') { return }
    $chain = New-Object Security.Cryptography.X509Certificates.X509Chain
    $chain.ChainPolicy.RevocationMode = 'NoCheck'; $chain.ChainPolicy.VerificationFlags = 'AllFlags'
    $chain.Build($signature.SignerCertificate) | Out-Null
    $top = $chain.ChainElements[$chain.ChainElements.Count - 1].Certificate
    $print = ([Security.Cryptography.SHA256]::Create().ComputeHash($top.RawData) | ForEach-Object { $_.ToString('X2') }) -join ''
    if ($ours -notcontains $print) { $tops["$print $($top.GetNameInfo('SimpleName', $false))"] = $_.FullName }
}
foreach ($top in $tops.Keys) { Write-Host "TOP   not on our list: $top ($($tops[$top]))" }

$out = Resolve-Path 'out/FocusGuard'
Push-Location $out
# Hardened, as on a real PC, so the health check is tested with the services' locked permissions.
.\install.ps1 -Pin 4821 -Harden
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

# The settings hold the parent PIN's hash, so an administrator can see they are there but not read them.
$copies = 'HKLM:\SOFTWARE\FocusGuard\Settings', 'HKLM:\SOFTWARE\FocusGuardRecovery'
function Get-Copies([string] $first = '') { @(Invoke-AsSystem ($first + (($copies | ForEach-Object { "if ((Get-ItemProperty '$_' -ErrorAction SilentlyContinue).Config) { 'kept' }" }) -join '; ')) | Where-Object { $_ -eq 'kept' }).Count }
Check 'two protected settings copies exist' ((Get-Copies) -eq 2)
foreach ($copy in $copies) {
    $read = try { (Get-ItemProperty $copy -ErrorAction Stop).Config } catch { $null }
    Check "an administrator cannot read $copy" ($null -eq $read)
    Remove-Item $copy -Recurse -Force -ErrorAction SilentlyContinue
}
Check 'an administrator cannot delete them' ((Get-Copies) -eq 2)
function Test-DataLocked([string] $when) {
    # A folder that can't even be listed is locked as well, so that isn't an error here.
    $files = @(Get-ChildItem $data -Recurse -File -ErrorAction SilentlyContinue | Where-Object { $_.FullName -notlike "$data\tray\*" })
    $readable = $files | Where-Object { try { [IO.File]::Open($_.FullName, 'Open', 'Read', 'ReadWrite, Delete').Dispose(); $true } catch [UnauthorizedAccessException] { $false } catch { $_.Exception.InnerException -isnot [UnauthorizedAccessException] } }
    Check "an administrator cannot read any file in the data folder ($when)" (($files.Name -contains 'config.json') -and -not $readable) "$($files.Count) files, readable: $($readable.Name -join ', ')"
}
Test-DataLocked 'after installing'
foreach ($mode in 'Minimal', 'Network') {
    Check "Safe Mode entry ($mode)" (Test-Path "HKLM:\SYSTEM\CurrentControlSet\Control\SafeBoot\$mode\FocusGuard")
}
# Removing a Safe Mode entry or setting a service not to start is put back within a few seconds, not at the next 30-second check.
Remove-Item -Recurse -Force 'HKLM:\SYSTEM\CurrentControlSet\Control\SafeBoot\Minimal\FocusGuard' -ErrorAction SilentlyContinue
Set-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Services\FocusGuardGuard' -Name Start -Value 4 -ErrorAction SilentlyContinue
Start-Sleep -Seconds 4
Check 'Safe Mode entry put back at once' (Test-Path 'HKLM:\SYSTEM\CurrentControlSet\Control\SafeBoot\Minimal\FocusGuard')
Check 'service start setting put back at once' ((Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Services\FocusGuardGuard').Start -eq 2)
Check 'boot record kept' (Test-Path (Join-Path $env:ProgramData 'FocusGuard\boots.json'))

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

# A signature only counts when the authority at the top of its chain is on Microsoft's public list.
$signTest = Join-Path $env:ProgramFiles 'Realtek\fgtest'
New-Item -ItemType Directory -Force $signTest | Out-Null
$own = New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=Realtek Semiconductor Corp, O=Realtek Semiconductor Corp' -CertStoreLocation Cert:\LocalMachine\My
$own = Get-Item "Cert:\LocalMachine\My\$($own.Thumbprint)"
$root = New-Object Security.Cryptography.X509Certificates.X509Store('Root', 'LocalMachine')
$root.Open('ReadWrite'); $root.Add($own)
$signed = Join-Path $signTest 'signed.exe'
Copy-Item (Get-Command dotnet).Source $signed
Set-AuthenticodeSignature $signed -Certificate $own | Out-Null
$status = (Get-AuthenticodeSignature $signed).Status
$result = & $service check-app $signed
Check 'a signature from an authority not on the list is not used' (($status -eq 'Valid') -and ($result -contains 'publisher=(none)') -and ($result -contains 'helper=False')) "$status $($result -join ' ')"
$root.Remove($own); $root.Close()
Remove-Item "Cert:\LocalMachine\My\$($own.Thumbprint)" -ErrorAction SilentlyContinue

# Every change to a file gives it a new stamp, even when its size and dates stay the same.
function Get-Stamp($file) { (& $service check-app $file) | Where-Object { $_ -like 'stamp=*' } }
$dates = Get-Item $signed | Select-Object LastWriteTimeUtc, CreationTimeUtc
$stamp = Get-Stamp $signed
$again = Get-Stamp $signed
$bytes = [IO.File]::ReadAllBytes($signed); $bytes[200] = $bytes[200] -bxor 1; [IO.File]::WriteAllBytes($signed, $bytes)
$item = Get-Item $signed; $item.LastWriteTimeUtc = $dates.LastWriteTimeUtc; $item.CreationTimeUtc = $dates.CreationTimeUtc
$changed = Get-Stamp $signed
Check 'a changed file has a new stamp' (($stamp -ne 'stamp=(none)') -and ($stamp -eq $again) -and ($stamp -ne $changed)) "$stamp, $again, $changed"
Remove-Item (Join-Path $env:ProgramFiles 'Realtek') -Recurse -Force

$result = & $service check-app (Join-Path $env:WINDIR 'explorer.exe')
Write-Host "NOTE  $($result -like 'antivirus running=*')"
$defender = Get-Process MsMpEng -ErrorAction SilentlyContinue
if ($defender) { Check 'Windows says which antivirus is running' (($result -join ' ') -match 'MsMpEng\.exe') ($result -join ' ') }
else { Write-Host 'SKIP  Microsoft Defender is not running on this machine' }
Check 'explorer is exempt' ($result -contains 'essential=True') ($result -join ' ')
$result = & $service check-app (Join-Path $env:WINDIR 'System32\mshta.exe')
Check 'mshta is not exempt' ($result -contains 'essential=False') ($result -join ' ')

# A program's details come from its own file.
$tried = $false
foreach ($name in 'notepad', 'charmap', 'mspaint', 'write', 'calc') {
    $from = "$env:WINDIR\System32\$name.exe"
    $words = "$env:WINDIR\System32\en-US\$name.exe.mui"
    if (-not (Test-Path $from) -or -not (Test-Path $words)) { continue }
    $folder = "C:\fgtest\details-$name"
    $copy = "$folder\$name.exe"
    New-Item -ItemType Directory -Force "$folder\en-US" | Out-Null
    Copy-Item $from $copy
    $read = { "$((& $service check-app $copy) | Where-Object { $_ -like 'name=*' -or $_ -like 'details=*' })" }
    $before = & $read
    $says = [Diagnostics.FileVersionInfo]::GetVersionInfo($from).FileDescription
    if ($before -notlike 'name=(none)*' -and $says.Length -ge 7) {
        # The same length, so that nothing else in the language file moves.
        $utf16 = [Text.Encoding]::Unicode
        $latin = [Text.Encoding]::GetEncoding(28591)
        $text = $latin.GetString([IO.File]::ReadAllBytes($words))
        $text = $text.Replace($latin.GetString($utf16.GetBytes($says)), $latin.GetString($utf16.GetBytes('Updater'.PadRight($says.Length))))
        [IO.File]::WriteAllBytes("$folder\en-US\$name.exe.mui", $latin.GetBytes($text))
        # It only counts when Windows itself takes the new words.
        if ("$([Diagnostics.FileVersionInfo]::GetVersionInfo($copy).FileDescription)".Trim() -eq 'Updater') {
            $tried = $true
            $result = & $service check-app $copy
            $after = & $read
            Check 'the name and details come from the program itself' (($after -eq $before) -and ($after -notmatch 'Updater') -and ($result -contains 'part=False')) "$name, before $before, after $($result -join ' ')"
        }
    }
    Remove-Item $folder -Recurse -Force
    if ($tried) { break }
}
if (-not $tried) { Write-Host 'SKIP  No program here could be used to check where details come from' }

# WebView2 is a web browser, so it is only left open for programs that may show web content, never from PowerShell.
$webview = Get-ChildItem "${env:ProgramFiles(x86)}\Microsoft\EdgeWebView\Application\*\msedgewebview2.exe" -ErrorAction SilentlyContinue | Select-Object -First 1
if ($webview) {
    $result = & $service check-app $webview.FullName
    Check 'WebView2 is not left open by itself' ($result -contains 'helper=False') ($result -join ' ')
    $started = Start-Process $webview.FullName -ArgumentList 'https://example.com' -PassThru
    Start-Sleep -Seconds 3
    if ($started.HasExited) { Write-Host 'NOTE  WebView2 started by hand closes by itself' }
    else {
        $started.Refresh()
        Write-Host "NOTE  WebView2 started by hand stays open, window '$($started.MainWindowTitle)' $($started.MainWindowHandle)"
        $result = & $service check-webview $started.Id
        Check 'WebView2 from PowerShell is not left open' (($result -contains 'leftopen=False') -and (($result -join ' ') -match 'host=.*(pwsh|powershell)\.exe')) ($result -join ' ')
        Stop-Process -Id $started.Id -Force -ErrorAction SilentlyContinue
    }
} else { Write-Host 'SKIP  WebView2 is not installed on this machine' }
# Windows may keep its own copy as well (shown only).
$own = "$env:WINDIR\System32\Microsoft-Edge-WebView\msedgewebview2.exe"
if (Test-Path $own) { Write-Host "NOTE  Windows' own WebView2: $((& $service check-app $own) -join ' ') owner=$((Get-Acl $own).Owner)" }
else { Write-Host "NOTE  Windows has no WebView2 of its own here" }
# The program that started another has to be read correctly, whatever the program is.
$child = Start-Process cmd.exe -ArgumentList '/c ping -n 20 127.0.0.1' -PassThru -WindowStyle Hidden
Start-Sleep -Seconds 1
$result = & $service check-webview $child.Id
Check 'the program that started another is found' (($result -join ' ') -match 'host=.*(pwsh|powershell)\.exe') ($result -join ' ')
Stop-Process -Id $child.Id -Force -ErrorAction SilentlyContinue

# Small programs that come with Chrome and Edge, where this machine has them.
foreach ($helper in Get-ChildItem "$env:ProgramFiles\Google\Chrome\Application\PlatformExperienceHelper\*.exe", "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\*\identity_helper.exe" -ErrorAction SilentlyContinue) {
    $v = $helper.VersionInfo
    Write-Host "NOTE  $($helper.Name): $($v.FileDescription) | $($v.ProductName) | $($v.OriginalFilename) | $($v.InternalName)"
    $result = & $service check-app $helper.FullName
    Check "$($helper.Name) is left open" ($result -contains 'helper=True') ($result -join ' ')
}
foreach ($browser in "$env:ProgramFiles\Google\Chrome\Application\chrome.exe", "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe") {
    if (Test-Path $browser) { Check "$(Split-Path $browser -Leaf) is not a helper" ((& $service check-app $browser) -contains 'helper=False') }
}

$updater = "${env:ProgramFiles(x86)}\Microsoft\EdgeUpdate\MicrosoftEdgeUpdate.exe"
if (Test-Path $updater) {
    $result = & $service check-app $updater
    Check 'Edge updater is left open' ($result -contains 'helper=True') ($result -join ' ')
}
# Windows' own Store packages and the touch keyboard, as they really are here.
$found = 0
Get-ChildItem "$env:ProgramFiles\WindowsApps\*\*.exe" -ErrorAction SilentlyContinue | Where-Object { $_.FullName -match 'SecHealthUI|MicrosoftWindows\.|AppRuntime|WidgetsPlatform' } | Select-Object -First 8 | ForEach-Object {
    $script:found++
    $result = & $service check-app $_.FullName
    Check "left open: $($_.FullName.Split('\')[3])\$($_.Name)" ($result -contains 'helper=True') ($result -join ' ')
}
$made = "$env:ProgramFiles\WindowsApps\MicrosoftWindows.FgTest_1.0.0.0_x64__cw5n1h2txyewy\game.exe"
$result = & $service check-app $made
Check 'a made-up Windows package is not left open' ($result -contains 'helper=False') ($result -join ' ')
Write-Host "NOTE  $found programs in Windows' own Store packages"
Get-ChildItem "$env:ProgramFiles\Common Files\microsoft shared\ink\*.exe" -ErrorAction SilentlyContinue | ForEach-Object {
    $result = & $service check-app $_.FullName; Write-Host "INK $($_.Name) $($result[1]) $($result[2])" }

$reply = Send-FocusGuard @{ command = 'makeReport' }
Check 'report needs the PIN' (-not $reply.ok)
$reply = Send-FocusGuard @{ command = 'makeReport'; pin = '4821' }
Check 'report made' ($reply.ok -and $reply.report -like 'FocusCollie *') "$($reply.error)"
Check 'the report names Windows and the antivirus' ($reply.report -match '^FocusCollie \S+, Windows .+\(build \d+\.\d+\)\r?\nAntivirus: \S') "$(($reply.report -split "`n")[0..1])"
$reply = Send-FocusGuard @{ command = 'pcFacts' }
Check 'the PC details need the PIN' (-not $reply.ok)

# A running program is known by its own file, also after that file or its folder is moved and another is put there.
foreach ($what in 'file', 'folder') {
    $work = Join-Path $env:SystemDrive "fgrun-$what"
    New-Item -ItemType Directory -Force "$work\a" | Out-Null
    Copy-Item (Join-Path $env:WINDIR 'System32\ping.exe') "$work\a\one.exe"
    $running = Start-Process "$work\a\one.exe" -ArgumentList '-n 60 127.0.0.1' -WorkingDirectory $env:WINDIR -WindowStyle Hidden -PassThru
    Start-Sleep -Seconds 1
    $result = & $service check-process $running.Id
    Check "own file ($what): at its path" ($result -contains 'ownfile=Yes') ($result -join ' ')
    if ($what -eq 'file') { Rename-Item "$work\a\one.exe" 'two.exe' } else { Rename-Item "$work\a" 'b'; New-Item -ItemType Directory "$work\a" | Out-Null }
    Copy-Item (Get-Command dotnet).Source "$work\a\one.exe"
    $result = & $service check-process $running.Id
    $right = if ($what -eq 'file') { ($result -contains 'ownfile=Yes') -and ($result -contains "path=$work\a\two.exe") } else { $result -contains 'ownfile=No' }
    Check "own file ($what): after another took its place" $right ($result -join ' ')
    if ($what -eq 'folder') {
        # Windows' own virus check can still be reading the new file for a moment.
        $held = $null
        for ($try = 0; -not $held; $try++) {
            try { $held = [IO.File]::Open("$work\a\one.exe", 'Open', 'Read', 'None') } catch { if ($try -ge 20) { throw }; Start-Sleep -Milliseconds 500 }
        }
        $result = & $service check-process $running.Id
        $held.Dispose()
        Check 'own file: not confirmed while the file is in use' ($result -contains 'ownfile=NotConfirmed') ($result -join ' ')
    }
    Stop-Process -Id $running.Id -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 1
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
# Windows keeps a program that has ended for as long as another has it open. It has no file any more, which isn't the same as a moved one.
$ended = Start-Process (Join-Path $env:WINDIR 'System32\ping.exe') -ArgumentList '-n 60 127.0.0.1' -WindowStyle Hidden -PassThru
$null = $ended.Handle
Start-Sleep -Seconds 1
Stop-Process -Id $ended.Id -Force
$result = 1..5 | ForEach-Object { (& $service check-process $ended.Id) -join ' ' }
$ended.Dispose()
Write-Host "NOTE  a program that has ended: $($result -join '; ')"
Check 'own file: a program that has ended does not look moved' (-not ($result -match 'ownfile=No$')) ($result -join '; ')
$others = Get-Process | Where-Object { $_.SessionId -ne 0 } | ForEach-Object { $r = & $service check-process $_.Id; if ($r -notcontains 'ownfile=Yes') { "$($_.Name): $($r -join ' ')" } }
$others | ForEach-Object { Write-Host "NOTE  own file not confirmed: $_" }
Check 'no ordinary program looks moved' (-not ($others -match 'ownfile=No$')) ($others -join '; ')

# The service runs as SYSTEM, which can open Store apps' files where an administrator can't. Ask as SYSTEM too.
$ids = @(Get-Process | Where-Object { $_.SessionId -ne 0 } | ForEach-Object { $_.Id })
$answers = Join-Path $env:SystemDrive 'fgsystem.txt'
$ask = Join-Path $env:SystemDrive 'fgsystem.ps1'
"foreach (`$id in $($ids -join ',')) { (& '$service' check-process `$id) -join ' ' | Add-Content '$answers' }; 'done' | Add-Content '$answers'" | Set-Content $ask
$action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument "-NoProfile -ExecutionPolicy Bypass -File `"$ask`""
Register-ScheduledTask -TaskName 'FocusGuardAskTest' -Action $action -User 'SYSTEM' -RunLevel Highest -Force | Out-Null
Start-ScheduledTask -TaskName 'FocusGuardAskTest'
$deadline = (Get-Date).AddMinutes(2)
do { Start-Sleep -Seconds 1; $said = @(Get-Content $answers -ErrorAction SilentlyContinue) } while ($said -notcontains 'done' -and (Get-Date) -lt $deadline)
Unregister-ScheduledTask -TaskName 'FocusGuardAskTest' -Confirm:$false
Remove-Item $ask, $answers -ErrorAction SilentlyContinue
$store = @($said | Where-Object { $_ -match '\\WindowsApps\\' })
$store | ForEach-Object { Write-Host "NOTE  Store app, asked as SYSTEM: $_" }
$unsure = @($said | Where-Object { $_ -match '^path=' -and $_ -notmatch 'path=\(none\)' -and $_ -notmatch 'ownfile=Yes$' })
Check 'the service can tell a Store app is its own file' ($store.Count -gt 0 -and -not ($store -notmatch 'ownfile=Yes$')) "$($store.Count) Store apps"
Check 'the service can tell for every running program' ($said -contains 'done' -and $unsure.Count -eq 0) ($unsure -join '; ')

# The running programs are checked: one FocusGuard doesn't know waits for a parent, and one started later doesn't.
$scan = Join-Path $env:ProgramFiles 'FgScan'
New-Item -ItemType Directory -Force $scan | Out-Null
Copy-Item (Join-Path $env:WINDIR 'System32\ping.exe') "$scan\unknown.exe"
$running = Start-Process "$scan\unknown.exe" -ArgumentList '-n 60 127.0.0.1' -PassThru -WindowStyle Hidden
Start-Sleep -Seconds 1
$reply = Send-FocusGuard @{ command = 'checkPrograms' }
Check 'checking programs needs the PIN' (-not $reply.ok)
$took = Measure-Command { $script:reply = Send-FocusGuard @{ command = 'checkPrograms'; pin = '4821' } }
$row = $reply.status.seenApps | Where-Object { $_.path -eq "$scan\unknown.exe" }
Check 'an unknown running program waits for a parent' ($reply.ok -and $row.unchecked -and $row.group -eq 'Always') "$($reply.error) session $($running.SessionId) $($row | ConvertTo-Json -Compress)"
Check 'the check says how many it found and that the child is signed in' ($reply.leftOpen -ge 1 -and $reply.childSignedIn -eq $true) "$($reply.leftOpen) $($reply.childSignedIn)"
$lists = @($reply.status.lists | ForEach-Object { "$($_.name) $($_.version)" })
Check 'the About page has the five lists' ($lists.Count -eq 5 -and -not ($lists -match ' 0$')) ($lists -join ', ')
# "Check lists now" on the About page answers at once and finishes by itself.
$reply = Send-FocusGuard @{ command = 'checkLists' }
Check 'checking the lists needs the PIN' (-not $reply.ok)
$reply = Send-FocusGuard @{ command = 'checkLists'; pin = '4821' }
Check 'checking the lists starts straight away' ($reply.ok -and $reply.status.listsChecking) "$($reply.error)"
for ($i = 0; $i -lt 90 -and $reply.status.listsChecking; $i++) { Start-Sleep 1; $reply = Send-FocusGuard @{ command = 'status' } }
Check 'the list check finishes and says what it found' (-not $reply.status.listsChecking -and $reply.status.listsResult) "$($reply.status.listsResult) after $i s"
# FocusGuard checking itself: everything it tries works on this PC, and its test files are gone again.
$reply = Send-FocusGuard @{ command = 'selfCheck' }
Check 'how the self-check went needs the PIN' (-not $reply.ok)
$self = Send-FocusGuard @{ command = 'checkSelfNow'; pin = '4821' }
Check 'the self-check starts straight away' ($self.ok -and $self.selfCheck.running) "$($self.error)"
for ($i = 0; $i -lt 60 -and $self.selfCheck.running; $i++) { Start-Sleep 1; $self = Send-FocusGuard @{ command = 'selfCheck'; pin = '4821' } }
$items = @{}; $self.selfCheck.last.items | ForEach-Object { $items[$_.id] = $_.ok }
$said = $self.selfCheck.last | ConvertTo-Json -Compress -Depth 5
Check 'the self-check can start and close a program and replace a file' ($items.start -eq $true -and $items.close -eq $true -and $items.files -eq $true) "$said after $i s"
Check 'the self-check sees the guard service and the website rules' ($items.guard -eq $true -and $items.rules -ne $false) $said
Check 'the self-check reaches the website' ($items.updates -eq $true) $said
$left = @(Get-ChildItem (Split-Path $service) -Filter 'self-check*'; Get-CimInstance Win32_Process -Filter "Name='FocusGuard.Service.exe'" | Where-Object { $_.CommandLine -like '*self-check-wait*' })
Check 'the self-check leaves nothing behind' ($left.Count -eq 0) "$left"
# A firewall rule that blocks FocusGuard is found in Windows' log. It is for a port nothing uses.
New-NetFirewallRule -DisplayName 'fg smoke' -Direction Outbound -Program $service -Action Block -Protocol TCP -RemotePort 9 | Out-Null
Start-Sleep 2
$why = (& $service why-stopped) -join ' '
Remove-NetFirewallRule -DisplayName 'fg smoke'
Check "Windows' log says that a firewall rule blocks FocusGuard" ($why -like '*stopped=Firewall*') $why
Write-Host "NOTE  checking the running programs took $([int]$took.TotalSeconds) s and left $($reply.leftOpen) open"
$reply.status.seenApps | Where-Object { $_.unchecked } | ForEach-Object { Write-Host "WAIT  $($_.displayName) $($_.path)" }
$before = & $service check-app "$scan\unknown.exe"
Rename-Item "$scan\unknown.exe" 'first.exe'
Copy-Item (Join-Path $env:WINDIR 'System32\hostname.exe') "$scan\unknown.exe"
$after = & $service check-app "$scan\unknown.exe"
Check 'only the file that was checked stays open' (($before -contains 'group=Always') -and ($after -contains 'rule=(none)')) "$($before -join ' ') then $($after -join ' ')"
Remove-Item "$scan\unknown.exe"
Rename-Item "$scan\first.exe" 'unknown.exe'
$reply = Send-FocusGuard @{ command = 'makeReport'; pin = '4821' }
Check 'the report lists it' ($reply.report -match 'unknown\.exe') "$($reply.error)"
$reply = Send-FocusGuard @{ command = 'setAppGroup'; exePath = "$scan\unknown.exe"; group = 'Blocked'; pin = '4821' }
$row = $reply.status.seenApps | Where-Object { $_.path -eq "$scan\unknown.exe" }
Check 'a parent can then block it' ($reply.ok -and -not $row.unchecked -and $row.group -eq 'Blocked') "$($reply.error) $($row | ConvertTo-Json -Compress)"
Stop-Process -Id $running.Id -Force -ErrorAction SilentlyContinue

# Learning mode: a blocked program is closed, one on no list stays open, and only a parent ends it.
$reply = Send-FocusGuard @{ command = 'startLearning' }
Check 'learning: starting it needs the PIN' (-not $reply.ok)
$reply = Send-FocusGuard @{ command = 'startLearning'; pin = '4821' }
Check 'learning: started for 7 days' ($reply.ok -and [math]::Round((([datetime]$reply.status.learning.until) - ([datetime]$reply.status.learning.startedAt)).TotalDays) -eq 7) "$($reply.error) $($reply.status.learning | ConvertTo-Json -Compress)"
Copy-Item (Join-Path $env:WINDIR 'System32\ping.exe') "$scan\learned.exe"
Send-FocusGuard @{ command = 'setEnabled'; pin = '4821'; enabled = $true } | Out-Null
$blocked = Start-Process "$scan\unknown.exe" -ArgumentList '-n 200 127.0.0.1' -PassThru -WindowStyle Hidden
$learned = Start-Process "$scan\learned.exe" -ArgumentList '-n 200 127.0.0.1' -PassThru -WindowStyle Hidden
for ($i = 0; $i -lt 60 -and -not $blocked.HasExited; $i++) { Start-Sleep 1 }
Check 'learning: a blocked program is closed' $blocked.HasExited
Check 'learning: a program on no list stays open' (-not $learned.HasExited)
$reply = Send-FocusGuard @{ command = 'whatWeFound' }
Check 'learning: what was found needs the PIN' (-not $reply.ok -and -not $reply.found)
$took = Measure-Command { $script:reply = Send-FocusGuard @{ command = 'whatWeFound'; pin = '4821' } }
Write-Host "NOTE  what we found: $(@($reply.found).Count) programs in $([int]$took.TotalSeconds) s"
$reply.found | ForEach-Object { Write-Host "FOUND $($_.advice) known=$($_.known) open=$($_.alwaysOpen) decided=$($_.decided) send=$([bool]$_.send) | $($_.name) | $($_.company) | $($_.what)" }
$item = $reply.found | Where-Object { $_.path -eq "$scan\learned.exe" }
Check 'learning: an unknown program is said to be unknown' ($item -and -not $item.known -and $item.advice -eq 'YouChoose' -and $item.wouldClose) ($item | ConvertTo-Json -Compress)
$people = @($env:USERNAME, $env:COMPUTERNAME)
$named = $reply.found | Where-Object { $_.send } | Where-Object { $text = $_.send | ConvertTo-Json -Compress; $people | Where-Object { $text -match "\b$([regex]::Escape($_))\b" } }
Check 'learning: nothing to send has the account or PC name in it' (-not $named) ($named | ConvertTo-Json -Compress)
Check 'learning: nothing unsigned is on the list to send' (-not ($reply.found | Where-Object { $_.send -and -not $_.company }))
Check 'learning: nothing is sent unless a parent says yes' ($null -eq $reply.status.sendUnknown -and -not (Test-Path (Join-Path $env:ProgramData 'FocusGuard\sent-programs.json')))
$reply = Send-FocusGuard @{ command = 'makeFeedback'; pin = '4821'; exePath = "$scan\learned.exe" }
Check 'learning: Not right? makes a message without the folder' ($reply.ok -and $reply.report -like 'FocusCollie *' -and $reply.report -notlike '*FgScan*') "$($reply.error)"
$reply = Send-FocusGuard @{ command = 'acceptFound'; pin = '4821'; choices = @(@{ path = "$scan\learned.exe"; group = 'Blocked' }) }
for ($i = 0; $i -lt 60 -and -not $learned.HasExited; $i++) { Start-Sleep 1 }
Check 'learning: a choice from the page is applied' ($reply.ok -and $learned.HasExited) "$($reply.error)"
# The end: what is running is checked first, so an unknown program stays open and one started later is closed.
foreach ($name in 'kept', 'late') { Copy-Item (Join-Path $env:WINDIR 'System32\ping.exe') "$scan\$name.exe" }
$kept = Start-Process "$scan\kept.exe" -ArgumentList '-n 300 127.0.0.1' -PassThru -WindowStyle Hidden
Start-Sleep -Seconds 1
# PowerShell runs scripts, so the check doesn't leave it open by itself. This script needs it.
$shell = (Get-Process -Id $PID).Path
$reply = Send-FocusGuard @{ command = 'setAppGroup'; exePath = $shell; group = 'Always'; pin = '4821' }
Check 'learning: PowerShell can be allowed' $reply.ok "$($reply.error)"
# So do GitHub's own programs. The check at the end can't mark every one of them (one may not be an .exe, or may start again
# later), and once the first countdown is over the rest close at once: the runner then stops answering and the log is lost.
$here = @(Get-CimInstance Win32_Process | Where-Object { $_.SessionId -ne 0 -and $_.ExecutablePath })
$here | Where-Object { $_.ExecutablePath -notlike "$env:WINDIR\*" } | ForEach-Object { Write-Host "NOTE  running: $($_.ExecutablePath) ($($_.ProcessId), started by $($_.ParentProcessId))" }
foreach ($app in (Send-FocusGuard @{ command = 'status' }).status.seenApps) {
    if ($app.path -like "$scan\*" -or $app.path -like "$env:WINDIR\*" -or $app.path -eq $shell) { continue }
    if ($here.ExecutablePath -notcontains $app.path -and $app.path -notmatch 'actions-runner|hosted-compute-agent|provjobd') { continue }
    $reply = Send-FocusGuard @{ command = 'setAppGroup'; exePath = $app.path; group = 'Always'; pin = '4821' }
    Write-Host "NOTE  left open for the test machine: $($app.path) $($reply.error)"
}
# Nothing of this machine's own is stopped from starting either. It is turned on again below, once blocking is off.
Send-FocusGuard @{ command = 'setStartup'; pin = '4821'; enabled = $false } | Out-Null
$reply = Send-FocusGuard @{ command = 'endLearning' }
Check 'learning: ending it needs the PIN' (-not $reply.ok)
$reply = Send-FocusGuard @{ command = 'endLearning'; pin = '4821' }
Check 'learning: ended, with blocking on' ($reply.ok -and $null -eq $reply.status.learning -and $reply.status.enabled) "$($reply.error)"
$row = $reply.status.seenApps | Where-Object { $_.path -eq "$scan\kept.exe" }
Check 'learning: at the end, an unknown running program waits for a parent' ($row.unchecked -and $row.group -eq 'Always') "$($row | ConvertTo-Json -Compress)"
$late = Start-Process "$scan\late.exe" -ArgumentList '-n 300 127.0.0.1' -PassThru -WindowStyle Hidden
for ($i = 0; $i -lt 60 -and -not $late.HasExited; $i++) { Start-Sleep 1 }
Check 'learning: after the end, one started later is closed' ($late.HasExited -and -not $kept.HasExited) "late closed: $($late.HasExited), kept closed: $($kept.HasExited)"

# Uninstalling from the Parent panel: with blocking on, the uninstaller and what it starts stay open, and nothing else does.
New-Item -ItemType Directory -Force "$scan\old" | Out-Null
Copy-Item (Join-Path $env:WINDIR 'System32\ping.exe') "$scan\old\part.exe"
Copy-Item (Join-Path $env:WINDIR 'System32\ping.exe') "$scan\other.exe"
# Starts another program and ends at once, as many uninstallers do. Its own few lines, because cmd.exe is part of Windows.
@'
public static class Remove
{
    public static void Main(string[] args)
    {
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(args[0], "-n 200 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true });
        System.Threading.Thread.Sleep(4000);
    }
}
'@ | Set-Content "$scan\old\remove.cs"
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo "/out:$scan\old\remove.exe" "$scan\old\remove.cs" | Write-Host
$reply = Send-FocusGuard @{ command = 'uninstalling'; itemName = 'Old app'; exePath = "$scan\old\remove.exe" }
Check 'uninstalling: it needs the PIN' (-not $reply.ok -and -not $reply.uninstallId)
$reply = Send-FocusGuard @{ command = 'uninstalling'; pin = '4821'; itemName = 'Old app'; exePath = (Join-Path $env:ProgramFiles 'FocusGuard\FocusGuard.Service.exe') }
Check 'uninstalling: never FocusGuard itself' (-not $reply.ok)
$reply = Send-FocusGuard @{ command = 'uninstalling'; pin = '4821'; itemName = 'Old app'; exePath = "$scan\old\remove.exe" }
$id = $reply.uninstallId
Check 'uninstalling: a parent can begin it' ($reply.ok -and $id) "$($reply.error)"
$remove = Start-Process "$scan\old\remove.exe" -ArgumentList "`"$scan\old\part.exe`"" -PassThru -WindowStyle Hidden
Send-FocusGuard @{ command = 'uninstallStarted'; uninstallId = $id; processId = $remove.Id } | Out-Null
# Another copy, which the panel didn't start.
$null = Start-Process "$scan\old\remove.exe" -ArgumentList "`"$scan\old\part.exe`"" -PassThru -WindowStyle Hidden
$other = Start-Process "$scan\other.exe" -ArgumentList '-n 200 127.0.0.1' -PassThru -WindowStyle Hidden
Start-Sleep 2
for ($i = 0; $i -lt 60 -and (-not $other.HasExited -or @(Get-Process part -ErrorAction SilentlyContinue).Count -gt 1); $i++) { Start-Sleep 1 }
Start-Sleep 5
$part = @(Get-Process part -ErrorAction SilentlyContinue)
Check 'uninstalling: another program is still closed' $other.HasExited
Check 'uninstalling: only what that uninstaller started stays open' ($remove.HasExited -and $part.Count -eq 1) "uninstaller ended: $($remove.HasExited), parts: $($part.Count), after $i s"
$reply = Send-FocusGuard @{ command = 'uninstallEnded'; uninstallId = 'wrong'; enabled = $true }
Check 'uninstalling: nobody else can say that it has gone' (-not $reply.ok)
$part | Stop-Process -Force
Start-Sleep 1
Remove-Item "$scan\old" -Recurse -Force
$reply = Send-FocusGuard @{ command = 'uninstallEnded'; uninstallId = $id; enabled = $true }
Check 'uninstalling: the end is noted' $reply.ok "$($reply.error)"

Send-FocusGuard @{ command = 'setEnabled'; pin = '4821'; enabled = $false } | Out-Null
Send-FocusGuard @{ command = 'setStartup'; pin = '4821'; enabled = $true } | Out-Null
(Send-FocusGuard @{ command = 'status' }).status.recentBlocks | ForEach-Object { Write-Host "NOTE  closed so far: $($_.itemName) at $($_.at) $($_.reason)" }
$blocked, $learned, $kept, $late | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 1
Remove-Item $scan -Recurse -Force -ErrorAction SilentlyContinue

# Everyday tools go into Utilities when they are the maker's own, and a program that only has a tool's name doesn't.
$tools = @{ '7-Zip' = @("$env:ProgramFiles\7-Zip\7zFM.exe") }
foreach ($get in @('winrar', 'WinRAR', "$env:ProgramFiles\WinRAR\WinRAR.exe"), @('notepadplusplus.install', 'Notepad++', "$env:ProgramFiles\Notepad++\notepad++.exe"),
        @('foxitreader', 'Foxit PDF Reader', "$env:ProgramFiles\Foxit Software\Foxit PDF Reader\FoxitPDFReader.exe"),
        @('adobereader', 'Adobe Acrobat', "$env:ProgramFiles\Adobe\Acrobat DC\Acrobat\Acrobat.exe")) {
    choco install $get[0] -y --no-progress --limit-output --execution-timeout 400 *> "$env:TEMP\choco.txt"
    if (Test-Path $get[2]) { $tools[$get[1]] = @($get[2]) }
    else { Write-Host "NOTE  $($get[1]) could not be installed here: $((Get-Content "$env:TEMP\choco.txt" | Where-Object { $_.Trim() } | Select-Object -Last 6) -join ' / ')" }
}
$fake = Join-Path $env:TEMP 'fgtool'
New-Item -ItemType Directory $fake -Force | Out-Null
Copy-Item (Join-Path $env:WINDIR 'System32\PING.EXE') "$fake\7zFM.exe"
$opened = @(Start-Process "$fake\7zFM.exe" -ArgumentList '-n 120 127.0.0.1' -PassThru -WindowStyle Hidden)
foreach ($name in $tools.Keys) {
    $file = $tools[$name][0]
    $signature = Get-AuthenticodeSignature $file
    Write-Host "TOOL  $name $((Get-Item $file).VersionInfo.FileVersion) $($signature.Status) $($signature.SignerCertificate.Subject) $((Get-FileHash $file).Hash)"
    $opened += Start-Process $file -PassThru
}
Start-Sleep -Seconds 15
$apps = (Send-FocusGuard @{ command = 'status' }).status.seenApps
foreach ($name in $tools.Keys) {
    $row = $apps | Where-Object { $_.path -eq $tools[$name][0] }
    Check "$name goes into Utilities" ($row.groupId -eq 'utilities' -and $row.groupAlways) ($row | ConvertTo-Json -Compress)
}
$row = $apps | Where-Object { $_.path -eq "$fake\7zFM.exe" }
Check "a program with a tool's name stays unsorted" ($row -and -not $row.ruleId) ($row | ConvertTo-Json -Compress)
$opened | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 1
Remove-Item $fake -Recurse -Force -ErrorAction SilentlyContinue

# The service itself, which has looked at every program once a second since it was installed, agrees.
$moved = (Send-FocusGuard @{ command = 'activity'; pin = '4821' }).activity | Where-Object { $_.detail -like '*its file was moved*' -and $_.detail -notlike '*fgrun-*' }
Check 'the service found no moved programs' (-not $moved) (($moved | ForEach-Object { $_.detail }) -join '; ')

# Leaving maintenance must not look like a frozen service: the same processes keep running and nothing is alerted.
# Asked of Windows' services, because the self-check and the health check run the same program for a moment.
function ServiceProcesses { (Get-CimInstance Win32_Service -Filter "Name like 'FocusGuard%'" | Sort-Object Name).ProcessId -join ',' }
$ids = ServiceProcesses
Start-Sleep -Seconds 25 # the Today counts are worked out at most every 20 seconds
$alerts = (Send-FocusGuard @{ command = 'status' }).status.alertsToday
$reply = Send-FocusGuard @{ command = 'maintenance'; pin = '4821'; minutes = 10 }
Check 'maintenance accepted' ([bool]$reply.ok) "$($reply.error)"
Start-Sleep -Seconds 3
Check 'maintenance unlocks the program folder' ((Get-Acl (Join-Path $env:ProgramFiles 'FocusGuard')).Owner -notmatch 'SYSTEM') (Get-Acl (Join-Path $env:ProgramFiles 'FocusGuard')).Owner
Start-Sleep -Seconds 90
$reply = Send-FocusGuard @{ command = 'endMaintenance'; pin = '4821' }
Check 'maintenance ended' ([bool]$reply.ok) "$($reply.error)"
Test-DataLocked 'after a pause'
Start-Sleep -Seconds 60
$after = ServiceProcesses
Check 'same services after maintenance' ($ids -eq $after) "before $ids, after $after"
$alertsAfter = (Send-FocusGuard @{ command = 'status' }).status.alertsToday
Check 'no alerts after maintenance' ($alertsAfter -eq $alerts) "before $alerts, after $alertsAfter"
if ($alertsAfter -ne $alerts) {
    (Send-FocusGuard @{ command = 'activity'; pin = '4821' }).activity |
        Select-Object -Last 8 | ForEach-Object { Write-Host "ALERT $($_.at) $($_.kind) $($_.itemName): $($_.detail)" }
}

# The protected settings copies are put back if they are removed, and nothing is said about them until then.
$said = (Send-FocusGuard @{ command = 'activity'; pin = '4821' }).activity | Where-Object { $_.detail -like '*protected copy of the settings*' }
Check 'no alert about the copies in normal use' (-not $said) (($said | ForEach-Object { "$($_.at)" }) -join ', ')
# They are counted in the same script that removes them, because the service can put them back a moment later.
$gone = Get-Copies "Remove-Item -Recurse -Force '$($copies -join "', '")'; "
Start-Sleep -Seconds 40
Check 'protected copies put back' (($gone -lt 2) -and (Get-Copies) -eq 2) "$gone left at first"

# With the settings files and the first copy deleted at once, the old PIN still works and there is no way to choose a new one.
# The services are ended first, or a running one puts the files back before it can lose them.
# Windows starts them again after a second, so if one was back before the files were gone, it is done again.
Invoke-AsSystem "foreach (`$try in 1..5) { `$running = Get-Process FocusGuard.Service -ErrorAction SilentlyContinue | Where-Object SessionId -eq 0; `$running | Stop-Process -Force; `$running | Wait-Process -Timeout 5; Remove-Item -Force '$data\config.json*'; Remove-Item -Recurse -Force '$($copies[0])' -ErrorAction SilentlyContinue; if (-not (Get-Process FocusGuard.Service -ErrorAction SilentlyContinue | Where-Object SessionId -eq 0)) { break }; 'a service was back too soon, try ' + `$try }" | ForEach-Object { Write-Host "NOTE  $_" }
Start-Sleep -Seconds 20
$reply = Send-FocusGuard @{ command = 'makeReport'; pin = '4821' }
Check 'the PIN still works after the settings were deleted' ([bool]$reply.ok) "$($reply.error)"
# A first copy that someone made up doesn't beat the real settings.
Invoke-AsSystem "`$made = (Get-ItemProperty '$($copies[0])').Config | ConvertFrom-Json; `$made.parentPin.hash = 'AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA='; Set-ItemProperty '$($copies[0])' -Name Config -Value (`$made | ConvertTo-Json -Depth 20); Get-Process FocusGuard.Service | Where-Object SessionId -eq 0 | Stop-Process -Force" | ForEach-Object { Write-Host "NOTE  $_" }
Start-Sleep -Seconds 20
$reply = Send-FocusGuard @{ command = 'makeReport'; pin = '4821' }
Check 'a made-up first copy is not used' ([bool]$reply.ok) "$($reply.error)"
$owner = Invoke-AsSystem "(Get-Acl '$data\config.json').Owner"
Check 'the settings file belongs to SYSTEM' ("$owner" -match 'SYSTEM') "$owner"
$reply = Send-FocusGuard @{ command = 'setPin'; newPin = '9999' }
$restored = Get-WinEvent -FilterHashtable @{ LogName = 'Application'; Level = 3; StartTime = (Get-Date).AddMinutes(-3) } -ErrorAction SilentlyContinue | Where-Object { $_.Message -like '*restored them from the protected copy*' }
Check 'the settings came back from the spare copy' ([bool]$restored)
Check 'no new PIN without the old one' (-not $reply.ok)
$first = 9999 | & $service configure --pin - 2>&1; $code = $LASTEXITCODE
Check 'Setup cannot start again with a new PIN' ($code -eq 3) "exit $code $first"
$took = Measure-Command { '1111' | & $service verify-pin - | Out-Null; $script:wrong = $LASTEXITCODE; '4821' | & $service verify-pin - | Out-Null; $script:right = $LASTEXITCODE }
Check 'Setup can check the old PIN, slowly' ($wrong -eq 3 -and $right -eq 0 -and $took.TotalSeconds -ge 20) "wrong $wrong, right $right, $([int]$took.TotalSeconds) s"

# The program folder is locked: only SYSTEM can change it, and a file that is deleted anyway is put back.
$programDir = Join-Path $env:ProgramFiles 'FocusGuard'
# Maintenance (above) unlocks it for Setup; it is locked again within a minute or so of maintenance ending.
for ($i = 0; $i -lt 18 -and -not ((Get-Acl $programDir).Owner -match 'SYSTEM'); $i++) { Start-Sleep -Seconds 5 }
$programAcl = Get-Acl $programDir
$adminWrite = $programAcl.Access | Where-Object {
    $_.IdentityReference.Translate([Security.Principal.SecurityIdentifier]).Value -eq 'S-1-5-32-544' -and
    ($_.FileSystemRights -band [Security.AccessControl.FileSystemRights]::Write) }
Check 'program folder owned by SYSTEM' ($programAcl.Owner -match 'SYSTEM') $programAcl.Owner
Check 'program folder: administrators can only read' (-not $adminWrite) (($programAcl.Access | ForEach-Object { "$($_.IdentityReference) $($_.FileSystemRights)" }) -join '; ')
$shutOutAt = Get-Date # from here until the folder is locked again, a FocusGuard program may fail to start
$victim = Join-Path $programDir 'FocusGuard.Service.deps.json'
Remove-Item $victim -Force -ErrorAction SilentlyContinue
Check 'an administrator cannot delete a program file' (Test-Path $victim)
takeown /F $victim /A | Out-Null
icacls $victim /grant '*S-1-5-32-544:F' /Q | Out-Null
Remove-Item $victim -Force -ErrorAction SilentlyContinue
$gone = -not (Test-Path $victim)
$back = $false
for ($i = 0; $i -lt 20 -and -not $back; $i++) { Start-Sleep -Seconds 5; $back = Test-Path $victim }
Check 'a deleted program file is put back' ($gone -and $back) "deleted=$gone back=$back"
# Taking the folder and shutting SYSTEM out doesn't stop FocusGuard locking it again.
takeown /F $programDir /A | Out-Null
icacls $programDir /deny '*S-1-5-18:(OI)(CI)F' /Q | Out-Null
$relocked = $false
for ($i = 0; $i -lt 20 -and -not $relocked; $i++) { Start-Sleep -Seconds 5; $relocked = ((Get-Acl $programDir).Owner -match 'SYSTEM') -and -not ((Get-Acl $programDir).Access | Where-Object { $_.AccessControlType -eq 'Deny' }) }
Check 'program folder locked again after SYSTEM was shut out' $relocked
$relockedAt = Get-Date

# Both services frozen together are woken by the scheduled health check.
schtasks.exe /Query /TN 'FocusGuard Health Check' 2>$null | Out-Null
Check 'health check task exists' ($LASTEXITCODE -eq 0)
Add-Type -Name Freeze -Namespace FG -MemberDefinition '[DllImport("ntdll.dll")] public static extern int NtSuspendProcess(IntPtr h); [DllImport("kernel32.dll")] public static extern IntPtr OpenProcess(uint a, bool i, int p);'
$frozen = Get-Process FocusGuard.Service | Where-Object { $_.SessionId -eq 0 }
foreach ($p in $frozen) { [void][FG.Freeze]::NtSuspendProcess([FG.Freeze]::OpenProcess(0x0800, $false, $p.Id)) }
$beat = Join-Path $env:ProgramData 'FocusGuard\heartbeat-enforcer.txt'
$before = Read-Locked $beat
$awake = $false
for ($i = 0; $i -lt 40 -and -not $awake; $i++) { Start-Sleep -Seconds 5; $awake = (Read-Locked $beat) -ne $before }
Check 'both services frozen together come back' $awake
Start-Sleep -Seconds 10
$reply = Send-FocusGuard @{ command = 'activity'; pin = '4821' }
Check 'the pause is noted in Activity' (($reply.activity | Where-Object { $_.detail -like '*paused*' }).Count -gt 0) "$($reply.error)"

# A frozen or ended service comes back.
$before = (Get-Service FocusGuard).Status
Get-Process FocusGuard.Service | Where-Object { $_.SessionId -eq 0 } | Select-Object -First 1 | Stop-Process -Force
Start-Sleep -Seconds 15
Check 'services come back after End task' (((Get-Service FocusGuard).Status -eq 'Running') -and ((Get-Service FocusGuardGuard).Status -eq 'Running'))

# Apps that start with the PC: a blocked one is turned off as Task Manager would, an allowed one and Windows' own are not.
$startApps = 'C:\fgtest\startup apps'
New-Item -ItemType Directory -Force $startApps | Out-Null
foreach ($name in 'game', 'chat', 'homework', 'choice') { Copy-Item (Get-Command dotnet).Source (Join-Path $startApps "$name.exe") }
$run = 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run'
$approved = 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved'
$sharedRun = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run'
$sharedApproved = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run'
function Get-Startup($key, $name) { ((Get-ItemProperty $key -Name $name -ErrorAction SilentlyContinue).$name | Where-Object { $null -ne $_ } | ForEach-Object { $_.ToString('x2') }) -join '' }
foreach ($key in $run, "$approved\Run", "$approved\StartupFolder", $sharedRun, $sharedApproved) { if (-not (Test-Path $key)) { New-Item -Force $key | Out-Null } }
Set-ItemProperty $run 'fg game' "$startApps\game.exe --silent"          # No quotes round a path with a space.
Set-ItemProperty $run 'fg homework' "`"$startApps\homework.exe`""
Set-ItemProperty $run 'fg windows' "$env:WINDIR\System32\notepad.exe"
Set-ItemProperty $run 'fg choice' "`"$startApps\choice.exe`""
Set-ItemProperty $sharedRun 'fg shared' "`"$startApps\chat.exe`""
Set-ItemProperty "$approved\Run" 'fg game' ([byte[]](2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0)) -Type Binary
Set-ItemProperty "$approved\Run" 'fg choice' ([byte[]](3, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8)) -Type Binary # Already off, by choice.
# Task Scheduler: a blocked program's task, an allowed one's, and one that was already off.
$person = New-ScheduledTaskPrincipal -UserId "$env:USERDOMAIN\$env:USERNAME" -LogonType Interactive
foreach ($name in 'game', 'homework', 'choice') { Register-ScheduledTask "fg $name" -Principal $person -Trigger (New-ScheduledTaskTrigger -AtLogOn) -Action (New-ScheduledTaskAction -Execute "$startApps\$name.exe" -Argument '--info') | Out-Null }
Register-ScheduledTask 'fg shared' -Principal (New-ScheduledTaskPrincipal -GroupId 'S-1-5-32-545') -Trigger (New-ScheduledTaskTrigger -Daily -At 3am) -Action (New-ScheduledTaskAction -Execute "$startApps\chat.exe") | Out-Null
Disable-ScheduledTask 'fg choice' | Out-Null
function Test-Off($name) { (Get-ScheduledTask "fg $name").State -eq 'Disabled' }
# An entry whose name is too long to note mustn't stop the others being looked at.
$longName = 'a' * 16370
$userRun = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('SOFTWARE\Microsoft\Windows\CurrentVersion\Run', $true)
$userRun.SetValue($longName, "`"$startApps\game.exe`"")
$link = (New-Object -ComObject WScript.Shell).CreateShortcut((Join-Path ([Environment]::GetFolderPath('Startup')) 'fg chat.lnk'))
$link.TargetPath = "$startApps\chat.exe"; $link.Save()
Send-FocusGuard @{ command = 'setDefaultGroup'; pin = '4821'; group = 'Always' } | Out-Null # This machine's own programs must keep running.
foreach ($name in 'game', 'chat', 'choice') { Send-FocusGuard @{ command = 'setAppGroup'; pin = '4821'; exePath = "$startApps\$name.exe"; group = 'Blocked' } | Out-Null }
Start-Sleep -Seconds 5
Check 'start-up: nothing stopped before blocking is on' ((Get-Startup "$approved\Run" 'fg game') -like '02*') (Get-Startup "$approved\Run" 'fg game')
Send-FocusGuard @{ command = 'setEnabled'; pin = '4821'; enabled = $true } | Out-Null
Start-Sleep -Seconds 8
Check 'start-up: blocked app stopped' ((Get-Startup "$approved\Run" 'fg game') -like '03*') (Get-Startup "$approved\Run" 'fg game')
Check 'start-up: blocked shortcut stopped' ((Get-Startup "$approved\StartupFolder" 'fg chat.lnk') -like '03*') (Get-Startup "$approved\StartupFolder" 'fg chat.lnk')
Check 'start-up: blocked shared app stopped' ((Get-Startup $sharedApproved 'fg shared') -like '03*') (Get-Startup $sharedApproved 'fg shared')
Check 'start-up: scheduled tasks of blocked apps stopped' ((Test-Off 'game') -and (Test-Off 'shared')) "game $(Test-Off 'game'), shared $(Test-Off 'shared')"
Check 'start-up: an allowed app''s task left alone' (-not (Test-Off 'homework'))
$userRun.DeleteValue($longName, $false); $userRun.Dispose()
Check 'start-up: allowed app left alone' ((Get-Startup "$approved\Run" 'fg homework') -eq '')
Check 'start-up: Windows program left alone' ((Get-Startup "$approved\Run" 'fg windows') -eq '')
Check 'start-up: FocusGuard left alone' ((Get-Startup $sharedApproved 'FocusGuard') -notlike '03*')
Check 'start-up: entry itself kept' ((Get-ItemProperty $run).'fg game' -eq "$startApps\game.exe --silent")
$names = (Send-FocusGuard @{ command = 'status' }).status.startupStopped
Check 'start-up: panel is told which' (@($names).Count -ge 1) "$names"
$notesNow = Get-ItemProperty 'HKLM:\SOFTWARE\FocusGuard\StartupApps'
Check 'start-up: the note says which program' (@($notesNow.PSObject.Properties | Where-Object { $_.Name -like '*|fg game' -and $_.Value -like "*|$startApps\game.exe" }).Count -eq 1)
Write-Host "NOTE  stopped from starting with the PC: $($names -join ', ')"
$reply = Send-FocusGuard @{ command = 'setStartup'; enabled = $false }
Check 'start-up: turning it off needs the PIN' (-not $reply.ok)
Send-FocusGuard @{ command = 'setAppGroup'; pin = '4821'; exePath = "$startApps\game.exe"; group = 'Always' } | Out-Null
Start-Sleep -Seconds 5
Check 'start-up: put back when allowed' ((Get-Startup "$approved\Run" 'fg game') -eq '020000000000000000000000') (Get-Startup "$approved\Run" 'fg game')
Check 'start-up: scheduled task put back when allowed' (-not (Test-Off 'game'))
Send-FocusGuard @{ command = 'setStartup'; pin = '4821'; enabled = $false } | Out-Null
Start-Sleep -Seconds 5
Check 'start-up: put back when turned off' (((Get-Startup "$approved\StartupFolder" 'fg chat.lnk') -eq '') -and ((Get-Startup $sharedApproved 'fg shared') -eq ''))
Check 'start-up: scheduled task put back when turned off, and one already off is kept' (-not (Test-Off 'shared') -and (Test-Off 'choice'))
Check 'start-up: a choice made before is kept' ((Get-Startup "$approved\Run" 'fg choice') -eq '030000000102030405060708') (Get-Startup "$approved\Run" 'fg choice')
Send-FocusGuard @{ command = 'setStartup'; pin = '4821'; enabled = $true } | Out-Null
Start-Sleep -Seconds 5
Check 'start-up: stopped again before uninstall' ((Get-Startup $sharedApproved 'fg shared') -like '03*')
Remove-ItemProperty $run 'fg choice'; Set-ItemProperty $run 'fg gone' "`"$startApps\choice.exe`""
Send-FocusGuard @{ command = 'setDefaultGroup'; pin = '4821'; group = 'Always' } | Out-Null # Makes it look again now.
Start-Sleep -Seconds 4
$goneStopped = (Get-Startup "$approved\Run" 'fg gone') -like '03*'
Remove-ItemProperty $run 'fg gone'
Send-FocusGuard @{ command = 'setDefaultGroup'; pin = '4821'; group = 'Always' } | Out-Null
Start-Sleep -Seconds 4
Check 'start-up: a removed app is forgotten' ($goneStopped -and (Get-Startup "$approved\Run" 'fg gone') -eq '') "$goneStopped $(Get-Startup "$approved\Run" 'fg gone')"

# An account that isn't signed in, with two apps turned off as FocusGuard does it. Uninstalling has to load its settings.
$awayPassword = 'Fg-' + [guid]::NewGuid().ToString('N').Substring(0, 12) + '!'
$away = New-LocalUser 'fgaway' -Password (ConvertTo-SecureString $awayPassword -AsPlainText -Force)
$awaySid = $away.SID.Value
$awayApproved = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run'
$awayStore = 'Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData\Fg.Test_abc\Task'
"reg add `"HKCU\$awayApproved`" /v away /t REG_BINARY /d 030000000000000000000000 /f`r`nreg add `"HKCU\Software\Classes\$awayStore`" /v State /t REG_DWORD /d 1 /f" |
    Set-Content -Encoding ascii C:\fgtest\away.cmd
Start-Process cmd.exe -ArgumentList '/c C:\fgtest\away.cmd' -LoadUserProfile -Wait -WorkingDirectory C:\Windows `
    -Credential (New-Object PSCredential('fgaway', (ConvertTo-SecureString $awayPassword -AsPlainText -Force)))
for ($i = 0; $i -lt 60 -and ((Test-Path "Registry::HKEY_USERS\$awaySid") -or (Test-Path "Registry::HKEY_USERS\${awaySid}_Classes")); $i++) { Start-Sleep 1 }
Check 'start-up: the other account is signed out' (-not (Test-Path "Registry::HKEY_USERS\$awaySid"))
$notes = 'HKLM:\SOFTWARE\FocusGuard\StartupApps'
Set-ItemProperty $notes 'S-1-5-21-1-2-3-4444|Run|nobody' ';Nobody' # An account that no longer exists comes first.
Set-ItemProperty $notes "$awaySid|Run|away" '020000000000000000000000;Away'
Set-ItemProperty $notes "$awaySid|Store|Fg.Test_abc\Task" ';Away'

# The service log must have no unhandled errors.
$errors = Get-WinEvent -FilterHashtable @{ LogName = 'Application'; Level = 1, 2; StartTime = (Get-Date).AddMinutes(-10) } -ErrorAction SilentlyContinue |
    Where-Object { $_.ProviderName -like '*FocusGuard*' -or $_.Message -like '*FocusGuard*' } |
    # While its files were deleted or SYSTEM was shut out (above), FocusGuard can't load them, so a start then fails.
    Where-Object { -not ($shutOutAt -and $_.TimeCreated -ge $shutOutAt -and $_.TimeCreated -le $relockedAt.AddSeconds(5)) }
foreach ($e in $errors) { Write-Host "EVENT $($e.TimeCreated) $($e.ProviderName): $($e.Message)" }
# Warnings are shown but don't fail the run (for example what the hosting sent when a signature check failed).
$warnings = Get-WinEvent -FilterHashtable @{ LogName = 'Application'; Level = 3 } -ErrorAction SilentlyContinue |
    Where-Object { $_.ProviderName -like '*FocusGuard*' } | ForEach-Object { $_.Message }
$warnings | ForEach-Object { Write-Host "WARNING $_" }
Check 'Windows says when the PC sleeps' (-not ($warnings -like "*won't say when the PC sleeps*"))
Check 'Windows says when the screen turns on' (-not ($warnings -like "*won't say when the screen turns on*"))
Check 'no FocusGuard errors in the event log' (-not $errors)

# Without the service to unlock it, the uninstaller still get the data folder back.
$left = Join-Path $env:ProgramData 'fgleft'
Invoke-AsSystem "New-Item -ItemType Directory -Force '$left\phone' | Out-Null; Set-Content '$left\phone\one.json' 'x'; icacls '$left' /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(CI)RX' '*S-1-5-32-544:(OI)(IO)(RA,REA,RC)' /Q; icacls '$left\phone' /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' /Q; icacls '$left' /setowner '*S-1-5-18' /T /C /Q" | ForEach-Object { Write-Host "NOTE  $_" }
$locked = try { [IO.File]::ReadAllText("$left\phone\one.json"); $false } catch { $true }
# The uninstaller's own function; Setup's TakeBack takes the same steps.
$script = [Management.Automation.Language.Parser]::ParseFile("$out\uninstall.ps1", [ref]$null, [ref]$null)
Invoke-Expression ($script.Find({ $args[0] -is [Management.Automation.Language.FunctionDefinitionAst] -and $args[0].Name -eq 'Restore-Folder' }, $true).Extent.Text)
Restore-Folder $left
Remove-Item $left -Recurse -Force -ErrorAction SilentlyContinue
Check 'a locked data folder can be taken back without the service' ($locked -and -not (Test-Path $left)) "locked: $locked"

Push-Location $out
.\uninstall.ps1 -Pin 4821
Pop-Location
Check 'start-up: scheduled tasks put back by uninstall' (-not (Test-Off 'shared') -and (Test-Off 'choice'))
foreach ($name in 'game', 'homework', 'choice', 'shared') { Unregister-ScheduledTask "fg $name" -Confirm:$false }
Check 'start-up: put back by uninstall' (((Get-Startup "$approved\StartupFolder" 'fg chat.lnk') -eq '') -and ((Get-Startup $sharedApproved 'fg shared') -eq ''))
$awayFolder = (Get-ItemProperty "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\$awaySid").ProfileImagePath
Check 'start-up: the other account was let go again' (-not (Test-Path "Registry::HKEY_USERS\$awaySid") -and -not (Test-Path "Registry::HKEY_USERS\${awaySid}_Classes"))
reg load HKU\fgaway "$awayFolder\NTUSER.DAT" | Out-Null
reg load HKU\fgawayc "$awayFolder\AppData\Local\Microsoft\Windows\UsrClass.dat" | Out-Null
$awayRun = (reg query "HKU\fgaway\$awayApproved" /v away) -join ' '
$awayTask = (reg query "HKU\fgawayc\$awayStore" /v State) -join ' '
reg unload HKU\fgaway | Out-Null; reg unload HKU\fgawayc | Out-Null
Check 'start-up: put back for an account that is signed out' ($awayRun -match '020000000000000000000000') $awayRun
Check 'start-up: Store app put back for an account that is signed out' ($awayTask -match '0x2') $awayTask
Check 'services removed' (-not (Get-Service FocusGuard -ErrorAction SilentlyContinue))
Check 'program folder removed' (-not (Test-Path (Join-Path $env:ProgramFiles 'FocusGuard')))
Check 'settings copies removed' (-not (Test-Path 'HKLM:\SOFTWARE\FocusGuard') -and -not (Test-Path 'HKLM:\SOFTWARE\FocusGuardRecovery'))
Check 'data folder removed' (-not (Test-Path $data))
schtasks.exe /Query /TN 'FocusGuard Health Check' 2>$null | Out-Null
Check 'health check task removed' ($LASTEXITCODE -ne 0)
Check 'Safe Mode entries removed' (-not (Test-Path 'HKLM:\SYSTEM\CurrentControlSet\Control\SafeBoot\Minimal\FocusGuard'))

Remove-Item $scan -Recurse -Force -ErrorAction SilentlyContinue

if ($failures.Count -gt 0) { Write-Host "$($failures.Count) check(s) failed: $($failures -join ', ')"; exit 1 }
Write-Host 'All Windows checks passed.'
exit 0 # The last command's own exit code (schtasks says 1 when the task is gone) isn't the result.
