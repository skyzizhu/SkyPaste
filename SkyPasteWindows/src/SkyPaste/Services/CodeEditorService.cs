using System.Diagnostics;
using System.IO;
using SkyPaste.Core.Models;

namespace SkyPaste.Services;

internal static class CodeEditorService
{
    public static void Open(string text)
    {
        var document = CodeEditorDocument.FromText(text);
        // Use the same 48-hour cleanup as other temporary exports.
        var folder = Directory.CreateDirectory(DragOutService.TempDirectory);
        var path = Path.Combine(folder.FullName, $"SkyPaste-Code-{Guid.NewGuid():N}.{document.Extension}");
        try
        {
            File.WriteAllText(path, document.Source);
            // Never shell-open a source file: Windows may run it instead of editing it.
            using var editor = Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "notepad.exe"),
                UseShellExecute = false,
                ArgumentList = { path }
            }) ?? throw new InvalidOperationException();
        }
        catch
        {
            File.Delete(path);
            throw;
        }
    }
}
