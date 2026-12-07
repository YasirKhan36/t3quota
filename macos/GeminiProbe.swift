import CryptoKit
import Darwin
import Foundation

/// Asks the Antigravity CLI for Gemini quota (`agy --print /usage`).
///
/// Antigravity keeps its Google sign-in in the login Keychain, not in its home folder, so any `agy`
/// can report quota. With one Google account in T3, the probe keeps using T3's runtime and profile.
/// Otherwise it uses a standalone `agy` (or T3's binary) with Antigravity's own default home.
enum GeminiProbe {
    static let timeout: TimeInterval = 20

    /// Runs the probe off the main thread. Cancelling the calling task terminates the process.
    static func fetch(_ context: ReaderContext) async throws -> Snapshot {
        let handle = ProcessHandle()
        return try await withTaskCancellationHandler {
            try await Task.detached(priority: .utility) {
                try fetchBlocking(context, handle: handle)
            }.value
        } onCancel: {
            handle.terminate()
        }
    }

    /// Blocking form, for callers already off the main thread.
    static func fetchBlocking(_ context: ReaderContext, handle: ProcessHandle = ProcessHandle()) throws -> Snapshot {
        let process = try makeProcess(plan(context), environment: context.environment)
        let directory = process.currentDirectoryURL!
        defer { try? FileManager.default.removeItem(at: directory) }

        let output = Pipe()
        process.standardOutput = output
        try handle.start(process)
        let timeout = DispatchWorkItem { handle.terminate(timedOut: true) }
        DispatchQueue.global().asyncAfter(deadline: .now() + Self.timeout, execute: timeout)
        defer { timeout.cancel() }

        let bytes = output.fileHandleForReading.readDataToEndOfFile()
        process.waitUntilExit()
        if handle.isCancelled { throw CancellationError() }
        if handle.didTimeOut { throw LimitsUnavailable("Antigravity took too long to report Gemini quota.") }
        guard process.terminationReason == .exit, process.terminationStatus == 0 else {
            throw LimitsUnavailable("Antigravity couldn’t report Gemini quota. Check that you’re signed in and retry.")
        }
        return try parse(bytes, checked: .now)
    }

    /// Which `agy` to run, and with which home folder (`nil` keeps Antigravity's default).
    struct Launch: Equatable {
        let executable: URL
        let home: URL?
    }

    static func plan(_ context: ReaderContext) throws -> Launch {
        let installation = context.installation
        let t3Accounts = installation.availableInstances(for: .gemini)
        guard t3Accounts.count <= 1 else {
            throw LimitsUnavailable("Gemini quota requires a single Google sign-in in T3.")
        }
        let standalone = context.findExecutable(named: ["agy", "antigravity"])

        if let account = t3Accounts.first {
            let profileID = SHA256.hash(data: Data(account.instanceId.utf8)).map { String(format: "%02x", $0) }.joined()
            let profile = installation.root.appendingPathComponent("userdata/providers/antigravity/\(profileID)")
            guard FileManager.default.fileExists(atPath: profile.path) else {
                throw LimitsUnavailable("Sign in to Antigravity in T3 first.")
            }
            do {
                return Launch(executable: try t3Runtime(installation), home: profile)
            } catch {
                guard let standalone else { throw error }
                return Launch(executable: standalone, home: profile)
            }
        }

        guard let executable = standalone ?? (try? t3Runtime(installation)) else {
            throw LimitsUnavailable("Install the Antigravity CLI (agy) or T3 Code to check Gemini quota.")
        }
        guard context.keychainHasItem("gemini", "antigravity") else {
            throw LimitsUnavailable("Sign in to Antigravity (run agy) to see Gemini quota.")
        }
        return Launch(executable: executable, home: nil)
    }

    /// T3's managed runtime, validated against the release T3 marked active.
    static func t3Runtime(_ installation: T3Installation) throws -> URL {
        #if arch(arm64)
        let platform = "darwin-arm64"
        #elseif arch(x86_64)
        let platform = "darwin-x64"
        #endif
        let runtime = installation.root.appendingPathComponent("tools/antigravity-acp/\(platform)")
        let decoder = JSONDecoder()
        guard let activeData = try? Data(contentsOf: runtime.appendingPathComponent("active.json")),
              let active = try? decoder.decode(RuntimeRelease.self, from: activeData),
              active.releaseId.range(of: "^[a-f0-9]{64}$", options: .regularExpression) != nil else {
            throw LimitsUnavailable("T3’s Antigravity runtime could not be identified.")
        }
        let release = runtime.appendingPathComponent("versions/\(active.releaseId)")
        guard let installData = try? Data(contentsOf: release.appendingPathComponent(".install-complete.json")),
              let install = try? decoder.decode(RuntimeInstall.self, from: installData) else {
            throw LimitsUnavailable("T3’s Antigravity runtime could not be identified.")
        }
        guard install.version.compare("1.1.11", options: .numeric) != .orderedAscending,
              ["antigravity", "agy"].contains(install.executable.name) else {
            throw LimitsUnavailable("Update Antigravity in T3 to check quota.")
        }
        return release.appendingPathComponent(install.executable.name)
    }

    static func makeProcess(_ launch: Launch, environment base: [String: String]) throws -> Process {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: false)

        var environment = base
        for key in ["GEMINI_API_KEY", "GOOGLE_API_KEY", "GOOGLE_APPLICATION_CREDENTIALS",
                    "SSH_CONNECTION", "SSH_CLIENT", "SSH_TTY"] { environment.removeValue(forKey: key) }
        if let home = launch.home { environment["GEMINI_HOME"] = home.path }
        environment["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true"

        let process = Process()
        process.executableURL = launch.executable
        process.arguments = ["--print", "/usage", "--output-format", "json",
                             "--print-timeout", "15s", "--log-file", "/dev/null"]
        process.environment = environment
        process.currentDirectoryURL = directory
        process.standardInput = FileHandle.nullDevice
        process.standardError = FileHandle.nullDevice
        return process
    }

    static func parse(_ bytes: Data, checked: Date) throws -> Snapshot {
        guard let result = try? JSONDecoder().decode(AntigravityOutput.self, from: bytes) else {
            throw LimitsUnavailable("Antigravity did not return Gemini quota.")
        }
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
            return Limit(id: window, label: window == "5h" ? "5-hour limit" : "Weekly",
                         remaining: remaining * 100, resets: resets)
        }
        guard !limits.isEmpty else { throw LimitsUnavailable("Antigravity reported no quota windows.") }
        return Snapshot(checked: checked, limits: limits)
    }
}

/// Owns the running process so another thread can stop it: SIGTERM, then SIGKILL two seconds later.
final class ProcessHandle: @unchecked Sendable {
    private let lock = NSLock()
    private var process: Process?
    private var cancelled = false
    private var timedOut = false

    var isCancelled: Bool { lock.withLock { cancelled } }
    var didTimeOut: Bool { lock.withLock { timedOut } }

    func start(_ process: Process) throws {
        try lock.withLock {
            if cancelled { throw CancellationError() }
            self.process = process
            try process.run()
        }
    }

    func terminate(timedOut: Bool = false) {
        let process: Process? = lock.withLock {
            if timedOut { self.timedOut = true } else { cancelled = true }
            return self.process
        }
        guard let process, process.isRunning else { return }
        process.terminate()
        let pid = process.processIdentifier
        DispatchQueue.global().asyncAfter(deadline: .now() + 2) { [weak process] in
            if let process, process.isRunning { kill(pid, SIGKILL) }
        }
    }
}

private struct RuntimeRelease: Decodable { let releaseId: String }
private struct RuntimeInstall: Decodable {
    struct Executable: Decodable { let name: String }
    let executable: Executable
    let version: String
}
private struct AntigravityOutput: Decodable {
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
