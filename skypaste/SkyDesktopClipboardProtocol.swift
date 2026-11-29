import CryptoKit
import Foundation
import ImageIO
import UniformTypeIdentifiers

enum DesktopClipboardProtocol {
    static let discoveryPort: UInt16 = 46987
    static let maxTextBytes = 256 * 1024
    static let maxTextFrameBytes = 6 * maxTextBytes + 1024
    static let maxImageBytes = 24 * 1024 * 1024
    static let maxFrameBytes = maxImageBytes + 1024 + 65 + 28
    static let publicKeySize = 65
    private static let salt = Data("SkyPaste desktop clipboard v1".utf8)

    struct Announcement: Codable {
        let version: Int
        let key: String
        let name: String
        let port: UInt16
        var supportsImages: Bool? = nil
        var supportsFiles: Bool? = nil
    }

    struct Copy: Codable {
        let id: UUID
        let sentAt: Int64
        let text: String?
        let platform: String?
        var image: Data? = nil
        var file: DesktopFileMessage? = nil

        private enum CodingKeys: String, CodingKey {
            case id, sentAt, text, platform, file
        }
    }

    static func readPublicKey(_ key: String) -> Data? {
        guard key.utf8.count == 88,
              let bytes = Data(base64Encoded: key), bytes.count == publicKeySize,
              bytes.first == 4, bytes.base64EncodedString() == key else { return nil }
        return bytes
    }

    static func identifier(_ key: String) -> String {
        guard let bytes = readPublicKey(key) else { return "" }
        return SHA256.hash(data: bytes).prefix(6).map { String(format: "%02X", $0) }.joined()
    }

    static func encrypt(_ copy: Copy, identity: P256.KeyAgreement.PrivateKey, recipient: Data) throws -> Data? {
        let sender = identity.publicKey.x963Representation
        let key = try deriveKey(identity, peer: recipient, sender: sender, recipient: recipient)
        let header = try JSONEncoder().encode(copy)
        let plain: Data
        if let image = copy.image {
            // Zero, JSON metadata, zero, then raw PNG bytes. Legacy text is JSON alone.
            plain = Data([0]) + header + Data([0]) + image
        } else {
            plain = header
        }
        let sealed = try AES.GCM.seal(plain, using: key)
        return sealed.combined.map { sender + $0 }
    }

    static func decrypt(_ frame: Data, identity: P256.KeyAgreement.PrivateKey) throws -> Copy? {
        guard frame.count > publicKeySize + 28, frame.count <= maxFrameBytes, frame.first == 4 else { return nil }
        let sender = Data(frame.prefix(publicKeySize))
        let recipient = identity.publicKey.x963Representation
        let key = try deriveKey(identity, peer: sender, sender: sender, recipient: recipient)
        let sealed = try AES.GCM.SealedBox(combined: Data(frame.dropFirst(publicKeySize)))
        let plain = try AES.GCM.open(sealed, using: key)
        if plain.first == 0 {
            guard let separator = plain.dropFirst().prefix(1023).firstIndex(of: 0),
                  separator > plain.startIndex + 1 else { return nil }
            let image = Data(plain[(separator + 1)...])
            guard isSendableImage(image) else { return nil }
            var copy = try JSONDecoder().decode(Copy.self, from: plain[(plain.startIndex + 1)..<separator])
            guard copy.text == nil, copy.id != emptyID else { return nil }
            copy.image = image
            return copy
        }
        guard frame.count <= maxTextFrameBytes else { return nil }
        let copy = try JSONDecoder().decode(Copy.self, from: plain)
        guard copy.id != emptyID else { return nil }
        if copy.file != nil { return copy.text == nil ? copy : nil }
        guard let text = copy.text, isSendableText(text) else { return nil }
        return copy
    }

    private static let emptyID = UUID(uuid: (0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0))
    private static let pngHeader: [UInt8] = [137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82]
    private static let pngEnd: [UInt8] = [0, 0, 0, 0, 73, 69, 78, 68, 174, 66, 96, 130]

    static func isSendableImage(_ png: Data) -> Bool {
        guard (45...maxImageBytes).contains(png.count), png.starts(with: pngHeader),
              png.suffix(pngEnd.count).elementsEqual(pngEnd) else { return false }
        let width = png.dropFirst(16).prefix(4).reduce(0) { ($0 << 8) | Int($1) }
        let height = png.dropFirst(20).prefix(4).reduce(0) { ($0 << 8) | Int($1) }
        return validDimensions(width, height)
    }

    static func pngForTransfer(_ data: Data) -> Data? {
        if data.starts(with: pngHeader) { return isSendableImage(data) ? data : nil }
        guard let source = CGImageSourceCreateWithData(data as CFData, nil),
              let properties = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any],
              let width = properties[kCGImagePropertyPixelWidth] as? Int,
              let height = properties[kCGImagePropertyPixelHeight] as? Int,
              validDimensions(width, height) else { return nil }
        let options: [CFString: Any] = [
            kCGImageSourceCreateThumbnailFromImageAlways: true,
            kCGImageSourceCreateThumbnailWithTransform: true,
            kCGImageSourceThumbnailMaxPixelSize: max(width, height)
        ]
        guard let image = CGImageSourceCreateThumbnailAtIndex(source, 0, options as CFDictionary) else { return nil }
        let png = NSMutableData()
        guard let destination = CGImageDestinationCreateWithData(png as CFMutableData, UTType.png.identifier as CFString, 1, nil)
        else { return nil }
        CGImageDestinationAddImage(destination, image, nil)
        guard CGImageDestinationFinalize(destination) else { return nil }
        let result = png as Data
        return isSendableImage(result) ? result : nil
    }

    static func canDecodePNG(_ png: Data) -> Bool {
        guard let source = CGImageSourceCreateWithData(png as CFData, nil),
              CGImageSourceGetStatus(source) == .statusComplete,
              CGImageSourceCreateImageAtIndex(source, 0, nil) != nil else { return false }
        return CGImageSourceGetStatusAtIndex(source, 0) == .statusComplete
    }

    private static func validDimensions(_ width: Int, _ height: Int) -> Bool {
        (1...16384).contains(width) && (1...16384).contains(height) && width * height <= 32 * 1024 * 1024
    }

    static func isSendableText(_ text: String) -> Bool {
        text.utf8.count <= maxTextBytes && !text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
    }

    private static func deriveKey(_ identity: P256.KeyAgreement.PrivateKey, peer: Data,
                                  sender: Data, recipient: Data) throws -> SymmetricKey {
        let publicKey = try P256.KeyAgreement.PublicKey(x963Representation: peer)
        let secret = try identity.sharedSecretFromKeyAgreement(with: publicKey)
        return secret.hkdfDerivedSymmetricKey(using: SHA256.self, salt: salt, sharedInfo: sender + recipient, outputByteCount: 32)
    }
}
