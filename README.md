# t3quota

Check your [T3 Code](https://github.com/pingdotgg/t3code) quotas without leaving what you're working on. t3quota sits in the macOS menu bar or the Windows system tray and shows how much of each provider's limit you have left and when it resets.

| macOS | Windows |
| :---: | :---: |
| <img src="docs/t3quota.png" alt="t3quota macOS popover in Cards view showing sample five-hour and weekly limits for Codex, Claude, and Gemini" width="320"> | <img src="docs/t3quota-windows.png" alt="t3quota Windows flyout in Cards view showing sample five-hour and weekly limits for Codex, Claude, and Gemini" width="310"> |

It covers **Codex**, **Claude**, **Gemini**, **Cursor**, **Grok**, **OpenCode**, and **Muse Code**, using the sign-ins you already have. It asks Claude, Codex, and Gemini directly for live numbers, and fills in the rest from what T3 keeps in `~/.t3` (`%USERPROFILE%\.t3` on Windows). There's nothing new to sign into, no API keys, and no background service. [How it works](docs/how-it-works.md) has the details.

## Install

You'll need macOS 14+ or Windows 10/11, and either T3 Code or the provider tools themselves (Claude Code, the Codex CLI, or the Antigravity CLI) signed in.

### macOS

```sh
curl -fsSL https://raw.githubusercontent.com/YasirKhan36/t3quota/main/scripts/install-macos.sh | bash
```

Prefer Homebrew?

```sh
brew tap yasirkhan36/t3quota https://github.com/YasirKhan36/t3quota
brew install --cask t3quota
```

The prebuilt app is ad-hoc signed, so the first time you open it macOS may ask you to allow it under System Settings > Privacy & Security.

### Windows

```powershell
irm https://raw.githubusercontent.com/YasirKhan36/t3quota/main/scripts/install-windows.ps1 | iex
```

Prefer Scoop?

```powershell
scoop bucket add t3quota https://github.com/YasirKhan36/t3quota
scoop install t3quota/t3quota
```

## Uninstall

Same scripts, with the uninstall flag:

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

## Using it

Click the gauge to see your limits. The needle follows whichever visible quota is lowest. The switcher in the header picks one of three views, and t3quota remembers your choice:

- **Cards** (shown above) has a progress bar, exact percent, and reset time for each limit.
- **Dashboard** has a ring for each limit with a reset countdown under it. Hover a ring for the exact reset time.
- **Compact** has one line per provider. Hover a line for every limit's reset time and where the numbers came from.

| | macOS | Windows |
| :--- | :---: | :---: |
| **Dashboard** | <img src="docs/t3quota-dashboard.png" alt="t3quota macOS popover in Dashboard view with a ring and reset countdown for each limit" width="320"> | <img src="docs/t3quota-windows-dashboard.png" alt="t3quota Windows flyout in Dashboard view with a ring and reset countdown for each limit" width="310"> |
| **Compact** | <img src="docs/t3quota-compact.png" alt="t3quota macOS popover in Compact view with one line per provider" width="320"> | <img src="docs/t3quota-windows-compact.png" alt="t3quota Windows flyout in Compact view with one line per provider" width="310"> |

Open **… > Check for Updates…** to check for a new release, or find update options under **Settings > Updates**. Settings also has launch at login, appearance (System, Light, Dark, and monochrome accents), which providers to show, pinned accounts, and a custom T3 folder.

## More

- [How it works](docs/how-it-works.md): where each provider's numbers come from, the Gemini caveats, and `--check` for when something looks off
- [Development](docs/development.md): building from source, running the tests, and how releases ship

## Contributing

Issues and pull requests are welcome. The tool is meant to stay small, and so is [CONTRIBUTING.md](CONTRIBUTING.md).

## License

[MIT](LICENSE)
