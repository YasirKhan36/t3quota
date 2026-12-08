import Foundation

/// Where a provider's numbers came from.
enum QuotaSource: Equatable {
    /// Asked the provider directly.
    case live
    /// Read from the file T3 Code last wrote.
    case t3Cache

    var description: String {
        switch self {
        case .live: return "Checked with the provider directly"
        case .t3Cache: return "Read from T3 Code"
        }
    }

    var shortName: String {
        switch self {
        case .live: return "Direct"
        case .t3Cache: return "T3 Code"
        }
    }
}

/// What a live reader gets to work with. `installation` describes T3 when it is installed; readers
/// use it only to find binaries and profiles, never as a requirement unless they say so.
struct ReaderContext: Sendable {
    let installation: T3Installation
    let environment: [String: String]
    let home: URL
    /// Whether the login Keychain holds an item for (service, account). Checks existence only.
    let keychainHasItem: @Sendable (String, String) -> Bool

    init(installation: T3Installation,
         environment: [String: String] = ProcessInfo.processInfo.environment,
         home: URL = FileManager.default.homeDirectoryForCurrentUser,
         keychainHasItem: @escaping @Sendable (String, String) -> Bool = Keychain.hasItem) {
        self.installation = installation
        self.environment = environment
        self.home = home
        self.keychainHasItem = keychainHasItem
    }

    /// The first executable with one of these names on PATH or in the usual install folders.
    /// GUI apps get a minimal PATH, so the common folders are searched explicitly.
    func findExecutable(named names: [String]) -> URL? {
        var folders = (environment["PATH"] ?? "").split(separator: ":").map(String.init)
        folders += ["/opt/homebrew/bin", "/usr/local/bin",
                    home.appendingPathComponent(".local/bin").path,
                    home.appendingPathComponent(".npm-global/bin").path,
                    home.appendingPathComponent(".bun/bin").path]
        for folder in folders {
            for name in names {
                let candidate = URL(fileURLWithPath: folder).appendingPathComponent(name)
                if FileManager.default.isExecutableFile(atPath: candidate.path) { return candidate }
            }
        }
        return nil
    }
}

/// Reads the login Keychain through `/usr/bin/security`, the same way Claude Code and Antigravity's
/// own tools are read, so macOS doesn't ask the user to approve t3quota (whose ad-hoc signature
/// changes with every build).
enum Keychain {
    @Sendable static func hasItem(service: String, account: String) -> Bool {
        run(["find-generic-password", "-s", service, "-a", account]) != nil
    }

    static func password(service: String, account: String) -> Data? {
        guard let data = run(["find-generic-password", "-s", service, "-a", account, "-w"]) else { return nil }
        let trimmed = String(decoding: data, as: UTF8.self).trimmingCharacters(in: .whitespacesAndNewlines)
        return trimmed.isEmpty ? nil : Data(trimmed.utf8)
    }

    private static func run(_ arguments: [String]) -> Data? {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/usr/bin/security")
        process.arguments = arguments
        let output = Pipe()
        process.standardOutput = output
        process.standardError = FileHandle.nullDevice
        process.standardInput = FileHandle.nullDevice
        guard (try? process.run()) != nil else { return nil }
        let data = output.fileHandleForReading.readDataToEndOfFile()
        process.waitUntilExit()
        return process.terminationStatus == 0 ? data : nil
    }
}

/// Asks one provider for its current quota.
protocol LiveReader: Sendable {
    /// How often to check in the background.
    var backgroundInterval: TimeInterval { get }
    func fetch(_ context: ReaderContext) async throws -> Snapshot
}

enum LiveReaders {
    static let standard: [Provider: any LiveReader] = [
        .claude: ClaudeReader(),
        .codex: CodexReader(),
        .gemini: GeminiReader(),
    ]
}

/// Labels windows the same way whichever source they came from.
func windowLabel(durationMins: Int?, fallback: String) -> String {
    switch durationMins {
    case 300: return "5-hour limit"
    case 10080: return "Weekly"
    case let minutes? where minutes > 0 && minutes % 1440 == 0: return "\(minutes / 1440)-day limit"
    case let minutes? where minutes > 0 && minutes % 60 == 0: return "\(minutes / 60)-hour limit"
    default: return fallback
    }
}

// MARK: - Claude

/// Reads Claude Code's own sign-in and asks Anthropic for usage, as Claude Code's `/usage` does.
///
/// The token is only read, never refreshed: refreshing rotates the refresh token and would sign
/// Claude Code out. When the token has expired, the store falls back to T3's numbers until Claude
/// Code renews it.
struct ClaudeReader: LiveReader {
    let backgroundInterval: TimeInterval = 5 * 60
    static let endpoint = URL(string: "https://api.anthropic.com/api/oauth/usage")!
    static let expired = "Claude Code’s sign-in has expired. Open Claude Code to renew it."

    func fetch(_ context: ReaderContext) async throws -> Snapshot {
        let credentials = try await Task.detached { try Self.credentials(context) }.value
        if let expiresAt = credentials.expiresAt, Date(timeIntervalSince1970: expiresAt / 1000) <= Date() {
            throw LimitsUnavailable(Self.expired)
        }

        var request = URLRequest(url: Self.endpoint, timeoutInterval: 10)
        request.setValue("Bearer \(credentials.accessToken)", forHTTPHeaderField: "Authorization")
        request.setValue("oauth-2025-04-20", forHTTPHeaderField: "anthropic-beta")
        request.setValue("t3quota", forHTTPHeaderField: "User-Agent")
        let data: Data
        let response: URLResponse
        do {
            (data, response) = try await URLSession.shared.data(for: request)
        } catch is CancellationError {
            throw CancellationError()
        } catch let error as URLError where error.code == .cancelled {
            throw CancellationError()
        } catch {
            throw LimitsUnavailable("Couldn’t reach Anthropic to check Claude quota.")
        }
        switch (response as? HTTPURLResponse)?.statusCode ?? 0 {
        case 200: break
        case 401, 403: throw LimitsUnavailable(Self.expired)
        case 429: throw LimitsUnavailable("Anthropic asked t3quota to check less often. It will retry shortly.")
        case let status: throw LimitsUnavailable("Anthropic returned an error (\(status)) for Claude quota.")
        }
        return try Self.parse(data, checked: Date())
    }

    struct Credentials: Decodable {
        let accessToken: String
        let expiresAt: Double?
    }

    private struct CredentialsFile: Decodable {
        let claudeAiOauth: Credentials?
    }

    /// Claude Code keeps its sign-in in the login Keychain on macOS, and in `.credentials.json` elsewhere.
    static func credentials(_ context: ReaderContext) throws -> Credentials {
        let configDir = nonEmpty(context.environment["CLAUDE_CONFIG_DIR"]).map { URL(fileURLWithPath: $0) }
            ?? context.home.appendingPathComponent(".claude")
        var sources: [Data] = []
        if configDir.standardizedFileURL == context.home.appendingPathComponent(".claude").standardizedFileURL,
           let keychain = Keychain.password(service: "Claude Code-credentials", account: NSUserName()) {
            sources.append(keychain)
        }
        if let file = try? Data(contentsOf: configDir.appendingPathComponent(".credentials.json")) {
            sources.append(file)
        }
        for data in sources {
            if let credentials = try? JSONDecoder().decode(CredentialsFile.self, from: data).claudeAiOauth,
               !credentials.accessToken.isEmpty {
                return credentials
            }
        }
        throw LimitsUnavailable("Sign in to Claude Code to see Claude quota.")
    }

    private struct UsageResponse: Decodable {
        struct Window: Decodable {
            let utilization: Double?
            let utilization_precise: Double?
            let resets_at: String?
        }
        let five_hour: Window?
        let seven_day: Window?
        let seven_day_opus: Window?
        let seven_day_sonnet: Window?
    }

    static func parse(_ data: Data, checked: Date) throws -> Snapshot {
        guard let usage = try? JSONDecoder().decode(UsageResponse.self, from: data) else {
            throw LimitsUnavailable("Anthropic’s response didn’t include Claude quota.")
        }
        let windows: [(String, String, UsageResponse.Window?)] = [
            ("five_hour", "5-hour limit", usage.five_hour),
            ("seven_day", "Weekly", usage.seven_day),
            ("seven_day_opus", "Weekly (Opus)", usage.seven_day_opus),
            ("seven_day_sonnet", "Weekly (Sonnet)", usage.seven_day_sonnet),
        ]
        let limits = windows.compactMap { id, label, window -> Limit? in
            guard let used = window?.utilization_precise ?? window?.utilization, used.isFinite else { return nil }
            return Limit(id: id, label: label, remaining: min(100, max(0, 100 - used)),
                         resets: parseDate(window?.resets_at))
        }
        guard !limits.isEmpty else { throw LimitsUnavailable("Anthropic reported no Claude quota windows.") }
        return Snapshot(checked: checked, limits: limits)
    }
}

// MARK: - Codex

/// Asks the Codex CLI (`codex app-server`, `account/rateLimits/read`). Codex manages its own sign-in
/// and token refresh, so t3quota never handles a ChatGPT token.
struct CodexReader: LiveReader {
    let backgroundInterval: TimeInterval = 5 * 60
    static let timeout: TimeInterval = 15

    func fetch(_ context: ReaderContext) async throws -> Snapshot {
        let handle = ProcessHandle()
        return try await withTaskCancellationHandler {
            try await Task.detached(priority: .utility) {
                try Self.fetchBlocking(context, handle: handle)
            }.value
        } onCancel: {
            handle.terminate()
        }
    }

    /// The first `codex` found: on PATH and the usual install folders, then T3's managed copy.
    static func executable(_ context: ReaderContext) -> URL? {
        if let found = context.findExecutable(named: ["codex"]) { return found }
        let fileManager = FileManager.default
        let tools = context.installation.root.appendingPathComponent("tools/codex")
        struct Active: Decodable { let version: String }
        if let data = try? Data(contentsOf: tools.appendingPathComponent("active.json")),
           let active = try? JSONDecoder().decode(Active.self, from: data),
           active.version.range(of: "^[0-9]+(\\.[0-9A-Za-z+-]+)*$", options: .regularExpression) != nil {
            let candidate = tools.appendingPathComponent("\(active.version)/bin/codex")
            if fileManager.isExecutableFile(atPath: candidate.path) { return candidate }
        }
        return nil
    }

    static func fetchBlocking(_ context: ReaderContext, handle: ProcessHandle) throws -> Snapshot {
        guard let executable = executable(context) else {
            throw LimitsUnavailable("Install the Codex CLI or T3 Code to check Codex quota.")
        }
        let codexHome = nonEmpty(context.environment["CODEX_HOME"]).map { URL(fileURLWithPath: $0) }
            ?? context.home.appendingPathComponent(".codex")
        guard FileManager.default.fileExists(atPath: codexHome.appendingPathComponent("auth.json").path) else {
            throw LimitsUnavailable("Sign in to Codex to see Codex quota.")
        }

        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: false)
        defer { try? FileManager.default.removeItem(at: directory) }

        let process = Process()
        process.executableURL = executable
        process.arguments = ["app-server"]
        var environment = context.environment
        environment["CODEX_HOME"] = codexHome.path
        process.environment = environment
        process.currentDirectoryURL = directory
        let input = Pipe()
        let output = Pipe()
        process.standardInput = input
        process.standardOutput = output
        process.standardError = FileHandle.nullDevice
        try handle.start(process)
        defer { handle.terminate() }

        let timeout = DispatchWorkItem { handle.terminate(timedOut: true) }
        DispatchQueue.global().asyncAfter(deadline: .now() + Self.timeout, execute: timeout)
        defer { timeout.cancel() }

        let messages: [[String: Any]] = [
            ["id": 1, "method": "initialize", "params": ["clientInfo": ["name": "t3quota", "version": "1"]]],
            ["method": "initialized"],
            ["id": 2, "method": "account/rateLimits/read"],
        ]
        for message in messages {
            var line = try JSONSerialization.data(withJSONObject: message)
            line.append(0x0A)
            try? input.fileHandleForWriting.write(contentsOf: line)
        }

        var buffer = Data()
        let reader = output.fileHandleForReading
        while true {
            let chunk = reader.availableData
            if chunk.isEmpty { break }
            buffer.append(chunk)
            while let newline = buffer.firstIndex(of: 0x0A) {
                let line = buffer[buffer.startIndex..<newline]
                buffer.removeSubrange(buffer.startIndex...newline)
                guard let object = try? JSONSerialization.jsonObject(with: line) as? [String: Any],
                      (object["id"] as? Int) == 2 else { continue }
                if object["error"] != nil {
                    throw LimitsUnavailable("Codex couldn’t read your rate limits. Check that Codex is signed in.")
                }
                return try parse(object["result"], checked: Date())
            }
        }
        if handle.isCancelled { throw CancellationError() }
        if handle.didTimeOut { throw LimitsUnavailable("Codex took too long to report quota.") }
        throw LimitsUnavailable("Codex stopped before reporting quota.")
    }

    static func parse(_ result: Any?, checked: Date) throws -> Snapshot {
        guard let result = result as? [String: Any], let rateLimits = result["rateLimits"] as? [String: Any] else {
            throw LimitsUnavailable("Codex didn’t report rate limits for this account.")
        }
        let limits = [("primary", "Session"), ("secondary", "Weekly")].compactMap { key, fallback -> Limit? in
            guard let window = rateLimits[key] as? [String: Any],
                  let used = (window["usedPercent"] as? NSNumber)?.doubleValue, used.isFinite else { return nil }
            let minutes = (window["windowDurationMins"] as? NSNumber)?.intValue
            let resets = (window["resetsAt"] as? NSNumber).map { Date(timeIntervalSince1970: $0.doubleValue) }
            return Limit(id: key, label: windowLabel(durationMins: minutes, fallback: fallback),
                         remaining: min(100, max(0, 100 - used)), resets: resets)
        }
        guard !limits.isEmpty else { throw LimitsUnavailable("Codex didn’t report rate limits for this account.") }
        return Snapshot(checked: checked, limits: limits)
    }
}

// MARK: - Gemini

/// Gemini through the Antigravity CLI: standalone `agy` or T3's runtime. See `GeminiProbe`.
struct GeminiReader: LiveReader {
    let backgroundInterval: TimeInterval = 10 * 60

    func fetch(_ context: ReaderContext) async throws -> Snapshot {
        try await GeminiProbe.fetch(context)
    }
}
