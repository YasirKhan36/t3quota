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
/// track ellipse of the same diameter and stroke thickness.</summary>
public sealed class QuotaRingArcConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length < 3
            || values[0] is not double fraction
            || values[1] is not double diameter
            || values[2] is not double thickness
            || double.IsNaN(fraction)
            || diameter <= thickness
            || fraction <= 0)
        {
            return Geometry.Empty;
        }

        var radius = (diameter - thickness) / 2;
        var center = new Point(diameter / 2, diameter / 2);
        // Treat a hair under full as full: an arc whose ends coincide draws nothing.
        if (fraction >= 0.9995)
        {
            var full = new EllipseGeometry(center, radius, radius);
            full.Freeze();
            return full;
        }

        var angle = 2 * Math.PI * fraction;
        var start = new Point(center.X, center.Y - radius);
        var end = new Point(center.X + radius * Math.Sin(angle), center.Y - radius * Math.Cos(angle));
        var figure = new PathFigure { StartPoint = start, IsClosed = false };
        figure.Segments.Add(new ArcSegment(end, new Size(radius, radius), 0, fraction > 0.5, SweepDirection.Clockwise, true));
        var geometry = new PathGeometry([figure]);
        geometry.Freeze();
        return geometry;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class LimitRowItem
{
    public string Label { get; init; } = string.Empty;
    /// <summary>Concise window name for dashboard tiles: "5-hour", "Weekly", "Opus".</summary>
    public string Name { get; init; } = string.Empty;
    public string PercentText { get; init; } = string.Empty;
    /// <summary>Whole percent for the dashboard ring ("100%", "76%").</summary>
    public string WholePercentText { get; init; } = string.Empty;
    public double TileWidth { get; init; } = 88;
    public double TileHeight { get; init; } = 88;
    public double RingDiameter { get; init; } = 48;
    public double RingStroke { get; init; } = 3.5;
    public double PercentFontSize { get; init; } = 12.2;
    public double LabelFontSize { get; init; } = 10.5;
    public double ResetFontSize { get; init; } = 8.5;
    public Thickness TileMargin { get; init; } = new(8, 0, 0, 0);
    public string ShortResetText { get; init; } = string.Empty;
    public string ResetText { get; init; } = string.Empty;
    public double Fraction { get; init; }
    public bool IsLow { get; init; }
    public bool UseWarningColor { get; init; }
    public string Tooltip => $"{Name} · {WholePercentText} · {ResetText}";
    public string AccessibleName => $"{Label}, {WholePercentText.TrimEnd('%')} percent left{(IsLow ? ", low" : string.Empty)}, {ResetText}";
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
    public bool IsLoading => !HasError && !HasLimits;
}

/// <summary>One horizontal provider row of the dashboard: identity and per-provider freshness on the left,
/// uniform ring-gauge tiles (88×88, or 71×80 when any provider has three or more limits) aligned on the right.</summary>
public sealed class DashboardRowItem
{
    public string Name { get; init; } = string.Empty;
    public Brush DotBrush { get; init; } = Brushes.Gray;
    public IReadOnlyList<IReadOnlyList<LimitRowItem>> LimitRows { get; init; } = Array.Empty<IReadOnlyList<LimitRowItem>>();
    public bool HasLimits => LimitRows.Count > 0;
    public double LimitsOpacity { get; init; } = 1.0;
    public bool IsRefreshingWithData { get; init; }
    public bool IsLoadingWithoutData { get; init; }
    public bool IsStale { get; init; }
    public bool UseStaleWarningColor { get; init; }
    public bool ShowProblemBadge { get; init; }
    public string? AgeText { get; init; }
    public bool HasAge => !string.IsNullOrEmpty(AgeText);
    public bool HasSubline => IsRefreshingWithData || IsStale || HasAge || ShowProblemBadge;
    public string? HeaderTooltip { get; init; }
    public string? MessageText { get; init; }
    public bool HasMessage => !HasLimits && !string.IsNullOrEmpty(MessageText);
    public Thickness TileRowsOuterMargin { get; init; } = new(0, -8, 0, 0);
    public Thickness TileRowMargin { get; init; } = new(0, 8, 0, 0);
    public bool IsSeparatorVisible { get; init; } = true;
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
    public bool IsLoading { get; init; }
    public bool ShowAttention { get; init; }
    public bool UseStaleWarningColor { get; init; }
    public string AttentionGlyph { get; init; } = "\uE7BA";
    public CornerRadius RowCornerRadius { get; init; }
    public bool IsSeparatorVisible { get; init; } = true;
    public string Tooltip { get; init; } = string.Empty;
    public string AccessibleName => HasChips
        ? $"{Name}, {string.Join(", ", Chips.Select(c => $"{c.Label} {c.PercentText}"))}"
        : $"{Name}, {MessageText ?? "Checking"}";
}

/// <summary>Adapts <see cref="QuotaStore"/> state into bindable items. Every member runs on the UI thread.</summary>
internal sealed class QuotaViewModel : INotifyPropertyChanged, IDisposable
{
    /// <summary>Up to this many detailed cards show in full; more scroll.</summary>
    public const int UnscrolledCardLimit = 3;
    private const int MaxInlineChips = 3;
    private const int MaxDashboardTilesPerRow = 3;

    private readonly QuotaStore _store;
    private readonly ThemeManager _themeManager;
    private readonly System.Windows.Threading.Dispatcher _dispatcher;
    private IReadOnlyDictionary<Provider, ProviderStatus>? _previewStatuses;
    private IReadOnlyList<Provider>? _previewProviders;
    private bool? _previewMonochromeAccent;
    private bool _isRefreshing;
    private string? _pendingUpdateVersion;

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? StatusUpdated;

    public ObservableCollection<ProviderCardItem> Cards { get; } = [];
    public ObservableCollection<CompactRowItem> CompactRows { get; } = [];
    public ObservableCollection<DashboardRowItem> DashboardRows { get; } = [];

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

    /// <summary>A newer release found by an update check, flagged with a dot on the options button.</summary>
    public string? PendingUpdateVersion
    {
        get => _pendingUpdateVersion;
        set
        {
            if (_pendingUpdateVersion == value) return;
            _pendingUpdateVersion = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasPendingUpdate));
            OnPropertyChanged(nameof(UpdateMenuTitle));
            OnPropertyChanged(nameof(OptionsLabel));
        }
    }

    public string OptionsLabel => _pendingUpdateVersion is { } version
        ? $"Widget options (update {version} available)"
        : "Widget options";

    public bool HasPendingUpdate => _pendingUpdateVersion is not null;
    public string UpdateMenuTitle => _pendingUpdateVersion is { } version
        ? $"Install Update ({version})..."
        : "Check for Updates...";

    public bool HasVisibleProviders => VisibleProviders.Count > 0;
    public QuotaViewMode ViewMode => _store.Settings.ViewMode;
    public bool IsCards => ViewMode == QuotaViewMode.Cards;
    public bool IsCompact => ViewMode == QuotaViewMode.Compact;
    public bool IsDashboard => ViewMode == QuotaViewMode.Dashboard;
    public bool ShowCompact => HasVisibleProviders && IsCompact;
    public bool ShowDashboard => HasVisibleProviders && IsDashboard;
    public bool ShowCardsUnscrolled => HasVisibleProviders && IsCards && VisibleProviders.Count <= UnscrolledCardLimit;
    public bool ShowCardsScrolled => HasVisibleProviders && IsCards && VisibleProviders.Count > UnscrolledCardLimit;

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
    public void SetViewMode(QuotaViewMode mode) => _store.SetViewMode(mode);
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
        DashboardRows.Clear();
        var denseDashboard = providers.Any(p => statuses.TryGetValue(p, out var s) && s.Snapshot?.Limits.Count >= 3);
        var tileWidth = denseDashboard ? 71.0 : 88.0;
        var tileHeight = denseDashboard ? 80.0 : 88.0;
        var ringDiameter = denseDashboard ? 44.0 : 48.0;
        var ringStroke = denseDashboard ? 3.25 : 3.5;
        var tileGap = denseDashboard ? 5.0 : 8.0;
        var labelFontSize = denseDashboard ? 9.5 : 10.5;
        var resetFontSize = denseDashboard ? 8.0 : 8.5;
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
                    var rounded = Math.Round(Math.Clamp(remaining, 0.0, 100.0), MidpointRounding.AwayFromZero);
                    return new LimitRowItem
                    {
                        Label = limit.Label,
                        Name = limit.Name,
                        PercentText = QuotaFormatting.FormatPercent(remaining),
                        WholePercentText = QuotaFormatting.FormatWholePercent(remaining),
                        TileWidth = tileWidth,
                        TileHeight = tileHeight,
                        RingDiameter = ringDiameter,
                        RingStroke = ringStroke,
                        PercentFontSize = ringDiameter * (rounded >= 100 ? 0.225 : 0.255),
                        LabelFontSize = labelFontSize,
                        ResetFontSize = resetFontSize,
                        TileMargin = new Thickness(tileGap, 0, 0, 0),
                        ShortResetText = QuotaFormatting.FormatShortResetLabel(limit, now),
                        ResetText = QuotaFormatting.FormatResetLabel(limit, now),
                        Fraction = Math.Clamp(remaining / 100.0, 0.0, 1.0),
                        IsLow = isLow,
                        UseWarningColor = isLow && !monochrome
                    };
                }).ToList();

            var note = NoteFor(status, isStale);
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
                ErrorText = note
            });

            var ageText = snapshot is null ? null : QuotaFormatting.FormatShortAgeLabel(snapshot.Checked, now);
            var showProblemBadge = snapshot is not null && status?.Problem is not null;
            DashboardRows.Add(new DashboardRowItem
            {
                Name = provider.DisplayName(),
                DotBrush = dotBrush,
                LimitRows = limitRows.Count == 0
                    ? Array.Empty<IReadOnlyList<LimitRowItem>>()
                    : limitRows.Chunk(MaxDashboardTilesPerRow).Select(IReadOnlyList<LimitRowItem> (chunk) => chunk).ToList(),
                LimitsOpacity = isStale ? 0.6 : 1.0,
                IsRefreshingWithData = status?.IsLoading == true && snapshot is not null,
                IsLoadingWithoutData = limitRows.Count == 0 && status?.Problem is null,
                IsStale = isStale,
                UseStaleWarningColor = isStale && !monochrome,
                ShowProblemBadge = showProblemBadge,
                AgeText = ageText,
                HeaderTooltip = DashboardHeaderTooltip(status, now),
                MessageText = limitRows.Count > 0 ? null : status?.Problem ?? "Checking...",
                TileRowsOuterMargin = new Thickness(0, -tileGap, 0, 0),
                TileRowMargin = new Thickness(0, tileGap, 0, 0),
                IsSeparatorVisible = index < providers.Count - 1
            });

            var isLoading = status?.IsLoading == true;
            CompactRows.Add(new CompactRowItem
            {
                Name = provider.DisplayName(),
                DotBrush = dotBrush,
                Chips = snapshot is null
                    ? Array.Empty<CompactChipItem>()
                    : snapshot.Limits.Take(MaxInlineChips).Zip(limitRows, (limit, row) => new CompactChipItem
                    {
                        Label = limit.ShortLabel,
                        PercentText = QuotaFormatting.FormatWholePercent(limit.RemainingAt(now)),
                        UseWarningColor = row.UseWarningColor
                    }).ToList(),
                ChipsOpacity = isStale ? 0.6 : 1.0,
                MessageText = status?.Problem ?? (snapshot is null ? "Checking..." : null),
                IsLoading = isLoading,
                ShowAttention = !isLoading && showAttention,
                UseStaleWarningColor = isStale && !monochrome,
                AttentionGlyph = attentionGlyph,
                RowCornerRadius = new CornerRadius(
                    index == 0 ? 9 : 0,
                    index == 0 ? 9 : 0,
                    index == providers.Count - 1 ? 9 : 0,
                    index == providers.Count - 1 ? 9 : 0),
                IsSeparatorVisible = index < providers.Count - 1,
                Tooltip = CompactTooltip(status, now)
            });
        }

        IsRefreshing = _previewStatuses is null && _store.IsRefreshing;
        OnPropertyChanged(nameof(HasVisibleProviders));
        OnPropertyChanged(nameof(MonochromeAccent));
        OnPropertyChanged(nameof(ViewMode));
        OnPropertyChanged(nameof(IsCards));
        OnPropertyChanged(nameof(IsCompact));
        OnPropertyChanged(nameof(IsDashboard));
        OnPropertyChanged(nameof(ShowCompact));
        OnPropertyChanged(nameof(ShowDashboard));
        OnPropertyChanged(nameof(ShowCardsUnscrolled));
        OnPropertyChanged(nameof(ShowCardsScrolled));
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

    private static string? DashboardHeaderTooltip(ProviderStatus? status, DateTimeOffset now)
    {
        var lines = new List<string>();
        if (status?.Problem is { } problem)
        {
            if (status.Snapshot is not null)
            {
                var fallback = status.Source == QuotaSource.T3Cache
                    ? "Showing T3 Code's numbers instead."
                    : "Showing the last numbers t3quota saw.";
                lines.Add($"{problem} {fallback}");
            }
            else
            {
                lines.Add(problem);
            }
        }
        if (status?.Snapshot is { } snapshot)
        {
            var age = QuotaFormatting.FormatAgeLabel(snapshot.Checked, now);
            lines.Add(status.Source is { } source ? $"{age} ({source.ShortName()})" : age);
        }
        return lines.Count == 0 ? null : string.Join(Environment.NewLine, lines);
    }

    private static string CompactTooltip(ProviderStatus? status, DateTimeOffset now)
    {
        var lines = new List<string>();
        if (status?.Snapshot is { } snapshot)
        {
            foreach (var limit in snapshot.Limits)
                lines.Add($"{limit.Name} · {QuotaFormatting.FormatPercent(limit.RemainingAt(now))} · {QuotaFormatting.FormatResetLabel(limit, now)}");
            var age = QuotaFormatting.FormatAgeLabel(snapshot.Checked, now);
            lines.Add(status.Source is { } source ? $"{age} ({source.ShortName()})" : age);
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
