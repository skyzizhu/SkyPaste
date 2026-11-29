using System.Security.Cryptography;
using SkyPaste.Core.Models;

namespace SkyPaste.Core.Core;

/// <summary>
/// The fingerprint doubles as the SQLite UNIQUE dedup key.
/// </summary>
public static class Fingerprint
{
    public static string ForText(string text) => "txt:" + text;

    public static string ForImage(byte[] data) => $"img:sha256:{Convert.ToHexString(SHA256.HashData(data))}";

    public static string ForFiles(IReadOnlyList<string> paths) => "file:" + string.Join("|", paths);

    public static string For(ClipboardContent content) =>
        content.Kind switch
        {
            ClipboardContentKind.Text => ForText(content.Text ?? string.Empty),
            ClipboardContentKind.Image => ForImage(content.ImageData ?? Array.Empty<byte>()),
            ClipboardContentKind.FileRefs => ForFiles(content.FilePaths ?? Array.Empty<string>()),
            _ => throw new ArgumentOutOfRangeException(nameof(content)),
        };
}
