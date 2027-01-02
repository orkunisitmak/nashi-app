#!/bin/zsh
set -euo pipefail
cd "${0:A:h:h}"
if (( $# != 2 )); then print -u2 'Usage: scripts/prepare-public-release.sh VERSION BUILD'; exit 1; fi
if [[ ! "$1" =~ '^[0-9]+\.[0-9]+\.[0-9]+$' || ! "$2" =~ '^[0-9]+$' ]]; then print -u2 'Use numeric release versions.'; exit 1; fi
export NASHI_APP_VERSION=$1 NASHI_BUILD_NUMBER=$2
export NASHI_UPDATE_CONFIG="$PWD/Configuration/Updates.public.plist"
export NASHI_APP_OUTPUT=${NASHI_APP_OUTPUT:-"$PWD/build/public-$1-$2/Nashi.app"}
source scripts/signing-configuration.sh
nashi_load_signing_configuration
nashi_require_developer_id_release
feed_directory="$PWD/build/public-feed-$1-$2"
mkdir -p "$feed_directory"
archive="$feed_directory/Nashi-macOS-arm64-$1-$2.dmg"
if [[ -e "$archive" ]]; then print -u2 'This release archive already exists. Keep it immutable and increment the version.'; exit 1; fi
scripts/build-app.sh release
python3 scripts/audit-release.py "$NASHI_APP_OUTPUT"
scripts/create-dmg.sh "$NASHI_APP_OUTPUT" "$archive"
scripts/notarize-dmg.sh "$archive"
scripts/validate-macos-distribution.sh "$archive"
xcrun stapler staple "$NASHI_APP_OUTPUT"
xcrun stapler validate "$NASHI_APP_OUTPUT"
codesign --verify --deep --strict --verbose=2 "$NASHI_APP_OUTPUT"
spctl --assess --type execute --verbose=4 "$NASHI_APP_OUTPUT"
key_options=(--account "${NASHI_UPDATE_KEY_ACCOUNT:-local.tangerine.replica}")
if [[ -n "${NASHI_UPDATE_KEY_FILE:-}" ]]; then key_options=(--ed-key-file "$NASHI_UPDATE_KEY_FILE"); fi
sparkle="$PWD/.build/artifacts/sparkle/Sparkle/bin"
prefix="https://github.com/orkunisitmak/nashi-app/releases/download/v$1-$2/"
"$sparkle/generate_appcast" "${key_options[@]}" --download-url-prefix "$prefix" "$feed_directory"
"$sparkle/sign_update" "${key_options[@]}" --verify "$feed_directory/appcast.xml"
python3 scripts/validate-update-feed.py "$feed_directory/appcast.xml" "$2"
upload_directory="$PWD/build/public-upload-$1-$2"
mkdir -p "$upload_directory"
zip="$upload_directory/Nashi-macOS-arm64-$1-$2.zip"
python3 scripts/archive-app.py "$NASHI_APP_OUTPUT" "$zip"
cp "$archive" "$upload_directory/${archive:t}"
cp "$archive" "$upload_directory/Nashi-macOS-arm64.dmg"
cp "$zip" "$upload_directory/Nashi-macOS-arm64.zip"
cp "$feed_directory/appcast.xml" "$upload_directory/appcast.xml"
(cd "$upload_directory" && shasum -a 256 "${archive:t}" Nashi-macOS-arm64.dmg "${zip:t}" Nashi-macOS-arm64.zip) >"$upload_directory/SHA256SUMS-macOS.txt"
print "Notarized public disk image and signed feed: $feed_directory"
