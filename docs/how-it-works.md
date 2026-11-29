# How it works

- **Codex, Claude, Cursor, Grok, OpenCode, and Muse Code** come from the JSON caches T3 writes to `~/.t3/caches/` (`%USERPROFILE%\.t3\caches\` on Windows). t3quota rereads them when you open the popover or flyout, every 30 seconds while it stays open, and when you hit refresh. A provider you enable in T3 later shows up on its own.
- **Gemini** works differently. t3quota runs T3's managed Antigravity runtime (`/usage`) at launch and when you refresh. It expects one personal Google sign-in in T3. If you're signed into more than one Google instance, Gemini shows as unavailable.
- Because of that, only point the custom folder setting at a T3 folder you trust. The Gemini check runs whatever Antigravity binary is installed there.

## When something looks off

`--check` prints what t3quota can read from your setup and exits nonzero if a provider you've left visible is unavailable. Set `T3CODE_HOME` to point it at a different T3 folder.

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
