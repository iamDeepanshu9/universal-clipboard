#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
mkdir -p artifacts
swiftc -swift-version 5 -target arm64-apple-macosx26.0 \
  -module-cache-path "${CLANG_MODULE_CACHE_PATH:-$PWD/artifacts/swift-module-cache}" \
  -o artifacts/macos-protocol-checks apps/macos/Sources/UniversalClipboard/Wire.swift \
  apps/macos/Tests/UniversalClipboardTests/main.swift
artifacts/macos-protocol-checks

if [[ "${1:-}" == "--network" ]]; then
  swiftc -swift-version 5 -target arm64-apple-macosx26.0 \
    -module-cache-path "${CLANG_MODULE_CACHE_PATH:-$PWD/artifacts/swift-module-cache}" \
    -o artifacts/macos-pairing-smoke apps/macos/Sources/UniversalClipboard/{Discovery,Identity,Server,Wire}.swift \
    apps/macos/Tests/PairingSmoke/main.swift
  python3 scripts/pairing-smoke.py
fi
