import Carbon
import Foundation

@MainActor
final class HotKeyManager {
    private static weak var shared: HotKeyManager?
    private nonisolated static let signature: OSType = 0x5053544E
    private var eventHandlerRef: EventHandlerRef?
    private var registered: [HotKeyAction: (binding: HotKeyBinding, ref: EventHotKeyRef)] = [:]
    private var onPressed: ((HotKeyAction) -> Void)?

    func register(_ preferences: HotKeyPreferences, onPressed: @escaping (HotKeyAction) -> Void) -> Set<HotKeyAction> {
        let desired = preferences.registrations
        self.onPressed = onPressed
        // Release changed shortcuts first so a combination can move between actions.
        for action in HotKeyAction.allCases {
            if let existing = registered[action], existing.binding != desired[action] {
                UnregisterEventHotKey(existing.ref)
                registered[action] = nil
            }
        }
        guard eventHandlerRef != nil || installHandler() else { return Set(desired.keys) }

        var unavailable: Set<HotKeyAction> = []
        for (action, binding) in desired where registered[action] == nil {
            let id = EventHotKeyID(signature: Self.signature, id: action.rawValue)
            var ref: EventHotKeyRef?
            let status = RegisterEventHotKey(binding.keyCode, binding.modifiers, id, GetApplicationEventTarget(), 0, &ref)
            if status == noErr, let ref {
                registered[action] = (binding, ref)
            } else {
                unavailable.insert(action)
            }
        }
        return unavailable
    }

    private func installHandler() -> Bool {
        var eventType = EventTypeSpec(eventClass: OSType(kEventClassKeyboard), eventKind: UInt32(kEventHotKeyPressed))
        let status = InstallEventHandler(
            GetApplicationEventTarget(),
            { _, event, _ in
                guard let event else { return OSStatus(eventNotHandledErr) }
                var id = EventHotKeyID()
                let status = GetEventParameter(
                    event, EventParamName(kEventParamDirectObject), EventParamType(typeEventHotKeyID),
                    nil, MemoryLayout<EventHotKeyID>.size, nil, &id
                )
                guard status == noErr, id.signature == HotKeyManager.signature,
                      let action = HotKeyAction(rawValue: id.id) else { return OSStatus(eventNotHandledErr) }
                Task { @MainActor in
                    guard let manager = HotKeyManager.shared, manager.registered[action] != nil else { return }
                    manager.onPressed?(action)
                }
                return noErr
            },
            1, &eventType, nil, &eventHandlerRef
        )
        guard status == noErr else { return false }
        HotKeyManager.shared = self
        return true
    }

    func unregister() {
        for entry in registered.values { UnregisterEventHotKey(entry.ref) }
        registered.removeAll()
        if let eventHandlerRef {
            RemoveEventHandler(eventHandlerRef)
            self.eventHandlerRef = nil
        }
        onPressed = nil
        if HotKeyManager.shared === self { HotKeyManager.shared = nil }
    }
}
