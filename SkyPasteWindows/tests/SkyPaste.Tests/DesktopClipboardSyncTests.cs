using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using SkyPaste.Core.Services;
using Xunit;

namespace SkyPaste.Tests;

public sealed class DesktopClipboardSyncTests
{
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
        bytes[^1] ^= 1;
        Assert.Throws<AuthenticationTagMismatchException>(() => DesktopClipboardProtocol.Decrypt(identity, recipient, bytes));
    }

    [Fact]
    public async Task DiscoversPeerAndExchangesTextOnlyWhileTrusted()
    {
        using var profile = new DatabaseFixture();
        using var sync = new DesktopClipboardSync(profile.Directory, new SerialContext(), discoveryPort: 0,
            bindAddress: IPAddress.Loopback);
        Assert.False(sync.Enabled);
        sync.SetEnabled(true);
        Assert.True(sync.Running);
        using var remote = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var remoteKey = DesktopClipboardProtocol.PublicKey(remote);
        var remoteId = Convert.ToBase64String(remoteKey);
        using var remoteListener = new TcpListener(IPAddress.Loopback, 0);
        remoteListener.Start();
        var announcement = new DesktopClipboardProtocol.Announcement(1, remoteId, "Peer",
            ((IPEndPoint)remoteListener.LocalEndpoint).Port);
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
        var imported = new ConcurrentQueue<string>();
        sync.Received += (_, text, _) => imported.Enqueue(text);
        await Upload("Untrusted clipboard text");
        Assert.Empty(imported);

        sync.SetTrusted(remoteId, true);
        Assert.True(Assert.Single(sync.Devices).IsTrusted);
        var receiveId = Guid.NewGuid();
        await Upload("来自另一台电脑", receiveId);
        await Upload("来自另一台电脑", receiveId);
        Assert.Equal("来自另一台电脑", Assert.Single(imported));

        var accept = remoteListener.AcceptTcpClientAsync(token);
        sync.SendText("Copied on Windows");
        using (var client = await accept)
        {
            var stream = client.GetStream();
            byte[] prefix = new byte[4];
            await stream.ReadExactlyAsync(prefix, token);
            var output = new byte[BinaryPrimitives.ReadInt32BigEndian(prefix)];
            await stream.ReadExactlyAsync(output, token);
            Assert.Equal("Copied on Windows", DesktopClipboardProtocol.Decrypt(remote, remoteKey, output)?.Text);
        }

        sync.SetTrusted(remoteId, false);
        await Upload("Clipboard after revocation");
        Assert.Single(imported);
        sync.SetEnabled(false);
        Assert.False(sync.Running);
        Assert.Null(sync.ListeningPort);

        async Task Upload(string text, Guid? id = null)
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, sync.ListeningPort!.Value, token);
            var copy = new DesktopClipboardProtocol.Copy(id ?? Guid.NewGuid(), DateTimeOffset.UtcNow.ToUnixTimeSeconds(), text);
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
}
