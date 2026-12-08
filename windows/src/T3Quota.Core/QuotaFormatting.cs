using System.Globalization;

namespace T3Quota.Core;

public static class QuotaFormatting
{
    public const double LowQuotaThreshold = 15.0;

    public static bool IsLowQuota(double remaining) => remaining < LowQuotaThreshold;

    public static GaugeLevel GetGaugeLevel(double? lowestRemaining)
    {
        if (!lowestRemaining.HasValue)
            return GaugeLevel.Level67;

        return lowestRemaining.Value switch
        {
            >= 80.0 => GaugeLevel.Level100,
            >= 50.0 => GaugeLevel.Level67,
            >= 15.0 => GaugeLevel.Level33,
            _ => GaugeLevel.Level0
        };
    }

    public static string FormatPercent(double remaining, CultureInfo? culture = null)
    {
        var clamped = Math.Clamp(remaining, 0.0, 100.0);
        var rounded = Math.Round(clamped, 1, MidpointRounding.AwayFromZero);
        return rounded.ToString("0.#", culture ?? CultureInfo.CurrentCulture) + "%";
    }

    /// <summary>The percent without decimals, for the compact view and dashboard.</summary>
    public static string FormatWholePercent(double remaining, CultureInfo? culture = null)
    {
        var rounded = Math.Round(Math.Clamp(remaining, 0.0, 100.0), MidpointRounding.AwayFromZero);
        return rounded.ToString("0", culture ?? CultureInfo.CurrentCulture) + "%";
    }

    public static string FormatStatusTooltip(double? lowestRemaining, CultureInfo? culture = null)
    {
        if (!lowestRemaining.HasValue)
            return "t3quota";

        var clamped = Math.Clamp(lowestRemaining.Value, 0.0, 100.0);
        var rounded = Math.Round(clamped, 0, MidpointRounding.AwayFromZero);
        return $"t3quota: lowest {rounded.ToString("0", culture ?? CultureInfo.CurrentCulture)}% remaining";
    }

    public static string FormatResetLabel(
        Limit limit,
        DateTimeOffset now,
        TimeZoneInfo? timeZone = null,
        CultureInfo? culture = null)
    {
        if (!limit.Resets.HasValue)
            return "Reset time unavailable";

        var tz = timeZone ?? TimeZoneInfo.Local;
        var effectiveCulture = culture ?? CultureInfo.CurrentCulture;
        var localReset = TimeZoneInfo.ConvertTime(limit.Resets.Value, tz);
        var localNow = TimeZoneInfo.ConvertTime(now, tz);

        var time = localReset.ToString("t", effectiveCulture);
        if (limit.Resets.Value <= now)
            return $"Reset at {time} · waiting for new numbers";
        if (localReset.Date == localNow.Date)
            return $"Resets at {time}";

        return $"Resets {localReset.ToString("MMM d", effectiveCulture)} at {time}";
    }

    /// <summary>A dashboard countdown in whole minutes, hours and minutes, or days and hours.
    /// Rounds down, omits a zero trailing unit, and shows at least one minute until the reset.</summary>
    public static string FormatShortResetLabel(Limit limit, DateTimeOffset now)
    {
        if (!limit.Resets.HasValue) return "Reset unknown";
        var seconds = (limit.Resets.Value - now).TotalSeconds;
        if (seconds <= 0) return "Reset";
        var totalMinutes = Math.Max(1, (long)Math.Floor(seconds / 60));
        if (totalMinutes < 60) return $"Resets in {totalMinutes}m";

        var totalHours = totalMinutes / 60;
        if (totalHours < 24)
        {
            var minutes = totalMinutes % 60;
            return minutes == 0 ? $"Resets in {totalHours}h" : $"Resets in {totalHours}h {minutes}m";
        }

        var days = totalHours / 24;
        var hours = totalHours % 24;
        return hours == 0 ? $"Resets in {days}d" : $"Resets in {days}d {hours}h";
    }

    /// <summary>"Checked just now", "Checked 7 min ago", "Checked 3 hr ago", then the clock time.</summary>
    public static string FormatAgeLabel(
        DateTimeOffset checkedAt,
        DateTimeOffset now,
        TimeZoneInfo? timeZone = null,
        CultureInfo? culture = null)
    {
        var seconds = Math.Max(0, (now - checkedAt).TotalSeconds);
        if (seconds < 60) return "Checked just now";
        if (seconds < 3600) return $"Checked {(int)(seconds / 60)} min ago";
        if (seconds < 12 * 3600) return $"Checked {(int)(seconds / 3600)} hr ago";
        return FormatCheckedLabel(checkedAt, now, timeZone, culture);
    }

    /// <summary>Quiet per-provider age for the dashboard: omitted under a minute so fresh providers stay uncluttered.</summary>
    public static string? FormatShortAgeLabel(DateTimeOffset checkedAt, DateTimeOffset now)
    {
        var seconds = Math.Max(0, (now - checkedAt).TotalSeconds);
        if (seconds < 60) return null;
        if (seconds < 3600) return $"{(int)(seconds / 60)}m";
        if (seconds < 86400) return $"{(int)(seconds / 3600)}h";
        return $"{(int)(seconds / 86400)}d";
    }

    public static string FormatCheckedLabel(
        DateTimeOffset checkedAt,
        DateTimeOffset now,
        TimeZoneInfo? timeZone = null,
        CultureInfo? culture = null)
    {
        var tz = timeZone ?? TimeZoneInfo.Local;
        var effectiveCulture = culture ?? CultureInfo.CurrentCulture;
        var localChecked = TimeZoneInfo.ConvertTime(checkedAt, tz);
        var localNow = TimeZoneInfo.ConvertTime(now, tz);

        if (localChecked.Date == localNow.Date)
            return $"Checked {localChecked.ToString("t", effectiveCulture)}";

        return $"Checked {localChecked.ToString("MMM d", effectiveCulture)}, {localChecked.ToString("t", effectiveCulture)}";
    }

    public static string AbbreviateHomePath(string path, string? userProfile = null)
    {
        var home = userProfile ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrEmpty(home))
            return path;

        var normalizedHome = home.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (string.Equals(path, normalizedHome, comparison))
            return "~";

        if (path.StartsWith(normalizedHome + Path.DirectorySeparatorChar, comparison)
            || path.StartsWith(normalizedHome + Path.AltDirectorySeparatorChar, comparison))
        {
            return "~" + path[normalizedHome.Length..];
        }

        return path;
    }
}
