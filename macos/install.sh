#!/bin/bash
set -euo pipefail
caller_pwd="$PWD"
script_dir="$(cd "$(dirname "$0")" && pwd -P)"
repo_root="$(cd "$script_dir/.." && pwd -P)"
cd "$script_dir"

bundle_id="local.t3quota"
mode="install"
target_dir="$HOME/Applications"
dmg_output=""
dmg_source=""
sparkle=false
open_after=true

usage() {
    cat <<'USAGE'
Usage: bash macos/install.sh [options]

Options:
  --applications      Install or uninstall in /Applications instead of ~/Applications
  --no-open           Install without launching the tool afterwards
  --sparkle           Embed Sparkle when building from source
  --dmg [path.dmg]    Build a universal (Apple Silicon + Intel) drag-to-Applications DMG
  --from <path.app>   Package an existing verified .app bundle when using --dmg
  --uninstall         Quit and remove the installed t3quota.app
  -h, --help          Show this help
USAGE
}

while [[ $# -gt 0 ]]; do
    case "$1" in
        --applications)
            target_dir="/Applications"
            shift
            ;;
        --no-open)
            open_after=false
            shift
            ;;
        --sparkle)
            sparkle=true
            shift
            ;;
        --dmg)
            mode="dmg"
            if [[ $# -gt 1 && "$2" != --* ]]; then
                dmg_output="$2"
                shift
            fi
            shift
            ;;
        --from)
            if [[ $# -lt 2 ]]; then
                printf 'Missing value for --from\n' >&2
                exit 1
            fi
            dmg_source="$2"
            shift 2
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

quit_running() {
    if pgrep -x t3quota >/dev/null 2>&1; then
        pkill -TERM -x t3quota || true
        for _ in 1 2 3 4 5 6 7 8 9 10; do
            pgrep -x t3quota >/dev/null 2>&1 || break
            sleep 0.2
        done
    fi
}

case "$mode" in
    install)
        bundle="$target_dir/t3quota.app"
        quit_running
        build_flags=()
        if [[ "$sparkle" == true ]]; then build_flags+=(--sparkle); fi
        bash build.sh ${build_flags[@]+"${build_flags[@]}"} "$bundle"
        if [[ "$open_after" == true ]]; then
            open "$bundle"
            printf 'Opened %s\n' "$bundle"
        fi
        ;;
    uninstall)
        bundle="$target_dir/t3quota.app"
        quit_running
        if [[ ! -e "$bundle" ]]; then
            printf 'No installation found at %s\n' "$bundle"
            exit 0
        fi
        existing_id="$(/usr/libexec/PlistBuddy -c 'Print CFBundleIdentifier' "$bundle/Contents/Info.plist" 2>/dev/null || true)"
        if [[ "$existing_id" != "$bundle_id" ]]; then
            printf 'Refusing to remove a different app: %s\n' "$bundle" >&2
            exit 1
        fi
        rm -rf "$bundle"
        printf 'Removed %s\n' "$bundle"
        printf 'To also clear saved preferences, run: defaults delete %s\n' "$bundle_id"
        ;;
    dmg)
        version="$(sed -n 's/.*CFBundleShortVersionString.*<string>\([^<]*\)<\/string>.*/\1/p' build.sh | head -n 1)"
        version="${version:-1.0.0}"
        if [[ -z "$dmg_output" ]]; then
            dmg_output="$repo_root/.build/t3quota-${version}-universal.dmg"
        elif [[ "$dmg_output" != /* ]]; then
            dmg_output="$caller_pwd/$dmg_output"
        fi
        mkdir -p "$(dirname "$dmg_output")"
        dmg_dir="$(cd "$(dirname "$dmg_output")" && pwd -P)"
        dmg_path="$dmg_dir/$(basename "$dmg_output")"

        stage_dir="$(mktemp -d "${TMPDIR:-/tmp}/t3quota-dmg.XXXXXX")"
        trap 'rm -rf "$stage_dir"' EXIT

        if [[ -n "$dmg_source" ]]; then
            if [[ "$dmg_source" != /* ]]; then dmg_source="$caller_pwd/$dmg_source"; fi
            if [[ ! -d "$dmg_source" ]]; then
                printf 'App bundle not found: %s\n' "$dmg_source" >&2
                exit 1
            fi
            ditto "$dmg_source" "$stage_dir/t3quota.app"
        else
            build_flags=(--universal)
            if [[ "$sparkle" == true ]]; then build_flags+=(--sparkle); fi
            bash build.sh "${build_flags[@]}" "$stage_dir/t3quota.app"
        fi
        ln -s /Applications "$stage_dir/Applications"
        rm -f "$dmg_path"
        hdiutil create \
            -volname "t3quota" \
            -srcfolder "$stage_dir" \
            -ov \
            -format UDZO \
            "$dmg_path" >/dev/null
        printf 'Created %s\n' "$dmg_path"
        ;;
esac
