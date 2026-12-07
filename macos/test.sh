#!/bin/bash
# Builds and runs the macOS unit tests against the shared fixtures in tests/fixtures.
set -euo pipefail
script_dir="$(cd "$(dirname "$0")" && pwd -P)"
cd "$script_dir"
out="$(mktemp -d)"
trap 'rm -rf "$out"' EXIT
xcrun swiftc -parse-as-library -swift-version 5 \
    -target "$(uname -m)-apple-macosx14.0" -sdk "$(xcrun --show-sdk-path)" \
    QuotaCore.swift GeminiProbe.swift LiveReaders.swift QuotaStore.swift Tests/QuotaTests.swift \
    -o "$out/t3quota-tests"
"$out/t3quota-tests"
