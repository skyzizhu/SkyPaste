using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SkyPaste.Core.Services;

internal static class DesktopClipboardProtocol
{
    internal const int DiscoveryPort = 46987;
    internal const int MaxTextBytes = 256 * 1024;
    // JSON can expand a single control character to a six-byte escape.
    internal const int MaxFrameBytes = 6 * MaxTextBytes + 1024;
    internal const int PublicKeySize = 65;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private static readonly byte[] Salt = "SkyPaste desktop clipboard v1"u8.ToArray();
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal sealed record Announcement(int Version, string Key, string Name, int Port);
    internal sealed record Copy(Guid Id, long SentAt, string Text);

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
        var plain = JsonSerializer.SerializeToUtf8Bytes(copy, Json);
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
        if (payloadSize < 1 || frame[0] != 4)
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
            var copy = JsonSerializer.Deserialize<Copy>(plain, Json);
            return copy is not null && copy.Id != Guid.Empty && IsSendableText(copy.Text) ? copy : null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    internal static bool IsSendableText(string? text) =>
        !string.IsNullOrWhiteSpace(text) && Encoding.UTF8.GetByteCount(text) <= MaxTextBytes;

    private static byte[] DeriveKey(ECDiffieHellman identity, byte[] peer, byte[] sender, byte[] recipient)
    {
        using var remote = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = peer[1..33], Y = peer[33..65] },
        });
        var secret = identity.DeriveRawSecretAgreement(remote.PublicKey);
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
