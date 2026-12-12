#!/bin/zsh
set -euo pipefail
cd "${0:A:h:h}"

if (( $# != 1 )); then
  print -u2 'Usage: scripts/validate-macos-distribution.sh DMG'
  exit 1
fi

dmg=${1:A}
source scripts/signing-configuration.sh
nashi_load_signing_configuration
nashi_require_developer_id_release

codesign --verify --strict --verbose=2 "$dmg"
nashi_verify_signing_identity "$dmg"
dmg_details=$(codesign -dv --verbose=4 "$dmg" 2>&1)
[[ "$dmg_details" == *$'\nTimestamp='* ]] || { print -u2 'DMG does not have a secure signing timestamp.'; exit 1; }
xcrun stapler validate "$dmg"
spctl --assess --type open --context context:primary-signature --verbose=4 "$dmg"

mount=$(mktemp -d "${TMPDIR:-/tmp}/nashi-mount.XXXXXX")
mounted=false
detach_mount() {
  local attempt
  for attempt in 1 2 3; do
    if hdiutil detach -quiet "$mount"; then return 0; fi
    sleep 1
  done
  return 1
}
cleanup() {
  if [[ "$mounted" == true ]] && ! detach_mount; then
    print -u2 "Could not detach DMG from $mount"
  fi
  rmdir "$mount" 2>/dev/null || true
}
trap cleanup EXIT INT TERM
hdiutil attach -quiet -readonly -nobrowse -noautoopen -mountpoint "$mount" "$dmg"
mounted=true
application="$mount/Nashi.app"
[[ -d "$application" ]] || { print -u2 'DMG does not contain Nashi.app.'; exit 1; }
[[ -L "$mount/Applications" && "$(readlink "$mount/Applications")" == /Applications ]] || {
  print -u2 'DMG does not contain the expected Applications shortcut.'
  exit 1
}

codesign --verify --deep --strict --verbose=2 "$application"
app_details=$(codesign -dv --verbose=4 "$application" 2>&1)
print -r -- "$app_details"
nashi_verify_signing_identity "$application"
spctl --assess --type execute --verbose=4 "$application"

[[ "$app_details" == *$'\nTimestamp='* ]] || { print -u2 'Nashi.app does not have a secure signing timestamp.'; exit 1; }
flags=$(print -r -- "$app_details" | sed -n 's/^CodeDirectory .* flags=\([^ ]*\).*/\1/p')
[[ "$flags" == *runtime* ]] || { print -u2 'Nashi.app does not have Hardened Runtime enabled.'; exit 1; }

expected=${NASHI_EXPECTED_ARCHITECTURES:-arm64}
actual=$(lipo -archs "$application/Contents/MacOS/Nashi")
expected_sorted=$(print -r -- "$expected" | tr ' ' '\n' | sort | xargs)
actual_sorted=$(print -r -- "$actual" | tr ' ' '\n' | sort | xargs)
[[ "$actual_sorted" == "$expected_sorted" ]] || {
  print -u2 "Unexpected architectures: expected '$expected_sorted', found '$actual_sorted'."
  exit 1
}
if ! detach_mount; then
  print -u2 "Could not detach DMG from $mount after three attempts."
  exit 1
fi
mounted=false
rmdir "$mount"
trap - EXIT INT TERM
print "PASS notarized Developer ID distribution: $dmg ($actual_sorted)"
