using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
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
                new CheckOptions(SettingsPath: settingsPath, T3HomeOverride: t3Root, CheckProvidersDirectly: false),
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
                    InstanceOverrides: new Dictionary<Provider, string?> { [Provider.Codex] = "codex-without-limits" },
                    CheckProvidersDirectly: false),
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
                    HiddenProvidersOverride: [Provider.Claude, Provider.Gemini],
                    CheckProvidersDirectly: false),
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
                new CheckOptions(SettingsPath: settingsPath, T3HomeOverride: t3Root, CheckProvidersDirectly: false),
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
        Assert.Equal("Reset time unavailable", QuotaFormatting.FormatResetLabel(new Limit("1", "Session", 100, null), now, TimeZoneInfo.Utc, CultureInfo.InvariantCulture));
        Assert.Equal("Reset time unavailable", QuotaFormatting.FormatResetLabel(new Limit("1", "Session", 80, null), now, TimeZoneInfo.Utc, CultureInfo.InvariantCulture));
        Assert.Equal("Reset at 11:59 · waiting for new numbers", QuotaFormatting.FormatResetLabel(new Limit("1", "Session", 80, now.AddMinutes(-1)), now, TimeZoneInfo.Utc, CultureInfo.InvariantCulture));

        Assert.Equal("Checked just now", QuotaFormatting.FormatAgeLabel(now.AddSeconds(-20), now));
        Assert.Equal("Checked 7 min ago", QuotaFormatting.FormatAgeLabel(now.AddMinutes(-7), now));
        Assert.Equal("Checked 3 hr ago", QuotaFormatting.FormatAgeLabel(now.AddHours(-3), now));

        Assert.Null(QuotaFormatting.FormatShortAgeLabel(now.AddSeconds(-45), now));
        Assert.Equal("7m", QuotaFormatting.FormatShortAgeLabel(now.AddMinutes(-7), now));
        Assert.Equal("3h", QuotaFormatting.FormatShortAgeLabel(now.AddHours(-3), now));
        Assert.Equal("2d", QuotaFormatting.FormatShortAgeLabel(now.AddHours(-48), now));

        Assert.Equal("Reset unknown", QuotaFormatting.FormatShortResetLabel(new Limit("1", "Pro", 100, null), now));
        Assert.Equal("Reset", QuotaFormatting.FormatShortResetLabel(new Limit("1", "Session", 10, now.AddMinutes(-5)), now));
        Assert.Equal("Resets in 35m", QuotaFormatting.FormatShortResetLabel(new Limit("1", "5-hour limit", 50, now.AddMinutes(35)), now));
        Assert.Equal("Resets in 59m", QuotaFormatting.FormatShortResetLabel(new Limit("1", "5-hour limit", 50, now.AddSeconds(3590)), now));
        Assert.Equal("Resets in 2h", QuotaFormatting.FormatShortResetLabel(new Limit("1", "5-hour limit", 50, now.AddHours(2)), now));
        Assert.Equal("Resets in 1h 40m", QuotaFormatting.FormatShortResetLabel(new Limit("1", "5-hour limit", 50, now.AddMinutes(100)), now));
        Assert.Equal("Resets in 3h 15m", QuotaFormatting.FormatShortResetLabel(new Limit("1", "5-hour limit", 50, now.AddMinutes(195)), now));
        Assert.Equal("Resets in 23h 48m", QuotaFormatting.FormatShortResetLabel(new Limit("1", "Weekly", 50, now.AddHours(23.8)), now));
        Assert.Equal("Resets in 3d", QuotaFormatting.FormatShortResetLabel(new Limit("1", "Weekly", 50, now.AddHours(72)), now));
        Assert.Equal("Resets in 3d 23h", QuotaFormatting.FormatShortResetLabel(new Limit("1", "Weekly", 50, now.AddDays(4).AddMinutes(-1)), now));
        Assert.Equal("Resets in 1m", QuotaFormatting.FormatShortResetLabel(new Limit("1", "5-hour limit", 50, now.AddSeconds(30)), now));
    }

    [Fact]
    public void Limits_ProjectPassedResets_AndShortenLabels()
    {
        var now = new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.Zero);
        var past = new Limit("s", "5-hour limit", 12, now.AddMinutes(-30));
        var future = new Limit("w", "Weekly", 40, now.AddHours(2));
        Assert.True(past.HasReset(now));
        Assert.Equal(100, past.RemainingAt(now));
        Assert.Equal(40, future.RemainingAt(now));
        Assert.Equal(40, new Snapshot(now, [past, future]).LowestRemaining(now));

        Assert.Equal("5h", past.ShortLabel);
        Assert.Equal("Wk", future.ShortLabel);
        Assert.Equal("Opus", new Limit("o", "Weekly (Opus)", 1, null).ShortLabel);

        Assert.True(Staleness.IsStale(new Snapshot(now.AddMinutes(-16), []), now));
        Assert.False(Staleness.IsStale(new Snapshot(now.AddMinutes(-14), []), now));
    }

    [Fact]
    public void SharedFixtures_MatchExpectedResults()
    {
        var fixtures = FindRepoPath("tests", "fixtures");
        using var expected = JsonDocument.Parse(File.ReadAllText(Path.Combine(fixtures, "expected.json")));
        var root = expected.RootElement;
        var now = DateTimeOffset.Parse(root.GetProperty("now").GetString()!, CultureInfo.InvariantCulture);
        Assert.Equal(root.GetProperty("staleAfterMinutes").GetDouble(), Staleness.Threshold.TotalMinutes);

        T3Installation Load(Action<WidgetSettings>? configure = null)
        {
            var settings = new WidgetSettings { T3Home = Path.Combine(fixtures, "t3-home") };
            configure?.Invoke(settings);
            return new T3Installation(settings, _ => null);
        }

        var installation = Load();
        Assert.Equal(
            root.GetProperty("providers").EnumerateArray().Select(p => p.GetString()).ToArray(),
            installation.Providers.Select(p => p.ToString()).ToArray());
        Assert.Equal(
            root.GetProperty("unreadable").EnumerateArray().Select(p => p.GetString()!).Order().ToArray(),
            installation.Unreadable.Order().ToArray());

        void Verify(string name, JsonElement spec, T3Installation source)
        {
            Assert.True(ProviderExtensions.TryParse(name.Split('=')[0], out var provider), name);
            Snapshot snapshot;
            try
            {
                snapshot = source.CachedQuota(provider);
            }
            catch (LimitsUnavailableException ex)
            {
                Assert.True(spec.TryGetProperty("error", out var error), $"{name}: unexpected error {ex.Message}");
                Assert.Equal(error.GetString(), ex.Message);
                return;
            }
            Assert.False(spec.TryGetProperty("error", out _), $"{name}: expected an error");
            if (spec.TryGetProperty("stale", out var stale))
                Assert.Equal(stale.GetBoolean(), Staleness.IsStale(snapshot, now));
            var limits = spec.GetProperty("limits").EnumerateArray().ToList();
            Assert.Equal(limits.Count, snapshot.Limits.Count);
            for (var i = 0; i < limits.Count; i++)
            {
                var (limit, want) = (snapshot.Limits[i], limits[i]);
                Assert.Equal(want.GetProperty("id").GetString(), limit.Id);
                Assert.Equal(want.GetProperty("label").GetString(), limit.Label);
                Assert.Equal(want.GetProperty("remaining").GetDouble(), limit.Remaining);
                Assert.Equal(want.GetProperty("remainingNow").GetDouble(), limit.RemainingAt(now));
                Assert.Equal(want.GetProperty("hasReset").GetBoolean(), limit.HasReset(now));
            }
        }

        foreach (var entry in root.GetProperty("cachedQuota").EnumerateObject())
            Verify(entry.Name, entry.Value, installation);
        foreach (var entry in root.GetProperty("pinned").EnumerateObject())
        {
            var parts = entry.Name.Split('=');
            Assert.True(ProviderExtensions.TryParse(parts[0], out var provider));
            Verify(entry.Name, entry.Value, Load(s => s.Instances[provider] = parts[1]));
        }
    }

    [Fact]
    public void LiveParsers_ReadClaudeAndCodexResponses()
    {
        var now = new DateTimeOffset(2026, 12, 7, 2, 0, 0, TimeSpan.Zero);
        var claude = ClaudeReader.Parse(
            """{"five_hour":{"utilization":23.0,"resets_at":"2026-12-07T05:00:00Z"},"seven_day":{"utilization":8},"seven_day_opus":null}""",
            now);
        Assert.Equal(new[] { "5-hour limit", "Weekly" }, claude.Limits.Select(l => l.Label).ToArray());
        Assert.Equal(77, claude.Limits[0].Remaining);
        Assert.Equal(92, claude.Limits[1].Remaining);
        Assert.NotNull(claude.Limits[0].Resets);
        Assert.Throws<LimitsUnavailableException>(() => ClaudeReader.Parse("{}", now));
        Assert.Throws<LimitsUnavailableException>(() => ClaudeReader.Parse("not json", now));

        var codex = CodexReader.Parse(
            JsonNode.Parse("""{"rateLimits":{"primary":{"usedPercent":23,"windowDurationMins":300,"resetsAt":1765090000},"secondary":{"usedPercent":35,"windowDurationMins":10080}}}"""),
            now);
        Assert.Equal(new[] { "5-hour limit", "Weekly" }, codex.Limits.Select(l => l.Label).ToArray());
        Assert.Equal(77, codex.Limits[0].Remaining);
        Assert.Equal(65, codex.Limits[1].Remaining);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1765090000), codex.Limits[0].Resets);
        Assert.Throws<LimitsUnavailableException>(() => CodexReader.Parse(JsonNode.Parse("{}"), now));
    }

    [Fact]
    public void Store_PrefersTheNewerOfLiveAndCachedNumbers()
    {
        var t3Root = CreateT3Dir();
        WriteCache(t3Root, "claude-pro", "claudeAgent", "Claude Pro",
        [
            new { id = "s1", kind = "session", label = "Session", windowDurationMins = 300, usedPercent = 50.0 }
        ]);
        var cachedAt = DateTimeOffset.Parse("2026-11-28T12:00:00Z", CultureInfo.InvariantCulture);

        // Newer live numbers win.
        var fresh = new FakeReader(() => new Snapshot(cachedAt.AddMinutes(5), [new Limit("five_hour", "5-hour limit", 90, null)]));
        using (var store = CreateStore(t3Root, fresh))
        {
            store.Start();
            WaitUntil(() => store.Statuses.TryGetValue(Provider.Claude, out var s) && !s.IsLoading);
            var status = store.Statuses[Provider.Claude];
            Assert.Equal(QuotaSource.Live, status.Source);
            Assert.Equal(90, status.Snapshot!.Limits[0].Remaining);
            Assert.Null(status.Problem);
        }

        // Older live numbers lose to T3's.
        var old = new FakeReader(() => new Snapshot(cachedAt.AddMinutes(-5), [new Limit("five_hour", "5-hour limit", 90, null)]));
        using (var store = CreateStore(t3Root, old))
        {
            store.Start();
            WaitUntil(() => store.Statuses.TryGetValue(Provider.Claude, out var s) && !s.IsLoading);
            var status = store.Statuses[Provider.Claude];
            Assert.Equal(QuotaSource.T3Cache, status.Source);
            Assert.Equal(50, status.Snapshot!.Limits[0].Remaining);
        }

        // A failed check keeps T3's numbers and says why.
        var failing = new FakeReader(() => throw new LimitsUnavailableException("Sign in to Claude Code to see Claude quota."));
        using (var store = CreateStore(t3Root, failing))
        {
            store.Start();
            WaitUntil(() => store.Statuses.TryGetValue(Provider.Claude, out var s) && !s.IsLoading);
            var status = store.Statuses[Provider.Claude];
            Assert.Equal(QuotaSource.T3Cache, status.Source);
            Assert.Equal("Sign in to Claude Code to see Claude quota.", status.Problem);
        }

        // With direct checks off, the reader is never called.
        var unused = new FakeReader(() => throw new InvalidOperationException("should not run"));
        using (var store = CreateStore(t3Root, unused, s => s.CheckProvidersDirectly = false))
        {
            store.Start();
            store.Refresh();
            Assert.Equal(0, unused.Calls);
            Assert.Equal(QuotaSource.T3Cache, store.Statuses[Provider.Claude].Source);
        }
    }

    [Fact]
    public void Store_RunsOneCheckAtATime_AndQueuesOneMore()
    {
        var t3Root = CreateT3Dir();
        using var gate = new SemaphoreSlim(0);
        var reader = new FakeReader(() =>
        {
            gate.Wait(TimeSpan.FromSeconds(10));
            return new Snapshot(DateTimeOffset.Now, [new Limit("five_hour", "5-hour limit", 70, null)]);
        });
        using var store = CreateStore(t3Root, reader);

        store.Start();
        WaitUntil(() => reader.Calls == 1);
        Assert.True(store.Statuses[Provider.Claude].IsLoading);

        store.Refresh();
        store.Refresh();
        store.Refresh();
        Assert.Equal(1, reader.Calls);

        gate.Release();
        WaitUntil(() => reader.Calls == 2);
        gate.Release();
        WaitUntil(() => !store.Statuses[Provider.Claude].IsLoading);
        Thread.Sleep(200);
        Assert.Equal(2, reader.Calls);
        Assert.Equal(QuotaSource.Live, store.Statuses[Provider.Claude].Source);
    }

    [Fact]
    public void Store_SetViewMode_SwitchesAndPersists()
    {
        var t3Root = CreateT3Dir();
        var settingsPath = Path.Combine(_tempRoot, "view-mode-settings.json");
        var settingsStore = new SettingsStore(settingsPath);
        using var store = new QuotaStore(
            settingsStore,
            readers: new Dictionary<Provider, ILiveReader>(),
            installationFactory: s => new T3Installation(s, _ => null),
            initialSettings: new WidgetSettings { T3Home = t3Root });

        Assert.Equal(QuotaViewMode.Cards, store.Settings.ViewMode);
        store.SetViewMode(QuotaViewMode.Dashboard);
        Assert.Equal(QuotaViewMode.Dashboard, store.Settings.ViewMode);
        store.SetViewMode(QuotaViewMode.Compact);
        Assert.Equal(QuotaViewMode.Compact, settingsStore.Load().ViewMode);
        Assert.True(settingsStore.Load().CheckProvidersDirectly);
    }

    [Theory]
    [InlineData("5-hour limit", "5-hour")]
    [InlineData("Weekly limit", "Weekly")]
    [InlineData("Weekly (Opus)", "Opus")]
    [InlineData("Weekly", "Weekly")]
    public void Limit_Name_NormalizesDashboardLabels(string label, string expected) =>
        Assert.Equal(expected, new Limit("id", label, 50, null).Name);

    [Fact]
    public void SettingsStore_MigratesTheLegacyCompactFlag()
    {
        var settingsPath = Path.Combine(_tempRoot, "legacy-settings.json");
        File.WriteAllText(settingsPath, """{ "compactLayout": true }""");
        var settingsStore = new SettingsStore(settingsPath);

        var settings = settingsStore.Load();
        Assert.Equal(QuotaViewMode.Compact, settings.ViewMode);

        settings.ViewMode = QuotaViewMode.Dashboard;
        settingsStore.Save(settings);
        Assert.DoesNotContain("compactLayout", File.ReadAllText(settingsPath));
        Assert.Equal(QuotaViewMode.Dashboard, settingsStore.Load().ViewMode);
    }

    [Fact]
    public void SettingsStore_PersistsAutoUpdatePreference_AndLastCheckTimestamp()
    {
        var settingsPath = Path.Combine(_tempRoot, "update-settings.json");
        var store = new SettingsStore(settingsPath);
        Assert.True(store.Load().CheckForUpdatesAutomatically);
        Assert.Null(store.GetLastUpdateCheckUtc());

        var checkedAt = new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);
        store.RecordUpdateCheckUtc(checkedAt);
        Assert.Equal(checkedAt, store.GetLastUpdateCheckUtc());

        var settings = store.Load();
        settings.CheckForUpdatesAutomatically = false;
        store.Save(settings);

        Assert.False(store.Load().CheckForUpdatesAutomatically);
        Assert.Equal(checkedAt, store.GetLastUpdateCheckUtc());
        Assert.False(settings.RequiresQuotaRefresh(new WidgetSettings()));
    }

    [Fact]
    public void ReleaseUpdater_ParsesReleases_VerifiesChecksums_AndGuardsPaths()
    {
        Assert.Equal(new Version(1, 2, 0), ReleaseUpdater.ParseReleaseVersion("v1.2.0"));
        Assert.Null(ReleaseUpdater.ParseReleaseVersion("v1.2.0-rc.1"));
        Assert.Null(ReleaseUpdater.ParseReleaseVersion("not-a-version"));

        Assert.Equal(WindowsInstallOrigin.Scoop, ReleaseUpdater.DetectInstallOrigin(@"C:\Users\me\scoop\apps\t3quota\current\t3quota.exe"));
        Assert.Equal("scoop update t3quota", ReleaseUpdater.PackageManagerCommand(WindowsInstallOrigin.Scoop));
        Assert.Equal(WindowsInstallOrigin.Winget, ReleaseUpdater.DetectInstallOrigin(@"C:\Users\me\AppData\Local\Microsoft\WinGet\Packages\YasirKhan36.t3quota_abc\t3quota.exe"));
        Assert.Equal(WindowsInstallOrigin.Winget, ReleaseUpdater.DetectInstallOrigin(@"C:\Users\me\AppData\Local\Microsoft\WinGet\Links\t3quota.exe"));
        Assert.Equal("winget upgrade YasirKhan36.t3quota", ReleaseUpdater.PackageManagerCommand(WindowsInstallOrigin.Winget));
        Assert.Equal(WindowsInstallOrigin.Standalone, ReleaseUpdater.DetectInstallOrigin(@"C:\Users\me\AppData\Local\Programs\t3quota\t3quota.exe"));
        Assert.Null(ReleaseUpdater.PackageManagerCommand(WindowsInstallOrigin.Standalone));

        var customScoopDir = Path.Combine(_tempRoot, "custom-apps", "t3quota");
        Directory.CreateDirectory(customScoopDir);
        var customScoopExe = Path.Combine(customScoopDir, "t3quota.exe");
        File.WriteAllText(customScoopExe, "exe");
        File.WriteAllText(Path.Combine(customScoopDir, "manifest.json"), "{}");
        File.WriteAllText(Path.Combine(customScoopDir, "install.json"), "{}");
        Assert.Equal(WindowsInstallOrigin.Scoop, ReleaseUpdater.DetectInstallOrigin(customScoopExe));
        Assert.Equal(
            WindowsInstallOrigin.Winget,
            ReleaseUpdater.DetectInstallOrigin(@"D:\Tools\t3quota\t3quota.exe", [@"D:\Tools\t3quota"]));
        Assert.True(ReleaseUpdater.IsPrereleaseVersion("1.1.1-rc.1+abc123"));
        Assert.False(ReleaseUpdater.IsPrereleaseVersion("1.1.1+abc123"));

        var releaseJson = JsonSerializer.Serialize(new
        {
            tag_name = "v1.2.0",
            draft = false,
            prerelease = false,
            html_url = "https://github.com/YasirKhan36/t3quota/releases/tag/v1.2.0",
            body = "Dashboard and updates",
            assets = new object[]
            {
                new { name = "t3quota-v1.2.0-windows-x64.zip" },
                new { name = "t3quota-v1.2.0-windows-arm64.zip" },
                new { name = "SHA256SUMS.txt" }
            }
        });

        var x64Update = ReleaseUpdater.ParseLatestRelease(releaseJson, new Version(1, 1, 1), Architecture.X64);
        Assert.NotNull(x64Update);
        Assert.Equal("v1.2.0", x64Update.Tag);
        Assert.Equal("t3quota-v1.2.0-windows-x64.zip", x64Update.AssetName);
        Assert.Equal("https://github.com/YasirKhan36/t3quota/releases/download/v1.2.0/t3quota-v1.2.0-windows-x64.zip", x64Update.ArchiveUrl.AbsoluteUri);

        var arm64Update = ReleaseUpdater.ParseLatestRelease(releaseJson, new Version(1, 1, 1), Architecture.Arm64);
        Assert.NotNull(arm64Update);
        Assert.Equal("t3quota-v1.2.0-windows-arm64.zip", arm64Update.AssetName);

        Assert.Null(ReleaseUpdater.ParseLatestRelease(releaseJson, new Version(1, 2, 0), Architecture.X64));
        Assert.NotNull(ReleaseUpdater.ParseLatestRelease(releaseJson, new Version(1, 2, 0), Architecture.X64, currentIsPrerelease: true));
        Assert.Null(ReleaseUpdater.ParseLatestRelease(releaseJson, new Version(1, 3, 0), Architecture.X64));

        var prereleaseJson = releaseJson.Replace("\"prerelease\":false", "\"prerelease\":true");
        Assert.Null(ReleaseUpdater.ParseLatestRelease(prereleaseJson, new Version(1, 1, 1), Architecture.X64));

        var payload = Encoding.UTF8.GetBytes("fake-zip-payload");
        var expectedHex = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        var sums = $"{expectedHex}  t3quota-v1.2.0-windows-x64.zip\n{new string('0', 64)} *other.zip\n";
        Assert.Equal(expectedHex, ReleaseUpdater.ParseExpectedSha256(sums, "t3quota-v1.2.0-windows-x64.zip"));
        Assert.Equal(new string('0', 64), ReleaseUpdater.ParseExpectedSha256(sums, "other.zip"));
        Assert.Null(ReleaseUpdater.ParseExpectedSha256(sums, "missing.zip"));

        using (var ms = new MemoryStream(payload))
            Assert.True(ReleaseUpdater.VerifySha256(ms, expectedHex));
        using (var ms = new MemoryStream(payload))
            Assert.False(ReleaseUpdater.VerifySha256(ms, new string('f', 64)));

        var zipPath = Path.Combine(_tempRoot, "release.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var exeEntry = zip.CreateEntry("t3quota.exe");
            using var writer = new StreamWriter(exeEntry.Open());
            writer.Write("new-exe");
        }
        var extracted = Path.Combine(_tempRoot, "out", "t3quota.exe");
        ReleaseUpdater.ExtractExecutableFromZip(zipPath, extracted);
        Assert.Equal("new-exe", File.ReadAllText(extracted));

        var badZipPath = Path.Combine(_tempRoot, "bad.zip");
        using (var zip = ZipFile.Open(badZipPath, ZipArchiveMode.Create))
        {
            var nested = zip.CreateEntry("../t3quota.exe");
            using var writer = new StreamWriter(nested.Open());
            writer.Write("evil");
        }
        Assert.Throws<InvalidOperationException>(() =>
            ReleaseUpdater.ExtractExecutableFromZip(badZipPath, Path.Combine(_tempRoot, "out2", "t3quota.exe")));

        var fakeTemp = Path.Combine(_tempRoot, "tmp");
        Directory.CreateDirectory(fakeTemp);
        Assert.True(ReleaseUpdater.IsSafeCleanupDirectory(Path.Combine(fakeTemp, "t3quota-update-abc123"), fakeTemp));
        Assert.False(ReleaseUpdater.IsSafeCleanupDirectory(Path.Combine(fakeTemp, "other-dir"), fakeTemp));
        Assert.False(ReleaseUpdater.IsSafeCleanupDirectory(Path.Combine(fakeTemp, "t3quota-update-abc", "nested"), fakeTemp));
        Assert.False(ReleaseUpdater.IsSafeCleanupDirectory(fakeTemp, fakeTemp));
    }

    private QuotaStore CreateStore(string t3Root, ILiveReader claudeReader, Action<WidgetSettings>? configure = null)
    {
        var settings = new WidgetSettings { T3Home = t3Root };
        configure?.Invoke(settings);
        return new QuotaStore(
            new SettingsStore(Path.Combine(_tempRoot, $"settings-{Guid.NewGuid():N}.json")),
            readers: new Dictionary<Provider, ILiveReader> { [Provider.Claude] = claudeReader },
            installationFactory: s => new T3Installation(s, _ => null),
            initialSettings: settings);
    }

    private static void WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("Condition was not met in time.");
            Thread.Sleep(10);
        }
    }

    private static string FindRepoPath(params string[] parts)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine([dir.FullName, .. parts]);
            if (Directory.Exists(candidate)) return candidate;
        }
        throw new DirectoryNotFoundException(string.Join('/', parts));
    }

    private sealed class FakeReader(Func<Snapshot> fetch) : ILiveReader
    {
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);
        public TimeSpan BackgroundInterval => TimeSpan.FromMinutes(5);

        public Task<Snapshot> FetchAsync(ReaderContext context, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult(fetch());
        }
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
