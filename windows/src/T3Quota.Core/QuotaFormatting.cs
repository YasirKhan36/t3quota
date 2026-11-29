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
            return limit.Remaining == 100.0 ? "Full quota available" : "Reset time unavailable";

        if (limit.Resets.Value <= now)
            return "Refresh to check reset";

        var tz = timeZone ?? TimeZoneInfo.Local;
        var effectiveCulture = culture ?? CultureInfo.CurrentCulture;
        var localReset = TimeZoneInfo.ConvertTime(limit.Resets.Value, tz);
        var localNow = TimeZoneInfo.ConvertTime(now, tz);

        var time = localReset.ToString("t", effectiveCulture);
        if (localReset.Date == localNow.Date)
            return $"Resets at {time}";

        return $"Resets {localReset.ToString("MMM d", effectiveCulture)} at {time}";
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
