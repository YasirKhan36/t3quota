"""Verify Homebrew, Scoop, Winget manifest generation and release installer scripts."""

import json
import os
import plistlib
import re
import subprocess
import sys
from pathlib import Path
from tempfile import TemporaryDirectory

REPO_ROOT = Path(__file__).resolve().parent.parent


def main() -> None:
    # 1. Existing manifests are syntactically valid.
    scoop_data = json.loads((REPO_ROOT / "bucket" / "t3quota.json").read_text(encoding="utf-8"))
    assert scoop_data["bin"] == "t3quota.exe"
    assert "64bit" in scoop_data["architecture"] and "arm64" in scoop_data["architecture"]

    cask_path = REPO_ROOT / "Casks" / "t3quota.rb"
    assert 'uninstall quit: "local.t3quota"' in cask_path.read_text(encoding="utf-8")
    if subprocess.run(["which", "ruby"], capture_output=True).returncode == 0:
        res = subprocess.run(["ruby", "-c", str(cask_path)], capture_output=True, text=True)
        assert res.returncode == 0, res.stderr

    # 2. macOS prebuilt installer syntax and --help work.
    install_macos = REPO_ROOT / "scripts" / "install-macos.sh"
    res = subprocess.run(["bash", "-n", str(install_macos)], capture_output=True, text=True)
    assert res.returncode == 0, res.stderr
    res = subprocess.run(["bash", str(install_macos), "--help"], capture_output=True, text=True)
    assert res.returncode == 0 and "--applications" in res.stdout, res.stdout + res.stderr
    assert "--uninstall" in res.stdout, res.stdout

    # Uninstall reports a missing app and refuses to remove a different one, all before quitting anything.
    with TemporaryDirectory(prefix="t3quota-uninstall-test-") as home:
        env = {**os.environ, "HOME": home}
        res = subprocess.run(["bash", str(install_macos), "--uninstall"], capture_output=True, text=True, env=env)
        assert res.returncode == 0 and "No installation found" in res.stdout, res.stdout + res.stderr
        other = Path(home) / "Applications" / "t3quota.app" / "Contents"
        other.mkdir(parents=True)
        (other / "Info.plist").write_bytes(plistlib.dumps({"CFBundleIdentifier": "com.example.other"}))
        res = subprocess.run(["bash", str(install_macos), "--uninstall"], capture_output=True, text=True, env=env)
        assert res.returncode != 0 and "Refusing to remove" in res.stderr, res.stdout + res.stderr
        assert other.exists()

    # Windows installer keeps the caller's session clean and supports uninstall.
    install_windows = (REPO_ROOT / "scripts" / "install-windows.ps1").read_text(encoding="utf-8")
    for needle in ("[switch]$Uninstall", "& {", "$ProgressPreference = \"SilentlyContinue\"", "-bor [Net.SecurityProtocolType]::Tls12", "OSArchitecture"):
        assert needle in install_windows, needle

    # The macOS and Windows app versions agree, so a release tag can match both.
    build_sh = (REPO_ROOT / "macos" / "build.sh").read_text(encoding="utf-8")
    csproj = (REPO_ROOT / "windows" / "src" / "T3Quota.App" / "T3Quota.App.csproj").read_text(encoding="utf-8")
    mac_version = re.search(r"CFBundleShortVersionString</key><string>([^<]+)<", build_sh).group(1)
    win_version = re.search(r"<Version>([^<]+)</Version>", csproj).group(1)
    assert mac_version == win_version, (mac_version, win_version)

    # 3. Manifest generator populates Homebrew, Scoop, and Winget files from SHA256SUMS.txt.
    mac_sha = "1" * 64
    x64_sha = "2" * 64
    arm64_sha = "a" * 64

    with TemporaryDirectory(prefix="t3quota-pkg-test-") as tmp:
        tmp_dir = Path(tmp)
        sums = tmp_dir / "SHA256SUMS.txt"
        sums.write_text(
            f"{mac_sha}  t3quota-v1.2.3-macos-universal.zip\n"
            f"{x64_sha}  t3quota-v1.2.3-windows-x64.zip\n"
            f"{arm64_sha}  t3quota-v1.2.3-windows-arm64.zip\n",
            encoding="utf-8",
        )
        cask_out = tmp_dir / "Casks" / "t3quota.rb"
        scoop_out = tmp_dir / "bucket" / "t3quota.json"
        winget_dir = tmp_dir / "winget"

        res = subprocess.run(
            [
                sys.executable,
                str(REPO_ROOT / "scripts" / "update-package-manifests.py"),
                "--version",
                "v1.2.3",
                "--checksums",
                str(sums),
                "--cask-out",
                str(cask_out),
                "--scoop-out",
                str(scoop_out),
                "--winget-dir",
                str(winget_dir),
            ],
            capture_output=True,
            text=True,
        )
        assert res.returncode == 0, res.stdout + res.stderr

        cask_text = cask_out.read_text(encoding="utf-8")
        assert 'version "1.2.3"' in cask_text
        assert f'sha256 "{mac_sha}"' in cask_text
        assert 'uninstall quit: "local.t3quota"' in cask_text
        if subprocess.run(["which", "ruby"], capture_output=True).returncode == 0:
            res = subprocess.run(["ruby", "-c", str(cask_out)], capture_output=True, text=True)
            assert res.returncode == 0, res.stderr

        scoop_gen = json.loads(scoop_out.read_text(encoding="utf-8"))
        assert scoop_gen["version"] == "1.2.3"
        assert scoop_gen["architecture"]["64bit"]["hash"] == x64_sha
        assert scoop_gen["architecture"]["arm64"]["hash"] == arm64_sha
        assert "t3quota-v1.2.3-windows-x64.zip" in scoop_gen["architecture"]["64bit"]["url"]
        assert "t3quota-v1.2.3-windows-arm64.zip" in scoop_gen["architecture"]["arm64"]["url"]

        installer_yaml = (winget_dir / "YasirKhan36.t3quota.installer.yaml").read_text(encoding="utf-8")
        version_yaml = (winget_dir / "YasirKhan36.t3quota.yaml").read_text(encoding="utf-8")
        locale_yaml = (winget_dir / "YasirKhan36.t3quota.locale.en-US.yaml").read_text(encoding="utf-8")
        assert "PackageVersion: 1.2.3" in version_yaml
        assert f"InstallerSha256: {x64_sha.upper()}" in installer_yaml
        assert f"InstallerSha256: {arm64_sha.upper()}" in installer_yaml
        assert "PortableCommandAlias: t3quota" in installer_yaml
        assert "ShortDescription: System-tray quota monitor for T3 Code" in locale_yaml

        try:
            import yaml

            for p in (
                winget_dir / "YasirKhan36.t3quota.yaml",
                winget_dir / "YasirKhan36.t3quota.installer.yaml",
                winget_dir / "YasirKhan36.t3quota.locale.en-US.yaml",
            ):
                parsed = yaml.safe_load(p.read_text(encoding="utf-8"))
                assert parsed["PackageIdentifier"] == "YasirKhan36.t3quota"
        except ImportError:
            pass

    print("PASS: packaging manifests, generator, and installer scripts verified")


if __name__ == "__main__":
    main()
