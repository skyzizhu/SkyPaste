import AppKit
import Testing
@testable import SkyPaste

@MainActor
struct SkyWindowPresentationTests {
    @Test func panelAndPagesShareTheSameWindowLevel() {
        let rect = NSRect(x: 0, y: 0, width: 320, height: 240)
        let panel = NSPanel(contentRect: rect, styleMask: [.titled, .closable, .fullSizeContentView],
                            backing: .buffered, defer: false)
        let page = NSWindow(contentRect: rect, styleMask: [.titled, .closable, .miniaturizable],
                            backing: .buffered, defer: false)
        panel.isFloatingPanel = true
        panel.level = .floating
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]

        for window in [panel, page] {
            SkyWindowPresentation.configure(window)
            #expect(window.level == .normal)
            #expect(window.canBecomeKey)
            #expect(window.collectionBehavior.contains(.moveToActiveSpace))
            #expect(window.collectionBehavior.contains(.fullScreenAuxiliary))
            #expect(!window.collectionBehavior.contains(.canJoinAllSpaces))
            #expect(!window.isReleasedWhenClosed)
            #expect(window.tabbingMode == .disallowed)
        }
        #expect(!panel.isFloatingPanel)
        #expect(!panel.hidesOnDeactivate)
    }

    private final class PresentationProbe: NSWindow {
        var requests: [String] = []
        override func makeKeyAndOrderFront(_ sender: Any?) { requests.append("key") }
        override func orderFrontRegardless() { requests.append("front") }
    }

    @Test func explicitOpenRequestsFocusAndCrossAppOrdering() {
        let window = PresentationProbe(contentRect: NSRect(x: 0, y: 0, width: 320, height: 240),
                                       styleMask: [.titled, .closable], backing: .buffered, defer: false)
        SkyWindowPresentation.configure(window)
        SkyWindowPresentation.present(window)
        #expect(window.requests == ["key", "front"])
        #expect(window.level == .normal)
    }

    @Test func shortcutHidesOnlyTheFocusedPanelWithoutASheet() {
        #expect(SkyWindowPresentation.shouldHidePanel(isActive: true, isKey: true, hasSheet: false))
        #expect(!SkyWindowPresentation.shouldHidePanel(isActive: true, isKey: false, hasSheet: false))
        #expect(!SkyWindowPresentation.shouldHidePanel(isActive: false, isKey: true, hasSheet: false))
        #expect(!SkyWindowPresentation.shouldHidePanel(isActive: true, isKey: true, hasSheet: true))
    }
}
