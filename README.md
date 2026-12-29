<p align="center">
  <img src="docs/screenshots/hero-banner.png" alt="EasyChat v1.0 — Encrypted LAN &amp; Internet Chat and File Sharing" width="100%" />
</p>

<p align="center">
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-blue.svg" alt="License: MIT" /></a>
  <a href="https://dotnet.microsoft.com/"><img src="https://img.shields.io/badge/.NET-8.0%20WPF-512BD4.svg" alt=".NET 8 WPF" /></a>
  <a href="https://adoptium.net/"><img src="https://img.shields.io/badge/Java-17%2B%20JAR-ED8B00.svg" alt="Java 17+ Cross-Platform JAR" /></a>
  <a href="#download--install"><img src="https://img.shields.io/badge/Platform-Windows%20%7C%20macOS%20%7C%20Linux-0078D6.svg" alt="Windows, macOS & Linux" /></a>
  <a href="https://easychatapp.weebly.com"><img src="https://img.shields.io/badge/Website-easychatapp.weebly.com-2563EB.svg" alt="Website" /></a>
</p>

**EasyChat** is a fast, lightweight, open-source peer-to-peer chat and drag-and-drop file sharing desktop app. It works seamlessly on **local networks (LAN)** with automatic UDP peer discovery and **over the Internet** via built-in UPnP router port forwarding, DDNS/hostname support, and shareable `easychat://` invite links—with zero cloud accounts or third-party servers.

Available as both a native **Windows `.NET 8 WPF`** app (`EasyChat.exe`) and a portable **Java 17+ Swing JAR** (`EasyChat.jar`) for **Windows, macOS, and Linux**—both editions share the exact same wire protocol and interoperate seamlessly.

---

## Features

- **LAN & Internet Peer-to-Peer Messaging**:
  - **Local Networks (LAN)**: Built-in UDP broadcast discovery automatically finds peers in the same Workgroup/Room on Windows, macOS, and Linux.
  - **Over the Internet**: Built-in **UPnP IGD** automatic router port forwarding, custom **Public Hostname / DDNS** support, shareable **`easychat://` invite links** (copy & paste to connect), multi-hop peer relay, and NAT TCP/Ping keep-alive heartbeats.
- **Inherent Forward-Secret Encryption & Compression**: Every LAN and Internet connection automatically performs an ephemeral **ECDH (P-256)** key exchange + **HKDF-SHA256** key derivation and encrypts all chat messages and file chunks with **AES-256-GCM**—no manual passphrases required. Unencrypted packets are automatically rejected whenever encryption is enabled. **GZip** compression is also applied uniformly.
- **Drag-and-Drop & Picker File Sharing**: Drop single or multiple files directly onto the chat window (or click **Send File**), with live progress bars, accept/decline confirmation, mid-transfer cancellation, **SHA-256** integrity verification, and optional auto-save to your configured Downloads folder.
- **Rich Chat UX**: Clickable HTTP/HTTPS links, message timestamps, typing indicators, live chat search, and multi-hop message relay.
- **Persistent Searchable History & Diagnostics**: Stores sent and received messages locally with keyword filtering, single-item delete, `.txt` export, and a dedicated timestamped **Logs** tab.
- **Modern Vector UI & Themes**: High-resolution vector icon and branding, Light & Dark Mode themes, notification chime with Mute/Unmute toggle, and desktop toast notifications when minimized.
- **Zero External Binary Dependencies**: Written purely in standard `.NET 8 WPF` and standard `JDK 17+` Swing/AWT (`java.net`, `javax.crypto`).

---

## Download & Install

Download the latest official release from [GitHub Releases](https://github.com/nshid/EasyChat/releases):

- **`EasyChat-v1.0.0-win-x64-standalone.zip`** *(Recommended for Windows)* — Single-file self-contained Windows x64 executable. Extract and run `EasyChat.exe` immediately with no extra runtime install.
- **`EasyChat-v1.0.0-win-x64-net8.zip`** *(Windows)* — Lightweight package (~375 KB) for systems that already have the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/8.0) installed.
- **`EasyChat-v1.0.0-crossplatform.jar`** *(Windows, macOS & Linux)* — Portable single-file runnable JAR (~128 KB) requiring only Java 17+:
  ```bash
  java -jar EasyChat-v1.0.0-crossplatform.jar
  ```
- **`v0.1.0-beta`** *(Pre-release archive)* — Original April 2015 Beta 0.1 executable preserved for historical reference.

---

## Quick Start

### On a Local Network (LAN)
1. Launch **EasyChat** (`EasyChat.exe` on Windows, or `java -jar EasyChat.jar` on Windows/macOS/Linux) on two or more computers on the same network.
2. Open **Settings** to set your **Display Name**, **Workgroup / Room**, and **Downloads Folder**, then click **Save Settings**.
3. Discovered peers appear automatically in the top dropdown—select a peer (or click **Refresh**) and start chatting or dropping files onto the chat window.

### Over the Internet
1. Ensure **Enable Internet access (UPnP auto port-forward)** and **Automatic Encryption (ECDH P-256 + AES-256-GCM)** are enabled in **Settings** (both are enabled by default—zero passphrases needed!).
2. Click **Internet / IP** in the top bar and click **Copy Internet Invite** to copy your `easychat://<host>:<port>?group=<ROOM>` invite link. *(If your router has UPnP disabled, forward TCP port `10000` to your PC or enter your DDNS hostname in **Public Hostname / DDNS**.)*
3. Your friend opens **Internet / IP**, pastes your `easychat://` invite link (or `host:port`), and clicks **Add & Connect**. Every session automatically negotiates a unique forward-secret 256-bit key and logs a session verification fingerprint.

### Command-Line Options (Portable / Multi-Instance)

```powershell
EasyChat.exe --data-dir "C:\Portable\EasyChatProfile" --port 10050 --name "Workstation-A" --no-splash
```

| Flag | Description |
| --- | --- |
| `--data-dir <path>` | Store settings, history, and temporary transfer files in a custom folder |
| `--port <number>` | Override the TCP listening port (`1024`–`65535`) for this session |
| `--name <displayName>` | Override the display name for this session |
| `--tab <name>` | Open directly to `chat`, `downloads`, `history`, `logs`, or `settings` *(Windows `.NET 8`)* |
| `--no-splash` | Skip the startup splash screen *(Windows `.NET 8`)* |

---

## Architecture & Wire Protocol

EasyChat uses a length-prefixed binary framing protocol over TCP (`src/EasyChat/Networking/` and `src/java/EasyChat/`):

- **Outer Frame**: `[4-byte big-endian length][1-byte flags: Compressed | Encrypted][payload]`
- **Inner Payload**: `[1-byte PacketType][4-byte headerJson length][UTF-8 JSON header][optional binary body]`
- **Security**: Every connection performs an ephemeral **ECDH P-256** handshake + **HKDF-SHA256** derivation to establish a unique per-session 256-bit key with Perfect Forward Secrecy (PFS), then encrypts all frames with **AES-256-GCM** (random 96-bit nonce per frame, 128-bit authentication tag bound to frame flags as AAD). Unencrypted non-handshake frames are immediately rejected whenever encryption is enabled.
- **Reliability**: TCP `KeepAlive` plus application-level 25-second `Ping`/`Pong` keep-alives prevent NAT routers from dropping idle Internet sessions.
- **File Transfers**: Files are hashed with SHA-256 prior to transfer, offered via `FileOffer` / `FileOfferResponse`, streamed in 64 KB chunks, and verified against SHA-256 before saving.

---

## Building from Source

### Windows (.NET 8 WPF)

Requires Windows 10/11 and the [.NET 8 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/8.0):

```powershell
git clone https://github.com/nshid/EasyChat.git
cd EasyChat
dotnet test EasyChat.sln --configuration Release
dotnet run --project src/EasyChat/EasyChat.csproj --configuration Release
```

### Cross-Platform Java (`EasyChat.jar`)

Requires any **JDK 17+** (`javac` and `jar` — zero Maven or Gradle dependencies):

```powershell
# Windows (PowerShell)
.\scripts\build-java.ps1
java -jar artifacts\EasyChat.jar
```

```bash
# macOS / Linux
./scripts/build-java.sh
java -jar artifacts/EasyChat.jar
```

---

## Support the project

Support development through [Buy Me a Coffee](https://buymeacoffee.com/nshidbaby)
or visit [Darkhorse AI Music](https://www.youtube.com/@darkhorseaimusic) on
YouTube.

## Links & License

- **Documentation & Wiki**: [Wiki Home](docs/wiki/Home.md) · [LAN & Internet Setup](docs/wiki/LAN-and-Internet-Setup.md) · [Security](docs/wiki/Security-and-Encryption.md) · [File Sharing & Resume](docs/wiki/File-Sharing-and-Resume.md)
- **Official Website & Screenshots**: [https://easychatapp.weebly.com](https://easychatapp.weebly.com)
- **Changelog**: [CHANGELOG.md](CHANGELOG.md)
- **License**: [MIT License](LICENSE)
