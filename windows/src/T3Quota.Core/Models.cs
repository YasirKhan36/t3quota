using System.Globalization;
using System.Text.Json.Serialization;

namespace T3Quota.Core;

public enum Provider
{
    Codex,
    Claude,
    Gemini,
    Cursor,
    Grok,
    OpenCode,
    Muse
}

public static class ProviderExtensions
{
    public static IReadOnlyList<Provider> All { get; } =
    [
        Provider.Codex,
        Provider.Claude,
        Provider.Gemini,
        Provider.Cursor,
        Provider.Grok,
        Provider.OpenCode,
        Provider.Muse
    ];

    public static string DisplayName(this Provider provider) => provider switch
    {
        Provider.Codex => "Codex",
        Provider.Claude => "Claude",
        Provider.Gemini => "Gemini",
        Provider.Cursor => "Cursor",
        Provider.Grok => "Grok",
        Provider.OpenCode => "OpenCode",
        Provider.Muse => "Muse Code",
        _ => provider.ToString()
    };

    public static bool ShowByDefault(this Provider provider) =>
        provider is Provider.Codex or Provider.Claude or Provider.Gemini;

    public static string Driver(this Provider provider) => provider switch
    {
        Provider.Codex => "codex",
        Provider.Claude => "claudeAgent",
        Provider.Gemini => "antigravity",
        Provider.Cursor => "cursor",
        Provider.Grok => "grok",
        Provider.OpenCode => "opencode",
        Provider.Muse => "muse",
        _ => string.Empty
    };

    public static bool TryParse(string? value, out Provider provider)
    {
        var trimmed = TextHelpers.NonEmpty(value);
        if (trimmed is null)
        {
            provider = default;
            return false;
        }

        foreach (var candidate in All)
        {
            if (string.Equals(candidate.DisplayName(), trimmed, StringComparison.OrdinalIgnoreCase)
                || string.Equals(candidate.ToString(), trimmed, StringComparison.OrdinalIgnoreCase))
            {
                provider = candidate;
                return true;
            }
        }

        provider = default;
        return false;
    }
}

public enum AppearancePreference
{
    System,
    Light,
    Dark
}

public static class AppearancePreferenceExtensions
{
    public static IReadOnlyList<AppearancePreference> All { get; } =
    [
        AppearancePreference.System,
        AppearancePreference.Light,
        AppearancePreference.Dark
    ];

    public static string Label(this AppearancePreference preference) => preference switch
    {
        AppearancePreference.System => "System",
        AppearancePreference.Light => "Light",
        AppearancePreference.Dark => "Dark",
        _ => "System"
    };

    public static string ToStorageValue(this AppearancePreference preference) => preference switch
    {
        AppearancePreference.Light => "light",
        AppearancePreference.Dark => "dark",
        _ => "system"
    };

    public static bool TryParse(string? value, out AppearancePreference preference)
    {
        switch (TextHelpers.NonEmpty(value)?.ToLowerInvariant())
        {
            case "system":
                preference = AppearancePreference.System;
                return true;
            case "light":
                preference = AppearancePreference.Light;
                return true;
            case "dark":
                preference = AppearancePreference.Dark;
                return true;
            default:
                preference = AppearancePreference.System;
                return false;
        }
    }
}

public enum GaugeLevel
{
    Level0,
    Level33,
    Level67,
    Level100
}

public sealed record Limit(
    string Id,
    string Label,
    double Remaining,
    DateTimeOffset? Resets)
{
    public string ResetLabel(DateTimeOffset? now = null) =>
        QuotaFormatting.FormatResetLabel(this, now ?? DateTimeOffset.Now);
}

public sealed record Snapshot(
    DateTimeOffset Checked,
    IReadOnlyList<Limit> Limits);

public sealed class LimitsUnavailableException(string message) : Exception(message);

public sealed class WidgetSettings : IEquatable<WidgetSettings>
{
    public string? T3Home { get; set; }
    public Dictionary<Provider, string> Instances { get; set; } = [];
    public HashSet<Provider> HiddenProviders { get; set; } = [];
    public AppearancePreference Appearance { get; set; } = AppearancePreference.System;
    public bool MonochromeAccent { get; set; }

    public WidgetSettings Clone() => new()
    {
        T3Home = T3Home,
        Instances = new Dictionary<Provider, string>(Instances),
        HiddenProviders = [.. HiddenProviders],
        Appearance = Appearance,
        MonochromeAccent = MonochromeAccent
    };

    public bool RequiresQuotaRefresh(WidgetSettings previous)
    {
        ArgumentNullException.ThrowIfNull(previous);
        return !string.Equals(T3Home, previous.T3Home, StringComparison.Ordinal)
            || !InstancesEqual(Instances, previous.Instances)
            || !HiddenProviders.SetEquals(previous.HiddenProviders);
    }

    public IReadOnlyList<Provider> VisibleProviders(IEnumerable<Provider> providers) =>
        providers.Where(p => !HiddenProviders.Contains(p)).ToList();

    public bool Equals(WidgetSettings? other)
    {
        if (ReferenceEquals(null, other)) return false;
        if (ReferenceEquals(this, other)) return true;

        return string.Equals(T3Home, other.T3Home, StringComparison.Ordinal)
            && InstancesEqual(Instances, other.Instances)
            && HiddenProviders.SetEquals(other.HiddenProviders)
            && Appearance == other.Appearance
            && MonochromeAccent == other.MonochromeAccent;
    }

    public override bool Equals(object? obj) => Equals(obj as WidgetSettings);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(T3Home, StringComparer.Ordinal);
        hash.Add(Appearance);
        hash.Add(MonochromeAccent);
        foreach (var kv in Instances.OrderBy(k => k.Key))
        {
            hash.Add(kv.Key);
            hash.Add(kv.Value, StringComparer.Ordinal);
        }
        foreach (var hidden in HiddenProviders.OrderBy(p => p))
        {
            hash.Add(hidden);
        }
        return hash.ToHashCode();
    }

    private static bool InstancesEqual(
        IReadOnlyDictionary<Provider, string> left,
        IReadOnlyDictionary<Provider, string> right)
    {
        if (left.Count != right.Count) return false;
        foreach (var (key, value) in left)
        {
            if (!right.TryGetValue(key, out var otherValue)
                || !string.Equals(value, otherValue, StringComparison.Ordinal))
            {
                return false;
            }
        }
        return true;
    }
}

public sealed class T3Cache
{
    private static readonly string[] WindowOrder = ["session", "weekly", "monthly", "other"];

    public sealed class AuthInfo
    {
        [JsonPropertyName("status")]
        public string? Status { get; set; }

        [JsonPropertyName("type")]
        public string? Type { get; set; }
    }

    public sealed class UsageInfo
    {
        public sealed class WindowInfo
        {
            [JsonPropertyName("id")]
            public string? Id { get; set; }

            [JsonPropertyName("kind")]
            public string? Kind { get; set; }

            [JsonPropertyName("label")]
            public string? Label { get; set; }

            [JsonPropertyName("windowDurationMins")]
            public int? WindowDurationMins { get; set; }

            [JsonPropertyName("usedPercent")]
            public double? UsedPercent { get; set; }

            [JsonPropertyName("resetsAt")]
            public string? ResetsAt { get; set; }
        }

        [JsonPropertyName("checkedAt")]
        public string? CheckedAt { get; set; }

        [JsonPropertyName("windows")]
        public List<WindowInfo>? Windows { get; set; }
    }

    [JsonPropertyName("instanceId")]
    public string? InstanceId { get; set; }

    [JsonPropertyName("driver")]
    public string? Driver { get; set; }

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; }

    [JsonPropertyName("auth")]
    public AuthInfo? Auth { get; set; }

    [JsonPropertyName("usageLimits")]
    public UsageInfo? UsageLimits { get; set; }

    public Snapshot? ToSnapshot()
    {
        if (UsageLimits is null || UsageLimits.Windows is null)
            return null;

        var checkedAt = TextHelpers.ParseIso8601(UsageLimits.CheckedAt);
        if (checkedAt is null)
            return null;

        var limits = UsageLimits.Windows
            .Where(w => w is not null
                && w.Id is not null
                && w.Kind is not null
                && w.Label is not null
                && w.UsedPercent.HasValue
                && double.IsFinite(w.UsedPercent.Value))
            .OrderBy(w =>
            {
                var idx = Array.IndexOf(WindowOrder, w.Kind);
                return idx >= 0 ? idx : WindowOrder.Length;
            })
            .Select(w =>
            {
                var label = w.WindowDurationMins == 300 && w.Label == "Session"
                    ? "5-hour limit"
                    : w.Label!;
                var remaining = Math.Clamp(100.0 - w.UsedPercent!.Value, 0.0, 100.0);
                return new Limit(
                    w.Id!,
                    label,
                    remaining,
                    TextHelpers.ParseIso8601(w.ResetsAt));
            })
            .ToList();

        return limits.Count == 0 ? null : new Snapshot(checkedAt.Value, limits);
    }
}

public static class TextHelpers
{
    public static string? NonEmpty(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return value.Trim();
    }

    public static DateTimeOffset? ParseIso8601(string? value)
    {
        var trimmed = NonEmpty(value);
        if (trimmed is null) return null;

        if (DateTimeOffset.TryParse(
            trimmed,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind,
            out var parsed))
        {
            return parsed;
        }

        return null;
    }
}
