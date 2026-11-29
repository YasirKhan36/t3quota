using System.Globalization;
using System.Text.Json;
using T3Quota.Core;
using Xunit;

namespace T3Quota.Tests;

public sealed class QuotaCoreTests : IDisposable
{
    private readonly string _tempRoot;

    public QuotaCoreTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"t3quota-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
            // Ignore best-effort cleanup errors.
        }
    }

    [Fact]
    public void DiscoversDefaultAndEnabledExtraProviders_AndMapsWindowsCorrectly()
    {
        var t3Root = CreateT3Dir();
        WriteCache(t3Root, "codex-work", "codex", "chatgpt",
        [
            new { id = "w2", kind = "weekly", label = "Weekly", usedPercent = 20.0 },
            new { id = "w1", kind = "session", label = "Session", windowDurationMins = 300, usedPercent = 42.5 }
        ]);
        WriteCache(t3Root, "claude-pro", "claudeAgent", "Claude Pro",
        [
            new { id = "s1", kind = "session", label = "Session", usedPercent = 10.0 }
        ]);
        WriteCache(t3Root, "team-cursor", "cursor", "subscription",
        [
            new { id = "m1", kind = "monthly", label = "Monthly", usedPercent = 30.0 }
        ]);
        WriteCache(t3Root, "grok-off", "grok", "subscription",
        [
            new { id = "b1", kind = "other", label = "Subscription", usedPercent = 15.0 }
        ], enabled: false);

        // Broken JSON and mismatched filename should be ignored cleanly.
        File.WriteAllText(Path.Combine(t3Root, "caches", "broken.json"), "{");
        WriteRawJson(Path.Combine(t3Root, "caches", "wrong-name.json"), new
        {
            instanceId = "actual-id",
            driver = "opencode",
            enabled = true,
            auth = new { status = "authenticated", type = "opencode" }
        });

        var settings = new WidgetSettings { T3Home = t3Root };
        var installation = new T3Installation(settings, _ => null);

        Assert.Equal(
            new[] { Provider.Codex, Provider.Claude, Provider.Gemini, Provider.Cursor },
            installation.Providers);

        var codex = installation.CachedQuota(Provider.Codex);
        Assert.Equal(2, codex.Limits.Count);
        Assert.Equal("5-hour limit", codex.Limits[0].Label);
        Assert.Equal(57.5, codex.Limits[0].Remaining);
        Assert.Equal("Weekly", codex.Limits[1].Label);
        Assert.Equal(80.0, codex.Limits[1].Remaining);
    }

    [Fact]
    public void PinnedInstance_DoesNotFallBackToAnotherAccount()
    {
        var t3Root = CreateT3Dir();
        WriteCache(t3Root, "codex-valid", "codex", "chatgpt",
        [
            new { id = "s1", kind = "session", label = "Session", usedPercent = 25.0 }
        ]);
        WriteCache(t3Root, "codex-empty", "codex", "chatgpt", []);

        var settings = new WidgetSettings
        {
            T3Home = t3Root,
            Instances = { [Provider.Codex] = "codex-empty" }
        };
        var installation = new T3Installation(settings, _ => null);

        var ex = Assert.Throws<LimitsUnavailableException>(() => installation.CachedQuota(Provider.Codex));
        Assert.Equal("Selected Codex instance has no quota data.", ex.Message);
    }

    [Fact]
    public void SettingsStore_PersistsAndRestoresSettings_AndGuardsAllHidden()
    {
        var settingsPath = Path.Combine(_tempRoot, "settings.json");
        var store = new SettingsStore(settingsPath);

        var original = new WidgetSettings
        {
            T3Home = Path.Combine(_tempRoot, "custom-t3"),
            Instances =
            {
                [Provider.Codex] = "codex-primary",
                [Provider.Muse] = "muse-main"
            },
            HiddenProviders = [Provider.Claude, Provider.Gemini],
            Appearance = AppearancePreference.Dark,
            MonochromeAccent = true
        };

        store.MarkFlyoutShown();
        store.Save(original);

        var loaded = store.Load();
        Assert.Equal(original, loaded);
        Assert.True(store.HasShownFlyout());

        // If all providers are hidden in persisted JSON, Load clears hiddenProviders so UI is never stuck empty.
        var allHidden = original.Clone();
        allHidden.HiddenProviders = [.. ProviderExtensions.All];
        store.Save(allHidden);
        Assert.Empty(store.Load().HiddenProviders);
    }

    [Fact]
    public void RequiresQuotaRefresh_IsFalseForAppearanceOnlyChanges()
    {
        var baseSettings = new WidgetSettings
        {
            T3Home = @"C:\Users\demo\.t3",
            Instances = { [Provider.Codex] = "codex-1" },
            HiddenProviders = [Provider.Gemini],
            Appearance = AppearancePreference.System,
            MonochromeAccent = false
        };

        var appearanceOnly = baseSettings.Clone();
        appearanceOnly.Appearance = AppearancePreference.Dark;
        appearanceOnly.MonochromeAccent = true;

        Assert.False(appearanceOnly.RequiresQuotaRefresh(baseSettings));
        Assert.NotEqual(baseSettings, appearanceOnly);

        var pinnedChanged = baseSettings.Clone();
        pinnedChanged.Instances[Provider.Codex] = "codex-2";
        Assert.True(pinnedChanged.RequiresQuotaRefresh(baseSettings));

        var hiddenChanged = baseSettings.Clone();
        hiddenChanged.HiddenProviders.Add(Provider.Claude);
        Assert.True(hiddenChanged.RequiresQuotaRefresh(baseSettings));

        var homeChanged = baseSettings.Clone();
        homeChanged.T3Home = @"D:\alt-t3";
        Assert.True(homeChanged.RequiresQuotaRefresh(baseSettings));
    }

    [Fact]
    public void ParseUsageOutput_HandlesRenamedGroups_DisabledBuckets_AndTurnGuard()
    {
        var now = new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
        var validJson = JsonSerializer.Serialize(new
        {
            num_turns = 0,
            command = new
            {
                data = new
                {
                    groups = new object[]
                    {
                        new
                        {
                            name = "Claude and GPT models",
                            buckets = new object[]
                            {
                                new { id = "3p-weekly", window = "weekly", remaining_fraction = 0.5 }
                            }
                        },
                        new
                        {
                            name = "Renamed Gemini group",
                            buckets = new object[]
                            {
                                new
                                {
                                    id = "gemini-5h",
                                    window = "5h",
                                    remaining_fraction = 0.75,
                                    reset_time = "2026-11-28T17:00:00Z"
                                },
                                new
                                {
                                    id = "gemini-weekly",
                                    window = "weekly",
                                    disabled = true,
                                    remaining_fraction = 0.9
                                }
                            }
                        }
                    }
                }
            }
        });

        var snapshot = AntigravityQuotaClient.ParseUsageOutput(validJson, now);
        Assert.Single(snapshot.Limits);
        Assert.Equal("5-hour limit", snapshot.Limits[0].Label);
        Assert.Equal(75.0, snapshot.Limits[0].Remaining);
        Assert.NotNull(snapshot.Limits[0].Resets);

        var turnedJson = JsonSerializer.Serialize(new
        {
            num_turns = 1,
            command = new
            {
                data = new
                {
                    groups = new object[]
                    {
                        new
                        {
                            name = "Gemini Models",
                            buckets = new object[]
                            {
                                new { window = "5h", remaining_fraction = 0.5 }
                            }
                        }
                    }
                }
            }
        });

        var ex = Assert.Throws<LimitsUnavailableException>(() =>
            AntigravityQuotaClient.ParseUsageOutput(turnedJson, now));
        Assert.Equal("Antigravity did not return Gemini quota.", ex.Message);
    }

    [Fact]
    public void RunCheck_ExercisesCaches_HiddenProviders_PinnedInstances_AndStubAntigravity()
    {
        var t3Root = CreateT3Dir();
        var settingsPath = Path.Combine(_tempRoot, "isolated-settings.json");

        WriteCache(t3Root, "codex-test", "codex", "chatgpt",
        [
            new { id = "primary", kind = "session", label = "Session", usedPercent = 42.0 }
        ]);
        WriteCache(t3Root, "codex-without-limits", "codex", "chatgpt", []);
        WriteCache(t3Root, "claude-test", "claudeAgent", "Claude Pro",
        [
            new { id = "primary", kind = "session", label = "Session", usedPercent = 42.0 }
        ]);
        WriteCache(t3Root, "google-test", "antigravity", "oauth-personal", windows: null);
        WriteCache(t3Root, "disabled-google", "antigravity", "oauth-personal", windows: null, enabled: false);
        WriteCache(t3Root, "google-api-key", "antigravity", "api-key", windows: null);

        InstallAntigravityStub(t3Root, "google-test", numTurns: 0);

        // 1. All three default providers succeed.
        using (var sw = new StringWriter())
        {
            var code = QuotaDiagnostics.RunCheck(
                sw,
                new CheckOptions(SettingsPath: settingsPath, T3HomeOverride: t3Root),
                getEnvironmentVariable: _ => null);

            Assert.Equal(0, code);
            Assert.Equal(
                new[] { "Codex: 1 quota window", "Claude: 1 quota window", "Gemini: 1 quota window" },
                SplitLines(sw.ToString()));
        }

        // 2. Pinned instance with no limits fails without falling back.
        using (var sw = new StringWriter())
        {
            var code = QuotaDiagnostics.RunCheck(
                sw,
                new CheckOptions(
                    SettingsPath: settingsPath,
                    T3HomeOverride: t3Root,
                    InstanceOverrides: new Dictionary<Provider, string?> { [Provider.Codex] = "codex-without-limits" }),
                getEnvironmentVariable: _ => null);

            Assert.Equal(1, code);
            Assert.Contains("Codex: Selected Codex instance has no quota data.", sw.ToString());
            Assert.Contains("Gemini: 1 quota window", sw.ToString());
        }

        // 3. Hidden providers report "hidden" and allow exit 0 even when Gemini stub fails.
        InstallAntigravityStub(t3Root, "google-test", numTurns: 1);
        using (var sw = new StringWriter())
        {
            var code = QuotaDiagnostics.RunCheck(
                sw,
                new CheckOptions(
                    SettingsPath: settingsPath,
                    T3HomeOverride: t3Root,
                    HiddenProvidersOverride: [Provider.Claude, Provider.Gemini]),
                getEnvironmentVariable: _ => null);

            Assert.Equal(0, code);
            Assert.Equal(
                new[] { "Codex: 1 quota window", "Claude: hidden", "Gemini: hidden" },
                SplitLines(sw.ToString()));
        }

        // 4. Multiple signed-in Google accounts return clear error.
        WriteCache(t3Root, "another-google", "antigravity", "oauth-personal", windows: null);
        using (var sw = new StringWriter())
        {
            var code = QuotaDiagnostics.RunCheck(
                sw,
                new CheckOptions(SettingsPath: settingsPath, T3HomeOverride: t3Root),
                getEnvironmentVariable: _ => null);

            Assert.Equal(1, code);
            Assert.Contains("Gemini: Gemini quota requires a single Google sign-in in T3.", sw.ToString());
        }
    }

    [Fact]
    public void FormattingHelpers_MatchExpectedThresholdsAndLabels()
    {
        Assert.Equal(GaugeLevel.Level67, QuotaFormatting.GetGaugeLevel(null));
        Assert.Equal(GaugeLevel.Level100, QuotaFormatting.GetGaugeLevel(80));
        Assert.Equal(GaugeLevel.Level67, QuotaFormatting.GetGaugeLevel(65));
        Assert.Equal(GaugeLevel.Level33, QuotaFormatting.GetGaugeLevel(15));
        Assert.Equal(GaugeLevel.Level0, QuotaFormatting.GetGaugeLevel(14.9));

        Assert.Equal("58%", QuotaFormatting.FormatPercent(58.0, CultureInfo.InvariantCulture));
        Assert.Equal("58.5%", QuotaFormatting.FormatPercent(58.5, CultureInfo.InvariantCulture));
        Assert.Equal("t3quota", QuotaFormatting.FormatStatusTooltip(null, CultureInfo.InvariantCulture));
        Assert.Equal("t3quota: lowest 42% remaining", QuotaFormatting.FormatStatusTooltip(42.2, CultureInfo.InvariantCulture));

        var now = new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal("Full quota available", QuotaFormatting.FormatResetLabel(new Limit("1", "Session", 100, null), now, TimeZoneInfo.Utc, CultureInfo.InvariantCulture));
        Assert.Equal("Reset time unavailable", QuotaFormatting.FormatResetLabel(new Limit("1", "Session", 80, null), now, TimeZoneInfo.Utc, CultureInfo.InvariantCulture));
        Assert.Equal("Refresh to check reset", QuotaFormatting.FormatResetLabel(new Limit("1", "Session", 80, now.AddMinutes(-1)), now, TimeZoneInfo.Utc, CultureInfo.InvariantCulture));
    }

    private string CreateT3Dir()
    {
        var dir = Path.Combine(_tempRoot, $"t3-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(dir, "caches"));
        return dir;
    }

    private static void WriteCache(
        string t3Root,
        string instanceId,
        string driver,
        string accountType,
        object[]? windows,
        bool enabled = true)
    {
        var checkedAt = "2026-11-28T12:00:00Z";
        object record = windows is null
            ? new
            {
                instanceId,
                driver,
                enabled,
                checkedAt,
                auth = new { status = "authenticated", type = accountType }
            }
            : new
            {
                instanceId,
                driver,
                enabled,
                checkedAt,
                auth = new { status = "authenticated", type = accountType },
                usageLimits = new { checkedAt, windows }
            };

        WriteRawJson(Path.Combine(t3Root, "caches", $"{instanceId}.json"), record);
    }

    private static void WriteRawJson(string path, object value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(value));
    }

    private static void InstallAntigravityStub(string t3Root, string googleInstanceId, int numTurns)
    {
        var platform = AntigravityQuotaClient.GetPlatformCandidates()[0];
        var runtimeDir = Path.Combine(t3Root, "tools", "antigravity-acp", platform);
        var releaseId = new string('a', 64);
        var releaseDir = Path.Combine(runtimeDir, "versions", releaseId);
        Directory.CreateDirectory(releaseDir);

        var execName = OperatingSystem.IsWindows() ? "antigravity.cmd" : "antigravity";
        WriteRawJson(Path.Combine(runtimeDir, "active.json"), new { releaseId });
        WriteRawJson(Path.Combine(releaseDir, ".install-complete.json"), new
        {
            version = "1.5.20",
            executable = new { name = execName }
        });

        var profileId = AntigravityQuotaClient.ComputeSha256Hex(googleInstanceId);
        var profileDir = Path.Combine(t3Root, "userdata", "providers", "antigravity", profileId);
        Directory.CreateDirectory(profileDir);
        File.WriteAllText(Path.Combine(profileDir, "fixture"), "ok");

        var payloadPath = Path.Combine(releaseDir, "payload.json");
        WriteRawJson(payloadPath, new
        {
            num_turns = numTurns,
            command = new
            {
                data = new
                {
                    groups = new object[]
                    {
                        new
                        {
                            name = "Gemini Models",
                            buckets = new object[]
                            {
                                new { window = "5h", remaining_fraction = 0.75 }
                            }
                        }
                    }
                }
            }
        });

        var execPath = Path.Combine(releaseDir, execName);
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(execPath,
                "@echo off\r\n" +
                "if not exist \"%GEMINI_HOME%\\fixture\" exit /b 1\r\n" +
                "if /i not \"%~2\"==\"/usage\" exit /b 1\r\n" +
                $"type \"{payloadPath}\"\r\n");
        }
        else
        {
            File.WriteAllText(execPath,
                "#!/bin/sh\n" +
                "[ -f \"$GEMINI_HOME/fixture\" ] && [ \"$2\" = /usage ] || exit 1\n" +
                $"cat \"{payloadPath}\"\n");
            File.SetUnixFileMode(execPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static string[] SplitLines(string text) =>
        text.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
}
