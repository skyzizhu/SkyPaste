import CryptoKit
import Foundation
import Network

struct DesktopFileEntry: Codable, Equatable {
    let path: String
    let directory: Bool
    let size: Int64
}

struct DesktopFileOffer: Codable, Equatable {
    let peerKey: String
    let entries: [DesktopFileEntry]
}

struct DesktopFileMessage: Codable {
    let kind: String
    var offer: UUID? = nil
    var sequence: Int? = nil
    var entries: [DesktopFileEntry]? = nil
    var data: Data? = nil
    var error: String? = nil
    var paged: Bool? = nil
    var revision: String? = nil
    var offset: Int64? = nil
    var digest: Data? = nil
}

enum DesktopFileError: String, Error {
    case offline, disabled, missing, name, limit, invalid, changed, noSpace, busy
}

struct DesktopFileProgress: Sendable {
    let received: Int64
    let total: Int64

    var index = 0
    var count = 0
    var path = ""
    var fraction: Double { total > 0 ? Double(received) / Double(total) : 0 }
}

// Owned by one queued job. Only its active worker accesses the checkpoint.
final class DesktopFileCheckpoint: @unchecked Sendable {
    var staging: URL?
    var revision: String?
    var received: Int64 = 0
    var total: Int64 = 0

    func reset() {
        if let staging { try? FileManager.default.removeItem(at: staging) }
        staging = nil
        revision = nil
        received = 0
        total = 0
    }
}

enum DesktopFileTransfer {
    static let chunkSize = 128 * 1024
    static let maxEntries = 32_768
    static let manifestPageSize = 256
    static let transferLifetime: TimeInterval = 24 * 3600
    private static let maxRoots = 64
    private static let maxBytes: Int64 = 1024 * 1024 * 1024 * 1024
    private static let legacyMaxBytes: Int64 = 2 * 1024 * 1024 * 1024
    private static let keys: Set<URLResourceKey> = [.isDirectoryKey, .isRegularFileKey, .isSymbolicLinkKey,
                                                    .fileSizeKey, .contentModificationDateKey]

    struct Source: Equatable, Codable {
        let url: URL
        let entry: DesktopFileEntry
        let modified: Date?
    }

    static func roots(_ urls: [URL]) throws -> [Source] {
        guard (1...maxRoots).contains(urls.count) else { throw DesktopFileError.limit }
        let roots = try urls.map { try source($0, relative: $0.lastPathComponent) }
        try validate(roots.map(\.entry), roots: nil)
        return roots
    }

    static func enumerate(_ roots: [Source]) throws -> [Source] {
        var items: [Source] = []
        var size: Int64 = 0
        for root in roots { try add(root) }
        try validate(items.map(\.entry), roots: roots.map(\.entry))
        return items

        func add(_ item: Source) throws {
            try Task.checkCancellation()
            try checkUnchanged(item)
            guard items.count < maxEntries, item.entry.size <= maxBytes - size else { throw DesktopFileError.limit }
            size += item.entry.size
            items.append(item)
            if item.entry.directory {
                for child in try FileManager.default.contentsOfDirectory(at: item.url, includingPropertiesForKeys: Array(keys)).sorted(by: { $0.path < $1.path }) {
                    try add(source(child, relative: item.entry.path + "/" + child.lastPathComponent))
                }
            }
        }
    }

    private static func source(_ url: URL, relative: String) throws -> Source {
        guard safePath(relative), url.isFileURL else { throw DesktopFileError.name }
        // Clear URL resource caching so change checks observe the current file.
        var url = url
        url.removeAllCachedResourceValues()
        let info = try url.resourceValues(forKeys: keys)
        guard info.isSymbolicLink != true,
              info.isDirectory == true || info.isRegularFile == true else { throw DesktopFileError.name }
        let directory = info.isDirectory == true
        return Source(url: url, entry: DesktopFileEntry(path: relative, directory: directory,
                                                       size: directory ? 0 : Int64(info.fileSize ?? -1)),
                      modified: info.contentModificationDate)
    }

    static func checkUnchanged(_ item: Source) throws {
        guard try source(item.url, relative: item.entry.path) == item else { throw DesktopFileError.missing }
    }

    static func serve(_ channel: DesktopFileChannel, request: UUID, roots: [Source]?, paged: Bool,
                      resume: DesktopFileMessage? = nil, allowed: @Sendable () async -> Bool) async {
        var sequence = 0
        func reply(_ message: DesktopFileMessage) async throws {
            guard await allowed() else { throw CancellationError() }
            var message = message
            message.sequence = sequence
            try await channel.send(request, message)
            sequence += 1
        }
        do {
            guard let roots else { throw DesktopFileError.missing }
            let access = roots.map(\.url).filter { $0.startAccessingSecurityScopedResource() }
            defer { access.forEach { $0.stopAccessingSecurityScopedResource() } }
            let sources = try enumerate(roots)
            let entries = sources.map(\.entry)
            var offset = resume?.offset ?? 0
            let encoder = JSONEncoder()
            encoder.outputFormatting = .sortedKeys
            var snapshot = SHA256()
            snapshot.update(data: try encoder.encode(entries))
            snapshot.update(data: try encoder.encode(sources.map(\.modified)))
            let revision = Data(snapshot.finalize()).base64EncodedString()
            guard offset >= 0, offset <= entries.reduce(Int64(0), { $0 + $1.size }),
                  offset == 0 || resume?.revision == revision else { throw DesktopFileError.changed }
            var digest = SHA256()
            if paged {
                for start in stride(from: 0, to: entries.count, by: manifestPageSize) {
                    let end = min(start + manifestPageSize, entries.count)
                    try await reply(.init(kind: end == entries.count ? "manifest" : "manifest_page",
                                          entries: Array(entries[start..<end]), revision: revision, offset: offset))
                }
            } else {
                guard entries.count <= 1024, entries.reduce(0, { $0 + $1.size }) <= legacyMaxBytes else {
                    throw DesktopFileError.limit
                }
                try await reply(.init(kind: "manifest", entries: entries))
            }
            for source in sources where !source.entry.directory {
                try checkUnchanged(source)
                let skip = min(offset, source.entry.size)
                offset -= skip
                if skip == source.entry.size { continue }
                let file = try FileHandle(forReadingFrom: source.url)
                if skip > 0 { try file.seek(toOffset: UInt64(skip)) }
                defer { try? file.close() }
                var remaining = source.entry.size - skip
                while remaining > 0 {
                    let count = Int(min(remaining, Int64(chunkSize)))
                    guard let bytes = try file.read(upToCount: count), !bytes.isEmpty else { throw DesktopFileError.missing }
                    digest.update(data: bytes)
                    try await reply(.init(kind: "chunk", data: bytes))
                    remaining -= Int64(bytes.count)
                }
                try checkUnchanged(source)
            }
            for directory in sources where directory.entry.directory { try checkUnchanged(directory) }
            try await reply(.init(kind: "done", digest: Data(digest.finalize())))
        } catch {
            let code = error as? DesktopFileError
            try? await reply(.init(kind: "error", error: code?.rawValue ?? "missing"))
        }
    }

    static func download(_ channel: DesktopFileChannel, offerID: UUID, offer: DesktopFileOffer,
                         progress: @MainActor (DesktopFileProgress) -> Void, allowed: @Sendable () async -> Bool,
                         destinationRoot: URL? = nil, checkpoint: DesktopFileCheckpoint? = nil) async throws -> [URL] {
        let request = UUID()
        var sequence = 0
        func next(timeout: TimeInterval = 45) async throws -> DesktopFileMessage {
            try Task.checkCancellation()
            guard await allowed() else { throw DesktopFileError.offline }
            let copy = try await channel.receive(timeout: timeout)
            guard copy.id == request, let message = copy.file, message.sequence == sequence else { throw DesktopFileError.invalid }
            sequence += 1
            if message.kind == "error" { throw DesktopFileError(rawValue: message.error ?? "") ?? .missing }
            return message
        }

        let state = checkpoint ?? DesktopFileCheckpoint()
        defer { if checkpoint == nil { state.reset() } }
        try await channel.send(request, .init(kind: "request", offer: offerID, paged: true,
                                               revision: state.revision, offset: state.received))
        var entries: [DesktopFileEntry] = []
        var manifest = try await next(timeout: 180)
        while true {
            guard manifest.kind == "manifest" || manifest.kind == "manifest_page",
                  let page = manifest.entries, !page.isEmpty,
                  page.count <= maxEntries - entries.count else { throw DesktopFileError.invalid }
            entries.append(contentsOf: page)
            if manifest.kind == "manifest" { break }
            manifest = try await next()
        }
        try validate(entries, roots: offer.entries)
        let manager = FileManager.default
        let root = try destinationRoot ?? storageRoot()
        let destination = root.appendingPathComponent(offerID.uuidString + "-" + UUID().uuidString, isDirectory: true)
        let total = entries.reduce(Int64(0)) { $0 + $1.size }
        if manifest.revision == nil || manifest.offset == 0 { state.reset() }
        guard (manifest.offset ?? 0) == state.received, state.received <= total,
              state.received == 0 || manifest.revision == state.revision else { throw DesktopFileError.invalid }
        let staging = state.staging ?? root.appendingPathComponent(".partial-" + UUID().uuidString, isDirectory: true)
        try manager.createDirectory(at: staging, withIntermediateDirectories: true)
        guard try staging.resourceValues(forKeys: [.isSymbolicLinkKey]).isSymbolicLink != true
        else { throw DesktopFileError.changed }
        state.staging = staging
        state.revision = manifest.revision
        state.total = total
        if let free = try? staging.resourceValues(forKeys: [.volumeAvailableCapacityKey]).volumeAvailableCapacity,
           total - state.received > Int64(free) { throw DesktopFileError.noSpace }
        var skip = state.received
        var digest = SHA256()
        var last = Date.distantPast
        for (index, entry) in entries.enumerated() {
            try Task.checkCancellation()
            let url = staging.appendingPathComponent(entry.path, isDirectory: entry.directory)
            let prefix = min(skip, entry.size)
            skip -= prefix
            if manager.fileExists(atPath: url.path) {
                let saved = try source(url, relative: entry.path).entry
                guard saved.directory == entry.directory, saved.size == prefix else { throw DesktopFileError.changed }
            } else if entry.directory {
                try manager.createDirectory(at: url, withIntermediateDirectories: false)
            } else {
                guard prefix == 0 else { throw DesktopFileError.changed }
                try Data().write(to: url, options: .withoutOverwriting)
            }
            func report() async {
                let update = DesktopFileProgress(received: state.received, total: total,
                    index: index + 1, count: entries.count, path: entry.path)
                await progress(update)
            }
            if Date().timeIntervalSince(last) >= 0.2 { last = Date(); await report() }
            if entry.directory || prefix == entry.size { continue }
            let file = try FileHandle(forWritingTo: url)
            defer { try? file.close() }
            if prefix > 0 { try file.seek(toOffset: UInt64(prefix)) }
            var remaining = entry.size - prefix
            while remaining > 0 {
                let chunk = try await next()
                guard chunk.kind == "chunk", let data = chunk.data, (1...chunkSize).contains(data.count),
                      Int64(data.count) <= remaining else { throw DesktopFileError.invalid }
                try file.write(contentsOf: data)
                remaining -= Int64(data.count)
                digest.update(data: data)
                state.received += Int64(data.count)
                if state.received == Int64(data.count) || Date().timeIntervalSince(last) >= 0.2 {
                    last = Date()
                    await report()
                }
            }
            try file.close()
        }
        let done = try await next()
        guard done.kind == "done", state.received == total, await allowed(),
              manifest.revision == nil || done.digest == Data(digest.finalize()) else {
            state.reset()
            throw DesktopFileError.invalid
        }
        try Task.checkCancellation()
        try manager.moveItem(at: staging, to: destination)
        state.staging = nil
        state.reset()
        await progress(DesktopFileProgress(received: total, total: total, index: entries.count, count: entries.count))
        return offer.entries.map { destination.appendingPathComponent($0.path, isDirectory: $0.directory) }
    }

    static func discard(_ urls: [URL]) {
        guard let folder = urls.first?.deletingLastPathComponent(), let root = try? storageRoot(),
              folder.deletingLastPathComponent().standardizedFileURL.path == root.standardizedFileURL.path else { return }
        try? FileManager.default.removeItem(at: folder)
    }

    static func cleanReceivedFiles(retaining urls: [URL]) {
        guard let root = try? storageRoot() else { return }
        let manager = FileManager.default
        let keys: Set<URLResourceKey> = [.isDirectoryKey, .isSymbolicLinkKey, .contentModificationDateKey]
        let retained = Set(urls.map { $0.deletingLastPathComponent().standardizedFileURL.path })
        let cutoff = Date().addingTimeInterval(-24 * 3600)
        let folders = (try? manager.contentsOfDirectory(at: root, includingPropertiesForKeys: Array(keys))) ?? []
        for folder in folders {
            let name = folder.lastPathComponent
            let managed = (name.count == 73 && UUID(uuidString: String(name.prefix(36))) != nil
                && UUID(uuidString: String(name.suffix(36))) != nil)
                || (name.hasPrefix(".partial-") && UUID(uuidString: String(name.dropFirst(9))) != nil)
            guard managed, !retained.contains(folder.standardizedFileURL.path),
                  let values = try? folder.resourceValues(forKeys: keys), values.isDirectory == true,
                  values.isSymbolicLink != true, let modified = values.contentModificationDate, modified < cutoff else { continue }
            try? manager.removeItem(at: folder)
        }
    }

    static func storageRoot() throws -> URL {
        try FileManager.default.url(for: .applicationSupportDirectory, in: .userDomainMask,
                                    appropriateFor: nil, create: true)
            .appendingPathComponent("SkyPaste", isDirectory: true)
            .appendingPathComponent("received-files", isDirectory: true)
    }

    static func validate(_ entries: [DesktopFileEntry], roots: [DesktopFileEntry]?) throws {
        guard (1...maxEntries).contains(entries.count) else { throw DesktopFileError.limit }
        var names: [String: DesktopFileEntry] = [:]
        var top: [DesktopFileEntry] = []
        var size: Int64 = 0
        for entry in entries {
            let key = entry.path.precomposedStringWithCanonicalMapping.uppercased()
            guard safePath(entry.path), entry.size >= 0,
                  !entry.directory || entry.size == 0,
                  names[key] == nil else { throw DesktopFileError.name }
            guard entry.size <= maxBytes - size else { throw DesktopFileError.limit }
            if let slash = entry.path.lastIndex(of: "/") {
                let parent = String(entry.path[..<slash])
                guard roots != nil, let folder = names[parent.precomposedStringWithCanonicalMapping.uppercased()],
                      folder.directory, folder.path == parent else { throw DesktopFileError.name }
            } else {
                top.append(entry)
            }
            names[key] = entry
            size += entry.size
        }
        guard (1...maxRoots).contains(top.count), roots == nil || top == roots else { throw DesktopFileError.name }
    }

    private static func safePath(_ path: String) -> Bool {
        guard (1...512).contains(path.utf16.count) else { return false }
        let forbidden = CharacterSet(charactersIn: "<>:\"\\|?*")
        return path.split(separator: "/", omittingEmptySubsequences: false).allSatisfy { name in
            guard (1...160).contains(name.utf16.count), name != ".", name != "..", name.last != ".", name.last != " ",
                  name.rangeOfCharacter(from: forbidden) == nil,
                  !name.unicodeScalars.contains(where: { $0.properties.generalCategory == .control }) else { return false }
            let stem = (name.split(separator: ".", omittingEmptySubsequences: false).first ?? "")
                .trimmingCharacters(in: .whitespaces).uppercased()
            if ["CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$"].contains(stem) { return false }
            return !(stem.count == 4 && (stem.hasPrefix("COM") || stem.hasPrefix("LPT"))
                     && stem.last.map { "123456789¹²³".contains($0) } == true)
        }
    }
}

final class DesktopFileChannel: @unchecked Sendable {
    private let connection: NWConnection
    private let identity: P256.KeyAgreement.PrivateKey
    private let remote: Data

    init(_ connection: NWConnection, identity: P256.KeyAgreement.PrivateKey, remote: Data) {
        self.connection = connection
        self.identity = identity
        self.remote = remote
    }

    func cancel() { connection.cancel() }

    func send(_ id: UUID, _ message: DesktopFileMessage) async throws {
        let copy = DesktopClipboardProtocol.Copy(id: id, sentAt: Int64(Date().timeIntervalSince1970),
                                                 text: nil, platform: "mac", file: message)
        guard let frame = try DesktopClipboardProtocol.encrypt(copy, identity: identity, recipient: remote),
              frame.count <= DesktopClipboardProtocol.maxTextFrameBytes else { throw DesktopFileError.limit }
        var length = UInt32(frame.count).bigEndian
        let packet = withUnsafeBytes(of: &length) { Data($0) } + frame
        let timeout = expireIfIdle()
        defer { timeout.cancel() }
        try await withTaskCancellationHandler {
            try await withCheckedThrowingContinuation { (reply: CheckedContinuation<Void, Error>) in
                connection.send(content: packet, completion: .contentProcessed { error in
                    if let error { reply.resume(throwing: error) } else { reply.resume() }
                })
            }
        } onCancel: { cancel() }
    }

    func receive(timeout: TimeInterval = 45) async throws -> DesktopClipboardProtocol.Copy {
        let count = try await read(4, timeout: timeout).reduce(0) { ($0 << 8) | Int($1) }
        guard count > remote.count, count <= DesktopClipboardProtocol.maxTextFrameBytes else { throw DesktopFileError.invalid }
        let frame = try await read(count)
        guard frame.starts(with: remote),
              let copy = try DesktopClipboardProtocol.decrypt(frame, identity: identity) else { throw DesktopFileError.invalid }
        return copy
    }

    private func read(_ count: Int, timeout: TimeInterval = 45) async throws -> Data {
        let deadline = expireIfIdle(after: timeout)
        defer { deadline.cancel() }
        return try await withTaskCancellationHandler {
            try await withCheckedThrowingContinuation { reply in
                connection.receive(minimumIncompleteLength: count, maximumLength: count) { data, _, _, error in
                    if let error { reply.resume(throwing: error) }
                    else if let data, data.count == count { reply.resume(returning: data) }
                    else { reply.resume(throwing: DesktopFileError.offline) }
                }
            }
        } onCancel: { cancel() }
    }

    private func expireIfIdle(after timeout: TimeInterval = 45) -> DispatchWorkItem {
        let timer = DispatchWorkItem { [weak self] in self?.cancel() }
        DispatchQueue.global().asyncAfter(deadline: .now() + timeout, execute: timer)
        return timer
    }
}
