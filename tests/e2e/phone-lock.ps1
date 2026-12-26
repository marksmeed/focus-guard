<#
.SYNOPSIS
  Checks on real Windows, with the installed services, that a phone can lock the account, turn the parent PIN off and
  undo both. It uses the phone app in a browser and the relay, both on this machine. It locks the screen it runs on, so
  only for a throwaway test machine.
.PARAMETER Build
  Folder with the published service, tray and install.ps1.
#>
param([Parameter(Mandatory)] [string] $Build)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$temp = Join-Path $env:RUNNER_TEMP 'phone-lock'
$web = Join-Path $temp 'web'
New-Item -ItemType Directory -Force $web | Out-Null
Copy-Item (Join-Path $root 'server\api') $web -Recurse
Copy-Item (Join-Path $root 'phone') (Join-Path $web 'app') -Recurse

# ---- The relay, with a database of its own
$mysqld = (Get-ChildItem 'C:\Program Files\MySQL*', 'C:\Program Files\MariaDB*', 'C:\tools\mysql*' -Recurse -Filter mysqld.exe -ErrorAction SilentlyContinue | Select-Object -First 1).FullName
if (-not $mysqld) { throw 'No MySQL on this machine' }
$data = Join-Path $temp 'db'
$initSql = Join-Path $temp 'init.sql'
Set-Content $initSql 'CREATE DATABASE IF NOT EXISTS fg;' -Encoding ascii
& $mysqld --no-defaults --initialize-insecure "--datadir=$data"
if ($LASTEXITCODE) { throw 'Could not make the database' }
$db = Start-Process $mysqld -ArgumentList '--no-defaults', "--datadir=$data", '--port=3399', '--bind-address=127.0.0.1', '--mysqlx=0', "--init-file=$($initSql -replace '\\', '/')" -PassThru -WindowStyle Hidden
$php = (Get-Command php).Source
$extensions = Join-Path (Split-Path $php) 'ext'
$phpArgs = @('-n', '-d', "extension_dir=$extensions") + ('openssl', 'pdo_mysql', 'curl', 'mbstring' | ForEach-Object { '-d', "extension=$_" })
$config = Join-Path $temp 'relay'
foreach ($try in 1..30) {
    '' | & $php @phpArgs (Join-Path $root 'server\relay-setup.php') $config 'mysql:host=127.0.0.1;port=3399;dbname=fg' root 2>&1 | Tee-Object -Variable said | Out-Null
    if ($LASTEXITCODE -eq 0) { break }
    Start-Sleep 1
}
if ($LASTEXITCODE) { throw "Could not set up the relay: $said" }
$env:FG_RELAY_CONFIG = Join-Path $config 'config.php'
$server = Start-Process $php -ArgumentList ($phpArgs + '-S', 'localhost:8080', '-t', $web) -PassThru -WindowStyle Hidden

try {
    # ---- FocusGuard, using that relay
    & (Join-Path $Build 'install.ps1') -Pin 4821 -EnforceUser $env:USERNAME
    Start-Sleep 5
    Stop-Service FocusGuardGuard, FocusGuard -Force
    Set-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Services\FocusGuard' Environment ([string[]] ('FOCUSGUARD_RELAY=http://localhost:8080/api/relay.php', 'FOCUSGUARD_APP=http://localhost:8080/app/')) -Type MultiString
    Start-Service FocusGuard
    Start-Service FocusGuardGuard
    Start-Sleep 5
    & node (Join-Path $PSScriptRoot 'phone-lock.mjs')
    if ($LASTEXITCODE) { throw 'The phone checks failed' }
}
finally { Stop-Process -Id $server.Id, $db.Id -Force -ErrorAction SilentlyContinue }
