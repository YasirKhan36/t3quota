import AppKit

/// Owns the menu bar item and its popover, including every way the popover should go away.
///
/// The popover uses `.applicationDefined` behavior and closes itself when t3quota stops being the
/// active app (Cmd-Tab, another app taking focus or opening a window), on any click outside it, on a
/// Space change, and on Escape. NSPopover's `.transient` misses several of these for a menu-bar-only
/// app and also closes-then-reopens when the menu bar icon is clicked while the popover is open.
@MainActor final class StatusItemController: NSObject, NSPopoverDelegate {
    var onWillShow: () -> Void = {}
    var onDidClose: () -> Void = {}

    private let item: NSStatusItem
    private let popover = NSPopover()
    private var eventMonitors: [Any] = []
    private var observers: [(NotificationCenter, NSObjectProtocol)] = []
    private var symbolName: String?

    var isShown: Bool { popover.isShown }

    init(content: NSViewController) {
        item = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
        super.init()
        popover.behavior = .applicationDefined
        popover.contentViewController = content
        popover.delegate = self
        if let button = item.button {
            button.target = self
            button.action = #selector(toggle)
        }
    }

    func update(symbolName: String, toolTip: String) {
        guard let button = item.button else { return }
        if button.toolTip != toolTip { button.toolTip = toolTip }
        if self.symbolName != symbolName {
            self.symbolName = symbolName
            button.image = NSImage(systemSymbolName: symbolName, accessibilityDescription: "t3quota")
        }
    }

    func setAppearance(_ appearance: NSAppearance?) {
        popover.appearance = appearance
    }

    @objc func toggle() {
        if popover.isShown { close() } else { show() }
    }

    func show() {
        guard !popover.isShown, let button = item.button, button.window != nil else { return }
        onWillShow()
        NSApp.activate()
        popover.show(relativeTo: button.bounds, of: button, preferredEdge: .minY)
        popover.contentViewController?.view.window?.makeKey()
        button.highlight(true)
        installDismissalTriggers()
    }

    func close() {
        guard popover.isShown else { return }
        popover.performClose(nil)
    }

    func popoverDidClose(_ notification: Notification) {
        removeDismissalTriggers()
        item.button?.highlight(false)
        onDidClose()
    }

    private func installDismissalTriggers() {
        removeDismissalTriggers()

        // Clicks in other apps.
        if let monitor = NSEvent.addGlobalMonitorForEvents(
            matching: [.leftMouseDown, .rightMouseDown, .otherMouseDown],
            handler: { [weak self] _ in MainActor.assumeIsolated { self?.close() } }
        ) { eventMonitors.append(monitor) }

        // Clicks in t3quota's own titled windows (Settings), and Escape.
        if let monitor = NSEvent.addLocalMonitorForEvents(
            matching: [.leftMouseDown, .rightMouseDown, .keyDown],
            handler: { [weak self] event in
                let isKeyDown = event.type == .keyDown
                let isEscape = isKeyDown && event.keyCode == 53
                let inTitledWindow = event.window?.styleMask.contains(.titled) == true
                let consumed = MainActor.assumeIsolated { () -> Bool in
                    guard let self else { return false }
                    if isEscape || (!isKeyDown && inTitledWindow) { self.close() }
                    return isEscape
                }
                return consumed ? nil : event
            }
        ) { eventMonitors.append(monitor) }

        observe(NotificationCenter.default, NSApplication.didResignActiveNotification)
        observe(NSWorkspace.shared.notificationCenter, NSWorkspace.activeSpaceDidChangeNotification)
    }

    private func observe(_ center: NotificationCenter, _ name: Notification.Name) {
        let token = center.addObserver(forName: name, object: nil, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated { self?.close() }
        }
        observers.append((center, token))
    }

    private func removeDismissalTriggers() {
        eventMonitors.forEach(NSEvent.removeMonitor)
        eventMonitors.removeAll()
        observers.forEach { $0.0.removeObserver($0.1) }
        observers.removeAll()
    }
}
