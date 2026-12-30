import Carbon
import Foundation

struct HotKeyOption: Identifiable, Hashable {
    let id: UInt32
    let title: String
}

struct HotKeyCatalog {
    static let options: [HotKeyOption] = [
        .init(id: UInt32(kVK_ANSI_A), title: "A"),
        .init(id: UInt32(kVK_ANSI_B), title: "B"),
        .init(id: UInt32(kVK_ANSI_C), title: "C"),
        .init(id: UInt32(kVK_ANSI_D), title: "D"),
        .init(id: UInt32(kVK_ANSI_E), title: "E"),
        .init(id: UInt32(kVK_ANSI_F), title: "F"),
        .init(id: UInt32(kVK_ANSI_G), title: "G"),
        .init(id: UInt32(kVK_ANSI_H), title: "H"),
        .init(id: UInt32(kVK_ANSI_I), title: "I"),
        .init(id: UInt32(kVK_ANSI_J), title: "J"),
        .init(id: UInt32(kVK_ANSI_K), title: "K"),
        .init(id: UInt32(kVK_ANSI_L), title: "L"),
        .init(id: UInt32(kVK_ANSI_M), title: "M"),
        .init(id: UInt32(kVK_ANSI_N), title: "N"),
        .init(id: UInt32(kVK_ANSI_O), title: "O"),
        .init(id: UInt32(kVK_ANSI_P), title: "P"),
        .init(id: UInt32(kVK_ANSI_Q), title: "Q"),
        .init(id: UInt32(kVK_ANSI_R), title: "R"),
        .init(id: UInt32(kVK_ANSI_S), title: "S"),
        .init(id: UInt32(kVK_ANSI_T), title: "T"),
        .init(id: UInt32(kVK_ANSI_U), title: "U"),
        .init(id: UInt32(kVK_ANSI_V), title: "V"),
        .init(id: UInt32(kVK_ANSI_W), title: "W"),
        .init(id: UInt32(kVK_ANSI_X), title: "X"),
        .init(id: UInt32(kVK_ANSI_Y), title: "Y"),
        .init(id: UInt32(kVK_ANSI_Z), title: "Z")
    ]

    static func title(for keyCode: UInt32) -> String {
        options.first(where: { $0.id == keyCode })?.title ?? L10n.format("hotkey.keycode", keyCode)
    }
}

enum HotKeyAction: UInt32, CaseIterable {
    case panel = 1
    case menuBar = 2
}

struct HotKeyBinding: Equatable {
    var keyCode = UInt32(kVK_ANSI_V)
    var command = false
    var shift = false
    var option = false
    var control = false

    var modifiers: UInt32 {
        var flags: UInt32 = 0
        if command { flags |= UInt32(cmdKey) }
        if shift { flags |= UInt32(shiftKey) }
        if option { flags |= UInt32(optionKey) }
        if control { flags |= UInt32(controlKey) }
        return flags
    }

    var displayText: String {
        var parts: [String] = []
        if command { parts.append(L10n.tr("hotkey.cmd")) }
        if shift { parts.append(L10n.tr("hotkey.shift")) }
        if option { parts.append(L10n.tr("hotkey.option")) }
        if control { parts.append(L10n.tr("hotkey.control")) }
        parts.append(HotKeyCatalog.title(for: keyCode))
        return parts.joined(separator: "+")
    }
}

struct HotKeyPreferences: Equatable {
    var panel: HotKeyBinding
    var menuBar: HotKeyBinding
    var menuBarEnabled: Bool

    init(defaults: UserDefaults) {
        func read(_ prefix: String, fallback: HotKeyBinding) -> HotKeyBinding {
            // A has key code zero, so distinguish it from an unset preference.
            let saved = defaults.object(forKey: prefix + "Code") as? UInt32
            let code = HotKeyCatalog.options.first { $0.id == saved }?.id ?? fallback.keyCode
            return HotKeyBinding(
                keyCode: code,
                command: defaults.object(forKey: prefix + "Command") as? Bool ?? fallback.command,
                shift: defaults.object(forKey: prefix + "Shift") as? Bool ?? fallback.shift,
                option: defaults.object(forKey: prefix + "Option") as? Bool ?? fallback.option,
                control: defaults.object(forKey: prefix + "Control") as? Bool ?? fallback.control
            )
        }
        panel = read("settings.hotKey", fallback: HotKeyBinding(command: true, shift: true))
        let preferred = HotKeyBinding(shift: true, control: true)
        menuBar = read("settings.menuBarHotKey", fallback: panel == preferred
            ? HotKeyBinding(option: true, control: true) : preferred)
        menuBarEnabled = defaults.object(forKey: "settings.menuBarHotKeyEnabled") as? Bool ?? true
    }

    func save(to defaults: UserDefaults) {
        func write(_ binding: HotKeyBinding, prefix: String) {
            defaults.set(Int(binding.keyCode), forKey: prefix + "Code")
            defaults.set(binding.command, forKey: prefix + "Command")
            defaults.set(binding.shift, forKey: prefix + "Shift")
            defaults.set(binding.option, forKey: prefix + "Option")
            defaults.set(binding.control, forKey: prefix + "Control")
        }
        write(panel, prefix: "settings.hotKey")
        write(menuBar, prefix: "settings.menuBarHotKey")
        defaults.set(menuBarEnabled, forKey: "settings.menuBarHotKeyEnabled")
    }

    func warning(for action: HotKeyAction) -> String? {
        let binding = action == .panel ? panel : menuBar
        if !binding.command && !binding.option && !binding.control { return "hotkey.needs_modifier" }
        if action == .menuBar && menuBar == panel { return "hotkey.duplicate" }
        return nil
    }

    var registrations: [HotKeyAction: HotKeyBinding] {
        var result: [HotKeyAction: HotKeyBinding] = [:]
        if warning(for: .panel) == nil { result[.panel] = panel }
        if menuBarEnabled && warning(for: .menuBar) == nil { result[.menuBar] = menuBar }
        return result
    }
}
