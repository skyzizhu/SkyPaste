import CryptoKit
import Foundation
import AppKit
import Network
import Testing
@testable import SkyPaste

@Suite("Desktop clipboard protocol")
struct SkyDesktopClipboardProtocolTests {
    @MainActor @Test func pasteRequiresTheOriginalTargetAndClipboard() {
        #expect(AppCoordinator.canPaste(target: 12, frontmost: 12, expected: 3, current: 3))
        #expect(!AppCoordinator.canPaste(target: 12, frontmost: 13, expected: 3, current: 3))
        #expect(!AppCoordinator.canPaste(target: 12, frontmost: nil, expected: 3, current: 3))
        #expect(!AppCoordinator.canPaste(target: 12, frontmost: 12, expected: 3, current: 4))
    }

    @MainActor @Test func dayDeletionFreezesVisibleSelection() {
        var favorite = ClipboardItem(content: .text("visible"), fingerprint: "visible")
        favorite.isFavorite = true
        var visible = [favorite]
        let pending = DayDeletion(visible)
        visible.append(ClipboardItem(content: .text("later"), fingerprint: "later"))
        #expect(pending.ids == Set([favorite.id]))
        #expect(pending.favoriteCount == 1)
        #expect(!pending.ids.contains(visible[1].id))
    }

    @MainActor @Test func pausedTransferSurvivesRelaunch() throws {
        let offer = DesktopFileOffer(peerKey: "peer", entries: [.init(path: "a.txt", directory: false, size: 30)])
        let job = TransferJob(TransferRecord(id: UUID(), date: Date(), source: "desktop", device: "PC", offer: offer))
        job.phase = .paused
        job.location = Data([1, 2])
        job.saveResume()
        let archived = try JSONEncoder().encode(job.record)
        let restored = TransferJob(try JSONDecoder().decode(TransferRecord.self, from: archived))
        #expect(restored.phase == .paused)
        #expect(restored.location == job.location)
    }

    @Test func validatesLargeFilesAndRejectsOverflowingSizes() throws {
        let entry = DesktopFileEntry(path: "large.bin", directory: false, size: 3 * 1024 * 1024 * 1024)
        try DesktopFileTransfer.validate([entry], roots: nil)
        #expect(throws: DesktopFileError.limit) {
            try DesktopFileTransfer.validate([entry, .init(path: "overflow.bin", directory: false, size: .max)], roots: nil)
        }
    }

    @Test func filenameValidationAllowsEmojiJoinersButRejectsControlCharacters() throws {
        try DesktopFileTransfer.validate([.init(path: "team-\u{1f469}\u{200d}\u{1f4bb}.png", directory: false, size: 1)], roots: nil)
        #expect(throws: DesktopFileError.name) {
            try DesktopFileTransfer.validate([.init(path: "bad\u{0001}.png", directory: false, size: 1)], roots: nil)
        }
    }

    @Test(.timeLimit(.minutes(1)), arguments: [true, false])
    func downloadsPagedDirectoryBetweenMacPeers(resumable: Bool) async throws {
        let workspace = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        let source = workspace.appendingPathComponent("folder", isDirectory: true)
        try FileManager.default.createDirectory(at: source, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: workspace) }
        for index in 0..<1_050 {
            try Data().write(to: source.appendingPathComponent("empty-\(index)"))
        }
        let payload = Data(repeating: 42, count: DesktopFileTransfer.chunkSize * 2 + 1)
        try payload.write(to: source.appendingPathComponent("data.bin"))
        let roots = try DesktopFileTransfer.roots([source])
        let sender = P256.KeyAgreement.PrivateKey()
        let receiver = P256.KeyAgreement.PrivateKey()
        let listener = try NWListener(using: .tcp, on: .any)
        defer { listener.cancel() }
        let (ports, portEvents) = AsyncStream<NWEndpoint.Port>.makeStream()
        listener.stateUpdateHandler = { [weak listener] state in
            if case .ready = state, let port = listener?.port { portEvents.yield(port) }
            if case .failed = state { portEvents.finish() }
        }
        let (connections, arrivals) = AsyncStream<NWConnection>.makeStream()
        listener.newConnectionHandler = { arrivals.yield($0) }
        listener.start(queue: .global())
        var portIterator = ports.makeAsyncIterator()
        let port = try #require(await portIterator.next())
        func open() -> NWConnection {
            let connection = NWConnection(host: "127.0.0.1", port: port, using: .tcp)
            connection.start(queue: .global())
            return connection
        }
        let offerID = UUID()

        async let serve: Void = {
            var iterator = connections.makeAsyncIterator()
            for attempt in 0..<(resumable ? 2 : 1) {
                let inbound = try #require(await iterator.next())
                inbound.start(queue: .global())
                defer { inbound.cancel() }
                let channel = DesktopFileChannel(inbound, identity: sender, remote: receiver.publicKey.x963Representation)
                let request = try await channel.receive()
                #expect(request.file?.paged == true)
                #expect(request.file?.offer == offerID)
                #expect(request.file?.offset == (attempt == 0 ? 0 : Int64(DesktopFileTransfer.chunkSize)))
                if !resumable {
                    // Original peers ignore resume fields and do not include a final checksum.
                    let entries = try DesktopFileTransfer.enumerate(roots).map(\.entry)
                    try await channel.send(request.id, .init(kind: "manifest", sequence: 0, entries: entries))
                    let size = DesktopFileTransfer.chunkSize
                    for i in 0..<3 {
                        try await channel.send(request.id, .init(kind: "chunk", sequence: i + 1,
                            data: Data(payload.dropFirst(i * size).prefix(size))))
                    }
                    try await channel.send(request.id, .init(kind: "done", sequence: 4))
                    continue
                }
                await DesktopFileTransfer.serve(channel, request: request.id, roots: roots,
                    paged: true, resume: request.file) { true }
            }
        }()
        let offer = DesktopFileOffer(peerKey: "", entries: roots.map(\.entry))
        let checkpoint = DesktopFileCheckpoint()
        let destination = workspace.appendingPathComponent("received")
        if resumable {
            let first = open()
            let partial = Task {
                try await DesktopFileTransfer.download(
                    DesktopFileChannel(first, identity: receiver, remote: sender.publicKey.x963Representation),
                    offerID: offerID, offer: offer, progress: { update in
                        if update.received > 0 { withUnsafeCurrentTask { $0?.cancel() } }
                    }, allowed: { true }, destinationRoot: destination, checkpoint: checkpoint)
            }
            _ = try? await partial.value
            first.cancel()
            #expect(checkpoint.received == Int64(DesktopFileTransfer.chunkSize))
            #expect(checkpoint.revision != nil)
        }
        let connection = open()
        defer { connection.cancel() }
        let channel = DesktopFileChannel(connection, identity: receiver, remote: sender.publicKey.x963Representation)
        let urls = try await DesktopFileTransfer.download(channel, offerID: offerID, offer: offer,
            progress: { _ in }, allowed: { true }, destinationRoot: destination, checkpoint: checkpoint)
        try await serve
        #expect(checkpoint.staging == nil)
        let folder = try #require(urls.first)
        #expect(try FileManager.default.contentsOfDirectory(atPath: folder.path).count == 1_051)
        #expect(try Data(contentsOf: folder.appendingPathComponent("data.bin")) == payload)
    }

    @Test func fileControlFramesAndManifestUseRelativePaths() throws {
        let sender = P256.KeyAgreement.PrivateKey()
        let receiver = P256.KeyAgreement.PrivateKey()
        let roots = [DesktopFileEntry(path: "Photos", directory: true, size: 0)]
        let entries = roots + [DesktopFileEntry(path: "Photos/空", directory: true, size: 0)]
        try DesktopFileTransfer.validate(entries, roots: roots)
        #expect(throws: DesktopFileError.self) {
            try DesktopFileTransfer.validate(roots + [.init(path: "Photos/../escape", directory: false, size: 1)],
                                             roots: roots)
        }
        let copy = DesktopClipboardProtocol.Copy(id: UUID(), sentAt: 100, text: nil, platform: "mac",
                                                 file: .init(kind: "manifest", sequence: 0, entries: entries))
        let encrypted = try DesktopClipboardProtocol.encrypt(copy, identity: sender, recipient: receiver.publicKey.x963Representation)
        let decoded = try DesktopClipboardProtocol.decrypt(try #require(encrypted), identity: receiver)
        #expect(decoded?.file?.entries == entries)
        #expect(decoded?.file?.sequence == 0)
    }

    @MainActor @Test func decodesSharedImageFrameAndNormalizesTIFFWithoutResizing() throws {
        let rawKey = try #require(Data(base64Encoded: "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAI="))
        let identity = try P256.KeyAgreement.PrivateKey(rawRepresentation: rawKey)
        let png = try #require(Data(base64Encoded: "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAFElEQVR4nGP4z8DwHwhB4D8INAAAP1MIeVB6J+0AAAAASUVORK5CYII="))
        let frame = try #require(Data(base64Encoded: "BGsX0fLhLEJH+Lzm5WOkQPJ3A32BLeszoPShOUXYmMKWT+NC4v4af5uO5+tKfA+eFivOM1drMV7Oy7ZAaDe/UfUAAQIDBAUGBwgJCgs6KeUX5ftX7QafW64q5a340GxH6po/PjkOFx1S112RenI2012NB93iTRMsSz5dehysy3rv9/6VrrGKjjvUyJNGpeOAQfs0TLb8LLRn5bfkP8MdthH6Wgaf6Y4ooHRbHaKDwyxwM0SAfNZUzY0LvESe/bYG3+VtlkfsfrnZMrLC9znDxMJN+TE+j18ZCVGY+3atL98fghNmWj35x+q5Eb5oHmBM9Gu97OuywucYKVB09g7MuWuP"))
        let decoded = try DesktopClipboardProtocol.decrypt(frame, identity: identity)
        let copy = try #require(decoded)
        #expect(copy.text == nil)
        #expect(copy.platform == "windows")
        #expect(copy.image == png)
        #expect(DesktopClipboardProtocol.canDecodePNG(png))

        let bitmap = try #require(NSBitmapImageRep(data: png))
        let tiff = try #require(bitmap.representation(using: .tiff, properties: [:]))
        let normalized = try #require(DesktopClipboardProtocol.pngForTransfer(tiff))
        let result = try #require(NSBitmapImageRep(data: normalized))
        #expect(result.pixelsWide == bitmap.pixelsWide)
        #expect(result.pixelsHigh == bitmap.pixelsHigh)
        #expect(result.colorAt(x: 1, y: 0)?.alphaComponent == bitmap.colorAt(x: 1, y: 0)?.alphaComponent)
    }

    @Test func opensSharedFixtureAndRejectsTampering() throws {
        let rawKey = try #require(Data(base64Encoded: "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAI="))
        let identity = try P256.KeyAgreement.PrivateKey(rawRepresentation: rawKey)
        let fixture = "BGsX0fLhLEJH+Lzm5WOkQPJ3A32BLeszoPShOUXYmMKWT+NC4v4af5uO5+tKfA+eFivOM1drMV7Oy7ZAaDe/UfUAAQIDBAUGBwgJCgtBcK4ao+NPrlyYC6x95/3jzD5Lt9MmbD4FDgkA0w3ZZSUw316JUty5GhF5UDBTKwqn0U/aoeaeqL+HgjnRzZNGue3WVO8hGuqxu1bJOgUCsBjyMckcWIsA7Ho6iTQwZIhhRbhdLWWqSrkjvq12c/FfztjAu8DLw0US7RTJtw=="
        var frame = try #require(Data(base64Encoded: fixture))
        let decoded = try DesktopClipboardProtocol.decrypt(frame, identity: identity)
        let copy = try #require(decoded)
        #expect(copy.text == "双向测试 🌤\nMac ↔ Windows")
        #expect(copy.platform == nil)
        #expect(DesktopClipboardProtocol.identifier(identity.publicKey.x963Representation.base64EncodedString()) == "A9F300EB5960")
        frame[frame.index(before: frame.endIndex)] ^= 1
        #expect(throws: CryptoKitError.self) {
            _ = try DesktopClipboardProtocol.decrypt(frame, identity: identity)
        }
    }

    @Test func carriesPlatformAndKeepsHistoricalSourcesUnlabeled() throws {
        let sender = P256.KeyAgreement.PrivateKey()
        let recipient = P256.KeyAgreement.PrivateKey()
        let copy = DesktopClipboardProtocol.Copy(id: UUID(), sentAt: 100, text: "Test", platform: "windows")
        let encrypted = try DesktopClipboardProtocol.encrypt(copy, identity: sender, recipient: recipient.publicKey.x963Representation)
        let frame = try #require(encrypted)
        let decoded = try DesktopClipboardProtocol.decrypt(frame, identity: recipient)
        #expect(decoded?.platform == "windows")

        let oldItem = ClipboardItem(content: .text("Test"), fingerprint: "test", source: .desktopDevice)
            .withSourceApp(ClipboardSourceApp(bundleID: "desktop:Windows", name: "Windows"))
        let newItem = oldItem.withSourceApp(ClipboardSourceApp(bundleID: "desktop-platform:windows:Test", name: "Test"))
        #expect(oldItem.desktopPlatformLabel == nil)
        #expect(newItem.desktopPlatformLabel == "Windows")
        #expect(oldItem.desktopSourceDisplayName == "Windows")
        #expect(newItem.desktopSourceDisplayName == "Windows · Test")
        #expect(newItem.desktopPlatform?.iconSystemName == "pc")

        let macItem = oldItem.withSourceApp(ClipboardSourceApp(bundleID: "desktop-platform:mac:Test", name: "Test"))
        #expect(macItem.desktopSourceDisplayName == "Mac · Test")
        #expect(macItem.desktopPlatform?.iconSystemName == "macbook")
    }
}
