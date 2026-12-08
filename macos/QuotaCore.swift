import Foundation

// MARK: - Quota values

struct Limit: Identifiable, Equatable {
    let id: String
    let label: String
    /// Percent remaining (0–100) as of the snapshot's check time.
    let remaining: Double
    let resets: Date?

    /// True once the reset time has passed, so `remaining` no longer describes the current window.
    func hasReset(at now: Date) -> Bool {
        guard let resets else { return false }
        return resets <= now
    }

    /// What is left now. A window whose reset time has passed is full again, even if T3 has not reported it yet.
    func remaining(at now: Date) -> Double {
        hasReset(at: now) ? 100 : remaining
    }

    /// Concise window name for dashboard tiles: "5-hour", "Weekly", or "Opus" (from "Weekly (Opus)").
    var name: String {
        if let qualifier = parentheticalQualifier { return qualifier }
        return label.hasSuffix(" limit") ? String(label.dropLast(" limit".count)) : label
    }

    /// A two-to-four character label for the compact view: "5h", "Wk", "Opus".
    var shortLabel: String {
        switch label {
        case "5-hour limit": return "5h"
        case "Weekly", "Weekly limit": return "Wk"
        case "Monthly": return "Mo"
        case "Session": return "Sess"
        default:
            if let qualifier = parentheticalQualifier { return qualifier }
            if label.hasSuffix("-hour limit") { return label.replacingOccurrences(of: "-hour limit", with: "h") }
            if label.hasSuffix("-day limit") { return label.replacingOccurrences(of: "-day limit", with: "d") }
            return String(label.prefix(4))
        }
    }

    private var parentheticalQualifier: String? {
        guard let open = label.firstIndex(of: "("),
              let close = label.lastIndex(of: ")"),
              open < close else { return nil }
        return nonEmpty(String(label[label.index(after: open)..<close]))
    }

    func resetLabel(at now: Date, calendar: Calendar = .current) -> String {
        guard let resets else { return "Reset time unavailable" }
        let time = resets.formatted(date: .omitted, time: .shortened)
        if resets <= now { return "Reset at \(time) · waiting for new numbers" }
        if calendar.isDate(resets, inSameDayAs: now) { return "Resets at \(time)" }
        return "Resets \(resets.formatted(.dateTime.month(.abbreviated).day())) at \(time)"
    }

    /// A dashboard countdown in whole minutes, hours and minutes, or days and hours.
    /// Rounds down, omits a zero trailing unit, and shows at least one minute until the reset.
    func shortResetLabel(at now: Date) -> String {
        guard let resets else { return "Reset unknown" }
        let seconds = resets.timeIntervalSince(now)
        if seconds <= 0 { return "Reset" }
        let totalMinutes = max(1, Int(floor(seconds / 60)))
        if totalMinutes < 60 { return "Resets in \(totalMinutes)m" }

        let totalHours = totalMinutes / 60
        if totalHours < 24 {
            let minutes = totalMinutes % 60
            return minutes == 0 ? "Resets in \(totalHours)h" : "Resets in \(totalHours)h \(minutes)m"
        }

        let days = totalHours / 24
        let hours = totalHours % 24
        return hours == 0 ? "Resets in \(days)d" : "Resets in \(days)d \(hours)h"
    }
}

struct Snapshot: Equatable {
    let checked: Date
    let limits: [Limit]

    func lowestRemaining(at now: Date) -> Double? {
        limits.map { $0.remaining(at: now) }.min()
    }
}

/// How old a snapshot is allowed to get before the UI says so.
enum Staleness {
    static let threshold: TimeInterval = 15 * 60

    static func isStale(_ snapshot: Snapshot, at now: Date) -> Bool {
        now.timeIntervalSince(snapshot.checked) > threshold
    }

    static func ageLabel(since checked: Date, at now: Date, calendar: Calendar = .current) -> String {
        let seconds = max(0, now.timeIntervalSince(checked))
        switch seconds {
        case ..<60: return "Checked just now"
        case ..<3600: return "Checked \(Int(seconds / 60)) min ago"
        case ..<(12 * 3600):
            let hours = Int(seconds / 3600)
            return "Checked \(hours) hr ago"
        default:
            let style: Date.FormatStyle.DateStyle = calendar.isDate(checked, inSameDayAs: now) ? .omitted : .abbreviated
            return "Checked \(checked.formatted(date: style, time: .shortened))"
        }
    }

    /// Quiet per-provider age for the dashboard: omitted under a minute so fresh providers stay uncluttered.
    static func shortAgeLabel(since checked: Date, at now: Date) -> String? {
        let seconds = max(0, now.timeIntervalSince(checked))
        if seconds < 60 { return nil }
        if seconds < 3600 { return "\(Int(seconds / 60))m" }
        if seconds < 86400 { return "\(Int(seconds / 3600))h" }
        return "\(Int(seconds / 86400))d"
    }
}

struct LimitsUnavailable: LocalizedError, Equatable {
    let errorDescription: String?
    init(_ message: String) { errorDescription = message }
}

func message(for error: Error, fallback: String) -> String {
    (error as? LimitsUnavailable)?.errorDescription ?? fallback
}

func parseDate(_ value: String?) -> Date? {
    guard let value else { return nil }
    let format = ISO8601DateFormatter()
    format.formatOptions.insert(.withFractionalSeconds)
    if let date = format.date(from: value) { return date }
    format.formatOptions.remove(.withFractionalSeconds)
    return format.date(from: value)
}

func nonEmpty(_ value: String?) -> String? {
    guard let trimmed = value?.trimmingCharacters(in: .whitespacesAndNewlines),
          !trimmed.isEmpty else { return nil }
    return trimmed
}

// MARK: - Providers

enum Provider: String, CaseIterable, Identifiable {
    case codex = "Codex", claude = "Claude", gemini = "Gemini"
    case cursor = "Cursor", grok = "Grok", openCode = "OpenCode", muse = "Muse Code"

    var id: String { rawValue }
    var showByDefault: Bool {
        self == .codex || self == .claude || self == .gemini
    }
    /// Gemini quota comes from running Antigravity; everything else comes from T3's cache files.
    var readsT3Cache: Bool { self != .gemini }
    var driver: String {
        switch self {
        case .codex: return "codex"
        case .claude: return "claudeAgent"
        case .gemini: return "antigravity"
        case .cursor: return "cursor"
        case .grok: return "grok"
        case .openCode: return "opencode"
        case .muse: return "muse"
        }
    }
}

// MARK: - T3 cache files

/// Decodes an array element by element, dropping elements that fail instead of failing the whole array.
struct LossyArray<Element: Decodable>: Decodable {
    let elements: [Element]

    init(from decoder: Decoder) throws {
        var container = try decoder.unkeyedContainer()
        var elements: [Element] = []
        while !container.isAtEnd {
            if let element = try? container.decode(Element.self) {
                elements.append(element)
            } else {
                _ = try? container.decode(Discard.self)
            }
        }
        self.elements = elements
    }

    private struct Discard: Decodable {}
}

/// One file in `~/.t3/caches`. Every field T3 might rename or drop is optional so a schema change
/// degrades one provider's display instead of silently discarding the whole file.
struct T3Cache: Decodable, Equatable {
    struct Auth: Decodable, Equatable {
        let status: String?
        let type: String?
    }

    struct Usage: Decodable, Equatable {
        struct Window: Decodable, Equatable {
            let id: String?
            let kind: String?
            let label: String?
            let windowDurationMins: Int?
            let usedPercent: Double
            let resetsAt: String?
        }
        struct Unavailable: Decodable, Equatable {
            let reason: String?
            let message: String?
        }
        let checkedAt: String?
        let windows: [Window]
        let unavailable: Unavailable?

        enum CodingKeys: String, CodingKey { case checkedAt, windows, unavailable }

        init(checkedAt: String?, windows: [Window], unavailable: Unavailable?) {
            self.checkedAt = checkedAt
            self.windows = windows
            self.unavailable = unavailable
        }

        init(from decoder: Decoder) throws {
            let container = try decoder.container(keyedBy: CodingKeys.self)
            checkedAt = try? container.decodeIfPresent(String.self, forKey: .checkedAt)
            windows = (try? container.decodeIfPresent(LossyArray<Window>.self, forKey: .windows))?.elements ?? []
            unavailable = try? container.decodeIfPresent(Unavailable.self, forKey: .unavailable)
        }
    }

    let instanceId: String
    let driver: String
    let enabled: Bool
    let auth: Auth?
    let usageLimits: Usage?

    enum CodingKeys: String, CodingKey { case instanceId, driver, enabled, auth, usageLimits }

    init(instanceId: String, driver: String, enabled: Bool, auth: Auth?, usageLimits: Usage?) {
        self.instanceId = instanceId
        self.driver = driver
        self.enabled = enabled
        self.auth = auth
        self.usageLimits = usageLimits
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        instanceId = try container.decode(String.self, forKey: .instanceId)
        driver = try container.decode(String.self, forKey: .driver)
        enabled = (try? container.decodeIfPresent(Bool.self, forKey: .enabled)) ?? false
        auth = try? container.decodeIfPresent(Auth.self, forKey: .auth)
        usageLimits = try? container.decodeIfPresent(Usage.self, forKey: .usageLimits)
    }

    var isSignedIn: Bool { enabled && auth?.status == "authenticated" }

    var snapshot: Snapshot? {
        guard let usageLimits, let checked = parseDate(usageLimits.checkedAt) else { return nil }
        let order = ["session", "weekly", "monthly", "other"]
        let rank = { (kind: String?) in order.firstIndex(of: kind ?? "other") ?? order.count }
        let limits = usageLimits.windows
            .filter { $0.usedPercent.isFinite }
            .enumerated()
            .sorted { (rank($0.element.kind), $0.offset) < (rank($1.element.kind), $1.offset) }
            .map { offset, window in
                Limit(id: window.id ?? window.kind ?? "window-\(offset)",
                      label: Self.label(for: window),
                      remaining: min(100, max(0, 100 - window.usedPercent)),
                      resets: parseDate(window.resetsAt))
            }
        return limits.isEmpty ? nil : Snapshot(checked: checked, limits: limits)
    }

    /// The reason T3 gives when it cannot report quota for this instance, if any.
    var unavailableMessage: String? {
        nonEmpty(usageLimits?.unavailable?.message)
    }

    private static func label(for window: Usage.Window) -> String {
        if window.windowDurationMins == 300 && (window.label == nil || window.label == "Session") {
            return "5-hour limit"
        }
        if let label = nonEmpty(window.label) { return label }
        switch window.kind {
        case "session": return "Session"
        case "weekly": return "Weekly"
        case "monthly": return "Monthly"
        default: return "Limit"
        }
    }
}

struct T3Installation {
    let root: URL
    let caches: [T3Cache]
    /// Instance IDs whose cache file exists but could not be read this time (for example mid-write).
    let unreadable: Set<String>
    let settings: WidgetSettings

    var cacheDirectory: URL { root.appendingPathComponent("caches", isDirectory: true) }

    init(settings: WidgetSettings = .load(), fileManager: FileManager = .default) {
        self.settings = settings
        root = Self.root(for: settings)

        let cacheDirectory = root.appendingPathComponent("caches", isDirectory: true)
        let files = ((try? fileManager.contentsOfDirectory(
            at: cacheDirectory, includingPropertiesForKeys: nil, options: .skipsHiddenFiles
        )) ?? []).filter { $0.pathExtension == "json" }
        let decoder = JSONDecoder()
        var caches: [T3Cache] = []
        var unreadable: Set<String> = []
        for file in files {
            let name = file.deletingPathExtension().lastPathComponent
            guard let data = try? Data(contentsOf: file),
                  let cache = try? decoder.decode(T3Cache.self, from: data) else {
                unreadable.insert(name)
                continue
            }
            guard cache.instanceId == name else { continue }
            caches.append(cache)
        }
        self.caches = caches.sorted { $0.instanceId < $1.instanceId }
        self.unreadable = unreadable
    }

    static func root(for settings: WidgetSettings, environment: [String: String] = ProcessInfo.processInfo.environment) -> URL {
        if let override = settings.t3Home ?? nonEmpty(environment["T3CODE_HOME"]) {
            return URL(fileURLWithPath: (override as NSString).expandingTildeInPath, isDirectory: true)
        }
        return FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent(".t3", isDirectory: true)
    }

    var providers: [Provider] {
        let enabledDrivers = Set(caches.filter(\.enabled).map(\.driver))
        return Provider.allCases.filter { $0.showByDefault || enabledDrivers.contains($0.driver) }
    }

    /// Signed-in instances that can report quota, used to populate the account picker.
    func availableInstances(for provider: Provider) -> [T3Cache] {
        caches.filter {
            $0.isSignedIn && $0.driver == provider.driver &&
                (provider == .gemini ? $0.auth?.type == "oauth-personal" : $0.snapshot != nil)
        }
    }

    /// The single instance whose numbers the widget shows for `provider`.
    ///
    /// A pinned instance is used as-is. Otherwise the choice is stable: T3's default instance (named
    /// after the driver) when it has data, then the first by name. It never hops between accounts
    /// depending on which one T3 checked most recently.
    func cachedQuota(for provider: Provider) throws -> Snapshot {
        let signedIn = caches.filter { $0.isSignedIn && $0.driver == provider.driver }
        if let selected = settings.instances[provider] {
            if let snapshot = signedIn.first(where: { $0.instanceId == selected })?.snapshot { return snapshot }
            throw LimitsUnavailable("Selected \(provider.rawValue) instance has no quota data.")
        }
        let withData = signedIn.filter { $0.snapshot != nil }
        let preferred = withData.first { $0.instanceId == provider.driver } ?? withData.first
        if let snapshot = preferred?.snapshot { return snapshot }
        if let reason = signedIn.lazy.compactMap(\.unavailableMessage).first {
            throw LimitsUnavailable(reason)
        }
        if signedIn.isEmpty {
            throw LimitsUnavailable("Sign in to \(provider.rawValue) in T3 to see quota.")
        }
        throw LimitsUnavailable("T3 has no recent quota data.")
    }

    func geminiInstance() throws -> String {
        let accounts = availableInstances(for: .gemini)
        guard accounts.count <= 1 else {
            throw LimitsUnavailable("Gemini quota requires a single Google sign-in in T3.")
        }
        guard let account = accounts.first else {
            throw LimitsUnavailable("Sign in to Antigravity with a Google account in T3.")
        }
        return account.instanceId
    }
}

// MARK: - Settings

enum AppearancePreference: String, CaseIterable, Identifiable {
    case system
    case light
    case dark

    var id: String { rawValue }

    var label: String {
        switch self {
        case .system: return "System"
        case .light: return "Light"
        case .dark: return "Dark"
        }
    }
}

/// How the popover lays out providers. Stored by raw value, so cases may be added but not renamed.
enum QuotaViewMode: String, CaseIterable {
    /// A card per provider with a bar, percent, and reset time for each window.
    case cards
    /// A square tile per window with the percent inside a ring gauge.
    case dashboard
    /// One line per provider with up to three windows inline.
    case compact
}

struct WidgetSettings: Equatable {
    var t3Home: String?
    var instances: [Provider: String] = [:]
    var hiddenProviders: Set<Provider> = []
    var appearance: AppearancePreference = .system
    var monochromeAccent = false
    /// Ask providers for quota directly (Claude Code's sign-in, the Codex CLI) instead of only reading T3's cache.
    var checkProvidersDirectly = true
    var viewMode: QuotaViewMode = .cards

    static func load(from defaults: UserDefaults = .standard) -> Self {
        var settings = Self(t3Home: nonEmpty(defaults.string(forKey: "T3Home")))
        for provider in Provider.allCases {
            settings.instances[provider] = nonEmpty(defaults.string(forKey: "\(provider.rawValue)Instance"))
        }
        let names = defaults.stringArray(forKey: "HiddenProviders") ?? []
        settings.hiddenProviders = Set(names.compactMap(Provider.init(rawValue:)))
        if settings.hiddenProviders.count == Provider.allCases.count {
            settings.hiddenProviders = []
        }
        if let rawAppearance = nonEmpty(defaults.string(forKey: "Appearance"))?.lowercased(),
           let appearance = AppearancePreference(rawValue: rawAppearance) {
            settings.appearance = appearance
        }
        settings.monochromeAccent = defaults.bool(forKey: "MonochromeAccent")
        settings.checkProvidersDirectly = defaults.object(forKey: "CheckProvidersDirectly") == nil || defaults.bool(forKey: "CheckProvidersDirectly")
        if let mode = defaults.string(forKey: "ViewMode").flatMap(QuotaViewMode.init(rawValue:)) {
            settings.viewMode = mode
        } else if defaults.bool(forKey: "CompactLayout") {
            // 1.1.0 stored the compact view as a flag.
            settings.viewMode = .compact
        }
        return settings
    }

    func save(to defaults: UserDefaults = .standard) {
        defaults.set(t3Home, forKey: "T3Home")
        for provider in Provider.allCases {
            defaults.set(instances[provider], forKey: "\(provider.rawValue)Instance")
        }
        defaults.set(hiddenProviders.map(\.rawValue).sorted(), forKey: "HiddenProviders")
        defaults.set(appearance.rawValue, forKey: "Appearance")
        defaults.set(monochromeAccent, forKey: "MonochromeAccent")
        defaults.set(checkProvidersDirectly, forKey: "CheckProvidersDirectly")
        defaults.set(viewMode.rawValue, forKey: "ViewMode")
        defaults.removeObject(forKey: "CompactLayout")
    }

    func requiresQuotaRefresh(comparedTo previous: WidgetSettings) -> Bool {
        t3Home != previous.t3Home
            || instances != previous.instances
            || hiddenProviders != previous.hiddenProviders
            || checkProvidersDirectly != previous.checkProvidersDirectly
    }

    func visibleProviders(in providers: [Provider]) -> [Provider] {
        providers.filter { !hiddenProviders.contains($0) }
    }
}
