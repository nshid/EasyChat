# Security & Encryption

EasyChat provides **inherent, zero-configuration encryption** on every LAN and Internet connection.

## How Session Encryption Works

1. **Ephemeral Key Exchange (`ECDH P-256`)**: As soon as a TCP connection opens, both peers generate a fresh ephemeral `secp256r1` (`nistP256`) key pair and a 16-byte random salt, and exchange `KeyExchange` packets.
2. **Forward-Secret Key Derivation (`HKDF-SHA256`)**: Both peers derive an identical 256-bit session key bound to the canonical transcript of both public keys and salts. Closing the connection destroys the ephemeral keys in memory (Perfect Forward Secrecy).
3. **Authenticated Encryption (`AES-256-GCM`)**: Every chat message, typing indicator, and file chunk is encrypted with a fresh 96-bit random nonce and verified with a 128-bit GCM authentication tag.
4. **Strict Enforcement**: Whenever **Automatic Encryption** is enabled (default: **On**), EasyChat immediately rejects any unencrypted non-handshake packet.

## Verifying Peer Identity (Session Fingerprint)

Each secured connection logs an 8-character hex fingerprint in the **Logs** tab, for example:

```text
Secured session with 203.0.113.10:10000 using ECDH P-256 + AES-256-GCM (fingerprint: 84EC-42E8).
```

On untrusted networks, you and your friend can compare this short fingerprint over a separate channel (e.g., phone/voice) to confirm there is no active man-in-the-middle.

## File Integrity & Path Safety

- Every transferred file is hashed with **SHA-256** prior to transfer and verified on the receiving end before saving.
- Incoming filenames are sanitized (`Path.GetFileName` + invalid character replacement) so a peer can never write outside the temporary staging directory or your chosen save path.
