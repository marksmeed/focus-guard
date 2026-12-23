#!/usr/bin/env bash
# Signs a built FocusGuard Setup in place, so FocusGuard doesn't close it (see src/FocusGuard.Core/SetupSignature.cs).
# Do this before adding a Windows signature: that has to be the last change to the file.
# Usage: tools/sign-setup.sh <signing-key.pem> <FocusGuard-Setup.exe>
set -euo pipefail
key="${1:?signing key .pem}"
file="${2:?Setup .exe}"
if [ "$(tail -c 8 "$file" | tr -d '\0')" = FGSETUP1 ]; then echo "Already signed: $file" >&2; exit 1; fi
# Windows' signature goes at the end and fills in the checksum, so the check reads the checksum as 0. Make it 0 here.
python3 - "$file" <<'PY'
import struct, sys
with open(sys.argv[1], "r+b") as f:
    f.seek(0x3C); optional = struct.unpack("<I", f.read(4))[0] + 24
    f.seek(optional); directory = optional + {0x10B: 96, 0x20B: 112}[struct.unpack("<H", f.read(2))[0]] + 32
    f.seek(directory)
    if any(f.read(8)): sys.exit("This Setup already has a Windows signature. Start from the unsigned one.")
    f.seek(optional + 64); f.write(bytes(4))
PY
sig=$(mktemp)
trap 'rm -f "$sig"' EXIT
printf 'focusguard-setup:%s' "$(sha256sum "$file" | cut -d' ' -f1)" | openssl dgst -sha256 -sign "$key" -out "$sig"
size=$(stat -c %s "$sig")
{ cat "$sig"; printf "\\x$(printf %02x "$size")\\x00FGSETUP1"; } >> "$file"
