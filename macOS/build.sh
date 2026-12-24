#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."
mkdir -p .build/cache
export CLANG_MODULE_CACHE_PATH="$PWD/.build/cache"
bash macOS/Tools/drivers.sh
drivers="$PWD/.build/mac-drivers"
stage=$(mktemp -d "$PWD/.build/package.XXXXXX")
object="$stage/Network.o"
clang -O2 -mmacosx-version-min=13.0 -I"$drivers/include" -c macOS/Native/Network.c -o "$object"
flags=(-swift-version 5 -target arm64-apple-macos13.0 -module-cache-path .build/cache -import-objc-header macOS/Native/Network.h)
if [[ "${1:-}" == check ]]; then swiftc "${flags[@]}" -typecheck macOS/Sources/*.swift; exit; fi
if [[ "${1:-}" == test ]]; then
  mkdir "$stage/MacOS"
  cp -R "$drivers/Frameworks" "$stage/"
  swiftc "${flags[@]}" -DTESTING macOS/Sources/*.swift Tests/*.swift "$object" -o "$stage/MacOS/Tests"
  "$stage/MacOS/Tests"
  exit
fi
if [[ "${1:-}" == release ]]; then flags+=(-O -whole-module-optimization); fi

# Stage separately to preserve the currently running process and its Dock alias.
name="MyDBConsole Lite.app"
dest="${APP_OUTPUT_DIR:-$PWD}"
app="$dest/$name"
out="$stage/$name/Contents"
mkdir -p "$dest" "$out/MacOS" "$out/Resources"
swiftc "${flags[@]}" macOS/Sources/*.swift "$object" -o "$out/MacOS/MyDBConsoleLite"
cp macOS/Info.plist "$out/"
cp -R "$drivers/Frameworks" "$out/"
cp -R "$drivers/licenses" "$out/Resources/"
swift macOS/Tools/Icon.swift "$out/Resources/AppIcon.icns"
sign=(--force --sign "${MAC_SIGN_IDENTITY:--}")
if [[ "${MAC_SIGN_IDENTITY:--}" != - ]]; then sign+=(--options runtime --timestamp); fi
for lib in "$out"/Frameworks/*.dylib; do codesign "${sign[@]}" "$lib"; done
codesign "${sign[@]}" "$stage/$name"
codesign --verify --deep --strict "$stage/$name"
if [[ -d "$app/Contents" ]]; then
  swift macOS/Tools/SwapContents.swift "$out" "$app/Contents"
  mv "$stage/$name" "$stage/previous"
else
  mv "$stage/$name" "$app"
fi
codesign --verify --deep --strict "$app"
