import AppKit

@MainActor
enum SkyWindowPresentation {
    static func configure(_ window: NSWindow) {
        // A floating panel would cover even the key settings or preview window.
        if let panel = window as? NSPanel {
            panel.isFloatingPanel = false
            panel.hidesOnDeactivate = false
        }
        window.level = .normal
        window.collectionBehavior = [.moveToActiveSpace, .fullScreenAuxiliary]
        window.isReleasedWhenClosed = false
        window.tabbingMode = .disallowed
    }

    static func shouldHidePanel(isActive: Bool, isKey: Bool, hasSheet: Bool) -> Bool {
        isActive && isKey && !hasSheet
    }

    static func present(_ window: NSWindow) {
        let target = NSApp.modalWindow ?? window
        NSApp.activate(ignoringOtherApps: true)
        if target.isMiniaturized { target.deminiaturize(nil) }
        target.makeKeyAndOrderFront(nil)
        // Accessory apps can still be inactive during a menu-bar or hotkey handoff.
        // Raise once for this explicit request without pinning the window above other apps.
        target.orderFrontRegardless()
        target.attachedSheet?.makeKeyAndOrderFront(nil)
    }
}
