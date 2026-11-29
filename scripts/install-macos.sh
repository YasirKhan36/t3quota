#!/bin/bash
set -euo pipefail

repo="YasirKhan36/t3quota"
bundle_id="local.t3quota"
target_dir="$HOME/Applications"
version="${T3QUOTA_VERSION:-}"
open_after=true
mode="install"

usage() {
    cat <<'USAGE'
Usage: bash install-macos.sh [options]

Downloads and installs the prebuilt universal t3quota.app from GitHub Releases.

Options:
  --version <tag>     Install a specific release tag (e.g. v1.0.0); defaults to latest
  --applications      Install or uninstall in /Applications instead of ~/Applications
  --no-open           Install without launching t3quota afterwards
  --uninstall         Quit and remove the installed t3quota.app
  -h, --help          Show this help
USAGE
}

while [[ $# -gt 0 ]]; do
    case "$1" in
        --version)
            if [[ $# -lt 2 ]]; then
                printf 'Missing value for --version\n' >&2
                exit 1
            fi
            version="$2"
            shift 2
            ;;
        --applications)
            target_dir="/Applications"
            shift
            ;;
        --no-open)
            open_after=false
            shift
            ;;
        --uninstall)
            mode="uninstall"
            shift
            ;;
        -h|--help)
            usage
            exit 0
            ;;
        *)
            printf 'Unknown option: %s\n' "$1" >&2
            usage >&2
            exit 1
            ;;
    esac
done

resolve_version() {
    if [[ -n "$version" ]]; then
        [[ "$version" == v* ]] || version="v$version"
        printf '%s\n' "$version"
        return
    fi

    local latest_url
    latest_url="$(curl -fsSL -o /dev/null -w '%{url_effective}' "https://github.com/$repo/releases/latest")"
    local tag="${latest_url##*/}"
    if [[ -z "$tag" || "$tag" == "releases" || "$tag" == "latest" ]]; then
        printf 'Could not determine the latest t3quota release tag.\n' >&2
        exit 1
    fi
    printf '%s\n' "$tag"
}

quit_running() {
    if pgrep -x t3quota >/dev/null 2>&1; then
        pkill -TERM -x t3quota || true
        for _ in 1 2 3 4 5 6 7 8 9 10; do
            pgrep -x t3quota >/dev/null 2>&1 || break
            sleep 0.2
        done
    fi
}

bundle_matches() {
    local id
    id="$(/usr/libexec/PlistBuddy -c 'Print CFBundleIdentifier' "$1/Contents/Info.plist" 2>/dev/null || true)"
    [[ "$id" == "$bundle_id" ]]
}

if [[ "$mode" == "uninstall" ]]; then
    bundle="$target_dir/t3quota.app"
    if [[ ! -e "$bundle" ]]; then
        printf 'No installation found at %s\n' "$bundle"
        exit 0
    fi
    if [[ -L "$bundle" ]] || ! bundle_matches "$bundle"; then
        printf 'Refusing to remove a different app: %s\n' "$bundle" >&2
        exit 1
    fi
    quit_running
    rm -rf "$bundle"
    printf 'Removed %s\n' "$bundle"
    printf 'To also clear saved preferences, run: defaults delete %s\n' "$bundle_id"
    exit 0
fi

tag="$(resolve_version)"
asset="t3quota-${tag}-macos-universal.zip"
base_url="https://github.com/$repo/releases/download/$tag"

mkdir -p "$target_dir"
target_dir="$(cd "$target_dir" && pwd -P)"
bundle="$target_dir/t3quota.app"

if [[ -L "$bundle" ]]; then
    printf 'Refusing to replace a symbolic link: %s\n' "$bundle" >&2
    exit 1
fi
if [[ -e "$bundle" ]] && ! bundle_matches "$bundle"; then
    printf 'Refusing to replace a different app: %s\n' "$bundle" >&2
    exit 1
fi

stage_dir="$(mktemp -d "${TMPDIR:-/tmp}/t3quota-release.XXXXXX")"
backup="$stage_dir/Previous.app"

cleanup() {
    if [[ -e "$backup" && ! -e "$bundle" ]]; then
        mv "$backup" "$bundle" || printf 'Previous app preserved at %s\n' "$backup" >&2
    fi
    rm -rf "$stage_dir"
}
trap cleanup EXIT

printf 'Downloading %s...\n' "$asset"
curl -fsSL "$base_url/$asset" -o "$stage_dir/$asset"
curl -fsSL "$base_url/SHA256SUMS.txt" -o "$stage_dir/SHA256SUMS.txt"

expected_sha="$(awk -v file="$asset" '$2 == file || $2 == "*" file { print $1; exit }' "$stage_dir/SHA256SUMS.txt")"
if [[ -z "$expected_sha" ]]; then
    printf 'Checksum for %s not found in SHA256SUMS.txt\n' "$asset" >&2
    exit 1
fi
actual_sha="$(shasum -a 256 "$stage_dir/$asset" | awk '{ print $1 }')"
if [[ "$actual_sha" != "$expected_sha" ]]; then
    printf 'SHA-256 mismatch for %s\nExpected: %s\nActual:   %s\n' "$asset" "$expected_sha" "$actual_sha" >&2
    exit 1
fi

ditto -x -k "$stage_dir/$asset" "$stage_dir/unpacked"
staged="$stage_dir/unpacked/t3quota.app"
if [[ ! -d "$staged" ]]; then
    printf 'Downloaded archive did not contain t3quota.app\n' >&2
    exit 1
fi

if ! bundle_matches "$staged"; then
    printf 'Unexpected bundle identifier in downloaded t3quota.app\n' >&2
    exit 1
fi

quit_running
if [[ -e "$bundle" ]]; then
    mv "$bundle" "$backup"
fi
mv "$staged" "$bundle"
printf 'Installed %s (%s)\n' "$bundle" "$tag"

if [[ "$open_after" == true ]]; then
    open "$bundle"
    printf 'Opened %s\n' "$bundle"
fi
