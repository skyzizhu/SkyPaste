using SkyPaste.Core.Models;
using Xunit;

namespace SkyPaste.Tests;

public class CodeEditorDocumentTests
{
    [Theory]
    [InlineData("import SwiftUI\nstruct Example {}", "swift")]
    [InlineData("func greet() { print(\"Hello\") }", "swift")]
    [InlineData("struct Example: View { var body: some View { Text(\"Example\") } }", "swift")]
    [InlineData("def greet(name):\n    return name", "py")]
    [InlineData("from pathlib import Path", "py")]
    [InlineData("const greet = name => name;", "js")]
    [InlineData("function greet(name) { return name; }", "js")]
    [InlineData("export function greet(name: string): string { return name; }", "ts")]
    [InlineData("SELECT name\nFROM users;", "sql")]
    [InlineData("{\"name\": \"SkyPaste\"}", "json")]
    [InlineData("<div>Hello</div>", "html")]
    [InlineData(".card { color: red; }", "css")]
    [InlineData("fn main() { println!(\"Hello\"); }", "rs")]
    [InlineData("app.run()", "txt")]
    [InlineData("#!/bin/sh\nprintf hello", "txt")]
    [InlineData("using System.Text;", "cs")]
    public void InfersSourceTypeWithoutChangingText(string source, string extension)
    {
        Assert.Equal(new CodeEditorDocument(source, extension), CodeEditorDocument.FromText(source));
    }

    [Fact]
    public void UnwrapsOnlyOneCompleteRecognizedFence()
    {
        const string source = "\tconst value: number = 1;\r\n";
        Assert.Equal(new CodeEditorDocument(source, "ts"),
            CodeEditorDocument.FromText("~~~typescript\r\n" + source + "~~~"));
        Assert.Equal(new CodeEditorDocument("def greet():\n    pass\n", "py"),
            CodeEditorDocument.FromText("```\ndef greet():\n    pass\n```"));
        foreach (var text in new[] { "```swift\nimport SwiftUI", "```cmd\necho hello\n```",
            "```swift\nimport SwiftUI\n```\n```py\npass\n```" })
            Assert.Equal(new CodeEditorDocument(text, "txt"), CodeEditorDocument.FromText(text));
    }
}
