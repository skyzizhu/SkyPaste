import CryptoKit
import Foundation
import Testing
@testable import SkyPaste

@Suite("Desktop clipboard protocol")
struct SkyDesktopClipboardProtocolTests {
    @Test func opensSharedFixtureAndRejectsTampering() throws {
        let rawKey = try #require(Data(base64Encoded: "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAI="))
        let identity = try P256.KeyAgreement.PrivateKey(rawRepresentation: rawKey)
        let fixture = "BGsX0fLhLEJH+Lzm5WOkQPJ3A32BLeszoPShOUXYmMKWT+NC4v4af5uO5+tKfA+eFivOM1drMV7Oy7ZAaDe/UfUAAQIDBAUGBwgJCgtBcK4ao+NPrlyYC6x95/3jzD5Lt9MmbD4FDgkA0w3ZZSUw316JUty5GhF5UDBTKwqn0U/aoeaeqL+HgjnRzZNGue3WVO8hGuqxu1bJOgUCsBjyMckcWIsA7Ho6iTQwZIhhRbhdLWWqSrkjvq12c/FfztjAu8DLw0US7RTJtw=="
        var frame = try #require(Data(base64Encoded: fixture))
        let decoded = try DesktopClipboardProtocol.decrypt(frame, identity: identity)
        let copy = try #require(decoded)
        #expect(copy.text == "双向测试 🌤\nMac ↔ Windows")
        #expect(DesktopClipboardProtocol.identifier(identity.publicKey.x963Representation.base64EncodedString()) == "A9F300EB5960")
        frame[frame.index(before: frame.endIndex)] ^= 1
        #expect(throws: CryptoKitError.self) {
            _ = try DesktopClipboardProtocol.decrypt(frame, identity: identity)
        }
    }
}
