import AppKit
import Foundation

/// Everything the UI needs to draw one provider card.
struct ProviderStatus: Equatable {
    /// The newest good numbers from any source. Kept when a later check fails, so the card can show them as old.
    var snapshot: Snapshot?
    var source: QuotaSource?
    /// Why the latest check produced no fresh numbers, if it didn't.
    var problem: String?
    var isLoading = false
}

/// The single owner of quota state and of *when* it refreshes.
///
/// Each provider can have a live reader (it asks the provider directly) and T3's cache file. The card
/// shows whichever is newer; T3's cache fills in for providers without a reader and when a live check
/// fails. Triggers: launch, opening the popover, a cache file changing, waking from sleep, the refresh
/// button, and a periodic clock. Live checks run one at a time per provider. The views only render
/// `statuses`.
@MainActor final class QuotaStore: ObservableObject {
    enum Timing {
        static let tick: TimeInterval = 30
        /// While the popover is closed, cache files are re-read every this many ticks (on top of the watcher).
        static let closedCacheTicks = 4
        /// Opening the popover re-checks a provider when its last live attempt is older than this.
        static let liveOnOpen: TimeInterval = 60
        static let watcherDebounce: TimeInterval = 0.3
    }

    @Published private(set) var settings: WidgetSettings
    @Published private(set) var providers: [Provider]
    @Published private(set) var statuses: [Provider: ProviderStatus] = [:]
    @Published private(set) var isRefreshing = false
    /// The clock every relative label and reset projection is computed against.
    @Published private(set) var now = Date()
    @Published private var previewMonochromeAccent: Bool?

    /// Called after any change that can affect the menu bar icon.
    var onChange: (() -> Void)?

    private let readers: [Provider: any LiveReader]
    private let defaults: UserDefaults
    private var installation: T3Installation
    private var watcher: DirectoryWatcher?
    private var tickTimer: Timer?
    private var ticks = 0
    private var wakeObserver: NSObjectProtocol?
    private var isPopoverOpen = false
    private var started = false
    private var flashing = false

    /// The two inputs every status is composed from.
    private var cached: [Provider: Result<Snapshot, LimitsUnavailable>] = [:]
    private var live: [Provider: LiveState] = [:]
    private var generation = 0

    private struct LiveState {
        var snapshot: Snapshot?
        var problem: String?
        var task: Task<Void, Never>?
        var queued = false
        var lastAttempt: Date?
    }

    init(
        settings: WidgetSettings = .load(),
        defaults: UserDefaults = .standard,
        readers: [Provider: any LiveReader] = LiveReaders.standard
    ) {
        let installation = T3Installation(settings: settings)
        self.settings = settings
        self.defaults = defaults
        self.readers = readers
        self.installation = installation
        providers = installation.providers
    }

    // MARK: Derived state

    var visibleProviders: [Provider] { settings.visibleProviders(in: providers) }
    var monochromeAccent: Bool { previewMonochromeAccent ?? settings.monochromeAccent }

    var lowestRemainingQuota: Double? {
        visibleProviders.compactMap { statuses[$0]?.snapshot?.lowestRemaining(at: now) }.min()
    }

    var statusSymbolName: String {
        guard let lowest = lowestRemainingQuota else { return "gauge.with.dots.needle.67percent" }
        switch lowest {
        case 80...: return "gauge.with.dots.needle.100percent"
        case 50..<80: return "gauge.with.dots.needle.67percent"
        case 15..<50: return "gauge.with.dots.needle.33percent"
        default: return "gauge.with.dots.needle.0percent"
        }
    }

    var statusToolTip: String {
        guard let lowest = lowestRemainingQuota else { return "t3quota" }
        let formatted = (lowest / 100).formatted(.percent.precision(.fractionLength(0...0)))
        return "t3quota: lowest \(formatted) remaining"
    }

    /// Providers checked live under the current settings. Gemini has no other source, so it always is;
    /// the rest follow the setting, and a pinned account uses T3 (live readers see only the default sign-in).
    private var liveProviders: [Provider] {
        visibleProviders.filter { provider in
            guard readers[provider] != nil else { return false }
            if !provider.readsT3Cache { return true }
            return settings.checkProvidersDirectly && settings.instances[provider] == nil
        }
    }

    // MARK: Lifecycle

    func start() {
        guard !started else { return }
        started = true
        reloadCaches()
        refreshLive(force: true)
        startWatching()

        let timer = Timer(timeInterval: Timing.tick, repeats: true) { [weak self] _ in
            MainActor.assumeIsolated { self?.tick() }
        }
        RunLoop.main.add(timer, forMode: .common)
        tickTimer = timer

        wakeObserver = NSWorkspace.shared.notificationCenter.addObserver(
            forName: NSWorkspace.didWakeNotification, object: nil, queue: .main
        ) { [weak self] _ in
            MainActor.assumeIsolated { self?.systemDidWake() }
        }
    }

    func popoverWillOpen() {
        isPopoverOpen = true
        now = Date()
        reloadCaches()
        refreshLive(force: false, minimumAge: { _ in Timing.liveOnOpen })
    }

    func popoverDidClose() {
        isPopoverOpen = false
    }

    /// The refresh button: re-read every cache and re-check every provider now, queueing behind checks in progress.
    func refresh() {
        now = Date()
        reloadCaches()
        refreshLive(force: true)
        if !isRefreshing { flashRefreshing() }
    }

    private func tick() {
        now = Date()
        ticks += 1
        if watcher == nil { startWatching() }
        if isPopoverOpen || ticks % Timing.closedCacheTicks == 0 {
            reloadCaches()
        } else {
            onChange?()
        }
        refreshLive(force: false, minimumAge: { $0.backgroundInterval })
    }

    private func systemDidWake() {
        now = Date()
        startWatching()
        reloadCaches()
        refreshLive(force: true)
    }

    /// A cache re-read is instant; show the spinner briefly so the click visibly did something.
    private func flashRefreshing() {
        flashing = true
        updateRefreshing()
        Task { [weak self] in
            try? await Task.sleep(for: .milliseconds(400))
            self?.flashing = false
            self?.updateRefreshing()
        }
    }

    private func updateRefreshing() {
        let refreshing = flashing || live.values.contains { $0.task != nil }
        if isRefreshing != refreshing { isRefreshing = refreshing }
    }

    // MARK: Settings

    /// Shows `mode`, or the detailed cards if `mode` is already showing. Saved immediately.
    func toggleViewMode(_ mode: QuotaViewMode) {
        var next = settings
        next.viewMode = settings.viewMode == mode ? .cards : mode
        next.save(to: defaults)
        settings = next
    }

    func setAppearancePreview(monochromeAccent: Bool) { previewMonochromeAccent = monochromeAccent }
    func clearAppearancePreview() { previewMonochromeAccent = nil }

    func apply(_ newSettings: WidgetSettings) {
        guard newSettings != settings else { return }
        let needsRefresh = newSettings.requiresQuotaRefresh(comparedTo: settings)
        if needsRefresh {
            let candidate = T3Installation(settings: newSettings)
            guard !newSettings.visibleProviders(in: candidate.providers).isEmpty else { return }
        }
        newSettings.save(to: defaults)
        let rootChanged = newSettings.t3Home != settings.t3Home
        settings = newSettings
        guard needsRefresh else { return }

        cancelLive()
        cached.removeAll()
        statuses.removeAll()
        if rootChanged { startWatching() }
        reloadCaches()
        refreshLive(force: true)
    }

    // MARK: T3 caches

    private func reloadCaches() {
        let installation = T3Installation(settings: settings)
        self.installation = installation
        if providers != installation.providers { providers = installation.providers }

        for provider in visibleProviders where provider.readsT3Cache {
            do {
                cached[provider] = .success(try installation.cachedQuota(for: provider))
            } catch {
                // A file caught mid-write reads as unreadable; keep the last numbers rather than blanking the card.
                if case .success = cached[provider], !installation.unreadable.isEmpty { continue }
                cached[provider] = .failure(error as? LimitsUnavailable ?? LimitsUnavailable("Quota unavailable from T3."))
            }
        }
        publish()
    }

    private func startWatching() {
        let directory = installation.cacheDirectory
        if let watcher, watcher.url == directory, watcher.isValid { return }
        watcher = DirectoryWatcher(url: directory, debounce: Timing.watcherDebounce) { [weak self] in
            guard let self else { return }
            self.now = Date()
            self.reloadCaches()
            if self.watcher?.isValid == false { self.watcher = nil }
        }
    }

    // MARK: Live readers

    /// Starts a live check for each live provider that isn't already being checked.
    /// - Parameters:
    ///   - force: a user-initiated refresh; a provider already being checked gets one more check queued.
    ///   - minimumAge: for automatic refreshes, skip a provider whose last attempt is newer than this.
    private func refreshLive(force: Bool, minimumAge: (any LiveReader) -> TimeInterval = { _ in 0 }) {
        for provider in liveProviders {
            guard let reader = readers[provider] else { continue }
            var state = live[provider] ?? LiveState()
            if state.task != nil {
                if force { state.queued = true; live[provider] = state }
                continue
            }
            if !force, let last = state.lastAttempt, Date().timeIntervalSince(last) < minimumAge(reader) { continue }

            state.lastAttempt = Date()
            let generation = self.generation
            let context = ReaderContext(installation: installation)
            state.task = Task { [weak self] in
                let result: Result<Snapshot, Error>
                do {
                    result = .success(try await reader.fetch(context))
                } catch {
                    result = .failure(error)
                }
                self?.finishLive(provider, result, generation: generation)
            }
            live[provider] = state
        }
        updateRefreshing()
        publish()
    }

    private func finishLive(_ provider: Provider, _ result: Result<Snapshot, Error>, generation: Int) {
        // A check superseded by a settings change must not touch the new state.
        guard generation == self.generation, var state = live[provider] else { return }
        state.task = nil
        now = Date()
        switch result {
        case .success(let snapshot):
            state.snapshot = snapshot
            state.problem = nil
        case .failure(let error) where error is CancellationError:
            break
        case .failure(let error):
            state.problem = message(for: error, fallback: "\(provider.rawValue) quota unavailable. Try refreshing.")
        }
        let queued = state.queued
        state.queued = false
        live[provider] = state
        updateRefreshing()
        publish()
        if queued { refreshLive(force: true) }
    }

    private func cancelLive() {
        generation += 1
        for state in live.values { state.task?.cancel() }
        live.removeAll()
        updateRefreshing()
    }

    // MARK: Composition

    /// Rebuilds `statuses` from the live and cached inputs.
    private func publish() {
        let liveSet = Set(liveProviders)
        var next: [Provider: ProviderStatus] = [:]
        for provider in visibleProviders {
            let liveState = liveSet.contains(provider) ? live[provider] : nil
            let cache = provider.readsT3Cache ? cached[provider] : nil
            var status = ProviderStatus(isLoading: liveState?.task != nil)

            var candidates: [(Snapshot, QuotaSource)] = []
            if let snapshot = liveState?.snapshot { candidates.append((snapshot, .live)) }
            if case .success(let snapshot)? = cache { candidates.append((snapshot, .t3Cache)) }
            if let newest = candidates.max(by: { $0.0.checked < $1.0.checked }) {
                status.snapshot = newest.0
                status.source = newest.1
            }

            if let problem = liveState?.problem {
                status.problem = problem
            } else if status.snapshot == nil, case .failure(let error)? = cache, liveState?.task == nil {
                status.problem = error.errorDescription
            }
            next[provider] = status
        }
        if next != statuses { statuses = next }
        onChange?()
    }
}

/// Calls `onChange` (debounced, on the main queue) when entries in a directory are added, removed,
/// or renamed. T3 replaces cache files by renaming, so this catches every update it writes.
final class DirectoryWatcher {
    let url: URL
    private let source: DispatchSourceFileSystemObject
    private var pending: DispatchWorkItem?
    private(set) var isValid = true

    init?(url: URL, debounce: TimeInterval, onChange: @escaping @MainActor () -> Void) {
        let descriptor = open(url.path, O_EVTONLY)
        guard descriptor >= 0 else { return nil }
        self.url = url
        source = DispatchSource.makeFileSystemObjectSource(
            fileDescriptor: descriptor, eventMask: [.write, .rename, .delete, .extend, .attrib], queue: .main
        )
        source.setEventHandler { [weak self] in
            guard let self else { return }
            if !self.source.data.isDisjoint(with: [.rename, .delete]) {
                // The directory itself moved or vanished; the owner will set up a new watcher.
                self.isValid = false
                self.source.cancel()
            }
            self.pending?.cancel()
            let work = DispatchWorkItem { MainActor.assumeIsolated { onChange() } }
            self.pending = work
            DispatchQueue.main.asyncAfter(deadline: .now() + debounce, execute: work)
        }
        source.setCancelHandler { close(descriptor) }
        source.resume()
    }

    deinit {
        pending?.cancel()
        if isValid { source.cancel() }
    }
}
