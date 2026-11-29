# t3quota

I got tired of switching back to [T3 Code](https://github.com/pingdotgg/t3code) just to see how much quota I had left or when a window resets. t3quota is the small menu-bar and system-tray tool I built for macOS and Windows. One click from whatever you're in, and it's done.

<p>
  <img src="docs/t3quota.png" alt="t3quota macOS popover showing sample five-hour and weekly limits for Codex, Claude, and Gemini" width="320">
  &nbsp;
  <img src="docs/t3quota-windows.png" alt="t3quota Windows flyout showing sample five-hour and weekly limits for Codex, Claude, and Gemini" width="310">
</p>

It reads **Codex**, **Claude**, **Gemini**, **Cursor**, **Grok**, **OpenCode**, and **Muse Code** straight from the local state T3 already keeps in `~/.t3` (`%USERPROFILE%\.t3` on Windows). No extra sign-in, no API keys, no background service.

## Quick start

### macOS

You need macOS 14 or later and T3 Code with your providers signed in.

Install the latest prebuilt release (no Xcode required; ad-hoc signed, so macOS may ask for approval under System Settings > Privacy & Security):

```sh
# Direct installer (verifies SHA-256 and installs to ~/Applications)
curl -fsSL https://raw.githubusercontent.com/YasirKhan36/t3quota/main/scripts/install-macos.sh | bash

# Or via Homebrew
brew tap yasirkhan36/t3quota https://github.com/YasirKhan36/t3quota
brew install --cask t3quota
```

Or build from source (requires Swift 6 from Xcode 16 or `xcode-select --install`):

```sh
git clone https://github.com/YasirKhan36/t3quota.git
cd t3quota
bash macos/install.sh
```

- Install to `/Applications` instead: add `--applications` to either script
- Build a universal Apple Silicon + Intel `.dmg`: `bash macos/install.sh --dmg`
- Remove it: `bash macos/install.sh --uninstall` (add `--applications` for `/Applications`)

### Windows

You need Windows 10 or 11 and T3 Code with your providers signed in.

Install the latest prebuilt release (no .NET SDK required):

```powershell
# Direct installer (verifies SHA-256, installs to %LOCALAPPDATA%\Programs\t3quota, adds Start Menu shortcut)
irm https://raw.githubusercontent.com/YasirKhan36/t3quota/main/scripts/install-windows.ps1 | iex

# Or via Scoop
scoop bucket add t3quota https://github.com/YasirKhan36/t3quota
scoop install t3quota/t3quota
```

Or build from source (requires the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0)):

```powershell
git clone https://github.com/YasirKhan36/t3quota.git
cd t3quota
powershell -ExecutionPolicy Bypass -File windows\install.ps1
```

- Build a portable `.zip` instead: `powershell -ExecutionPolicy Bypass -File windows\install.ps1 -Zip`
- Target ARM64 explicitly: add `-Runtime win-arm64`
- Remove it: `powershell -ExecutionPolicy Bypass -File windows\install.ps1 -Uninstall`

Click the gauge in the menu bar or system tray to check your limits. The needle moves with your lowest visible quota. Open **... > Settings** for launch at login, appearance (System, Light, Dark, and monochrome accents), provider toggles, pinned accounts, or a custom T3 folder.

## How it works

- **Codex, Claude, Cursor, Grok, OpenCode, and Muse Code** come from `~/.t3/caches/*.json` (`%USERPROFILE%\.t3\caches\*.json` on Windows), reread when you open the popover or flyout, every 30 seconds while it stays open, and on refresh. Extra providers show up once enabled in T3.
- **Gemini** runs T3's managed Antigravity runtime (`/usage`) on launch and manual refresh. It expects one personal Google sign-in in T3; multiple signed-in Google instances show as unavailable.
- Only point the custom folder setting at a T3 directory you trust, because the Gemini check runs the Antigravity binary installed there.

## Checks

Check what t3quota reads from your setup (exits nonzero if a visible provider is unavailable; set `T3CODE_HOME` to override the default T3 folder):

```sh
# macOS
"$HOME/Applications/t3quota.app/Contents/MacOS/t3quota" --check
```

```powershell
# Windows (piping to Out-Host makes PowerShell wait and set $LASTEXITCODE)
& "$env:LOCALAPPDATA\Programs\t3quota\t3quota.exe" --check | Out-Host
```

Build and run the tests without real accounts:

```sh
# macOS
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

See [packaging/README.md](packaging/README.md) for release automation notes (Homebrew, Scoop, and Winget).

## License

[MIT](LICENSE)
