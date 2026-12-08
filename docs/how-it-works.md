# How it works

## Where the numbers come from

t3quota asks each provider directly where it can, and uses what T3 Code has stored when it can't. This works the same on macOS and Windows:

- **Claude** reads Claude Code's own sign-in (from the login Keychain on macOS, or `%USERPROFILE%\.claude\.credentials.json` on Windows, the same places Claude Code reads it) and asks Anthropic for usage. t3quota only reads the token and never renews it, because renewing it would sign Claude Code out. If the token has expired, the card shows T3's numbers and asks you to open Claude Code, which renews the token whenever you use it.
- **Codex** asks the Codex CLI (`codex app-server`) for your rate limits, so Codex handles its own sign-in. t3quota uses a `codex` on your `PATH` or in the usual install folders, and otherwise the copy T3 installs. It reads the account in `~/.codex` (`%USERPROFILE%\.codex` on Windows, or `CODEX_HOME`).
- **Gemini** asks the Antigravity CLI (`agy --print /usage`). Antigravity keeps its Google sign-in in the system credential store (the login Keychain on macOS), so any copy of `agy` can report quota. If T3 has one Google account signed in, t3quota uses T3's Antigravity runtime and that account's T3 profile. If T3 has more than one, Gemini shows as unavailable. Without T3, t3quota uses an `agy` on your `PATH` or in the usual install folders, or T3's copy if only that exists. Only point the custom folder setting at a T3 folder you trust, because the Gemini check runs whatever Antigravity binary is installed there.
- **Cursor, Grok, OpenCode, and Muse Code** come from the files T3 writes to `~/.t3/caches/`. T3 refreshes those about every 10 minutes while it's running.

Each card shows whichever numbers are newer: the provider's own or T3's. If a direct check fails, the card shows T3's numbers and says why. Turn off **Check providers directly** in Settings to use only T3's numbers. A pinned account always uses T3's numbers, because the direct checks only see your default sign-in.

Direct checks run at launch, when you open the popover (if the last check is more than a minute old), after your computer wakes, when you click refresh, and in the background every 5 minutes (10 for Gemini). Clicking refresh while a check is running queues one more check for when it finishes. t3quota rereads T3's files as soon as T3 changes them, and also every 30 seconds while the popover is open and every 2 minutes while it's closed.

Claude works without T3 Code installed. Codex and Gemini do too, if the `codex` and `agy` command-line tools are installed and signed in.

## Views

A three-way switch next to refresh switches between layouts. t3quota remembers the view you last picked.

- **Cards** shows a detailed card per provider with its check age, plus a progress bar, exact percent, and reset time for each window.
- **Dashboard** shows one horizontal row per provider with uniform ring tiles on the right — each showing its remaining percent, label, and reset countdown — and quiet per-provider freshness on the left (omitted while fresh). Hover a tile for its exact reset clock time, or a provider name for its check source and age.
- **Compact** shows one line per provider with no bars, numbers aligned on the right. Hover a line to see every limit, its reset time, and where the numbers came from.

Up to three providers show in full without scrolling in Cards view; in Dashboard view, macOS scrolls past five providers and Windows scrolls once the list exceeds the flyout height.

## How old the numbers are

Each card shows when its numbers were checked. After 15 minutes the card fades its bars and says so. For numbers from T3, that usually means T3 Code isn't running or hasn't checked in a while. Once a limit's reset time passes, the card shows it as full until new numbers arrive. If a check fails, the card keeps the last good numbers and shows the error next to them.

With several accounts for one provider and the account setting on Automatic, t3quota shows T3's default instance when it has data, and otherwise the first account by name. Choose an account in Settings to pin one.

## Updates

Use **… → Check for Updates…** or **Settings → Updates** to check for a newer release, or keep **Check for updates automatically** on to check in the background (installation always asks first):

- **macOS:** Release builds with Sparkle signing configured embed Sparkle 2 and verify an EdDSA-signed `appcast.xml` and archive before replacing the app and relaunching. Builds without Sparkle configuration link directly to GitHub Releases.
- **Windows:** Standalone installs check GitHub Releases, check the downloaded `.zip` against the release's `SHA256SUMS.txt` for download integrity, swap `t3quota.exe` after exit with rollback on failure, and relaunch. Scoop and Winget installs detect their package manager and give the matching `scoop update t3quota` or `winget upgrade YasirKhan36.t3quota` command instead.

## When something looks off

`--check` prints what t3quota can read from your setup, marks numbers that came straight from the provider with `(direct)`, and exits nonzero if a provider you've left visible is unavailable. Set `T3CODE_HOME` to point it at a different T3 folder.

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
