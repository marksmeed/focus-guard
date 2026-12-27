<#
.SYNOPSIS
  Runs inside a virtual Windows PC (see .github/workflows/security-software.yml): installs one piece of security
  software, then FocusGuard, and checks FocusGuard still installs and works normally beside it. A made-up relay and
  phone (fake-relay.mjs) stand in for the real ones, so nothing leaves the virtual PC. This is a compatibility check
  only: it never changes the security software's settings or tries to get round it.
.PARAMETER Install
  The first run, by Windows' setup. It reads which software to use from C:\OEM\which.txt.
.NOTES
  Each stage is reported to the made-up relay as a "note", which the workflow reads from its log. The last note is
  "finished ..." with a one-line summary, or "failed ..." if a stage threw.
#>
param([switch] $Install)

$relay = 'http://172.17.0.1:8080/api/relay.php'
function Note([string] $text) {
    foreach ($i in 1..10) {
        try { Invoke-RestMethod $relay -Method Post -Body (@{ op = "note $text" } | ConvertTo-Json) -TimeoutSec 5 | Out-Null; return } catch { Start-Sleep 2 }
    }
}

# Talk to the service over its pipe, as the tray does. setAppGroup and the setup commands do not need the tray.
function Send([hashtable] $request) {
    if (-not $request.ContainsKey('pin')) { $request.pin = '4821' }
    $pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', 'FocusGuard', [System.IO.Pipes.PipeDirection]::InOut)
    $pipe.Connect(5000)
    try {
        $writer = New-Object System.IO.StreamWriter($pipe); $writer.AutoFlush = $true
        $reader = New-Object System.IO.StreamReader($pipe)
        $writer.WriteLine(($request | ConvertTo-Json -Compress -Depth 10))
        return $reader.ReadLine() | ConvertFrom-Json
    } finally { $pipe.Dispose() }
}

# Each entry: the download URL for the free/trial installer, and the switches for a silent install that does not
# restart. These are read at install time; the first run reports what actually downloaded and installed, so the
# exact URL and switches can be corrected without guessing from here.
$software = @{
    avast = @{ Name = 'Avast Free Antivirus'; Urls = @('https://files.avast.com/iavs9x/avast_free_antivirus_setup_online.exe'); Args = '/silent /norestart'; Service = 'avast* aswbIDSAgent' }
    avg   = @{ Name = 'AVG AntiVirus Free';   Urls = @(
                  'https://bits.avcdn.net/productfamily_ANTIVIRUS/insttype_FREE/platform_WIN/installertype_ONLINE/build_RELEASE',
                  'https://files.avast.com/iavs9x/avg_antivirus_free_setup_online.exe',
                  'https://files.avast.com/iavs9x/avg_antivirus_free_setup.exe'); Args = '/silent /norestart'; Service = 'avg* AVG* avast*' }
    eset  = @{ Name = 'ESET';                 Urls = @('https://download.eset.com/com/eset/apps/home/eis/windows/latest/eis_nt64.exe'); Args = '--silent --accepteula'; Service = 'ekrn' }
}

if ($Install) {
    $which = (Get-Content C:\OEM\which.txt -ErrorAction SilentlyContinue).Trim()
    $av = $software[$which]
    Note "testing beside $which ($($av.Name))"
    try {
        # ---- 1. Install the security software. A failure here is a finding, not a crash: note it and carry on.
        $setup = "C:\OEM\av-setup.exe"
        $avInstalled = $false
        try {
            foreach ($url in $av.Urls) {
                try {
                    Note "downloading $which from $($url.Split('/')[2])"
                    Invoke-WebRequest $url -OutFile $setup -UseBasicParsing -TimeoutSec 600
                    if ((Get-Item $setup).Length -gt 1MB) { Note "got $which setup from $($url.Split('/')[2])"; break }
                }
                catch { Note "no $which from $($url.Split('/')[2]): $($_.Exception.Message)" }
            }
            if (-not (Test-Path $setup) -or (Get-Item $setup).Length -le 1MB) { throw "could not download $which from any known URL" }
            Note "running $which setup ($([math]::Round((Get-Item $setup).Length / 1MB)) MB)"
            $p = Start-Process $setup -ArgumentList $av.Args -PassThru -Wait
            Start-Sleep 30
            $patterns = $av.Service -split ' '
            $running = @(Get-Service -ErrorAction SilentlyContinue | Where-Object { $s = $_; $_.Status -eq 'Running' -and ($patterns | Where-Object { $s.Name -like $_ }) })
            $avInstalled = $running.Count -gt 0
            Note "$which setup exit $($p.ExitCode); its services running: $($running.Name -join ',')"
        }
        catch { Note "could not install $which (download or setup): $_" }

        # ---- 2. Install FocusGuard beside it. Does the security software block or hold back Setup?
        [Environment]::SetEnvironmentVariable('FOCUSGUARD_RELAY', $relay, 'Machine')
        & C:\OEM\FocusGuard\install.ps1 -Pin 4821 -EnforceUser $env:USERNAME *>&1 | Out-File C:\OEM\install.log
        Start-Sleep 5
        $fgUp = (Get-Service FocusGuard -ErrorAction SilentlyContinue).Status -eq 'Running'
        Note "focusguard setup: service $(if ($fgUp) { 'running' } else { "NOT running -- $(Get-Content C:\OEM\install.log -Tail 3)" })"

        # FocusGuard keeps the phones where only Windows itself can write.
        Stop-Service FocusGuardGuard, FocusGuard -Force -ErrorAction SilentlyContinue
        schtasks /create /tn FgPhones /tr 'cmd /c copy /y C:\OEM\phones.json C:\ProgramData\FocusGuard\phone\phones.json' /sc once /st 00:00 /ru SYSTEM /f | Out-Null
        schtasks /run /tn FgPhones | Out-Null
        Start-Sleep 5
        Start-Service FocusGuard, FocusGuardGuard -ErrorAction SilentlyContinue

        # ---- 3. Does FocusGuard reach the relay past the security software? (The workflow confirms from the relay log.)
        Start-Sleep 20
        Note "reached the relay: see the relay log for pc.register / pc.poll"

        # ---- 4. Blocking an app still works. A copy of powershell stands in for a game.
        $appExe = Join-Path $env:ProgramFiles 'FgTest\FgTestApp.exe'
        New-Item -ItemType Directory -Force (Split-Path $appExe) | Out-Null
        Copy-Item "$env:WINDIR\System32\WindowsPowerShell\v1.0\powershell.exe" $appExe -Force
        Send @{ command = 'setDefaultGroup'; group = 'Always' } | Out-Null
        Send @{ command = 'setAutoSort'; enabled = $false } | Out-Null
        Send @{ command = 'setEnabled'; enabled = $true } | Out-Null
        Send @{ command = 'setAppGroup'; exePath = $appExe; group = 'Blocked' } | Out-Null
        $app = Start-Process $appExe -ArgumentList '-NoProfile', '-Command', 'Start-Sleep 600' -WindowStyle Hidden -PassThru
        $closed = $false
        foreach ($i in 1..60) { Start-Sleep 1; if ($app.HasExited) { $closed = $true; break } }
        Note "blocking an app: $(if ($closed) { 'the blocked app was closed' } else { 'the blocked app was NOT closed in 60s' })"

        # ---- 5. The security software did not quarantine FocusGuard after a while.
        Start-Sleep 30
        $still = (Get-Service FocusGuard -ErrorAction SilentlyContinue).Status -eq 'Running' -and (Test-Path 'C:\Program Files\FocusGuard\FocusGuard.Service.exe')
        Note "focusguard still present after a wait: $still"

        Note "finished which=$which avInstalled=$avInstalled fgSetup=$fgUp blockedClosed=$closed stillThere=$still"
    }
    catch { Note "failed: $_ $(Get-Content C:\OEM\install.log -Tail 5 -ErrorAction SilentlyContinue)" }
    return
}
