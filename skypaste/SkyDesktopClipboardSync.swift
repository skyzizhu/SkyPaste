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
    }

    @Published private(set) var enabled: Bool
    @Published private(set) var running = false
    @Published private(set) var devices: [Device] = []
    var onText: ((UUID, String, String) -> Void)?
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
    private var received: [UUID: Int64] = [:]

    private init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
        enabled = defaults.bool(forKey: "desktopSync.enabled")
        trusted = (defaults.dictionary(forKey: "desktopSync.trusted") as? [String: String] ?? [:])
            .filter { DesktopClipboardProtocol.readPublicKey($0.key) != nil }
        // Retire the previous web pairing preferences while keeping the clipboard database.
        for key in ["Id", "Token", "Port", "DeviceName", "Peers", "Enabled", "HintShown"] {
            defaults.removeObject(forKey: "settings.lanSync" + key)
        }
    }

    func setEnabled(_ enabled: Bool) {
        self.enabled = enabled
        defaults.set(enabled, forKey: "desktopSync.enabled")
        applySetting()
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
        if allowed, let peer = nearby[key] {
            trusted[key] = peer.name
        } else if !allowed {
            trusted.removeValue(forKey: key)
        }
        defaults.set(trusted, forKey: "desktopSync.trusted")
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
        for connection in connections.values { connection.cancel() }
        connections.removeAll()
        identity = nil
        nearby.removeAll()
        received.removeAll()
        running = false
        refreshDevices()
    }

    private func startAnnouncements() {
        guard timer == nil, let port = listener?.port?.rawValue,
              let key = identity?.publicKey.x963Representation.base64EncodedString() else { return }
        let host = Host.current().localizedName ?? ProcessInfo.processInfo.hostName
        let name = String(host.prefix(40))
        let packet = DesktopClipboardProtocol.Announcement(version: 1, key: key, name: name.isEmpty ? "Mac" : name, port: port)
        guard let data = try? JSONEncoder().encode(packet) else { return }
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
                self.discovery?.advertise(data)
            }
        }
        self.timer = timer
        timer.resume()
    }

    private func readAnnouncement(_ data: Data, from address: String) {
        guard let identity,
              let packet = try? JSONDecoder().decode(DesktopClipboardProtocol.Announcement.self, from: data),
              packet.version == 1, packet.port != 0, !packet.name.isEmpty, packet.name.utf16.count <= 80,
              DesktopClipboardProtocol.readPublicKey(packet.key) != nil,
              packet.key != identity.publicKey.x963Representation.base64EncodedString() else { return }
        let previous = nearby[packet.key]
        guard previous != nil || nearby.count < Self.maxNearby else { return }
        nearby[packet.key] = Peer(name: packet.name, address: address, port: packet.port, lastSeen: Date())
        if previous?.name != packet.name { refreshDevices() }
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
        guard running, let identity, DesktopClipboardProtocol.isSendableText(text) else { return }
        let copy = DesktopClipboardProtocol.Copy(id: UUID(), sentAt: Int64(Date().timeIntervalSince1970), text: text)
        for (key, peer) in nearby where trusted[key] != nil && Date().timeIntervalSince(peer.lastSeen) <= Self.timeout {
            guard let recipient = DesktopClipboardProtocol.readPublicKey(key),
                  let port = NWEndpoint.Port(rawValue: peer.port),
                  let frame = try? DesktopClipboardProtocol.encrypt(copy, identity: identity, recipient: recipient) else { continue }
            var size = UInt32(frame.count).bigEndian
            let packet = withUnsafeBytes(of: &size) { Data($0) } + frame
            let connection = NWConnection(host: .init(peer.address), port: port, using: .tcp)
            guard track(connection) else { continue }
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
    }

    private func accept(_ connection: NWConnection) {
        guard track(connection) else { return }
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
                self.read(connection, count: size - keySize) { [weak self] payload in
                    self?.receive(sender + payload, from: key)
                    self?.finish(connection)
                }
            }
        }
    }

    private func receive(_ frame: Data, from key: String) {
        let now = Int64(Date().timeIntervalSince1970)
        guard let identity, let name = trusted[key],
              let copy = try? DesktopClipboardProtocol.decrypt(frame, identity: identity),
              copy.sentAt >= now - 180, copy.sentAt <= now + 180 else { return }
        received = received.filter { $0.value >= now - 180 }
        guard received.count < 4096, received[copy.id] == nil else { return }
        received[copy.id] = copy.sentAt
        onText?(copy.id, copy.text, name)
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

    private func track(_ connection: NWConnection) -> Bool {
        guard connections.count < 24 else {
            connection.cancel()
            return false
        }
        connections[ObjectIdentifier(connection)] = connection
        DispatchQueue.main.asyncAfter(deadline: .now() + 5) { [weak self, weak connection] in
            if let connection { self?.finish(connection) }
        }
        return true
    }

    private func finish(_ connection: NWConnection) {
        if connections.removeValue(forKey: ObjectIdentifier(connection)) != nil {
            connection.cancel()
        }
    }
}
