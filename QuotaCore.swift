import CryptoKit
import Darwin
import Foundation

struct Limit: Identifiable {
    let id: String
    let label: String
    let remaining: Double
    let resets: Date?

    var resetLabel: String {
        guard let resets else { return remaining == 100 ? "Full quota available" : "Reset time unavailable" }
        if resets <= .now { return "Refresh to check reset" }
        let time = resets.formatted(date: .omitted, time: .shortened)
        if Calendar.current.isDateInToday(resets) { return "Resets at \(time)" }
        return "Resets \(resets.formatted(.dateTime.month(.abbreviated).day())) at \(time)"
    }
}

struct Snapshot {
    let checked: Date
    let limits: [Limit]
}

struct LimitsUnavailable: LocalizedError {
    let errorDescription: String?
    init(_ message: String) { errorDescription = message }
}

func parseDate(_ value: String?) -> Date? {
    guard let value else { return nil }
    let format = ISO8601DateFormatter()
    format.formatOptions.insert(.withFractionalSeconds)
    if let date = format.date(from: value) { return date }
    format.formatOptions.remove(.withFractionalSeconds)
    return format.date(from: value)
}

struct T3Cache: Decodable {
    struct Auth: Decodable {
        let status: String
        let type: String?
    }

    struct Usage: Decodable {
        struct Window: Decodable {
            let id: String
            let kind: String
            let label: String
            let windowDurationMins: Int?
            let usedPercent: Double
            let resetsAt: String?
        }
        let checkedAt: String
        let windows: [Window]
    }

    let instanceId: String
    let driver: String
    let enabled: Bool
    let auth: Auth?
    let usageLimits: Usage?

    var snapshot: Snapshot? {
        guard let usageLimits, let checked = parseDate(usageLimits.checkedAt) else { return nil }
        let order = ["session", "weekly", "monthly", "other"]
        let limits = usageLimits.windows.filter { $0.usedPercent.isFinite }
            .sorted { (order.firstIndex(of: $0.kind) ?? order.count) < (order.firstIndex(of: $1.kind) ?? order.count) }
            .map {
                let label = $0.windowDurationMins == 300 && $0.label == "Session" ? "5-hour limit" : $0.label
                return Limit(id: $0.id, label: label, remaining: min(100, max(0, 100 - $0.usedPercent)),
                             resets: parseDate($0.resetsAt))
            }
        return limits.isEmpty ? nil : Snapshot(checked: checked, limits: limits)
    }
}

struct T3Installation {
    let root: URL
    let caches: [T3Cache]
    let settings: WidgetSettings

    init(settings: WidgetSettings = .load()) {
        self.settings = settings
        let override = settings.t3Home ?? nonEmpty(ProcessInfo.processInfo.environment["T3CODE_HOME"])
        if let override, !override.isEmpty {
            root = URL(fileURLWithPath: (override as NSString).expandingTildeInPath, isDirectory: true)
        } else {
            root = FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent(".t3", isDirectory: true)
        }

        let cacheDirectory = root.appendingPathComponent("caches", isDirectory: true)
        let files = (try? FileManager.default.contentsOfDirectory(
            at: cacheDirectory, includingPropertiesForKeys: nil, options: .skipsHiddenFiles
        )) ?? []
        let decoder = JSONDecoder()
        caches = files.filter { $0.pathExtension == "json" }.compactMap { file in
            guard let data = try? Data(contentsOf: file),
                  let cache = try? decoder.decode(T3Cache.self, from: data),
                  cache.instanceId == file.deletingPathExtension().lastPathComponent else { return nil }
            return cache
        }.sorted { $0.instanceId < $1.instanceId }
    }

    var providers: [Provider] {
        let enabledDrivers = Set(caches.filter(\.enabled).map(\.driver))
        return Provider.allCases.filter { $0.showByDefault || enabledDrivers.contains($0.driver) }
    }

    func availableInstances(for provider: Provider) -> [T3Cache] {
        caches.filter {
            $0.enabled && $0.driver == provider.driver && $0.auth?.status == "authenticated" &&
                (provider == .gemini ? $0.auth?.type == "oauth-personal" : $0.snapshot != nil)
        }
    }

    private func instances(for provider: Provider) -> [T3Cache] {
        let candidates = availableInstances(for: provider)
        guard let selected = settings.instances[provider] else { return candidates }
        return candidates.filter { $0.instanceId == selected }
    }

    func cachedQuota(for provider: Provider) throws -> Snapshot {
        guard let snapshot = instances(for: provider).compactMap(\.snapshot).max(by: { $0.checked < $1.checked }) else {
            if settings.instances[provider] != nil {
                throw LimitsUnavailable("Selected \(provider.rawValue) instance has no quota data.")
            }
            throw LimitsUnavailable("T3 has no recent quota data.")
        }
        return snapshot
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

struct RuntimeRelease: Decodable { let releaseId: String }
struct RuntimeInstall: Decodable {
    struct Executable: Decodable { let name: String }
    let executable: Executable
    let version: String
}
struct AntigravityOutput: Decodable {
    struct Command: Decodable {
        struct Payload: Decodable {
            struct Group: Decodable {
                struct Bucket: Decodable {
                    let id: String?
                    let disabled: Bool?
                    let window: String?
                    let remaining_fraction: Double?
                    let reset_time: String?
                }
                let name: String?
                let buckets: [Bucket]
            }
            let groups: [Group]
        }
        let data: Payload
    }
    let num_turns: Int
    let command: Command
}

func geminiQuota(installation: T3Installation) throws -> Snapshot {
    let instance = try installation.geminiInstance()
    #if arch(arm64)
    let platform = "darwin-arm64"
    #elseif arch(x86_64)
    let platform = "darwin-x64"
    #endif
    let runtime = installation.root.appendingPathComponent("tools/antigravity-acp/\(platform)")
    let decoder = JSONDecoder()
    let active = try decoder.decode(RuntimeRelease.self, from: Data(contentsOf: runtime.appendingPathComponent("active.json")))
    guard active.releaseId.range(of: "^[a-f0-9]{64}$", options: .regularExpression) != nil else {
        throw LimitsUnavailable("T3’s Antigravity runtime could not be identified.")
    }
    let release = runtime.appendingPathComponent("versions/\(active.releaseId)")
    let install = try decoder.decode(RuntimeInstall.self, from: Data(contentsOf: release.appendingPathComponent(".install-complete.json")))
    guard install.version.compare("1.1.11", options: .numeric) != .orderedAscending,
          ["antigravity", "agy"].contains(install.executable.name) else {
        throw LimitsUnavailable("Update Antigravity in T3 to check quota.")
    }
    let profileID = SHA256.hash(data: Data(instance.utf8)).map { String(format: "%02x", $0) }.joined()
    let profile = installation.root.appendingPathComponent("userdata/providers/antigravity/\(profileID)")
    guard FileManager.default.fileExists(atPath: profile.path) else {
        throw LimitsUnavailable("Sign in to Antigravity in T3 first.")
    }

    let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
    try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: false)
    defer { try? FileManager.default.removeItem(at: directory) }

    var environment = ProcessInfo.processInfo.environment
    for key in ["GEMINI_API_KEY", "GOOGLE_API_KEY", "GOOGLE_APPLICATION_CREDENTIALS",
                "SSH_CONNECTION", "SSH_CLIENT", "SSH_TTY"] { environment.removeValue(forKey: key) }
    environment["GEMINI_HOME"] = profile.path
    environment["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true"

    let process = Process()
    let output = Pipe()
    process.executableURL = release.appendingPathComponent(install.executable.name)
    process.arguments = ["--print", "/usage", "--output-format", "json",
                         "--print-timeout", "15s", "--log-file", "/dev/null"]
    process.environment = environment
    process.currentDirectoryURL = directory
    process.standardInput = FileHandle.nullDevice
    process.standardError = FileHandle.nullDevice
    process.standardOutput = output
    try process.run()
    let timeout = DispatchWorkItem { [weak process] in
        if let process, process.isRunning { process.terminate() }
    }
    let killTimeout = DispatchWorkItem { [weak process] in
        if let process, process.isRunning { kill(process.processIdentifier, SIGKILL) }
    }
    DispatchQueue.global().asyncAfter(deadline: .now() + 20, execute: timeout)
    DispatchQueue.global().asyncAfter(deadline: .now() + 22, execute: killTimeout)
    defer {
        timeout.cancel()
        killTimeout.cancel()
    }
    let bytes = output.fileHandleForReading.readDataToEndOfFile()
    process.waitUntilExit()
    guard process.terminationStatus == 0 else {
        throw LimitsUnavailable("Gemini quota unavailable. Check your T3 sign-in and retry.")
    }
    let result = try decoder.decode(AntigravityOutput.self, from: bytes)
    let sharedIDs = ["5h": "gemini-5h", "weekly": "gemini-weekly"]
    let groups = result.command.data.groups
    let shared = groups.first { group in
        group.buckets.contains { sharedIDs.values.contains($0.id ?? "") }
    } ?? groups.first { $0.name?.caseInsensitiveCompare("Gemini Models") == .orderedSame }
    guard result.num_turns == 0, let shared else {
        throw LimitsUnavailable("Antigravity did not return Gemini quota.")
    }

    let limits = ["5h", "weekly"].compactMap { window -> Limit? in
        let eligible = shared.buckets.filter {
            $0.window == window && $0.disabled != true && (0...1).contains($0.remaining_fraction ?? -1)
        }
        guard let bucket = eligible.first(where: { $0.id == sharedIDs[window] }) ?? eligible.first,
              let remaining = bucket.remaining_fraction else {
            return nil
        }
        let resets = parseDate(bucket.reset_time).flatMap { $0.timeIntervalSince1970 > 0 ? $0 : nil }
        return Limit(id: window, label: window == "5h" ? "5-hour limit" : "Weekly limit",
                     remaining: remaining * 100, resets: resets)
    }
    guard !limits.isEmpty else { throw LimitsUnavailable("Antigravity reported no quota windows.") }
    return Snapshot(checked: .now, limits: limits)
}

enum Provider: String, CaseIterable, Identifiable {
    case codex = "Codex", claude = "Claude", gemini = "Gemini"
    case cursor = "Cursor", grok = "Grok", openCode = "OpenCode", muse = "Muse Code"

    var id: String { rawValue }
    var showByDefault: Bool {
        self == .codex || self == .claude || self == .gemini
    }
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

func nonEmpty(_ value: String?) -> String? {
    guard let trimmed = value?.trimmingCharacters(in: .whitespacesAndNewlines),
          !trimmed.isEmpty else { return nil }
    return trimmed
}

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

struct WidgetSettings: Equatable {
    var t3Home: String?
    var instances: [Provider: String] = [:]
    var hiddenProviders: Set<Provider> = []
    var appearance: AppearancePreference = .system
    var monochromeAccent = false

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
    }

    func requiresQuotaRefresh(comparedTo previous: WidgetSettings) -> Bool {
        t3Home != previous.t3Home
            || instances != previous.instances
            || hiddenProviders != previous.hiddenProviders
    }

    func visibleProviders(in providers: [Provider]) -> [Provider] {
        providers.filter { !hiddenProviders.contains($0) }
    }
}
