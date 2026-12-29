# EasyChat Wiki

Welcome to the official **EasyChat** documentation!

**EasyChat** is a lightweight, open-source peer-to-peer chat and drag-and-drop file sharing application with zero cloud accounts, zero third-party servers, and inherent forward-secret encryption.

## Editions

- **Windows Desktop (`.NET 8 WPF`)**: Native Windows 10 & 11 application (`EasyChat.exe`), available as a self-contained single-file download or lightweight runtime-dependent zip.
- **Cross-Platform Java (`EasyChat.jar`)**: Portable Java 17+ Swing application for **Windows, macOS, and Linux**. Both editions share the exact same wire protocol and interoperate seamlessly.

## Documentation Pages

- **[LAN & Internet Setup](LAN-and-Internet-Setup)** — Automatic UDP peer discovery, UPnP port forwarding, router setup, and `easychat://` invite links.
- **[Security & Encryption](Security-and-Encryption)** — How inherent ECDH P-256 + HKDF-SHA256 + AES-256-GCM encryption and session fingerprints work.
- **[File Sharing & Resume](File-Sharing-and-Resume)** — Drag-and-drop transfers, SHA-256 integrity checks, and resuming interrupted transfers.
- **[Cross-Platform Java & CLI](Cross-Platform-Java-and-CLI)** — Running `EasyChat.jar` on macOS/Linux/Windows and portable CLI flags.
