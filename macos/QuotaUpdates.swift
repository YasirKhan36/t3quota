import AppKit
import Combine

#if T3QUOTA_SPARKLE
import Sparkle
#endif

/// Owned by the AppKit delegate, which is only created on the GUI entry path (never on `--check`).
@MainActor final class QuotaUpdates: ObservableObject {
    static let releasePage = URL(string: "https://github.com/YasirKhan36/t3quota/releases/latest")!
    let version = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "Development build"

    @Published private(set) var isConfigured = false
    @Published private(set) var canCheck = false
    @Published private(set) var checksAutomatically = false
    @Published private(set) var pendingUpdateVersion: String? {
        didSet { menuItem?.title = checkMenuTitle }
    }

    var checkMenuTitle: String {
        if let pendingUpdateVersion {
            return "Install Update (\(pendingUpdateVersion))…"
        }
        return "Check for Updates…"
    }

    private weak var menuItem: NSMenuItem?

    #if T3QUOTA_SPARKLE
    private final class GentleUserDriverDelegate: NSObject, SPUStandardUserDriverDelegate {
        weak var owner: QuotaUpdates?

        var supportsGentleScheduledUpdateReminders: Bool { true }

        func standardUserDriverWillHandleShowingUpdate(
            _ handleShowingUpdate: Bool,
            forUpdate update: SUAppcastItem,
            state: SPUUserUpdateState
        ) {
            guard !handleShowingUpdate else { return }
            let display = update.displayVersionString
            let owner = self.owner
            Task { @MainActor in
                owner?.pendingUpdateVersion = display
            }
        }

        func standardUserDriverDidReceiveUserAttention(forUpdate update: SUAppcastItem) {
            let owner = self.owner
            Task { @MainActor in
                owner?.pendingUpdateVersion = nil
            }
        }

        func standardUserDriverWillFinishUpdateSession() {
            let owner = self.owner
            Task { @MainActor in
                owner?.pendingUpdateVersion = nil
            }
        }
    }

    private var controller: SPUStandardUpdaterController?
    private let userDriverDelegate = GentleUserDriverDelegate()
    private var observations: [NSKeyValueObservation] = []
    #endif

    func start() {
        #if T3QUOTA_SPARKLE
        guard controller == nil,
              let feed = Bundle.main.object(forInfoDictionaryKey: "SUFeedURL") as? String, !feed.isEmpty,
              let key = Bundle.main.object(forInfoDictionaryKey: "SUPublicEDKey") as? String, !key.isEmpty else { return }
        userDriverDelegate.owner = self
        let controller = SPUStandardUpdaterController(
            startingUpdater: true,
            updaterDelegate: nil,
            userDriverDelegate: userDriverDelegate
        )
        self.controller = controller
        let updater = controller.updater
        isConfigured = true
        canCheck = updater.canCheckForUpdates
        checksAutomatically = updater.automaticallyChecksForUpdates
        observations = [
            updater.observe(\.canCheckForUpdates, options: [.new]) { [weak self] _, change in
                DispatchQueue.main.async { if let value = change.newValue { self?.canCheck = value } }
            },
            updater.observe(\.automaticallyChecksForUpdates, options: [.new]) { [weak self] _, change in
                DispatchQueue.main.async { if let value = change.newValue { self?.checksAutomatically = value } }
            },
        ]
        #endif
    }

    func addMenuItem(to menu: NSMenu) {
        if isConfigured {
            let item = menu.addItem(withTitle: checkMenuTitle, action: #selector(checkFromMenu), keyEquivalent: "")
            item.target = self
            menuItem = item
        } else {
            let item = menu.addItem(withTitle: "View Releases…", action: #selector(openReleases), keyEquivalent: "")
            item.target = self
        }
    }

    func check() {
        #if T3QUOTA_SPARKLE
        guard let controller else { return }
        // Menu-bar accessory apps stay in the background until activated, so bring Sparkle's window forward.
        NSApp.activate()
        controller.checkForUpdates(nil)
        #endif
    }

    func setChecksAutomatically(_ enabled: Bool) {
        #if T3QUOTA_SPARKLE
        guard let updater = controller?.updater else { return }
        updater.automaticallyChecksForUpdates = enabled
        checksAutomatically = updater.automaticallyChecksForUpdates
        #endif
    }

    @objc private func checkFromMenu() {
        check()
    }

    @objc func openReleases() {
        NSWorkspace.shared.open(Self.releasePage)
    }
}
