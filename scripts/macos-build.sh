#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."

app="$PWD/artifacts/macos/Universal Clipboard.app"
mkdir -p "$app/Contents/MacOS"
swiftc -swift-version 5 -target arm64-apple-macosx26.0 -O \
  -module-cache-path "${CLANG_MODULE_CACHE_PATH:-$PWD/artifacts/swift-module-cache}" \
  -o "$app/Contents/MacOS/UniversalClipboard" apps/macos/Sources/UniversalClipboard/*.swift
cp apps/macos/Info.plist "$app/Contents/Info.plist"

if [[ -z "${MACOS_SIGN_IDENTITY:-}" ]]; then
  codesign --force --sign - "$app"
  ditto -c -k --keepParent "$app" artifacts/UniversalClipboard-macOS-arm64-dev.zip
  exit
fi

: "${MACOS_NOTARY_PROFILE:?Set MACOS_NOTARY_PROFILE to the notarytool Keychain profile}"
codesign --force --options runtime --timestamp --sign "$MACOS_SIGN_IDENTITY" "$app"
stage="$(mktemp -d)"
trap 'rm -rf "$stage"' EXIT
ditto "$app" "$stage/Universal Clipboard.app"
ln -s /Applications "$stage/Applications"
dmg="$PWD/artifacts/UniversalClipboard-macOS-arm64.dmg"
hdiutil create -ov -volname "Universal Clipboard" -srcfolder "$stage" -format UDZO "$dmg"
codesign --force --timestamp --sign "$MACOS_SIGN_IDENTITY" "$dmg"
xcrun notarytool submit "$dmg" --keychain-profile "$MACOS_NOTARY_PROFILE" --wait
xcrun stapler staple "$dmg"
xcrun stapler validate "$dmg"
codesign --verify --strict "$dmg"
