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

public sealed class LimitRowItem
{
    public string Label { get; init; } = string.Empty;
    public string PercentText { get; init; } = string.Empty;
    public string ResetText { get; init; } = string.Empty;
    public double Fraction { get; init; }
    public bool IsLow { get; init; }
    public bool UseWarningColor { get; init; }
}

public sealed class ProviderCardItem
{
    public Provider Provider { get; init; }
    public string Name { get; init; } = string.Empty;
    public Brush DotBrush { get; init; } = Brushes.Gray;
    public string? CheckedText { get; init; }
    public bool HasCheckedText => !string.IsNullOrEmpty(CheckedText);
    public IReadOnlyList<LimitRowItem> Limits { get; init; } = Array.Empty<LimitRowItem>();
    public bool HasLimits => Limits.Count > 0;
    public string? ErrorText { get; init; }
    public bool HasError => !string.IsNullOrEmpty(ErrorText);
    public bool IsLoading => !HasError && !HasLimits;
}

internal sealed class QuotaViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly SettingsStore _settingsStore;
    private readonly AntigravityQuotaClient _geminiClient;
    private readonly ThemeManager _themeManager;
    private readonly Dictionary<Provider, Snapshot> _snapshots = [];
    private readonly Dictionary<Provider, string> _errors = [];

    private WidgetSettings _settings;
    private IReadOnlyList<Provider> _providers;
    private bool? _previewMonochromeAccent;
    private bool _isRefreshing;
    private CancellationTokenSource? _refreshCts;

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? StatusUpdated;

    public ObservableCollection<ProviderCardItem> Cards { get; } = [];

    public QuotaViewModel(
        SettingsStore settingsStore,
        AntigravityQuotaClient geminiClient,
        ThemeManager themeManager)
    {
        _settingsStore = settingsStore;
        _geminiClient = geminiClient;
        _themeManager = themeManager;
        _settings = _settingsStore.Load();
        _providers = ProviderExtensions.All.Where(p => p.ShowByDefault()).ToList();
        RebuildCards();
    }

    public WidgetSettings Settings => _settings;

    public IReadOnlyList<Provider> Providers => _providers;

    public IReadOnlyList<Provider> VisibleProviders => _settings.VisibleProviders(_providers);

    public bool MonochromeAccent => _previewMonochromeAccent ?? _settings.MonochromeAccent;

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

    public string RefreshTooltip => IsRefreshing ? "Refreshing quota..." : "Refresh quota";

    public bool HasVisibleProviders => VisibleProviders.Count > 0;

    public double? LowestRemainingQuota
    {
        get
        {
            double? min = null;
            foreach (var provider in VisibleProviders)
            {
                if (!_snapshots.TryGetValue(provider, out var snapshot))
                    continue;
                foreach (var limit in snapshot.Limits)
                {
                    if (!min.HasValue || limit.Remaining < min.Value)
                        min = limit.Remaining;
                }
            }
            return min;
        }
    }

    public GaugeLevel GaugeLevel => QuotaFormatting.GetGaugeLevel(LowestRemainingQuota);

    public bool IsLowestQuotaLow =>
        LowestRemainingQuota.HasValue && QuotaFormatting.IsLowQuota(LowestRemainingQuota.Value);

    public string StatusTooltip => QuotaFormatting.FormatStatusTooltip(LowestRemainingQuota);

    public void SetAppearancePreview(bool monochromeAccent)
    {
        _previewMonochromeAccent = monochromeAccent;
        RebuildCards();
        NotifyStatusChanged();
    }

    public void ClearAppearancePreview()
    {
        if (!_previewMonochromeAccent.HasValue) return;
        _previewMonochromeAccent = null;
        RebuildCards();
        NotifyStatusChanged();
    }

    public void OnThemeUpdated()
    {
        RebuildCards();
        NotifyStatusChanged();
    }

    internal void LoadSampleSnapshotsForPreview(
        IReadOnlyList<Provider> providers,
        IReadOnlyDictionary<Provider, Snapshot> snapshots)
    {
        _providers = providers;
        _snapshots.Clear();
        _errors.Clear();
        foreach (var (provider, snapshot) in snapshots)
            _snapshots[provider] = snapshot;
        RebuildCards();
        NotifyStatusChanged();
    }

    public void ReadT3Caches(T3Installation? installation = null)
    {
        installation ??= new T3Installation(_settings);
        var detected = installation.Providers;
        if (!_providers.SequenceEqual(detected))
        {
            _providers = detected;
            OnPropertyChanged(nameof(HasVisibleProviders));
        }

        foreach (var provider in VisibleProviders)
        {
            if (provider == Provider.Gemini)
                continue;

            try
            {
                _snapshots[provider] = installation.CachedQuota(provider);
                _errors.Remove(provider);
            }
            catch (LimitsUnavailableException ex)
            {
                _snapshots.Remove(provider);
                _errors[provider] = ex.Message;
            }
            catch
            {
                _snapshots.Remove(provider);
                _errors[provider] = "Quota unavailable from T3.";
            }
        }

        RebuildCards();
        NotifyStatusChanged();
    }

    public void Apply(WidgetSettings newSettings)
    {
        ArgumentNullException.ThrowIfNull(newSettings);
        if (newSettings.Equals(_settings))
            return;

        var previous = _settings;
        var needsRefresh = newSettings.RequiresQuotaRefresh(previous);
        if (needsRefresh)
        {
            var installation = new T3Installation(newSettings);
            if (newSettings.VisibleProviders(installation.Providers).Count == 0)
                return;
        }

        var savedCopy = newSettings.Clone();
        _settingsStore.Save(savedCopy);
        _settings = savedCopy;

        if (!needsRefresh)
        {
            RebuildCards();
            NotifyStatusChanged();
            return;
        }

        CancelRefresh();
        _snapshots.Clear();
        _errors.Clear();
        RebuildCards();
        NotifyStatusChanged();
        Refresh();
    }

    public void Refresh()
    {
        var installation = new T3Installation(_settings);
        ReadT3Caches(installation);

        if (!VisibleProviders.Contains(Provider.Gemini) || IsRefreshing)
            return;

        IsRefreshing = true;
        var cts = new CancellationTokenSource();
        _refreshCts = cts;
        var token = cts.Token;

        _ = RefreshGeminiAsync(installation, cts, token);
    }

    private async Task RefreshGeminiAsync(
        T3Installation installation,
        CancellationTokenSource cts,
        CancellationToken token)
    {
        Snapshot? snapshot = null;
        string? error = null;

        try
        {
            snapshot = await Task.Run(() => _geminiClient.FetchQuota(installation, token), token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (LimitsUnavailableException ex)
        {
            error = ex.Message;
        }
        catch
        {
            error = "Gemini quota unavailable. Try refreshing.";
        }

        if (token.IsCancellationRequested || !ReferenceEquals(_refreshCts, cts))
            return;

        _refreshCts = null;
        cts.Dispose();
        IsRefreshing = false;

        if (snapshot is not null)
        {
            _snapshots[Provider.Gemini] = snapshot;
            _errors.Remove(Provider.Gemini);
        }
        else if (error is not null)
        {
            _errors[Provider.Gemini] = error;
        }

        RebuildCards();
        NotifyStatusChanged();
    }

    private void CancelRefresh()
    {
        if (_refreshCts is null) return;
        try
        {
            _refreshCts.Cancel();
            _refreshCts.Dispose();
        }
        catch
        {
            // Ignore cancellation race.
        }
        _refreshCts = null;
        IsRefreshing = false;
    }

    private void RebuildCards()
    {
        var now = DateTimeOffset.Now;
        var monochrome = MonochromeAccent;
        var isDark = _themeManager.IsDark;

        Cards.Clear();
        foreach (var provider in VisibleProviders)
        {
            _snapshots.TryGetValue(provider, out var snapshot);
            _errors.TryGetValue(provider, out var error);

            var dotColor = ThemeManager.GetProviderColor(provider, monochrome, isDark);
            var dotBrush = new SolidColorBrush(dotColor);
            dotBrush.Freeze();

            IReadOnlyList<LimitRowItem> limitRows = snapshot is null
                ? Array.Empty<LimitRowItem>()
                : snapshot.Limits.Select(limit =>
                {
                    var isLow = QuotaFormatting.IsLowQuota(limit.Remaining);
                    return new LimitRowItem
                    {
                        Label = limit.Label,
                        PercentText = QuotaFormatting.FormatPercent(limit.Remaining),
                        ResetText = QuotaFormatting.FormatResetLabel(limit, now),
                        Fraction = Math.Clamp(limit.Remaining / 100.0, 0.0, 1.0),
                        IsLow = isLow,
                        UseWarningColor = isLow && !monochrome
                    };
                }).ToList();

            Cards.Add(new ProviderCardItem
            {
                Provider = provider,
                Name = provider.DisplayName(),
                DotBrush = dotBrush,
                CheckedText = snapshot is null ? null : QuotaFormatting.FormatCheckedLabel(snapshot.Checked, now),
                Limits = limitRows,
                ErrorText = error
            });
        }

        OnPropertyChanged(nameof(HasVisibleProviders));
    }

    private void NotifyStatusChanged()
    {
        OnPropertyChanged(nameof(GaugeLevel));
        OnPropertyChanged(nameof(StatusTooltip));
        StatusUpdated?.Invoke();
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    public void Dispose()
    {
        CancelRefresh();
    }
}
