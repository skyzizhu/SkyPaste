import CryptoKit
import Foundation

enum DesktopClipboardProtocol {
    static let discoveryPort: UInt16 = 46987
    static let maxTextBytes = 256 * 1024
    static let maxFrameBytes = 6 * maxTextBytes + 1024
    static let publicKeySize = 65
    private static let salt = Data("SkyPaste desktop clipboard v1".utf8)

    struct Announcement: Codable {
        let version: Int
        let key: String
        let name: String
        let port: UInt16
    }

    struct Copy: Codable {
        let id: UUID
        let sentAt: Int64
        let text: String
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
        let sealed = try AES.GCM.seal(JSONEncoder().encode(copy), using: key)
        return sealed.combined.map { sender + $0 }
    }

    static func decrypt(_ frame: Data, identity: P256.KeyAgreement.PrivateKey) throws -> Copy? {
        guard frame.count > publicKeySize + 28, frame.first == 4 else { return nil }
        let sender = Data(frame.prefix(publicKeySize))
        let recipient = identity.publicKey.x963Representation
        let key = try deriveKey(identity, peer: sender, sender: sender, recipient: recipient)
        let sealed = try AES.GCM.SealedBox(combined: Data(frame.dropFirst(publicKeySize)))
        let copy = try JSONDecoder().decode(Copy.self, from: AES.GCM.open(sealed, using: key))
        return isSendableText(copy.text) ? copy : nil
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
