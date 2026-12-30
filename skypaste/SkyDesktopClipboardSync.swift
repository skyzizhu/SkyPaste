import Combine
import CryptoKit
import Foundation
import Network

@MainActor
final class DesktopClipboardSync: ObservableObject {
    static let shared = DesktopClipboardSync()
    private static let maxNearby = 128
    private static let timeout: TimeInterval = 18

    struct Device: Identifiable {
        let id: String
        let name: String
        let isTrusted: Bool
        let isOnline: Bool

        var identifier: String { DesktopClipboardProtocol.identifier(id) }
    }

    private struct Peer {
        let name: String
        let address: String
        let port: UInt16
        let lastSeen: Date
        let supportsImages: Bool
        let supportsFiles: Bool
    }

    @Published private(set) var enabled: Bool
    @Published private(set) var running = false
    @Published private(set) var devices: [Device] = []
    @Published private(set) var filesEnabled: Bool
    var enablesFilesOnTrust: Bool { defaults.object(forKey: "desktopSync.files") == nil }
    var onText: ((UUID, String, String, String?) -> Void)?
    var onImage: ((UUID, Data, String, String?) -> Void)?
    var onFileOffer: ((UUID, DesktopFileOffer, String, String?) -> Void)?
    var localIdentifier: String? {
        identity.map { DesktopClipboardProtocol.identifier($0.publicKey.x963Representation.base64EncodedString()) }
    }

    private let defaults: UserDefaults
    private var trusted: [String: String]
    private var identity: P256.KeyAgreement.PrivateKey?
    private var listener: NWListener?
    private var discovery: DesktopClipboardDiscovery?
    private var timer: DispatchSourceTimer?
    private var nearby: [String: Peer] = [:]
    private var connections: [ObjectIdentifier: NWConnection] = [:]
    private var deadlines: [ObjectIdentifier: DispatchTime] = [:]
    private var sendCompletions: [ObjectIdentifier: () -> Void] = [:]
    private var largeFrames: Set<ObjectIdentifier> = []
    var onImageSkipped: ((String) -> Void)?
    private var images: [(data: Data, recipients: [String])] = []
    private let imageQueue = DispatchQueue(label: "com.huaibor.skypaste.desktop-image", qos: .userInitiated)
    private var received: [UUID: Int64] = [:]
    private struct OfferedFiles: Codable {
        let roots: [DesktopFileTransfer.Source]
        let bookmarks: [Data]?
        let recipients: Set<String>
        let expires: Date

        func resolved() -> [DesktopFileTransfer.Source]? {
            guard let bookmarks else { return roots }
            guard bookmarks.count == roots.count else { return nil }
            var result: [DesktopFileTransfer.Source] = []
            for (bookmark, source) in zip(bookmarks, roots) {
                var stale = false
                guard let url = try? URL(resolvingBookmarkData: bookmark, options: [.withSecurityScope, .withoutUI, .withoutMounting],
                                         bookmarkDataIsStale: &stale), !stale, url.path == source.url.path else { return nil }
                result.append(.init(url: url, entry: source.entry, modified: source.modified))
            }
            return result
        }
    }

    private var offeredFiles: [UUID: OfferedFiles] = [:]
    private var fileRequests: [UUID: Int64] = [:]
    private var servingFiles = 0
    private var preparingOffers = 0
    private lazy var announcementName: String = {
        let host = Host.current().localizedName ?? ProcessInfo.processInfo.hostName
        let name = String(host.prefix(40))
        return name.isEmpty ? "Mac" : name
    }()

    private init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
        enabled = defaults.bool(forKey: "desktopSync.enabled")
        filesEnabled = defaults.bool(forKey: "desktopSync.files")
        trusted = (defaults.dictionary(forKey: "desktopSync.trusted") as? [String: String] ?? [:])
            .filter { DesktopClipboardProtocol.readPublicKey($0.key) != nil }
        if !trusted.isEmpty, enablesFilesOnTrust {
            defaults.set(filesEnabled, forKey: "desktopSync.files")
        }
        if enabled, filesEnabled, let data = defaults.data(forKey: "desktopSync.offers"),
           let saved = try? PropertyListDecoder().decode([UUID: OfferedFiles].self, from: data) {
            offeredFiles = saved.filter { $0.value.expires > Date() && $0.value.bookmarks != nil }
            persistOffers()
        }
        // Retire the previous web pairing preferences while keeping the clipboard database.
        for key in ["Id", "Token", "Port", "DeviceName", "Peers", "Enabled", "HintShown"] {
            defaults.removeObject(forKey: "settings.lanSync" + key)
        }
    }

    private func persistOffers() {
        let saved = offeredFiles.filter { $0.value.bookmarks != nil && $0.value.expires > Date() }
        if saved.isEmpty {
            defaults.removeObject(forKey: "desktopSync.offers")
        } else {
            defaults.set(try? PropertyListEncoder().encode(saved), forKey: "desktopSync.offers")
        }
    }

    func setEnabled(_ enabled: Bool) {
        self.enabled = enabled
        defaults.set(enabled, forKey: "desktopSync.enabled")
        applySetting()
    }

    func setFilesEnabled(_ enabled: Bool) {
        let changed = filesEnabled != enabled
        defaults.set(enabled, forKey: "desktopSync.files")
        if !enabled { offeredFiles.removeAll(); persistOffers() }
        filesEnabled = enabled
        if changed { broadcastAnnouncement() }
    }

    func applySetting() {
        if enabled {
            if listener == nil { start() }
        } else {
            stop()
        }
        refreshDevices()
    }

    func setTrusted(_ key: String, _ allowed: Bool) {
        var enableFiles = false
        if allowed, let peer = nearby[key] {
            enableFiles = enablesFilesOnTrust && trusted[key] == nil
            trusted[key] = peer.name
        } else if !allowed {
            trusted.removeValue(forKey: key)
            for (id, offer) in offeredFiles where offer.recipients.contains(key) {
                let others = offer.recipients.subtracting([key])
                offeredFiles[id] = others.isEmpty ? nil : OfferedFiles(roots: offer.roots, bookmarks: offer.bookmarks,
                    recipients: others, expires: offer.expires)
            }
            persistOffers()
        }
        defaults.set(trusted, forKey: "desktopSync.trusted")
        if enableFiles { setFilesEnabled(true) }
        refreshDevices()
    }

    private func start() {
        let key: P256.KeyAgreement.PrivateKey
        if let saved = defaults.data(forKey: "desktopSync.privateKey"),
           let storedKey = try? P256.KeyAgreement.PrivateKey(rawRepresentation: saved) {
            key = storedKey
        } else {
            key = P256.KeyAgreement.PrivateKey()
            defaults.set(key.rawRepresentation, forKey: "desktopSync.privateKey")
        }
        guard let listener = try? NWListener(using: .tcp),
              let discovery = DesktopClipboardDiscovery(onAnnouncement: { [weak self] data, host in
                  self?.readAnnouncement(data, from: host)
              }) else { return }
        self.listener = listener
        self.discovery = discovery
        identity = key
        listener.stateUpdateHandler = { [weak self, weak listener] state in
            MainActor.assumeIsolated {
                guard let self, let listener, self.listener === listener else { return }
                switch state {
                case .ready:
                    self.running = true
                    self.startAnnouncements()
                case .failed:
                    self.stop()
                default:
                    break
                }
            }
        }
        listener.newConnectionHandler = { [weak self, weak listener] connection in
            MainActor.assumeIsolated {
                guard let self, let listener, self.listener === listener else {
                    connection.cancel()
                    return
                }
                self.accept(connection)
            }
        }
        listener.start(queue: .main)
    }

    func stop() {
        timer?.cancel()
        timer = nil
        discovery?.stop()
        discovery = nil
        listener?.cancel()
        listener = nil
        images.removeAll()
        for connection in Array(connections.values) { finish(connection) }
        identity = nil
        nearby.removeAll()
        received.removeAll()
        if !enabled { offeredFiles.removeAll(); persistOffers() }
        fileRequests.removeAll()
        running = false
        refreshDevices()
    }

    private func startAnnouncements() {
        guard timer == nil else { return }
        let timer = DispatchSource.makeTimerSource(queue: .main)
        timer.schedule(deadline: .now(), repeating: .seconds(4))
        timer.setEventHandler { [weak self] in
            MainActor.assumeIsolated {
                guard let self else { return }
                let oldest = Date().addingTimeInterval(-Self.timeout)
                let online = self.nearby.filter { $0.value.lastSeen >= oldest }
                if online.count != self.nearby.count {
                    self.nearby = online
                    self.refreshDevices()
                }
                self.broadcastAnnouncement()
            }
        }
        self.timer = timer
        timer.resume()
    }

    private func broadcastAnnouncement() {
        guard let discovery, let port = listener?.port?.rawValue,
              let key = identity?.publicKey.x963Representation.base64EncodedString() else { return }
        let packet = DesktopClipboardProtocol.Announcement(version: 1, key: key, name: announcementName,
            port: port, supportsImages: true, supportsFiles: filesEnabled)
        if let data = try? JSONEncoder().encode(packet) { discovery.advertise(data) }
    }

    private func readAnnouncement(_ data: Data, from address: String) {
        guard let identity,
              let packet = try? JSONDecoder().decode(DesktopClipboardProtocol.Announcement.self, from: data),
              packet.version == 1, packet.port != 0, packet.name.utf16.count <= 80,
              !packet.name.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty,
              packet.name.rangeOfCharacter(from: .controlCharacters) == nil,
              DesktopClipboardProtocol.readPublicKey(packet.key) != nil,
              packet.key != identity.publicKey.x963Representation.base64EncodedString() else { return }
        let previous = nearby[packet.key]
        guard previous != nil || nearby.count < Self.maxNearby else { return }
        nearby[packet.key] = Peer(name: packet.name, address: address, port: packet.port, lastSeen: Date(),
                                  supportsImages: packet.supportsImages == true, supportsFiles: packet.supportsFiles == true)
        if previous?.name != packet.name || previous?.supportsFiles != (packet.supportsFiles == true) { refreshDevices() }
    }

    private func refreshDevices() {
        var list = nearby.map { key, peer in
            Device(id: key, name: trusted[key] ?? peer.name, isTrusted: trusted[key] != nil, isOnline: true)
        }
        list += trusted.compactMap { key, name in
            nearby[key] == nil ? Device(id: key, name: name, isTrusted: true, isOnline: false) : nil
        }
        devices = list.sorted {
            if $0.isTrusted != $1.isTrusted { return $0.isTrusted }
            return $0.name.localizedStandardCompare($1.name) == .orderedAscending
        }
    }

    func sendText(_ text: String) {
        guard let identity, running, DesktopClipboardProtocol.isSendableText(text) else { return }
        let copy = DesktopClipboardProtocol.Copy(id: UUID(), sentAt: Int64(Date().timeIntervalSince1970),
                                                 text: text, platform: "mac")
        for (key, peer) in eligiblePeers(imagesOnly: false) {
            guard let recipient = DesktopClipboardProtocol.readPublicKey(key),
                  let frame = try? DesktopClipboardProtocol.encrypt(copy, identity: identity, recipient: recipient) else { continue }
            send(frame, to: peer, timeout: 5)
        }
    }

    func sendImage(_ data: Data) {
        let peers = eligiblePeers(imagesOnly: true)
        guard running, listener != nil, identity != nil, !peers.isEmpty else { return }
        guard images.count < 8, images.reduce(data.count, { $0 + $1.data.count }) <= 160 * 1024 * 1024 else {
            onImageSkipped?("sync.imageQueue")
            return
        }
        images.append((data, peers.map(\.key)))
        if images.count == 1 { startNextImage() }
    }

    private func startNextImage() {
        guard let entry = images.first, let listener, let identity else { return }
        imageQueue.async { [weak self, weak listener] in
            let png = DesktopClipboardProtocol.pngForTransfer(entry.data)
            DispatchQueue.main.async { [weak self, weak listener] in
                guard let self, let listener, self.listener === listener else { return }
                guard let png else {
                    self.onImageSkipped?("sync.imageLimit")
                    self.finishImage()
                    return
                }
                let copy = DesktopClipboardProtocol.Copy(id: UUID(), sentAt: Int64(Date().timeIntervalSince1970),
                                                         text: nil, platform: "mac", image: png)
                self.sendImage(copy, to: entry.recipients, listener: listener, identity: identity)
            }
        }
    }

    private func finishImage() {
        images.removeFirst()
        startNextImage()
    }

    private func eligiblePeers(imagesOnly: Bool) -> [(key: String, value: Peer)] {
        nearby.filter { key, peer in
            trusted[key] != nil && Date().timeIntervalSince(peer.lastSeen) <= Self.timeout && (!imagesOnly || peer.supportsImages)
        }.map { $0 }
    }

    private func sendImage(_ copy: DesktopClipboardProtocol.Copy, to keys: [String], listener: NWListener,
                           identity: P256.KeyAgreement.PrivateKey) {
        guard self.listener === listener else { return }
        guard let key = keys.first else { finishImage(); return }
        let remaining = Array(keys.dropFirst())
        guard trusted[key] != nil, let peer = nearby[key], peer.supportsImages,
              Date().timeIntervalSince(peer.lastSeen) <= Self.timeout,
              let recipient = DesktopClipboardProtocol.readPublicKey(key) else {
            sendImage(copy, to: remaining, listener: listener, identity: identity)
            return
        }
        imageQueue.async { [weak self, weak listener] in
            let frame = try? DesktopClipboardProtocol.encrypt(copy, identity: identity, recipient: recipient)
            DispatchQueue.main.async { [weak self, weak listener] in
                guard let self else { return }
                guard let listener, self.listener === listener else { return }
                if let frame, self.trusted[key] != nil {
                    self.send(frame, to: peer, timeout: 20) {
                        self.sendImage(copy, to: remaining, listener: listener, identity: identity)
                    }
                } else {
                    self.sendImage(copy, to: remaining, listener: listener, identity: identity)
                }
            }
        }
    }

    private func send(_ frame: Data, to peer: Peer, timeout: TimeInterval, completion: (() -> Void)? = nil) {
        guard let port = NWEndpoint.Port(rawValue: peer.port) else {
            completion?()
            return
        }
        let connection = NWConnection(host: .init(peer.address), port: port, using: .tcp)
        guard track(connection, timeout: timeout) else {
            completion?()
            return
        }
        if let completion { sendCompletions[ObjectIdentifier(connection)] = completion }
        var size = UInt32(frame.count).bigEndian
        let packet = withUnsafeBytes(of: &size) { Data($0) } + frame
        connection.start(queue: .main)
        connection.send(content: packet, contentContext: .finalMessage, isComplete: true, completion: .contentProcessed { [weak self] error in
            MainActor.assumeIsolated {
                if error != nil {
                    self?.finish(connection)
                } else {
                    connection.receive(minimumIncompleteLength: 1, maximumLength: 1) { [weak self] _, _, _, _ in
                        MainActor.assumeIsolated { self?.finish(connection) }
                    }
                }
            }
        })
    }

    private func accept(_ connection: NWConnection) {
        guard track(connection, timeout: 5) else { return }
        connection.start(queue: .main)
        read(connection, count: 4) { [weak self] prefix in
            guard let self else { return }
            let size = prefix.reduce(0) { ($0 << 8) | Int($1) }
            let keySize = DesktopClipboardProtocol.publicKeySize
            guard size > keySize, size <= DesktopClipboardProtocol.maxFrameBytes else {
                self.finish(connection)
                return
            }
            self.read(connection, count: keySize) { [weak self] sender in
                guard let self else { return }
                let key = sender.base64EncodedString()
                guard self.trusted[key] != nil else {
                    self.finish(connection)
                    return
                }
                if size > DesktopClipboardProtocol.maxTextFrameBytes {
                    guard self.largeFrames.count < 2 else {
                        self.finish(connection)
                        return
                    }
                    self.largeFrames.insert(ObjectIdentifier(connection))
                    self.expire(connection, after: 20)
                }
                self.read(connection, count: size - keySize) { [weak self] payload in
                    self?.receive(sender, payload: payload, from: key, on: connection)
                }
            }
        }
    }

    private func receive(_ sender: Data, payload: Data, from key: String, on connection: NWConnection) {
        guard let identity else {
            finish(connection)
            return
        }
        imageQueue.async { [weak self] in
            let copy = try? DesktopClipboardProtocol.decrypt(sender + payload, identity: identity)
            let valid = copy?.image.map(DesktopClipboardProtocol.canDecodePNG) ?? true
            DispatchQueue.main.async { [weak self] in
                guard let self, self.connections[ObjectIdentifier(connection)] != nil else { return }
                if let copy, valid {
                    if copy.file?.kind == "request", self.startServingFiles(copy, from: key, connection: connection) {
                        return
                    }
                    self.receive(copy, from: key)
                }
                self.finish(connection)
            }
        }
    }

    private func receive(_ copy: DesktopClipboardProtocol.Copy, from key: String) {
        let now = Int64(Date().timeIntervalSince1970)
        guard let name = trusted[key],
              copy.sentAt >= now - 180, copy.sentAt <= now + 180 else { return }
        received = received.filter { $0.value >= now - 180 }
        guard received.count < 4096, received[copy.id] == nil else { return }
        received[copy.id] = copy.sentAt
        if let message = copy.file, message.kind == "offer", filesEnabled, let entries = message.entries,
           (try? DesktopFileTransfer.validate(entries, roots: nil)) != nil {
            onFileOffer?(copy.id, DesktopFileOffer(peerKey: key, entries: entries), name, copy.platform)
        } else if let image = copy.image {
            onImage?(copy.id, image, name, copy.platform)
        } else if let text = copy.text {
            onText?(copy.id, text, name, copy.platform)
        }
    }

    private func read(_ connection: NWConnection, count: Int, then: @escaping @MainActor (Data) -> Void) {
        connection.receive(minimumIncompleteLength: count, maximumLength: count) { [weak self] data, _, _, error in
            MainActor.assumeIsolated {
                guard let self, self.connections[ObjectIdentifier(connection)] != nil else { return }
                guard error == nil, let data, data.count == count else {
                    self.finish(connection)
                    return
                }
                then(data)
            }
        }
    }

    private func track(_ connection: NWConnection, timeout: TimeInterval) -> Bool {
        guard connections.count < 24 else {
            connection.cancel()
            return false
        }
        connections[ObjectIdentifier(connection)] = connection
        expire(connection, after: timeout)
        return true
    }

    private func expire(_ connection: NWConnection, after timeout: TimeInterval) {
        let id = ObjectIdentifier(connection)
        let expiration = DispatchTime.now() + timeout
        deadlines[id] = expiration
        DispatchQueue.main.asyncAfter(deadline: expiration) { [weak self, weak connection] in
            if let self, let connection, self.deadlines[id] == expiration { self.finish(connection) }
        }
    }

    private func finish(_ connection: NWConnection) {
        let id = ObjectIdentifier(connection)
        if connections.removeValue(forKey: id) != nil {
            deadlines.removeValue(forKey: id)
            largeFrames.remove(id)
            connection.cancel()
            sendCompletions.removeValue(forKey: id)?()
        }
    }
}

extension DesktopClipboardSync {
    func offerFiles(_ urls: [URL]) {
        guard running, filesEnabled, let listener, let identity, preparingOffers < 2 else { return }
        let peers = eligiblePeers(imagesOnly: false).filter { $0.value.supportsFiles }
        guard !peers.isEmpty else { return }
        preparingOffers += 1
        imageQueue.async { [weak self, weak listener] in
            let access = urls.filter { $0.startAccessingSecurityScopedResource() }
            defer { access.forEach { $0.stopAccessingSecurityScopedResource() } }
            let roots = try? DesktopFileTransfer.roots(urls)
            let bookmarks = try? urls.map {
                try $0.bookmarkData(options: [.withSecurityScope, .securityScopeAllowOnlyReadAccess],
                                    includingResourceValuesForKeys: nil, relativeTo: nil)
            }
            DispatchQueue.main.async { [weak self, weak listener] in
                guard let self else { return }
                self.preparingOffers -= 1
                guard self.filesEnabled, let listener, self.listener === listener, let roots else { return }
                let id = UUID()
                let copy = DesktopClipboardProtocol.Copy(id: id, sentAt: Int64(Date().timeIntervalSince1970),
                    text: nil, platform: "mac", file: DesktopFileMessage(kind: "offer", entries: roots.map(\.entry)))
                self.offeredFiles = self.offeredFiles.filter { $0.value.expires > Date() }
                if self.offeredFiles.count >= 256, let oldest = self.offeredFiles.min(by: { $0.value.expires < $1.value.expires }) {
                    self.offeredFiles.removeValue(forKey: oldest.key)
                }
                self.offeredFiles[id] = OfferedFiles(roots: roots, bookmarks: bookmarks,
                                                     recipients: Set(peers.map(\.key)).intersection(self.trusted.keys),
                                                     expires: Date().addingTimeInterval(24 * 3600))
                self.persistOffers()
                for (key, peer) in peers where self.trusted[key] != nil {
                    guard let recipient = DesktopClipboardProtocol.readPublicKey(key),
                          let frame = try? DesktopClipboardProtocol.encrypt(copy, identity: identity, recipient: recipient)
                    else { continue }
                    self.send(frame, to: peer, timeout: 5)
                }
            }
        }
    }

    private func startServingFiles(_ request: DesktopClipboardProtocol.Copy, from key: String, connection: NWConnection) -> Bool {
        let now = Int64(Date().timeIntervalSince1970)
        guard filesEnabled, trusted[key] != nil, let identity,
              let remote = DesktopClipboardProtocol.readPublicKey(key),
              request.sentAt >= now - 180, request.sentAt <= now + 180 else { return false }
        fileRequests = fileRequests.filter { $0.value >= now - 180 }
        guard fileRequests.count < 4096, fileRequests[request.id] == nil else { return false }
        fileRequests[request.id] = request.sentAt
        let offer = request.file?.offer.flatMap { offeredFiles[$0] }
        let allowedOffer = offer.flatMap { $0.expires > Date() && $0.recipients.contains(key) ? $0 : nil }
        let channel = DesktopFileChannel(connection, identity: identity, remote: remote)
        if servingFiles >= 2 {
            Task { [weak self] in
                try? await channel.send(request.id, .init(kind: "error", sequence: 0, error: "busy"))
                self?.finish(connection)
            }
            return true
        }
        let paged = request.file?.paged == true
        expire(connection, after: paged ? DesktopFileTransfer.transferLifetime : 30 * 60)
        servingFiles += 1
        let allowed = fileTransferAuthorization(with: key, on: connection)
        Task.detached { [weak self] in
            await DesktopFileTransfer.serve(channel, request: request.id, roots: allowedOffer?.resolved(), paged: paged, resume: request.file, allowed: allowed)
            await self?.endFileService(connection)
        }
        return true
    }

    private func endFileService(_ connection: NWConnection) {
        servingFiles -= 1
        finish(connection)
    }

    private func mayTransferFiles(with key: String, on connection: NWConnection) -> Bool {
        filesEnabled && trusted[key] != nil && connections[ObjectIdentifier(connection)] != nil
    }

    private func fileTransferAuthorization(with key: String, on connection: NWConnection) -> @Sendable () async -> Bool {
        { [weak self] in
            await self?.mayTransferFiles(with: key, on: connection) == true
        }
    }

    func canReceiveFiles(from key: String) -> Bool {
        guard enabled, filesEnabled, trusted[key] != nil, let peer = nearby[key] else { return false }
        return peer.supportsFiles && Date().timeIntervalSince(peer.lastSeen) <= Self.timeout
    }

    func receiveFiles(id: UUID, offer: DesktopFileOffer, checkpoint: DesktopFileCheckpoint? = nil,
                      progress: @escaping @MainActor (DesktopFileProgress) -> Void) async throws -> [URL] {
        guard filesEnabled, enabled else { throw DesktopFileError.disabled }
        guard let identity, trusted[offer.peerKey] != nil,
              let peer = nearby[offer.peerKey], Date().timeIntervalSince(peer.lastSeen) <= Self.timeout,
              let port = NWEndpoint.Port(rawValue: peer.port),
              let remote = DesktopClipboardProtocol.readPublicKey(offer.peerKey) else { throw DesktopFileError.offline }
        guard peer.supportsFiles else { throw DesktopFileError.disabled }
        let connection = NWConnection(host: .init(peer.address), port: port, using: .tcp)
        guard track(connection, timeout: DesktopFileTransfer.transferLifetime) else { throw DesktopFileError.busy }
        connection.start(queue: .global(qos: .userInitiated))
        defer { finish(connection) }
        let channel = DesktopFileChannel(connection, identity: identity, remote: remote)
        let allowed = fileTransferAuthorization(with: offer.peerKey, on: connection)
        let worker = Task.detached {
            try await DesktopFileTransfer.download(channel, offerID: id, offer: offer, progress: progress, allowed: allowed, checkpoint: checkpoint)
        }
        return try await withTaskCancellationHandler {
            try await worker.value
        } onCancel: { worker.cancel() }
    }
}
