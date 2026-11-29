# Release packaging

When you push a version tag (for example `v1.0.0`), `.github/workflows/release.yml` automatically:

1. Builds and tests macOS (`macos-15`) and Windows (`windows-latest`, x64 and arm64).
2. Publishes the GitHub Release with `.dmg`, `.zip`, and `SHA256SUMS.txt`.
3. Runs `scripts/update-package-manifests.py` to update `Casks/t3quota.rb` (Homebrew), `bucket/t3quota.json` (Scoop), and generates ready-to-submit Winget manifests in the `winget-manifests` workflow artifact.
4. Commits the updated `Casks/t3quota.rb` and `bucket/t3quota.json` to `main`.

## Optional repository secrets

These are optional; releases succeed without them.

- **`HOMEBREW_TAP_TOKEN`** (PAT with write access to `YasirKhan36/homebrew-tap`): pushes `Casks/t3quota.rb` to `YasirKhan36/homebrew-tap` so users can install with `brew install --cask yasirkhan36/tap/t3quota`. Without this secret, Homebrew users can still tap this repository directly.
- **`WINGET_TOKEN`** (PAT with `public_repo` scope for `microsoft/winget-pkgs`): opens a Winget update PR on each release via `winget-releaser`. For the very first Winget submission of `YasirKhan36.t3quota`, download the `winget-manifests` artifact from the release workflow run and submit it once to `microsoft/winget-pkgs` (e.g. `wingetcreate submit`).
