#!/usr/bin/env python3
"""Update Homebrew Cask, Scoop manifest, and Winget manifests from release checksums."""

import argparse
import json
import re
from pathlib import Path

REPO = "YasirKhan36/t3quota"
SHA256_RE = re.compile(r"^\s*([0-9a-fA-F]{64})\s+\*?(.+?)\s*$")
VERSION_RE = re.compile(r"^[0-9]+\.[0-9]+\.[0-9]+(?:[-+][0-9A-Za-z.-]+)?$")


def parse_checksums(path: Path) -> dict[str, str]:
    checksums: dict[str, str] = {}
    for line in path.read_text(encoding="utf-8").splitlines():
        match = SHA256_RE.match(line)
        if match:
            checksums[match.group(2)] = match.group(1).lower()
    return checksums


def render_homebrew_cask(version: str, macos_zip_sha: str, auto_updates: bool = False) -> str:
    auto_updates_line = "  auto_updates true\n" if auto_updates else ""
    return (
        'cask "t3quota" do\n'
        f'  version "{version}"\n'
        f'  sha256 "{macos_zip_sha}"\n'
        "\n"
        f'  url "https://github.com/{REPO}/releases/download/v#{{version}}/t3quota-v#{{version}}-macos-universal.zip"\n'
        '  name "t3quota"\n'
        '  desc "Menu-bar quota monitor for T3 Code"\n'
        f'  homepage "https://github.com/{REPO}"\n'
        "\n"
        f"{auto_updates_line}"
        '  depends_on macos: ">= :sonoma"\n'
        "\n"
        '  app "t3quota.app"\n'
        "\n"
        '  uninstall quit: "local.t3quota"\n'
        "\n"
        "  zap trash: [\n"
        '    "~/Library/Preferences/local.t3quota.plist",\n'
        "  ]\n"
        "end\n"
    )


def render_scoop_manifest(version: str, win_x64_sha: str, win_arm64_sha: str) -> str:
    tag = f"v{version}"
    base_url = f"https://github.com/{REPO}/releases/download/{tag}"
    manifest = {
        "version": version,
        "description": "System-tray quota monitor for T3 Code",
        "homepage": f"https://github.com/{REPO}",
        "license": "MIT",
        "architecture": {
            "64bit": {
                "url": f"{base_url}/t3quota-{tag}-windows-x64.zip",
                "hash": win_x64_sha,
            },
            "arm64": {
                "url": f"{base_url}/t3quota-{tag}-windows-arm64.zip",
                "hash": win_arm64_sha,
            },
        },
        "bin": "t3quota.exe",
        "shortcuts": [["t3quota.exe", "t3quota"]],
        "checkver": "github",
        "autoupdate": {
            "architecture": {
                "64bit": {
                    "url": f"https://github.com/{REPO}/releases/download/v$version/t3quota-v$version-windows-x64.zip",
                },
                "arm64": {
                    "url": f"https://github.com/{REPO}/releases/download/v$version/t3quota-v$version-windows-arm64.zip",
                },
            },
            "hash": {
                "url": "$baseurl/SHA256SUMS.txt",
            },
        },
    }
    return json.dumps(manifest, indent=2) + "\n"


def write_winget_manifests(
    out_dir: Path, version: str, win_x64_sha: str, win_arm64_sha: str
) -> None:
    tag = f"v{version}"
    base_url = f"https://github.com/{REPO}/releases/download/{tag}"
    out_dir.mkdir(parents=True, exist_ok=True)

    (out_dir / "YasirKhan36.t3quota.yaml").write_text(
        "# yaml-language-server: $schema=https://aka.ms/winget-manifest.version.1.6.0.schema.json\n"
        "\n"
        "PackageIdentifier: YasirKhan36.t3quota\n"
        f"PackageVersion: {version}\n"
        "DefaultLocale: en-US\n"
        "ManifestType: version\n"
        "ManifestVersion: 1.6.0\n",
        encoding="utf-8",
    )

    (out_dir / "YasirKhan36.t3quota.installer.yaml").write_text(
        "# yaml-language-server: $schema=https://aka.ms/winget-manifest.installer.1.6.0.schema.json\n"
        "\n"
        "PackageIdentifier: YasirKhan36.t3quota\n"
        f"PackageVersion: {version}\n"
        "InstallerType: zip\n"
        "NestedInstallerType: portable\n"
        "NestedInstallerFiles:\n"
        "  - RelativeFilePath: t3quota.exe\n"
        "    PortableCommandAlias: t3quota\n"
        "Installers:\n"
        "  - Architecture: x64\n"
        f"    InstallerUrl: {base_url}/t3quota-{tag}-windows-x64.zip\n"
        f"    InstallerSha256: {win_x64_sha.upper()}\n"
        "  - Architecture: arm64\n"
        f"    InstallerUrl: {base_url}/t3quota-{tag}-windows-arm64.zip\n"
        f"    InstallerSha256: {win_arm64_sha.upper()}\n"
        "ManifestType: installer\n"
        "ManifestVersion: 1.6.0\n",
        encoding="utf-8",
    )

    (out_dir / "YasirKhan36.t3quota.locale.en-US.yaml").write_text(
        "# yaml-language-server: $schema=https://aka.ms/winget-manifest.defaultLocale.1.6.0.schema.json\n"
        "\n"
        "PackageIdentifier: YasirKhan36.t3quota\n"
        f"PackageVersion: {version}\n"
        "PackageLocale: en-US\n"
        "Publisher: YasirKhan36\n"
        "PublisherUrl: https://github.com/YasirKhan36\n"
        f"PublisherSupportUrl: https://github.com/{REPO}/issues\n"
        "PackageName: t3quota\n"
        f"PackageUrl: https://github.com/{REPO}\n"
        "License: MIT\n"
        f"LicenseUrl: https://github.com/{REPO}/blob/main/LICENSE\n"
        "ShortDescription: System-tray quota monitor for T3 Code\n"
        "Tags:\n"
        "  - t3code\n"
        "  - quota\n"
        "  - tray\n"
        "  - ai\n"
        "ManifestType: defaultLocale\n"
        "ManifestVersion: 1.6.0\n",
        encoding="utf-8",
    )


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--version", required=True, help="Release version (with or without leading v)")
    parser.add_argument("--checksums", required=True, type=Path, help="Path to SHA256SUMS.txt")
    parser.add_argument("--cask-out", type=Path, default=Path("Casks/t3quota.rb"))
    parser.add_argument("--scoop-out", type=Path, default=Path("bucket/t3quota.json"))
    parser.add_argument("--winget-dir", type=Path, default=None)
    parser.add_argument(
        "--auto-updates",
        action="store_true",
        help="Emit `auto_updates true` in the Homebrew Cask (use only when the release ships Sparkle appcast.xml).",
    )
    args = parser.parse_args()

    version = args.version.removeprefix("v")
    if not VERSION_RE.match(version):
        raise SystemExit(f"Invalid release version: {args.version}")

    tag = f"v{version}"
    checksums = parse_checksums(args.checksums)
    macos_asset = f"t3quota-{tag}-macos-universal.zip"
    win_x64_asset = f"t3quota-{tag}-windows-x64.zip"
    win_arm64_asset = f"t3quota-{tag}-windows-arm64.zip"

    missing = [name for name in (macos_asset, win_x64_asset, win_arm64_asset) if name not in checksums]
    if missing:
        raise SystemExit(f"Missing expected checksums in {args.checksums}: {', '.join(missing)}")

    args.cask_out.parent.mkdir(parents=True, exist_ok=True)
    args.cask_out.write_text(
        render_homebrew_cask(version, checksums[macos_asset], auto_updates=args.auto_updates),
        encoding="utf-8",
    )

    args.scoop_out.parent.mkdir(parents=True, exist_ok=True)
    args.scoop_out.write_text(
        render_scoop_manifest(version, checksums[win_x64_asset], checksums[win_arm64_asset]),
        encoding="utf-8",
    )

    if args.winget_dir is not None:
        write_winget_manifests(
            args.winget_dir,
            version,
            checksums[win_x64_asset],
            checksums[win_arm64_asset],
        )


if __name__ == "__main__":
    main()
