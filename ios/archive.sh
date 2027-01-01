#!/bin/bash
# Builds the app for a real iPhone, as an archive that isn't signed by Apple yet:  ios/archive.sh <folder> [build number] [team]
# Signing while archiving would need an iPhone registered with Apple, so what the app may use is only written into it here.
# send.sh then has Apple sign it. This has no secrets, because everything that is built runs here.
set -euo pipefail
cd "$(dirname "$0")"
archive=$1/FocusCollie.xcarchive
xcodegen --quiet
xcodebuild archive -project FocusCollie.xcodeproj -scheme FocusCollie -configuration Release -destination 'generic/platform=iOS' -archivePath "$archive" \
  CURRENT_PROJECT_VERSION="${2:-1}" DEVELOPMENT_TEAM="${3:-}" CODE_SIGNING_ALLOWED=NO -quiet
app=$archive/Products/Applications/FocusCollie.app
plutil -remove NSAppTransportSecurity "$app/Info.plist" # Only the tests need it.
sed 's/<string>development</<string>production</' App/FocusCollie.entitlements > "$1/app.entitlements" # Which of Apple's two alert services.
codesign --force --sign - --entitlements AlertService/AlertService.entitlements "$app/PlugIns/AlertService.appex"
codesign --force --sign - --entitlements "$1/app.entitlements" "$app"
codesign --display --entitlements - --xml "$app" 2> /dev/null | grep -q '<string>production</string>'
codesign --display --entitlements - --xml "$app/PlugIns/AlertService.appex" 2> /dev/null | grep -q group.uk.focuscollie.app
echo "$archive"
