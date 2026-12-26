#!/bin/zsh
set -euo pipefail
cd "${0:A:h:h}"

if (( $# != 2 )); then
  print -u2 'Usage: scripts/create-dmg.sh APP OUTPUT_DMG'
  exit 1
fi

application=${1:A}
output=${2:A}
if [[ ! -d "$application" || "$application" != *.app || ! -f "$application/Contents/Info.plist" ]]; then
  print -u2 'Choose a built .app bundle.'
  exit 1
fi
if [[ -e "$output" ]]; then
  print -u2 'Refusing to replace an existing disk image.'
  exit 1
fi

source scripts/signing-configuration.sh
nashi_load_signing_configuration
nashi_require_developer_id_release
nashi_verify_signing_identity "$application"

mkdir -p "${output:h}"
work=$(mktemp -d "${output:h}/.nashi-dmg.XXXXXX")
temporary="$work/${output:t}"
cleanup() { rm -rf "$work"; }
trap cleanup EXIT INT TERM
mkdir -p "$work/root"
ditto "$application" "$work/root/Nashi.app"
ln -s /Applications "$work/root/Applications"

hdiutil create -quiet -fs HFS+ -format UDZO -volname Nashi -srcfolder "$work/root" "$temporary"
codesign --force --sign "$nashi_signing_identity" --timestamp "$temporary"
codesign --verify --strict --verbose=2 "$temporary"
nashi_verify_signing_identity "$temporary"
if ! ln "$temporary" "$output"; then
  print -u2 'Refusing to replace a disk image created by another release process.'
  exit 1
fi
rm "$temporary"
print "$output"
