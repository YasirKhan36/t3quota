# t3quota

I got tired of switching back to [T3 Code](https://github.com/pingdotgg/t3code) just to see how much quota I had left or when a window resets. t3quota is the small macOS menu-bar tool I built for that. One click from whatever you're in, and it's done.

<img src="docs/t3quota.png" alt="t3quota popover showing sample five-hour and weekly limits for Codex, Claude, and Gemini" width="342">

It reads **Codex**, **Claude**, **Gemini**, **Cursor**, **Grok**, **OpenCode**, and **Muse Code** straight from the local state T3 already keeps in `~/.t3`. No extra sign-in, no API keys, no background service.

## Quick start

You need macOS 14 or later, T3 Code with your providers signed in, and Swift 6 from Xcode 16 or Command Line Tools (`xcode-select --install`).

```sh
git clone https://github.com/YasirKhan36/t3quota.git
cd t3quota
bash install.sh
```

`install.sh` stops any running copy, builds and ad-hoc signs `t3quota.app` locally, installs it to `~/Applications`, and opens it.

- Install to `/Applications` instead: `bash install.sh --applications`
- Build a universal Apple Silicon + Intel `.dmg`: `bash install.sh --dmg` (ad-hoc signed, so macOS may ask for approval under System Settings > Privacy & Security on another Mac)
- Remove it: `bash install.sh --uninstall` (add `--applications` for `/Applications`)

Click the gauge in the menu bar to check your limits. The needle moves with your lowest visible quota. Open **... > Settings** for launch at login, appearance (System, Light, Dark, and monochrome accents), provider toggles, pinned accounts, or a custom T3 folder.

## How it works

- **Codex, Claude, Cursor, Grok, OpenCode, and Muse Code** come from `~/.t3/caches/*.json`, reread when you open the popover, every 30 seconds while it stays open, and on refresh. Extra providers show up once enabled in T3.
- **Gemini** runs T3's managed Antigravity runtime (`/usage`) on launch and manual refresh. It expects one personal Google sign-in in T3; multiple signed-in Google instances show as unavailable.
- Only point the custom folder setting at a T3 directory you trust, because the Gemini check runs the Antigravity binary installed there.

## Checks

Check what t3quota reads from your setup (exits nonzero if a visible provider is unavailable; set `T3CODE_HOME` to override `~/.t3`):

```sh
"$HOME/Applications/t3quota.app/Contents/MacOS/t3quota" --check
```

Build and run the seven-provider smoke tests without real accounts:

```sh
bash build.sh "$PWD/.build/t3quota.app"
python3 tests/smoke.py ".build/t3quota.app/Contents/MacOS/t3quota"
```

## License

[MIT](LICENSE)
