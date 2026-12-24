#!/bin/bash
set -eu
cd "$(dirname "$0")"
mkdir -p .build/cache
export CLANG_MODULE_CACHE_PATH="$PWD/.build/cache"
object=".build/Network.o"
if [ "${1:-}" = test ]; then object=".build/Network-test.o"; fi
clang -O2 -mmacosx-version-min=13.0 \
  -I/opt/homebrew/opt/mysql/include/mysql -I/opt/homebrew/opt/mysql-client/include/mysql \
  -I/opt/homebrew/opt/libpq/include -I/opt/anaconda3/include -c Native/Network.c -o "$object"
flags=(-swift-version 5 -target arm64-apple-macos13.0 -module-cache-path .build/cache -import-objc-header Native/Network.h)
if [ "${1:-}" = check ]; then swiftc "${flags[@]}" -typecheck Sources/*.swift; exit; fi
if [ "${1:-}" = test ]; then
  swiftc "${flags[@]}" -DTESTING Sources/*.swift Tests/*.swift "$object" -o .build/Tests
  .build/Tests
  exit
fi
if [ "${1:-}" = release ]; then flags+=(-O -whole-module-optimization); fi
# Package separately so the running process keeps its executable until it quits.
app="MyDBConsole Lite.app"
stage=$(mktemp -d .build/package.XXXXXX)
OUT="$stage/$app/Contents"
mkdir -p "$OUT/MacOS" "$OUT/Resources"
swiftc "${flags[@]}" Sources/*.swift "$object" -o "$OUT/MacOS/MyDBConsoleLite"
cp Info.plist "$OUT/"
if [ -f "$app/Contents/Resources/AppIcon.icns" ] && [ "$app/Contents/Resources/AppIcon.icns" -nt Tools/Icon.swift ]; then
  cp "$app/Contents/Resources/AppIcon.icns" "$OUT/Resources/"
else
  swift Tools/Icon.swift "$OUT/Resources/AppIcon.icns"
fi
codesign --force --sign - "$stage/$app"
codesign --verify --strict "$stage/$app"
if [ -d "$app/Contents" ]; then
  swift Tools/SwapContents.swift "$OUT" "$app/Contents"
  mv "$stage/$app" "$stage/previous"
else
  mv "$stage/$app" "$app"
fi
codesign --verify --strict "$app"
