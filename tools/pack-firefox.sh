#!/usr/bin/env bash
# Packs the Firefox extension for Mozilla to sign. Give each upload a higher "version" in its manifest.json.
#   tools/pack-firefox.sh [output file]
set -euo pipefail
out=$(realpath -m "${1:-firefox-to-sign.zip}")
cd "$(dirname "$0")/../extension/firefox"
rm -f "$out"
zip -qr -X "$out" .
echo "$out"
