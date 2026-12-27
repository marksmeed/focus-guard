# Installs a DEBUG build that reads its update feeds from this machine, and checks beta versions for real: the switch, the
# look every 5 minutes, a full version that replaces a beta, and a bad beta that doesn't hold the full version back.
# The four versions differ only in their number. For a throwaway test machine.
$ErrorActionPreference = 'Stop'
$pin = '4821'
$failures = @()
Add-Type -AssemblyName System.IO.Compression.FileSystem
function Check([string] $name, [int] $seconds, [scriptblock] $test) {
    $until = (Get-Date).AddSeconds($seconds)
    do {
        try { if (& $test) { Write-Host "PASS  $name"; return } } catch { } # The service is away while it is replaced.
        Start-Sleep -Seconds 2
    } while ((Get-Date) -lt $until)
    $now = try { Status } catch { $null }
    Write-Host "FAIL  $name (version $($now.appVersion), $($now.updateStatus))"; $script:failures += $name
}
function Send([hashtable] $request) {
    $request.pin = $pin
    $pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', 'FocusGuard', [System.IO.Pipes.PipeDirection]::InOut)
    $pipe.Connect(5000)
    try {
        $writer = New-Object System.IO.StreamWriter($pipe); $writer.AutoFlush = $true
        $reader = New-Object System.IO.StreamReader($pipe)
        $writer.WriteLine(($request | ConvertTo-Json -Compress))
        return $reader.ReadLine() | ConvertFrom-Json
    } finally { $pipe.Dispose() }
}
function Status { (Send @{ command = 'status' }).status }

$out = 'C:\fgbeta'; $feeds = "$out\feeds"
New-Item -ItemType Directory -Force $feeds | Out-Null
# Only the service and Core carry the number that counts, so the rest is built once.
dotnet publish src/FocusGuard.Tray -c Debug -o "$out\tray" -p:Version=9.0.0 | Out-Null
foreach ($v in '9.0.0', '9.0.0.1', '9.1.0', '9.1.0.1') {
    Copy-Item "$out\tray" "$out\$v" -Recurse
    dotnet publish src/FocusGuard.Service -c Debug -o "$out\$v" "-p:Version=$v" | Out-Null
    if ($LASTEXITCODE) { throw "Version $v didn't build" }
    Copy-Item installer/*.ps1, installer/*.cmd "$out\$v"
    if ($v -ne '9.0.0') { [IO.Compression.ZipFile]::CreateFromDirectory("$out\$v", "$feeds\$v.zip", 'Fastest', $false) }
}

$key = [Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve+NamedCurves]::nistP256)
function Publish([string] $feed, [string] $version, [string] $sha = '') {
    $zip = "$feeds\$version.zip"
    $about = @{ version = $version; url = "http://localhost:8099/$version.zip"; sha256 = $sha; size = 1 }
    if (Test-Path $zip) {
        $about.size = (Get-Item $zip).Length
        if (-not $sha) { $about.sha256 = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLower() }
    }
    if ($feed -eq 'beta') { $about.channel = 'beta' }
    $bytes = [Text.Encoding]::UTF8.GetBytes(($about | ConvertTo-Json))
    [IO.File]::WriteAllBytes("$feeds\$feed.json.sig", $key.SignData($bytes, 'SHA256', [Security.Cryptography.DSASignatureFormat]::Rfc3279DerSequence))
    [IO.File]::WriteAllBytes("$feeds\$feed.json", $bytes)
}
[Environment]::SetEnvironmentVariable('FOCUSGUARD_UPDATES', 'http://localhost:8099/', 'Machine')
[Environment]::SetEnvironmentVariable('FOCUSGUARD_UPDATES_KEY', [Convert]::ToBase64String($key.ExportSubjectPublicKeyInfo()), 'Machine')
$server = Start-Process python -ArgumentList '-m', 'http.server', '8099', '--directory', $feeds -PassThru -WindowStyle Hidden -RedirectStandardError "$out\server.log"

try {
    Publish 'latest' '9.0.0' ('a' * 64)
    & "$out\9.0.0\install.ps1" -Pin $pin
    Check 'the first version runs' 60 { (Status).appVersion -eq '9.0.0' }
    Publish 'beta' '9.0.0.1'
    Send @{ command = 'checkForUpdates' } | Out-Null
    # Each check refreshes the lists from the website first, which can take GitHub's machines a minute or more.
    Check 'without the switch there is no beta' 240 { (Status).updateStatus -like 'Up to date*' }
    Remove-Item "$feeds\beta.json*"

    $reply = Send @{ command = 'setBetaUpdates'; enabled = $true }
    Check 'the switch turns on' 5 { $reply.ok -and (Status).betaUpdates }
    Check 'with beta versions, "Stop blocked apps from opening" comes on by itself' 15 { (Status).stopAppsOpening }
    Check 'no beta is there yet' 240 { (Status).updateStatus -like 'Up to date*' }
    Publish 'beta' '9.0.0.1'
    # Nobody asks for this one. The look every 5 minutes finds it.
    Check 'a new beta installs by itself' 480 { (Status).appVersion -eq '9.0.0.1' }
    Check 'the switch is still on' 5 { (Status).betaUpdates }

    # A higher beta whose zip isn't what its feed says, and a full version below it.
    Publish 'beta' '9.1.0.1' ('b' * 64)
    Publish 'latest' '9.1.0'
    Start-Sleep -Seconds 20
    Send @{ command = 'checkForUpdates' } | Out-Null
    Check 'the full version replaces the beta, though a bad beta is higher' 240 { (Status).appVersion -eq '9.1.0' }
    $asked = @(Select-String -Path "$out\server.log" -Pattern 'GET /9\.1\.0\.1\.zip').Count
    Check 'the bad beta was tried first' 1 { $asked -ge 1 }

    $reply = Send @{ command = 'setBetaUpdates'; enabled = $false }
    Publish 'latest' '9.0.0' ('a' * 64)
    Send @{ command = 'checkForUpdates' } | Out-Null
    Check 'with the switch off it looks' 240 { -not (Status).betaUpdates -and (Status).updateStatus -like 'Up to date*' }
    Check 'and never goes back a version' 5 { (Status).appVersion -eq '9.1.0' }
} finally {
    Stop-Process $server -ErrorAction SilentlyContinue
    Get-Content "$out\server.log" -ErrorAction SilentlyContinue | Select-Object -Last 60
}
if ($failures.Count -gt 0) { Write-Host "$($failures.Count) check(s) failed: $($failures -join ', ')"; exit 1 }
Write-Host 'Beta checks passed.'
