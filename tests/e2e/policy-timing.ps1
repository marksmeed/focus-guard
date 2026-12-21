<# How quickly does the browser notice a change to its policies? For a throwaway test machine. #>
$ErrorActionPreference = 'Stop'
"`n127.0.0.1 a.test" | Add-Content "$env:SystemRoot\System32\drivers\etc\hosts"
New-Item -ItemType Directory -Force "$env:TEMP\www" | Out-Null
Set-Content "$env:TEMP\www\index.html" '<title>REAL</title>'
Start-Process python "-m http.server 8123 --bind 127.0.0.1 --directory `"$env:TEMP\www`"" -WindowStyle Hidden
Add-Type -Name P -Namespace W -MemberDefinition @'
[DllImport("userenv.dll", SetLastError = true)] public static extern bool RefreshPolicyEx(bool machine, uint options);
[DllImport("userenv.dll", SetLastError = true)] public static extern bool RegisterGPNotification(IntPtr e, bool machine);
[DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern IntPtr OpenEvent(uint access, bool inherit, string name);
[DllImport("kernel32.dll", SetLastError = true)] public static extern bool SetEvent(IntPtr h);
[DllImport("kernel32.dll", SetLastError = true)] public static extern bool PulseEvent(IntPtr h);
'@
$key = 'HKLM:\SOFTWARE\Policies\Google\Chrome\URLBlocklist'
function Rules([bool] $blocked) {
    if ($blocked) { New-Item -Force $key | Out-Null; Set-ItemProperty $key '1' 'a.test' } elseif (Test-Path $key) { Remove-Item -Recurse $key }
}
Start-Process "$env:ProgramFiles\Google\Chrome\Application\chrome.exe" "--user-data-dir=$env:TEMP\p", '--remote-debugging-port=9222', '--no-first-run', 'about:blank'
Start-Sleep 6
$notified = New-Object System.Threading.ManualResetEvent $false
"registered: $([W.P]::RegisterGPNotification($notified.SafeWaitHandle.DangerousGetHandle(), $true))"
function Blocked {
    $t = Invoke-RestMethod -Method Put "http://127.0.0.1:9222/json/new?http://a.test:8123/"
    Start-Sleep -Milliseconds 500
    $now = (Invoke-RestMethod 'http://127.0.0.1:9222/json') | Where-Object id -eq $t.id
    Invoke-RestMethod "http://127.0.0.1:9222/json/close/$($t.id)" | Out-Null
    $now.title -ne 'REAL'
}
$state = $false
function Try-It([string] $how, [scriptblock] $announce, [int] $seconds = 25) {
    $script:state = -not $script:state
    $notified.Reset() | Out-Null
    Rules $script:state
    $r = try { & $announce } catch { "error $_" }
    $w = [Diagnostics.Stopwatch]::StartNew(); $event = $null; $seen = $null
    while ($w.Elapsed.TotalSeconds -lt $seconds -and -not $seen) {
        if (-not $event -and $notified.WaitOne(0)) { $event = $w.Elapsed.TotalSeconds }
        if ((Blocked) -eq $script:state) { $seen = $w.Elapsed.TotalSeconds }
    }
    "RESULT {0,-22} returned {1}, windows announced after {2:n1}s, chrome noticed after {3:n1}s" -f $how, ($r -join ' '), $event, $seen
}
"RESULT start: blocked = $(Blocked)"
foreach ($round in 1..3) { Try-It "refresh $round" { [W.P]::RefreshPolicyEx($true, 0) } }
foreach ($round in 1..3) { Try-It "refresh, forced $round" { [W.P]::RefreshPolicyEx($true, 1) } }
Try-It 'gpupdate' { gpupdate /target:computer /force /wait:0 }
foreach ($name in 'Global\userenv: Machine Group Policy has been applied', 'Global\userenv: machine policy refresh event') {
    Try-It $name.Substring(16) { $h = [W.P]::OpenEvent(2, $false, $name); "$h"; if ($h -ne 0) { [W.P]::SetEvent($h) } }
}
