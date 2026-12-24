#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/../.."
version=$(/usr/libexec/PlistBuddy -c 'Print :CFBundleShortVersionString' macOS/Info.plist)
app="MyDBConsole Lite.app"
name="MyDBConsoleLite-$version-macOS-arm64.dmg"
mkdir -p .build/release
stage=$(mktemp -d "$PWD/.build/macos-package.XXXXXX")
mounted=false
cleanup() {
  if [ "$mounted" = true ]; then
    hdiutil detach -quiet "$stage/check" || return 1
  fi
  rm -rf "$stage"
}
trap cleanup EXIT

mkdir -p "$stage"/{volume,check}
APP_OUTPUT_DIR="$stage/volume" bash macOS/build.sh release
ln -s /Applications "$stage/volume/Applications"

hdiutil create -fs HFS+ -format UDZO -volname "MyDBConsole Lite" \
  -srcfolder "$stage/volume" "$stage/$name"
if [[ "${MAC_SIGN_IDENTITY:--}" != - ]]; then
  codesign --force --timestamp --sign "$MAC_SIGN_IDENTITY" "$stage/$name"
  codesign --verify --strict "$stage/$name"
  if [[ -n "${NOTARY_PROFILE:-}" ]]; then
    xcrun notarytool submit "$stage/$name" --keychain-profile "$NOTARY_PROFILE" --wait
    xcrun stapler staple "$stage/$name"
    xcrun stapler validate "$stage/$name"
    spctl -a -t open --context context:primary-signature -v "$stage/$name"
  fi
fi
hdiutil verify "$stage/$name"
hdiutil attach -nobrowse -noautoopen -readonly -mountpoint "$stage/check" "$stage/$name"
mounted=true
test "$(readlink "$stage/check/Applications")" = /Applications
diff -qr "$stage/volume/$app" "$stage/check/$app"
lipo "$stage/check/$app/Contents/MacOS/MyDBConsoleLite" -verify_arch arm64
codesign -d --verbose=2 "$stage/check/$app"
codesign --verify --deep --strict --verbose=2 "$stage/check/$app"
hdiutil detach -quiet "$stage/check"
mounted=false
mv "$stage/$name" ".build/release/$name"
echo ".build/release/$name"
