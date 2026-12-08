namespace T3Quota.Core;

/// <summary>Everything the UI needs to draw one provider card.</summary>
/// <param name="Snapshot">The newest good numbers from any source. Kept when a later check fails, so the card can show them as old.</param>
/// <param name="Source">Where <paramref name="Snapshot"/> came from.</param>
/// <param name="Problem">Why the latest check produced no fresh numbers, if it didn't.</param>
/// <param name="IsLoading">A live check is running.</param>
public sealed record ProviderStatus(Snapshot? Snapshot, QuotaSource? Source, string? Problem, bool IsLoading);

/// <summary>
/// The single owner of quota state and of <i>when</i> it refreshes.
///
/// Each provider can have a live reader (it asks the provider directly) and T3's cache file. The card shows
/// whichever is newer; T3's cache fills in for providers without a reader and when a live check fails.
/// Triggers: launch, opening the flyout, a cache file changing, resuming from sleep, the refresh button, and
/// <see cref="Tick"/>, which the app calls every <see cref="Timing.Tick"/>. Live checks run one at a time per
/// provider. All members are thread-safe; <see cref="Changed"/> may be raised on any thread.
/// </summary>
public sealed class QuotaStore : IDisposable
{
    public static class Timing
    {
        public static readonly TimeSpan Tick = TimeSpan.FromSeconds(30);
        /// <summary>While the flyout is closed, cache files are re-read every this many ticks (on top of the watcher).</summary>
        public const int ClosedCacheTicks = 4;
        /// <summary>Opening the flyout re-checks a provider when its last live attempt is older than this.</summary>
        public static readonly TimeSpan LiveOnOpen = TimeSpan.FromSeconds(60);
        public static readonly TimeSpan WatcherDebounce = TimeSpan.FromMilliseconds(300);
        public static readonly TimeSpan RefreshFlash = TimeSpan.FromMilliseconds(400);
    }

    private sealed class LiveState
    {
        public Snapshot? Snapshot;
        public string? Problem;
        public CancellationTokenSource? Running;
        public bool Queued;
        public DateTimeOffset? LastAttempt;
    }

    private readonly object _gate = new();
    private readonly SettingsStore _settingsStore;
    private readonly IReadOnlyDictionary<Provider, ILiveReader> _readers;
    private readonly Func<WidgetSettings, T3Installation> _installationFactory;
    private readonly Func<DateTimeOffset> _clock;

    private readonly Dictionary<Provider, (Snapshot? Snapshot, string? Error)> _cached = [];
    private readonly Dictionary<Provider, LiveState> _live = [];
    private WidgetSettings _settings;
    private T3Installation _installation;
    private IReadOnlyList<Provider> _providers;
    private IReadOnlyDictionary<Provider, ProviderStatus> _statuses = new Dictionary<Provider, ProviderStatus>();
    private DateTimeOffset _now;
    private int _generation;
    private int _ticks;
    private bool _flyoutOpen;
    private bool _flashing;
    private bool _started;
    private bool _disposed;
    private FileSystemWatcher? _watcher;
    private string? _watchedDirectory;
    private Timer? _debounce;

    public QuotaStore(
        SettingsStore settingsStore,
        IReadOnlyDictionary<Provider, ILiveReader>? readers = null,
        Func<WidgetSettings, T3Installation>? installationFactory = null,
        Func<DateTimeOffset>? clock = null,
        WidgetSettings? initialSettings = null)
    {
        _settingsStore = settingsStore;
        _readers = readers ?? LiveReaders.Standard;
        _installationFactory = installationFactory ?? (settings => new T3Installation(settings));
        _clock = clock ?? (() => DateTimeOffset.Now);
        _settings = initialSettings ?? settingsStore.Load();
        _installation = _installationFactory(_settings);
        _providers = _installation.Providers;
        _now = _clock();
    }

    /// <summary>Raised after any change to the state below. May be raised on any thread.</summary>
    public event Action? Changed;

    public WidgetSettings Settings { get { lock (_gate) return _settings.Clone(); } }
    public IReadOnlyList<Provider> Providers { get { lock (_gate) return _providers; } }
    public IReadOnlyList<Provider> VisibleProviders { get { lock (_gate) return _settings.VisibleProviders(_providers); } }
    public IReadOnlyDictionary<Provider, ProviderStatus> Statuses { get { lock (_gate) return _statuses; } }
    public DateTimeOffset Now { get { lock (_gate) return _now; } }

    public bool IsRefreshing
    {
        get { lock (_gate) return _flashing || _live.Values.Any(s => s.Running is not null); }
    }

    public double? LowestRemainingQuota
    {
        get
        {
            lock (_gate)
            {
                var now = _now;
                return _settings.VisibleProviders(_providers)
                    .Select(p => _statuses.TryGetValue(p, out var s) ? s.Snapshot?.LowestRemaining(now) : null)
                    .Where(v => v.HasValue)
                    .Min();
            }
        }
    }

    // MARK: Lifecycle

    public void Start()
    {
        lock (_gate)
        {
            if (_started) return;
            _started = true;
            ReloadCachesLocked();
            RefreshLiveLocked(force: true, _ => TimeSpan.Zero);
            StartWatchingLocked();
        }
        RaiseChanged();
    }

    public void FlyoutWillOpen()
    {
        lock (_gate)
        {
            _flyoutOpen = true;
            _now = _clock();
            ReloadCachesLocked();
            RefreshLiveLocked(force: false, _ => Timing.LiveOnOpen);
        }
        RaiseChanged();
    }

    public void FlyoutDidClose()
    {
        lock (_gate) _flyoutOpen = false;
    }

    /// <summary>The refresh button: re-read every cache and re-check every provider now, queueing behind checks in progress.</summary>
    public void Refresh()
    {
        bool flash;
        lock (_gate)
        {
            _now = _clock();
            ReloadCachesLocked();
            RefreshLiveLocked(force: true, _ => TimeSpan.Zero);
            flash = !_live.Values.Any(s => s.Running is not null);
            if (flash) _flashing = true;
        }
        RaiseChanged();
        if (flash)
        {
            // A cache re-read is instant; show the spinner briefly so the click visibly did something.
            _ = Task.Delay(Timing.RefreshFlash).ContinueWith(_ =>
            {
                lock (_gate) _flashing = false;
                RaiseChanged();
            }, TaskScheduler.Default);
        }
    }

    /// <summary>Called by the app every <see cref="Timing.Tick"/>.</summary>
    public void Tick()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _now = _clock();
            _ticks++;
            if (_watcher is null) StartWatchingLocked();
            if (_flyoutOpen || _ticks % Timing.ClosedCacheTicks == 0)
                ReloadCachesLocked();
            RefreshLiveLocked(force: false, reader => reader.BackgroundInterval);
        }
        RaiseChanged();
    }

    public void SystemDidResume()
    {
        lock (_gate)
        {
            _now = _clock();
            StartWatchingLocked(force: true);
            ReloadCachesLocked();
            RefreshLiveLocked(force: true, _ => TimeSpan.Zero);
        }
        RaiseChanged();
    }

    // MARK: Settings

    /// <summary>Saves new settings. Returns false when they would leave nothing visible.</summary>
    public bool Apply(WidgetSettings newSettings)
    {
        ArgumentNullException.ThrowIfNull(newSettings);
        lock (_gate)
        {
            if (newSettings.Equals(_settings)) return true;
            var needsRefresh = newSettings.RequiresQuotaRefresh(_settings);
            if (needsRefresh && newSettings.VisibleProviders(_installationFactory(newSettings).Providers).Count == 0)
                return false;

            var rootChanged = !string.Equals(newSettings.T3Home, _settings.T3Home, StringComparison.Ordinal);
            _settings = newSettings.Clone();
            _settingsStore.Save(_settings);
            if (needsRefresh)
            {
                CancelLiveLocked();
                _cached.Clear();
                _statuses = new Dictionary<Provider, ProviderStatus>();
                if (rootChanged) StartWatchingLocked(force: true);
                ReloadCachesLocked();
                RefreshLiveLocked(force: true, _ => TimeSpan.Zero);
            }
        }
        RaiseChanged();
        return true;
    }

    /// <summary>Shows <paramref name="mode"/>, or the detailed cards if it is already showing. Saved immediately.</summary>
    public void ToggleViewMode(QuotaViewMode mode)
    {
        lock (_gate)
        {
            var next = _settings.ViewMode == mode ? QuotaViewMode.Cards : mode;
            _settings = _settings.Clone();
            _settings.ViewMode = next;
            _settingsStore.Save(_settings);
        }
        RaiseChanged();
    }

    // MARK: T3 caches

    private void ReloadCachesLocked()
    {
        var installation = _installationFactory(_settings);
        _installation = installation;
        if (!_providers.SequenceEqual(installation.Providers))
            _providers = installation.Providers;

        foreach (var provider in _settings.VisibleProviders(_providers).Where(p => p.ReadsT3Cache()))
        {
            try
            {
                _cached[provider] = (installation.CachedQuota(provider), null);
            }
            catch (Exception ex)
            {
                // A file caught mid-write reads as unreadable; keep the last numbers rather than blanking the card.
                if (_cached.TryGetValue(provider, out var previous) && previous.Snapshot is not null && installation.Unreadable.Count > 0)
                    continue;
                _cached[provider] = (null, ex is LimitsUnavailableException ? ex.Message : "Quota unavailable from T3.");
            }
        }
        PublishLocked();
    }

    private void StartWatchingLocked(bool force = false)
    {
        var directory = _installation.CacheDirectory;
        if (!force && _watcher is not null && string.Equals(_watchedDirectory, directory, StringComparison.Ordinal))
            return;
        _watcher?.Dispose();
        _watcher = null;
        _watchedDirectory = null;
        if (!Directory.Exists(directory)) return;
        try
        {
            var watcher = new FileSystemWatcher(directory, "*.json")
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size
            };
            watcher.Changed += (_, _) => ScheduleReload();
            watcher.Created += (_, _) => ScheduleReload();
            watcher.Deleted += (_, _) => ScheduleReload();
            watcher.Renamed += (_, _) => ScheduleReload();
            watcher.Error += (_, _) => { lock (_gate) { _watcher?.Dispose(); _watcher = null; } };
            watcher.EnableRaisingEvents = true;
            _watcher = watcher;
            _watchedDirectory = directory;
        }
        catch
        {
            // Tick retries.
        }
    }

    private void ScheduleReload()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _debounce?.Dispose();
            _debounce = new Timer(_ =>
            {
                lock (_gate)
                {
                    if (_disposed) return;
                    _now = _clock();
                    ReloadCachesLocked();
                }
                RaiseChanged();
            }, null, Timing.WatcherDebounce, Timeout.InfiniteTimeSpan);
        }
    }

    // MARK: Live readers

    private void RefreshLiveLocked(bool force, Func<ILiveReader, TimeSpan> minimumAge)
    {
        var context = new ReaderContext(_installation);
        foreach (var provider in _settings.VisibleProviders(_providers).Where(p => LiveReaders.IsLive(p, _settings, _readers)))
        {
            var reader = _readers[provider];
            if (!_live.TryGetValue(provider, out var state))
                _live[provider] = state = new LiveState();
            if (state.Running is not null)
            {
                if (force) state.Queued = true;
                continue;
            }
            if (!force && state.LastAttempt is { } last && _clock() - last < minimumAge(reader))
                continue;

            state.LastAttempt = _clock();
            var cts = new CancellationTokenSource();
            state.Running = cts;
            var generation = _generation;
            // Start on the thread pool so a check that finishes instantly never resumes inside this lock.
            _ = Task.Run(() => RunLiveAsync(provider, reader, context, cts, generation));
        }
        PublishLocked();
    }

    private async Task RunLiveAsync(Provider provider, ILiveReader reader, ReaderContext context, CancellationTokenSource cts, int generation)
    {
        Snapshot? snapshot = null;
        string? problem = null;
        var cancelled = false;
        try
        {
            snapshot = await Task.Run(() => reader.FetchAsync(context, cts.Token), cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        catch (LimitsUnavailableException ex)
        {
            problem = ex.Message;
        }
        catch
        {
            problem = $"{provider.DisplayName()} quota unavailable. Try refreshing.";
        }

        lock (_gate)
        {
            // A check superseded by a settings change must not touch the new state.
            if (generation != _generation || !_live.TryGetValue(provider, out var state)) return;
            state.Running = null;
            cts.Dispose();
            _now = _clock();
            if (snapshot is not null)
            {
                state.Snapshot = snapshot;
                state.Problem = null;
            }
            else if (!cancelled)
            {
                state.Problem = problem;
            }
            var queued = state.Queued;
            state.Queued = false;
            PublishLocked();
            if (queued) RefreshLiveLocked(force: true, _ => TimeSpan.Zero);
        }
        RaiseChanged();
    }

    private void CancelLiveLocked()
    {
        _generation++;
        foreach (var state in _live.Values)
        {
            try { state.Running?.Cancel(); } catch (ObjectDisposedException) { }
        }
        _live.Clear();
    }

    // MARK: Composition

    /// <summary>Rebuilds the statuses from the live and cached inputs.</summary>
    private void PublishLocked()
    {
        var next = new Dictionary<Provider, ProviderStatus>();
        foreach (var provider in _settings.VisibleProviders(_providers))
        {
            var isLive = LiveReaders.IsLive(provider, _settings, _readers);
            var live = isLive && _live.TryGetValue(provider, out var state) ? state : null;
            (Snapshot? Snapshot, string? Error)? cache = provider.ReadsT3Cache() && _cached.TryGetValue(provider, out var c) ? c : null;

            Snapshot? snapshot = null;
            QuotaSource? source = null;
            if (live?.Snapshot is { } liveSnapshot)
            {
                snapshot = liveSnapshot;
                source = QuotaSource.Live;
            }
            if (cache?.Snapshot is { } cachedSnapshot && (snapshot is null || cachedSnapshot.Checked > snapshot.Checked))
            {
                snapshot = cachedSnapshot;
                source = QuotaSource.T3Cache;
            }

            string? problem = live?.Problem;
            if (problem is null && snapshot is null && live?.Running is null)
                problem = cache?.Error;

            next[provider] = new ProviderStatus(snapshot, source, problem, live?.Running is not null);
        }
        _statuses = next;
    }

    private void RaiseChanged() => Changed?.Invoke();

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            CancelLiveLocked();
            _watcher?.Dispose();
            _watcher = null;
            _debounce?.Dispose();
        }
    }
}
