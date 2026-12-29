#!/bin/bash
# Starts a relay and a pretend PC (tools/FakePc, the PC's own code) for UITests and android/Tests/app.mjs, and writes the code a phone would scan.
#   ios/Tests/pc.sh <folder>     Needs php, MariaDB and .NET 8. Then see <folder>/code and <folder>/answers.
# The relay's database is made here with a password that is only for tests.
set -euo pipefail
cd "$(dirname "$0")/../.."
work=$1
mkdir -p "$work/db"

if [ -z "${PC_DB:-}" ]; then # Or give the address of an empty database that user fg can use with the password "test".
  mariadb-install-db --datadir="$work/db" --auth-root-authentication-method=normal ${RUNNER_TEMP:+--basedir="$(brew --prefix mariadb)"} > "$work/db.log" 2>&1
  nohup mariadbd --no-defaults --user="$(whoami)" --datadir="$work/db" --port=3308 --bind-address=127.0.0.1 --socket="$work/s" --pid-file="$work/db.pid" >> "$work/db.log" 2>&1 &
  for _ in $(seq 60); do mariadb --no-defaults -u root -S "$work/s" -e 'select 1' > /dev/null 2>&1 && break; sleep 0.5; done
  mariadb --no-defaults -u root -S "$work/s" -e "create database fg; create user fg@'127.0.0.1' identified by 'test'; create user fg@localhost identified by 'test'; grant all on fg.* to fg@'127.0.0.1'; grant all on fg.* to fg@localhost"
  PC_DB='mysql:host=127.0.0.1;port=3308;dbname=fg'
fi
echo test | php server/relay-setup.php "$work/relay" "$PC_DB" fg
FG_RELAY_CONFIG="$work/relay/config.php" PHP_CLI_SERVER_WORKERS=6 nohup php -S 127.0.0.1:8090 -t server > "$work/php.log" 2>&1 &

dotnet build tools/FakePc -c Debug -v q -nologo > "$work/build.log" 2>&1 || { cat "$work/build.log"; exit 1; }
rm -f "$work/ask"
mkfifo "$work/ask"
FOCUSGUARD_RELAY=http://127.0.0.1:8090/api/relay.php FOCUSGUARD_APP=http://127.0.0.1:8090/app/ nohup dotnet run --no-build --project tools/FakePc -- "$work/pc" < "$work/ask" > "$work/answers" 2> "$work/pc.log" &
nohup sleep 3000 > "$work/ask" & # Keeps it open.
echo '{"command":"pairPhone","pin":"1234"}' > "$work/ask"
for _ in $(seq 60); do
  sed -nE 's/.*(#1\.[A-Za-z0-9_.-]+).*/\1/p' "$work/answers" | head -1 > "$work/code"
  [ -s "$work/code" ] && { echo "The pretend PC is ready"; exit 0; }
  sleep 0.5
done
echo 'The pretend PC gave no code'; cat "$work/answers"; tail -30 "$work/pc.log"; exit 1
