import AppKit
import ServiceManagement
import SwiftUI

enum LaunchAtLogin {
    static var isSupported: Bool {
        Bundle.main.bundleURL.pathExtension == "app"
    }

    static var status: SMAppService.Status {
        guard isSupported else { return .notFound }
        return SMAppService.mainApp.status
    }

    static var isEnabled: Bool {
        status == .enabled || status == .requiresApproval
    }

    static var subtitle: String {
        guard isSupported else { return "Install t3quota.app to enable launch at login" }
        if status == .requiresApproval {
            return "Approve in System Settings → General → Login Items"
        }
        return "Open automatically when you sign in to macOS"
    }

    static func setEnabled(_ enabled: Bool) throws {
        guard isSupported else { return }
        if enabled {
            try SMAppService.mainApp.register()
        } else {
            try SMAppService.mainApp.unregister()
        }
    }
}

extension AppearancePreference {
    var nsAppearance: NSAppearance? {
        switch self {
        case .system: return nil
        case .light: return NSAppearance(named: .aqua)
        case .dark: return NSAppearance(named: .darkAqua)
        }
    }
}

struct QuotaView: View {
    @ObservedObject var model: QuotaStore
    let openSettings: () -> Void
    let quit: () -> Void
    @State private var listHeight: CGFloat = 380
    @State private var hoveredRefresh = false
    @State private var hoveredCompact = false
    @State private var hoveredDashboard = false
    @State private var hoveredOptions = false

    /// Up to this many detailed cards show in full; more scroll.
    private static let unscrolledCardLimit = 3

    private var isDashboard: Bool { model.settings.viewMode == .dashboard }
    private var isCompact: Bool { model.settings.viewMode == .compact }

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            HStack(spacing: 8) {
                HStack(spacing: 8) {
                    Image(systemName: model.statusSymbolName)
                        .font(.system(size: 14, weight: .medium))
                        .foregroundStyle(.secondary)
                        .accessibilityHidden(true)
                    Text("Quota remaining")
                        .font(.headline)
                        .lineLimit(1)
                }
                Spacer(minLength: 8)
                HStack(spacing: 4) {
                    Button {
                        withAnimation(.snappy(duration: 0.2)) { model.toggleViewMode(.dashboard) }
                    } label: {
                        Image(systemName: isDashboard ? "square.grid.2x2.fill" : "square.grid.2x2")
                            .modifier(QuotaIconButtonChrome(isHovered: hoveredDashboard, isDisabled: false))
                    }
                    .buttonStyle(.borderless)
                    .onHover { hoveredDashboard = $0 }
                    .accessibilityLabel(isDashboard ? "Show details" : "Show dashboard view")
                    .help(isDashboard ? "Show details" : "Show dashboard view")

                    Button {
                        withAnimation(.snappy(duration: 0.2)) { model.toggleViewMode(.compact) }
                    } label: {
                        Image(systemName: isCompact ? "rectangle.expand.vertical" : "rectangle.compress.vertical")
                            .modifier(QuotaIconButtonChrome(isHovered: hoveredCompact, isDisabled: false))
                    }
                    .buttonStyle(.borderless)
                    .onHover { hoveredCompact = $0 }
                    .accessibilityLabel(isCompact ? "Show details" : "Show compact view")
                    .help(isCompact ? "Show details" : "Show compact view")

                    Button {
                        model.refresh()
                    } label: {
                        Group {
                            if model.isRefreshing {
                                ProgressView()
                                    .controlSize(.small)
                                    .scaleEffect(0.75)
                            } else {
                                Image(systemName: "arrow.clockwise")
                            }
                        }
                        .modifier(QuotaIconButtonChrome(isHovered: hoveredRefresh, isDisabled: false))
                    }
                    .buttonStyle(.borderless)
                    .onHover { hoveredRefresh = $0 }
                    .accessibilityLabel(model.isRefreshing ? "Refreshing quota" : "Refresh quota")
                    .help(model.isRefreshing ? "Refreshing quota… Click again to check once more when it finishes." : "Refresh quota")

                    Menu {
                        Button("Settings…", action: openSettings)
                            .keyboardShortcut(",", modifiers: .command)
                        Divider()
                        Button("Quit t3quota", action: quit)
                            .keyboardShortcut("q", modifiers: .command)
                    } label: {
                        Image(systemName: "ellipsis")
                            .modifier(QuotaIconButtonChrome(isHovered: hoveredOptions, isDisabled: false))
                    }
                    .menuStyle(.button)
                    .buttonStyle(.borderless)
                    .menuIndicator(.hidden)
                    .fixedSize()
                    .onHover { hoveredOptions = $0 }
                    .accessibilityLabel("Widget options")
                    .help("Widget options")
                }
            }
            .padding(.horizontal, QuotaLayout.inset)
            .padding(.vertical, 10)
            Divider()
            if model.visibleProviders.isEmpty {
                VStack(spacing: 10) {
                    Image(systemName: "slider.horizontal.3")
                        .font(.system(size: 18, weight: .medium))
                        .foregroundStyle(.secondary)
                        .accessibilityHidden(true)
                    VStack(spacing: 3) {
                        Text("No providers shown")
                            .font(.subheadline.weight(.semibold))
                        Text("Enable at least one provider in Settings.")
                            .font(.caption)
                            .foregroundStyle(.secondary)
                    }
                    Button("Open Settings…", action: openSettings)
                        .controlSize(.small)
                }
                .multilineTextAlignment(.center)
                .frame(maxWidth: .infinity)
                .padding(.vertical, 26)
                .padding(.horizontal, QuotaLayout.inset)
            } else {
                switch model.settings.viewMode {
                case .cards:
                    scrollingPastCardLimit { providerCards }
                case .compact:
                    QuotaCompactList(
                        providers: model.visibleProviders,
                        statuses: model.statuses,
                        now: model.now,
                        monochrome: model.monochromeAccent
                    )
                    .padding(QuotaLayout.inset)
                case .dashboard:
                    scrollingPastCardLimit { dashboard }
                }
            }
        }
        .frame(width: QuotaLayout.popoverWidth)
        .fixedSize(horizontal: false, vertical: true)
        .onDisappear {
            hoveredRefresh = false
            hoveredCompact = false
            hoveredDashboard = false
            hoveredOptions = false
        }
    }

    /// Shows `content` in full for up to `unscrolledCardLimit` providers and scrolls it beyond that.
    @ViewBuilder
    private func scrollingPastCardLimit<Content: View>(@ViewBuilder _ content: () -> Content) -> some View {
        if model.visibleProviders.count <= Self.unscrolledCardLimit {
            content()
        } else {
            ScrollView {
                content()
                    .onGeometryChange(for: CGFloat.self) { $0.size.height } action: { listHeight = $0 }
            }
            .scrollIndicators(.automatic)
            .scrollBounceBehavior(.basedOnSize)
            .frame(height: min(listHeight, QuotaLayout.popoverMaxListHeight))
        }
    }

    private var dashboard: some View {
        QuotaDashboardGrid(
            providers: model.visibleProviders,
            statuses: model.statuses,
            now: model.now,
            monochrome: model.monochromeAccent
        )
        .padding(QuotaLayout.inset)
    }

    private var providerCards: some View {
        VStack(alignment: .leading, spacing: QuotaLayout.cardSpacing) {
            ForEach(model.visibleProviders) { provider in
                QuotaProviderCard(
                    provider: provider,
                    status: model.statuses[provider],
                    now: model.now,
                    monochrome: model.monochromeAccent
                )
            }
        }
        .padding(QuotaLayout.inset)
    }
}

struct SettingsView: View {
    @State var draft: WidgetSettings
    @State private var installation: T3Installation
    @State private var launchAtLogin = LaunchAtLogin.isEnabled
    @State private var loginItemError: String?
    let onPreviewChange: (AppearancePreference, Bool) -> Void
    let save: (WidgetSettings) -> Void
    let cancel: () -> Void
    @Environment(\.colorScheme) private var colorScheme

    init(
        draft: WidgetSettings,
        onPreviewChange: @escaping (AppearancePreference, Bool) -> Void,
        save: @escaping (WidgetSettings) -> Void,
        cancel: @escaping () -> Void
    ) {
        _draft = State(initialValue: draft)
        _installation = State(initialValue: T3Installation(settings: draft))
        self.onPreviewChange = onPreviewChange
        self.save = save
        self.cancel = cancel
    }

    private var hasCachesDirectory: Bool {
        var isDirectory: ObjCBool = false
        let cachesPath = installation.root.appendingPathComponent("caches").path
        return FileManager.default.fileExists(atPath: cachesPath, isDirectory: &isDirectory) && isDirectory.boolValue
    }

    var body: some View {
        let hasVisibleProvider = !draft.visibleProviders(in: installation.providers).isEmpty
        VStack(spacing: 0) {
            ScrollView {
                VStack(alignment: .leading, spacing: 16) {
                    QuotaSettingsSection(title: "General") {
                        HStack(alignment: .center, spacing: 12) {
                            VStack(alignment: .leading, spacing: 2) {
                                Text("Launch at login")
                                Text(loginItemError ?? LaunchAtLogin.subtitle)
                                    .font(.caption)
                                    .foregroundStyle(.secondary)
                            }
                            .frame(maxWidth: .infinity, alignment: .leading)

                            Toggle("Launch at login", isOn: $launchAtLogin)
                                .labelsHidden()
                                .toggleStyle(.switch)
                                .controlSize(.small)
                                .disabled(!LaunchAtLogin.isSupported)
                        }
                        .padding(.horizontal, 14)
                        .padding(.vertical, 11)
                    }

                    QuotaSettingsSection(title: "Sources") {
                        HStack(alignment: .center, spacing: 12) {
                            VStack(alignment: .leading, spacing: 2) {
                                Text("Check providers directly")
                                Text("Ask Claude and Codex for live numbers using their own sign-ins. When off, or for a pinned account, t3quota reads T3 Code’s numbers.")
                                    .font(.caption)
                                    .foregroundStyle(.secondary)
                                    .fixedSize(horizontal: false, vertical: true)
                            }
                            .frame(maxWidth: .infinity, alignment: .leading)

                            Toggle("Check providers directly", isOn: $draft.checkProvidersDirectly)
                                .labelsHidden()
                                .toggleStyle(.switch)
                                .controlSize(.small)
                        }
                        .padding(.horizontal, 14)
                        .padding(.vertical, 11)
                    }

                    QuotaSettingsSection(title: "Appearance") {
                        HStack(alignment: .center, spacing: 12) {
                            Text("Theme")
                                .frame(maxWidth: .infinity, alignment: .leading)
                            Picker("Theme", selection: $draft.appearance) {
                                ForEach(AppearancePreference.allCases) { option in
                                    Text(option.label).tag(option)
                                }
                            }
                            .labelsHidden()
                            .pickerStyle(.segmented)
                            .frame(width: 216)
                        }
                        .padding(.horizontal, 14)
                        .padding(.vertical, 10)

                        Divider()
                            .padding(.leading, 14)

                        HStack(alignment: .center, spacing: 12) {
                            VStack(alignment: .leading, spacing: 2) {
                                Text("Monochrome accents")
                                Text("Use neutral dots and warning indicators")
                                    .font(.caption)
                                    .foregroundStyle(.secondary)
                            }
                            .frame(maxWidth: .infinity, alignment: .leading)

                            Toggle("Monochrome accents", isOn: $draft.monochromeAccent)
                                .labelsHidden()
                                .toggleStyle(.switch)
                                .controlSize(.small)
                        }
                        .padding(.horizontal, 14)
                        .padding(.vertical, 11)
                    }

                    QuotaSettingsSection(title: "Providers") {
                        ForEach(Array(installation.providers.enumerated()), id: \.element.id) { index, provider in
                            providerRow(provider, installation: installation)
                                .padding(.horizontal, 14)
                                .padding(.vertical, 9)
                            if index < installation.providers.count - 1 {
                                Divider()
                                    .padding(.leading, 14)
                            }
                        }
                    }

                    QuotaSettingsSection(title: "T3 Code") {
                        HStack(alignment: .center, spacing: 12) {
                            VStack(alignment: .leading, spacing: 2) {
                                Text("Data folder")
                                Text(abbreviatedPath(installation.root.path))
                                    .font(.caption)
                                    .foregroundStyle(.secondary)
                                    .lineLimit(1)
                                    .truncationMode(.middle)
                                    .help(installation.root.path)
                                if draft.t3Home != nil && !hasCachesDirectory {
                                    Text("No T3 caches found in this folder.")
                                        .font(.caption2)
                                        .foregroundStyle(.orange)
                                }
                            }
                            .frame(maxWidth: .infinity, alignment: .leading)

                            HStack(spacing: 8) {
                                Button("Use Default") { setFolder(nil) }
                                    .disabled(draft.t3Home == nil)
                                Button("Choose…") { chooseFolder(startingAt: installation.root) }
                            }
                            .fixedSize()
                        }
                        .padding(.horizontal, 14)
                        .padding(.vertical, 11)
                    }
                }
                .padding(.horizontal, 18)
                .padding(.top, 14)
                .padding(.bottom, 16)
            }
            .scrollBounceBehavior(.basedOnSize)

            Divider()
            HStack(spacing: 8) {
                if !hasVisibleProvider {
                    HStack(spacing: 5) {
                        Image(systemName: "exclamationmark.circle")
                            .font(.caption)
                            .foregroundStyle(.secondary)
                            .accessibilityHidden(true)
                        Text("Show at least one provider.")
                            .font(.caption)
                            .foregroundStyle(.secondary)
                    }
                }
                Spacer()
                Button("Cancel", action: cancel)
                    .keyboardShortcut(.cancelAction)
                Button("Save") { commitChanges() }
                    .keyboardShortcut(.defaultAction)
                    .disabled(!hasVisibleProvider)
            }
            .padding(.horizontal, 18)
            .padding(.vertical, 12)
            .background(.bar)
        }
        .frame(minWidth: 484, minHeight: 440)
        .onChange(of: draft.appearance) { _, newValue in
            onPreviewChange(newValue, draft.monochromeAccent)
        }
        .onChange(of: draft.monochromeAccent) { _, newValue in
            onPreviewChange(draft.appearance, newValue)
        }
    }

    private func abbreviatedPath(_ path: String) -> String {
        (path as NSString).abbreviatingWithTildeInPath
    }

    private func commitChanges() {
        loginItemError = nil
        if LaunchAtLogin.isSupported && launchAtLogin != LaunchAtLogin.isEnabled {
            do {
                try LaunchAtLogin.setEnabled(launchAtLogin)
            } catch {
                loginItemError = "Could not update login item. Check System Settings → Login Items."
                launchAtLogin = LaunchAtLogin.isEnabled
                return
            }
        }
        save(draft)
    }

    private func providerRow(_ provider: Provider, installation: T3Installation) -> some View {
        let instances = installation.availableInstances(for: provider).map(\.instanceId)
        let selected = draft.instances[provider]
        let isVisible = !draft.hiddenProviders.contains(provider)
        return HStack(spacing: 12) {
            HStack(spacing: 8) {
                Circle()
                    .fill(provider.indicatorColor(monochrome: draft.monochromeAccent, colorScheme: colorScheme))
                    .opacity(isVisible ? 1 : 0.35)
                    .frame(width: QuotaLayout.dotSize, height: QuotaLayout.dotSize)
                    .accessibilityHidden(true)
                Text(provider.rawValue)
                    .foregroundStyle(isVisible ? .primary : .secondary)
                    .lineLimit(1)
            }
            .frame(maxWidth: .infinity, alignment: .leading)

            Group {
                if provider == .gemini {
                    Text("Single Google account")
                        .font(.callout)
                        .foregroundStyle(.secondary)
                        .opacity(isVisible ? 1 : 0.5)
                        .lineLimit(1)
                        .padding(.trailing, 4)
                } else {
                    Picker("\(provider.rawValue) account", selection: Binding(
                        get: { draft.instances[provider] ?? "" },
                        set: { draft.instances[provider] = $0.isEmpty ? nil : $0 }
                    )) {
                        Text("Automatic").tag("")
                        ForEach(instances, id: \.self) { Text($0).tag($0) }
                        if let selected, !instances.contains(selected) {
                            Text("\(selected) (unavailable)").tag(selected)
                        }
                    }
                    .labelsHidden()
                    .pickerStyle(.menu)
                    .fixedSize(horizontal: false, vertical: true)
                    .frame(maxWidth: 200, alignment: .trailing)
                    .disabled(!isVisible || (instances.isEmpty && selected == nil))
                }
            }
            .frame(width: 200, alignment: .trailing)

            Toggle("Show \(provider.rawValue)", isOn: Binding(
                get: { isVisible },
                set: { visible in
                    if visible { draft.hiddenProviders.remove(provider) }
                    else { draft.hiddenProviders.insert(provider) }
                }
            ))
            .labelsHidden()
            .toggleStyle(.switch)
            .controlSize(.small)
        }
    }

    private func chooseFolder(startingAt root: URL) {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.canCreateDirectories = false
        panel.directoryURL = root
        panel.prompt = "Choose"
        guard let window = NSApp.keyWindow ?? NSApp.windows.first(where: { $0.title == "t3quota Settings" }) else { return }
        panel.beginSheetModal(for: window) { response in
            if response == .OK, let url = panel.url { setFolder(url.path) }
        }
    }

    private func setFolder(_ path: String?) {
        guard path != draft.t3Home else { return }
        draft.t3Home = path
        draft.instances.removeAll()
        installation = T3Installation(settings: draft)
    }
}

@MainActor final class WidgetApp: NSObject, NSApplicationDelegate, NSWindowDelegate {
    private let store = QuotaStore()
    private var statusItem: StatusItemController?
    private var settingsWindow: NSWindow?
    private var previewAppearance: AppearancePreference?

    private var activeAppearance: AppearancePreference {
        previewAppearance ?? store.settings.appearance
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        configureMainMenu()
        let hostingController = NSHostingController(rootView: QuotaView(
            model: store,
            openSettings: { [weak self] in self?.openSettings() },
            quit: { NSApp.terminate(nil) }
        ))
        hostingController.sizingOptions = .preferredContentSize

        let controller = StatusItemController(content: hostingController)
        controller.onWillShow = { [weak self] in
            guard let self else { return }
            self.applyAppearance(self.activeAppearance)
            self.store.popoverWillOpen()
        }
        controller.onDidClose = { [weak self] in self?.store.popoverDidClose() }
        statusItem = controller
        applyAppearance(activeAppearance)

        store.onChange = { [weak self] in self?.updateStatusItem() }
        store.start()
        updateStatusItem()

        if CommandLine.arguments.contains("--settings") {
            showSettings()
        } else if !UserDefaults.standard.bool(forKey: "hasShownMenuBarPopover") {
            DispatchQueue.main.async { [weak self] in
                guard let self, let statusItem = self.statusItem else { return }
                statusItem.show()
                if statusItem.isShown {
                    UserDefaults.standard.set(true, forKey: "hasShownMenuBarPopover")
                }
            }
        }
    }

    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows: Bool) -> Bool {
        if settingsWindow != nil {
            showSettings()
        } else {
            statusItem?.show()
        }
        return false
    }

    private func updateStatusItem() {
        statusItem?.update(symbolName: store.statusSymbolName, toolTip: store.statusToolTip)
    }

    private func applyAppearance(_ preference: AppearancePreference) {
        let appearance = preference.nsAppearance
        NSApp.appearance = appearance
        statusItem?.setAppearance(appearance)
        settingsWindow?.appearance = appearance
    }

    private func configureMainMenu() {
        let mainMenu = NSMenu()
        let appItem = NSMenuItem()
        let appMenu = NSMenu()
        let settingsItem = appMenu.addItem(withTitle: "Settings…", action: #selector(openSettings), keyEquivalent: ",")
        settingsItem.target = self
        appMenu.addItem(.separator())
        appMenu.addItem(withTitle: "Quit t3quota", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q")
        appItem.submenu = appMenu
        mainMenu.addItem(appItem)

        let windowItem = NSMenuItem()
        let windowMenu = NSMenu(title: "Window")
        windowMenu.addItem(withTitle: "Minimize", action: #selector(NSWindow.performMiniaturize(_:)), keyEquivalent: "m")
        windowMenu.addItem(withTitle: "Close Window", action: #selector(NSWindow.performClose(_:)), keyEquivalent: "w")
        windowItem.submenu = windowMenu
        mainMenu.addItem(windowItem)
        NSApp.mainMenu = mainMenu
    }

    @objc private func openSettings() {
        // Let AppKit finish tracking the popover's menu before activating the window.
        DispatchQueue.main.async { [weak self] in self?.showSettings() }
    }

    private func showSettings() {
        statusItem?.close()
        if let settingsWindow {
            presentSettingsWindow(settingsWindow)
            return
        }

        let providerCount = T3Installation(settings: store.settings).providers.count
        let initialHeight = min(724, 424 + CGFloat(providerCount) * 40)
        let window = NSWindow(
            contentRect: NSRect(x: 0, y: 0, width: 508, height: initialHeight),
            styleMask: [.titled, .closable, .miniaturizable, .resizable], backing: .buffered, defer: false
        )
        window.title = "t3quota Settings"
        window.contentMinSize = NSSize(width: 484, height: 440)
        window.contentMaxSize = NSSize(width: 660, height: 800)
        window.appearance = activeAppearance.nsAppearance
        window.isReleasedWhenClosed = false
        window.delegate = self
        let hosting = NSHostingController(rootView: SettingsView(
            draft: store.settings,
            onPreviewChange: { [weak self] appearance, monochromeAccent in
                guard let self else { return }
                self.previewAppearance = appearance
                self.store.setAppearancePreview(monochromeAccent: monochromeAccent)
                self.applyAppearance(appearance)
            },
            save: { [weak self, weak window] settings in
                guard let self else { return }
                self.previewAppearance = nil
                self.store.clearAppearancePreview()
                self.store.apply(settings)
                self.applyAppearance(self.store.settings.appearance)
                window?.close()
            },
            cancel: { [weak window] in window?.close() }
        ))
        hosting.sizingOptions = []
        window.contentViewController = hosting
        window.setContentSize(NSSize(width: 508, height: initialHeight))
        window.center()
        settingsWindow = window
        presentSettingsWindow(window)
    }

    private func presentSettingsWindow(_ window: NSWindow) {
        NSApp.setActivationPolicy(.regular)
        if window.isMiniaturized { window.deminiaturize(nil) }
        window.makeKeyAndOrderFront(nil)
        NSApp.activate()
    }

    func windowWillClose(_ notification: Notification) {
        guard (notification.object as? NSWindow) === settingsWindow else { return }
        settingsWindow = nil
        previewAppearance = nil
        store.clearAppearancePreview()
        applyAppearance(store.settings.appearance)
        NSApp.setActivationPolicy(.accessory)
    }
}

@main struct QuotaApplication {
    @MainActor static func main() {
        if CommandLine.arguments.contains("--check") {
            checkProviders()
            return
        }

        let app = NSApplication.shared
        let delegate = WidgetApp()
        app.setActivationPolicy(.accessory)
        app.delegate = delegate
        withExtendedLifetime(delegate) { app.run() }
    }

    static func checkProviders() {
        var settings = WidgetSettings.load()
        if let home = nonEmpty(ProcessInfo.processInfo.environment["T3CODE_HOME"]) {
            settings.t3Home = home
        }
        let installation = T3Installation(settings: settings)
        let context = ReaderContext(installation: installation)
        var unavailable = false
        for provider in installation.providers {
            guard !settings.hiddenProviders.contains(provider) else {
                print("\(provider.rawValue): hidden")
                continue
            }
            // Same rule as the app: Gemini is always checked live; others follow the setting and pinned accounts.
            let reader = LiveReaders.standard[provider]
            let tryLive = reader != nil && (!provider.readsT3Cache
                || (settings.checkProvidersDirectly && settings.instances[provider] == nil))
            var liveProblem: String?
            if tryLive, let reader {
                switch runBlocking({ try await reader.fetch(context) }) {
                case .success(let snapshot):
                    let note = provider.readsT3Cache ? " (direct)" : ""
                    print("\(provider.rawValue): \(describe(snapshot))\(note)")
                    continue
                case .failure(let error):
                    liveProblem = message(for: error, fallback: "Direct check failed.")
                }
            }
            guard provider.readsT3Cache else {
                unavailable = true
                print("\(provider.rawValue): \(liveProblem ?? "Quota data could not be read.")")
                continue
            }
            do {
                let snapshot = try installation.cachedQuota(for: provider)
                let note = liveProblem.map { " (T3 Code; direct check failed: \($0))" } ?? ""
                print("\(provider.rawValue): \(describe(snapshot))\(note)")
            } catch {
                unavailable = true
                print("\(provider.rawValue): \(liveProblem ?? message(for: error, fallback: "Quota data could not be read."))")
            }
        }
        if unavailable { exit(EXIT_FAILURE) }
    }

    private static func describe(_ snapshot: Snapshot) -> String {
        let count = snapshot.limits.count
        return "\(count) quota \(count == 1 ? "window" : "windows")"
    }

    /// Runs async work to completion from the synchronous `--check` path. The readers never need the main thread.
    private static func runBlocking<T: Sendable>(_ work: @escaping @Sendable () async throws -> T) -> Result<T, Error> {
        let semaphore = DispatchSemaphore(value: 0)
        nonisolated(unsafe) var result: Result<T, Error> = .failure(CancellationError())
        Task.detached {
            do { result = .success(try await work()) } catch { result = .failure(error) }
            semaphore.signal()
        }
        semaphore.wait()
        return result
    }
}
