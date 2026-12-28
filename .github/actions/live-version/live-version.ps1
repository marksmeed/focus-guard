# With -Feed: reads the live update feed into live/latest.json and says which version it names.
# Without: makes sure live/live.zip is the file that feed names, downloading it only if it isn't there yet.
# With -Setup: downloads the live Setup to live/FocusGuard-Setup.exe. The feed doesn't name it, so the check that uses it
# also checks that it is FocusGuard's own.
param([switch] $Feed, [switch] $Setup, [string] $Site = 'https://focusguard.uk', [int] $Wait = 10)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
New-Item -ItemType Directory -Force live | Out-Null
$saved = 'live/latest.json'; $zip = 'live/live.zip'

if ($Feed) {
    # The hosting sometimes answers a test PC with a robot-check page instead of the feed. Try again for a minute, and say what came back.
    for ($try = 1; $try -le 6; $try++) {
        try {
            $text = (Invoke-WebRequest "$Site/updates/latest.json" -Headers @{ 'Cache-Control' = 'no-cache' }).Content
            $live = $text | ConvertFrom-Json -ErrorAction Stop
            if ($live.url -and $live.version -match '^[\d.]+$' -and $live.sha256 -match '^[0-9a-f]{64}$') {
                Set-Content $saved $text
                Write-Host "Live version: $($live.version)"
                "version=$($live.version)", "sha256=$($live.sha256)" | Add-Content $env:GITHUB_OUTPUT
                exit 0
            }
        } catch { $text = $_.Exception.Message }
        Write-Host "NOTE  try $try`: the update feed answered: $(([string]$text).Substring(0, [Math]::Min(200, ([string]$text).Length)))"
        if ($try -lt 6) { Start-Sleep -Seconds $Wait }
    }
    throw 'The update feed could not be read.'
}

if ($Setup) {
    $file = 'live/FocusGuard-Setup.exe'
    # A robot-check page is a few KB, and must not be kept as if it were Setup.
    for ($try = 1; $try -le 6; $try++) {
        try { Invoke-WebRequest "$Site/download/FocusGuard-Setup.exe" -OutFile $file } catch { Write-Host "NOTE  try $try`: $($_.Exception.Message)" }
        if ((Test-Path $file) -and (Get-Item $file).Length -gt 10MB) { Write-Host 'NOTE  the live Setup was downloaded'; exit 0 }
        Remove-Item $file -ErrorAction SilentlyContinue
        if ($try -lt 6) { Start-Sleep -Seconds $Wait }
    }
    throw 'The live Setup could not be downloaded.'
}

$live = Get-Content $saved -Raw | ConvertFrom-Json
function Test-Zip { (Test-Path $zip) -and (Get-FileHash $zip -Algorithm SHA256).Hash -eq $live.sha256 }
if (Test-Zip) { Write-Host 'NOTE  the live version was kept from an earlier run'; exit 0 }
Invoke-WebRequest $live.url -OutFile $zip
if (-not (Test-Zip)) { Remove-Item $zip; throw 'The downloaded version is not the one the feed names.' }
Write-Host 'NOTE  the live version was downloaded'
exit 0
