import AppKit
import Foundation

// A dependency-free test runner: `bash macos/test.sh`. Builds with the app's core sources only.

nonisolated(unsafe) private var failures = 0
nonisolated(unsafe) private var passes = 0

private func check(_ condition: @autoclosure () -> Bool, _ message: String, file: StaticString = #file, line: UInt = #line) {
    if condition() {
        passes += 1
    } else {
        failures += 1
        print("FAIL \(file):\(line): \(message)")
    }
}

private func date(_ value: String) -> Date { parseDate(value)! }

private let repo = URL(fileURLWithPath: #filePath)
    .deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
private let fixtureHome = repo.appendingPathComponent("tests/fixtures/t3-home")

private func fixtureInstallation(_ configure: (inout WidgetSettings) -> Void = { _ in }) -> T3Installation {
    var settings = WidgetSettings(t3Home: fixtureHome.path)
    configure(&settings)
    return T3Installation(settings: settings)
}

// MARK: Shared fixtures (also used by the Windows suite)

private func testSharedFixtures() throws {
    let data = try Data(contentsOf: repo.appendingPathComponent("tests/fixtures/expected.json"))
    let expected = try JSONSerialization.jsonObject(with: data) as! [String: Any]
    let now = date(expected["now"] as! String)
    check(Staleness.threshold == (expected["staleAfterMinutes"] as! Double) * 60, "stale threshold matches fixture")

    let installation = fixtureInstallation()
    check(installation.providers.map(\.rawValue) == expected["providers"] as! [String],
          "providers: \(installation.providers.map(\.rawValue))")
    check(installation.unreadable.sorted() == (expected["unreadable"] as! [String]).sorted(),
          "unreadable: \(installation.unreadable)")

    func verify(_ name: String, _ spec: [String: Any], _ installation: T3Installation) {
        let provider = Provider(rawValue: name.components(separatedBy: "=")[0])!
        do {
            let snapshot = try installation.cachedQuota(for: provider)
            check(spec["error"] == nil, "\(name): expected error \(spec["error"] ?? "")")
            if let stale = spec["stale"] as? Bool {
                check(Staleness.isStale(snapshot, at: now) == stale, "\(name): stale should be \(stale)")
            }
            let limits = spec["limits"] as? [[String: Any]] ?? []
            check(snapshot.limits.count == limits.count, "\(name): \(snapshot.limits.count) limits, expected \(limits.count)")
            for (limit, want) in zip(snapshot.limits, limits) {
                check(limit.id == want["id"] as! String, "\(name): id \(limit.id)")
                check(limit.label == want["label"] as! String, "\(name): label \(limit.label)")
                check(limit.remaining == want["remaining"] as! Double, "\(name): remaining \(limit.remaining)")
                check(limit.remaining(at: now) == want["remainingNow"] as! Double, "\(name): remainingNow \(limit.remaining(at: now))")
                check(limit.hasReset(at: now) == want["hasReset"] as! Bool, "\(name): hasReset")
            }
        } catch {
            let text = message(for: error, fallback: "\(error)")
            check(spec["error"] as? String == text, "\(name): unexpected error \(text)")
        }
    }

    for (name, spec) in expected["cachedQuota"] as! [String: [String: Any]] {
        verify(name, spec, installation)
    }
    for (key, spec) in expected["pinned"] as! [String: [String: Any]] {
        let parts = key.components(separatedBy: "=")
        let pinned = fixtureInstallation { $0.instances[Provider(rawValue: parts[0])!] = parts[1] }
        verify(key, spec, pinned)
    }
}

// MARK: Core behavior

private func testResetAndAgeLabels() {
    let now = date("2026-12-07T10:00:00Z")
    let past = Limit(id: "s", label: "Session", remaining: 12, resets: date("2026-12-07T09:30:00Z"))
    check(past.hasReset(at: now), "past reset is detected")
    check(past.remaining(at: now) == 100, "a reset window reads as full")
    check(past.resetLabel(at: now).contains("waiting for new numbers"), "reset label says it is waiting")

    let future = Limit(id: "w", label: "Weekly", remaining: 40, resets: date("2026-12-07T12:00:00Z"))
    check(!future.hasReset(at: now) && future.remaining(at: now) == 40, "future reset leaves remaining alone")
    check(Snapshot(checked: now, limits: [past, future]).lowestRemaining(at: now) == 40, "lowest uses projected values")

    check(Staleness.ageLabel(since: now.addingTimeInterval(-20), at: now) == "Checked just now", "just now")
    check(Staleness.ageLabel(since: now.addingTimeInterval(-7 * 60), at: now) == "Checked 7 min ago", "minutes")
    check(Staleness.ageLabel(since: now.addingTimeInterval(-3 * 3600), at: now) == "Checked 3 hr ago", "hours")
    check(Staleness.shortAgeLabel(since: now.addingTimeInterval(-45), at: now) == nil, "fresh age is omitted on dashboard")
    check(Staleness.shortAgeLabel(since: now.addingTimeInterval(-7 * 60), at: now) == "7m", "short minutes")
    check(Staleness.shortAgeLabel(since: now.addingTimeInterval(-3 * 3600), at: now) == "3h", "short hours")
    check(Staleness.shortAgeLabel(since: now.addingTimeInterval(-48 * 3600), at: now) == "2d", "short days")
    check(past.shortResetLabel(at: now) == "Reset", "past short reset")
    check(future.shortResetLabel(at: now) == "Resets in 2h", "hours short reset")
    check(Limit(id: "m", label: "5-hour limit", remaining: 50, resets: now.addingTimeInterval(35 * 60)).shortResetLabel(at: now) == "Resets in 35m", "minutes short reset")
    check(Limit(id: "d", label: "Weekly", remaining: 50, resets: now.addingTimeInterval(72 * 3600)).shortResetLabel(at: now) == "Resets in 3d", "days short reset")
    check(Limit(id: "r", label: "Weekly", remaining: 50, resets: now.addingTimeInterval(4 * 86400 - 60)).shortResetLabel(at: now) == "Resets in 4d", "days round to the nearest day")
    check(Limit(id: "r", label: "5-hour limit", remaining: 50, resets: now.addingTimeInterval(100 * 60)).shortResetLabel(at: now) == "Resets in 2h", "hours round to the nearest hour")
    check(Limit(id: "r", label: "5-hour limit", remaining: 50, resets: now.addingTimeInterval(3590)).shortResetLabel(at: now) == "Resets in 1h", "59.8 minutes reads as an hour")
    check(Limit(id: "r", label: "Weekly", remaining: 50, resets: now.addingTimeInterval(23.8 * 3600)).shortResetLabel(at: now) == "Resets in 1d", "23.8 hours reads as a day")
    check(Limit(id: "n", label: "Pro", remaining: 100, resets: nil).shortResetLabel(at: now) == "Reset unknown", "missing reset shows unknown short label")
    check(Limit(id: "n", label: "Pro", remaining: 100, resets: nil).resetLabel(at: now) == "Reset time unavailable", "missing reset shows unavailable full label")
    let snapshot = Snapshot(checked: now.addingTimeInterval(-16 * 60), limits: [future])
    check(Staleness.isStale(snapshot, at: now), "16 minutes is stale")
    check(!Staleness.isStale(Snapshot(checked: now.addingTimeInterval(-60), limits: [future]), at: now), "1 minute is fresh")
}

private func testGeminiParse() {
    let output = """
    {"num_turns":0,"command":{"data":{"groups":[
      {"name":"Claude and GPT models","buckets":[{"id":"3p-weekly","window":"weekly","remaining_fraction":0.1}]},
      {"name":"Gemini Models","buckets":[
        {"id":"gemini-5h","window":"5h","remaining_fraction":0.75,"reset_time":"2026-12-07T12:00:00Z"},
        {"id":"gemini-weekly","window":"weekly","remaining_fraction":0.5}]}]}}}
    """
    let snapshot = try? GeminiProbe.parse(Data(output.utf8), checked: .now)
    check(snapshot?.limits.map(\.remaining) == [75, 50], "gemini parse picks Gemini buckets")
    check((try? GeminiProbe.parse(Data("not json".utf8), checked: .now)) == nil, "garbage is rejected")
}

// MARK: Live reader parsing

private func testReaderParsing() {
    let claude = """
    {"five_hour":{"utilization":47.0,"utilization_precise":46.4,"resets_at":"2026-12-07T06:00:00.611532+00:00"},
     "seven_day":{"utilization":13.0,"resets_at":"2026-12-13T13:00:00.611558+00:00"},
     "seven_day_opus":null,"seven_day_sonnet":{"utilization":2},"unknown_future_key":{"x":1}}
    """
    let snapshot = try? ClaudeReader.parse(Data(claude.utf8), checked: .now)
    check(snapshot?.limits.map(\.label) == ["5-hour limit", "Weekly", "Weekly (Sonnet)"], "claude labels")
    check(snapshot?.limits.first?.remaining == 100 - 46.4, "claude prefers the precise utilization")
    check(snapshot?.limits.first?.resets != nil, "claude parses microsecond reset times")
    check((try? ClaudeReader.parse(Data("{}".utf8), checked: .now)) == nil, "claude with no windows is an error")

    let codex: [String: Any] = ["rateLimits": [
        "primary": ["usedPercent": 23, "windowDurationMins": 300, "resetsAt": 1796617149],
        "secondary": ["usedPercent": 35, "windowDurationMins": 10080, "resetsAt": 1797065189],
    ]]
    let codexSnapshot = try? CodexReader.parse(codex, checked: .now)
    check(codexSnapshot?.limits.map(\.label) == ["5-hour limit", "Weekly"], "codex labels")
    check(codexSnapshot?.limits.map(\.remaining) == [77, 65], "codex remaining")
    check(codexSnapshot?.limits.first?.resets == Date(timeIntervalSince1970: 1796617149), "codex epoch resets")
    check((try? CodexReader.parse(["rateLimits": [:]], checked: .now)) == nil, "codex with no windows is an error")
}

// MARK: Gemini launch plan

private func testGeminiPlan() throws {
    let fileManager = FileManager.default
    let scratch = fileManager.temporaryDirectory.appendingPathComponent("t3quota-plan-\(UUID().uuidString)")
    defer { try? fileManager.removeItem(at: scratch) }
    let emptyT3 = scratch.appendingPathComponent("no-t3")
    let bin = scratch.appendingPathComponent("bin")
    try fileManager.createDirectory(at: bin, withIntermediateDirectories: true)
    try fileManager.createDirectory(at: emptyT3, withIntermediateDirectories: true)
    let agy = bin.appendingPathComponent("agy")
    try Data("#!/bin/sh\n".utf8).write(to: agy)
    try fileManager.setAttributes([.posixPermissions: 0o755], ofItemAtPath: agy.path)

    func context(t3: URL, path: String, signedIn: Bool) -> ReaderContext {
        ReaderContext(installation: T3Installation(settings: WidgetSettings(t3Home: t3.path)),
                      environment: ["PATH": path], home: scratch,
                      keychainHasItem: { service, account in signedIn && service == "gemini" && account == "antigravity" })
    }
    func error(_ context: ReaderContext) -> String? {
        do { _ = try GeminiProbe.plan(context); return nil } catch { return message(for: error, fallback: "\(error)") }
    }

    let standalone = try? GeminiProbe.plan(context(t3: emptyT3, path: bin.path, signedIn: true))
    check(standalone == GeminiProbe.Launch(executable: agy, home: nil), "without T3, a standalone agy runs with its own home")
    check(error(context(t3: emptyT3, path: bin.path, signedIn: false)) == "Sign in to Antigravity (run agy) to see Gemini quota.",
          "without a Keychain sign-in, say how to sign in")
    check(error(context(t3: emptyT3, path: "/nonexistent", signedIn: true)) == "Install the Antigravity CLI (agy) or T3 Code to check Gemini quota.",
          "without any agy, say what to install")
    check(error(context(t3: fixtureHome, path: bin.path, signedIn: true)) == "Sign in to Antigravity in T3 first.",
          "a T3 Google account without its profile keeps T3's message")
}

// MARK: Store scheduling

private struct ClosureReader: LiveReader {
    let backgroundInterval: TimeInterval = 600
    let body: @Sendable () async throws -> Snapshot
    func fetch(_ context: ReaderContext) async throws -> Snapshot { try await body() }
}

private actor FetchLog {
    var calls = 0
    func record() -> Int { calls += 1; return calls }
}

@MainActor private func waitUntil(_ condition: () -> Bool) async {
    for _ in 0..<300 where !condition() {
        try? await Task.sleep(for: .milliseconds(10))
    }
}

private func freshDefaults() -> UserDefaults {
    UserDefaults(suiteName: "t3quota-tests-\(UUID().uuidString)")!
}

private func snapshot(_ remaining: Double, checked: Date = .now) -> Snapshot {
    Snapshot(checked: checked, limits: [Limit(id: "5h", label: "5-hour limit", remaining: remaining, resets: nil)])
}

@MainActor private func testStoreQueuesManualRefresh() async {
    let log = FetchLog()
    let good = snapshot(60)
    let gemini = ClosureReader {
        let call = await log.record()
        try await Task.sleep(for: .milliseconds(80))
        if call == 2 { throw LimitsUnavailable("Gemini quota unavailable. Check your T3 sign-in and retry.") }
        return good
    }
    let store = QuotaStore(settings: WidgetSettings(t3Home: fixtureHome.path), defaults: freshDefaults(),
                           readers: [.gemini: gemini])
    store.start()
    check(store.isRefreshing, "launch starts a live check")
    store.refresh()
    store.refresh()
    await waitUntil { !store.isRefreshing }
    try? await Task.sleep(for: .milliseconds(150))
    await waitUntil { !store.isRefreshing }
    let calls = await log.calls
    check(calls == 2, "refreshes during a check collapse into exactly one queued check (got \(calls))")
    let status = store.statuses[.gemini]
    check(status?.snapshot == good && status?.source == .live, "a failed check keeps the last good numbers")
    check(status?.problem != nil, "a failed check reports why")
    check(store.statuses[.claude]?.source == .t3Cache, "providers without a reader use T3's cache")
    check(store.statuses[.cursor]?.problem == "Cursor does not report usage for this plan.", "T3's unavailable reason is shown")
}

@MainActor private func testLiveAndCacheComposition() async {
    // Fixture Claude cache was checked 2026-12-07T02:10Z. A live result from now is newer and wins.
    let live = snapshot(42)
    var store = QuotaStore(settings: WidgetSettings(t3Home: fixtureHome.path), defaults: freshDefaults(),
                           readers: [.claude: ClosureReader { live }])
    store.start()
    await waitUntil { !store.isRefreshing }
    check(store.statuses[.claude]?.snapshot == live && store.statuses[.claude]?.source == .live, "newer live numbers win")

    // A failing live check falls back to T3's numbers and says why.
    store = QuotaStore(settings: WidgetSettings(t3Home: fixtureHome.path), defaults: freshDefaults(),
                       readers: [.claude: ClosureReader { throw LimitsUnavailable(ClaudeReader.expired) }])
    store.start()
    await waitUntil { !store.isRefreshing }
    let claude = store.statuses[.claude]
    check(claude?.source == .t3Cache && claude?.snapshot != nil, "live failure falls back to T3's numbers")
    check(claude?.problem == ClaudeReader.expired, "live failure explains itself")

    // With direct checks off, or an account pinned, the reader is never called.
    let log = FetchLog()
    let counting = ClosureReader { _ = await log.record(); return live }
    var off = WidgetSettings(t3Home: fixtureHome.path)
    off.checkProvidersDirectly = false
    store = QuotaStore(settings: off, defaults: freshDefaults(), readers: [.claude: counting])
    store.start()
    var pinned = WidgetSettings(t3Home: fixtureHome.path)
    pinned.instances[.claude] = "claudeAgent"
    let pinnedStore = QuotaStore(settings: pinned, defaults: freshDefaults(), readers: [.claude: counting])
    pinnedStore.start()
    try? await Task.sleep(for: .milliseconds(100))
    let calls = await log.calls
    check(calls == 0, "direct checks respect the setting and pinned accounts (got \(calls) calls)")
    check(store.statuses[.claude]?.source == .t3Cache, "setting off reads T3")
}

@MainActor private func testSettingsChangeDropsInFlightResult() async {
    let late = snapshot(1)
    let store = QuotaStore(settings: WidgetSettings(t3Home: fixtureHome.path), defaults: freshDefaults(),
                           readers: [.gemini: ClosureReader {
                               try? await Task.sleep(for: .milliseconds(100))
                               return late
                           }])
    store.start()
    var hideGemini = store.settings
    hideGemini.hiddenProviders = [.gemini]
    store.apply(hideGemini)
    try? await Task.sleep(for: .milliseconds(200))
    check(store.statuses[.gemini] == nil, "a check cancelled by a settings change does not write its result")
    check(!store.isRefreshing, "cancelling clears the refreshing state")
}

@MainActor private func testViewModeAndMigration() {
    let legacy = freshDefaults()
    legacy.set(true, forKey: "CompactLayout")
    check(WidgetSettings.load(from: legacy).viewMode == .compact, "the 1.1.0 compact flag loads as the compact view")

    let defaults = freshDefaults()
    let store = QuotaStore(settings: WidgetSettings.load(from: defaults), defaults: defaults, readers: [:])
    check(store.settings.viewMode == .cards, "cards are the default view")
    store.setViewMode(.dashboard)
    check(store.settings.viewMode == .dashboard, "the dashboard can be chosen")
    store.setViewMode(.compact)
    check(WidgetSettings.load(from: defaults).viewMode == .compact, "the view mode is saved")

    check(Limit(id: "5h", label: "5-hour limit", remaining: 1, resets: nil).name == "5-hour", "tile names drop ' limit'")
    check(Limit(id: "o", label: "Weekly (Opus)", remaining: 1, resets: nil).name == "Opus", "tile names extract parenthetical model qualifiers")
    check(Limit(id: "w", label: "Weekly", remaining: 1, resets: nil).name == "Weekly", "plain labels are kept")

    legacy.set(QuotaViewMode.dashboard.rawValue, forKey: "ViewMode")
    WidgetSettings.load(from: legacy).save(to: legacy)
    check(legacy.object(forKey: "CompactLayout") == nil, "saving drops the legacy compact flag")
    check(WidgetSettings.load(from: legacy).viewMode == .dashboard, "the saved view mode wins over the legacy flag")
}

@main struct QuotaTests {
    @MainActor static func main() async {
        do { try testSharedFixtures() } catch { check(false, "fixtures: \(error)") }
        testResetAndAgeLabels()
        testGeminiParse()
        testReaderParsing()
        do { try testGeminiPlan() } catch { check(false, "gemini plan: \(error)") }
        await testStoreQueuesManualRefresh()
        await testLiveAndCacheComposition()
        await testSettingsChangeDropsInFlightResult()
        testViewModeAndMigration()
        print("\(passes) checks passed, \(failures) failed")
        exit(failures == 0 ? EXIT_SUCCESS : EXIT_FAILURE)
    }
}
