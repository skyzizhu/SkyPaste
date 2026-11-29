using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SkyPaste.Core.Services;

internal static class DesktopClipboardProtocol
{
    internal const int DiscoveryPort = 46987;
    internal const int MaxTextBytes = 256 * 1024;
    // JSON can expand a single control character to a six-byte escape.
    internal const int MaxTextFrameBytes = 6 * MaxTextBytes + 1024;
    internal const int MaxImageBytes = 24 * 1024 * 1024;
    internal const int MaxFrameBytes = MaxImageBytes + 1024 + 65 + 28;
    internal const int PublicKeySize = 65;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private static readonly byte[] Salt = "SkyPaste desktop clipboard v1"u8.ToArray();
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal sealed record Announcement(int Version, string Key, string Name, int Port, bool SupportsImages = false,
        bool SupportsFiles = false);
    internal sealed record Copy(Guid Id, long SentAt, string? Text, string? Platform = null,
        [property: System.Text.Json.Serialization.JsonIgnore] byte[]? Image = null, DesktopFileMessage? File = null);

    internal static byte[] PublicKey(ECDiffieHellman identity)
    {
        var point = identity.ExportParameters(false).Q;
        return [4, .. point.X!, .. point.Y!];
    }

    internal static bool TryReadPublicKey(string? key, out byte[] publicKey)
    {
        publicKey = new byte[PublicKeySize];
        return key is { Length: 88 } && Convert.TryFromBase64String(key, publicKey, out var written)
            && written == PublicKeySize && publicKey[0] == 4 && Convert.ToBase64String(publicKey) == key;
    }

    internal static string Identifier(string key) =>
        Convert.ToHexString(SHA256.HashData(Convert.FromBase64String(key)))[..12];

    internal static byte[] Encrypt(ECDiffieHellman identity, byte[] sender, byte[] recipient, Copy copy)
    {
        var header = JsonSerializer.SerializeToUtf8Bytes(copy, Json);
        var plain = header;
        if (copy.Image is { } image)
        {
            // A leading zero distinguishes images from legacy JSON text frames. A second zero
            // ends the JSON metadata. The remaining bytes are the original-resolution PNG.
            plain = new byte[image.Length + header.Length + 2];
            header.CopyTo(plain, 1);
            image.CopyTo(plain, header.Length + 2);
        }
        var frame = new byte[PublicKeySize + NonceSize + plain.Length + TagSize];
        sender.CopyTo(frame, 0);
        var nonce = frame.AsSpan(PublicKeySize, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        var key = DeriveKey(identity, recipient, sender, recipient);
        try
        {
            using var cipher = new AesGcm(key, TagSize);
            cipher.Encrypt(nonce, plain, frame.AsSpan(PublicKeySize + NonceSize, plain.Length), frame.AsSpan(^TagSize));
            return frame;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    internal static Copy? Decrypt(ECDiffieHellman identity, byte[] recipient, byte[] frame)
    {
        var payloadSize = frame.Length - PublicKeySize - NonceSize - TagSize;
        if (payloadSize < 1 || frame.Length > MaxFrameBytes || frame[0] != 4)
        {
            return null;
        }
        var sender = frame[..PublicKeySize];
        var key = DeriveKey(identity, sender, sender, recipient);
        var plain = new byte[payloadSize];
        try
        {
            using var cipher = new AesGcm(key, TagSize);
            cipher.Decrypt(frame.AsSpan(PublicKeySize, NonceSize), frame.AsSpan(PublicKeySize + NonceSize, payloadSize),
                frame.AsSpan(^TagSize), plain);
            if (plain[0] == 0)
            {
                var headerLength = plain.AsSpan(1, Math.Min(plain.Length - 1, 1023)).IndexOf((byte)0);
                if (headerLength < 1 || !IsSendableImage(plain.AsSpan(headerLength + 2)))
                {
                    return null;
                }
                var imageCopy = JsonSerializer.Deserialize<Copy>(plain.AsSpan(1, headerLength), Json);
                return imageCopy is { Text: null } && imageCopy.Id != Guid.Empty
                    ? imageCopy with { Image = plain[(headerLength + 2)..] }
                    : null;
            }
            if (frame.Length > MaxTextFrameBytes)
            {
                return null;
            }
            var copy = JsonSerializer.Deserialize<Copy>(plain, Json);
            return copy is not null && copy.Id != Guid.Empty
                && (copy.File is null ? IsSendableText(copy.Text) : copy.Text is null) ? copy : null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    internal static bool IsSendableText(string? text) =>
        !string.IsNullOrWhiteSpace(text) && Encoding.UTF8.GetByteCount(text) <= MaxTextBytes;

    internal static bool IsSendableImage(ReadOnlySpan<byte> png)
    {
        if (png.Length < 45 || png.Length > MaxImageBytes
            || !png[..16].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82 })
            || !png[^12..].SequenceEqual(new byte[] { 0, 0, 0, 0, 73, 69, 78, 68, 174, 66, 96, 130 }))
        {
            return false;
        }
        var width = BinaryPrimitives.ReadUInt32BigEndian(png[16..]);
        var height = BinaryPrimitives.ReadUInt32BigEndian(png[20..]);
        return width is > 0 and <= 16384 && height is > 0 and <= 16384 && (ulong)width * height <= 32 * 1024 * 1024;
    }

    private static byte[] DeriveKey(ECDiffieHellman identity, byte[] peer, byte[] sender, byte[] recipient)
    {
        using var remote = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = peer[1..33], Y = peer[33..65] },
        });
        using var remotePublicKey = remote.PublicKey;
        var secret = identity.DeriveRawSecretAgreement(remotePublicKey);
        try
        {
            return HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 32, Salt, [.. sender, .. recipient]);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }
    }
}
