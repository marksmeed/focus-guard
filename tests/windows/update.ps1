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

# .github/actions/live-version puts it in live/.
if (-not (Test-Path live/live.zip)) { throw 'The live version is missing.' }
Write-Host "Live version: $((Get-Content live/latest.json -Raw | ConvertFrom-Json).version)"
$old = 'C:\fgold'
New-Item -ItemType Directory -Force $old | Out-Null
Expand-Archive live/live.zip "$old\files" -Force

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

$new = 'C:\fgnew'
Copy-Item (Resolve-Path 'out/FocusGuard') $new -Recurse -Force
$installDir = Join-Path $env:ProgramFiles 'FocusGuard'
$exe = Join-Path $new 'FocusGuard.Service.exe'
# What the updater does: pause the watchdogs, then start apply-update from the new files.
function Update-FocusGuard([string] $name, [scriptblock] $first = {}) {
    $reply = Send-FocusGuard @{ command = 'maintenance'; pin = '4821'; minutes = 10 }
    Check "$name`: maintenance accepted" ([bool]$reply.ok) "$($reply.error)"
    Start-Sleep -Seconds 4
    & $first
    # The real updater runs as SYSTEM (started by the service), so run it as SYSTEM here too, through a one-off task.
    $action = New-ScheduledTaskAction -Execute $exe -Argument "apply-update `"$new`" `"$installDir`" --open-parent"
    Register-ScheduledTask -TaskName 'FocusGuardUpdateTest' -Action $action -User 'SYSTEM' -RunLevel Highest -Force | Out-Null
    Start-ScheduledTask -TaskName 'FocusGuardUpdateTest'
    $deadline = (Get-Date).AddMinutes(4)
    do { Start-Sleep -Seconds 3; $task = Get-ScheduledTask -TaskName 'FocusGuardUpdateTest' } while ($task.State -eq 'Running' -and (Get-Date) -lt $deadline)
    $info = Get-ScheduledTaskInfo -TaskName 'FocusGuardUpdateTest'
    Check "$name`: apply-update finished" ($info.LastTaskResult -eq 0) "result $($info.LastTaskResult)"
    Unregister-ScheduledTask -TaskName 'FocusGuardUpdateTest' -Confirm:$false
}

# Something doesn't let one file be replaced: the whole old version stays, runs, and the reason is noted.
$held = Join-Path $installDir 'FocusGuard.Tray.dll'
# Not icacls: what it denies also covers waiting for the file, which stops it being read as well.
function Deny-Writing([string] $file) {
    $acl = Get-Acl $file
    foreach ($sid in 'S-1-5-18', 'S-1-5-32-544') {
        $who = New-Object System.Security.Principal.SecurityIdentifier($sid)
        $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule($who, 'WriteData, AppendData, Delete', 'Deny')))
    }
    [System.IO.FileSystemAclExtensions]::SetAccessControl((Get-Item $file), $acl)
    $written = $true
    try { [System.IO.File]::OpenWrite($file).Dispose() } catch { $written = $false }
    Check 'blocked file: it can be read but not written' (-not $written -and (Get-FileHash $file).Hash)
}
Update-FocusGuard 'blocked file' { Deny-Writing $held }
foreach ($name in 'FocusGuard', 'FocusGuardGuard') { Check "blocked file: $name runs again" ((Get-Service $name).Status -eq 'Running') }
$mixed = @(Get-ChildItem "$old\files" -Recurse -File -Include *.dll, *.exe | Where-Object {
    $there = Join-Path $installDir $_.FullName.Substring("$old\files".Length + 1)
    (Test-Path $there) -and (Get-FileHash $there).Hash -ne (Get-FileHash $_.FullName).Hash } | ForEach-Object Name)
Check 'blocked file: no parts of the new version are left' ($mixed.Count -eq 0) ($mixed -join ', ')
# From 0.9.4 on, the version that was put back tells the parent when it starts, and deletes the note.
for ($i = 0; $i -lt 10; $i++) {
    $told = (Send-FocusGuard @{ command = 'activity'; pin = '4821' }).activity | Where-Object { "$($_.detail)" -match 'FocusGuard\.Tray\.dll' } | Select-Object -First 1
    $note = if ($told) { "told: $($told.detail)" } else { "$(Read-Locked (Join-Path $data 'updates\failed-note.txt'))" }
    if ($note) { break }
    Start-Sleep -Seconds 3
}
Write-Host "NOTE  $note"
Check 'blocked file: the reason is noted' ($note -match 'FocusGuard\.Tray\.dll') $note
Write-Host (Read-Locked (Join-Path $data 'updates\update.log') | Out-String)
# Pausing FocusGuard for the next update gives its files their normal permissions again.
Start-Sleep -Seconds 20

# Both services hang just as the update begins. They are ended, and the whole new version goes in within the pause.
Add-Type 'using System; using System.Runtime.InteropServices; public static class Nt { [DllImport("ntdll.dll")] public static extern int NtSuspendProcess(IntPtr p); }'
function Get-ServiceIds { @(Get-Process FocusGuard.Service -ErrorAction SilentlyContinue | Where-Object SessionId -eq 0 | ForEach-Object Id) }
$hung = @()
function Suspend-Services {
    [Diagnostics.Process]::EnterDebugMode() # The services run as SYSTEM.
    foreach ($id in Get-ServiceIds) { if ([Nt]::NtSuspendProcess((Get-Process -Id $id).Handle) -eq 0) { $script:hung += $id } }
    [Diagnostics.Process]::LeaveDebugMode()
}
$began = Get-Date
Update-FocusGuard 'hung services' { Suspend-Services }
$took = [int]((Get-Date) - $began).TotalSeconds
Write-Host (Read-Locked (Join-Path $data 'updates\update.log') | Select-Object -Last 14 | Out-String)
Check 'hung services: both hung' ($hung.Count -eq 2) "$hung"
Check 'hung services: the update takes less than 4 minutes' ($took -lt 240) "$took s"
$now = Get-ServiceIds
Check 'hung services: none of them is left' ($now.Count -eq 2 -and -not ($now | Where-Object { $_ -in $hung })) "hung $hung, now $now"
$other = @(Get-ChildItem $new -Recurse -File -Include *.dll, *.exe | Where-Object {
    $there = Join-Path $installDir $_.FullName.Substring($new.Length + 1)
    -not (Test-Path $there) -or (Get-FileHash $there).Hash -ne (Get-FileHash $_.FullName).Hash } | ForEach-Object Name)
Check 'hung services: the whole new version is there' ($other.Count -eq 0) ($other -join ', ')
Start-Sleep -Seconds 20

# Once more, with services that stop when they are asked.
Update-FocusGuard 'update'
Start-Sleep -Seconds 20

foreach ($name in 'FocusGuard', 'FocusGuardGuard') {
    Check "service $name running after update" ((Get-Service $name).Status -eq 'Running')
}
$after = Send-FocusGuard @{ command = 'status' }
Write-Host "After: version $($after.status.appVersion)"
# Compare files rather than version numbers, so the check works while the branch has the live version's number.
$installedHash = (Get-FileHash (Join-Path $installDir 'FocusGuard.Service.dll')).Hash
$builtHash = (Get-FileHash (Join-Path $new 'FocusGuard.Service.dll')).Hash
Check 'new build installed' ($installedHash -eq $builtHash) "version $($after.status.appVersion)"
if ($after.status.appVersion -ne $before.status.appVersion) {
    Check 'the new number counts as higher than the live one' ([version]$after.status.appVersion -gt [version]$before.status.appVersion) "$($before.status.appVersion) to $($after.status.appVersion)"
}
$verify = Start-Process (Join-Path $installDir 'FocusGuard.Service.exe') -ArgumentList 'verify-pin', '4821' -PassThru -Wait -NoNewWindow
Check 'settings and PIN kept' ($verify.ExitCode -eq 0) "exit $($verify.ExitCode)"
$acl = (Get-Acl $data).Access | ForEach-Object { $_.IdentityReference.Translate([Security.Principal.SecurityIdentifier]).Value }
Check 'old Users entry removed' (-not ($acl -contains 'S-1-5-32-545')) ($acl -join ',')
$log = Read-Locked (Join-Path $data 'updates\update.log')
Write-Host ($log | Select-Object -Last 8 | Out-String)
$flag = Test-Path (Join-Path $data 'tray\open-parent.flag')
Check 'Parent panel asked to reopen' ($flag -or ($log -match 'open')) ''

# The live version's own uninstaller has to manage as well: PCs that updated themselves can still have an older one.
Push-Location "$old\files"
.\uninstall.ps1 -Pin 4821
Pop-Location
Check 'an older uninstaller removes the settings' (-not (Test-Path 'HKLM:\SOFTWARE\FocusGuard') -and -not (Test-Path $data))
$spare = Get-ItemProperty 'HKLM:\SOFTWARE\FocusGuardRecovery' -ErrorAction SilentlyContinue
Check 'what it leaves is marked as removed' (-not (Test-Path 'HKLM:\SOFTWARE\FocusGuardRecovery') -or $spare.RemovalAllowed -eq 1)
$again = '5555' | & (Join-Path $new 'FocusGuard.Service.exe') configure --pin - 2>&1
Check 'FocusGuard can be set up again with a new PIN' ($LASTEXITCODE -eq 0) "$again"
# Leaves the machine clean for the next step: the settings set up above with a new PIN, both copies, and the startup check.
& (Join-Path $new 'uninstall.ps1') -Pin 5555

if ($failures.Count -gt 0) { Write-Host "$($failures.Count) check(s) failed: $($failures -join ', ')"; exit 1 }
Write-Host 'Update checks passed.'
