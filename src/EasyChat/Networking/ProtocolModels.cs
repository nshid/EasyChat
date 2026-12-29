using System.Buffers.Binary;
using System.IO;
using System.Text.Json;

namespace EasyChat.Networking;

public enum PacketType : byte
{
    KeyExchange = 0,
    Hello = 1,
    ChatMessage = 2,
    TypingIndicator = 3,
    FileOffer = 4,
    FileOfferResponse = 5,
    FileChunk = 6,
    FileComplete = 7,
    FileCancel = 8,
    Disconnect = 9,
    Ping = 10,
    Pong = 11
}

public sealed record KeyExchangePayload(
    string PublicKeySpkiBase64,
    string SaltBase64);

public sealed record HelloPayload(
    Guid PeerId,
    string DisplayName,
    string MachineName,
    int ListeningPort,
    string Workgroup);

public sealed record ChatPayload(
    Guid MessageId,
    Guid SenderId,
    string SenderName,
    string Text,
    DateTime TimestampUtc,
    long MessageIndex,
    int RelayCount);

public sealed record TypingPayload(
    Guid SenderId,
    string SenderName,
    bool IsTyping);

public sealed record FileOfferPayload(
    Guid TransferId,
    string FileName,
    long TotalBytes,
    string Sha256Hash,
    Guid SenderId,
    string SenderName);

public sealed record FileOfferResponsePayload(
    Guid TransferId,
    bool Accepted,
    string Reason,
    long ResumeOffset = 0);

public sealed record FileChunkHeader(
    Guid TransferId,
    long Offset,
    int Length);

public sealed record FileCompletePayload(
    Guid TransferId,
    string Sha256Hash);

public sealed record FileCancelPayload(
    Guid TransferId,
    string Reason);

public sealed record DisconnectPayload(
    Guid PeerId,
    string DisplayName);

public sealed record PingPayload(
    long TimestampTicks);

public sealed record DecodedPacket(
    PacketType Type,
    ReadOnlyMemory<byte> HeaderJson,
    ReadOnlyMemory<byte> BinaryBody)
{
    public T DeserializeHeader<T>()
        => JsonSerializer.Deserialize<T>(HeaderJson.Span)
           ?? throw new InvalidDataException($"Unable to deserialize header for packet type {Type}.");
}

/// <summary>
/// Length-prefixed binary framing codec supporting optional GZip compression and AES-256-GCM encryption.
/// Wire format: [4-byte big-endian payloadLength][1-byte FrameFlags][packedPayload].
/// Inner format: [1-byte PacketType][4-byte big-endian headerJsonLength][headerJson UTF-8][binaryBody].
/// </summary>
public static class PacketCodec
{
    public const int MaxWirePayloadBytes = 32 * 1024 * 1024; // 32 MB per frame

    public static byte[] EncodeInner<THeader>(PacketType type, THeader header, ReadOnlySpan<byte> binaryBody = default)
    {
        var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(header);
        var buffer = new byte[1 + 4 + jsonBytes.Length + binaryBody.Length];
        buffer[0] = (byte)type;
        BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(1, 4), jsonBytes.Length);
        jsonBytes.CopyTo(buffer, 5);
        if (!binaryBody.IsEmpty)
        {
            binaryBody.CopyTo(buffer.AsSpan(5 + jsonBytes.Length));
        }

        return buffer;
    }

    public static DecodedPacket DecodeInner(byte[] raw)
    {
        if (raw.Length < 5)
        {
            throw new InvalidDataException("Decoded packet is shorter than minimum inner header size.");
        }

        var type = (PacketType)raw[0];
        var jsonLength = BinaryPrimitives.ReadInt32BigEndian(raw.AsSpan(1, 4));
        if (jsonLength < 0 || 5 + jsonLength > raw.Length)
        {
            throw new InvalidDataException($"Invalid inner header length {jsonLength} for payload size {raw.Length}.");
        }

        var headerMemory = raw.AsMemory(5, jsonLength);
        var bodyMemory = raw.AsMemory(5 + jsonLength);
        return new DecodedPacket(type, headerMemory, bodyMemory);
    }

    public static async Task WriteFrameAsync<THeader>(
        Stream stream,
        PacketType type,
        THeader header,
        ReadOnlyMemory<byte> binaryBody,
        bool compress,
        bool encrypt,
        byte[]? key,
        CancellationToken cancellationToken)
    {
        var inner = EncodeInner(type, header, binaryBody.Span);
        var packed = CryptoCompressionPipeline.Pack(inner, compress, encrypt, key, out var flags);

        var prefix = new byte[5];
        BinaryPrimitives.WriteInt32BigEndian(prefix.AsSpan(0, 4), packed.Length);
        prefix[4] = (byte)flags;

        await stream.WriteAsync(prefix, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(packed, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task<DecodedPacket?> ReadFrameAsync(
        Stream stream,
        byte[]? key,
        bool requireEncryption,
        CancellationToken cancellationToken)
    {
        var prefix = new byte[5];
        var gotPrefix = await ReadExactOrEofAsync(stream, prefix, cancellationToken).ConfigureAwait(false);
        if (!gotPrefix)
        {
            return null;
        }

        var payloadLength = BinaryPrimitives.ReadInt32BigEndian(prefix.AsSpan(0, 4));
        var flags = (FrameFlags)prefix[4];

        if (payloadLength <= 0 || payloadLength > MaxWirePayloadBytes)
        {
            throw new InvalidDataException($"Invalid wire frame length: {payloadLength}.");
        }

        var payload = new byte[payloadLength];
        await stream.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);

        // Allow unencrypted KeyExchange frame ONLY when no session key has been negotiated yet.
        var allowPlainHandshake = key is null && !flags.HasFlag(FrameFlags.Encrypted);
        var inner = CryptoCompressionPipeline.Unpack(payload, flags, key, requireEncryption && !allowPlainHandshake);
        var decoded = DecodeInner(inner);

        if (requireEncryption && allowPlainHandshake && decoded.Type != PacketType.KeyExchange)
        {
            throw new System.Security.Cryptography.CryptographicException(
                $"Rejected unencrypted '{decoded.Type}' packet prior to ECDH key exchange.");
        }

        return decoded;
    }

    private static async Task<bool> ReadExactOrEofAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                if (offset == 0)
                {
                    return false;
                }

                throw new EndOfStreamException("Connection closed mid-frame.");
            }

            offset += read;
        }

        return true;
    }
}
