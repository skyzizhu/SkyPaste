using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using SkyPaste.Core.Services;
using SkyPaste.Core.Data;
using Xunit;

namespace SkyPaste.Tests;

public sealed class DesktopClipboardSyncTests
{
    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAFElEQVR4nGP4z8DwHwhB4D8INAAAP1MIeVB6J+0AAAAASUVORK5CYII=";
    private const string ImageFixture = "BGsX0fLhLEJH+Lzm5WOkQPJ3A32BLeszoPShOUXYmMKWT+NC4v4af5uO5+tKfA+eFivOM1drMV7Oy7ZAaDe/UfUAAQIDBAUGBwgJCgs6KeUX5ftX7QafW64q5a340GxH6po/PjkOFx1S112RenI2012NB93iTRMsSz5dehysy3rv9/6VrrGKjjvUyJNGpeOAQfs0TLb8LLRn5bfkP8MdthH6Wgaf6Y4ooHRbHaKDwyxwM0SAfNZUzY0LvESe/bYG3+VtlkfsfrnZMrLC9znDxMJN+TE+j18ZCVGY+3atL98fghNmWj35x+q5Eb5oHmBM9Gu97OuywucYKVB09g7MuWuP";
    // OpenSSL-generated fixture, shared with the macOS CryptoKit test.
    private const string FixtureFrame = "BGsX0fLhLEJH+Lzm5WOkQPJ3A32BLeszoPShOUXYmMKWT+NC4v4af5uO5+tKfA+eFivOM1drMV7Oy7ZAaDe/UfUAAQIDBAUGBwgJCgtBcK4ao+NPrlyYC6x95/3jzD5Lt9MmbD4FDgkA0w3ZZSUw316JUty5GhF5UDBTKwqn0U/aoeaeqL+HgjnRzZNGue3WVO8hGuqxu1bJOgUCsBjyMckcWIsA7Ho6iTQwZIhhRbhdLWWqSrkjvq12c/FfztjAu8DLw0US7RTJtw==";

    [Fact]
    public void OpensSharedFixtureAndRejectsTampering()
    {
        using var identity = ECDiffieHellman.Create();
        identity.ImportECPrivateKey(Convert.FromBase64String(
            "MHcCAQEEIAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAACoAoGCCqGSM49AwEHoUQDQgAEfPJ7GI0DT36KUjgDBLUaw8CJaeJ38hs1pgtI/EdmmXgHd1UQ247QQCk9msafdDDbun2t5jzpgimeBLedInhz0Q=="), out _);
        var bytes = Convert.FromBase64String(FixtureFrame);
        var recipient = DesktopClipboardProtocol.PublicKey(identity);
        Assert.Equal("A9F300EB5960", DesktopClipboardProtocol.Identifier(Convert.ToBase64String(recipient)));
        var copy = Assert.IsType<DesktopClipboardProtocol.Copy>(DesktopClipboardProtocol.Decrypt(identity, recipient, bytes));
        Assert.Equal("双向测试 🌤\nMac ↔ Windows", copy.Text);
        Assert.Null(copy.Platform);
        var image = Assert.IsType<DesktopClipboardProtocol.Copy>(DesktopClipboardProtocol.Decrypt(
            identity, recipient, Convert.FromBase64String(ImageFixture)));
        Assert.Equal(Convert.FromBase64String(Png), image.Image);
        Assert.Equal("windows", image.Platform);
        Assert.Null(image.Text);
        bytes[^1] ^= 1;
        Assert.Throws<AuthenticationTagMismatchException>(() => DesktopClipboardProtocol.Decrypt(identity, recipient, bytes));
    }

    [Fact]
    public async Task DiscoversPeerAndExchangesClipboardContentOnlyWhileTrusted()
    {
        using var profile = new DatabaseFixture();
        using var sync = new DesktopClipboardSync(profile.Directory, new SerialContext(), discoveryPort: 0,
            bindAddress: IPAddress.Loopback);
        Assert.False(sync.Enabled);
        Assert.False(sync.FilesEnabled);
        Assert.True(sync.EnablesFilesOnTrust);
        sync.SetEnabled(true);
        Assert.True(sync.Running);
        using var remote = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var remoteKey = DesktopClipboardProtocol.PublicKey(remote);
        var remoteId = Convert.ToBase64String(remoteKey);
        using var remoteListener = new TcpListener(IPAddress.Loopback, 0);
        remoteListener.Start();
        var announcement = new DesktopClipboardProtocol.Announcement(1, remoteId, "Peer",
            ((IPEndPoint)remoteListener.LocalEndpoint).Port, SupportsImages: true);
        var packet = JsonSerializer.SerializeToUtf8Bytes(announcement, DesktopClipboardProtocol.Json);
        using var discovery = new UdpClient();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var token = timeout.Token;
        await discovery.SendAsync(packet, new IPEndPoint(IPAddress.Loopback, sync.DiscoveryPort!.Value), token);
        while (!sync.Devices.Any(device => device.Key == remoteId))
        {
            await Task.Delay(20, token);
        }

        using var local = ECDiffieHellman.Create();
        using (var config = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(profile.Directory, "desktop-sync.json"))))
        {
            local.ImportECPrivateKey(config.RootElement.GetProperty("PrivateKey").GetBytesFromBase64(), out _);
        }
        var localKey = DesktopClipboardProtocol.PublicKey(local);
        var imported = new ConcurrentQueue<(string Text, string? Platform)>();
        var importedImages = new ConcurrentQueue<(byte[] Image, string? Platform)>();
        var png = Convert.FromBase64String(Png);
        sync.Received += (_, text, _, platform) => imported.Enqueue((text, platform));
        sync.ImageReceived += (_, image, _, platform) => importedImages.Enqueue((image, platform));
        await Upload("Untrusted clipboard text");
        await Upload(null, image: png);
        Assert.Empty(imported);
        Assert.Empty(importedImages);

        sync.SetTrusted(remoteId, true);
        Assert.True(Assert.Single(sync.Devices).IsTrusted);
        Assert.True(sync.FilesEnabled);
        Assert.False(sync.EnablesFilesOnTrust);
        sync.SetFilesEnabled(false);
        var receiveId = Guid.NewGuid();
        await Upload("来自另一台电脑", receiveId);
        await Upload("来自另一台电脑", receiveId);
        Assert.Equal(("来自另一台电脑", "mac"), Assert.Single(imported));
        var photoId = Guid.NewGuid();
        await Upload(null, photoId, png);
        await Upload(null, photoId, png);
        var receivedImage = Assert.Single(importedImages);
        Assert.Equal(png, receivedImage.Image);
        Assert.Equal("mac", receivedImage.Platform);

        var sentText = await ReceiveFromWindows(() => sync.SendText("Copied on Windows"));
        Assert.Equal("Copied on Windows", sentText.Text);
        Assert.Equal("windows", sentText.Platform);
        var sentImage = await ReceiveFromWindows(() => sync.SendImage(png));
        Assert.Equal(png, sentImage.Image);
        Assert.Equal("windows", sentImage.Platform);
        Assert.Null(sentImage.Text);

        sync.SetTrusted(remoteId, false);
        await Upload("Clipboard after revocation");
        await Upload(null, image: png);
        Assert.Single(imported);
        Assert.Single(importedImages);
        sync.SetTrusted(remoteId, true);
        Assert.False(sync.FilesEnabled);
        sync.SetEnabled(false);
        Assert.False(sync.Running);
        Assert.Null(sync.ListeningPort);
        using var reopened = new DesktopClipboardSync(profile.Directory, new SerialContext(), discoveryPort: 0,
            bindAddress: IPAddress.Loopback);
        Assert.False(reopened.FilesEnabled);
        Assert.False(reopened.EnablesFilesOnTrust);

        async Task<DesktopClipboardProtocol.Copy> ReceiveFromWindows(Action send)
        {
            var accept = remoteListener.AcceptTcpClientAsync(token);
            send();
            using var client = await accept;
            var stream = client.GetStream();
            byte[] prefix = new byte[4];
            await stream.ReadExactlyAsync(prefix, token);
            var output = new byte[BinaryPrimitives.ReadInt32BigEndian(prefix)];
            await stream.ReadExactlyAsync(output, token);
            return Assert.IsType<DesktopClipboardProtocol.Copy>(DesktopClipboardProtocol.Decrypt(remote, remoteKey, output));
        }

        async Task Upload(string? text, Guid? id = null, byte[]? image = null)
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, sync.ListeningPort!.Value, token);
            var copy = new DesktopClipboardProtocol.Copy(id ?? Guid.NewGuid(), DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                text, "mac", image);
            var frame = DesktopClipboardProtocol.Encrypt(remote, remoteKey, localKey, copy);
            byte[] prefix = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(prefix, frame.Length);
            var stream = client.GetStream();
            await stream.WriteAsync(prefix.Concat(frame).ToArray(), token);
            client.Client.Shutdown(SocketShutdown.Send);
            try
            {
                await stream.ReadAsync(prefix, token);
            }
            catch (IOException error) when (error.InnerException is SocketException)
            {
                // The server can close an untrusted connection before draining the frame.
            }
        }
    }

    private sealed class SerialContext : SynchronizationContext
    {
        private readonly object _gate = new();
        public override void Post(SendOrPostCallback callback, object? state)
        {
            lock (_gate) { callback(state); }
        }
    }

    [Fact]
    public async Task BurstImagesAreSentInOrderAndInvalidImagesReportWhy()
    {
        using var a = new DatabaseFixture();
        using var b = new DatabaseFixture();
        using var sender = new DesktopClipboardSync(a.Directory, new SerialContext(), 0, IPAddress.Loopback);
        using var receiver = new DesktopClipboardSync(b.Directory, new SerialContext(), 0, IPAddress.Loopback);
        sender.SetEnabled(true);
        receiver.SetEnabled(true);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        await Announce(a.Directory, sender, receiver, limit.Token);
        await Announce(b.Directory, receiver, sender, limit.Token);
        var received = new ConcurrentQueue<byte[]>();
        var errors = new List<string>();
        sender.ImageSkipped += errors.Add;
        receiver.ImageReceived += (_, bytes, _, _) => received.Enqueue(bytes);
        sender.SendImage(new byte[DesktopClipboardProtocol.MaxImageBytes + 1]);
        Assert.Equal("sync.imageLimit", Assert.Single(errors));
        var copies = Enumerable.Range(0, 6).Select(i =>
        {
            var png = Convert.FromBase64String(Png);
            // Insert a valid tEXt chunk before IEND to distinguish the images.
            var chunk = new byte[] { 0,0,0,3,116,69,88,116,65,0,(byte)(48 + i),0,0,0,0 };
            uint crc = uint.MaxValue;
            foreach (var value in chunk[4..11])
            {
                crc ^= value;
                for (var bit = 0; bit < 8; bit++)
                    crc = (crc >> 1) ^ ((crc & 1) == 1 ? 0xedb88320U : 0U);
            }
            BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(11), ~crc);
            return png[..^12].Concat(chunk).Concat(png[^12..]).ToArray();
        }).ToArray();
        foreach (var png in copies) sender.SendImage(png);
        while (received.Count < copies.Length) await Task.Delay(10, limit.Token);
        Assert.Equal(copies, received.ToArray());
        Assert.Single(errors);
    }

    [Fact]
    public async Task FileOfferHidesSourcePathAndDownloadsFilesAndEmptyFoldersOnDemand()
    {
        using var senderProfile = new DatabaseFixture();
        using var receiverProfile = new DatabaseFixture();
        using var sender = new DesktopClipboardSync(senderProfile.Directory, new SerialContext(), 0, IPAddress.Loopback);
        using var receiver = new DesktopClipboardSync(receiverProfile.Directory, new SerialContext(), 0, IPAddress.Loopback);
        Assert.False(sender.FilesEnabled);
        sender.SetFilesEnabled(true);
        receiver.SetFilesEnabled(true);
        sender.SetEnabled(true);
        receiver.SetEnabled(true);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await Announce(senderProfile.Directory, sender, receiver, limit.Token);
        var receiverKey = await Announce(receiverProfile.Directory, receiver, sender, limit.Token);

        var directory = Path.Combine(senderProfile.Directory, "test-folder");
        Directory.CreateDirectory(Path.Combine(directory, "empty"));
        var file = Path.Combine(directory, "sample.bin");
        var bytes = RandomNumberGenerator.GetBytes(DesktopFileTransfer.ChunkSize * 2 + 1);
        await File.WriteAllBytesAsync(file, bytes, limit.Token);
        for (var i = 0; i < 1050; i++)
            File.WriteAllBytes(Path.Combine(directory, $"empty-{i}"), []);
        var offered = new TaskCompletionSource<(Guid Id, SkyPaste.Core.Models.DesktopFileOffer Offer)>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        receiver.FileOffered += (id, offer, _, _) => offered.TrySetResult((id, offer));
        sender.OfferFiles([directory]);
        var (id, offer) = await offered.Task.WaitAsync(limit.Token);
        Assert.Equal("test-folder", Assert.Single(offer.Entries).Path);
        Assert.False(Directory.Exists(Path.Combine(receiverProfile.Directory, "received-files")));

        var checkpoint = new TransferCheckpoint();
        using var pause = CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => receiver.ReceiveFilesAsync(
            id, offer, null, pause.Token, checkpoint, new PauseAfterChunk(pause)));
        Assert.Equal(DesktopFileTransfer.ChunkSize, checkpoint.Received);
        Assert.NotNull(checkpoint.Revision);
        // Recreate the receiving queue from disk before asking for the remaining bytes.
        var settings = new AppSettingsService(receiverProfile.Directory);
        var store = new ClipboardStore(new ClipboardDatabase(receiverProfile.HistoryPath),
            new StatisticsDatabase(receiverProfile.StatisticsPath), settings);
        store.AddDesktopFileOffer(id, offer, "Peer", "mac");
        var center = new TransferCenter(receiver, store, receiverProfile.Directory);
        var paused = Assert.Single(center.Jobs);
        paused.Checkpoint = checkpoint;
        center.Stop(paused, true);
        center.Flush();
        var reopened = new TransferCenter(receiver, store, receiverProfile.Directory);
        var restored = Assert.Single(reopened.Jobs);
        Assert.Equal(TransferPhase.Paused, restored.Phase);
        Assert.Equal(checkpoint.Staging, restored.Checkpoint.Staging);
        Assert.Equal(checkpoint.Received, restored.Checkpoint.Received);
        Assert.Equal(bytes.Length, restored.Progress!.Total);
        checkpoint = restored.Checkpoint;
        var paths = await receiver.ReceiveFilesAsync(id, offer, null, limit.Token, checkpoint);
        Assert.Null(checkpoint.Staging);
        var received = Assert.Single(paths);
        Assert.True(Directory.Exists(Path.Combine(received, "empty")));
        Assert.Equal(1051, Directory.EnumerateFiles(received).Count());
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(received, "sample.bin"), limit.Token));
        Assert.Empty(Directory.EnumerateDirectories(Path.GetDirectoryName(received)!, ".partial-*"));

        using var again = CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => receiver.ReceiveFilesAsync(
            id, offer, null, again.Token, checkpoint, new PauseAfterChunk(again)));
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-2));
        var stale = await Assert.ThrowsAsync<IOException>(() =>
            receiver.ReceiveFilesAsync(id, offer, null, limit.Token, checkpoint));
        Assert.Equal("changed", stale.Message);
        checkpoint.Reset();

        Directory.CreateDirectory(Path.Combine(directory, "added-after-copy"));
        var changed = await Assert.ThrowsAsync<IOException>(() => receiver.ReceiveFilesAsync(id, offer, null, limit.Token));
        Assert.Equal("missing", changed.Message);
        sender.SetTrusted(receiverKey, false);
        await Assert.ThrowsAnyAsync<IOException>(() => receiver.ReceiveFilesAsync(id, offer, null, limit.Token));

    }

    private static async Task<string> Announce(string profile, DesktopClipboardSync from, DesktopClipboardSync to, CancellationToken token)
    {
        using var udp = new UdpClient();
        using var identity = ECDiffieHellman.Create();
        using var config = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(profile, "desktop-sync.json")));
        identity.ImportECPrivateKey(config.RootElement.GetProperty("PrivateKey").GetBytesFromBase64(), out _);
        var key = Convert.ToBase64String(DesktopClipboardProtocol.PublicKey(identity));
        var announcement = new DesktopClipboardProtocol.Announcement(1, key, "Peer", from.ListeningPort!.Value,
            SupportsFiles: true, SupportsImages: true);
        await udp.SendAsync(JsonSerializer.SerializeToUtf8Bytes(announcement, DesktopClipboardProtocol.Json),
            new IPEndPoint(IPAddress.Loopback, to.DiscoveryPort!.Value), token);
        while (!to.Devices.Any(device => device.Key == key && device.IsOnline)) await Task.Delay(20, token);
        to.SetTrusted(key, true);
        return key;
    }

    private sealed class PauseAfterChunk(CancellationTokenSource source) : IProgress<TransferProgress>
    {
        public void Report(TransferProgress value)
        {
            if (value.Received > 0) source.Cancel();
        }
    }

    [Fact]
    public async Task RestartRestoresOnlyUnexpiredOffersForOriginalRecipients()
    {
        using var senderProfile = new DatabaseFixture();
        using var receiverProfile = new DatabaseFixture();
        using var sender = new DesktopClipboardSync(senderProfile.Directory, new SerialContext(), 0, IPAddress.Loopback);
        using var receiver = new DesktopClipboardSync(receiverProfile.Directory, new SerialContext(), 0, IPAddress.Loopback);
        sender.SetFilesEnabled(true);
        receiver.SetFilesEnabled(true);
        sender.SetEnabled(true);
        receiver.SetEnabled(true);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var senderKey = await Announce(senderProfile.Directory, sender, receiver, limit.Token);
        var receiverKey = await Announce(receiverProfile.Directory, receiver, sender, limit.Token);
        var file = Path.Combine(senderProfile.Directory, "restart.txt");
        await File.WriteAllTextAsync(file, "transfer test");
        var offered = new TaskCompletionSource<(Guid, SkyPaste.Core.Models.DesktopFileOffer)>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        receiver.FileOffered += (id, offer, _, _) => offered.TrySetResult((id, offer));
        sender.OfferFiles([file]);
        var (id, offer) = await offered.Task.WaitAsync(limit.Token);
        sender.Dispose();
        using var restarted = new DesktopClipboardSync(senderProfile.Directory, new SerialContext(), 0, IPAddress.Loopback);
        restarted.ApplySetting();
        receiver.SetEnabled(false);
        receiver.SetEnabled(true);
        Assert.Equal(senderKey, await Announce(senderProfile.Directory, restarted, receiver, limit.Token));
        await Announce(receiverProfile.Directory, receiver, restarted, limit.Token);
        var paths = await receiver.ReceiveFilesAsync(id, offer, null, limit.Token);
        Assert.Equal("transfer test", await File.ReadAllTextAsync(Assert.Single(paths)));
        restarted.SetTrusted(receiverKey, false);
        restarted.SetTrusted(receiverKey, true);
        var missing = await Assert.ThrowsAsync<IOException>(() => receiver.ReceiveFilesAsync(id, offer, null, limit.Token));
        Assert.Equal("missing", missing.Message);

    }

    [Fact]
    public void TransferExportDoesNotOverwriteAnExistingFile()
    {
        using var profile = new DatabaseFixture();
        var source = Path.Combine(profile.Directory, "report.pdf");
        var dest = Directory.CreateDirectory(Path.Combine(profile.Directory, "out")).FullName;
        var old = Path.Combine(dest, "report.pdf");
        File.WriteAllText(old, "old");
        File.WriteAllText(source, "new");
        var result = Assert.Single(TransferCenter.Export([source], dest));
        Assert.Equal("old", File.ReadAllText(old));
        Assert.Equal("new", File.ReadAllText(result));
        Assert.Equal("report (2).pdf", Path.GetFileName(result));
    }

    [Fact]
    public void ValidatesLargeFilesAndRejectsOverflowingSizes()
    {
        var entry = new SkyPaste.Core.Models.DesktopFileEntry("large.bin", false, 3L * 1024 * 1024 * 1024);
        DesktopFileTransfer.Validate([entry], null);
        var error = Assert.Throws<IOException>(() => DesktopFileTransfer.Validate(
            [entry, new("overflow.bin", false, long.MaxValue)], null));
        Assert.Equal("limit", error.Message);
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData("C:/outside")]
    [InlineData("folder\\outside")]
    [InlineData("aux.txt")]
    [InlineData("bad\u0001.png")]
    public void RejectsNonPortablePaths(string path)
    {
        Assert.Throws<IOException>(() => DesktopFileTransfer.Validate(
            [new SkyPaste.Core.Models.DesktopFileEntry(path, false, 1)], null));
    }

    [Fact]
    public void AllowsEmojiJoinersInPortablePaths() => DesktopFileTransfer.Validate(
        [new("team-\U0001F469\u200D\U0001F4BB.png", false, 1)], null);
}
