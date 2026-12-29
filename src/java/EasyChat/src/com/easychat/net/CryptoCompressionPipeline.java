package com.easychat.net;

import javax.crypto.Cipher;
import javax.crypto.KeyAgreement;
import javax.crypto.Mac;
import javax.crypto.spec.GCMParameterSpec;
import javax.crypto.spec.SecretKeySpec;
import java.io.*;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.security.*;
import java.security.spec.ECGenParameterSpec;
import java.security.spec.X509EncodedKeySpec;
import java.util.Arrays;
import java.util.HexFormat;
import java.util.zip.GZIPInputStream;
import java.util.zip.GZIPOutputStream;

/**
 * Inherent forward-secret ECDH P-256 + HKDF-SHA256 + AES-256-GCM + GZip pipeline.
 * Wire-compatible with the .NET 8 Windows EasyChat client.
 */
public final class CryptoCompressionPipeline {
    public static final int KEY_SIZE_BYTES = 32;
    public static final int NONCE_SIZE_BYTES = 12;
    public static final int TAG_SIZE_BYTES = 16;
    public static final int HANDSHAKE_SALT_BYTES = 16;
    public static final int FLAG_COMPRESSED = 1 << 0;
    public static final int FLAG_ENCRYPTED = 1 << 1;
    public static final int MAX_DECOMPRESSED_BYTES = 64 * 1024 * 1024;

    private static final byte[] HKDF_INFO = "EasyChat.v1.ECDH.P256.AES256GCM".getBytes(StandardCharsets.UTF_8);
    private static final SecureRandom RANDOM = new SecureRandom();

    private CryptoCompressionPipeline() {}

    public record EphemeralKeyPair(KeyPair keyPair, byte[] publicKeySpki, byte[] salt) {}

    public record DerivedSession(byte[] key, String fingerprint) {}

    public record PackedFrame(byte[] payload, int flags) {}

    public static EphemeralKeyPair createEphemeralSessionKeyPair() throws GeneralSecurityException {
        KeyPairGenerator kpg = KeyPairGenerator.getInstance("EC");
        kpg.initialize(new ECGenParameterSpec("secp256r1"), RANDOM);
        KeyPair kp = kpg.generateKeyPair();
        byte[] spki = kp.getPublic().getEncoded();
        byte[] salt = new byte[HANDSHAKE_SALT_BYTES];
        RANDOM.nextBytes(salt);
        return new EphemeralKeyPair(kp, spki, salt);
    }

    public static DerivedSession deriveSessionKey(
            KeyPair localKeyPair,
            byte[] localPubSpki,
            byte[] localSalt,
            byte[] remotePubSpki,
            byte[] remoteSalt) throws GeneralSecurityException {

        KeyFactory kf = KeyFactory.getInstance("EC");
        PublicKey remotePub = kf.generatePublic(new X509EncodedKeySpec(remotePubSpki));

        KeyAgreement ka = KeyAgreement.getInstance("ECDH");
        ka.init(localKeyPair.getPrivate());
        ka.doPhase(remotePub, true);
        byte[] sharedSecret = ka.generateSecret();

        boolean localFirst = compareUnsigned(localPubSpki, remotePubSpki) <= 0;
        byte[] firstPub = localFirst ? localPubSpki : remotePubSpki;
        byte[] secondPub = localFirst ? remotePubSpki : localPubSpki;
        byte[] firstSalt = localFirst ? localSalt : remoteSalt;
        byte[] secondSalt = localFirst ? remoteSalt : localSalt;

        byte[] combinedSalt = new byte[firstSalt.length + secondSalt.length];
        System.arraycopy(firstSalt, 0, combinedSalt, 0, firstSalt.length);
        System.arraycopy(secondSalt, 0, combinedSalt, firstSalt.length, secondSalt.length);

        MessageDigest sha256 = MessageDigest.getInstance("SHA-256");
        sha256.update(firstPub);
        sha256.update(secondPub);
        byte[] transcriptHash = sha256.digest();

        String hex = HexFormat.of().withUpperCase().formatHex(transcriptHash);
        String fingerprint = hex.substring(0, 4) + "-" + hex.substring(4, 8);

        byte[] info = new byte[HKDF_INFO.length + transcriptHash.length];
        System.arraycopy(HKDF_INFO, 0, info, 0, HKDF_INFO.length);
        System.arraycopy(transcriptHash, 0, info, HKDF_INFO.length, transcriptHash.length);

        try {
            byte[] key = hkdfSha256(sharedSecret, combinedSalt, info, KEY_SIZE_BYTES);
            return new DerivedSession(key, fingerprint);
        } finally {
            Arrays.fill(sharedSecret, (byte) 0);
        }
    }

    public static PackedFrame pack(byte[] plaintext, boolean compress, boolean encrypt, byte[] key)
            throws GeneralSecurityException, IOException {
        int flags = 0;
        byte[] working = plaintext;

        if (compress) {
            flags |= FLAG_COMPRESSED;
            working = compressGzip(working);
        }

        if (encrypt) {
            if (key == null || key.length != KEY_SIZE_BYTES) {
                throw new GeneralSecurityException("A 32-byte session key is required when encryption is enabled.");
            }
            flags |= FLAG_ENCRYPTED;
            working = encryptAesGcm(working, key, (byte) flags);
        }

        return new PackedFrame(working, flags);
    }

    public static byte[] unpack(byte[] payload, int flags, byte[] key, boolean requireEncryption)
            throws GeneralSecurityException, IOException {
        boolean isEncrypted = (flags & FLAG_ENCRYPTED) != 0;
        if (requireEncryption && !isEncrypted) {
            throw new GeneralSecurityException("Incoming packet was unencrypted while session encryption is required.");
        }

        byte[] working = payload;
        if (isEncrypted) {
            if (key == null || key.length != KEY_SIZE_BYTES) {
                throw new GeneralSecurityException("Incoming packet is encrypted, but no session key has been negotiated.");
            }
            working = decryptAesGcm(working, key, (byte) flags);
        }

        if ((flags & FLAG_COMPRESSED) != 0) {
            working = decompressGzip(working);
        }

        return working;
    }

    public static String computeFileSha256(Path filePath) throws IOException, GeneralSecurityException {
        MessageDigest digest = MessageDigest.getInstance("SHA-256");
        try (InputStream is = Files.newInputStream(filePath)) {
            byte[] buf = new byte[64 * 1024];
            int read;
            while ((read = is.read(buf)) > 0) {
                digest.update(buf, 0, read);
            }
        }
        return HexFormat.of().formatHex(digest.digest());
    }

    private static byte[] encryptAesGcm(byte[] plaintext, byte[] key, byte aadByte) throws GeneralSecurityException {
        byte[] nonce = new byte[NONCE_SIZE_BYTES];
        RANDOM.nextBytes(nonce);

        Cipher cipher = Cipher.getInstance("AES/GCM/NoPadding");
        cipher.init(Cipher.ENCRYPT_MODE, new SecretKeySpec(key, "AES"), new GCMParameterSpec(TAG_SIZE_BYTES * 8, nonce));
        cipher.updateAAD(new byte[]{aadByte});
        byte[] cipherPlusTag = cipher.doFinal(plaintext);

        int ctLen = cipherPlusTag.length - TAG_SIZE_BYTES;
        byte[] output = new byte[NONCE_SIZE_BYTES + TAG_SIZE_BYTES + ctLen];
        System.arraycopy(nonce, 0, output, 0, NONCE_SIZE_BYTES);
        // .NET AesGcm wire layout: [nonce (12)][tag (16)][ciphertext]
        System.arraycopy(cipherPlusTag, ctLen, output, NONCE_SIZE_BYTES, TAG_SIZE_BYTES);
        System.arraycopy(cipherPlusTag, 0, output, NONCE_SIZE_BYTES + TAG_SIZE_BYTES, ctLen);
        return output;
    }

    private static byte[] decryptAesGcm(byte[] encrypted, byte[] key, byte aadByte) throws GeneralSecurityException {
        if (encrypted.length < NONCE_SIZE_BYTES + TAG_SIZE_BYTES) {
            throw new GeneralSecurityException("Encrypted payload is truncated.");
        }

        byte[] nonce = Arrays.copyOfRange(encrypted, 0, NONCE_SIZE_BYTES);
        int ctLen = encrypted.length - NONCE_SIZE_BYTES - TAG_SIZE_BYTES;
        byte[] cipherPlusTag = new byte[ctLen + TAG_SIZE_BYTES];
        System.arraycopy(encrypted, NONCE_SIZE_BYTES + TAG_SIZE_BYTES, cipherPlusTag, 0, ctLen);
        System.arraycopy(encrypted, NONCE_SIZE_BYTES, cipherPlusTag, ctLen, TAG_SIZE_BYTES);

        Cipher cipher = Cipher.getInstance("AES/GCM/NoPadding");
        cipher.init(Cipher.DECRYPT_MODE, new SecretKeySpec(key, "AES"), new GCMParameterSpec(TAG_SIZE_BYTES * 8, nonce));
        cipher.updateAAD(new byte[]{aadByte});
        return cipher.doFinal(cipherPlusTag);
    }

    private static byte[] hkdfSha256(byte[] ikm, byte[] salt, byte[] info, int length) throws GeneralSecurityException {
        Mac mac = Mac.getInstance("HmacSHA256");
        mac.init(new SecretKeySpec(salt, "HmacSHA256"));
        byte[] prk = mac.doFinal(ikm);

        byte[] okm = new byte[length];
        byte[] t = new byte[0];
        int offset = 0;
        byte counter = 1;
        while (offset < length) {
            mac.init(new SecretKeySpec(prk, "HmacSHA256"));
            mac.update(t);
            mac.update(info);
            mac.update(counter++);
            t = mac.doFinal();
            int copy = Math.min(t.length, length - offset);
            System.arraycopy(t, 0, okm, offset, copy);
            offset += copy;
        }
        Arrays.fill(prk, (byte) 0);
        return okm;
    }

    private static byte[] compressGzip(byte[] data) throws IOException {
        ByteArrayOutputStream baos = new ByteArrayOutputStream();
        try (GZIPOutputStream gzip = new GZIPOutputStream(baos)) {
            gzip.write(data);
        }
        return baos.toByteArray();
    }

    private static byte[] decompressGzip(byte[] compressed) throws IOException {
        try (GZIPInputStream gzip = new GZIPInputStream(new ByteArrayInputStream(compressed));
             ByteArrayOutputStream out = new ByteArrayOutputStream()) {
            byte[] buf = new byte[16 * 1024];
            int total = 0;
            int read;
            while ((read = gzip.read(buf)) > 0) {
                total += read;
                if (total > MAX_DECOMPRESSED_BYTES) {
                    throw new IOException("Decompressed frame exceeds safety limit.");
                }
                out.write(buf, 0, read);
            }
            return out.toByteArray();
        }
    }

    private static int compareUnsigned(byte[] a, byte[] b) {
        int min = Math.min(a.length, b.length);
        for (int i = 0; i < min; i++) {
            int cmp = Integer.compare(a[i] & 0xFF, b[i] & 0xFF);
            if (cmp != 0) return cmp;
        }
        return Integer.compare(a.length, b.length);
    }
}
