import Darwin
import Foundation

/// Connectionless discovery on the local IPv4 subnet. Clipboard contents travel separately over TCP.
@MainActor
final class DesktopClipboardDiscovery {
    private let readSource: DispatchSourceRead
    private let socket: Int32

    init?(onAnnouncement: @escaping @MainActor (Data, String) -> Void) {
        let fd = Darwin.socket(AF_INET, SOCK_DGRAM, Int32(IPPROTO_UDP))
        guard fd >= 0 else { return nil }
        var broadcast: Int32 = 1
        guard setsockopt(fd, SOL_SOCKET, SO_BROADCAST, &broadcast, socklen_t(MemoryLayout<Int32>.size)) == 0,
              fcntl(fd, F_SETFL, O_NONBLOCK) >= 0 else {
            close(fd)
            return nil
        }
        var address = Self.address(in_addr(s_addr: UInt32(INADDR_ANY)))
        let bound = withUnsafePointer(to: &address) { address in
            address.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                bind(fd, $0, socklen_t(MemoryLayout<sockaddr_in>.size))
            }
        }
        guard bound == 0 else {
            close(fd)
            return nil
        }
        socket = fd
        readSource = DispatchSource.makeReadSource(fileDescriptor: fd, queue: .main)
        readSource.setCancelHandler { close(fd) }
        readSource.setEventHandler {
            MainActor.assumeIsolated {
                var buffer = [UInt8](repeating: 0, count: 1025)
                for _ in 0..<32 {
                    var sender = sockaddr_in()
                    var senderSize = socklen_t(MemoryLayout<sockaddr_in>.size)
                    let count = buffer.withUnsafeMutableBytes { bytes in
                        withUnsafeMutablePointer(to: &sender) { address in
                            address.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                                recvfrom(fd, bytes.baseAddress, bytes.count, 0, $0, &senderSize)
                            }
                        }
                    }
                    guard count > 0 else { break }
                    if count <= 1024, let host = inet_ntoa(sender.sin_addr) {
                        onAnnouncement(Data(buffer.prefix(count)), String(cString: host))
                    }
                }
            }
        }
        readSource.resume()
    }

    func advertise(_ data: Data) {
        for broadcast in Self.broadcastAddresses() {
            var destination = Self.address(in_addr(s_addr: broadcast))
            data.withUnsafeBytes { bytes in
                withUnsafePointer(to: &destination) { address in
                    address.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                        _ = sendto(socket, bytes.baseAddress, bytes.count, 0, $0, socklen_t(MemoryLayout<sockaddr_in>.size))
                    }
                }
            }
        }
    }

    func stop() {
        readSource.cancel()
    }

    private static func address(_ host: in_addr) -> sockaddr_in {
        var address = sockaddr_in()
        address.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
        address.sin_family = sa_family_t(AF_INET)
        address.sin_port = DesktopClipboardProtocol.discoveryPort.bigEndian
        address.sin_addr = host
        return address
    }

    private static func broadcastAddresses() -> Set<UInt32> {
        var addresses: Set<UInt32> = [UInt32.max]
        var interfaces: UnsafeMutablePointer<ifaddrs>?
        guard getifaddrs(&interfaces) == 0, let first = interfaces else { return addresses }
        defer { freeifaddrs(first) }
        var cursor: UnsafeMutablePointer<ifaddrs>? = first
        while let entry = cursor {
            cursor = entry.pointee.ifa_next
            let interface = entry.pointee
            let required = UInt32(IFF_UP | IFF_BROADCAST)
            guard interface.ifa_flags & required == required,
                  let address = interface.ifa_addr, address.pointee.sa_family == sa_family_t(AF_INET),
                  let mask = interface.ifa_netmask else { continue }
            let host = address.withMemoryRebound(to: sockaddr_in.self, capacity: 1) { $0.pointee.sin_addr.s_addr }
            let netmask = mask.withMemoryRebound(to: sockaddr_in.self, capacity: 1) { $0.pointee.sin_addr.s_addr }
            addresses.insert(host | ~netmask)
        }
        return addresses
    }
}
