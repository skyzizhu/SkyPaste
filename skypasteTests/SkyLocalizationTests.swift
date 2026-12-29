import AppKit
import Foundation
import Testing
@testable import SkyPaste

struct SkyLocalizationTests {
    @Test func regionalLanguageTags() {
        for (tag, language) in [
            "en-US": "en", "fr-CA": "fr", "ko-KR": "ko", "ja-JP": "ja",
            "zh-CN": "zh-Hans", "zh-SG": "zh-Hans", "zh-TW": "zh-Hant",
            "zh-HK": "zh-Hant", "zh-Hant-CN": "zh-Hant", "yue-HK": "zh-Hant"
        ] {
            #expect(L10n.normalizedSupportedLanguage(from: tag) == language, "Locale: \(tag)")
        }
        #expect(L10n.normalizedSupportedLanguage(from: "es-ES") == nil)
    }

    @Test func packagedLanguagesMatchEnglish() throws {
        let root = try #require(Bundle.main.resourceURL)
        func strings(_ language: String) throws -> [String: String] {
            let data = try Data(contentsOf: root.appendingPathComponent("\(language).lproj/Localizable.strings"))
            return try #require(PropertyListSerialization.propertyList(from: data, format: nil) as? [String: String])
        }

        func placeholders(_ text: String) -> [String] {
            text.matches(of: #/%(?:[0-9]+\$)?[@du]/#).map { String($0.output) }
        }

        let english = try strings("en")
        for option in LanguageCatalog.options where option.id != LanguageCatalog.system {
            let translated = try strings(option.id)
            #expect(Set(translated.keys) == Set(english.keys), "Language: \(option.id)")
            #expect(translated["launchspace.title"] == "LaunchSpace")
            #expect(translated["launchspace.subtitle"]?.contains("macOS") == true)
            for (key, value) in translated {
                let reference = try #require(english[key])
                #expect(!value.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty, "\(option.id): \(key)")
                #expect(placeholders(value) == placeholders(reference), "\(option.id): \(key)")
            }
        }
    }

    @MainActor @Test func packagedLaunchSpaceIcon() {
        #expect(NSImage(named: "launchspace-icon") != nil)
    }
}
