#!/bin/bash
# Builds the app, has Apple sign it, and sends it to App Store Connect, where it is ready for TestFlight:  ios/upload.sh <folder> <build number>
# Needs APPLE_KEY (the text of the key file), APPLE_KEY_ID, APPLE_ISSUER and APPLE_TEAM. Nobody but the testers named there gets the app from this.
set -euo pipefail
work=$1 here=$(cd "$(dirname "$0")" && pwd)
node "$here/apple.mjs"
"$here/archive.sh" "$work" "$2" "$APPLE_TEAM"

(umask 077; printf '%s\n' "$APPLE_KEY" > "$work/key.p8")
trap 'rm -f "$work/key.p8"' EXIT
cat > "$work/options.plist" <<P
<?xml version="1.0" encoding="UTF-8"?>
<plist version="1.0"><dict>
<key>method</key><string>app-store-connect</string>
<key>destination</key><string>upload</string>
<key>signingStyle</key><string>automatic</string>
<key>teamID</key><string>$APPLE_TEAM</string>
<key>manageAppVersionAndBuildNumber</key><false/>
</dict></plist>
P
xcodebuild -exportArchive -archivePath "$work/FocusCollie.xcarchive" -exportOptionsPlist "$work/options.plist" -exportPath "$work/out" \
  -allowProvisioningUpdates -authenticationKeyPath "$work/key.p8" -authenticationKeyID "$APPLE_KEY_ID" -authenticationKeyIssuerID "$APPLE_ISSUER"
