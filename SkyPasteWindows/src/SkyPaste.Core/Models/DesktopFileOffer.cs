namespace SkyPaste.Core.Models;

public sealed record DesktopFileEntry(string Path, bool Directory, long Size);

public sealed record DesktopFileOffer(string PeerKey, DesktopFileEntry[] Entries);
