using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using T3Quota.Core;

namespace T3Quota.App;

public sealed class QuotaBarWidthConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length < 2
            || values[0] is not double trackWidth
            || values[1] is not double fraction
            || double.IsNaN(trackWidth)
            || trackWidth <= 0
            || fraction <= 0)
        {
            return 0.0;
        }

        var clamped = Math.Clamp(fraction, 0.0, 1.0);
        return Math.Min(trackWidth, Math.Max(5.0, trackWidth * clamped));
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Draws the filled part of a ring gauge: an arc clockwise from twelve o'clock, sized to sit on a
/// track ellipse of the same <see cref="Diameter"/> and <see cref="Thickness"/>.</summary>
public sealed class QuotaRingArcConverter : IValueConverter
{
    public double Diameter { get; set; } = 52;
    public double Thickness { get; set; } = 5;

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not double fraction || double.IsNaN(fraction) || fraction <= 0) return Geometry.Empty;

        var radius = (Diameter - Thickness) / 2;
        var center = new Point(Diameter / 2, Diameter / 2);
        if (fraction >= 1) return new EllipseGeometry(center, radius, radius);

        var angle = 2 * Math.PI * fraction;
        var start = new Point(center.X, center.Y - radius);
        var end = new Point(center.X + radius * Math.Sin(angle), center.Y - radius * Math.Cos(angle));
        var figure = new PathFigure { StartPoint = start, IsClosed = false };
        figure.Segments.Add(new ArcSegment(end, new Size(radius, radius), 0, fraction > 0.5, SweepDirection.Clockwise, true));
        var geometry = new PathGeometry([figure]);
        geometry.Freeze();
        return geometry;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class LimitRowItem
{
    public string Label { get; init; } = string.Empty;
    public string PercentText { get; init; } = string.Empty;
    /// <summary>The percent without decimals, for the dashboard tile.</summary>
    public string WholePercentText { get; init; } = string.Empty;
    public string ResetText { get; init; } = string.Empty;
    public double Fraction { get; init; }
    public bool IsLow { get; init; }
    public bool UseWarningColor { get; init; }
    public string Tooltip => $"{Label}: {PercentText} left · {ResetText}";
}

public sealed class ProviderCardItem
{
    public Provider Provider { get; init; }
    public string Name { get; init; } = string.Empty;
    public Brush DotBrush { get; init; } = Brushes.Gray;
    public string? CheckedText { get; init; }
    public string? CheckedTooltip { get; init; }
    public bool HasCheckedText => !string.IsNullOrEmpty(CheckedText);
    /// <summary>Numbers older than the stale threshold: the age turns orange and the bars fade.</summary>
    public bool IsStale { get; init; }
    public bool UseStaleWarningColor { get; init; }
    public double LimitsOpacity => IsStale ? 0.6 : 1.0;
    public bool IsRefreshingWithData { get; init; }
    public IReadOnlyList<LimitRowItem> Limits { get; init; } = Array.Empty<LimitRowItem>();
    public bool HasLimits => Limits.Count > 0;
    /// <summary>What to say under the limits: a failed check, then old numbers.</summary>
    public string? ErrorText { get; init; }
    public bool HasError => !string.IsNullOrEmpty(ErrorText);
    /// <summary>The dashboard has no room under its tiles, so it shows the note only in place of them.</summary>
    public bool HasErrorWithoutLimits => HasError && !HasLimits;
    public bool IsLoading => !HasError && !HasLimits;
    /// <summary>A failed check or old numbers, flagged with an icon where there is no room for the note.</summary>
    public bool ShowAttention { get; init; }
    public string AttentionGlyph { get; init; } = "\uE7BA";
    /// <summary>The dashboard header's tooltip: the note if there is one, otherwise where the numbers came from.</summary>
    public string? HeaderTooltip => ErrorText ?? CheckedTooltip;
}

public sealed class CompactChipItem
{
    public string Label { get; init; } = string.Empty;
    public string PercentText { get; init; } = string.Empty;
    public bool UseWarningColor { get; init; }
}

/// <summary>One line of the compact view: no bars, up to three windows inline, details in the tooltip.</summary>
public sealed class CompactRowItem
{
    public string Name { get; init; } = string.Empty;
    public Brush DotBrush { get; init; } = Brushes.Gray;
    public IReadOnlyList<CompactChipItem> Chips { get; init; } = Array.Empty<CompactChipItem>();
    public bool HasChips => Chips.Count > 0;
    public double ChipsOpacity { get; init; } = 1.0;
    public string? MessageText { get; init; }
    public bool HasMessage => !HasChips && !string.IsNullOrEmpty(MessageText);
    public bool ShowAttention { get; init; }
    public bool UseStaleWarningColor { get; init; }
    public string AttentionGlyph { get; init; } = "\uE7BA";
    public bool IsSeparatorVisible { get; init; } = true;
    public string Tooltip { get; init; } = string.Empty;
}

/// <summary>Adapts <see cref="QuotaStore"/> state into bindable items. Every member runs on the UI thread.</summary>
internal sealed class QuotaViewModel : INotifyPropertyChanged, IDisposable
{
    /// <summary>Up to this many detailed cards show in full; more scroll.</summary>
    public const int UnscrolledCardLimit = 3;
    private const int MaxInlineChips = 3;

    private readonly QuotaStore _store;
    private readonly ThemeManager _themeManager;
    private readonly System.Windows.Threading.Dispatcher _dispatcher;
    private IReadOnlyDictionary<Provider, ProviderStatus>? _previewStatuses;
    private IReadOnlyList<Provider>? _previewProviders;
    private bool? _previewMonochromeAccent;
    private bool _isRefreshing;

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? StatusUpdated;

    public ObservableCollection<ProviderCardItem> Cards { get; } = [];
    public ObservableCollection<CompactRowItem> CompactRows { get; } = [];

    public QuotaViewModel(QuotaStore store, ThemeManager themeManager)
    {
        _store = store;
        _themeManager = themeManager;
        _dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        _store.Changed += OnStoreChanged;
        Rebuild();
    }

    public QuotaStore Store => _store;
    public WidgetSettings Settings => _store.Settings;
    public IReadOnlyList<Provider> VisibleProviders => _previewProviders ?? _store.VisibleProviders;
    public bool MonochromeAccent => _previewMonochromeAccent ?? _store.Settings.MonochromeAccent;

    public bool IsRefreshing
    {
        get => _isRefreshing;
        private set
        {
            if (_isRefreshing == value) return;
            _isRefreshing = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(RefreshTooltip));
        }
    }

    public string RefreshTooltip => IsRefreshing
        ? "Refreshing quota... Click again to check once more when it finishes."
        : "Refresh quota";

    public bool HasVisibleProviders => VisibleProviders.Count > 0;
    public QuotaViewMode ViewMode => _store.Settings.ViewMode;
    public bool IsCompact => ViewMode == QuotaViewMode.Compact;
    public bool IsDashboard => ViewMode == QuotaViewMode.Dashboard;
    private bool FitsUnscrolled => VisibleProviders.Count <= UnscrolledCardLimit;
    public bool ShowCompact => HasVisibleProviders && IsCompact;
    public bool ShowCardsUnscrolled => HasVisibleProviders && ViewMode == QuotaViewMode.Cards && FitsUnscrolled;
    public bool ShowCardsScrolled => HasVisibleProviders && ViewMode == QuotaViewMode.Cards && !FitsUnscrolled;
    public bool ShowDashboardUnscrolled => HasVisibleProviders && IsDashboard && FitsUnscrolled;
    public bool ShowDashboardScrolled => HasVisibleProviders && IsDashboard && !FitsUnscrolled;
    public string CompactToggleTooltip => IsCompact ? "Show details" : "Show compact view";
    public string DashboardToggleTooltip => IsDashboard ? "Show details" : "Show dashboard view";

    private IReadOnlyDictionary<Provider, ProviderStatus> Statuses => _previewStatuses ?? _store.Statuses;
    private DateTimeOffset Now => _previewStatuses is null ? _store.Now : DateTimeOffset.Now;

    public double? LowestRemainingQuota
    {
        get
        {
            var now = Now;
            return VisibleProviders
                .Select(p => Statuses.TryGetValue(p, out var s) ? s.Snapshot?.LowestRemaining(now) : null)
                .Where(v => v.HasValue)
                .Min();
        }
    }

    public GaugeLevel GaugeLevel => QuotaFormatting.GetGaugeLevel(LowestRemainingQuota);

    public bool IsLowestQuotaLow =>
        LowestRemainingQuota.HasValue && QuotaFormatting.IsLowQuota(LowestRemainingQuota.Value);

    public string StatusTooltip => QuotaFormatting.FormatStatusTooltip(LowestRemainingQuota);

    public void Refresh() => _store.Refresh();
    public void ToggleViewMode(QuotaViewMode mode) => _store.ToggleViewMode(mode);
    public bool Apply(WidgetSettings settings) => _store.Apply(settings);

    public void SetAppearancePreview(bool monochromeAccent)
    {
        _previewMonochromeAccent = monochromeAccent;
        Rebuild();
    }

    public void ClearAppearancePreview()
    {
        if (!_previewMonochromeAccent.HasValue) return;
        _previewMonochromeAccent = null;
        Rebuild();
    }

    public void OnThemeUpdated() => Rebuild();

    /// <summary>Shows fixed sample data instead of the store's, for screenshots.</summary>
    internal void LoadSampleStatusesForPreview(
        IReadOnlyList<Provider> providers,
        IReadOnlyDictionary<Provider, ProviderStatus> statuses)
    {
        _previewProviders = providers;
        _previewStatuses = statuses;
        Rebuild();
    }

    private void OnStoreChanged()
    {
        if (_dispatcher.CheckAccess()) Rebuild();
        else _dispatcher.BeginInvoke(Rebuild);
    }

    private void Rebuild()
    {
        var now = Now;
        var monochrome = MonochromeAccent;
        var isDark = _themeManager.IsDark;
        var statuses = Statuses;
        var providers = VisibleProviders;

        Cards.Clear();
        CompactRows.Clear();
        for (var index = 0; index < providers.Count; index++)
        {
            var provider = providers[index];
            statuses.TryGetValue(provider, out var status);
            var snapshot = status?.Snapshot;
            var isStale = snapshot is not null && Staleness.IsStale(snapshot, now);

            var dotBrush = new SolidColorBrush(ThemeManager.GetProviderColor(provider, monochrome, isDark));
            dotBrush.Freeze();
            var showAttention = snapshot is not null && (isStale || status?.Problem is not null);
            // Segoe Fluent Icons / MDL2 Assets: Warning, Clock.
            var attentionGlyph = status?.Problem is not null ? "\uE7BA" : "\uE823";

            IReadOnlyList<LimitRowItem> limitRows = snapshot is null
                ? Array.Empty<LimitRowItem>()
                : snapshot.Limits.Select(limit =>
                {
                    var remaining = limit.RemainingAt(now);
                    var isLow = QuotaFormatting.IsLowQuota(remaining);
                    return new LimitRowItem
                    {
                        Label = limit.Label,
                        PercentText = QuotaFormatting.FormatPercent(remaining),
                        WholePercentText = QuotaFormatting.FormatWholePercent(remaining),
                        ResetText = QuotaFormatting.FormatResetLabel(limit, now),
                        Fraction = Math.Clamp(remaining / 100.0, 0.0, 1.0),
                        IsLow = isLow,
                        UseWarningColor = isLow && !monochrome
                    };
                }).ToList();

            Cards.Add(new ProviderCardItem
            {
                Provider = provider,
                Name = provider.DisplayName(),
                DotBrush = dotBrush,
                CheckedText = snapshot is null ? null : QuotaFormatting.FormatAgeLabel(snapshot.Checked, now),
                CheckedTooltip = snapshot is null || status?.Source is null
                    ? null
                    : $"{status.Source.Value.Description()} · {QuotaFormatting.FormatCheckedLabel(snapshot.Checked, now)}",
                IsStale = isStale,
                UseStaleWarningColor = isStale && !monochrome,
                IsRefreshingWithData = status?.IsLoading == true && snapshot is not null,
                Limits = limitRows,
                ErrorText = NoteFor(status, isStale),
                ShowAttention = showAttention,
                AttentionGlyph = attentionGlyph
            });

            CompactRows.Add(new CompactRowItem
            {
                Name = provider.DisplayName(),
                DotBrush = dotBrush,
                Chips = snapshot is null
                    ? Array.Empty<CompactChipItem>()
                    : snapshot.Limits.Take(MaxInlineChips).Zip(limitRows, (limit, row) => new CompactChipItem
                    {
                        Label = limit.ShortLabel,
                        PercentText = row.WholePercentText,
                        UseWarningColor = row.UseWarningColor
                    }).ToList(),
                ChipsOpacity = isStale ? 0.6 : 1.0,
                MessageText = status?.Problem ?? (snapshot is null ? "Checking..." : null),
                ShowAttention = showAttention,
                UseStaleWarningColor = isStale && !monochrome,
                AttentionGlyph = attentionGlyph,
                IsSeparatorVisible = index < providers.Count - 1,
                Tooltip = CompactTooltip(status, now)
            });
        }

        IsRefreshing = _previewStatuses is null && _store.IsRefreshing;
        OnPropertyChanged(nameof(HasVisibleProviders));
        OnPropertyChanged(nameof(ViewMode));
        OnPropertyChanged(nameof(IsCompact));
        OnPropertyChanged(nameof(IsDashboard));
        OnPropertyChanged(nameof(ShowCompact));
        OnPropertyChanged(nameof(ShowCardsUnscrolled));
        OnPropertyChanged(nameof(ShowCardsScrolled));
        OnPropertyChanged(nameof(ShowDashboardUnscrolled));
        OnPropertyChanged(nameof(ShowDashboardScrolled));
        OnPropertyChanged(nameof(CompactToggleTooltip));
        OnPropertyChanged(nameof(DashboardToggleTooltip));
        OnPropertyChanged(nameof(GaugeLevel));
        OnPropertyChanged(nameof(StatusTooltip));
        StatusUpdated?.Invoke();
    }

    /// <summary>What to say under the limits, in priority order: a failed check, then old numbers.</summary>
    private static string? NoteFor(ProviderStatus? status, bool isStale)
    {
        if (status?.Problem is { } problem)
        {
            if (status.Snapshot is null) return problem;
            return status.Source == QuotaSource.T3Cache
                ? $"{problem} Showing T3 Code's numbers instead."
                : $"{problem} Showing the last numbers t3quota saw.";
        }
        if (!isStale) return null;
        return status?.Source == QuotaSource.T3Cache
            ? "T3 Code hasn't updated these numbers recently. Open T3 Code to refresh them."
            : "These numbers may be out of date. Try refreshing.";
    }

    private static string CompactTooltip(ProviderStatus? status, DateTimeOffset now)
    {
        var lines = new List<string>();
        if (status?.Snapshot is { } snapshot)
        {
            foreach (var limit in snapshot.Limits)
                lines.Add($"{limit.Label}: {QuotaFormatting.FormatPercent(limit.RemainingAt(now))} left · {QuotaFormatting.FormatResetLabel(limit, now)}");
            lines.Add($"{QuotaFormatting.FormatAgeLabel(snapshot.Checked, now)} · {status.Source?.Description()}");
        }
        if (status?.Problem is { } problem) lines.Add(problem);
        return string.Join(Environment.NewLine, lines);
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    public void Dispose()
    {
        _store.Changed -= OnStoreChanged;
    }
}
