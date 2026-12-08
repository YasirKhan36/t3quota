#!/bin/bash
set -euo pipefail

package_dir="$(cd "$(dirname "$0")" && pwd -P)"
version="2.10.1"
digest="1a856d2a9edb8e628de88121d7be04cf0e2167f8641650b78fca00b14244cf27"
cache="$package_dir/../../.build/sparkle"
distribution="$cache/$version"
archive="$cache/Sparkle-$version.tar.xz"
mkdir -p "$cache"

check_digest() {
    local actual
    actual="$(shasum -a 256 < "$1")"
    if [[ "${actual%% *}" != "$digest" ]]; then
        printf 'Sparkle %s archive SHA-256 mismatch. Remove %s and retry.\n' "$version" "$archive" >&2
        return 1
    fi
}

scratch="$(mktemp -d "$cache/.sparkle.XXXXXX")"
trap 'rm -rf "$scratch"' EXIT
if [[ ! -f "$archive" ]]; then
    curl --fail --location --silent --show-error --proto '=https' --proto-redir '=https' \
        --retry 3 --connect-timeout 15 --max-time 180 \
        "https://github.com/sparkle-project/Sparkle/releases/download/$version/Sparkle-$version.tar.xz" \
        -o "$scratch/Sparkle.tar.xz"
    check_digest "$scratch/Sparkle.tar.xz"
    mv "$scratch/Sparkle.tar.xz" "$archive"
fi
check_digest "$archive"

# Install the versioned cache atomically so concurrent builds cannot observe a partial extract.
if [[ ! -d "$distribution" ]]; then
    mkdir "$scratch/distribution"
    tar -xJf "$archive" -C "$scratch/distribution" ./Sparkle.framework ./bin ./LICENSE
    python3 - "$scratch/distribution" "$distribution" <<'PY'
import errno
import os
import sys

try:
    os.rename(sys.argv[1], sys.argv[2])
except OSError as error:
    if error.errno not in (errno.EEXIST, errno.ENOTEMPTY):
        raise
PY
fi
[[ -f "$distribution/Sparkle.framework/Versions/B/Sparkle" && -x "$distribution/bin/sign_update" ]]
(cd "$distribution" && pwd -P)
