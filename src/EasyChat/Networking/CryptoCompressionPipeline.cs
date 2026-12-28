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
/// Provides inherent forward-secret ECDH (P-256) key agreement, HKDF-SHA256 session key derivation,
/// authenticated AES-256-GCM encryption, GZip compression, and SHA-256 file integrity hashing.
/// </summary>
public static class CryptoCompressionPipeline
{
    public const int KeySizeBytes = 32;
    public const int NonceSizeBytes = 12;
    public const int TagSizeBytes = 16;
    public const int HandshakeSaltBytes = 16;
    public const int MaxDecompressedFrameBytes = 64 * 1024 * 1024; // 64 MB safety cap per frame

    private static readonly byte[] HkdfInfo = Encoding.UTF8.GetBytes("EasyChat.v1.ECDH.P256.AES256GCM");

    /// <summary>
    /// Creates an ephemeral ECDH P-256 key pair and random handshake salt for a single session.
    /// </summary>
    public static (ECDiffieHellman Ecdh, byte[] PublicKeySpki, byte[] Salt) CreateEphemeralSessionKeyPair()
    {
        var ecdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var spki = ecdh.PublicKey.ExportSubjectPublicKeyInfo();
        var salt = RandomNumberGenerator.GetBytes(HandshakeSaltBytes);
        return (ecdh, spki, salt);
    }

    /// <summary>
    /// Derives a unique, forward-secret 256-bit AES-GCM session key and a short 8-hex-character
    /// verification fingerprint from the local ephemeral ECDH key and remote peer's public key + salt.
    /// Both peers derive the exact same key and fingerprint regardless of connection direction.
    /// </summary>
    public static byte[] DeriveSessionKey(
        ECDiffieHellman localEcdh,
        byte[] localPublicKeySpki,
        byte[] localSalt,
        byte[] remotePublicKeySpki,
        byte[] remoteSalt,
        out string sessionFingerprint)
    {
        ArgumentNullException.ThrowIfNull(localEcdh);
        if (localPublicKeySpki is null || localPublicKeySpki.Length == 0 ||
            remotePublicKeySpki is null || remotePublicKeySpki.Length == 0)
        {
            throw new CryptographicException("Invalid ECDH public key during session handshake.");
        }

        if (localSalt is null || localSalt.Length != HandshakeSaltBytes ||
            remoteSalt is null || remoteSalt.Length != HandshakeSaltBytes)
        {
            throw new CryptographicException("Invalid handshake salt length.");
        }

        using var remoteEcdh = ECDiffieHellman.Create();
        remoteEcdh.ImportSubjectPublicKeyInfo(remotePublicKeySpki, out _);

        var sharedSecret = localEcdh.DeriveRawSecretAgreement(remoteEcdh.PublicKey);

        // Order public keys and salts canonically so both peers compute identical HKDF inputs and fingerprint.
        var localFirst = CompareBytes(localPublicKeySpki, remotePublicKeySpki) <= 0;
        var firstPub = localFirst ? localPublicKeySpki : remotePublicKeySpki;
        var secondPub = localFirst ? remotePublicKeySpki : localPublicKeySpki;
        var firstSalt = localFirst ? localSalt : remoteSalt;
        var secondSalt = localFirst ? remoteSalt : localSalt;

        var combinedSalt = new byte[firstSalt.Length + secondSalt.Length];
        Buffer.BlockCopy(firstSalt, 0, combinedSalt, 0, firstSalt.Length);
        Buffer.BlockCopy(secondSalt, 0, combinedSalt, firstSalt.Length, secondSalt.Length);

        var transcript = new byte[firstPub.Length + secondPub.Length];
        Buffer.BlockCopy(firstPub, 0, transcript, 0, firstPub.Length);
        Buffer.BlockCopy(secondPub, 0, transcript, firstPub.Length, secondPub.Length);
        var transcriptHash = SHA256.HashData(transcript);
        var hex = Convert.ToHexString(transcriptHash);
        sessionFingerprint = $"{hex[..4]}-{hex[4..8]}";

        var info = new byte[HkdfInfo.Length + transcriptHash.Length];
        Buffer.BlockCopy(HkdfInfo, 0, info, 0, HkdfInfo.Length);
        Buffer.BlockCopy(transcriptHash, 0, info, HkdfInfo.Length, transcriptHash.Length);

        try
        {
            return HKDF.DeriveKey(HashAlgorithmName.SHA256, sharedSecret, KeySizeBytes, combinedSalt, info);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(sharedSecret);
        }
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
                throw new ArgumentException("A 32-byte session key is required when encryption is enabled.", nameof(key));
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
            throw new CryptographicException("Incoming packet was unencrypted while session encryption is required.");
        }

        byte[] working = payload.ToArray();

        if (isEncrypted)
        {
            if (key is null || key.Length != KeySizeBytes)
            {
                throw new CryptographicException("Incoming packet is encrypted, but no session key has been negotiated.");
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

    private static int CompareBytes(byte[] a, byte[] b)
    {
        var minLen = Math.Min(a.Length, b.Length);
        for (var i = 0; i < minLen; i++)
        {
            var cmp = a[i].CompareTo(b[i]);
            if (cmp != 0)
            {
                return cmp;
            }
        }

        return a.Length.CompareTo(b.Length);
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
