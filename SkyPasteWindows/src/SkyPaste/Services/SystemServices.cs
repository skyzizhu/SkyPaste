using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Windows;
using SkyPaste.Core.Localization;
using SkyPaste.Core.Models;

namespace SkyPaste.Services;

/// <summary>
/// Port of the macOS drag-out support: images are materialized into a temp
/// file under %TEMP%\SkyPasteDragItems (48h cleanup), files reference their
/// original paths, and OLE DoDragDrop performs the drag.
/// </summary>
public static class DragOutService
{
    public static bool CanDrag(ClipboardItem item) => item.IsImage || item.IsFileCollection;

    /// <summary>Builds the drop payload; returns null when files are missing (caller warns).</summary>
    public static DataObject? BuildDataObject(ClipboardItem item)
    {
        try
        {
            if (item.IsImage)
            {
                if (item.Content.PreviewOnly
                    || item.Content.ImageData is not { Length: > 0 } bytes
                    || ClipboardWriter.DecodeBitmap(bytes) is not { } bitmap)
                {
                    return null;
                }
                var png = ClipboardDecoder.HasPngSignature(bytes) ? bytes : ClipboardDecoder.EncodePng(bitmap);
                var path = WriteImageFile(item, png);
                var data = ClipboardWriter.CreateFileDropObject(new[] { path });
                ClipboardWriter.AddImageFormats(data, bitmap, png);
                return data;
            }

            var files = item.Content.FilePaths;
            return files is { Count: > 0 } ? ClipboardWriter.CreateFileDropObject(files) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Returns the list of missing paths for the warning sheet.</summary>
    public static IReadOnlyList<string> MissingFiles(ClipboardItem item) =>
        (item.Content.FilePaths ?? Array.Empty<string>()).Where(p => !PathExists(p)).ToList();

    internal static bool PathExists(string path) => File.Exists(path) || Directory.Exists(path);

    public static DragDropEffects StartDrag(DependencyObject dragSource, DataObject data) =>
        System.Windows.DragDrop.DoDragDrop(dragSource, data, DragDropEffects.Copy);

    public static void CleanupTempDirectory()
    {
        try
        {
            var dir = TempDirectory;
            if (!Directory.Exists(dir))
            {
                return;
            }
            var cutoff = DateTime.Now.AddHours(-48);
            foreach (var file in Directory.GetFiles(dir))
            {
                if (File.GetLastWriteTime(file) < cutoff)
                {
                    File.Delete(file);
                }
            }
        }
        catch (Exception)
        {
        }
    }

    internal static string TempDirectory =>
        Path.Combine(Path.GetTempPath(), "SkyPasteDragItems");

    internal static string? MaterializeImage(ClipboardItem item)
    {
        try
        {
            var data = item.Content.ImageData ?? Array.Empty<byte>();
            if (data.Length == 0)
            {
                return null;
            }
            if (!ClipboardDecoder.HasPngSignature(data))
            {
                var bitmap = ClipboardWriter.DecodeBitmap(data);
                if (bitmap is null)
                {
                    return null;
                }
                data = ClipboardDecoder.EncodePng(bitmap);
            }
            return WriteImageFile(item, data);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string WriteImageFile(ClipboardItem item, byte[] png)
    {
        Directory.CreateDirectory(TempDirectory);
        var baseName = SanitizeFileName(string.IsNullOrWhiteSpace(item.Content.ImageName)
            ? L10n.T("clipboard.image_fallback_name")
            : item.Content.ImageName);
        var path = Path.Combine(TempDirectory, $"{baseName}-{Guid.NewGuid():N}.png");
        File.WriteAllBytes(path, png);
        return path;
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return clean.Length == 0 ? "image" : clean;
    }

}

/// <summary>Save As / choose-folder dialogs (NSSavePanel equivalents).</summary>
public static class SaveAsService
{
    public static bool SaveImage(Window? owner, ClipboardItem item)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = L10n.T("save_as.title"),
            FileName = SuggestImageName(item),
            Filter = "PNG|*.png",
            AddExtension = true,
        };
        if (dialog.ShowDialog(owner) != true)
        {
            return false;
        }
        try
        {
            var data = item.Content.ImageData ?? Array.Empty<byte>();
            var bitmap = ClipboardWriter.DecodeBitmap(data)
                ?? throw new InvalidDataException("Could not decode the clipboard image.");
            File.WriteAllBytes(dialog.FileName,
                ClipboardDecoder.HasPngSignature(data) ? data : ClipboardDecoder.EncodePng(bitmap));
            return true;
        }
        catch (Exception)
        {
            WarnSaveFailed();
            return false;
        }
    }

    public static bool SaveSingleFile(Window? owner, string sourcePath)
    {
        if (Directory.Exists(sourcePath))
        {
            return SaveMultipleFiles(owner, new[] { sourcePath });
        }
        if (!File.Exists(sourcePath))
        {
            WarnSaveFailed();
            return false;
        }
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = L10n.T("save_as.title"),
            FileName = Path.GetFileName(sourcePath),
            AddExtension = true,
        };
        if (dialog.ShowDialog(owner) != true)
        {
            return false;
        }
        try
        {
            File.Copy(sourcePath, dialog.FileName, overwrite: true);
            return true;
        }
        catch (Exception)
        {
            WarnSaveFailed();
            return false;
        }
    }

    public static bool SaveMultipleFiles(Window? owner, IReadOnlyList<string> sourcePaths)
    {
        if (sourcePaths.Count == 0 || sourcePaths.Any(path => !DragOutService.PathExists(path)))
        {
            WarnSaveFailed();
            return false;
        }
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = L10n.T("save_as.title"),
        };
        if (dialog.ShowDialog(owner) != true)
        {
            return false;
        }
        try
        {
            foreach (var source in sourcePaths)
            {
                var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(source));
                var destination = EnsureUnique(Path.Combine(dialog.FolderName, name));
                if (Directory.Exists(source))
                {
                    var relativeDestination = Path.GetRelativePath(source, destination);
                    if (!Path.IsPathRooted(relativeDestination) && relativeDestination != ".."
                        && !relativeDestination.StartsWith("..\\", StringComparison.Ordinal))
                    {
                        throw new IOException("Cannot copy a folder into itself.");
                    }
                    Microsoft.VisualBasic.FileIO.FileSystem.CopyDirectory(source, destination, overwrite: false);
                }
                else
                {
                    File.Copy(source, destination, overwrite: false);
                }
            }
            return true;
        }
        catch (Exception)
        {
            WarnSaveFailed();
            return false;
        }
    }

    private static string SuggestImageName(ClipboardItem item)
    {
        var name = item.Content.ImageName;
        return SanitizeFileNameForSave(Path.ChangeExtension(string.IsNullOrWhiteSpace(name) ? "image" : name, ".png"));
    }

    private static string SanitizeFileNameForSave(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }

    private static string EnsureUnique(string path)
    {
        if (!DragOutService.PathExists(path))
        {
            return path;
        }
        var directory = Path.GetDirectoryName(path) ?? ".";
        var name = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        for (var i = 1; i < 1000; i++)
        {
            var candidate = Path.Combine(directory, $"{name} copy {i}{extension}");
            if (!DragOutService.PathExists(candidate))
            {
                return candidate;
            }
        }
        return Path.Combine(directory, $"{name}-{Guid.NewGuid():N}{extension}");
    }

    private static void WarnSaveFailed()
    {
        MessageBox.Show(
            L10n.T("save_as.error_title"),
            "SkyPaste",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }
}
