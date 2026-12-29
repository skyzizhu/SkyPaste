using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SkyPaste.Core.Models;

public sealed record CodeEditorDocument(string Source, string Extension)
{
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["swift"] = "swift", ["py"] = "py", ["python"] = "py", ["python3"] = "py",
        ["js"] = "js", ["javascript"] = "js", ["jsx"] = "jsx", ["ts"] = "ts", ["typescript"] = "ts", ["tsx"] = "tsx",
        ["json"] = "json", ["jsonc"] = "jsonc", ["sql"] = "sql", ["html"] = "html", ["xml"] = "xml", ["css"] = "css",
        ["go"] = "go", ["golang"] = "go", ["rs"] = "rs", ["rust"] = "rs", ["java"] = "java",
        ["c"] = "c", ["cpp"] = "cpp", ["c++"] = "cpp", ["cs"] = "cs", ["csharp"] = "cs", ["kt"] = "kt", ["kotlin"] = "kt",
        ["yaml"] = "yaml", ["yml"] = "yaml", ["toml"] = "toml"
    };

    private static Regex Pattern(string pattern) => new(pattern,
        RegexOptions.Multiline | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(150));

    private static readonly Regex Fence = Pattern(
        """\A\s*(`{3,}|~{3,})[\t ]*([\w+.-]*)[\t ]*\r?\n([\s\S]*?)^[\t ]*\1[\t ]*(?=\r?$)""");

    // Keep the language signatures in sync with SkyCodeEditorDocument.swift.
    private static readonly (string Extension, Regex Match)[] Signatures =
    [
        ("swift", Pattern("""^\s*(?:import\s+(?:SwiftUI|AppKit|Foundation|Combine|UIKit)\b|(?:public\s+|private\s+|static\s+)*func\s+\w+\s*\([^\r\n]*\)\s*(?:(?:async|throws|rethrows)\s*)*(?:\{|->)|(?:struct|extension)\s+\w+\s*:\s*(?:View|Identifiable|Codable|App|Sendable)\b)""")),
        ("py", Pattern("""^\s*(?:(?:async\s+)?def\s+\w+\s*\([^\r\n]*\)\s*(?:->[^\r\n:]+)?\s*:\s*(?:#.*)?$|from\s+[\w.]+\s+import\s+[\w*])""")),
        ("js", Pattern("""^\s*(?:import\s+[^\r\n]*\s+from\s+['\"]|(?:(?:export|default|async)\s+)*function\s*\*?\s*\w+\s*\(|(?:export\s+)?(?:const|let|var)\s+\w+\s*=\s*[^\r\n]*=>|(?:module\.exports|exports\.\w+)\s*=|console\.(?:log|warn|error)\s*\(|(?:const|let|var)\s+\w+\s*=\s*require\s*\()""")),
        ("ts", Pattern("""^\s*(?:export\s+)?(?:interface\s+\w+\s*\{|type\s+\w+\s*=|(?:const|let|var)\s+\w+\s*:\s*(?:string|number|boolean|unknown|never)\b\s*=|(?:async\s+)?function\s+\w+\s*\([^\r\n]*\)\s*:\s*\w+)""")),
        ("sql", Pattern("""(?i)^\s*(?:select\b[^;]*?\s+from|insert\s+into|update\s+\w+\s+set|create\s+table|delete\s+from)\b""")),
        ("css", Pattern("""^\s*[.#]?[\w-]+(?:[.#][\w-]+)?\s*\{\s*[\w-]+\s*:\s*[^\r\n{}]+;""")),
        ("go", Pattern("""^\s*(?:package\s+main\b|func\s+\w+\s*\([^\r\n]*\)\s+\w+\s*\{|import\s+\"(?:fmt|net/http|os)\")""")),
        ("rs", Pattern("""^\s*(?:(?:pub\s+)?fn\s+\w+\s*\(|use\s+\w+::|let\s+mut\s+\w+)""")),
        ("java", Pattern("""^\s*(?:import\s+java[x]?\.|public\s+static\s+void\s+main\s*\()""")),
        ("cpp", Pattern("""^\s*(?:#\s*include\s*<(?:iostream|vector|string|memory)>|using\s+namespace\s+std\s*;|std::\w+)""")),
        ("c", Pattern("""^\s*#\s*include\s*<(?:stdio|stdlib|stdint|stdbool)\.h>""")),
        ("cs", Pattern("""^\s*(?:using\s+System\b|namespace\s+[\w.]+\s*;)""")),
        ("kt", Pattern("""^\s*(?:(?:suspend\s+)?fun\s+\w+\s*\(|data\s+class\s+\w+\s*\()""")),
    ];

    public static CodeEditorDocument FromText(string text)
    {
        try
        {
            var match = Fence.Match(text);
            if (match.Success && text.AsSpan(match.Length).Trim().IsEmpty)
            {
                var tag = match.Groups[2].Value;
                var body = match.Groups[3].Value;
                var extension = tag.Length == 0 ? Infer(body) : Aliases.GetValueOrDefault(tag);
                if (extension != null && !string.IsNullOrWhiteSpace(body)) return new(body, extension);
            }
            return new(text, Infer(text) ?? "txt");
        }
        catch (RegexMatchTimeoutException)
        {
            return new(text, "txt");
        }
    }

    private static string? Infer(string text)
    {
        var prefix = text[..Math.Min(text.Length, 8192)].Trim();
        if (prefix.StartsWith("```") || prefix.StartsWith("~~~") || prefix.StartsWith("#!")) return null;
        if ((prefix.StartsWith('{') || prefix.StartsWith('[')) && text.Length <= 256000 && Encoding.UTF8.GetByteCount(text) <= 256000)
        {
            try
            {
                using var json = JsonDocument.Parse(text);
                return "json";
            }
            catch (JsonException) { }
        }
        if (Regex.IsMatch(prefix, """(?i)^(?:<!doctype\s+html\b|<(?:html|head|body|div|section|script|style|span|p|a|button|img|form)\b[^<>]*>)"""))
            return "html";
        if (prefix.StartsWith("<?xml ")) return "xml";
        var matches = Signatures.Where(s => s.Match.IsMatch(prefix)).Select(s => s.Extension).ToArray();
        return matches switch
        {
            [var single] => single,
            ["js", "ts"] => "ts",
            _ => null
        };
    }
}
