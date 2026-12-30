import Carbon
import Foundation
import Testing
@testable import SkyPaste

struct SkyHotKeyPreferencesTests {
    private func withDefaults(_ test: (UserDefaults) -> Void) throws {
        let suite = "SkyPaste.HotKeys." + UUID().uuidString
        let defaults = try #require(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        test(defaults)
    }

    @Test func defaultsRegisterTwoDifferentActions() throws {
        try withDefaults { defaults in
            let prefs = HotKeyPreferences(defaults: defaults)
            #expect(prefs.menuBarEnabled)
            #expect(prefs.registrations[.panel]?.modifiers == UInt32(cmdKey | shiftKey))
            #expect(prefs.registrations[.menuBar]?.modifiers == UInt32(controlKey | shiftKey))
            #expect(prefs.menuBar.keyCode == UInt32(kVK_ANSI_V))
        }
    }

    @Test func disablingOnlyRemovesMenuShortcutAndRemembersItsKey() throws {
        try withDefaults { defaults in
            var prefs = HotKeyPreferences(defaults: defaults)
            prefs.menuBar = HotKeyBinding(keyCode: UInt32(kVK_ANSI_A), option: true)
            prefs.menuBarEnabled = false
            prefs.save(to: defaults)

            var restored = HotKeyPreferences(defaults: defaults)
            #expect(restored == prefs)
            #expect(restored.registrations == [.panel: prefs.panel])
            restored.menuBarEnabled = true
            #expect(restored.registrations[.menuBar] == prefs.menuBar)
        }
    }

    @Test func honorsLegacyPanelBindingEvenWhenItUsesTheNewDefault() throws {
        try withDefaults { defaults in
            defaults.set(Int(kVK_ANSI_V), forKey: "settings.hotKeyCode")
            defaults.set(false, forKey: "settings.hotKeyCommand")
            defaults.set(true, forKey: "settings.hotKeyControl")
            let prefs = HotKeyPreferences(defaults: defaults)
            #expect(prefs.panel == HotKeyBinding(shift: true, control: true))
            #expect(prefs.registrations.count == 2)
            #expect(prefs.menuBar != prefs.panel)

            defaults.set(Int(kVK_ANSI_A), forKey: "settings.hotKeyCode")
            #expect(HotKeyPreferences(defaults: defaults).panel.keyCode == UInt32(kVK_ANSI_A))
        }
    }

    @Test func conflictsPreservePanelAndNeverCaptureNormalTyping() throws {
        try withDefaults { defaults in
            var prefs = HotKeyPreferences(defaults: defaults)
            prefs.menuBar = prefs.panel
            #expect(prefs.warning(for: .menuBar) == "hotkey.duplicate")
            #expect(prefs.registrations == [.panel: prefs.panel])
            prefs.menuBar = HotKeyBinding()
            #expect(prefs.registrations[.menuBar] == nil)
            prefs.menuBar.shift = true
            #expect(prefs.registrations[.menuBar] == nil)
            prefs.menuBar.option = true
            #expect(prefs.registrations.count == 2)
        }
    }
}
