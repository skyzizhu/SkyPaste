import AppKit
import UniformTypeIdentifiers

enum CodeEditorService {
    @MainActor
    static func open(_ item: ClipboardItem) {
        guard item.isCode, let text = item.previewText else { return }

        Task {
            do {
                try await openFile(containing: text)
            } catch {
                let alert = NSAlert()
                alert.messageText = L10n.tr("open.code_editor_error")
                alert.alertStyle = .warning
                alert.addButton(withTitle: L10n.tr("menu.ok"))
                if let window = NSApp.keyWindow, window.canBecomeMain {
                    _ = await alert.beginSheetModal(for: window)
                } else {
                    NSApp.activate(ignoringOtherApps: true)
                    alert.runModal()
                }
            }
        }
    }

    @MainActor
    private static func openFile(containing text: String) async throws {
        let url = try await Task.detached(priority: .userInitiated) {
            try makeTemporaryFile(containing: text)
        }.value
        let workspace = NSWorkspace.shared
        do {
            // Open markup as source, not as a web page in the default browser.
            if !["html", "xml", "css"].contains(url.pathExtension),
               let _ = try? await workspace.open(url, configuration: NSWorkspace.OpenConfiguration()) {
                return
            }
            guard let editor = workspace.urlForApplication(toOpen: .plainText)
                ?? workspace.urlForApplication(withBundleIdentifier: "com.apple.TextEdit") else {
                throw CocoaError(.fileReadUnknown)
            }
            _ = try await workspace.open([url], withApplicationAt: editor, configuration: NSWorkspace.OpenConfiguration())
        } catch {
            try? FileManager.default.removeItem(at: url.deletingLastPathComponent())
            throw error
        }
    }

    static func makeTemporaryFile(
        containing text: String,
        in root: URL = FileManager.default.temporaryDirectory
    ) throws -> URL {
        let directory = root.appendingPathComponent("SkyPaste-Code-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: false,
                                                attributes: [.posixPermissions: 0o700])
        let document = CodeEditorDocument(text)
        let url = directory.appendingPathComponent("SkyPaste-Code").appendingPathExtension(document.fileExtension)
        do {
            try document.source.write(to: url, atomically: true, encoding: .utf8)
            return url
        } catch {
            try? FileManager.default.removeItem(at: directory)
            throw error
        }
    }
}
