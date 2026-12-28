# Checks what FocusGuard says about the PC on Windows 11 itself, because Windows Server has no list of antivirus: as an
# ordinary administrator, as SYSTEM (which is how the service runs), and in Setup.
param([Parameter(Mandatory)] [string] $Build, [Parameter(Mandatory)] [string] $Setup)
$ErrorActionPreference = 'Stop'
$failures = @()
function Check([string] $name, [bool] $ok, [string] $detail) {
    if ($ok) { Write-Host "PASS  $name ($detail)" } else { Write-Host "FAIL  $name ($detail)"; $script:failures += $name }
}
$exe = (Resolve-Path "$Build\FocusGuard.Service.exe").Path
$listed = @(Get-CimInstance -Namespace root/SecurityCenter2 -ClassName AntiVirusProduct | ForEach-Object displayName)
Write-Host "NOTE  Windows Security lists: $($listed -join ', '); wscsvc is $((Get-Service wscsvc).Status)"
$os = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
$caption = (Get-CimInstance Win32_OperatingSystem).Caption -replace '^Microsoft ', ''
$windows = "$caption $($os.DisplayVersion) (build $($os.CurrentBuildNumber).$($os.UBR))"

function Look([string] $who, [string[]] $lines) {
    $said = ($lines | Where-Object { $_ -like 'windows=*' }) -replace '^windows=', ''
    Check "$who`: the Windows edition and version" ($said -eq $windows) "$said; Windows itself says $windows"
    # The older list has Defender under its old name.
    $said = ($lines | Where-Object { $_ -like 'antivirus listed=*' }) -replace '^antivirus listed=', ''
    Check "$who`: the antivirus Windows lists" ($listed.Count -gt 0 -and -not ($listed | Where-Object { $said -notlike "*$($_ -replace '^Windows Defender$', 'Microsoft Defender Antivirus') (*)*" })) $said
}
Look 'administrator' (& $exe check-app $exe)

$out = 'C:\fgfacts.txt'
Register-ScheduledTask fgfacts -User SYSTEM -RunLevel Highest -Force -Action (New-ScheduledTaskAction cmd.exe "/c `"`"$exe`" check-app `"$exe`" > $out`"") | Out-Null
Start-ScheduledTask fgfacts
$until = (Get-Date).AddSeconds(60)
do { Start-Sleep 1 } while ((Get-Date) -lt $until -and ((Get-ScheduledTask fgfacts).State -eq 'Running' -or -not (Test-Path $out)))
Unregister-ScheduledTask fgfacts -Confirm:$false
Look 'SYSTEM' (Get-Content $out)

# Setup is a .NET Framework program, as this Windows PowerShell is.
$reader = [Reflection.Assembly]::LoadFrom((Resolve-Path $Setup).Path).GetType('FocusGuard.Service.PcFactsReader', $true)
$facts = $reader.Assembly.GetType('FocusGuard.Core.PcFacts', $true)
$found = $reader.GetMethod('Antivirus').Invoke($null, @())
$words = $facts.GetMethod('Antivirus').Invoke($null, @($found, $null))
Look 'Setup' "windows=$($reader.GetMethod('Windows').Invoke($null, @()))", "antivirus listed=$words"
if ($failures) { throw "Failed: $($failures -join '; ')" }
