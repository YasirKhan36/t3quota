"""Exercise the installed CLI against synthetic T3 caches and a stub Antigravity."""

import hashlib
import json
import os
import shlex
import subprocess
import sys
from pathlib import Path
from tempfile import TemporaryDirectory


def write_json(path, value):
    path.write_text(json.dumps(value), encoding="utf-8")


def run_check(executable, root, **overrides):
    # The macOS argument domain keeps the test isolated from the user's saved settings.
    env = dict(os.environ)
    env.pop("T3CODE_HOME", None)
    preferences = {
        "T3Home": str(root), "HiddenProviders": "()",
        "CodexInstance": "", "ClaudeInstance": "",
        # These checks cover T3's data; direct provider checks would read the test machine's own sign-ins.
        "CheckProvidersDirectly": "NO",
        **overrides,
    }
    arguments = [item for key, value in preferences.items() for item in (f"-{key}", value)]
    return subprocess.run(
        [executable, *arguments, "--check"],
        capture_output=True,
        text=True,
        timeout=30,
        env=env,
    )


def main(executable, root):
    caches = root / "caches"
    caches.mkdir()
    checked_at = "2026-11-28T12:00:00Z"
    window = {"id": "primary", "kind": "session", "label": "Session", "usedPercent": 42}

    def cache(instance, driver, account_type, windows=None, enabled=True):
        record = {
            "instanceId": instance,
            "driver": driver,
            "enabled": enabled,
            "checkedAt": checked_at,
            "auth": {"status": "authenticated", "type": account_type},
        }
        if windows is not None:
            record["usageLimits"] = {"checkedAt": checked_at, "windows": windows}
        write_json(caches / f"{instance}.json", record)

    cache("codex-test", "codex", "chatgpt", [window])
    cache("codex-without-limits", "codex", "chatgpt", [])
    cache("claude-test", "claudeAgent", "Claude Pro", [window])
    # Current T3 versions omit usageLimits for Antigravity.
    cache("google-test", "antigravity", "oauth-personal")
    cache("disabled-google", "antigravity", "oauth-personal", enabled=False)
    cache("google-api-key", "antigravity", "api-key")
    (caches / "broken.json").write_text("{", encoding="utf-8")

    binary_arch = subprocess.check_output(["xcrun", "lipo", "-archs", executable], text=True).strip()
    arch = {"arm64": "arm64", "x86_64": "x64"}[binary_arch]
    runtime = root / "tools" / "antigravity-acp" / f"darwin-{arch}"
    release_id = "a" * 64
    release = runtime / "versions" / release_id
    release.mkdir(parents=True)
    write_json(runtime / "active.json", {"releaseId": release_id})
    write_json(release / ".install-complete.json", {
        "version": "1.5.20", "executable": {"name": "antigravity"},
    })
    digest = hashlib.sha256(b"google-test").hexdigest()
    profile = root / "userdata" / "providers" / "antigravity" / digest
    profile.mkdir(parents=True)
    (profile / "fixture").touch()

    def stub(num_turns, groups=None):
        payload = {
            "num_turns": num_turns,
            "command": {"data": {"groups": groups if groups is not None else [{
                "name": "Gemini Models",
                "buckets": [{"window": "5h", "remaining_fraction": 0.75}],
            }]}},
        }
        binary = release / "antigravity"
        binary.write_text(
            '#!/bin/sh\n[ -f "$GEMINI_HOME/fixture" ] && [ "$2" = /usage ] || exit 1\n'
            f"printf '%s\\n' {shlex.quote(json.dumps(payload))}\n",
            encoding="utf-8",
        )
        binary.chmod(0o700)

    stub(0)
    result = run_check(executable, root)
    assert result.returncode == 0, result.stdout + result.stderr
    assert result.stdout.splitlines() == [
        "Codex: 1 quota window", "Claude: 1 quota window", "Gemini: 1 quota window",
    ], result.stdout
    print("PASS: discovers all three providers and invokes the matching Google profile")

    result = run_check(executable, root, CodexInstance="codex-without-limits")
    assert result.returncode == 1, result.stdout + result.stderr
    assert "Codex: Selected Codex instance has no quota data." in result.stdout, result.stdout
    assert "Gemini: 1 quota window" in result.stdout, result.stdout
    print("PASS: honors a pinned instance without falling back to another account")

    cache("another-google", "antigravity", "oauth-personal")
    result = run_check(executable, root)
    assert result.returncode == 1, result.stdout + result.stderr
    assert "Gemini: Gemini quota requires a single Google sign-in in T3." in result.stdout
    (caches / "another-google.json").unlink()
    print("PASS: declines ambiguous Google quota when multiple instances are signed in")

    stub(1)
    result = run_check(executable, root, HiddenProviders="(Claude, Gemini)")
    assert result.returncode == 0, result.stdout + result.stderr
    assert result.stdout.splitlines() == [
        "Codex: 1 quota window", "Claude: hidden", "Gemini: hidden",
    ], result.stdout
    print("PASS: Codex-only setup works with the other providers hidden")

    result = run_check(executable, root, HiddenProviders="(Codex, Gemini)")
    assert result.returncode == 0, result.stdout + result.stderr
    assert result.stdout.splitlines() == [
        "Codex: hidden", "Claude: 1 quota window", "Gemini: hidden",
    ], result.stdout
    print("PASS: Claude-only setup works with the other providers hidden")

    result = run_check(executable, root)
    assert result.returncode == 1, result.stdout + result.stderr
    assert "Gemini: Antigravity did not return Gemini quota." in result.stdout, result.stdout
    assert "Claude: 1 quota window" in result.stdout, result.stdout
    print("PASS: rejects Gemini output that consumed a model turn")

    stub(0)
    result = run_check(executable, root, HiddenProviders="(Codex, Claude)")
    assert result.returncode == 0, result.stdout + result.stderr
    assert result.stdout.splitlines() == [
        "Codex: hidden", "Claude: hidden", "Gemini: 1 quota window",
    ], result.stdout
    print("PASS: Gemini-only setup works with the other providers hidden")

    stub(0, [
        {"name": "Claude and GPT models", "buckets": [
            {"id": "3p-weekly", "window": "weekly"},
        ]},
        {"name": "Renamed Gemini group", "buckets": [
            {"id": "gemini-5h", "window": "5h", "remaining_fraction": 0.75},
            {"id": "gemini-weekly", "window": "weekly", "disabled": True},
        ]},
    ])
    result = run_check(executable, root, HiddenProviders="(Codex, Claude)")
    assert result.returncode == 0, result.stdout + result.stderr
    assert result.stdout.splitlines() == [
        "Codex: hidden", "Claude: hidden", "Gemini: 1 quota window",
    ], result.stdout
    print("PASS: reads renamed Gemini groups and excludes disabled and partner limits")

    monthly = {**window, "id": "monthly", "kind": "monthly", "label": "Monthly"}
    billing = {**window, "id": "billing", "kind": "other", "label": "Subscription"}
    cache("team-cursor", "cursor", "subscription", [monthly])
    cache("grok-subscription", "grok", "subscription", [billing])
    cache("opencode-go", "opencode", "opencode", [window, monthly])
    cache("muse-code", "muse", "subscription", [window])
    cache("cursor-off", "cursor", "subscription", [monthly], enabled=False)

    result = run_check(executable, root)
    assert result.returncode == 0, result.stdout + result.stderr
    assert result.stdout.splitlines() == [
        "Codex: 1 quota window", "Claude: 1 quota window", "Gemini: 1 quota window",
        "Cursor: 1 quota window", "Grok: 1 quota window", "OpenCode: 2 quota windows",
        "Muse Code: 1 quota window",
    ], result.stdout
    print("PASS: discovers all seven providers and includes monthly and billing windows")

    result = run_check(executable, root, CursorInstance="cursor-off")
    assert result.returncode == 1, result.stdout + result.stderr
    assert "Cursor: Selected Cursor instance has no quota data." in result.stdout
    assert "Grok: 1 quota window" in result.stdout
    print("PASS: an expanded provider honors its pinned instance and ignores disabled accounts")

    result = run_check(
        executable, root, HiddenProviders="(Codex, Claude, Gemini, Grok, OpenCode, 'Muse Code')",
    )
    assert result.returncode == 0, result.stdout + result.stderr
    assert "Cursor: 1 quota window" in result.stdout and "Muse Code: hidden" in result.stdout
    print("PASS: a newly supported provider can be the only visible one")


if __name__ == "__main__":
    with TemporaryDirectory(prefix="t3quota-test-") as directory:
        main(Path(sys.argv[1]).resolve(), Path(directory))
