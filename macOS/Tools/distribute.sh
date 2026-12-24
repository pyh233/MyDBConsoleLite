#!/bin/bash
# Use a disposable signing keychain on the macOS Actions runner.
set -euo pipefail
cd "$(dirname "$0")/../.."
if [[ -z "${MAC_CERT_P12:-}${MAC_CERT_PASSWORD:-}${APPLE_ID:-}${APPLE_TEAM_ID:-}${APPLE_APP_PASSWORD:-}" ]]; then
  echo "::warning::No Developer ID configured. Using ad-hoc signing without notarization."
  exec bash macOS/Tools/package-macos.sh
fi
: "${MAC_CERT_P12:?}" "${MAC_CERT_PASSWORD:?}" "${RUNNER_TEMP:?}"
keychain="$RUNNER_TEMP/signing.keychain-db"
cert="$RUNNER_TEMP/identity.p12"
password=$(openssl rand -hex 32)
trap 'security delete-keychain "$keychain" || true; rm -f "$cert"' EXIT
umask 077
printf '%s' "$MAC_CERT_P12" | base64 -D > "$cert"
security create-keychain -p "$password" "$keychain"
security set-keychain-settings -lut 3600 "$keychain"
security unlock-keychain -p "$password" "$keychain"
security import "$cert" -k "$keychain" -P "$MAC_CERT_PASSWORD" -T /usr/bin/codesign
security set-key-partition-list -S apple-tool:,apple:,codesign: -s -k "$password" "$keychain" >/dev/null
security list-keychains -d user -s "$keychain"
security default-keychain -d user -s "$keychain"
MAC_SIGN_IDENTITY=$(security find-identity -v -p codesigning "$keychain" | awk '/Developer ID Application:/ {print $2; exit}')
export MAC_SIGN_IDENTITY
: "${MAC_SIGN_IDENTITY:?Missing Developer ID Application certificate}"
if [[ -n "${APPLE_ID:-}${APPLE_TEAM_ID:-}${APPLE_APP_PASSWORD:-}" ]]; then
  : "${APPLE_ID:?}" "${APPLE_TEAM_ID:?}" "${APPLE_APP_PASSWORD:?}"
  export NOTARY_PROFILE=mydbconsole
  xcrun notarytool store-credentials "$NOTARY_PROFILE" --apple-id "$APPLE_ID" --team-id "$APPLE_TEAM_ID" --password "$APPLE_APP_PASSWORD"
fi
unset MAC_CERT_P12 MAC_CERT_PASSWORD APPLE_ID APPLE_TEAM_ID APPLE_APP_PASSWORD
bash macOS/Tools/package-macos.sh
