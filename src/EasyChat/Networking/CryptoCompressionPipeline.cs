using System.Collections.Concurrent;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace EasyChat.Networking;

[Flags]
public enum FrameFlags : byte
{
    None = 0,
    Compressed = 1 << 0,
    Encrypted = 1 << 1
}

/// <summary>
/// Provides authenticated AES-256-GCM encryption, GZip compression, and SHA-256 integrity hashing.
/// </summary>
public static class CryptoCompressionPipeline
{
    public const int KeySizeBytes = 32;
    public const int NonceSizeBytes = 12;
    public const int TagSizeBytes = 16;
    public const int MaxDecompressedFrameBytes = 64 * 1024 * 1024; // 64 MB safety cap per frame

    private const int Pbkdf2Iterations = 100_000;
    private static readonly ConcurrentDictionary<string, byte[]> DerivedKeyCache = new(StringComparer.Ordinal);

    /// <summary>
    /// Derives a 256-bit AES key from the room workgroup and optional shared passphrase.
    /// </summary>
    public static byte[] DeriveKey(string workgroup, string? passphrase)
    {
        var normalizedGroup = string.IsNullOrWhiteSpace(workgroup)
            ? "WORKGROUP"
            : workgroup.Trim().ToUpperInvariant();

        var secret = string.IsNullOrEmpty(passphrase)
            ? $"EasyChat.RoomKey.v1:{normalizedGroup}"
            : passphrase;

        var cacheKey = $"{normalizedGroup}\u0000{secret}";
        return DerivedKeyCache.GetOrAdd(cacheKey, _ =>
        {
            var salt = Encoding.UTF8.GetBytes($"EasyChat.AES256GCM.Salt.v1:{normalizedGroup}");
            return Rfc2898DeriveBytes.Pbkdf2(
                Encoding.UTF8.GetBytes(secret),
                salt,
                Pbkdf2Iterations,
                HashAlgorithmName.SHA256,
                KeySizeBytes);
        });
    }

    public static byte[] Pack(
        ReadOnlySpan<byte> plaintext,
        bool compress,
        bool encrypt,
        byte[]? key,
        out FrameFlags flags)
    {
        flags = FrameFlags.None;
        byte[] working = plaintext.ToArray();

        if (compress)
        {
            flags |= FrameFlags.Compressed;
            working = CompressGZip(working);
        }

        if (encrypt)
        {
            if (key is null || key.Length != KeySizeBytes)
            {
                throw new ArgumentException("A 32-byte key is required when encryption is enabled.", nameof(key));
            }

            flags |= FrameFlags.Encrypted;
            working = EncryptAesGcm(working, key, (byte)flags);
        }

        return working;
    }

    public static byte[] Unpack(
        ReadOnlySpan<byte> payload,
        FrameFlags flags,
        byte[]? key,
        bool requireEncryption)
    {
        var isEncrypted = flags.HasFlag(FrameFlags.Encrypted);
        if (requireEncryption && !isEncrypted)
        {
            throw new CryptographicException("Incoming packet was unencrypted while local encryption is enabled.");
        }

        byte[] working = payload.ToArray();

        if (isEncrypted)
        {
            if (key is null || key.Length != KeySizeBytes)
            {
                throw new CryptographicException("Incoming packet is encrypted, but encryption is disabled or no key is configured.");
            }

            working = DecryptAesGcm(working, key, (byte)flags);
        }

        if (flags.HasFlag(FrameFlags.Compressed))
        {
            working = DecompressGZip(working);
        }

        return working;
    }

    public static async Task<string> ComputeFileSha256Async(string filePath, CancellationToken cancellationToken = default)
    {
        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static byte[] CompressGZip(byte[] data)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true))
        {
            gzip.Write(data, 0, data.Length);
        }

        return output.ToArray();
    }

    private static byte[] DecompressGZip(byte[] compressed)
    {
        using var input = new MemoryStream(compressed);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();

        var buffer = new byte[16 * 1024];
        var total = 0;
        int read;
        while ((read = gzip.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (total > MaxDecompressedFrameBytes)
            {
                throw new InvalidDataException($"Decompressed frame exceeds safety limit of {MaxDecompressedFrameBytes} bytes.");
            }

            output.Write(buffer, 0, read);
        }

        return output.ToArray();
    }

    private static byte[] EncryptAesGcm(byte[] plaintext, byte[] key, byte aadByte)
    {
        var output = new byte[NonceSizeBytes + TagSizeBytes + plaintext.Length];
        var nonce = output.AsSpan(0, NonceSizeBytes);
        var tag = output.AsSpan(NonceSizeBytes, TagSizeBytes);
        var ciphertext = output.AsSpan(NonceSizeBytes + TagSizeBytes, plaintext.Length);

        RandomNumberGenerator.Fill(nonce);
        ReadOnlySpan<byte> aad = [aadByte];

        using var aes = new AesGcm(key, TagSizeBytes);
        aes.Encrypt(nonce, plaintext, ciphertext, tag, aad);
        return output;
    }

    private static byte[] DecryptAesGcm(byte[] encrypted, byte[] key, byte aadByte)
    {
        if (encrypted.Length < NonceSizeBytes + TagSizeBytes)
        {
            throw new CryptographicException("Encrypted payload is truncated or malformed.");
        }

        var span = encrypted.AsSpan();
        var nonce = span[..NonceSizeBytes];
        var tag = span.Slice(NonceSizeBytes, TagSizeBytes);
        var ciphertext = span[(NonceSizeBytes + TagSizeBytes)..];
        var plaintext = new byte[ciphertext.Length];
        ReadOnlySpan<byte> aad = [aadByte];

        using var aes = new AesGcm(key, TagSizeBytes);
        aes.Decrypt(nonce, ciphertext, tag, plaintext, aad);
        return plaintext;
    }
}
