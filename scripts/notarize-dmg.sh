#!/bin/zsh
set -euo pipefail
cd "${0:A:h:h}"

if (( $# != 1 )); then
  print -u2 'Usage: scripts/notarize-dmg.sh DMG'
  exit 1
fi

dmg=${1:A}
if [[ ! -f "$dmg" || "$dmg" != *.dmg ]]; then
  print -u2 'Choose a signed DMG.'
  exit 1
fi

source scripts/signing-configuration.sh
nashi_load_signing_configuration
nashi_require_developer_id_release
nashi_verify_signing_identity "$dmg"

if [[ -n "${NASHI_NOTARY_PROFILE:-}" ]]; then
  notary_auth=(--keychain-profile "$NASHI_NOTARY_PROFILE")
else
  : "${NASHI_NOTARY_KEY:?Set NASHI_NOTARY_KEY to an App Store Connect API private key file}"
  : "${NASHI_NOTARY_KEY_ID:?Set NASHI_NOTARY_KEY_ID}"
  : "${NASHI_NOTARY_ISSUER_ID:?Set NASHI_NOTARY_ISSUER_ID}"
  [[ -f "$NASHI_NOTARY_KEY" ]] || { print -u2 'NASHI_NOTARY_KEY does not exist.'; exit 1; }
  notary_auth=(--key "$NASHI_NOTARY_KEY" --key-id "$NASHI_NOTARY_KEY_ID" --issuer "$NASHI_NOTARY_ISSUER_ID")
fi

response=$(mktemp "${TMPDIR:-/tmp}/nashi-notary-response.XXXXXX.json")
cleanup() { rm -f "$response"; }
trap cleanup EXIT INT TERM
set +e
xcrun notarytool submit "$dmg" "${notary_auth[@]}" --wait --output-format json >"$response"
submit_status=$?
set -e

submission_id=$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1])).get("id", ""))' "$response" 2>/dev/null || true)
notary_status=$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1])).get("status", ""))' "$response" 2>/dev/null || true)
if (( submit_status != 0 )) || [[ "$notary_status" != Accepted ]]; then
  log=${NASHI_NOTARY_LOG:-"$PWD/build/notarization-log.json"}
  mkdir -p "${log:h}"
  if [[ -n "$submission_id" ]]; then
    xcrun notarytool log "$submission_id" "${notary_auth[@]}" "$log" || true
    [[ -f "$log" ]] && cat "$log"
  else
    cat "$response"
  fi
  print -u2 "Notarization failed with status: ${notary_status:-unknown}"
  exit 1
fi

xcrun stapler staple "$dmg"
xcrun stapler validate "$dmg"
print "Accepted and stapled notarization submission: $submission_id"
