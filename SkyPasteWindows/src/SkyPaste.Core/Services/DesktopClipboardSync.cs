using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using SkyPaste.Core.Models;

namespace SkyPaste.Core.Services;

/// <summary>Discovers nearby desktop apps and exchanges clipboard content with explicitly trusted public keys.</summary>
public sealed partial class DesktopClipboardSync : IDisposable
{
    private const int MaxDiscoveredDevices = 128;
    private static readonly TimeSpan DiscoveryLifetime = TimeSpan.FromSeconds(18);
    private readonly string _settingsPath;
    private readonly int _discoveryPort;
    private readonly IPAddress _bindAddress;
    private readonly SynchronizationContext _ui;
    private readonly Config _config;
    private readonly ConcurrentDictionary<string, string> _trusted;
    private Session? _session;

    public DesktopClipboardSync(string settingsDirectory, SynchronizationContext ui)
        : this(settingsDirectory, ui, DesktopClipboardProtocol.DiscoveryPort, IPAddress.Any)
    {
    }

    internal DesktopClipboardSync(string settingsDirectory, SynchronizationContext ui, int discoveryPort, IPAddress bindAddress)
    {
        _settingsPath = Path.Combine(settingsDirectory, "desktop-sync.json");
        _discoveryPort = discoveryPort;
        _bindAddress = bindAddress;
        _ui = ui;
        try
        {
            _config = File.Exists(_settingsPath)
                ? JsonSerializer.Deserialize<Config>(File.ReadAllBytes(_settingsPath)) ?? new()
                : new();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            _config = new();
        }
        _trusted = new();
        _filesEnabled = _config.FilesEnabled;
        foreach (var (key, name) in _config.Trusted ?? new Dictionary<string, string>())
        {
            if (DesktopClipboardProtocol.TryReadPublicKey(key, out _) && !string.IsNullOrWhiteSpace(name))
            {
                _trusted[key] = name;
            }
        }
        // Keep the settings of devices that were already paired before this preference existed.
        _config.FileSyncPreferenceSet |= FilesEnabled || !_trusted.IsEmpty;
    }

    public bool Enabled => _config.Enabled;
    public bool Running => _session is not null;
    public string? LocalIdentifier => _session is { } session ? DesktopClipboardProtocol.Identifier(session.Key) : null;
    internal int? DiscoveryPort => (_session?.Discovery.Client.LocalEndPoint as IPEndPoint)?.Port;
    internal int? ListeningPort => (_session?.Listener.LocalEndpoint as IPEndPoint)?.Port;
    public event Action? DevicesChanged;
    public event Action<Guid, string, string, string?>? Received;
    public event Action<Guid, byte[], string, string?>? ImageReceived;
    public Func<byte[], bool>? CanDecodeImage { get; set; }

    public sealed record Device(string Key, string Name, bool IsTrusted, bool IsOnline)
    {
        public string Identifier => DesktopClipboardProtocol.Identifier(Key);
    }

    internal bool CanReceiveFilesFrom(string key) =>
        Enabled && FilesEnabled && _trusted.ContainsKey(key)
        && _session?.Nearby.TryGetValue(key, out var peer) == true && peer.SupportsFiles
        && DateTimeOffset.UtcNow - peer.LastSeen <= DiscoveryLifetime;

    public IReadOnlyList<Device> Devices
    {
        get
        {
            var online = _session?.Nearby.ToArray() ?? [];
            var devices = online.ToDictionary(entry => entry.Key,
                entry => new Device(entry.Key, _trusted.GetValueOrDefault(entry.Key) ?? entry.Value.Name,
                    _trusted.ContainsKey(entry.Key), true));
            foreach (var (key, name) in _trusted)
            {
                devices.TryAdd(key, new Device(key, name, true, false));
            }
            return devices.Values.OrderByDescending(device => device.IsTrusted)
                .ThenBy(device => device.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        }
    }

    public void SetEnabled(bool enabled)
    {
        if (_config.Enabled != enabled)
        {
            _config.Enabled = enabled;
            SaveConfig();
        }
        ApplySetting();
    }

    public void ApplySetting()
    {
        if (!Enabled)
        {
            PersistOffers(_session);
            Stop();
        }
        else if (_session is null)
        {
            Start();
        }
        DevicesChanged?.Invoke();
    }

    public void SetTrusted(string key, bool trusted)
    {
        var session = _session;
        var enableFiles = false;
        if (trusted && session?.Nearby.TryGetValue(key, out var peer) == true)
        {
            enableFiles = EnablesFilesOnTrust && !_trusted.ContainsKey(key);
            _trusted[key] = peer.Name;
            if (enableFiles)
            {
                _filesEnabled = _config.FilesEnabled = true;
                _config.FileSyncPreferenceSet = true;
            }
        }
        else if (!trusted)
        {
            _trusted.TryRemove(key, out _);
            PersistOffers(session, key);
        }
        _config.Trusted = _trusted.ToDictionary();
        SaveConfig();
        if (enableFiles && session is not null)
        {
            _ = Task.Run(() => BroadcastAnnouncementAsync(session));
        }
        DevicesChanged?.Invoke();
    }

    public void SendText(string text)
    {
        if (_session is not { } session || !DesktopClipboardProtocol.IsSendableText(text))
        {
            return;
        }
        var copy = new DesktopClipboardProtocol.Copy(Guid.NewGuid(), DateTimeOffset.UtcNow.ToUnixTimeSeconds(), text, "windows");
        foreach (var (key, peer) in session.Nearby)
        {
            if (_trusted.ContainsKey(key) && DateTimeOffset.UtcNow - peer.LastSeen <= DiscoveryLifetime)
            {
                _ = Task.Run(() => SendAsync(session, key, peer.EndPoint, copy));
            }
        }
    }

    public event Action<string>? ImageSkipped;

    public void SendImage(byte[] image)
    {
        if (_session is not { } session) return;
        var recipients = session.Nearby.Where(entry => entry.Value.SupportsImages && _trusted.ContainsKey(entry.Key)
            && DateTimeOffset.UtcNow - entry.Value.LastSeen <= DiscoveryLifetime).Select(e => e.Key).ToArray();
        if (recipients.Length == 0) return;
        if (!DesktopClipboardProtocol.IsSendableImage(image))
        {
            ImageSkipped?.Invoke("sync.imageLimit");
            return;
        }
        lock (session.Images)
        {
            // Include the in-flight item in both limits. Never send queued
            // history to a device trusted after the clipboard event.
            if (session.Images.Count < 8 && session.ImageBytes + image.Length <= 96 * 1024 * 1024)
            {
                session.Images.Enqueue((image, recipients));
                session.ImageBytes += image.Length;
                if (session.Images.Count == 1) _ = Task.Run(() => DrainImagesAsync(session));
                return;
            }
        }
        ImageSkipped?.Invoke("sync.imageQueue");
    }

    private async Task DrainImagesAsync(Session session)
    {
        while (!session.Token.IsCancellationRequested)
        {
            (byte[] image, string[] recipients) entry;
            lock (session.Images)
            {
                if (!session.Images.TryPeek(out entry)) return;
            }
            var copy = new DesktopClipboardProtocol.Copy(Guid.NewGuid(), DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                null, "windows", entry.image);
            foreach (var key in entry.recipients)
            {
                if (session.Nearby.TryGetValue(key, out var peer) && peer.SupportsImages &&
                    DateTimeOffset.UtcNow - peer.LastSeen <= DiscoveryLifetime)
                    await SendAsync(session, key, peer.EndPoint, copy).ConfigureAwait(false);
            }
            lock (session.Images)
            {
                session.Images.Dequeue();
                session.ImageBytes -= entry.image.Length;
                if (session.Images.Count == 0) return;
            }
        }
    }

    private void Start()
    {
        TcpListener? listener = null;
        UdpClient? discovery = null;
        try
        {
            using var identity = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
            if (_config.PrivateKey is { Length: > 0 } saved)
            {
                try
                {
                    identity.ImportECPrivateKey(saved, out _);
                }
                catch (CryptographicException)
                {
                    identity.GenerateKey(ECCurve.NamedCurves.nistP256);
                    _config.PrivateKey = null;
                }
            }
            if (_config.PrivateKey is null or { Length: 0 })
            {
                _config.PrivateKey = identity.ExportECPrivateKey();
                SaveConfig();
            }
            listener = new TcpListener(_bindAddress, 0);
            listener.Start(backlog: 16);
            discovery = new UdpClient(new IPEndPoint(_bindAddress, _discoveryPort))
            {
                EnableBroadcast = _bindAddress.Equals(IPAddress.Any),
            };
            var session = new Session(listener, discovery, _config.PrivateKey!, DesktopClipboardProtocol.PublicKey(identity));
            _session = session;
            RestoreOffers(session);
            _ = ListenForAnnouncementsAsync(session);
            _ = AdvertiseAsync(session);
            _ = AcceptAsync(session);
        }
        catch (Exception error) when (error is SocketException or CryptographicException or ArgumentException)
        {
            listener?.Stop();
            discovery?.Dispose();
        }
    }

    private async Task ListenForAnnouncementsAsync(Session session)
    {
        try
        {
            while (!session.Token.IsCancellationRequested)
            {
                UdpReceiveResult packet;
                try
                {
                    packet = await session.Discovery.ReceiveAsync(session.Token).ConfigureAwait(false);
                }
                catch (SocketException error) when (error.SocketErrorCode is SocketError.ConnectionReset
                    or SocketError.NetworkReset or SocketError.NetworkDown or SocketError.NetworkUnreachable)
                {
                    // Keep discovery active across a transient adapter outage.
                    await Task.Delay(250, session.Token).ConfigureAwait(false);
                    continue;
                }
                if (packet.Buffer.Length > 1024)
                {
                    continue;
                }
                DesktopClipboardProtocol.Announcement? announce;
                try
                {
                    announce = JsonSerializer.Deserialize<DesktopClipboardProtocol.Announcement>(
                        packet.Buffer, DesktopClipboardProtocol.Json);
                }
                catch (JsonException)
                {
                    continue;
                }
                if (announce is not { Version: 1, Port: > 0 and <= 65535, Name.Length: > 0 and <= 80 }
                    || string.IsNullOrWhiteSpace(announce.Name) || announce.Name.Any(char.IsControl)
                    || announce.Key == session.Key || !DesktopClipboardProtocol.TryReadPublicKey(announce.Key, out _))
                {
                    continue;
                }
                session.Nearby.TryGetValue(announce.Key, out var previous);
                if (previous is null && session.Nearby.Count >= MaxDiscoveredDevices)
                {
                    continue;
                }
                var peer = new Peer(announce.Name, new IPEndPoint(packet.RemoteEndPoint.Address, announce.Port),
                    DateTimeOffset.UtcNow, announce.SupportsImages, announce.SupportsFiles);
                session.Nearby[announce.Key] = peer;
                if (previous is null || previous.Name != peer.Name || previous.SupportsFiles != peer.SupportsFiles)
                {
                    Post(session, () => DevicesChanged?.Invoke());
                }
            }
        }
        catch (SocketException)
        {
            ReportSessionFailure(session);
        }
        catch (Exception error) when (error is ObjectDisposedException or OperationCanceledException)
        {
            // Closing or losing the network ends this receive loop.
        }
    }

    private async Task AdvertiseAsync(Session session)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(4));
            do
            {
                await BroadcastAnnouncementAsync(session).ConfigureAwait(false);
                var changed = false;
                var now = DateTimeOffset.UtcNow;
                foreach (var entry in session.Nearby)
                {
                    if (now - entry.Value.LastSeen > DiscoveryLifetime)
                    {
                        changed |= session.Nearby.TryRemove(entry);
                    }
                }
                if (changed)
                {
                    Post(session, () => DevicesChanged?.Invoke());
                }
            } while (await timer.WaitForNextTickAsync(session.Token).ConfigureAwait(false));
        }
        catch (Exception error) when (error is ObjectDisposedException or OperationCanceledException)
        {
        }
    }

    private async Task BroadcastAnnouncementAsync(Session session)
    {
        try
        {
            if (session.Token.IsCancellationRequested
                || session.Listener.LocalEndpoint is not IPEndPoint listener
                || session.Discovery.Client.LocalEndPoint is not IPEndPoint discovery)
            {
                return;
            }
            var host = Environment.MachineName;
            var announcement = new DesktopClipboardProtocol.Announcement(1, session.Key,
                host[..Math.Min(host.Length, 80)], listener.Port, SupportsImages: true, SupportsFiles: FilesEnabled);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(announcement, DesktopClipboardProtocol.Json);
            foreach (var address in _bindAddress.Equals(IPAddress.Any) ? BroadcastAddresses() : [_bindAddress])
            {
                try
                {
                    await session.Discovery.SendAsync(bytes,
                        new IPEndPoint(address, discovery.Port), session.Token).ConfigureAwait(false);
                }
                catch (SocketException)
                {
                    // One interface can be temporarily unavailable.
                }
            }
        }
        catch (Exception error) when (error is ObjectDisposedException or OperationCanceledException)
        {
            // Discovery may stop while the setting is being applied.
        }
    }

    private static IEnumerable<IPAddress> BroadcastAddresses()
    {
        var addresses = new HashSet<IPAddress> { IPAddress.Broadcast };
        try
        {
            foreach (var network in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (network.OperationalStatus != OperationalStatus.Up
                    || network.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }
                foreach (var local in network.GetIPProperties().UnicastAddresses)
                {
                    if (local.Address.AddressFamily == AddressFamily.InterNetwork && local.IPv4Mask is { } mask)
                    {
                        var broadcast = local.Address.GetAddressBytes();
                        var maskBytes = mask.GetAddressBytes();
                        for (var i = 0; i < broadcast.Length; i++)
                        {
                            broadcast[i] |= (byte)~maskBytes[i];
                        }
                        addresses.Add(new IPAddress(broadcast));
                    }
                }
            }
        }
        catch (NetworkInformationException)
        {
            // The default broadcast remains available.
        }
        return addresses;
    }

    private async Task AcceptAsync(Session session)
    {
        try
        {
            while (!session.Token.IsCancellationRequested)
            {
                var socket = await session.Listener.AcceptTcpClientAsync(session.Token).ConfigureAwait(false);
                if (session.ConnectionSlots.Wait(0))
                {
                    _ = ReceiveAsync(session, socket);
                }
                else
                {
                    socket.Dispose();
                }
            }
        }
        catch (SocketException)
        {
            ReportSessionFailure(session);
        }
        catch (Exception error) when (error is ObjectDisposedException or OperationCanceledException)
        {
        }
    }

    private async Task ReceiveAsync(Session session, TcpClient socket)
    {
        using var client = socket;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        var holdsLargeFrameSlot = false;
        try
        {
            var stream = client.GetStream();
            var prefix = new byte[4];
            await stream.ReadExactlyAsync(prefix, deadline.Token).ConfigureAwait(false);
            var size = BinaryPrimitives.ReadInt32BigEndian(prefix);
            if (size <= DesktopClipboardProtocol.PublicKeySize || size > DesktopClipboardProtocol.MaxFrameBytes)
            {
                return;
            }
            var senderKey = new byte[DesktopClipboardProtocol.PublicKeySize];
            await stream.ReadExactlyAsync(senderKey, deadline.Token).ConfigureAwait(false);
            var key = Convert.ToBase64String(senderKey);
            if (!_trusted.ContainsKey(key))
            {
                return;
            }
            if (size > DesktopClipboardProtocol.MaxTextFrameBytes)
            {
                if (!session.LargeFrameSlots.Wait(0))
                {
                    return;
                }
                holdsLargeFrameSlot = true;
                deadline.CancelAfter(TimeSpan.FromSeconds(20));
            }
            var frame = new byte[size];
            senderKey.CopyTo(frame, 0);
            await stream.ReadExactlyAsync(frame.AsMemory(senderKey.Length), deadline.Token).ConfigureAwait(false);
            using var identity = session.CreateIdentity();
            var copy = DesktopClipboardProtocol.Decrypt(identity, session.PublicKey, frame);
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (copy is null || copy.SentAt < now - 180 || copy.SentAt > now + 180
                || (copy.Image is { } photo && CanDecodeImage?.Invoke(photo) == false))
            {
                return;
            }
            if (copy.File is { Kind: "request" })
            {
                if (FilesEnabled && session.FileSlots.Wait(0))
                {
                    try
                    {
                        await ServeFilesAsync(session, key, senderKey, copy, stream).ConfigureAwait(false);
                    }
                    finally
                    {
                        session.FileSlots.Release();
                    }
                }
                else if (FilesEnabled && _trusted.ContainsKey(key))
                {
                    await WriteFileFrameAsync(stream, identity, session.PublicKey, senderKey,
                        FileCopy(copy.Id, new("error", Sequence: 0, Error: "busy")), deadline.Token).ConfigureAwait(false);
                }
                return;
            }
            Post(session, () =>
            {
                foreach (var received in session.RecentCopies.Where(entry => entry.Value < now - 180).ToArray())
                {
                    session.RecentCopies.Remove(received.Key);
                }
                if (session.RecentCopies.Count < 4096 && session.RecentCopies.TryAdd(copy.Id, copy.SentAt)
                    && _trusted.TryGetValue(key, out var name))
                {
                    if (copy.File is { Kind: "offer", Entries: { } entries } && FilesEnabled)
                    {
                        try
                        {
                            DesktopFileTransfer.Validate(entries, null);
                            FileOffered?.Invoke(copy.Id, new DesktopFileOffer(key, entries), name, copy.Platform);
                        }
                        catch (IOException)
                        {
                            // Ignore invalid offers.
                        }
                    }
                    else if (copy.Image is { } image)
                    {
                        ImageReceived?.Invoke(copy.Id, image, name, copy.Platform);
                    }
                    else if (copy.Text is { } text)
                    {
                        Received?.Invoke(copy.Id, text, name, copy.Platform);
                    }
                }
            });
        }
        catch (Exception error) when (error is IOException or SocketException or CryptographicException
            or ArgumentException or JsonException or ObjectDisposedException or OperationCanceledException)
        {
            // Failed authentication, partial reads and expired connections are discarded.
        }
        finally
        {
            if (holdsLargeFrameSlot)
            {
                session.LargeFrameSlots.Release();
            }
            session.ConnectionSlots.Release();
        }
    }

    private async Task SendAsync(Session session, string recipient, IPEndPoint endPoint, DesktopClipboardProtocol.Copy copy)
    {
        if (session.Token.IsCancellationRequested || (copy.File is not null && !FilesEnabled))
        {
            return;
        }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(copy.Image is null ? 5 : 20));
        try
        {
            if (!_trusted.ContainsKey(recipient) || !DesktopClipboardProtocol.TryReadPublicKey(recipient, out var remote))
            {
                return;
            }
            using var identity = session.CreateIdentity();
            var frame = DesktopClipboardProtocol.Encrypt(identity, session.PublicKey, remote, copy);
            using var client = new TcpClient(AddressFamily.InterNetwork);
            await client.ConnectAsync(endPoint, deadline.Token).ConfigureAwait(false);
            var prefix = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(prefix, frame.Length);
            var stream = client.GetStream();
            await stream.WriteAsync(prefix, deadline.Token).ConfigureAwait(false);
            await stream.WriteAsync(frame, deadline.Token).ConfigureAwait(false);
            if (copy.Image != null)
            {
                // Both receivers close the connection after decoding the image.
                client.Client.Shutdown(SocketShutdown.Send);
                await stream.ReadAsync(new byte[1], deadline.Token).ConfigureAwait(false);
            }
        }
        catch (Exception error) when (error is IOException or SocketException or CryptographicException
            or ArgumentException or ObjectDisposedException or OperationCanceledException)
        {
            // The other device may have gone offline since its last announcement.
        }
    }

    private void Post(Session session, Action action) => _ui.Post(_ =>
    {
        if (ReferenceEquals(_session, session))
        {
            action();
        }
    }, null);

    private void ReportSessionFailure(Session session) => Post(session, () =>
    {
        Stop();
        DevicesChanged?.Invoke();
    });

    private void SaveConfig()
    {
        try
        {
            var temporary = _settingsPath + ".tmp";
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(_config));
            File.Move(temporary, _settingsPath, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Keep the current settings in memory if the profile is not writable.
        }
    }

    private void Stop()
    {
        var session = _session;
        _session = null;
        session?.Stop();
    }

    public void Dispose() => Stop();

    private sealed record Peer(string Name, IPEndPoint EndPoint, DateTimeOffset LastSeen, bool SupportsImages, bool SupportsFiles);

    private sealed class Config
    {
        public bool Enabled { get; set; }
        public bool FilesEnabled { get; set; }
        public bool FileSyncPreferenceSet { get; set; }
        public byte[]? PrivateKey { get; set; }
        public Dictionary<string, string>? Trusted { get; set; }
    }

    private sealed class Session
    {
        private readonly CancellationTokenSource _lifetime = new();
        private readonly byte[] _privateKey;

        internal Session(TcpListener listener, UdpClient discovery, byte[] privateKey, byte[] publicKey)
        {
            Listener = listener;
            Discovery = discovery;
            _privateKey = privateKey;
            PublicKey = publicKey;
            Key = Convert.ToBase64String(publicKey);
            Token = _lifetime.Token;
        }

        internal TcpListener Listener { get; }
        internal UdpClient Discovery { get; }
        internal byte[] PublicKey { get; }
        internal string Key { get; }
        internal CancellationToken Token { get; }
        internal ConcurrentDictionary<string, Peer> Nearby { get; } = new();
        internal Dictionary<Guid, long> RecentCopies { get; } = new();
        internal SemaphoreSlim ConnectionSlots { get; } = new(12);
        internal SemaphoreSlim LargeFrameSlots { get; } = new(2);
        internal Queue<(byte[] Image, string[] Recipients)> Images { get; } = new();
        internal long ImageBytes;
        internal SemaphoreSlim FileSlots { get; } = new(2);
        internal SemaphoreSlim OfferSlots { get; } = new(2);
        internal ConcurrentDictionary<Guid, OfferedFiles> OfferedFiles { get; } = new();
        internal ConcurrentDictionary<Guid, long> FileRequests { get; } = new();

        internal ECDiffieHellman CreateIdentity()
        {
            var identity = ECDiffieHellman.Create();
            identity.ImportECPrivateKey(_privateKey, out _);
            return identity;
        }

        internal void Stop()
        {
            _lifetime.Cancel();
            Listener.Stop();
            Discovery.Dispose();
            _lifetime.Dispose();
        }
    }
}
