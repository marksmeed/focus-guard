#!/usr/bin/env bash
# Signs a built FocusGuard Setup in place, so FocusGuard doesn't close it (see src/FocusGuard.Core/SetupSignature.cs).
# Usage: tools/sign-setup.sh <signing-key.pem> <FocusGuard-Setup.exe>
set -euo pipefail
key="${1:?signing key .pem}"
file="${2:?Setup .exe}"
if [ "$(tail -c 8 "$file" | tr -d '\0')" = FGSETUP1 ]; then echo "Already signed: $file" >&2; exit 1; fi
sig=$(mktemp)
trap 'rm -f "$sig"' EXIT
printf 'focusguard-setup:%s' "$(sha256sum "$file" | cut -d' ' -f1)" | openssl dgst -sha256 -sign "$key" -out "$sig"
size=$(stat -c %s "$sig")
{ cat "$sig"; printf "\\x$(printf %02x "$size")\\x00FGSETUP1"; } >> "$file"
