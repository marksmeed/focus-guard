# Installs the live release from focusguard.uk the way an older PC has it, then updates it to this build with
# the same command the automatic updater uses, and checks the result: services running, the new version in
# place, settings kept, the old "Users can read" entry gone, and the Parent panel asked to open again.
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

$feed = Invoke-RestMethod 'https://focusguard.uk/updates/latest.json'
Write-Host "Live version: $($feed.version)"
$old = 'C:\fgold'
New-Item -ItemType Directory -Force $old | Out-Null
Invoke-WebRequest $feed.url -OutFile "$old\old.zip"
Expand-Archive "$old\old.zip" "$old\files" -Force

# An install from before the folder lock-down: Users could read the settings folder.
$data = Join-Path $env:ProgramData 'FocusGuard'
New-Item -ItemType Directory -Force $data | Out-Null
icacls $data /grant '*S-1-5-32-545:(OI)(CI)RX' | Out-Null

Push-Location "$old\files"
.\install.ps1 -Pin 4821
Pop-Location
Start-Sleep -Seconds 20
Check 'old version running' ((Get-Service FocusGuard).Status -eq 'Running')
$before = Send-FocusGuard @{ command = 'status' }
Write-Host "Before: version $($before.status.appVersion)"

# What the updater does: pause the watchdogs, then start apply-update from the new files.
$reply = Send-FocusGuard @{ command = 'maintenance'; pin = '4821'; minutes = 10 }
Check 'maintenance accepted' ([bool]$reply.ok) "$($reply.error)"
Start-Sleep -Seconds 4
$new = 'C:\fgnew'
Copy-Item (Resolve-Path 'out/FocusGuard') $new -Recurse -Force
$installDir = Join-Path $env:ProgramFiles 'FocusGuard'
# The real updater runs as SYSTEM (started by the service), so run it as SYSTEM here too, through a one-off task.
$exe = Join-Path $new 'FocusGuard.Service.exe'
$action = New-ScheduledTaskAction -Execute $exe -Argument "apply-update `"$new`" `"$installDir`" --open-parent"
Register-ScheduledTask -TaskName 'FocusGuardUpdateTest' -Action $action -User 'SYSTEM' -RunLevel Highest -Force | Out-Null
Start-ScheduledTask -TaskName 'FocusGuardUpdateTest'
$deadline = (Get-Date).AddMinutes(4)
do { Start-Sleep -Seconds 3; $task = Get-ScheduledTask -TaskName 'FocusGuardUpdateTest' } while ($task.State -eq 'Running' -and (Get-Date) -lt $deadline)
$info = Get-ScheduledTaskInfo -TaskName 'FocusGuardUpdateTest'
Check 'apply-update finished' ($info.LastTaskResult -eq 0) "result $($info.LastTaskResult)"
Unregister-ScheduledTask -TaskName 'FocusGuardUpdateTest' -Confirm:$false
Start-Sleep -Seconds 20

foreach ($name in 'FocusGuard', 'FocusGuardGuard') {
    Check "service $name running after update" ((Get-Service $name).Status -eq 'Running')
}
$after = Send-FocusGuard @{ command = 'status' }
Write-Host "After: version $($after.status.appVersion)"
# By the files, not the version number: a branch can still carry the live version's number.
$wrong = Get-ChildItem $new -File -Filter 'FocusGuard.*' | Where-Object { $_.Extension -in '.dll', '.exe' } | Where-Object {
    $installed = Join-Path $installDir $_.Name
    -not (Test-Path $installed) -or (Get-FileHash $installed).Hash -ne (Get-FileHash $_.FullName).Hash }
Check 'the new files are installed' (-not $wrong) ($wrong.Name -join ', ')
Check 'the service answers with the new version' ($after.status.appVersion -eq (Get-Item (Join-Path $new 'FocusGuard.Service.dll')).VersionInfo.ProductVersion.Split('+')[0]) "$($after.status.appVersion)"
$verify = Start-Process (Join-Path $installDir 'FocusGuard.Service.exe') -ArgumentList 'verify-pin', '4821' -PassThru -Wait -NoNewWindow
Check 'settings and PIN kept' ($verify.ExitCode -eq 0) "exit $($verify.ExitCode)"
$acl = (Get-Acl $data).Access | ForEach-Object { $_.IdentityReference.Translate([Security.Principal.SecurityIdentifier]).Value }
Check 'old Users entry removed' (-not ($acl -contains 'S-1-5-32-545')) ($acl -join ',')
$log = Get-Content (Join-Path $data 'updates\update.log') -ErrorAction SilentlyContinue
Write-Host ($log | Select-Object -Last 8 | Out-String)
$flag = Test-Path (Join-Path $data 'tray\open-parent.flag')
Check 'Parent panel asked to reopen' ($flag -or ($log -match 'open')) ''

Push-Location $installDir
.\uninstall.ps1 -Pin 4821
Pop-Location
if ($failures.Count -gt 0) { Write-Host "$($failures.Count) check(s) failed: $($failures -join ', ')"; exit 1 }
Write-Host 'Update checks passed.'
