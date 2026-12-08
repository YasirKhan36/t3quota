using System.Globalization;
using System.Text.Json;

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

    /// <summary>Gemini quota comes from running Antigravity; everything else can also come from T3's cache files.</summary>
    public static bool ReadsT3Cache(this Provider provider) => provider != Provider.Gemini;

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

/// <summary>How the flyout lays out providers. Stored by name, so values may be added but not renamed.</summary>
public enum QuotaViewMode
{
    /// <summary>A card per provider with a bar, percent, and reset time for each window.</summary>
    Cards,
    /// <summary>A square tile per window with the percent inside a ring gauge.</summary>
    Dashboard,
    /// <summary>One line per provider with up to three windows inline.</summary>
    Compact
}

public static class QuotaViewModeExtensions
{
    public static string ToStorageValue(this QuotaViewMode mode) => mode switch
    {
        QuotaViewMode.Compact => "compact",
        QuotaViewMode.Dashboard => "dashboard",
        _ => "cards"
    };

    public static bool TryParse(string? value, out QuotaViewMode mode)
    {
        switch (TextHelpers.NonEmpty(value)?.ToLowerInvariant())
        {
            case "cards":
                mode = QuotaViewMode.Cards;
                return true;
            case "compact":
                mode = QuotaViewMode.Compact;
                return true;
            case "dashboard":
                mode = QuotaViewMode.Dashboard;
                return true;
            default:
                mode = QuotaViewMode.Cards;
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
    /// <summary>True once the reset time has passed, so <see cref="Remaining"/> no longer describes the current window.</summary>
    public bool HasReset(DateTimeOffset now) => Resets.HasValue && Resets.Value <= now;

    /// <summary>What is left now. A window whose reset time has passed is full again, even before new numbers arrive.</summary>
    public double RemainingAt(DateTimeOffset now) => HasReset(now) ? 100.0 : Remaining;

    public string ResetLabel(DateTimeOffset? now = null) =>
        QuotaFormatting.FormatResetLabel(this, now ?? DateTimeOffset.Now);

    /// <summary>Concise window name for dashboard tiles: "5-hour", "Weekly", or "Opus" (from "Weekly (Opus)").</summary>
    public string Name => ParentheticalQualifier ?? (Label.EndsWith(" limit", StringComparison.Ordinal) ? Label[..^" limit".Length] : Label);

    /// <summary>A two-to-four character label for the compact view: "5h", "Wk", "Opus".</summary>
    public string ShortLabel
    {
        get
        {
            switch (Label)
            {
                case "5-hour limit": return "5h";
                case "Weekly" or "Weekly limit": return "Wk";
                case "Monthly": return "Mo";
                case "Session": return "Sess";
            }
            if (ParentheticalQualifier is { } qualifier) return qualifier;
            if (Label.EndsWith("-hour limit", StringComparison.Ordinal)) return Label.Replace("-hour limit", "h", StringComparison.Ordinal);
            if (Label.EndsWith("-day limit", StringComparison.Ordinal)) return Label.Replace("-day limit", "d", StringComparison.Ordinal);
            return Label.Length <= 4 ? Label : Label[..4];
        }
    }

    private string? ParentheticalQualifier
    {
        get
        {
            var open = Label.IndexOf('(');
            var close = Label.LastIndexOf(')');
            if (open < 0 || close <= open) return null;
            var inside = Label[(open + 1)..close].Trim();
            return inside.Length == 0 ? null : inside;
        }
    }
}

public sealed record Snapshot(
    DateTimeOffset Checked,
    IReadOnlyList<Limit> Limits)
{
    public double? LowestRemaining(DateTimeOffset now) =>
        Limits.Count == 0 ? null : Limits.Min(l => l.RemainingAt(now));

    // Records compare lists by reference; compare their contents so unchanged numbers don't count as an update.
    public bool Equals(Snapshot? other) =>
        other is not null && Checked == other.Checked && Limits.SequenceEqual(other.Limits);

    public override int GetHashCode() => HashCode.Combine(Checked, Limits.Count);
}

/// <summary>How old a snapshot is allowed to get before the UI says so.</summary>
public static class Staleness
{
    public static readonly TimeSpan Threshold = TimeSpan.FromMinutes(15);

    public static bool IsStale(Snapshot snapshot, DateTimeOffset now) => now - snapshot.Checked > Threshold;
}

/// <summary>Where a provider's numbers came from.</summary>
public enum QuotaSource
{
    /// <summary>Asked the provider directly.</summary>
    Live,
    /// <summary>Read from the file T3 Code last wrote.</summary>
    T3Cache
}

public static class QuotaSourceExtensions
{
    public static string Description(this QuotaSource source) => source switch
    {
        QuotaSource.Live => "Checked with the provider directly",
        _ => "Read from T3 Code"
    };

    /// <summary>Concise source label for tooltips where "Checked ..." is already shown.</summary>
    public static string ShortName(this QuotaSource source) => source switch
    {
        QuotaSource.Live => "Direct",
        _ => "T3 Code"
    };
}

public sealed class LimitsUnavailableException(string message) : Exception(message);

public sealed class WidgetSettings : IEquatable<WidgetSettings>
{
    public string? T3Home { get; set; }
    public Dictionary<Provider, string> Instances { get; set; } = [];
    public HashSet<Provider> HiddenProviders { get; set; } = [];
    public AppearancePreference Appearance { get; set; } = AppearancePreference.System;
    public bool MonochromeAccent { get; set; }
    /// <summary>Ask providers for quota directly (Claude Code's sign-in, the Codex CLI) instead of only reading T3's cache.</summary>
    public bool CheckProvidersDirectly { get; set; } = true;
    public bool CheckForUpdatesAutomatically { get; set; } = true;
    public QuotaViewMode ViewMode { get; set; } = QuotaViewMode.Cards;

    public WidgetSettings Clone() => new()
    {
        T3Home = T3Home,
        Instances = new Dictionary<Provider, string>(Instances),
        HiddenProviders = [.. HiddenProviders],
        Appearance = Appearance,
        MonochromeAccent = MonochromeAccent,
        CheckProvidersDirectly = CheckProvidersDirectly,
        CheckForUpdatesAutomatically = CheckForUpdatesAutomatically,
        ViewMode = ViewMode
    };

    public bool RequiresQuotaRefresh(WidgetSettings previous)
    {
        ArgumentNullException.ThrowIfNull(previous);
        return !string.Equals(T3Home, previous.T3Home, StringComparison.Ordinal)
            || !InstancesEqual(Instances, previous.Instances)
            || !HiddenProviders.SetEquals(previous.HiddenProviders)
            || CheckProvidersDirectly != previous.CheckProvidersDirectly;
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
            && MonochromeAccent == other.MonochromeAccent
            && CheckProvidersDirectly == other.CheckProvidersDirectly
            && CheckForUpdatesAutomatically == other.CheckForUpdatesAutomatically
            && ViewMode == other.ViewMode;
    }

    public override bool Equals(object? obj) => Equals(obj as WidgetSettings);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(T3Home, StringComparer.Ordinal);
        hash.Add(Appearance);
        hash.Add(MonochromeAccent);
        hash.Add(CheckProvidersDirectly);
        hash.Add(CheckForUpdatesAutomatically);
        hash.Add(ViewMode);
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

/// <summary>
/// One file in <c>~/.t3/caches</c>. Parsed field by field so a renamed or malformed field degrades one
/// window or one provider instead of silently discarding the whole file.
/// </summary>
public sealed class T3Cache
{
    private static readonly string[] WindowOrder = ["session", "weekly", "monthly", "other"];

    public sealed class AuthInfo
    {
        public string? Status { get; init; }
        public string? Type { get; init; }
    }

    public sealed class WindowInfo
    {
        public string? Id { get; init; }
        public string? Kind { get; init; }
        public string? Label { get; init; }
        public int? WindowDurationMins { get; init; }
        public double UsedPercent { get; init; }
        public string? ResetsAt { get; init; }
    }

    public sealed class UsageInfo
    {
        public string? CheckedAt { get; init; }
        public IReadOnlyList<WindowInfo> Windows { get; init; } = [];
        public string? UnavailableMessage { get; init; }
    }

    public string? InstanceId { get; init; }
    public string? Driver { get; init; }
    public bool Enabled { get; init; }
    public AuthInfo? Auth { get; init; }
    public UsageInfo? UsageLimits { get; init; }

    public bool IsSignedIn => Enabled && string.Equals(Auth?.Status, "authenticated", StringComparison.Ordinal);

    /// <summary>The reason T3 gives when it cannot report quota for this instance, if any.</summary>
    public string? UnavailableMessage => TextHelpers.NonEmpty(UsageLimits?.UnavailableMessage);

    /// <summary>Parses one cache file. Returns null when the file has no instance id or driver.</summary>
    public static T3Cache? Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;
        var instanceId = Json.String(root, "instanceId");
        var driver = Json.String(root, "driver");
        if (string.IsNullOrEmpty(instanceId) || string.IsNullOrEmpty(driver)) return null;

        AuthInfo? auth = null;
        if (root.TryGetProperty("auth", out var authElement) && authElement.ValueKind == JsonValueKind.Object)
            auth = new AuthInfo { Status = Json.String(authElement, "status"), Type = Json.String(authElement, "type") };

        UsageInfo? usage = null;
        if (root.TryGetProperty("usageLimits", out var usageElement) && usageElement.ValueKind == JsonValueKind.Object)
        {
            var windows = new List<WindowInfo>();
            if (usageElement.TryGetProperty("windows", out var windowsElement) && windowsElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var window in windowsElement.EnumerateArray())
                {
                    if (window.ValueKind != JsonValueKind.Object) continue;
                    var used = Json.Number(window, "usedPercent");
                    if (used is null || !double.IsFinite(used.Value)) continue;
                    windows.Add(new WindowInfo
                    {
                        Id = Json.String(window, "id"),
                        Kind = Json.String(window, "kind"),
                        Label = Json.String(window, "label"),
                        WindowDurationMins = Json.Number(window, "windowDurationMins") is { } mins ? (int)mins : null,
                        UsedPercent = used.Value,
                        ResetsAt = Json.String(window, "resetsAt")
                    });
                }
            }
            string? unavailable = null;
            if (usageElement.TryGetProperty("unavailable", out var unavailableElement) && unavailableElement.ValueKind == JsonValueKind.Object)
                unavailable = Json.String(unavailableElement, "message");
            usage = new UsageInfo { CheckedAt = Json.String(usageElement, "checkedAt"), Windows = windows, UnavailableMessage = unavailable };
        }

        return new T3Cache
        {
            InstanceId = instanceId,
            Driver = driver,
            Enabled = root.TryGetProperty("enabled", out var enabled) && enabled.ValueKind == JsonValueKind.True,
            Auth = auth,
            UsageLimits = usage
        };
    }

    public Snapshot? ToSnapshot()
    {
        if (UsageLimits is null)
            return null;

        var checkedAt = TextHelpers.ParseIso8601(UsageLimits.CheckedAt);
        if (checkedAt is null)
            return null;

        int Rank(string? kind)
        {
            var idx = Array.IndexOf(WindowOrder, kind ?? "other");
            return idx >= 0 ? idx : WindowOrder.Length;
        }

        var limits = UsageLimits.Windows
            .Select((w, index) => (w, index))
            .OrderBy(pair => Rank(pair.w.Kind))
            .ThenBy(pair => pair.index)
            .Select(pair => new Limit(
                pair.w.Id ?? pair.w.Kind ?? $"window-{pair.index}",
                LabelFor(pair.w),
                Math.Clamp(100.0 - pair.w.UsedPercent, 0.0, 100.0),
                TextHelpers.ParseIso8601(pair.w.ResetsAt)))
            .ToList();

        return limits.Count == 0 ? null : new Snapshot(checkedAt.Value, limits);
    }

    private static string LabelFor(WindowInfo window)
    {
        if (window.WindowDurationMins == 300 && (window.Label is null || window.Label == "Session"))
            return "5-hour limit";
        if (TextHelpers.NonEmpty(window.Label) is { } label)
            return label;
        return window.Kind switch
        {
            "session" => "Session",
            "weekly" => "Weekly",
            "monthly" => "Monthly",
            _ => "Limit"
        };
    }
}

/// <summary>Lenient readers for JSON fields that may be missing or of the wrong type.</summary>
public static class Json
{
    public static string? String(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    public static double? Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)
            ? number
            : null;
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
