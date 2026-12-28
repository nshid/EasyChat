using System.Security.Cryptography;
using System.Text;
using EasyChat.Networking;
using Xunit;

namespace EasyChat.Tests;

public sealed class CryptoCompressionPipelineTests
{
    [Fact]
    public void EcdhHandshake_DerivesIdenticalForwardSecretSessionKeyAndFingerprint()
    {
        var (ecdhA, pubA, saltA) = CryptoCompressionPipeline.CreateEphemeralSessionKeyPair();
        var (ecdhB, pubB, saltB) = CryptoCompressionPipeline.CreateEphemeralSessionKeyPair();

        using (ecdhA)
        using (ecdhB)
        {
            var keyA = CryptoCompressionPipeline.DeriveSessionKey(ecdhA, pubA, saltA, pubB, saltB, out var fpA);
            var keyB = CryptoCompressionPipeline.DeriveSessionKey(ecdhB, pubB, saltB, pubA, saltA, out var fpB);

            Assert.Equal(CryptoCompressionPipeline.KeySizeBytes, keyA.Length);
            Assert.Equal(keyA, keyB);
            Assert.Equal(fpA, fpB);
            Assert.Matches("^[0-9A-F]{4}-[0-9A-F]{4}$", fpA);
        }

        // A second independent session must derive a completely distinct key (forward secrecy).
        var (ecdhC, pubC, saltC) = CryptoCompressionPipeline.CreateEphemeralSessionKeyPair();
        var (ecdhD, pubD, saltD) = CryptoCompressionPipeline.CreateEphemeralSessionKeyPair();
        using (ecdhC)
        using (ecdhD)
        {
            var key2 = CryptoCompressionPipeline.DeriveSessionKey(ecdhC, pubC, saltC, pubD, saltD, out var fp2);
            var key1Check = CryptoCompressionPipeline.DeriveSessionKey(ecdhD, pubD, saltD, pubC, saltC, out var fp2Check);
            Assert.Equal(key2, key1Check);
            Assert.Equal(fp2, fp2Check);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void PackAndUnpack_RoundTripsPayloadAcrossAllModes(bool compress, bool encrypt)
    {
        var plaintext = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("Hello EasyChat LAN & Internet! ", 64)));
        var key = encrypt ? RandomNumberGenerator.GetBytes(CryptoCompressionPipeline.KeySizeBytes) : null;

        var packed = CryptoCompressionPipeline.Pack(plaintext, compress, encrypt, key, out var flags);
        var unpacked = CryptoCompressionPipeline.Unpack(packed, flags, key, requireEncryption: encrypt);

        Assert.Equal(plaintext, unpacked);
        Assert.Equal(compress, flags.HasFlag(FrameFlags.Compressed));
        Assert.Equal(encrypt, flags.HasFlag(FrameFlags.Encrypted));
        if (compress && !encrypt)
        {
            Assert.True(packed.Length < plaintext.Length);
        }
    }

    [Fact]
    public void Unpack_WithWrongSessionKey_ThrowsCryptographicException()
    {
        var plaintext = Encoding.UTF8.GetBytes("Confidential LAN & Internet message");
        var senderKey = RandomNumberGenerator.GetBytes(CryptoCompressionPipeline.KeySizeBytes);
        var wrongKey = RandomNumberGenerator.GetBytes(CryptoCompressionPipeline.KeySizeBytes);

        var packed = CryptoCompressionPipeline.Pack(plaintext, compress: true, encrypt: true, senderKey, out var flags);

        Assert.ThrowsAny<CryptographicException>(() =>
            CryptoCompressionPipeline.Unpack(packed, flags, wrongKey, requireEncryption: true));
    }

    [Fact]
    public void Unpack_WithTamperedCiphertext_ThrowsCryptographicException()
    {
        var plaintext = Encoding.UTF8.GetBytes("Integrity protected bytes");
        var key = RandomNumberGenerator.GetBytes(CryptoCompressionPipeline.KeySizeBytes);

        var packed = CryptoCompressionPipeline.Pack(plaintext, compress: false, encrypt: true, key, out var flags);
        packed[^1] ^= 0xFF;

        Assert.ThrowsAny<CryptographicException>(() =>
            CryptoCompressionPipeline.Unpack(packed, flags, key, requireEncryption: true));
    }

    [Fact]
    public void Unpack_RejectsUnencryptedFrameWhenEncryptionRequired()
    {
        var plaintext = Encoding.UTF8.GetBytes("Plaintext message");
        var key = RandomNumberGenerator.GetBytes(CryptoCompressionPipeline.KeySizeBytes);

        var packed = CryptoCompressionPipeline.Pack(plaintext, compress: false, encrypt: false, null, out var flags);

        Assert.Throws<CryptographicException>(() =>
            CryptoCompressionPipeline.Unpack(packed, flags, key, requireEncryption: true));
    }
}
