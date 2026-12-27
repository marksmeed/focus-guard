<#
.SYNOPSIS
  Checks on real Windows, with the installed services, that a parent can have a Windows account of their own: making it,
  a forgotten password (from a phone, and without one), being told of changes, putting it back and uninstalling. It makes
  accounts and changes who is an administrator, so only for a throwaway test machine.
.PARAMETER Build
  Folder with the published service (built with DEBUG), tray, install.ps1 and uninstall.ps1.
.PARAMETER NoPhone
  Without the phone app and the relay, where this machine has no MySQL.
#>
param([Parameter(Mandatory)] [string] $Build, [switch] $NoPhone)

$ErrorActionPreference = 'Stop'
if (-not $env:GITHUB_ACTIONS) { throw 'Only for a GitHub test machine.' }
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$Build = (Resolve-Path $Build).Path
$temp = Join-Path $env:RUNNER_TEMP 'parent-account'
$web = Join-Path $temp 'web'
New-Item -ItemType Directory -Force $web, C:\FgAccounts | Out-Null
icacls C:\FgAccounts /grant '*S-1-1-0:(OI)(CI)F' | Out-Null

# Two made-up children: one whose account is an administrator's, and one whose isn't.
$env:FG_CHILD_PASSWORD = 'Ch1ld!' + [guid]::NewGuid().ToString('N').Substring(0, 12)
$secret = ConvertTo-SecureString $env:FG_CHILD_PASSWORD -AsPlainText -Force
foreach ($name in 'fgsam', 'fgben') { New-LocalUser $name -Password $secret | Out-Null; Add-LocalGroupMember -SID 'S-1-5-32-545' -Member $name }
Add-LocalGroupMember -SID 'S-1-5-32-544' -Member fgsam
# A profile, as an account that has been used has.
Start-Process cmd.exe '/c exit' -Credential ([pscredential]::new("$env:COMPUTERNAME\fgsam", $secret)) -LoadUserProfile -WorkingDirectory C:\FgAccounts -Wait

$started = @()
try {
    if (-not $NoPhone) {
        # ---- The relay, with a database of its own, as in phone-lock.ps1
        Copy-Item (Join-Path $root 'server\api') $web -Recurse
        Copy-Item (Join-Path $root 'phone') (Join-Path $web 'app') -Recurse
        $mysqld = (Get-ChildItem 'C:\Program Files\MySQL*', 'C:\Program Files\MariaDB*', 'C:\tools\mysql*' -Recurse -Filter mysqld.exe -ErrorAction SilentlyContinue | Select-Object -First 1).FullName
        if (-not $mysqld) { throw 'No MySQL on this machine' }
        $data = Join-Path $temp 'db'
        $initSql = Join-Path $temp 'init.sql'
        Set-Content $initSql 'CREATE DATABASE IF NOT EXISTS fg;' -Encoding ascii
        & $mysqld --no-defaults --initialize-insecure "--datadir=$data"
        if ($LASTEXITCODE) { throw 'Could not make the database' }
        $started += Start-Process $mysqld -ArgumentList '--no-defaults', "--datadir=$data", '--port=3399', '--bind-address=127.0.0.1', '--mysqlx=0', "--init-file=$($initSql -replace '\\', '/')" -PassThru -WindowStyle Hidden
        $php = (Get-Command php).Source
        $phpArgs = @('-n', '-d', "extension_dir=$(Join-Path (Split-Path $php) 'ext')") + ('openssl', 'pdo_mysql', 'curl', 'mbstring' | ForEach-Object { '-d', "extension=$_" })
        $config = Join-Path $temp 'relay'
        foreach ($try in 1..30) {
            '' | & $php @phpArgs (Join-Path $root 'server\relay-setup.php') $config 'mysql:host=127.0.0.1;port=3399;dbname=fg' root 2>&1 | Tee-Object -Variable said | Out-Null
            if ($LASTEXITCODE -eq 0) { break }
            Start-Sleep 1
        }
        if ($LASTEXITCODE) { throw "Could not set up the relay: $said" }
        $env:FG_RELAY_CONFIG = Join-Path $config 'config.php'
        $started += Start-Process $php -ArgumentList ($phpArgs + '-S', 'localhost:8080', '-t', $web) -PassThru -WindowStyle Hidden
    }

    # ---- FocusGuard, using that relay, and the test's own server for emailed codes
    & (Join-Path $Build 'install.ps1') -Pin 4821 -EnforceUser fgsam
    Start-Sleep 5
    Stop-Service FocusGuardGuard, FocusGuard -Force
    Set-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Services\FocusGuard' Environment ([string[]] ('FOCUSGUARD_RELAY=http://localhost:8080/api/relay.php', 'FOCUSGUARD_APP=http://localhost:8080/app/', 'FOCUSGUARD_CODE=http://localhost:8090/')) -Type MultiString
    Start-Service FocusGuard
    Start-Service FocusGuardGuard
    Start-Sleep 5
    $env:FG_NO_PHONE = if ($NoPhone) { '1' } else { '' }
    & node (Join-Path $PSScriptRoot 'parent-account.mjs')
    if ($LASTEXITCODE) { throw 'The parent account checks failed' }

    # ---- Removing FocusGuard, with the child's account put back
    function Administrators { (Get-LocalGroupMember -SID 'S-1-5-32-544').Name | ForEach-Object { $_.Split('\')[-1] } }
    # With a phone, the last check was that the account can't be made yet, so the child is an administrator already.
    if ($NoPhone -and (Administrators) -contains 'fgsam') { throw 'The child is an administrator before the uninstall' }
    & (Join-Path $Build 'uninstall.ps1') -Pin 4821 -RestoreAccounts:$NoPhone
    $left = Administrators
    if ($left -notcontains 'fgsam') { throw "The child isn't an administrator again after the uninstall: $left" }
    if ($left -notcontains 'Mum') { throw "The parent's account is no longer an administrator after the uninstall: $left" }
    if (Get-Service FocusGuard -ErrorAction SilentlyContinue) { throw 'FocusGuard is still there' }
    Write-Host 'PASS  Uninstalling puts the child back and leaves the parent account'
}
finally { $started | ForEach-Object { Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue } }
