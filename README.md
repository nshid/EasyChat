# EasyChat

**Lightweight, encrypted LAN chat and drag-and-drop file sharing for Windows.**

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![.NET 8](https://img.shields.io/badge/.NET-8.0%20WPF-512BD4.svg)](https://dotnet.microsoft.com/)
[![Platform: Windows](https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011-0078D6.svg)](#download--install)
[![Website](https://img.shields.io/badge/Website-easychatapp.weebly.com-2563EB.svg)](https://easychatapp.weebly.com)

EasyChat lets computers on the same local network chat in real time and share files effortlessly—with zero cloud accounts, zero third-party servers, automatic UDP LAN peer discovery, authenticated **AES-256-GCM** encryption, **GZip** compression, and **SHA-256** file integrity verification.

![EasyChat v1.0 Main Interface](docs/screenshots/chat.png)

---

## Features

- **Real-Time LAN Chat**: Clean bubble interface with timestamps, typing indicators, clickable HTTP/HTTPS links, message search, and optional multi-hop peer relay.
- **Drag-and-Drop & Picker File Sharing**: Drop single or multiple files directly onto the chat window (or click **Send File**), with live progress bars, accept/decline confirmation, mid-transfer cancellation, SHA-256 integrity checks, and optional auto-save to your configured Downloads folder.
- **Automatic LAN Peer Discovery**: Built-in UDP broadcast discovery automatically finds peers in the same Workgroup/Room on Windows 10 and Windows 11, alongside quick **Direct IP** connection for cross-subnet or manual peering.
- **End-to-End Authenticated Encryption & Compression**: Uniformly protects both chat messages and file chunks using **AES-256-GCM** (with PBKDF2-SHA256 derived keys and optional shared room passphrase) and **GZip** compression.
- **Persistent Searchable History**: Automatically stores sent and received messages locally in `%AppData%\EasyChat\history.json`, with live keyword filtering, per-entry deletion, and `.txt` export.
- **Diagnostics & Downloads Manager**: Dedicated **Downloads** tab (with unread badge count, Save/Open/Delete actions) and **Logs** tab (timestamped connection and transfer diagnostics with Copy/Clear).
- **Desktop Notifications & Audio**: Embedded notification chime with quick header Mute/Unmute toggle and non-intrusive bottom-right toast popups when minimized.
- **Light & Dark Themes**: Instant switching between Light Mode and Dark Mode in **Settings**.
- **Zero External Binary Dependencies**: Built purely on standard .NET 8 WPF and `System.Net.Sockets` / `System.Security.Cryptography`.

---

## Screenshots

| Chat (Dark Mode) | Downloads & File Verification |
| :---: | :---: |
| ![Chat Dark Mode](docs/screenshots/chat-dark.png) | ![Downloads Tab](docs/screenshots/downloads.png) |

| Searchable Message History | Settings & Security |
| :---: | :---: |
| ![History Tab](docs/screenshots/history.png) | ![Settings Tab](docs/screenshots/settings.png) |

| Diagnostics & Connection Logs |
| :---: |
| ![Logs Tab](docs/screenshots/logs.png) |

---

## Download & Install

Download the latest release from the [GitHub Releases](https://github.com/nshid/EasyChat/releases) page:

- **`EasyChat-v1.0.0-win-x64-standalone.zip`** *(Recommended)* — Single-file self-contained Windows x64 executable. Extract and run `EasyChat.exe` immediately with no extra runtime required.
- **`EasyChat-v1.0.0-win-x64-net8.zip`** — Lightweight build for machines that already have the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/8.0) installed.
- **`v0.1.0-beta`** *(Pre-release archive)* — Original 2015 Beta 0.1 executable preserved for historical reference.

> **Firewall Note**: On first launch, allow EasyChat through Windows Defender Firewall on **Private networks** so peers on your LAN can discover each other (UDP port `10001`) and exchange messages/files (TCP port `10000` by default).

---

## Quick Start

1. Launch **EasyChat** on two or more Windows PCs on the same local network.
2. Open the **Settings** tab to customize your **Display Name**, **Workgroup / Room**, **Downloads Folder**, and optional **Shared Room Passphrase**, then click **Save Settings**.
3. Peers in the same Workgroup appear automatically in the top peer dropdown (click **Refresh** to broadcast immediately, or click **Direct IP** to connect by IP and port).
4. Start chatting—or drag and drop files anywhere onto the **Chat** panel to send them over LAN.

### Command-Line Options (Portable / Multi-Instance)

```powershell
EasyChat.exe --data-dir "C:\Portable\EasyChatProfile" --port 10050 --name "Workstation-A" --no-splash
```

| Flag | Description |
| --- | --- |
| `--data-dir <path>` | Store `settings.json`, `history.json`, and temporary transfer files in a custom folder |
| `--port <number>` | Override the TCP listening port (`1024`–`65535`) for this session |
| `--name <displayName>` | Override the display name for this session |
| `--tab <name>` | Start directly on `chat`, `downloads`, `history`, `logs`, or `settings` |
| `--no-splash` | Skip the startup splash screen |

---

## Architecture & Wire Protocol

EasyChat uses a custom length-prefixed binary framing protocol over TCP (`src/EasyChat/Networking/`):

- **Outer Frame**: `[4-byte big-endian length][1-byte flags: Compressed | Encrypted][payload]`
- **Inner Payload**: `[1-byte PacketType][4-byte headerJson length][UTF-8 JSON header][optional raw binary body]`
- **Security**: When **Use Encryption** is enabled, frames are encrypted with `AesGcm` (256-bit key derived via PBKDF2-SHA256 with 100,000 iterations, random 96-bit nonce per frame, 128-bit authentication tag bound to frame flags as AAD). Unencrypted packets are rejected whenever local encryption is active.
- **File Transfers**: Files are hashed with SHA-256 prior to transfer, offered via `FileOffer` / `FileOfferResponse` handshake, streamed in 64 KB chunks to `%LocalAppData%\EasyChat\Temp`, and verified against their SHA-256 digest before saving.

---

## Building from Source

### Prerequisites

- Windows 10 or Windows 11
- [.NET 8 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/8.0) (or Visual Studio 2022 with the `.NET desktop development` workload)

### Build & Run Tests

```powershell
git clone https://github.com/nshid/EasyChat.git
cd EasyChat
dotnet test EasyChat.sln --configuration Release
dotnet run --project src/EasyChat/EasyChat.csproj --configuration Release
```

### Publish Standalone Release Binary

```powershell
dotnet publish src/EasyChat/EasyChat.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish/standalone
```

---

## Project History & Website

- Official website: [https://easychatapp.weebly.com](https://easychatapp.weebly.com)
- Full revision history: [CHANGELOG.md](CHANGELOG.md)

## License

EasyChat is open-source software licensed under the [MIT License](LICENSE).
