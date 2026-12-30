import Foundation
import Observation

// Register SwiftUI reads without rebuilding windows or resetting in-progress edits.
private final class LanguageSelection: Observable, Sendable {
    let registrar = ObservationRegistrar()

    var code: String {
        registrar.access(self, keyPath: \.code)
        return UserDefaults.standard.string(forKey: LanguageCatalog.defaultsKey) ?? LanguageCatalog.system
    }

    func changed() {
        registrar.withMutation(of: self, keyPath: \.code) {}
    }
}

enum L10n {
    private static var resourceBundle: Bundle {
        #if SWIFT_PACKAGE
        return .module
        #else
        return .main
        #endif
    }

    private static let selection = LanguageSelection()

    static func languageDidChange() {
        selection.changed()
    }

    static var currentLanguageCode: String {
        let stored = selection.code
        if stored != LanguageCatalog.system, LanguageCatalog.isSupported(stored) {
            return stored
        }
        return resolvedSystemLanguageCode()
    }

    private static var bundle: Bundle {
        let languageCode = currentLanguageCode
        guard languageCode != LanguageCatalog.system else { return resourceBundle }

        if let path = resourceBundle.path(forResource: resourceFolderName(for: languageCode), ofType: "lproj"),
           let bundle = Bundle(path: path) {
            return bundle
        }

        return resourceBundle
    }

    static var locale: Locale {
        let languageCode = currentLanguageCode
        return languageCode == LanguageCatalog.system ? .current : Locale(identifier: languageCode)
    }

    static func tr(_ key: String) -> String {
        String(localized: String.LocalizationValue(key), bundle: bundle, locale: locale)
    }

    static func format(_ key: String, _ arguments: CVarArg...) -> String {
        let format = tr(key)
        return String(format: format, locale: locale, arguments: arguments)
    }

    static func fileSize(_ bytes: Int64) -> String {
        bytes.formatted(.byteCount(style: .file, spellsOutZero: false).locale(locale))
    }

    static func sectionTitle(for day: Date) -> String {
        let calendar = Calendar.current
        if calendar.isDateInToday(day) { return tr("section.today") }
        if calendar.isDateInYesterday(day) { return tr("section.yesterday") }

        let formatter = DateFormatter()
        formatter.locale = locale
        formatter.setLocalizedDateFormatFromTemplate("yyyyMMdd")
        return formatter.string(from: day)
    }

    static func timeText(_ date: Date) -> String {
        var formatStyle = Date.FormatStyle(date: .omitted, time: .standard)
        formatStyle.locale = locale
        return date.formatted(formatStyle)
    }

    static func dateTimeText(_ date: Date) -> String {
        var formatStyle = Date.FormatStyle(date: .abbreviated, time: .shortened)
        formatStyle.locale = locale
        return date.formatted(formatStyle)
    }

    private static func resolvedSystemLanguageCode() -> String {
        let preferred = Locale.preferredLanguages
        for candidate in preferred {
            if let matched = normalizedSupportedLanguage(from: candidate) {
                return matched
            }
        }

        if let matched = normalizedSupportedLanguage(from: Locale.current.identifier) {
            return matched
        }

        return LanguageCatalog.system
    }

    static func normalizedSupportedLanguage(from identifier: String) -> String? {
        let language = Locale.Language(identifier: identifier)
        guard let code = language.languageCode?.identifier else { return nil }
        if code == "zh" || code == "yue" {
            // Respect an explicit script before falling back to regional defaults.
            let subtags = identifier.lowercased().split { $0 == "-" || $0 == "_" }
            if subtags.contains("hans") { return "zh-Hans" }
            if subtags.contains("hant") { return "zh-Hant" }
            let traditional = code == "yue" || ["TW", "HK", "MO"].contains(language.region?.identifier ?? "")
            return traditional || language.script?.identifier == "Hant" ? "zh-Hant" : "zh-Hans"
        }
        return LanguageCatalog.isSupported(code) ? code : nil
    }

    private static func resourceFolderName(for languageCode: String) -> String {
        switch languageCode {
        case "zh-Hans":
            return "zh-Hans"
        case "zh-Hant":
            return "zh-Hant"
        default:
            return languageCode
        }
    }
}
