import Foundation
import Testing
@testable import SkyPaste

@Suite("Code editor export")
struct SkyCodeEditorServiceTests {
    @Test func choosesExtensionsOnlyForRecognizableCode() {
        let cases = [
            ("import SwiftUI\nstruct Example {}", "swift"),
            ("func greet() { print(\"Hello\") }", "swift"),
            ("struct Example: View { var body: some View { Text(\"Example\") } }", "swift"),
            ("def greet(name):\n    return name", "py"),
            ("from pathlib import Path", "py"),
            ("const greet = name => name;", "js"),
            ("function greet(name) { return name; }", "js"),
            ("export function greet(name: string): string { return name; }", "ts"),
            ("SELECT name\nFROM users;", "sql"),
            ("{\"name\": \"SkyPaste\"}", "json"),
            ("<div>Hello</div>", "html"),
            (".card { color: red; }", "css"),
            ("fn main() { println!(\"Hello\"); }", "rs"),
            ("app.run()", "txt"),
            ("#!/bin/sh\nprintf hello", "txt")
        ]
        for (text, expected) in cases {
            #expect(CodeEditorDocument(text).fileExtension == expected, "Source: \(text)")
        }
    }

    @Test func recognizesCompleteMarkdownFencesAndPreservesCodeWhitespace() {
        let source = "\tconst value: number = 1;\r\n"
        let typed = CodeEditorDocument("~~~typescript\r\n\(source)~~~")
        #expect(typed.fileExtension == "ts")
        #expect(typed.source == source)

        let untyped = CodeEditorDocument("```\ndef greet():\n    pass\n```")
        #expect(untyped.fileExtension == "py")
        #expect(untyped.source == "def greet():\n    pass\n")

        for text in ["```swift\nimport SwiftUI", "```sh\nprintf hello\n```", "```swift\nimport SwiftUI\n```\n```py\npass\n```"] {
            let plain = CodeEditorDocument(text)
            #expect(plain.fileExtension == "txt")
            #expect(plain.source == text)
        }
    }

    @Test func writesOriginalUTF8ToSeparateTemporaryFiles() throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: false)
        defer { try? FileManager.default.removeItem(at: root) }

        let source = "import SwiftUI\r\n\tlet label = \"\u{4F60}\u{597D}\"\r\n"
        let first = try CodeEditorService.makeTemporaryFile(containing: source, in: root)
        let second = try CodeEditorService.makeTemporaryFile(containing: source, in: root)
        #expect(first.pathExtension == "swift")
        #expect(first != second)
        #expect(try Data(contentsOf: first) == Data(source.utf8))
        #expect(try Data(contentsOf: second) == Data(source.utf8))
    }
}
