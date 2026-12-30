namespace SkyPaste.Core.Services;

public sealed record LibraryStorage(long History, long Statistics, long Cache, long Reclaimable, int Failures)
{
    public static LibraryStorage Inspect(string historyPath, string statisticsPath, string cachePath,
        bool clear = false, int ageHours = 1)
    {
        int failures = 0;
        long Size(string path)
        {
            long size = 0;
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                try
                {
                    var file = new FileInfo(path + suffix);
                    if (file.Exists) size += file.Length;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failures++; }
            }
            return size;
        }

        long total = 0, eligible = 0;
        var cutoff = DateTime.UtcNow.AddHours(-Math.Max(1, ageHours));
        try
        {
            var directory = new DirectoryInfo(cachePath);
            if (directory.Exists && !directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                foreach (var file in directory.EnumerateFiles("*.png", SearchOption.TopDirectoryOnly))
                {
                    // SkyPaste creates only <name>-<32 hex digits>.png files in this folder.
                    var name = Path.GetFileNameWithoutExtension(file.Name);
                    if (name.Length < 34 || name[^33] != '-' || !Guid.TryParseExact(name[^32..], "N", out _)
                        || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                    try
                    {
                        var bytes = file.Length;
                        if (file.LastWriteTimeUtc < cutoff)
                        {
                            if (clear)
                            {
                                try { file.Delete(); continue; }
                                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failures++; }
                            }
                            eligible += bytes;
                        }
                        total += bytes;
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failures++; }
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failures++; }
        return new LibraryStorage(Size(historyPath), Size(statisticsPath), total, eligible, failures);
    }
}
