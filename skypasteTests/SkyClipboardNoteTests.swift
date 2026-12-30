import Foundation
import SQLite3
import Testing
@testable import SkyPaste

@MainActor
struct SkyClipboardNoteTests {
    private func withDatabase(_ test: (URL) throws -> Void) throws {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: directory) }
        try test(directory.appendingPathComponent("history.sqlite"))
    }

    @Test func migrationPreservesOldRowsAndAllowsEditingNotes() throws {
        try withDatabase { url in
            // Use an exactly representable timestamp for the SQLite epoch conversion.
            let first = ClipboardItem(id: UUID(), createdAt: Date(timeIntervalSince1970: 1_700_000_000),
                                      content: .text("Original"), fingerprint: "old")
            try ClipboardDatabase(fileURL: url).save(first, maxItems: 10)
            do {
                var connection: OpaquePointer?
                try #require(sqlite3_open(url.path, &connection) == SQLITE_OK)
                defer { sqlite3_close(connection) }
                try #require(sqlite3_exec(connection, "ALTER TABLE clipboard_items DROP COLUMN note",
                                          nil, nil, nil) == SQLITE_OK)
            }
            let db = try ClipboardDatabase(fileURL: url)
            #expect(try db.loadItem(id: first.id) == first)
            #expect(try db.setNote("Résumé\n第一行", forID: first.id))
            let reopened = try ClipboardDatabase(fileURL: url)
            #expect(try reopened.loadRecent(limit: 1).first?.note == "Résumé\n第一行")
            #expect(try reopened.loadVisibleItems(historyLimit: 1).first?.content == first.content)
            #expect(try !reopened.setNote("Missing", forID: UUID()))
        }
    }

    @Test func noteFollowsRecopyWithoutAffectingContentOrStatistics() throws {
        try withDatabase { url in
            let db = try ClipboardDatabase(fileURL: url)
            let store = ClipboardStore(settings: .shared, database: db)
            let original = ClipboardItem(content: .text("https://example.com"), fingerprint: "link")
            store.add(original)
            store.toggleFavorite(for: original.id)
            let count = store.statisticsRevision
            try store.updateNote("  Project Alpha\n项目  ", for: original)
            let annotated = try #require(store.items(for: .favorites).first)
            #expect(annotated.noteSummary == "Project Alpha 项目")
            #expect(ClipboardSearchQuery(rawValue: "type:url alpha 项目").matches(annotated))
            #expect(annotated.content == original.content)
            #expect((ClipboardSharingService.sharingItems(for: annotated).first as? URL)?.absoluteString == "https://example.com")
            #expect(store.statisticsRevision == count)

            let refreshed = ClipboardItem(content: original.content, fingerprint: original.fingerprint)
            store.add(refreshed, publishLocalCopy: true)
            #expect(store.items.first?.id == refreshed.id)
            #expect(try db.loadItem(id: refreshed.id)?.note == annotated.note)
            try store.updateNote("Updated", for: annotated)
            #expect(throws: ClipboardStore.NoteError.changed) { try store.updateNote("Stale", for: annotated) }
            let latest = try #require(store.items.first)
            #expect(latest.note == "Updated")
            store.deleteItem(latest.id)
            #expect(throws: ClipboardStore.NoteError.missing) { try store.updateNote("Stale", for: latest) }
            store.undoDelete()
            #expect(try db.loadItem(id: latest.id)?.note == "Updated")
            try store.updateNote("", for: latest)
            #expect(try db.loadItem(id: latest.id)?.note == "")
            #expect(store.items.first?.isFavorite == true)
        }
    }

    @Test func differentImagesWithTheSameLegacyKeyKeepSeparateNotesAndFavorites() throws {
        try withDatabase { url in
            let db = try ClipboardDatabase(fileURL: url)
            let header = Data(repeating: 0, count: 64)
            let first = header + Data([1, 2, 3])
            let second = header + Data([1, 3, 2])
            let legacy = ClipboardDecoder.legacyImageFingerprint(first)
            #expect(legacy == ClipboardDecoder.legacyImageFingerprint(second))
            #expect(ClipboardDecoder.imageFingerprint(first) != ClipboardDecoder.imageFingerprint(second))
            let existing = ClipboardItem(id: UUID(), createdAt: Date(),
                content: .image(data: first, name: nil, originalByteCount: first.count, previewOnly: false),
                fingerprint: legacy, isFavorite: true, note: "Original")
            try db.save(existing, maxItems: 10)
            let store = ClipboardStore(settings: .shared, database: db)
            store.addDesktopImage(id: UUID(), png: second, deviceName: "PC", platform: "windows")
            let other = try #require(store.items.first)
            #expect(store.items.count == 2)
            #expect(other.note.isEmpty && !other.isFavorite)
            try store.updateNote("Second", for: other)

            store.addDesktopImage(id: UUID(), png: first, deviceName: "PC", platform: "windows")
            #expect(store.items.count == 2)
            #expect(store.items.first?.note == "Original")
            #expect(store.items.first?.isFavorite == true)
            let restored = try db.loadRecent(limit: 10)
            #expect(restored.first(where: { $0.previewImageData == first })?.note == "Original")
            #expect(restored.first(where: { $0.previewImageData == second })?.note == "Second")
        }
    }

    @Test func receivingDesktopFilePreservesItsNote() throws {
        try withDatabase { url in
            let db = try ClipboardDatabase(fileURL: url)
            let store = ClipboardStore(settings: .shared, database: db)
            let id = UUID()
            let offer = DesktopFileOffer(peerKey: "peer", entries: [.init(path: "a.txt", directory: false, size: 30)])
            store.addDesktopFileOffer(id: id, offer: offer, deviceName: "PC", platform: "windows")
            let pending = try #require(store.items.first)
            try store.updateNote("Review later", for: pending)
            let completed = try #require(store.completeDesktopFileOffer(id: id, urls: [url]))
            #expect(completed.note == "Review later")
            #expect(try db.loadItem(id: id)?.note == completed.note)
        }
    }

    @Test func fileAndImageNotesSurviveHistoryAndPreviewConversion() throws {
        try withDatabase { url in
            let db = try ClipboardDatabase(fileURL: url)
            let image = ClipboardItem(content: .image(data: Data([1, 2, 3]), name: "image.png",
                originalByteCount: 3, previewOnly: false), fingerprint: "image")
            let files = ClipboardItem(content: .fileURLs(urls: [url], pasteboardPayload: nil), fingerprint: "files")
            for source in [image, files] {
                try db.save(source, maxItems: 10)
                #expect(try db.setNote("Local only", forID: source.id))
                let loaded = try #require(try db.loadItem(id: source.id))
                #expect(loaded.content == source.content)
                let preview = ClipboardImageOptimizer.memoryOptimizedItem(loaded)
                #expect(preview.note == "Local only")
                #expect(preview.withSource(.desktopDevice).note == preview.note)
            }
        }
    }
}
