#!/usr/bin/env bash
# Builds a release zip and the signed update feed for focusguard.uk/updates/.
# Usage: tools/make-release.sh [--step app|setup|feed] <signing-key.pem> ["notes"]
# Without --step it does everything, and Windows shows no publisher. To sign for Windows, do one step at a time and run
# tools/sign-windows.ps1 on a PC with the certificate in between:
#   --step app     builds out/FocusGuard.                         Then sign that folder.
#   --step setup   zips it and builds Setup from the zip.         Then sign out/release/FocusGuard-Setup-<version>.exe.
#   --step feed    writes the signed update feed.
# Output in out/release/: FocusGuard-<version>.zip, latest.json, latest.json.sig, app-categories.json(.sig),
# known-programs.json(.sig), school-sites.json(.sig), ai-sites.json(.sig),
# homework-providers.json(.sig). Upload them all to
# public_html/updates/ on the hosting. The version comes from Directory.Build.props; bump it first.
set -euo pipefail
step=all
if [ "${1:-}" = --step ]; then step="${2:?app, setup or feed}"; shift 2; fi
case "$step" in all|app|setup|feed) ;; *) echo "Unknown step: $step" >&2; exit 1 ;; esac
key="${1:?signing key .pem}"
notes="${2:-}"
cd "$(dirname "$0")/.."
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props)
out=out/release
pub=out/FocusGuard
zip="FocusGuard-$version.zip"
setup="FocusGuard-Setup-$version.exe"
mkdir -p "$out"
if [ "$step" = all ] || [ "$step" = app ]; then
rm -rf "$pub" && mkdir -p "$pub"
dotnet publish src/FocusGuard.Service -c Release -o "$pub" >/dev/null
dotnet publish src/FocusGuard.Tray -c Release -o "$pub" >/dev/null
cp installer/*.ps1 installer/*.cmd "$pub"/
find "$pub" -name '*.pdb' -delete
fi
if [ "$step" = all ] || [ "$step" = setup ]; then
rm -f "$out/$zip"
(cd "$pub" && zip -qr -X "../release/$zip" .)
# The Setup wizard carries the same files inside one exe.
rm -rf out/setup
dotnet publish src/FocusGuard.Setup -c Release -o out/setup -p:PayloadZip="$PWD/$out/$zip" >/dev/null
cp out/setup/FocusGuard-Setup.exe "$out/$setup"  # .NET Framework 4.8 exe with the app zip inside
tools/sign-setup.sh "$key" "$out/$setup"
fi
if [ "$step" = app ] || [ "$step" = setup ]; then echo "Step $step done for $version"; exit; fi
sha=$(sha256sum "$out/$zip" | cut -d' ' -f1)
size=$(stat -c %s "$out/$zip")
python3 - "$version" "$zip" "$sha" "$size" "$notes" > "$out/latest.json" <<'PY'
import json, sys
v, z, sha, size, notes = sys.argv[1:]
print(json.dumps({"version": v, "url": f"https://focusguard.uk/updates/{z}", "sha256": sha, "size": int(size), "notes": notes}, indent=2))
PY
openssl dgst -sha256 -sign "$key" -out "$out/latest.json.sig" "$out/latest.json"
openssl dgst -sha256 -verify <(openssl ec -in "$key" -pubout 2>/dev/null) -signature "$out/latest.json.sig" "$out/latest.json"
# The list of school websites, the app list for sorting new apps (games, video, social) and the list of programs a PC needs and antivirus makers, signed
# with the same key. Upload with the feed. To change only a list, raise its "version" and use tools/sign-list.sh.
for list in app-categories known-programs school-sites ai-sites homework-providers; do tools/sign-list.sh "$key" "$list"; done
echo "Release $version ready in $out (Setup: $setup)"
