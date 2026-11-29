# How it works

- **Codex, Claude, Cursor, Grok, OpenCode, and Muse Code** are read from `~/.t3/caches/*.json` (`%USERPROFILE%\.t3\caches\*.json` on Windows) when you open the popover or flyout, every 30 seconds while it stays open, and on manual refresh. Extra providers show up once enabled in T3.
- **Gemini** runs T3's managed Antigravity runtime (`/usage`) on launch and manual refresh. It expects one personal Google sign-in in T3; multiple signed-in Google instances show as unavailable.
- Only point the custom folder setting at a T3 directory you trust, because the Gemini check runs the Antigravity binary installed there.

## Diagnostics

Run `--check` to see what t3quota reads from your setup. It exits nonzero if a visible provider is unavailable. Set `T3CODE_HOME` to override the default T3 folder.

```sh
# macOS (Homebrew installs to /Applications instead)
"$HOME/Applications/t3quota.app/Contents/MacOS/t3quota" --check
```

```powershell
# Windows (piping to Out-Host makes PowerShell wait and set $LASTEXITCODE)
& "$env:LOCALAPPDATA\Programs\t3quota\t3quota.exe" --check | Out-Host
# Scoop or Winget
t3quota --check | Out-Host
```
