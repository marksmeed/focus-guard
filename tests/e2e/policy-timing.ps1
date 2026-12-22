<# How quickly does the browser notice a change to its policies? For a throwaway test machine. #>
param([switch] $PublishOnly)
$ErrorActionPreference = 'Stop'
Add-Type -Name P -Namespace W -MemberDefinition @'
[DllImport("userenv.dll", SetLastError = true)] public static extern bool RefreshPolicyEx(bool machine, uint options);
[DllImport("userenv.dll", SetLastError = true)] public static extern bool RegisterGPNotification(IntPtr e, bool machine);
[DllImport("ntdll.dll")] public static extern int NtUpdateWnfStateData(ref ulong name, byte[] data, uint length, IntPtr type, IntPtr scope, uint matching, uint check);
public static string Publish(ulong name, int bytes) { return "0x" + NtUpdateWnfStateData(ref name, new byte[Math.Max(bytes, 1)], (uint)bytes, IntPtr.Zero, IntPtr.Zero, 0, 0).ToString("x"); }
'@
$machineName = [Convert]::ToUInt64('0D891E2AA3BC0875', 16)
if ($PublishOnly) { "$([W.P]::Publish($machineName, 0)) $([W.P]::Publish($machineName, 4))" | Set-Content C:\publish.txt; exit }

foreach ($dll in 'gpapi.dll', 'gpsvc.dll', 'userenv.dll') {
    $hex = [BitConverter]::ToString([IO.File]::ReadAllBytes("$env:SystemRoot\System32\$dll")).Replace('-', '')
    "RESULT names in ${dll}: " + (([regex]::Matches($hex, '(....)BCA32A1E890D') | ForEach-Object Value | Sort-Object -Unique) -join ' ')
}
"`n127.0.0.1 a.test" | Add-Content "$env:SystemRoot\System32\drivers\etc\hosts"
New-Item -ItemType Directory -Force "$env:TEMP\www" | Out-Null
Set-Content "$env:TEMP\www\index.html" '<title>REAL</title>'
Start-Process python "-m http.server 8123 --bind 127.0.0.1 --directory `"$env:TEMP\www`"" -WindowStyle Hidden
$key = 'HKLM:\SOFTWARE\Policies\Google\Chrome\URLBlocklist'
New-Item -Force $key | Out-Null
function Rules([bool] $blocked) { Set-ItemProperty $key '1' $(if ($blocked) { 'a.test' } else { 'b.test' }) }
Rules $false
Start-Process "$env:ProgramFiles\Google\Chrome\Application\chrome.exe" "--user-data-dir=$env:TEMP\p", '--remote-debugging-port=9222', '--no-first-run', 'about:blank'
Start-Sleep 8
$notified = New-Object System.Threading.ManualResetEvent $false
"RESULT registered: $([W.P]::RegisterGPNotification($notified.SafeWaitHandle.DangerousGetHandle(), $true))"
function Blocked {
    $t = Invoke-RestMethod -Method Put "http://127.0.0.1:9222/json/new?http://a.test:8123/"
    Start-Sleep -Milliseconds 600
    $now = (Invoke-RestMethod 'http://127.0.0.1:9222/json') | Where-Object id -eq $t.id
    Invoke-RestMethod "http://127.0.0.1:9222/json/close/$($t.id)" | Out-Null
    $now.title -ne 'REAL'
}
$state = $false
function Try-It([string] $how, [scriptblock] $announce, [int] $seconds = 40) {
    $script:state = -not (Blocked)
    $notified.Reset() | Out-Null
    Rules $script:state
    $w = [Diagnostics.Stopwatch]::StartNew(); $event = $null; $seen = $null
    $r = try { & $announce } catch { "error $_" }
    while ($w.Elapsed.TotalSeconds -lt $seconds -and -not $seen) {
        if (-not $event -and $notified.WaitOne(0)) { $event = $w.Elapsed.TotalSeconds }
        if ((Blocked) -eq $script:state) { $seen = $w.Elapsed.TotalSeconds }
    }
    "RESULT {0,-22} returned {1}, windows announced after {2:n1}s, chrome noticed after {3:n1}s" -f $how, ($r -join ' '), $event, $seen
}
"RESULT start: blocked = $(Blocked) $(Blocked)"
Try-It 'nothing' { } 15
foreach ($n in 1, 2) { Try-It "publish $n" { [W.P]::Publish($machineName, 0); [W.P]::Publish($machineName, 4) } 15 }
foreach ($n in 1, 2) {
    Try-It "publish as SYSTEM $n" {
        schtasks /create /f /tn fgpub /ru SYSTEM /sc once /st 00:00 /tr "pwsh -NoProfile -File `"$PSCommandPath`" -PublishOnly" 2>&1 | Out-Null
        schtasks /run /tn fgpub | Out-Null; Start-Sleep 5; Get-Content C:\publish.txt
    } 20
}
foreach ($n in 1, 2) { Try-It "refresh, forced $n" { [W.P]::RefreshPolicyEx($true, 1) } }
Try-It 'gpupdate, waiting' { gpupdate /target:computer /force }
"RESULT group policy log:"
Get-WinEvent -LogName 'Microsoft-Windows-GroupPolicy/Operational' -MaxEvents 40 -ErrorAction SilentlyContinue | Sort-Object TimeCreated | ForEach-Object { "RESULT $($_.TimeCreated.ToString('HH:mm:ss')) $($_.Id) $(($_.Message -split "`n")[0])" }
