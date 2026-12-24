#!/bin/bash
set -eu
cd "$(dirname "$0")/.."
version=$(/usr/libexec/PlistBuddy -c 'Print :CFBundleShortVersionString' Info.plist)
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

# Isolate build.sh from the installed app and any local runtime data.
mkdir -p "$stage"/{Sources,Native,Tools,volume,check}
cp -X Sources/*.swift "$stage/Sources/"
cp -X Native/Network.h Native/Network.c "$stage/Native/"
cp -X Tools/Icon.swift "$stage/Tools/"
cp -X Info.plist build.sh "$stage/"
bash "$stage/build.sh" release
mv "$stage/$app" "$stage/volume/"
ln -s /Applications "$stage/volume/Applications"

hdiutil create -fs HFS+ -format UDZO -volname "MyDBConsole Lite" \
  -srcfolder "$stage/volume" "$stage/$name"
hdiutil verify "$stage/$name"
hdiutil attach -nobrowse -noautoopen -readonly -mountpoint "$stage/check" "$stage/$name"
mounted=true
test "$(readlink "$stage/check/Applications")" = /Applications
diff -qr "$stage/volume/$app" "$stage/check/$app"
lipo "$stage/check/$app/Contents/MacOS/MyDBConsoleLite" -verify_arch arm64
codesign -d --verbose=2 "$stage/check/$app"
codesign --verify --strict --verbose=2 "$stage/check/$app"
hdiutil detach -quiet "$stage/check"
mounted=false
mv "$stage/$name" ".build/release/$name"
echo ".build/release/$name"
