using System.Buffers.Binary;
using System.Net.Sockets;
using System.Security.Cryptography;
using SkyPaste.Core.Models;

namespace SkyPaste.Core.Services;

public sealed partial class DesktopClipboardSync
{
    private sealed record OfferedFiles(DesktopFileTransfer.Source[] Roots, HashSet<string> Recipients, DateTimeOffset Expires);
    private volatile bool _filesEnabled;
    private readonly object _offersLock = new();
    private string OffersPath => Path.Combine(Path.GetDirectoryName(_settingsPath)!, "file-offers.json");

    private void RestoreOffers(Session session)
    {
        if (!FilesEnabled || !File.Exists(OffersPath)) return;
        try
        {
            var saved = System.Text.Json.JsonSerializer.Deserialize<Dictionary<Guid, OfferedFiles>>(File.ReadAllBytes(OffersPath));
            if (saved == null) return;
            foreach (var (id, offer) in saved)
            {
                if (offer?.Recipients is null || offer.Roots is not { Length: > 0 } || offer.Expires <= DateTimeOffset.UtcNow)
                    continue;
                offer.Recipients.IntersectWith(_trusted.Keys);
                if (offer.Recipients.Count > 0) session.OfferedFiles[id] = offer;
            }
            PersistOffers(session);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            System.Diagnostics.Trace.TraceWarning("Cannot restore file offers: " + ex.GetType().Name);
        }
    }

    private void PersistOffers(Session? session, string? revoked = null)
    {
        lock (_offersLock)
        {
            if (!ReferenceEquals(_session, session)) return;
            try
            {
                if (!FilesEnabled || !Enabled || session == null)
                {
                    File.Delete(OffersPath);
                    return;
                }
                foreach (var (id, offer) in session.OfferedFiles)
                {
                    var allowed = offer.Recipients.Where(key => key != revoked && _trusted.ContainsKey(key)).ToHashSet();
                    if (allowed.Count == 0 || offer.Expires < DateTimeOffset.UtcNow)
                        session.OfferedFiles.TryRemove(id, out _);
                    else if (allowed.Count != offer.Recipients.Count)
                        session.OfferedFiles[id] = offer with { Recipients = allowed };
                }
                File.WriteAllBytes(OffersPath + ".tmp", System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(session.OfferedFiles));
                File.Move(OffersPath + ".tmp", OffersPath, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning("Cannot persist file offers: " + ex.GetType().Name);
            }
        }
    }
    public bool FilesEnabled => _filesEnabled;
    public bool EnablesFilesOnTrust => !_config.FileSyncPreferenceSet;
    public event Action<Guid, DesktopFileOffer, string, string?>? FileOffered;

    public void SetFilesEnabled(bool enabled)
    {
        var changed = FilesEnabled != enabled;
        _filesEnabled = _config.FilesEnabled = enabled;
        _config.FileSyncPreferenceSet = true;
        if (!enabled)
        {
            _session?.OfferedFiles.Clear();
            PersistOffers(_session);
        }
        SaveConfig();
        if (changed && _session is { } session)
        {
            _ = Task.Run(() => BroadcastAnnouncementAsync(session));
        }
        DevicesChanged?.Invoke();
    }

    public void DiscardReceivedFiles(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0 || Path.GetDirectoryName(paths[0]) is not { } folder) return;
        var root = Path.Combine(Path.GetDirectoryName(_settingsPath)!, "received-files");
        if (!string.Equals(Path.GetDirectoryName(folder), root, StringComparison.OrdinalIgnoreCase)) return;
        try { Directory.Delete(folder, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void CleanReceivedFiles(IReadOnlyList<string> retainedPaths)
    {
        var root = Path.Combine(Path.GetDirectoryName(_settingsPath)!, "received-files");
        if (!Directory.Exists(root)) return;
        _ = Task.Run(() =>
        {
            try
            {
                var retained = retainedPaths.Select(Path.GetDirectoryName).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var retainSince = DateTime.UtcNow.AddDays(-1);
                foreach (var folder in new DirectoryInfo(root).EnumerateDirectories())
                {
                    var name = folder.Name;
                    var managed = name.Length == 65 && name[32] == '-' && Guid.TryParseExact(name[..32], "N", out _)
                                  && Guid.TryParseExact(name[33..], "N", out _)
                                  || name.StartsWith(".partial-", StringComparison.Ordinal) && Guid.TryParseExact(name[9..], "N", out _);
                    if (managed && folder.LastWriteTimeUtc < retainSince && !retained.Contains(folder.FullName)
                        && !folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        folder.Delete(recursive: true);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // A file may still be open in another app. Retry at the next launch.
            }
        });
    }

    public void OfferFiles(IReadOnlyList<string> paths)
    {
        if (!FilesEnabled || _session is not { } session) return;
        var peers = session.Nearby.Where(entry => entry.Value.SupportsFiles && _trusted.ContainsKey(entry.Key)
            && DateTimeOffset.UtcNow - entry.Value.LastSeen <= DiscoveryLifetime).ToArray();
        if (peers.Length == 0 || !session.OfferSlots.Wait(0)) return;
        _ = Task.Run(async () =>
        {
            try
            {
                var roots = DesktopFileTransfer.Roots(paths);
                if (!FilesEnabled || session.Token.IsCancellationRequested) return;
                var copy = FileCopy(Guid.NewGuid(), new("offer", Entries: roots.Select(source => source.Entry).ToArray()));
                foreach (var stale in session.OfferedFiles.Where(entry => entry.Value.Expires < DateTimeOffset.UtcNow))
                    session.OfferedFiles.TryRemove(stale);
                if (session.OfferedFiles.Count >= 256)
                    session.OfferedFiles.TryRemove(session.OfferedFiles.MinBy(entry => entry.Value.Expires));
                session.OfferedFiles[copy.Id] = new(roots, peers.Select(peer => peer.Key).ToHashSet(),
                    DateTimeOffset.UtcNow.AddHours(24));
                PersistOffers(session);
                foreach (var (key, peer) in peers)
                    await SendAsync(session, key, peer.EndPoint, copy).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // Invalid or inaccessible source selections cannot be advertised.
            }
            finally { session.OfferSlots.Release(); }
        });
    }

    public async Task<string[]> ReceiveFilesAsync(Guid offerId, DesktopFileOffer offer, IProgress<double>? progress,
        CancellationToken cancellationToken, TransferCheckpoint? checkpoint = null, IProgress<TransferProgress>? details = null)
    {
        if (!FilesEnabled || !Enabled) throw new IOException("disabled");
        if (_session is not { } session || !_trusted.ContainsKey(offer.PeerKey)
            || !session.Nearby.TryGetValue(offer.PeerKey, out var peer)
            || DateTimeOffset.UtcNow - peer.LastSeen > DiscoveryLifetime
            || !DesktopClipboardProtocol.TryReadPublicKey(offer.PeerKey, out var remote))
            throw new IOException("offline");
        if (!peer.SupportsFiles) throw new IOException("disabled");
        var root = Path.Combine(Path.GetDirectoryName(_settingsPath)!, "received-files");
        var destination = Path.Combine(root, offerId.ToString("N") + "-" + Guid.NewGuid().ToString("N"));
        var state = checkpoint ?? new TransferCheckpoint();
        var request = Guid.NewGuid();
        var expectedSequence = 0;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(session.Token, cancellationToken);
        lifetime.CancelAfter(DesktopFileTransfer.TransferLifetime);
        using var client = new TcpClient(AddressFamily.InterNetwork);
        using var identity = session.CreateIdentity();
        try
        {
            using (var connect = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token))
            {
                connect.CancelAfter(TimeSpan.FromSeconds(8));
                await client.ConnectAsync(peer.EndPoint, connect.Token).ConfigureAwait(false);
            }
            var stream = client.GetStream();
            await WriteFileFrameAsync(stream, identity, session.PublicKey, remote, FileCopy(request, new("request", Offer: offerId, Paged: true, Revision: state.Revision, Offset: state.Received)), lifetime.Token)
                .ConfigureAwait(false);
            var manifest = await NextAsync(stream, 180).ConfigureAwait(false);
            var entries = new List<DesktopFileEntry>();
            while (true)
            {
                if (manifest.Kind is not ("manifest" or "manifest_page") || manifest.Entries is not { Length: > 0 } page
                    || page.Length > DesktopFileTransfer.MaxEntries - entries.Count) throw new IOException("invalid");
                entries.AddRange(page);
                if (manifest.Kind == "manifest") break;
                manifest = await NextAsync(stream).ConfigureAwait(false);
            }
            DesktopFileTransfer.Validate(entries.ToArray(), offer.Entries);
            var total = entries.Sum(entry => entry.Size);
            if (manifest.Revision is null || manifest.Offset == 0) state.Reset();
            if ((manifest.Offset ?? 0) != state.Received || state.Received > total
                || state.Received > 0 && manifest.Revision != state.Revision) throw new IOException("invalid");
            var staging = state.Staging ??= Path.Combine(root, ".partial-" + Guid.NewGuid().ToString("N"));
            state.Revision = manifest.Revision;
            state.Total = total;
            Directory.CreateDirectory(staging);
            if (File.GetAttributes(staging).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("changed");
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(staging))!);
            if (drive.IsReady && total - state.Received > drive.AvailableFreeSpace) throw new IOException("no_space");
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var skip = state.Received;
            var last = Environment.TickCount64 - 1000;
            for (var index = 0; index < entries.Count; index++)
            {
                lifetime.Token.ThrowIfCancellationRequested();
                var entry = entries[index];
                var path = Path.Combine(staging, entry.Path.Replace('/', Path.DirectorySeparatorChar));
                var prefix = Math.Min(skip, entry.Size);
                skip -= prefix;
                void Report(bool initialChunk = false)
                {
                    if (!initialChunk && Environment.TickCount64 - last < 200) return;
                    last = Environment.TickCount64;
                    details?.Report(new(state.Received, total, index + 1, entries.Count, entry.Path));
                    if (total > 0) progress?.Report((double)state.Received / total);
                }
                Report();
                if (Path.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("changed");
                if (entry.Directory)
                {
                    Directory.CreateDirectory(path);
                    continue;
                }
                if (File.Exists(path))
                {
                    if (new FileInfo(path).Length != prefix) throw new IOException("changed");
                    if (prefix == entry.Size) continue;
                }
                else if (prefix != 0) throw new IOException("changed");
                await using var file = new FileStream(path, File.Exists(path) ? FileMode.Open : FileMode.CreateNew,
                    FileAccess.Write, FileShare.None, 65536, useAsync: true);
                file.Position = prefix;
                for (long remaining = entry.Size - prefix; remaining > 0;)
                {
                    var chunk = await NextAsync(stream).ConfigureAwait(false);
                    if (chunk is not { Kind: "chunk", Data: { Length: > 0 and <= DesktopFileTransfer.ChunkSize } bytes }
                        || bytes.Length > remaining) throw new IOException("invalid");
                    await file.WriteAsync(bytes, lifetime.Token).ConfigureAwait(false);
                    remaining -= bytes.Length;
                    digest.AppendData(bytes);
                    state.Received += bytes.Length;
                    Report(state.Received == bytes.Length);
                }
            }
            var done = await NextAsync(stream).ConfigureAwait(false);
            if (done.Kind != "done" || state.Received != total || manifest.Revision != null &&
                (done.Digest is null || !done.Digest.SequenceEqual(digest.GetHashAndReset())))
            {
                state.Reset();
                throw new IOException("invalid");
            }
            lifetime.Token.ThrowIfCancellationRequested();
            Directory.Move(staging, destination);
            state.Staging = null;
            state.Reset();
            details?.Report(new(total, total, entries.Count, entries.Count, ""));
            progress?.Report(1);
            return offer.Entries.Select(entry => Path.Combine(destination, entry.Path)).ToArray();
        }
        finally
        {
            if (checkpoint is null) state.Reset();
        }

        async Task<DesktopFileMessage> NextAsync(NetworkStream stream, int timeoutSeconds = 45)
        {
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            idle.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
            var reply = await ReadFileFrameAsync(stream, identity, session.PublicKey, remote, idle.Token).ConfigureAwait(false);
            if (!FilesEnabled || !_trusted.ContainsKey(offer.PeerKey) || reply?.Id != request
                || reply.File is not { } message || message.Sequence != expectedSequence++)
                throw new IOException("invalid");
            if (message.Kind == "error") throw new IOException(message.Error ?? "missing");
            return message;
        }
    }

    private async Task ServeFilesAsync(Session session, string peer, byte[] remote, DesktopClipboardProtocol.Copy request,
        NetworkStream stream)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach (var old in session.FileRequests.Where(entry => entry.Value < now - 180)) session.FileRequests.TryRemove(old);
        if (session.FileRequests.Count >= 4096 || !session.FileRequests.TryAdd(request.Id, request.SentAt)) return;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
        var paged = request.File?.Paged == true;
        lifetime.CancelAfter(paged ? DesktopFileTransfer.TransferLifetime : TimeSpan.FromMinutes(30));
        using var identity = session.CreateIdentity();
        var sequence = 0;
        try
        {
            if (request.File?.Offer is not { } id || !session.OfferedFiles.TryGetValue(id, out var offer)
                || offer.Expires < DateTimeOffset.UtcNow || !offer.Recipients.Contains(peer)) throw new IOException("missing");
            var sources = DesktopFileTransfer.Enumerate(offer.Roots, lifetime.Token);
            var entries = sources.Select(source => source.Entry).ToArray();
            var offset = request.File.Offset ?? 0;
            var revision = Convert.ToBase64String(SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
                sources.Select(s => new { s.Entry, s.Modified }))));
            if (offset < 0 || offset > entries.Sum(e => e.Size) || offset > 0 && request.File.Revision != revision)
                throw new IOException("changed");
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            if (paged)
            {
                for (var start = 0; start < entries.Length; start += DesktopFileTransfer.ManifestPageSize)
                {
                    var end = Math.Min(start + DesktopFileTransfer.ManifestPageSize, entries.Length);
                    await ReplyAsync(new(end == entries.Length ? "manifest" : "manifest_page", Entries: entries[start..end], Revision: revision, Offset: offset))
                        .ConfigureAwait(false);
                }
            }
            else
            {
                if (entries.Length > 1024 || entries.Sum(entry => entry.Size) > DesktopFileTransfer.LegacyMaxBytes)
                    throw new IOException("limit");
                await ReplyAsync(new("manifest", Entries: entries)).ConfigureAwait(false);
            }
            var buffer = new byte[DesktopFileTransfer.ChunkSize];
            foreach (var source in sources.Where(source => !source.Entry.Directory))
            {
                DesktopFileTransfer.CheckUnchanged(source);
                var skip = Math.Min(offset, source.Entry.Size);
                offset -= skip;
                if (skip == source.Entry.Size) continue;
                await using var file = new FileStream(source.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
                file.Position = skip;
                for (var remaining = source.Entry.Size - skip; remaining > 0;)
                {
                    var length = (int)Math.Min(buffer.Length, remaining);
                    await file.ReadExactlyAsync(buffer.AsMemory(0, length), lifetime.Token).ConfigureAwait(false);
                    digest.AppendData(buffer, 0, length);
                    await ReplyAsync(new("chunk", Data: buffer[..length])).ConfigureAwait(false);
                    remaining -= length;
                }
                DesktopFileTransfer.CheckUnchanged(source);
            }
            foreach (var directory in sources.Where(source => source.Entry.Directory))
                DesktopFileTransfer.CheckUnchanged(directory);
            await ReplyAsync(new("done", Digest: digest.GetHashAndReset())).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            await ReplyAsync(new("error", Error: error.Message is "name" or "limit" or "changed" ? error.Message : "missing")).ConfigureAwait(false);
        }

        async Task ReplyAsync(DesktopFileMessage message)
        {
            if (!FilesEnabled || !_trusted.ContainsKey(peer)) throw new OperationCanceledException();
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            idle.CancelAfter(TimeSpan.FromSeconds(45));
            await WriteFileFrameAsync(stream, identity, session.PublicKey, remote,
                FileCopy(request.Id, message with { Sequence = sequence }), idle.Token).ConfigureAwait(false);
            sequence++;
        }
    }

    private static DesktopClipboardProtocol.Copy FileCopy(Guid id, DesktopFileMessage message) =>
        new(id, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), null, "windows", File: message);

    private static async Task WriteFileFrameAsync(NetworkStream stream, ECDiffieHellman identity, byte[] local, byte[] remote,
        DesktopClipboardProtocol.Copy copy, CancellationToken token)
    {
        var frame = DesktopClipboardProtocol.Encrypt(identity, local, remote, copy);
        if (frame.Length > DesktopClipboardProtocol.MaxTextFrameBytes) throw new IOException("limit");
        var length = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, frame.Length);
        await stream.WriteAsync(length, token).ConfigureAwait(false);
        await stream.WriteAsync(frame, token).ConfigureAwait(false);
    }

    private static async Task<DesktopClipboardProtocol.Copy?> ReadFileFrameAsync(NetworkStream stream, ECDiffieHellman identity,
        byte[] local, byte[] remote, CancellationToken token)
    {
        var prefix = new byte[4];
        await stream.ReadExactlyAsync(prefix, token).ConfigureAwait(false);
        var size = BinaryPrimitives.ReadInt32BigEndian(prefix);
        if (size <= remote.Length || size > DesktopClipboardProtocol.MaxTextFrameBytes) throw new IOException("invalid");
        var frame = new byte[size];
        await stream.ReadExactlyAsync(frame, token).ConfigureAwait(false);
        if (!frame.AsSpan(0, remote.Length).SequenceEqual(remote)) throw new IOException("invalid");
        return DesktopClipboardProtocol.Decrypt(identity, local, frame);
    }
}
