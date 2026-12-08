# Building, testing, and releases

## Build from source

### macOS

Requires Swift 6 from Xcode 16 or Command Line Tools (`xcode-select --install`).

```sh
git clone https://github.com/YasirKhan36/t3quota.git
cd t3quota
bash macos/install.sh
```

`macos/install.sh` stops any running copy, builds and ad-hoc signs `t3quota.app`, installs it to `~/Applications`, and opens it.

- Install to `/Applications` instead: add `--applications` (for the prebuilt installer: `curl -fsSL https://raw.githubusercontent.com/YasirKhan36/t3quota/main/scripts/install-macos.sh | bash -s -- --applications`)
- Build a universal Apple Silicon + Intel `.dmg`: `bash macos/install.sh --dmg`
- Remove it: `bash macos/install.sh --uninstall` (add `--applications` for `/Applications`)

### Windows

Requires the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0).

```powershell
git clone https://github.com/YasirKhan36/t3quota.git
cd t3quota
powershell -ExecutionPolicy Bypass -File windows\install.ps1
```

`windows\install.ps1` stops any running copy, publishes a self-contained `t3quota.exe`, installs it to `%LOCALAPPDATA%\Programs\t3quota`, adds a Start Menu shortcut, and launches it.

- Build a portable `.zip` instead: `powershell -ExecutionPolicy Bypass -File windows\install.ps1 -Zip`
- Target ARM64 explicitly: add `-Runtime win-arm64`
- Remove it: `powershell -ExecutionPolicy Bypass -File windows\install.ps1 -Uninstall`

## Tests

Run the local builds and smoke tests without real accounts:

```sh
# macOS
bash macos/test.sh
bash macos/build.sh "$PWD/.build/t3quota.app"
python3 tests/smoke.py ".build/t3quota.app/Contents/MacOS/t3quota"
python3 tests/test_packaging.py
```

```powershell
# Windows
dotnet test windows\t3quota.sln --configuration Release
powershell -ExecutionPolicy Bypass -File windows\build.ps1 -Runtime win-x64 -OutputDir "$PWD\.build\windows\win-x64"
python windows\tests\smoke.py ".build\windows\win-x64\t3quota.exe"
```

## Releases

Bump the version in `macos/build.sh` (`CFBundleShortVersionString` and increment `CFBundleVersion` for Sparkle) and `windows/src/T3Quota.App/T3Quota.App.csproj` (`Version`), merge to `main`, then push a matching tag (for example `v1.1.1`). `.github/workflows/release.yml` then:

1. Checks the tag matches both versions, runs the macOS unit/smoke tests and Windows unit/smoke tests, and packages macOS universal, Windows x64, and Windows arm64.
2. When the `SPARKLE_PUBLIC_KEY` and `SPARKLE_PRIVATE_KEY` repository secrets are configured, embeds Sparkle 2 (`macos/build.sh --sparkle --universal`), signs the macOS ZIP and generates a signed `appcast.xml` via `macos/package/appcast.py`. Generate a keypair once (after running `bash macos/package/fetch-sparkle.sh`) with `bin/generate_keys --account t3quota` and export the 32-byte private key seed with `bin/generate_keys --account t3quota -x <seed-file>`, then store both values in GitHub Actions secrets.
3. Writes `SHA256SUMS.txt` and runs `scripts/update-package-manifests.py` to update `Casks/t3quota.rb` (Homebrew) and `bucket/t3quota.json` (Scoop) and generate Winget manifests (the `winget-manifests` workflow artifact).
4. Publishes the GitHub Release with the `.dmg`, `.zip` files, `SHA256SUMS.txt`, and `appcast.xml` (when signed). Rerunning the workflow replaces the assets on an existing release.
5. Opens a `release/manifests-<tag>` pull request with the updated Cask and Scoop manifests. Merge it to ship the release to Homebrew and Scoop users.

Tags with a `-` suffix (for example `v1.1.0-rc.1`) publish a prerelease and leave the package manifests and Winget alone.

Winget: submit the first `YasirKhan36.t3quota` version by hand from the `winget-manifests` artifact (for example with `wingetcreate submit`). Once that PR is merged into `microsoft/winget-pkgs`, add a `WINGET_TOKEN` repository secret (a PAT with `public_repo` scope) so later releases open the Winget update PR automatically.
