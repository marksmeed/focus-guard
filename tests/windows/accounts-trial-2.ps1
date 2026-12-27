# Second part of the accounts trial: an old game that saves beside its program, and Windows itself setting the parent's password.
$ErrorActionPreference = 'Stop'
if (-not $env:GITHUB_ACTIONS) { throw 'Only for a GitHub test machine.' }
$dir = 'C:\AccountsTrial'; New-Item -ItemType Directory -Force $dir | Out-Null; icacls $dir /grant '*S-1-1-0:(OI)(CI)F' | Out-Null
$pw = 'Tr1al!' + [guid]::NewGuid().ToString('N').Substring(0, 12); $new = $pw + 'N'
function Sec($p) { ConvertTo-SecureString $p -AsPlainText -Force }
function Say($t) { Write-Host "RESULT $t" }
New-LocalUser fgchild -Password (Sec $pw) | Out-Null; New-LocalUser fgparent -Password (Sec $pw) | Out-Null
Add-LocalGroupMember -SID 'S-1-5-32-545' -Member fgchild; Add-LocalGroupMember -SID 'S-1-5-32-544' -Member fgparent
New-Item -ItemType Directory -Force 'C:\Program Files (x86)\OldGame' | Out-Null; 'old save' | Set-Content 'C:\Program Files (x86)\OldGame\save.dat'
function Run($user, $pass, $exe, $body, $out) {
    $f = "$dir\$out.ps1"; "& { $body } *>&1 | Set-Content $dir\$out.txt" | Set-Content $f; Remove-Item "$dir\$out.txt" -ErrorAction SilentlyContinue
    try { $p = Start-Process $exe -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File $f" -Credential ([pscredential]::new("$env:COMPUTERNAME\$user", (Sec $pass))) -LoadUserProfile -WorkingDirectory $dir -PassThru; $null = $p.WaitForExit(60000); Start-Sleep 1; (Get-Content "$dir\$out.txt" -ErrorAction SilentlyContinue) -join ' ' }
    catch { "couldn't sign in: $($_.Exception.Message)" }
}
$game = "`$f='C:\Program Files (x86)\OldGame\save.dat'; 'reads: ' + (Get-Content `$f); try { Set-Content `$f 'new save' -ErrorAction Stop; 'saves without an error, reads back: ' + (Get-Content `$f) } catch { 'CANNOT SAVE' }"
Say "standard account, 64-bit program beside its own files: $(Run fgchild $pw "$env:windir\System32\WindowsPowerShell\v1.0\powershell.exe" $game 'g64')"
Say "standard account, 32-bit program: $(Run fgchild $pw "$env:windir\SysWOW64\WindowsPowerShell\v1.0\powershell.exe" $game 'g32')"
icacls 'C:\Program Files (x86)\OldGame' /grant '*S-1-5-32-545:(OI)(CI)M' | Out-Null
Say "after giving accounts that one folder: $(Run fgchild $pw "$env:windir\System32\WindowsPowerShell\v1.0\powershell.exe" $game 'g64b')"
# As the FocusGuard service would: as Windows itself, without knowing the old password.
schtasks /create /tn trial-reset /ru SYSTEM /sc once /st 00:00 /f /tr "cmd /c net user fgparent $new > $dir\reset.txt 2>&1" | Out-Null; schtasks /run /tn trial-reset | Out-Null; Start-Sleep 5
Say "Windows itself sets the parent's password: $((Get-Content "$dir\reset.txt") -join ' ')"
$who = "whoami"
Say "parent, old password: $(Run fgparent $pw 'powershell.exe' $who 'p1')"
Say "parent, new password: $(Run fgparent $new 'powershell.exe' $who 'p2')"
exit 0
