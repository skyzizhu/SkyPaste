import Foundation

struct CodeEditorDocument {
    let source: String
    let fileExtension: String

    private static let aliases = [
        "swift": "swift", "py": "py", "python": "py", "python3": "py",
        "js": "js", "javascript": "js", "jsx": "jsx", "ts": "ts", "typescript": "ts", "tsx": "tsx",
        "json": "json", "jsonc": "jsonc", "sql": "sql", "html": "html", "xml": "xml", "css": "css",
        "go": "go", "golang": "go", "rs": "rs", "rust": "rs", "java": "java",
        "c": "c", "cpp": "cpp", "c++": "cpp", "cs": "cs", "csharp": "cs", "kt": "kt", "kotlin": "kt",
        "yaml": "yaml", "yml": "yaml", "toml": "toml"
    ]

    private static let fencePattern = try! NSRegularExpression(
        pattern: #"\A\s*(`{3,}|~{3,})[\t ]*([\w+.-]*)[\t ]*\r?\n([\s\S]*?)^[\t ]*\1[\t ]*(?=\r?$)"#,
        options: .anchorsMatchLines
    )

    init(_ text: String) {
        if let match = Self.fencePattern.firstMatch(in: text, range: NSRange(text.startIndex..., in: text)),
           let blockRange = Range(match.range, in: text),
           text[blockRange.upperBound...].allSatisfy(\.isWhitespace),
           let tagRange = Range(match.range(at: 2), in: text),
           let bodyRange = Range(match.range(at: 3), in: text) {
            let tag = text[tagRange].lowercased()
            let body = String(text[bodyRange])
            let format = tag.isEmpty ? Self.inferredExtension(for: body) : Self.aliases[tag]
            if let format, !body.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
                source = body
                fileExtension = format
                return
            }
        }
        source = text
        fileExtension = Self.inferredExtension(for: text) ?? "txt"
    }

    private static func inferredExtension(for text: String) -> String? {
        let prefix = text.prefix(8_192).trimmingCharacters(in: .whitespacesAndNewlines)
        guard !prefix.hasPrefix("```"), !prefix.hasPrefix("~~~"), !prefix.hasPrefix("#!") else { return nil }

        if (prefix.hasPrefix("{") || prefix.hasPrefix("[")), text.utf8.count <= 256_000,
           (try? JSONSerialization.jsonObject(with: Data(text.utf8))) != nil {
            return "json"
        }
        if prefix.range(of: #"(?i)^(?:<!doctype\s+html\b|<(?:html|head|body|div|section|script|style|span|p|a|button|img|form)\b[^<>]*>)"#, options: .regularExpression) != nil {
            return "html"
        }
        if prefix.hasPrefix("<?xml ") { return "xml" }

        let matches = signatures.compactMap { ext, pattern in
            pattern.firstMatch(in: prefix, range: NSRange(prefix.startIndex..., in: prefix)) != nil ? ext : nil
        }
        if matches.count == 2, matches.contains("ts"), matches.contains("js") { return "ts" }
        return matches.count == 1 ? matches.first : nil
    }

    // Only distinctive signatures qualify; ambiguous fragments remain plain text.
    private static let signatures: [(String, NSRegularExpression)] = [
        ("swift", #"^\s*(?:import\s+(?:SwiftUI|AppKit|Foundation|Combine|UIKit)\b|(?:public\s+|private\s+|static\s+)*func\s+\w+\s*\([^\r\n]*\)\s*(?:(?:async|throws|rethrows)\s*)*(?:\{|->)|(?:struct|extension)\s+\w+\s*:\s*(?:View|Identifiable|Codable|App|Sendable)\b)"#),
        ("py", #"^\s*(?:(?:async\s+)?def\s+\w+\s*\([^\r\n]*\)\s*(?:->[^\r\n:]+)?\s*:\s*(?:#.*)?$|from\s+[\w.]+\s+import\s+[\w*])"#),
        ("js", #"^\s*(?:import\s+[^\r\n]*\s+from\s+['\"]|(?:(?:export|default|async)\s+)*function\s*\*?\s*\w+\s*\(|(?:export\s+)?(?:const|let|var)\s+\w+\s*=\s*[^\r\n]*=>|(?:module\.exports|exports\.\w+)\s*=|console\.(?:log|warn|error)\s*\(|(?:const|let|var)\s+\w+\s*=\s*require\s*\()"#),
        ("ts", #"^\s*(?:export\s+)?(?:interface\s+\w+\s*\{|type\s+\w+\s*=|(?:const|let|var)\s+\w+\s*:\s*(?:string|number|boolean|unknown|never)\b\s*=|(?:async\s+)?function\s+\w+\s*\([^\r\n]*\)\s*:\s*\w+)"#),
        ("sql", #"(?i)^\s*(?:select\b[^;]*?\s+from|insert\s+into|update\s+\w+\s+set|create\s+table|delete\s+from)\b"#),
        ("css", #"^\s*[.#]?[\w-]+(?:[.#][\w-]+)?\s*\{\s*[\w-]+\s*:\s*[^\r\n{}]+;"#),
        ("go", #"^\s*(?:package\s+main\b|func\s+\w+\s*\([^\r\n]*\)\s+\w+\s*\{|import\s+\"(?:fmt|net/http|os)\")"#),
        ("rs", #"^\s*(?:(?:pub\s+)?fn\s+\w+\s*\(|use\s+\w+::|let\s+mut\s+\w+)"#),
        ("java", #"^\s*(?:import\s+java[x]?\.|public\s+static\s+void\s+main\s*\()"#),
        ("cpp", #"^\s*(?:#\s*include\s*<(?:iostream|vector|string|memory)>|using\s+namespace\s+std\s*;|std::\w+)"#),
        ("c", #"^\s*#\s*include\s*<(?:stdio|stdlib|stdint|stdbool)\.h>"#),
        ("cs", #"^\s*(?:using\s+System\b|namespace\s+[\w.]+\s*;)"#),
        ("kt", #"^\s*(?:(?:suspend\s+)?fun\s+\w+\s*\(|data\s+class\s+\w+\s*\()"#)
    ].map { ($0.0, try! NSRegularExpression(pattern: $0.1, options: .anchorsMatchLines)) }
}
