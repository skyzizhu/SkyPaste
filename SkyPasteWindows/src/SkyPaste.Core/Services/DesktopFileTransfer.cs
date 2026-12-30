using SkyPaste.Core.Models;

namespace SkyPaste.Core.Services;

internal sealed record DesktopFileMessage(string Kind, Guid? Offer = null, int? Sequence = null,
    DesktopFileEntry[]? Entries = null, byte[]? Data = null, string? Error = null, bool? Paged = null,
    string? Revision = null, long? Offset = null, byte[]? Digest = null);

public sealed record TransferProgress(long Received, long Total, int Index, int Count, string Path);

// One active worker per job. Never reconstruct a staging path from network data.
public sealed class TransferCheckpoint
{
    internal string? Staging;
    internal string? Revision;
    internal long Received;
    internal long Total;

    public void Reset()
    {
        if (Staging is not null)
        {
            try { Directory.Delete(Staging, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        Staging = Revision = null;
        Received = Total = 0;
    }
}

internal static class DesktopFileTransfer
{
    internal const int ChunkSize = 128 * 1024;
    internal const int MaxEntries = 32_768;
    internal const int ManifestPageSize = 256;
    internal const int MaxRoots = 64;
    internal const long MaxBytes = 1024L * 1024 * 1024 * 1024;
    internal const long LegacyMaxBytes = 2L * 1024 * 1024 * 1024;
    internal static readonly TimeSpan TransferLifetime = TimeSpan.FromHours(24);

    internal sealed record Source(string Path, DesktopFileEntry Entry, DateTime Modified);

    internal static Source[] Roots(IReadOnlyList<string> paths)
    {
        if (paths.Count is 0 or > MaxRoots) throw new IOException("limit");
        var roots = paths.Select(path => ReadSource(path, Path.GetFileName(Path.TrimEndingDirectorySeparator(path)))).ToArray();
        Validate(roots.Select(root => root.Entry).ToArray(), null);
        return roots;
    }

    internal static Source[] Enumerate(Source[] roots, CancellationToken token)
    {
        var result = new List<Source>();
        long total = 0;
        foreach (var root in roots) Add(root);
        Validate(result.Select(source => source.Entry).ToArray(), roots.Select(root => root.Entry).ToArray());
        return result.ToArray();

        void Add(Source source)
        {
            token.ThrowIfCancellationRequested();
            CheckUnchanged(source);
            total += source.Entry.Size;
            if (result.Count >= MaxEntries || total > MaxBytes) throw new IOException("limit");
            result.Add(source);
            if (source.Entry.Directory)
            {
                foreach (var child in Directory.EnumerateFileSystemEntries(source.Path).Order(StringComparer.Ordinal))
                {
                    Add(ReadSource(child, source.Entry.Path + "/" + Path.GetFileName(child)));
                }
            }
        }
    }

    private static Source ReadSource(string path, string relative)
    {
        if (!SafePath(relative)) throw new IOException("name");
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("name");
        var directory = (attributes & FileAttributes.Directory) != 0;
        var info = directory ? (FileSystemInfo)new DirectoryInfo(path) : new FileInfo(path);
        return new Source(path, new DesktopFileEntry(relative, directory, info is FileInfo file ? file.Length : 0),
            info.LastWriteTimeUtc);
    }

    internal static void CheckUnchanged(Source source)
    {
        if (ReadSource(source.Path, source.Entry.Path) != source) throw new IOException("missing");
    }

    internal static void Validate(DesktopFileEntry[] entries, DesktopFileEntry[]? roots)
    {
        var names = new Dictionary<string, DesktopFileEntry>(StringComparer.OrdinalIgnoreCase);
        var top = new List<DesktopFileEntry>();
        long total = 0;
        if (entries.Length is 0 or > MaxEntries) throw new IOException("limit");
        foreach (var entry in entries)
        {
            if (entry is null || !SafePath(entry.Path) || entry.Size < 0
                || (entry.Directory && entry.Size != 0) || !names.TryAdd(entry.Path.Normalize(), entry))
                throw new IOException("name");
            var slash = entry.Path.LastIndexOf('/');
            if (slash < 0) top.Add(entry);
            else if (roots is null || !names.TryGetValue(entry.Path[..slash].Normalize(), out var parent)
                     || !parent.Directory || parent.Path != entry.Path[..slash])
                throw new IOException("name");
            if (entry.Size > MaxBytes - total) throw new IOException("limit");
            total += entry.Size;
        }
        if (top.Count is 0 or > MaxRoots || (roots is not null && !top.SequenceEqual(roots)))
            throw new IOException("name");
    }

    private static bool SafePath(string? path)
    {
        if (path is null || path.Length is < 1 or > 512) return false;
        foreach (var name in path.Split('/'))
        {
            if (name.Length is < 1 or > 160 || name is "." or ".." || name.EndsWith('.') || name.EndsWith(' ')
                || name.Any(c => char.IsControl(c) || "<>:\"\\|?*".Contains(c))) return false;
            var stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
            if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
                || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT"))
                    && "123456789¹²³".Contains(stem[3]))) return false;
        }
        return true;
    }
}
