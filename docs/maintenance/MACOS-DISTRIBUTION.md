# macOS Developer ID distribution

Nashi's production macOS release is a Developer ID-signed, Apple-notarized DMG. Local contributor builds remain ad-hoc signed and need no paid Apple account. The production workflow is manual, runs only from `main`, uses the protected `macos-production` GitHub environment, and refuses to publish if any signing, notarization, stapling, Gatekeeper, architecture, or Sparkle check fails.

## Required accounts and keys

The maintainer needs an active Apple Developer Program membership. In Certificates, Identifiers & Profiles, create a **Developer ID Application** certificate, install it with its private key, and export the certificate and private key from Keychain Access as a password-protected `.p12`. Do not commit that file.

Create an App Store Connect API key that is authorized for notarization and download its `.p8` private key once. Record its key ID and issuer ID. Keep using Nashi's existing Sparkle Ed25519 private key; do not generate a replacement merely for this migration. The public half already embedded in `Resources/Info.plist` and `Configuration/Updates.public.plist` must continue to match it.

Configure these secrets on the protected `macos-production` GitHub environment:

| Secret | Value |
| --- | --- |
| `APPLE_CERTIFICATE_BASE64` | Base64 of the exported `.p12` |
| `APPLE_CERTIFICATE_PASSWORD` | Password used when exporting the `.p12` |
| `APPLE_SIGNING_IDENTITY` | Exact 40-hex SHA-1 of the Developer ID Application certificate |
| `APPLE_TEAM_ID` | Ten-character Apple Developer Team ID |
| `APPLE_API_KEY_BASE64` | Base64 of the App Store Connect `.p8` key |
| `APPLE_API_KEY_ID` | App Store Connect API key ID |
| `APPLE_API_ISSUER_ID` | App Store Connect issuer ID |
| `SPARKLE_PRIVATE_KEY_BASE64` | Base64 of the existing Sparkle Ed25519 private-key export |

On macOS, `base64 < DeveloperID.p12 | tr -d '\n' | pbcopy` and the equivalent command for each key produce the single-line secret value. Obtain the signing SHA-1 with `security find-identity -v -p codesigning`; choose the line whose identity is `Developer ID Application`, not `Apple Development` or `Developer ID Installer`.

Protect the environment with required reviewers and allow deployment only from `main`. The workflow has no pull-request trigger, so forked or untrusted pull requests never receive signing credentials.

## Create a release

Open **Actions → Signed and notarized macOS release → Run workflow** on `main`. Enter the semantic version (for example `0.8.0`) and a new numeric build number. The workflow:

1. imports the `.p12` into an ephemeral keychain;
2. builds and signs Nashi, Sparkle, and its XPC helpers from the inside out with Hardened Runtime and secure timestamps;
3. creates a drag-and-drop DMG containing `Nashi.app` and an `/Applications` shortcut;
4. signs the DMG, submits it with `notarytool`, requires `Accepted`, staples the ticket, and validates it;
5. mounts the DMG and checks Developer ID identity, Team ID, Hardened Runtime, `arm64`, Gatekeeper acceptance, and nested signatures;
6. creates the Sparkle Ed25519 signature and signed appcast from that final stapled DMG; and
7. publishes the versioned and stable-name DMG, a compatibility ZIP, appcast, and SHA-256 files while carrying the current Windows ZIP and update manifest into the same GitHub Release.

The workflow deletes the temporary keychain and decoded credentials even after failure. It never falls back to an unsigned artifact.

Public download pages intentionally keep linking to the existing ZIP until the first signed and notarized DMG release has actually been published. In the release that makes the stable-name DMG available, switch the EN/TR download links to the DMG, update the EN/TR notarization-status text while preserving the Windows Authenticode warning, and regenerate both site pages with `scripts/build-site.py`.

## Local verification and troubleshooting

After downloading a release, verify it without disabling Gatekeeper:

```sh
export NASHI_SIGNING_MODE=developer-id
export NASHI_SIGNING_IDENTITY=<certificate-sha1>
export NASHI_TEAM_ID=<team-id>
scripts/validate-macos-distribution.sh Nashi-macOS-arm64.dmg
```

For notarization failures, download the `macos-notarization-log` workflow artifact. Missing secure timestamps usually indicate blocked access to Apple's timestamp service. Hardened Runtime errors mean a nested executable was not signed through `scripts/build-app.sh`. A Team ID mismatch means the `.p12`, SHA-1, and Team ID secrets do not belong together. A Sparkle verification error means `SPARKLE_PRIVATE_KEY_BASE64` does not match the committed public key; restore the existing key rather than changing the public key casually.

The previous public builds used a non-Apple local certificate (`Tangerine Local Updates`, without an Apple Team ID). The unchanged Sparkle Ed25519 key preserves archive authenticity, but Sparkle's documented certificate-rotation guarantee applies to Developer ID-signed applications and does not guarantee this local-certificate-to-Developer-ID transition. Before publishing, exercise an update from the latest public ZIP on a disposable Mac user account. If Sparkle rejects the transition, publish the notarized DMG as a required one-time manual reinstall; do not weaken Sparkle validation or rotate the Ed25519 key at the same time.

Apple references: [Developer ID](https://developer.apple.com/developer-id/), [custom notarization workflow](https://developer.apple.com/documentation/security/customizing-the-notarization-workflow), and [distribution-signed code](https://developer.apple.com/documentation/xcode/creating-distribution-signed-code-for-the-mac/). Sparkle references: [documentation](https://sparkle-project.org/documentation/) and [publishing updates](https://sparkle-project.org/documentation/publishing/).
