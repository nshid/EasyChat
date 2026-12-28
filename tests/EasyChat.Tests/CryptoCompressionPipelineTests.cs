using System.Security.Cryptography;
using System.Text;
using EasyChat.Networking;
using Xunit;

namespace EasyChat.Tests;

public sealed class CryptoCompressionPipelineTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void PackAndUnpack_RoundTripsPayloadAcrossAllModes(bool compress, bool encrypt)
    {
        var plaintext = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("Hello EasyChat LAN! ", 64)));
        var key = encrypt ? CryptoCompressionPipeline.DeriveKey("WORKGROUP", "SecretPass123!") : null;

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
    public void Unpack_WithWrongPassphrase_ThrowsCryptographicException()
    {
        var plaintext = Encoding.UTF8.GetBytes("Confidential LAN message");
        var senderKey = CryptoCompressionPipeline.DeriveKey("WORKGROUP", "AlphaPass");
        var wrongKey = CryptoCompressionPipeline.DeriveKey("WORKGROUP", "BetaPass");

        var packed = CryptoCompressionPipeline.Pack(plaintext, compress: true, encrypt: true, senderKey, out var flags);

        Assert.ThrowsAny<CryptographicException>(() =>
            CryptoCompressionPipeline.Unpack(packed, flags, wrongKey, requireEncryption: true));
    }

    [Fact]
    public void Unpack_WithTamperedCiphertext_ThrowsCryptographicException()
    {
        var plaintext = Encoding.UTF8.GetBytes("Integrity protected bytes");
        var key = CryptoCompressionPipeline.DeriveKey("OFFICE", "");

        var packed = CryptoCompressionPipeline.Pack(plaintext, compress: false, encrypt: true, key, out var flags);
        packed[^1] ^= 0xFF;

        Assert.ThrowsAny<CryptographicException>(() =>
            CryptoCompressionPipeline.Unpack(packed, flags, key, requireEncryption: true));
    }

    [Fact]
    public void Unpack_RejectsUnencryptedFrameWhenEncryptionRequired()
    {
        var plaintext = Encoding.UTF8.GetBytes("Plaintext message");
        var key = CryptoCompressionPipeline.DeriveKey("WORKGROUP", "");

        var packed = CryptoCompressionPipeline.Pack(plaintext, compress: false, encrypt: false, null, out var flags);

        Assert.Throws<CryptographicException>(() =>
            CryptoCompressionPipeline.Unpack(packed, flags, key, requireEncryption: true));
    }
}
