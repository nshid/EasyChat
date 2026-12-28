<p align="center">
  <img src="docs/screenshots/hero-banner.png" alt="EasyChat v1.0 — Encrypted LAN &amp; Internet Chat and File Sharing" width="100%" />
</p>

<p align="center">
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-blue.svg" alt="License: MIT" /></a>
  <a href="https://dotnet.microsoft.com/"><img src="https://img.shields.io/badge/.NET-8.0%20WPF-512BD4.svg" alt=".NET 8 WPF" /></a>
  <a href="#download--install"><img src="https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011-0078D6.svg" alt="Windows 10 & 11" /></a>
  <a href="https://easychatapp.weebly.com"><img src="https://img.shields.io/badge/Website-easychatapp.weebly.com-2563EB.svg" alt="Website" /></a>
</p>

**EasyChat** is a fast, lightweight, open-source peer-to-peer chat and drag-and-drop file sharing desktop app for Windows. It works seamlessly on **local networks (LAN)** with automatic UDP peer discovery and **over the Internet** via built-in UPnP router port forwarding, DDNS/hostname support, and shareable `easychat://` invite links—with zero cloud accounts or third-party servers.

![EasyChat v1.0 Main Interface](docs/screenshots/chat.png)

---

## Features

- **LAN & Internet Peer-to-Peer Messaging**:
  - **Local Networks (LAN)**: Built-in UDP broadcast discovery automatically finds peers in the same Workgroup/Room on Windows 10 and Windows 11.
  - **Over the Internet**: Built-in **UPnP IGD** automatic router port forwarding, custom **Public Hostname / DDNS** support, shareable **`easychat://` invite links** (copy & paste to connect), multi-hop peer relay, and NAT TCP/Ping keep-alive heartbeats.
- **Drag-and-Drop & Picker File Sharing**: Drop single or multiple files directly onto the chat window (or click **Send File**), with live progress bars, accept/decline confirmation, mid-transfer cancellation, **SHA-256** integrity verification, and optional auto-save to your configured Downloads folder.
- **Inherent End-to-End Forward-Secret Encryption & Compression**: Every LAN and Internet connection automatically performs an ephemeral **ECDH (P-256)** key exchange + **HKDF-SHA256** key derivation and encrypts all chat messages and file chunks with **AES-256-GCM**—no manual passphrases required. Unencrypted packets are automatically rejected whenever encryption is enabled. **GZip** compression is also applied uniformly.
- **Rich Chat UX**: Clickable HTTP/HTTPS links, message timestamps, typing indicators, live chat search, and multi-hop message relay.
- **Persistent Searchable History & Diagnostics**: Stores sent and received messages locally in `%AppData%\EasyChat\history.json` with keyword filtering, single-item delete, `.txt` export, and a dedicated timestamped **Logs** tab.
- **Modern Vector UI & Themes**: High-resolution vector icon and branding, Light & Dark Mode themes, header Mute/Unmute toggle with embedded chime, and bottom-right desktop toast notifications when minimized.
- **Zero External Binary Dependencies**: Written purely in modern C# on `.NET 8 WPF` (`System.Net.Sockets`, `System.Security.Cryptography`).

---

## Screenshots

| Chat (Dark Mode) | Downloads & SHA-256 Verification |
| :---: | :---: |
| ![Chat Dark Mode](docs/screenshots/chat-dark.png) | ![Downloads Tab](docs/screenshots/downloads.png) |

| Searchable Message History | Settings, Security & Internet (UPnP) |
| :---: | :---: |
| ![History Tab](docs/screenshots/history.png) | ![Settings Tab](docs/screenshots/settings.png) |

| Connection & Transfer Logs |
| :---: |
| ![Logs Tab](docs/screenshots/logs.png) |

---

## Download & Install

Download the latest official release from [GitHub Releases](https://github.com/nshid/EasyChat/releases):

- **`EasyChat-v1.0.0-win-x64-standalone.zip`** *(Recommended)* — Single-file self-contained Windows x64 executable. Extract and run `EasyChat.exe` immediately with no extra runtime install.
- **`EasyChat-v1.0.0-win-x64-net8.zip`** — Lightweight package (~200 KB) for systems that already have the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/8.0) installed.
- **`v0.1.0-beta`** *(Pre-release archive)* — Original April 2015 Beta 0.1 executable preserved for historical reference.

---

## Quick Start

### On a Local Network (LAN)
1. Launch **EasyChat** on two or more Windows PCs on the same network (allow Windows Firewall access on Private networks when prompted).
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
| `--data-dir <path>` | Store `settings.json`, `history.json`, and temporary transfer files in a custom folder |
| `--port <number>` | Override the TCP listening port (`1024`–`65535`) for this session |
| `--name <displayName>` | Override the display name for this session |
| `--tab <name>` | Open directly to `chat`, `downloads`, `history`, `logs`, or `settings` |
| `--no-splash` | Skip the startup splash screen |

---

## Architecture & Wire Protocol

EasyChat uses a length-prefixed binary framing protocol over TCP (`src/EasyChat/Networking/`):

- **Outer Frame**: `[4-byte big-endian length][1-byte flags: Compressed | Encrypted][payload]`
- **Inner Payload**: `[1-byte PacketType][4-byte headerJson length][UTF-8 JSON header][optional binary body]`
- **Security**: Every connection performs an ephemeral **ECDH P-256** handshake + **HKDF-SHA256** derivation to establish a unique per-session 256-bit key with Perfect Forward Secrecy (PFS), then encrypts all frames with **AES-256-GCM** (random 96-bit nonce per frame, 128-bit authentication tag bound to frame flags as AAD). Unencrypted non-handshake frames are immediately rejected whenever encryption is enabled.
- **Reliability**: TCP `KeepAlive` plus application-level 25-second `Ping`/`Pong` keep-alives prevent NAT routers from dropping idle Internet sessions.
- **File Transfers**: Files are hashed with SHA-256 prior to transfer, offered via `FileOffer` / `FileOfferResponse`, streamed in 64 KB chunks to `%LocalAppData%\EasyChat\Temp`, and verified against SHA-256 before saving.

---

## Building from Source

### Prerequisites
- Windows 10 or Windows 11
- [.NET 8 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/8.0) (or Visual Studio 2022)

### Build & Test

```powershell
git clone https://github.com/nshid/EasyChat.git
cd EasyChat
dotnet test EasyChat.sln --configuration Release
dotnet run --project src/EasyChat/EasyChat.csproj --configuration Release
```

### Publish Standalone Executable

```powershell
dotnet publish src/EasyChat/EasyChat.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish/standalone
```

---

## Links & License

- **Official Website**: [https://easychatapp.weebly.com](https://easychatapp.weebly.com)
- **Changelog**: [CHANGELOG.md](CHANGELOG.md)
- **License**: [MIT License](LICENSE)
