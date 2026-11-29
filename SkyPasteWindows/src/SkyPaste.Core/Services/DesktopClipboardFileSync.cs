using System.Buffers.Binary;
using System.Net.Sockets;
using System.Security.Cryptography;
using SkyPaste.Core.Models;

namespace SkyPaste.Core.Services;

public sealed partial class DesktopClipboardSync
{
    private sealed record OfferedFiles(DesktopFileTransfer.Source[] Roots, HashSet<string> Recipients, DateTimeOffset Expires);
    private volatile bool _filesEnabled;
    public bool FilesEnabled => _filesEnabled;
    public bool EnablesFilesOnTrust => !_config.FileSyncPreferenceSet;
    public event Action<Guid, DesktopFileOffer, string, string?>? FileOffered;

    public void SetFilesEnabled(bool enabled)
    {
        var changed = FilesEnabled != enabled;
        _filesEnabled = _config.FilesEnabled = enabled;
        _config.FileSyncPreferenceSet = true;
        if (!enabled) _session?.OfferedFiles.Clear();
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
        CancellationToken cancellationToken)
    {
        if (!FilesEnabled || _session is not { } session || !_trusted.ContainsKey(offer.PeerKey)
            || !session.Nearby.TryGetValue(offer.PeerKey, out var peer)
            || DateTimeOffset.UtcNow - peer.LastSeen > DiscoveryLifetime
            || !DesktopClipboardProtocol.TryReadPublicKey(offer.PeerKey, out var remote))
            throw new IOException("offline");
        if (!peer.SupportsFiles) throw new IOException("disabled");
        var root = Path.Combine(Path.GetDirectoryName(_settingsPath)!, "received-files");
        var destination = Path.Combine(root, offerId.ToString("N") + "-" + Guid.NewGuid().ToString("N"));
        var staging = Path.Combine(root, ".partial-" + Guid.NewGuid().ToString("N"));
        var request = Guid.NewGuid();
        var expectedSequence = 0;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(session.Token, cancellationToken);
        lifetime.CancelAfter(TimeSpan.FromMinutes(30));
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
            await WriteFileFrameAsync(stream, identity, session.PublicKey, remote, FileCopy(request, new("request", Offer: offerId)), lifetime.Token)
                .ConfigureAwait(false);
            var manifest = await NextAsync(stream).ConfigureAwait(false);
            if (manifest is not { Kind: "manifest", Entries: { } entries }) throw new IOException("invalid");
            DesktopFileTransfer.Validate(entries, offer.Entries);
            Directory.CreateDirectory(staging);
            var total = entries.Sum(entry => entry.Size);
            long received = 0;
            var reported = 0L;
            foreach (var entry in entries)
            {
                var path = Path.Combine(staging, entry.Path.Replace('/', Path.DirectorySeparatorChar));
                if (entry.Directory)
                {
                    Directory.CreateDirectory(path);
                    continue;
                }
                await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true);
                for (long remaining = entry.Size; remaining > 0;)
                {
                    var chunk = await NextAsync(stream).ConfigureAwait(false);
                    if (chunk is not { Kind: "chunk", Data: { Length: > 0 and <= DesktopFileTransfer.ChunkSize } bytes }
                        || bytes.Length > remaining) throw new IOException("invalid");
                    await file.WriteAsync(bytes, lifetime.Token).ConfigureAwait(false);
                    remaining -= bytes.Length;
                    received += bytes.Length;
                    var percent = received * 100 / total;
                    if (percent != reported && percent < 100)
                    {
                        reported = percent;
                        progress?.Report(percent / 100.0);
                    }
                }
            }
            if ((await NextAsync(stream).ConfigureAwait(false)).Kind != "done") throw new IOException("invalid");
            lifetime.Token.ThrowIfCancellationRequested();
            Directory.Move(staging, destination);
            progress?.Report(1);
            return offer.Entries.Select(entry => Path.Combine(destination, entry.Path)).ToArray();
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }

        async Task<DesktopFileMessage> NextAsync(NetworkStream stream)
        {
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            idle.CancelAfter(TimeSpan.FromSeconds(45));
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
        lifetime.CancelAfter(TimeSpan.FromMinutes(30));
        using var identity = session.CreateIdentity();
        var sequence = 0;
        try
        {
            if (request.File?.Offer is not { } id || !session.OfferedFiles.TryGetValue(id, out var offer)
                || offer.Expires < DateTimeOffset.UtcNow || !offer.Recipients.Contains(peer)) throw new IOException("missing");
            var sources = DesktopFileTransfer.Enumerate(offer.Roots, lifetime.Token);
            await ReplyAsync(new("manifest", Entries: sources.Select(source => source.Entry).ToArray())).ConfigureAwait(false);
            var buffer = new byte[DesktopFileTransfer.ChunkSize];
            foreach (var source in sources.Where(source => !source.Entry.Directory))
            {
                DesktopFileTransfer.CheckUnchanged(source);
                await using var file = new FileStream(source.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
                for (var remaining = source.Entry.Size; remaining > 0;)
                {
                    var length = (int)Math.Min(buffer.Length, remaining);
                    await file.ReadExactlyAsync(buffer.AsMemory(0, length), lifetime.Token).ConfigureAwait(false);
                    await ReplyAsync(new("chunk", Data: buffer[..length])).ConfigureAwait(false);
                    remaining -= length;
                }
                DesktopFileTransfer.CheckUnchanged(source);
            }
            foreach (var directory in sources.Where(source => source.Entry.Directory))
                DesktopFileTransfer.CheckUnchanged(directory);
            await ReplyAsync(new("done")).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            await ReplyAsync(new("error", Error: error.Message is "name" or "limit" ? error.Message : "missing")).ConfigureAwait(false);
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
