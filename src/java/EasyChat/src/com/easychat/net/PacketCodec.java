package com.easychat.net;

import com.easychat.util.JsonUtil;

import java.io.*;
import java.nio.ByteBuffer;
import java.nio.charset.StandardCharsets;
import java.security.GeneralSecurityException;
import java.util.Map;

/**
 * Length-prefixed binary framing codec matching the .NET 8 EasyChat wire protocol.
 */
public final class PacketCodec {
    public static final int TYPE_KEY_EXCHANGE = 0;
    public static final int TYPE_HELLO = 1;
    public static final int TYPE_CHAT_MESSAGE = 2;
    public static final int TYPE_TYPING_INDICATOR = 3;
    public static final int TYPE_FILE_OFFER = 4;
    public static final int TYPE_FILE_OFFER_RESPONSE = 5;
    public static final int TYPE_FILE_CHUNK = 6;
    public static final int TYPE_FILE_COMPLETE = 7;
    public static final int TYPE_FILE_CANCEL = 8;
    public static final int TYPE_DISCONNECT = 9;
    public static final int TYPE_PING = 10;
    public static final int TYPE_PONG = 11;

    public static final int MAX_WIRE_PAYLOAD_BYTES = 32 * 1024 * 1024;

    private PacketCodec() {}

    public record DecodedPacket(int type, Map<String, Object> header, byte[] binaryBody) {}

    public static void writeFrame(
            OutputStream out,
            int packetType,
            Map<String, Object> header,
            byte[] binaryBody,
            boolean compress,
            boolean encrypt,
            byte[] key) throws IOException, GeneralSecurityException {

        byte[] jsonBytes = JsonUtil.stringify(header).getBytes(StandardCharsets.UTF_8);
        int bodyLen = binaryBody == null ? 0 : binaryBody.length;

        byte[] inner = new byte[1 + 4 + jsonBytes.length + bodyLen];
        inner[0] = (byte) packetType;
        ByteBuffer.wrap(inner, 1, 4).putInt(jsonBytes.length);
        System.arraycopy(jsonBytes, 0, inner, 5, jsonBytes.length);
        if (bodyLen > 0) {
            System.arraycopy(binaryBody, 0, inner, 5 + jsonBytes.length, bodyLen);
        }

        CryptoCompressionPipeline.PackedFrame packed = CryptoCompressionPipeline.pack(inner, compress, encrypt, key);

        byte[] prefix = new byte[5];
        ByteBuffer.wrap(prefix, 0, 4).putInt(packed.payload().length);
        prefix[4] = (byte) packed.flags();

        out.write(prefix);
        out.write(packed.payload());
        out.flush();
    }

    public static DecodedPacket readFrame(
            InputStream in,
            byte[] key,
            boolean requireEncryption) throws IOException, GeneralSecurityException {

        byte[] prefix = new byte[5];
        if (!readExactOrEof(in, prefix)) {
            return null;
        }

        int payloadLen = ByteBuffer.wrap(prefix, 0, 4).getInt();
        int flags = prefix[4] & 0xFF;

        if (payloadLen <= 0 || payloadLen > MAX_WIRE_PAYLOAD_BYTES) {
            throw new IOException("Invalid wire frame length: " + payloadLen);
        }

        byte[] payload = new byte[payloadLen];
        readExact(in, payload);

        boolean allowPlainHandshake = (key == null) && ((flags & CryptoCompressionPipeline.FLAG_ENCRYPTED) == 0);
        byte[] inner = CryptoCompressionPipeline.unpack(payload, flags, key, requireEncryption && !allowPlainHandshake);

        if (inner.length < 5) {
            throw new IOException("Decoded packet shorter than minimum inner header.");
        }

        int type = inner[0] & 0xFF;
        int jsonLen = ByteBuffer.wrap(inner, 1, 4).getInt();
        if (jsonLen < 0 || 5 + jsonLen > inner.length) {
            throw new IOException("Invalid inner header length: " + jsonLen);
        }

        String json = new String(inner, 5, jsonLen, StandardCharsets.UTF_8);
        Map<String, Object> header = JsonUtil.parseObject(json);
        byte[] body = new byte[inner.length - (5 + jsonLen)];
        if (body.length > 0) {
            System.arraycopy(inner, 5 + jsonLen, body, 0, body.length);
        }

        if (requireEncryption && allowPlainHandshake && type != TYPE_KEY_EXCHANGE) {
            throw new GeneralSecurityException("Rejected unencrypted packet type " + type + " before ECDH key exchange.");
        }

        return new DecodedPacket(type, header, body);
    }

    private static boolean readExactOrEof(InputStream in, byte[] buf) throws IOException {
        int off = 0;
        while (off < buf.length) {
            int read = in.read(buf, off, buf.length - off);
            if (read < 0) {
                if (off == 0) return false;
                throw new EOFException("Connection closed mid-frame.");
            }
            off += read;
        }
        return true;
    }

    private static void readExact(InputStream in, byte[] buf) throws IOException {
        int off = 0;
        while (off < buf.length) {
            int read = in.read(buf, off, buf.length - off);
            if (read < 0) throw new EOFException("Connection closed mid-frame.");
            off += read;
        }
    }
}
