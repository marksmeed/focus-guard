#!/usr/bin/env bash
# Signs one of the lists that PCs download between releases. PCs only take a list with a higher "version" than theirs.
# Usage: tools/sign-list.sh <signing-key.pem> app-categories|known-programs|school-sites|ai-sites|homework-providers
# Output in out/release/: <list>.json and <list>.json.sig. Upload both to public_html/updates/, the .sig first.
set -euo pipefail
key="${1:?signing key .pem}"
list="${2:?app-categories, known-programs, school-sites, ai-sites or homework-providers}"
cd "$(dirname "$0")/.."
out=out/release
mkdir -p "$out"
cp "src/FocusGuard.Core/$list.json" "$out/$list.json"
openssl dgst -sha256 -sign "$key" -out "$out/$list.json.sig" "$out/$list.json"
openssl dgst -sha256 -verify <(openssl ec -in "$key" -pubout 2>/dev/null) -signature "$out/$list.json.sig" "$out/$list.json"
