import AppKit
import SwiftUI

@MainActor
final class AppDelegate: NSObject, NSApplicationDelegate, NSPopoverDelegate {
    private let settings = AppSettings.shared
    private lazy var coordinator = AppCoordinator(settings: settings)

    private var monitor: ClipboardMonitor?
    private let hotKeyManager = HotKeyManager()
    private var statusItem: NSStatusItem?
    private var statusPopover: NSPopover?
    private var popoverOrigin: NSRunningApplication?
    private var pendingWindowOpen: ((AppCoordinator) -> Void)?
    private var localPopoverMonitor: Any?
    private var globalPopoverMonitor: Any?
    private var appDeactivationObserver: NSObjectProtocol?
    private var hotKeyObserver: NSObjectProtocol?
    private var languageObserver: NSObjectProtocol?
    private var iCloudSyncObserver: NSObjectProtocol?
    private var appearanceObserver: NSObjectProtocol?
    private var wakeObserver: NSObjectProtocol?
    private var screenParametersObserver: NSObjectProtocol?

    private var isRunningUITests: Bool {
        ProcessInfo.processInfo.arguments.contains("--uitesting")
    }
}

// MARK: - AppDelegate Lifecycle

@MainActor
extension AppDelegate {
    func applicationDidFinishLaunching(_ notification: Notification) {
        ProcessInfo.processInfo.disableAutomaticTermination("SkyPaste monitors the clipboard and provides a menu bar item")
        applyAppearance()
        coordinator.configureWindow()

        if isRunningUITests {
            NSApp.setActivationPolicy(.regular)
            coordinator.presentPanelForTesting()
            return
        }

        NSApp.setActivationPolicy(.accessory)

        // Multiple instances would capture the same pasteboard changes.
        let bundleID = Bundle.main.bundleIdentifier ?? "com.huaibor.skypaste"
        let duplicates = NSRunningApplication.runningApplications(withBundleIdentifier: bundleID)
            .filter { $0 != NSRunningApplication.current }
        for duplicate in duplicates {
            duplicate.terminate()
        }
        if !duplicates.isEmpty {
            NSLog("SkyPaste terminated \(duplicates.count) duplicate instance(s)")
        }

        coordinator.store.captureCurrentPasteboardIfNeeded(publishLocalCopy: false)

        monitor = ClipboardMonitor { [weak coordinator] acceptsLocalContent in
            Task { @MainActor in
                coordinator?.store.captureCurrentPasteboardIfNeeded(acceptsLocalContent: acceptsLocalContent)
            }
        }
        monitor?.start()
        coordinator.cloudSync.applyCurrentSetting()
        coordinator.desktopSync.applySetting()
        let retainedFileURLs = coordinator.store.items.flatMap { $0.fileURLs ?? [] } + coordinator.transfers.retained
        Task.detached { DesktopFileTransfer.cleanReceivedFiles(retaining: retainedFileURLs) }

        applyHotKeyRegistration()
        observeSettingsChanges()
        observeDisplayChanges()
        setupStatusItem()
    }

    func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply {
        guard coordinator.transfers.hasActiveTransfers else { return .terminateNow }
        let alert = NSAlert()
        alert.messageText = L10n.tr("transfer.title")
        alert.informativeText = L10n.tr("transfer.quit")
        alert.addButton(withTitle: L10n.tr("menu.cancel"))
        alert.addButton(withTitle: L10n.tr("menu.quit"))
        guard alert.runModal() == .alertSecondButtonReturn else { return .terminateCancel }
        Task { @MainActor in
            await coordinator.transfers.pauseForExit()
            sender.reply(toApplicationShouldTerminate: true)
        }
        return .terminateLater
    }

    func applicationWillTerminate(_ notification: Notification) {
        coordinator.desktopSync.stop()
        coordinator.transfers.flush()
        monitor?.stop()
        coordinator.cloudSync.stop()
        hotKeyManager.unregister()

        if let hotKeyObserver {
            NotificationCenter.default.removeObserver(hotKeyObserver)
            self.hotKeyObserver = nil
        }

        if let languageObserver {
            NotificationCenter.default.removeObserver(languageObserver)
            self.languageObserver = nil
        }

        if let iCloudSyncObserver {
            NotificationCenter.default.removeObserver(iCloudSyncObserver)
            self.iCloudSyncObserver = nil
        }

        if let appearanceObserver {
            NotificationCenter.default.removeObserver(appearanceObserver)
            self.appearanceObserver = nil
        }

        if let wakeObserver {
            NSWorkspace.shared.notificationCenter.removeObserver(wakeObserver)
            self.wakeObserver = nil
        }

        if let screenParametersObserver {
            NotificationCenter.default.removeObserver(screenParametersObserver)
            self.screenParametersObserver = nil
        }

        if let appDeactivationObserver {
            NotificationCenter.default.removeObserver(appDeactivationObserver)
            self.appDeactivationObserver = nil
        }

        removePopoverAutoCloseMonitors()
    }
}

// MARK: - AppDelegate Settings & Status Item

@MainActor
private extension AppDelegate {
    func applyHotKeyRegistration() {
        let unavailable = hotKeyManager.register(settings.hotKeys) { [weak self] action in
            guard let self else { return }
            guard NSApp.modalWindow == nil,
                  self.statusPopover?.contentViewController?.view.window?.attachedSheet == nil else { return }
            switch action {
            case .panel:
                if self.statusPopover?.isShown == true {
                    self.openPanelFromStatusPopover()
                } else {
                    self.coordinator.togglePanel()
                }
            case .menuBar:
                self.toggleStatusPopover()
            }
        }
        if settings.unavailableHotKeys != unavailable {
            settings.unavailableHotKeys = unavailable
        }
    }

    func observeSettingsChanges() {
        hotKeyObserver = NotificationCenter.default.addObserver(
            forName: .hotKeySettingsChanged,
            object: nil,
            queue: .main
        ) { [weak self] _ in
            Task { @MainActor in
                self?.applyHotKeyRegistration()
            }
        }

        languageObserver = NotificationCenter.default.addObserver(
            forName: .languageSettingsChanged,
            object: nil,
            queue: .main
        ) { [weak self] _ in
            Task { @MainActor in
                self?.refreshLocalizedUI()
            }
        }

        iCloudSyncObserver = NotificationCenter.default.addObserver(
            forName: .iCloudSyncSettingsChanged,
            object: nil,
            queue: .main
        ) { [weak self] _ in
            Task { @MainActor in
                self?.coordinator.cloudSync.applyCurrentSetting()
            }
        }

        appearanceObserver = NotificationCenter.default.addObserver(
            forName: .appearanceSettingsChanged,
            object: nil,
            queue: .main
        ) { [weak self] _ in
            Task { @MainActor in
                self?.applyAppearance()
            }
        }
    }

    func observeDisplayChanges() {
        wakeObserver = NSWorkspace.shared.notificationCenter.addObserver(
            forName: NSWorkspace.didWakeNotification,
            object: nil,
            queue: .main
        ) { [weak self] _ in
            Task { @MainActor in
                self?.coordinator.invalidatePanelRendering()
                self?.coordinator.desktopSync.applySetting()
            }
        }

        screenParametersObserver = NotificationCenter.default.addObserver(
            forName: NSApplication.didChangeScreenParametersNotification,
            object: nil,
            queue: .main
        ) { [weak self] _ in
            Task { @MainActor in
                self?.coordinator.invalidatePanelRendering()
            }
        }
    }

    func setupStatusItem() {
        let item = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        item.button?.title = ""
        item.button?.image = statusBarImage()
        item.button?.imagePosition = .imageOnly
        item.button?.target = self
        item.button?.action = #selector(toggleStatusPopover)

        statusItem = item
        configureStatusPopover()
    }

    func refreshLocalizedUI() {
        let oldPopover = statusPopover
        let wasPopoverShown = statusPopover?.isShown == true
        let statusButton = statusItem?.button

        if wasPopoverShown {
            oldPopover?.performClose(nil)
        }

        statusItem?.button?.title = ""
        statusItem?.button?.image = statusBarImage()
        statusItem?.button?.imagePosition = .imageOnly
        coordinator.configureWindow()
        if coordinator.isDebugPanelVisible {
            coordinator.showDebugPanel()
        }
        coordinator.updateLocalizedWindowTitles()
        configureStatusPopover()

        if wasPopoverShown, let statusButton, let statusPopover {
            statusPopover.show(relativeTo: statusButton.bounds, of: statusButton, preferredEdge: .minY)
        }
    }

    func statusBarImage() -> NSImage? {
        guard let appIcon = NSApp.applicationIconImage.copy() as? NSImage else { return nil }

        let iconSide = max(19, NSStatusBar.system.thickness - 2)
        let targetSize = NSSize(width: iconSide, height: iconSide)
        let canvasRect = NSRect(origin: .zero, size: targetSize)
        let statusImage = NSImage(size: targetSize)

        statusImage.lockFocus()
        NSColor.clear.setFill()
        canvasRect.fill()

        appIcon.draw(
            in: canvasRect,
            from: NSRect(origin: .zero, size: appIcon.size),
            operation: .sourceOver,
            fraction: 1
        )
        statusImage.unlockFocus()
        statusImage.size = targetSize

        statusImage.isTemplate = false
        return statusImage
    }

    func configureStatusPopover() {
        let view = MenuBarClipboardView(
            store: coordinator.store,
            settings: settings,
            onPick: { [weak self] item in
                self?.closeStatusPopover()
                self?.coordinator.paste(item)
            },
            onCopy: { [weak self] item in
                self?.coordinator.copyOnly(item)
            },
            onPreview: { [weak self] item in
                self?.openFromStatusPopover { $0.showImagePreview(for: item) }
            },
            onTextPreview: { [weak self] item in
                self?.openFromStatusPopover { $0.showTextPreview(for: item) }
            },
            onTranslateText: { [weak self] item in
                self?.openFromStatusPopover { $0.showTextPreview(for: item, translating: true) }
            },
            onFileSystemPreview: { [weak self] item in
                self?.openFromStatusPopover { $0.showFileSystemPreview(for: item) }
            },
            onOpenFileItem: { [weak self] item in
                self?.closeStatusPopover()
                self?.coordinator.openFileSystemItem(for: item)
            },
            onOpenContainingFolder: { [weak self] item in
                self?.closeStatusPopover()
                self?.coordinator.revealInFinder(for: item)
            },
            onCopyFileSystemPath: { [weak self] item in
                self?.coordinator.copyFileSystemPathString(for: item)
            },
            onOpenURL: { [weak self] item in
                self?.closeStatusPopover()
                self?.coordinator.openURLInBrowser(for: item)
            },
            onOpenEmail: { [weak self] item in
                self?.closeStatusPopover()
                self?.coordinator.openEmailComposer(for: item)
            },
            onSaveAs: { [weak self] item in
                self?.saveAsFromStatusPopover(item)
            },
            onOpenPanel: { [weak self] in
                self?.openPanelFromStatusPopover()
            },
            transfers: coordinator.transfers,
            onOpenTransfers: { [weak self] in
                self?.openFromStatusPopover { $0.showTransfers() }
            },
            onOpenStatistics: { [weak self] in
                self?.openFromStatusPopover { $0.showStatisticsWindow() }
            },
            onOpenPreferences: { [weak self] in
                self?.openFromStatusPopover { $0.showSettingsWindow() }
            },
            onQuit: { [weak self] in
                self?.quitApp()
            }
        )

        let popover = NSPopover()
        popover.behavior = .applicationDefined
        popover.delegate = self
        popover.contentSize = NSSize(width: 360, height: 460)
        let controller = FirstMouseHostingController(rootView: view)
        controller.view.appearance = settings.appearanceMode.nsAppearance
        popover.contentViewController = controller
        statusPopover = popover
    }

    func applyAppearance() {
        let appearance = settings.appearanceMode.nsAppearance
        NSApp.appearance = appearance
        coordinator.applyAppearance()
        statusPopover?.contentViewController?.view.appearance = appearance
        statusPopover?.contentViewController?.view.window?.appearance = appearance
    }
}

// MARK: - AppDelegate Popover

@MainActor
extension AppDelegate {
    @objc func toggleStatusPopover() {
        guard let button = statusItem?.button, let popover = statusPopover else { return }

        if popover.isShown {
            closeStatusPopover()
        } else {
            // Activation replaces the frontmost app before the user can choose Open Panel.
            popoverOrigin = NSWorkspace.shared.frontmostApplication
            NSApp.activate(ignoringOtherApps: true)
            popover.show(relativeTo: button.bounds, of: button, preferredEdge: .minY)
            popover.contentViewController?.view.window?.makeKey()
            installPopoverAutoCloseMonitors()
        }
    }

    func popoverDidClose(_ notification: Notification) {
        guard let popover = notification.object as? NSPopover, popover === statusPopover else { return }
        removePopoverAutoCloseMonitors()
        popoverOrigin = nil
        guard let open = pendingWindowOpen else { return }
        pendingWindowOpen = nil
        // Allow AppKit to restore the old key window before requesting a different one.
        DispatchQueue.main.async { [weak self] in
            guard let self, self.statusPopover?.isShown != true else { return }
            open(self.coordinator)
        }
    }
}

@MainActor
private extension AppDelegate {
    func openPanelFromStatusPopover() {
        let origin = popoverOrigin
        openFromStatusPopover { $0.openPanel(returningTo: origin) }
    }

    func openFromStatusPopover(_ open: @escaping (AppCoordinator) -> Void) {
        guard NSApp.modalWindow == nil,
              let popover = statusPopover,
              popover.contentViewController?.view.window?.attachedSheet == nil else { return }
        guard popover.isShown else {
            open(coordinator)
            return
        }
        pendingWindowOpen = open
        let animated = popover.animates
        popover.animates = false
        closeStatusPopover()
        popover.animates = animated
    }

    func closeStatusPopover() {
        // A note editor (or Save As) lives in a separate sheet window, not the popover.
        guard statusPopover?.contentViewController?.view.window?.attachedSheet == nil else { return }
        statusPopover?.performClose(nil)
        removePopoverAutoCloseMonitors()
    }

    func saveAsFromStatusPopover(_ item: ClipboardItem) {
        let popoverWindow = statusPopover?.contentViewController?.view.window
        removePopoverAutoCloseMonitors()

        coordinator.saveAs(item, relativeTo: popoverWindow) { [weak self] in
            guard let self else { return }
            if self.statusPopover?.isShown == true {
                self.installPopoverAutoCloseMonitors()
            }
        }
    }

    func installPopoverAutoCloseMonitors() {
        guard localPopoverMonitor == nil, globalPopoverMonitor == nil else { return }

        localPopoverMonitor = NSEvent.addLocalMonitorForEvents(matching: [.leftMouseDown, .rightMouseDown, .otherMouseDown]) { [weak self] event in
            guard let self else { return event }
            guard let popover = self.statusPopover, popover.isShown else { return event }

            let popoverWindow = popover.contentViewController?.view.window
            let statusWindow = self.statusItem?.button?.window
            if event.window === popoverWindow || event.window === statusWindow {
                return event
            }

            self.closeStatusPopover()
            return event
        }

        globalPopoverMonitor = NSEvent.addGlobalMonitorForEvents(matching: [.leftMouseDown, .rightMouseDown, .otherMouseDown]) { [weak self] _ in
            Task { @MainActor in
                self?.closeStatusPopover()
            }
        }

        if appDeactivationObserver == nil {
            appDeactivationObserver = NotificationCenter.default.addObserver(
                forName: NSApplication.didResignActiveNotification,
                object: nil,
                queue: .main
            ) { [weak self] _ in
                Task { @MainActor in
                    self?.closeStatusPopover()
                }
            }
        }
    }

    func removePopoverAutoCloseMonitors() {
        if let localPopoverMonitor {
            NSEvent.removeMonitor(localPopoverMonitor)
            self.localPopoverMonitor = nil
        }

        if let globalPopoverMonitor {
            NSEvent.removeMonitor(globalPopoverMonitor)
            self.globalPopoverMonitor = nil
        }

        if let appDeactivationObserver {
            NotificationCenter.default.removeObserver(appDeactivationObserver)
            self.appDeactivationObserver = nil
        }
    }

    @objc func quitApp() {
        NSApp.terminate(nil)
    }
}
