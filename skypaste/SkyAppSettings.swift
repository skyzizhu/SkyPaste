import AppKit
import Foundation
import ServiceManagement

struct LanguageOption: Identifiable, Hashable {
    let id: String
    let titleKey: String
}

struct LanguageCatalog {
    static let system = "system"
    static let defaultsKey = "settings.languageCode"
    static let options: [LanguageOption] = [
        .init(id: system, titleKey: "language.system"),
        .init(id: "en", titleKey: "language.en"),
        .init(id: "zh-Hans", titleKey: "language.zh-Hans"),
        .init(id: "zh-Hant", titleKey: "language.zh-Hant"),
        .init(id: "ja", titleKey: "language.ja"),
        .init(id: "ko", titleKey: "language.ko"),
        .init(id: "fr", titleKey: "language.fr")
    ]

    static func isSupported(_ languageCode: String) -> Bool {
        options.contains(where: { $0.id == languageCode })
    }
}

enum AppAppearanceMode: String, CaseIterable, Identifiable {
    case system
    case light
    case dark

    var id: String { rawValue }

    var titleKey: String {
        switch self {
        case .system:
            return "appearance.system"
        case .light:
            return "appearance.light"
        case .dark:
            return "appearance.dark"
        }
    }

    var nsAppearance: NSAppearance? {
        switch self {
        case .system:
            return nil
        case .light:
            return NSAppearance(named: .aqua)
        case .dark:
            return NSAppearance(named: .darkAqua)
        }
    }
}

@MainActor
final class AppSettings: ObservableObject {
    static let shared = AppSettings()

    @Published private(set) var historyLimit: Int {
        didSet {
            defaults.set(historyLimit, forKey: Keys.historyLimit)
        }
    }

    @Published var hotKeys: HotKeyPreferences {
        didSet {
            guard oldValue != hotKeys else { return }
            hotKeys.save(to: defaults)
            NotificationCenter.default.post(name: .hotKeySettingsChanged, object: nil)
        }
    }
    @Published var unavailableHotKeys: Set<HotKeyAction> = []

    @Published var ignoredAppsInput: String {
        didSet {
            defaults.set(ignoredAppsInput, forKey: Keys.ignoredAppsInput)
        }
    }

    @Published var launchAtLogin: Bool {
        didSet {
            defaults.set(launchAtLogin, forKey: Keys.launchAtLogin)
            applyLaunchAtLoginSetting(reportUnavailable: true)
        }
    }

    @Published var autoPasteEnabled: Bool {
        didSet {
            defaults.set(autoPasteEnabled, forKey: Keys.autoPasteEnabled)
        }
    }

    @Published var privacyContentFilteringEnabled: Bool {
        didSet {
            defaults.set(privacyContentFilteringEnabled, forKey: Keys.privacyContentFilteringEnabled)
        }
    }

    @Published var capturePaused: Bool {
        didSet { defaults.set(capturePaused, forKey: Keys.capturePaused) }
    }

    @Published var receiveUniversalClipboardEnabled: Bool {
        didSet {
            defaults.set(receiveUniversalClipboardEnabled, forKey: Keys.receiveUniversalClipboardEnabled)
        }
    }

    @Published var iCloudSyncEnabled: Bool {
        didSet {
            defaults.set(iCloudSyncEnabled, forKey: Keys.iCloudSyncEnabled)
            if oldValue != iCloudSyncEnabled {
                NotificationCenter.default.post(name: .iCloudSyncSettingsChanged, object: nil)
            }
        }
    }

    @Published var iCloudSyncUploadEnabled: Bool {
        didSet {
            defaults.set(iCloudSyncUploadEnabled, forKey: Keys.iCloudSyncUploadEnabled)
            if oldValue != iCloudSyncUploadEnabled {
                NotificationCenter.default.post(name: .iCloudSyncSettingsChanged, object: nil)
            }
        }
    }

    @Published var iCloudSyncReceiveEnabled: Bool {
        didSet {
            defaults.set(iCloudSyncReceiveEnabled, forKey: Keys.iCloudSyncReceiveEnabled)
            if oldValue != iCloudSyncReceiveEnabled {
                NotificationCenter.default.post(name: .iCloudSyncSettingsChanged, object: nil)
            }
        }
    }

    @Published var languageCode: String {
        didSet {
            if !LanguageCatalog.isSupported(languageCode) {
                languageCode = LanguageCatalog.system
            }
            defaults.set(languageCode, forKey: Keys.languageCode)
            if oldValue != languageCode {
                L10n.languageDidChange()
                NotificationCenter.default.post(name: .languageSettingsChanged, object: nil)
            }
        }
    }

    @Published var appearanceMode: AppAppearanceMode {
        didSet {
            defaults.set(appearanceMode.rawValue, forKey: Keys.appearanceMode)
            if oldValue != appearanceMode {
                NotificationCenter.default.post(name: .appearanceSettingsChanged, object: nil)
            }
        }
    }

    var orderedFilters: [ClipboardFilter] {
        ClipboardFilter.displayOrder(from: filterOrder)
    }

    func setHistoryLimit(_ newValue: Int) {
        let clamped = Self.clampHistoryLimit(newValue)
        guard historyLimit != clamped else { return }
        historyLimit = clamped
    }

    func saveFilterOrder(_ newValue: [ClipboardFilter]) {
        setFilterOrder(newValue)
    }

    var ignoredApps: Set<String> {
        let separators = CharacterSet(charactersIn: ",\n")
        return Set(
            ignoredAppsInput
                .components(separatedBy: separators)
                .map { $0.trimmingCharacters(in: .whitespacesAndNewlines) }
                .map { $0.folding(options: [.caseInsensitive, .diacriticInsensitive], locale: .current) }
                .filter { !$0.isEmpty }
        )
    }

    private let defaults = UserDefaults.standard
    private let filterOrderPersistenceQueue = DispatchQueue(label: "com.huaibor.skypaste.filter-order-persistence", qos: .utility)
    private var filterOrder: [ClipboardFilter] {
        didSet {
            let rawValues = filterOrder.map(\.rawValue)
            filterOrderPersistenceQueue.async {
                UserDefaults.standard.set(rawValues, forKey: Keys.filterOrder)
                DispatchQueue.main.async {
                    NotificationCenter.default.post(name: .filterOrderSettingsChanged, object: nil)
                }
            }
        }
    }

    private enum Keys {
        static let historyLimit = "settings.historyLimit"
        static let ignoredAppsInput = "settings.ignoredAppsInput"
        static let launchAtLogin = "settings.launchAtLogin"
        static let autoPasteEnabled = "settings.autoPasteEnabled"
        static let privacyContentFilteringEnabled = "settings.privacyContentFilteringEnabled"
        static let capturePaused = "settings.capturePaused"
        static let receiveUniversalClipboardEnabled = "settings.receiveUniversalClipboardEnabled"
        static let iCloudSyncEnabled = "settings.iCloudSyncEnabled"
        static let iCloudSyncUploadEnabled = "settings.iCloudSyncUploadEnabled"
        static let iCloudSyncReceiveEnabled = "settings.iCloudSyncReceiveEnabled"
        static let languageCode = LanguageCatalog.defaultsKey
        static let appearanceMode = "settings.appearanceMode"
        static let filterOrder = "settings.filterOrder"
    }

    private init() {
        let savedHistory = defaults.integer(forKey: Keys.historyLimit)
        self.historyLimit = Self.clampHistoryLimit(savedHistory == 0 ? 200 : savedHistory)

        self.hotKeys = HotKeyPreferences(defaults: defaults)
        self.ignoredAppsInput = defaults.string(forKey: Keys.ignoredAppsInput) ?? ""
        self.launchAtLogin = defaults.object(forKey: Keys.launchAtLogin) as? Bool ?? true
        self.autoPasteEnabled = defaults.object(forKey: Keys.autoPasteEnabled) as? Bool ?? !AppDistribution.isAppStoreBuild
        self.privacyContentFilteringEnabled = defaults.object(forKey: Keys.privacyContentFilteringEnabled) as? Bool ?? false
        self.capturePaused = defaults.bool(forKey: Keys.capturePaused)
        self.receiveUniversalClipboardEnabled = defaults.object(forKey: Keys.receiveUniversalClipboardEnabled) as? Bool ?? true
        self.iCloudSyncEnabled = defaults.object(forKey: Keys.iCloudSyncEnabled) as? Bool ?? false
        self.iCloudSyncUploadEnabled = defaults.object(forKey: Keys.iCloudSyncUploadEnabled) as? Bool ?? true
        self.iCloudSyncReceiveEnabled = defaults.object(forKey: Keys.iCloudSyncReceiveEnabled) as? Bool ?? true
        let savedLanguage = defaults.string(forKey: Keys.languageCode) ?? LanguageCatalog.system
        self.languageCode = LanguageCatalog.isSupported(savedLanguage) ? savedLanguage : LanguageCatalog.system
        let savedAppearance = defaults.string(forKey: Keys.appearanceMode) ?? AppAppearanceMode.system.rawValue
        self.appearanceMode = AppAppearanceMode(rawValue: savedAppearance) ?? .system
        let savedFilterOrder = (defaults.array(forKey: Keys.filterOrder) as? [String] ?? [])
            .compactMap(ClipboardFilter.init(rawValue:))
        self.filterOrder = ClipboardFilter.normalizedReorderableOrder(savedFilterOrder)

        applyLaunchAtLoginSetting(reportUnavailable: false)
    }

    private func applyLaunchAtLoginSetting(reportUnavailable: Bool) {
        guard #available(macOS 13.0, *) else { return }
        guard Self.canConfigureLaunchAtLogin(for: Bundle.main.bundleURL) else {
            if reportUnavailable, launchAtLogin {
                print("[AppSettings] Launch at login is unavailable unless SkyPaste is installed in Applications.")
            }
            return
        }

        do {
            if launchAtLogin {
                try SMAppService.mainApp.register()
            } else {
                try SMAppService.mainApp.unregister()
            }
        } catch {
            let message = Self.describeLaunchAtLoginError(error)
            print("[AppSettings] Launch at login update failed: \(message)")
        }
    }

    nonisolated static func canConfigureLaunchAtLogin(for bundleURL: URL) -> Bool {
        let standardizedPath = bundleURL.standardizedFileURL.path
        let applicationsRoots = [
            URL(fileURLWithPath: "/Applications", isDirectory: true).path,
            FileManager.default.homeDirectoryForCurrentUser
                .appendingPathComponent("Applications", isDirectory: true)
                .path
        ]

        return applicationsRoots.contains { root in
            standardizedPath == root || standardizedPath.hasPrefix(root + "/")
        }
    }

    private static func describeLaunchAtLoginError(_ error: Error) -> String {
        let nsError = error as NSError
        if nsError.domain == "SMAppServiceErrorDomain",
           nsError.code == 1 {
            return "Operation not permitted. Install SkyPaste in Applications before enabling launch at login."
        }

        return error.localizedDescription
    }

    private static func clampHistoryLimit(_ value: Int) -> Int {
        min(max(value, 20), 1000)
    }

    private func setFilterOrder(_ newValue: [ClipboardFilter]) {
        let normalized = ClipboardFilter.normalizedReorderableOrder(newValue)
        guard filterOrder != normalized else { return }
        filterOrder = normalized
    }
}

extension Notification.Name {
    static let hotKeySettingsChanged = Notification.Name("hotKeySettingsChanged")
    static let languageSettingsChanged = Notification.Name("languageSettingsChanged")
    static let iCloudSyncSettingsChanged = Notification.Name("iCloudSyncSettingsChanged")
    static let appearanceSettingsChanged = Notification.Name("appearanceSettingsChanged")
    static let filterOrderSettingsChanged = Notification.Name("filterOrderSettingsChanged")
}
