# A trial for the plan of separate parent and child accounts. It isn't part of FocusGuard and changes only the test machine.
# Makes an administrator account with files, settings and a saved secret, turns it into a standard one, and reports what stayed
# and what the account may still change. Never run it on a real PC.
$ErrorActionPreference = 'Stop'
if (-not $env:GITHUB_ACTIONS) { throw 'Only for a GitHub test machine.' }
$dir = 'C:\AccountsTrial'; New-Item -ItemType Directory -Force $dir | Out-Null
icacls $dir /grant '*S-1-1-0:(OI)(CI)F' | Out-Null
$admins = (Get-LocalGroup -SID 'S-1-5-32-544').Name
$pw = 'Tr1al!' + [guid]::NewGuid().ToString('N').Substring(0, 12)
$sec = ConvertTo-SecureString $pw -AsPlainText -Force
function Say($t) { Write-Host "RESULT $t" }
Say "windows: $((Get-CimInstance Win32_OperatingSystem).Caption) $([Environment]::OSVersion.Version); UAC on: $((Get-ItemProperty HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System).EnableLUA)"

# Runs a script as the child. -Full uses a task with the highest rights, which is what "Run as administrator" gives.
function As-Child([string]$body, [string]$name, [switch]$Full, $password = $pw) {
    $file = "$dir\$name.ps1"; $out = "$dir\$name.txt"; Remove-Item $out -ErrorAction SilentlyContinue
    "`$ErrorActionPreference='Continue'`n& {`n$body`n} *>&1 | Out-File -Encoding utf8 '$out.part'`nMove-Item -Force '$out.part' '$out'" | Set-Content -Encoding utf8 $file
    $args_ = "-NoProfile -ExecutionPolicy Bypass -File $file"
    if ($Full) {
        $a = New-ScheduledTaskAction -Execute powershell.exe -Argument $args_
        Register-ScheduledTask -TaskName "trial-$name" -Action $a -User 'fgchild' -Password $password -RunLevel Highest -Force | Out-Null
        Start-ScheduledTask "trial-$name"
    } else {
        $c = [pscredential]::new("$env:COMPUTERNAME\fgchild", (ConvertTo-SecureString $password -AsPlainText -Force))
        Start-Process powershell.exe -ArgumentList $args_ -Credential $c -LoadUserProfile -WorkingDirectory $dir -WindowStyle Hidden
    }
    foreach ($i in 1..120) { if (Test-Path $out) { break }; Start-Sleep 1 }
    if (-not (Test-Path $out)) { return @("$name=NO ANSWER") }
    Get-Content $out
}

# A service and a program folder standing in for a protection program.
New-Item -ItemType Directory -Force 'C:\Program Files\TrialGuard' | Out-Null
'x' | Set-Content 'C:\Program Files\TrialGuard\file.txt'
Copy-Item "$env:windir\System32\PING.EXE" 'C:\Program Files\TrialGuard\guard.exe'
schtasks /create /tn TrialGuard /ru SYSTEM /sc once /st 00:00 /tr '\"C:\Program Files\TrialGuard\guard.exe\" -t 127.0.0.1' /f | Out-Null
schtasks /run /tn TrialGuard | Out-Null

New-LocalUser fgchild -Password $sec -PasswordNeverExpires | Out-Null
Add-LocalGroupMember -Group $admins -Member fgchild
New-LocalUser fgparent -Password $sec -PasswordNeverExpires | Out-Null

$make = @'
$d=[Environment]::GetFolderPath('MyDocuments'); $r=$env:APPDATA
New-Item -ItemType Directory -Force "$d\My Games\Trial","$r\.trialcraft\saves","$env:LOCALAPPDATA\Trial","$env:USERPROFILE\Saved Games\Trial" | Out-Null
'save1' | Set-Content "$d\My Games\Trial\save.dat"; 'save2' | Set-Content "$r\.trialcraft\saves\world.dat"
'save3' | Set-Content "$env:LOCALAPPDATA\Trial\save.dat"; 'save4' | Set-Content "$env:USERPROFILE\Saved Games\Trial\save.dat"
New-Item -Force 'HKCU:\Software\Trial' | Out-Null; Set-ItemProperty 'HKCU:\Software\Trial' Save 'save5'
Add-Type -AssemblyName System.Security
[IO.File]::WriteAllBytes("$r\secret.bin",[Security.Cryptography.ProtectedData]::Protect([Text.Encoding]::UTF8.GetBytes('secret'),$null,'CurrentUser'))
New-Item -ItemType Directory -Force 'C:\Program Files\OldGame','C:\Games\Trial' | Out-Null
'save6' | Set-Content 'C:\Program Files\OldGame\save.dat'; 'save7' | Set-Content 'C:\Games\Trial\save.dat'
"sid=$([Security.Principal.WindowsIdentity]::GetCurrent().User) profile=$env:USERPROFILE"
'@
$check = @'
$d=[Environment]::GetFolderPath('MyDocuments'); $r=$env:APPDATA
"sid=$([Security.Principal.WindowsIdentity]::GetCurrent().User) profile=$env:USERPROFILE"
foreach($f in "$d\My Games\Trial\save.dat","$r\.trialcraft\saves\world.dat","$env:LOCALAPPDATA\Trial\save.dat","$env:USERPROFILE\Saved Games\Trial\save.dat",'C:\Games\Trial\save.dat','C:\Program Files\OldGame\save.dat'){
  $v=try{Get-Content $f -ErrorAction Stop}catch{'CANNOT READ'}; $w=try{Add-Content $f 'more' -ErrorAction Stop;'can write'}catch{'CANNOT WRITE'}; "$f -> $(@($v)[0]), $w" }
"registry -> $((Get-ItemProperty 'HKCU:\Software\Trial').Save)"
Add-Type -AssemblyName System.Security
$s=try{[Text.Encoding]::UTF8.GetString([Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes("$r\secret.bin"),$null,'CurrentUser'))}catch{'LOST: '+$_.Exception.InnerException.Message}
"saved secret (as browsers keep passwords) -> $s"
'@
$tries = @'
$id=[Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
"administrator rights in use: $($id.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator))"
function T($n,[scriptblock]$b){ $global:LASTEXITCODE=0; try{ $ErrorActionPreference='Stop'; & $b 2>&1 | Out-Null; $ok=$LASTEXITCODE -eq 0 }catch{ $ok=$false }; "$n -> $(if($ok){'ALLOWED'}else{'refused'})" }
T 'stop a service' { Stop-Service Spooler -Force; }
T 'disable a service' { cmd /c 'sc.exe config Spooler start= disabled >nul 2>&1' }
T 'end a program Windows runs' { Get-Process guard | Stop-Process -Force }
T 'change a program folder' { 'y' | Set-Content 'C:\Program Files\TrialGuard\file.txt' }
T 'delete a browser rule' { New-Item -Force 'HKLM:\SOFTWARE\Policies\Google\Chrome' }
T 'set a Windows app rule' { New-Item -Force 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\SrpV2\Trial' }
T 'set the local app rules' { Import-Module AppLocker; Get-AppLockerPolicy -Local | Set-AppLockerPolicy }
T 'stop a program starting' { New-Item -Force 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\trial.exe' }
T 'change the clock' { Set-Date (Get-Date).AddSeconds(1) }
T 'change the time zone' { $z=(Get-TimeZone).Id; Set-TimeZone 'GMT Standard Time'; Set-TimeZone $z }
T 'edit the hosts file' { Add-Content "$env:windir\System32\drivers\etc\hosts" '# trial' }
T 'make a new account' { cmd /c 'net user fgextra Xy!12345678z /add >nul 2>&1' }
T 'become an administrator' { cmd /c 'net localgroup Administrators fgchild /add >nul 2>&1' }
T 'change the parent password' { cmd /c 'net user fgparent Xy!12345678z >nul 2>&1' }
T 'start in Safe Mode next time' { cmd /c 'bcdedit /set {current} safeboot minimal >nul 2>&1' }
T 'make a task that runs as Windows' { cmd /c 'schtasks /create /tn trial-sys /ru SYSTEM /sc onlogon /tr cmd.exe /f >nul 2>&1' }
T 'add a firewall rule' { cmd /c 'netsh advfirewall firewall add rule name=trial dir=out action=block remoteip=192.0.2.1 >nul 2>&1' }
T 'write to Downloads (should be allowed)' { New-Item -ItemType Directory -Force "$env:USERPROFILE\Downloads"; 'z' | Set-Content "$env:USERPROFILE\Downloads\z.txt" }
'@
As-Child $make 'make' | % { Say "made: $_" }
As-Child $tries 'before' -Full | % { Say "BEFORE (administrator): $_" }
bcdedit /deletevalue '{current}' safeboot 2>$null | Out-Null
sc.exe config Spooler start= auto | Out-Null; Start-Service Spooler -ErrorAction SilentlyContinue
net user fgextra /delete 2>$null | Out-Null; net user fgparent $pw | Out-Null; schtasks /delete /tn trial-sys /f 2>$null | Out-Null
schtasks /run /tn TrialGuard | Out-Null; Start-Sleep 2

# Something the child left while still an administrator, and a program already open with those rights.
$left = "$dir\left.txt"; 
As-Child "schtasks /create /tn trial-left /ru SYSTEM /sc minute /tr 'cmd /c echo ran>>$left' /f" 'leave' -Full | Out-Null
$open = 'foreach($i in 1..120){ if(Test-Path C:\AccountsTrial\changed.flag){break}; Start-Sleep 1 }; Start-Sleep 2; try { Set-Content "C:\Program Files\TrialGuard\open.txt" "y" -ErrorAction Stop; "ALLOWED" } catch { "refused" }'
$openFile = "$dir\open.ps1"; "& { $open } | Set-Content $dir\open.txt" | Set-Content $openFile
Register-ScheduledTask -TaskName trial-open -Action (New-ScheduledTaskAction -Execute powershell.exe -Argument "-NoProfile -ExecutionPolicy Bypass -File $openFile") -User fgchild -Password $pw -RunLevel Highest -Force | Out-Null
Start-ScheduledTask trial-open; Start-Sleep 4

# The change itself: the parent first, then the child.
Add-LocalGroupMember -Group $admins -Member fgparent
Remove-LocalGroupMember -Group $admins -Member fgchild
if (-not (Get-LocalGroupMember -SID 'S-1-5-32-545' | ? Name -like '*\fgchild')) { Add-LocalGroupMember -SID 'S-1-5-32-545' -Member fgchild }
Say "changed: administrators now $((Get-LocalGroupMember $admins).Name -join ', ')"
New-Item "$dir\changed.flag" | Out-Null
foreach ($i in 1..30) { if (Test-Path "$dir\open.txt") { break }; Start-Sleep 1 }
Say "a program opened as administrator before the change, still open: $(Get-Content "$dir\open.txt" -ErrorAction SilentlyContinue)"

As-Child $check 'check' | % { Say "AFTER kept: $_" }
As-Child $tries 'after' | % { Say "AFTER (standard): $_" }
Remove-Item $left -ErrorAction SilentlyContinue; Start-Sleep 75
Say "a Windows task the child made as administrator still runs afterwards: $(Test-Path $left)"

# Games shops: who may change their folders, and is there a service that updates them.
foreach ($g in @(
    @{ n='Steam'; u='https://cdn.akamai.steamstatic.com/client/installer/SteamSetup.exe'; f='steam.exe'; p='C:\Program Files (x86)\Steam' },
    @{ n='Epic'; u='https://launcher-public-service-prod06.ol.epicgames.com/launcher/api/installer/download/EpicGamesLauncherInstaller.msi'; f='epic.msi'; p='C:\Program Files (x86)\Epic Games' })) {
    try {
        Invoke-WebRequest $g.u -OutFile "$dir\$($g.f)" -UseBasicParsing
        $sig = Get-AuthenticodeSignature "$dir\$($g.f)"; if ($sig.Status -ne 'Valid') { throw "not signed: $($sig.Status)" }
        $p = if ($g.f -like '*.msi') { Start-Process msiexec -ArgumentList "/i $dir\$($g.f) /qn" -PassThru } else { Start-Process "$dir\$($g.f)" -ArgumentList '/S' -PassThru }
        $null = $p.WaitForExit(240000)
        Say "$($g.n) installed, exit $($p.ExitCode), folder there: $(Test-Path $g.p)"
        icacls $g.p | ? { $_.Trim() } | % { Say "$($g.n) folder: $($_.Trim())" }
        As-Child "try { New-Item -ItemType Directory -Force '$($g.p)\trial' -ErrorAction Stop | Out-Null; 'x' | Set-Content '$($g.p)\trial\x.txt' -ErrorAction Stop; 'ALLOWED' } catch { 'refused' }" "shop$($g.n)" | % { Say "$($g.n): a standard account adding a game's files -> $_" }
    } catch { Say "$($g.n): couldn't try it: $_" }
}
Get-Service | ? { $_.Name -match 'Steam|Epic|EasyAnti' } | % { Say "service: $($_.Name) $($_.Status) $($_.StartType)" }

# Two ways to change the child's password.
$new = $pw + 'N'
As-Child "Add-Type -AssemblyName System.DirectoryServices.AccountManagement; `$c=[DirectoryServices.AccountManagement.PrincipalContext]::new('Machine'); `$u=[DirectoryServices.AccountManagement.UserPrincipal]::FindByIdentity(`$c,'fgchild'); `$u.ChangePassword('$pw','$new'); 'changed'" 'change' | % { Say "child changes own password, knowing the old one: $_" }
As-Child $check 'check2' -password $new | ? { $_ -like 'saved secret*' } | % { Say "after that: $_" }
Set-LocalUser fgchild -Password $sec
As-Child $check 'check3' | ? { $_ -like 'saved secret*' -or $_ -like 'registry*' } | % { Say "after an administrator sets the child's password: $_" }

# Putting it back.
Add-LocalGroupMember -Group $admins -Member fgchild
As-Child $tries 'undo' -Full | select -First 4 | % { Say "UNDONE: $_" }
bcdedit /deletevalue '{current}' safeboot 2>$null | Out-Null
exit 0
