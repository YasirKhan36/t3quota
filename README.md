# t3quota

I got tired of switching back to [T3 Code](https://github.com/pingdotgg/t3code) just to see how much quota I had left or when a window resets. t3quota is the small menu-bar and system-tray tool I built for macOS and Windows. One click from whatever you're in, and it's done.

<p>
  <img src="docs/t3quota.png" alt="t3quota macOS popover showing sample five-hour and weekly limits for Codex, Claude, and Gemini" width="320">
  &nbsp;
  <img src="docs/t3quota-windows.png" alt="t3quota Windows flyout showing sample five-hour and weekly limits for Codex, Claude, and Gemini" width="310">
</p>

It reads **Codex**, **Claude**, **Gemini**, **Cursor**, **Grok**, **OpenCode**, and **Muse Code** straight from the local state T3 already keeps in `~/.t3` (`%USERPROFILE%\.t3` on Windows). No extra sign-in, no API keys, no background service.

## Install

Requires [T3 Code](https://github.com/pingdotgg/t3code) with your providers signed in, on macOS 14+ or Windows 10/11.

### macOS

```sh
curl -fsSL https://raw.githubusercontent.com/YasirKhan36/t3quota/main/scripts/install-macos.sh | bash
```

Or with Homebrew:

```sh
brew tap yasirkhan36/t3quota https://github.com/YasirKhan36/t3quota
brew install --cask t3quota
```

Prebuilt macOS builds are ad-hoc signed, so macOS may ask for approval under System Settings > Privacy & Security.

### Windows

```powershell
irm https://raw.githubusercontent.com/YasirKhan36/t3quota/main/scripts/install-windows.ps1 | iex
```

Or with Scoop:

```powershell
scoop bucket add t3quota https://github.com/YasirKhan36/t3quota
scoop install t3quota/t3quota
```

## Uninstall

```sh
# macOS
curl -fsSL https://raw.githubusercontent.com/YasirKhan36/t3quota/main/scripts/install-macos.sh | bash -s -- --uninstall
brew uninstall --cask t3quota   # if installed with Homebrew
```

```powershell
# Windows
& ([scriptblock]::Create((irm https://raw.githubusercontent.com/YasirKhan36/t3quota/main/scripts/install-windows.ps1))) -Uninstall
scoop uninstall t3quota   # if installed with Scoop
```

## Usage

Click the gauge in the menu bar or system tray to check your limits. The needle moves with your lowest visible quota. Open **... > Settings** for launch at login, appearance (System, Light, Dark, and monochrome accents), provider toggles, pinned accounts, or a custom T3 folder.

## Docs

- [How it works and checks](docs/how-it-works.md): provider data sources, Gemini notes, and `--check` diagnostics
- [Building, testing, and releases](docs/development.md): building from source, install options, tests, and release packaging

## Contributing

Issues and pull requests are welcome. See [CONTRIBUTING.md](CONTRIBUTING.md).

## License

[MIT](LICENSE)
