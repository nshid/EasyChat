# Changelog

All notable changes to EasyChat are documented in this file.

## [1.0.0] - 2026-12-28

### Added
- **LAN & Internet Connectivity**:
  - Built-in **UDP LAN Auto-Discovery** filtered by Workgroup/Room for Windows 10 & Windows 11 (replaces legacy SMB/WinNT directory enumeration).
  - Built-in pure-.NET **UPnP IGD automatic router port forwarding**, external IP detection, optional **Public Hostname / DDNS** support, shareable **`easychat://` invite links**, and 25-second TCP/Ping NAT keep-alives so EasyChat works seamlessly over both local networks and the Internet.
- **High-Resolution Vector Branding**: Replaced legacy low-res assets with a clean vector SVG logo (`easychat-logo.svg`), multi-resolution Windows icon (`16px`–`256px` `.ico`), modern splash screen, and website hero banner.
- **Built-in .NET 8 Networking Engine**: Replaced legacy third-party `NetworkCommsDotNetComplete.dll` with a clean, dependency-free `System.Net.Sockets` TCP/UDP implementation.
- **Inherent Forward-Secret Encryption (ECDH P-256 + AES-256-GCM) & GZip Compression**: Every LAN and Internet connection automatically negotiates a unique per-session 256-bit key via ephemeral ECDH P-256 + HKDF-SHA256 with zero manual passphrases required, protecting both chat messages and file transfers uniformly.
- **Complete File Transfer Workflow**: Multi-file drag-and-drop with visual drop overlay, **Send File** picker button, accept/decline offer handshake, mid-transfer cancel, 0-byte file support, SHA-256 integrity verification, safe temp staging, Downloads tab unread badge, optional auto-save, and **Open / Open Downloads Folder** actions.
- **Clickable URLs & Chat Search**: Safe HTTP/HTTPS/WWW link detection inside chat bubbles plus an inline chat search bar.
- **Persistent Searchable History**: Saves sent and received messages locally to `%AppData%\EasyChat\history.json` with keyword filtering, single-item delete, clear all, and `.txt` export.
- **Modern WPF Interface**: Always-visible tabs (`Chat`, `Downloads`, `History`, `Logs`, `Settings`), editable Display Name, Light & Dark Mode themes, crisp vector Mute/Unmute toggle, typing indicators, and bottom-right desktop toast notifications when minimized.
- **Cross-Platform Java Edition (`EasyChat.jar`)**: Added a zero-dependency Java 17+ Swing/AWT client (`src/java/EasyChat/`) with build scripts (`scripts/build-java.ps1`, `scripts/build-java.sh`) that runs on Windows, macOS, and Linux and interoperates with the `.NET 8` Windows edition over the same ECDH P-256 + AES-256-GCM protocol.
- **Portable CLI Options**: Added `--data-dir`, `--port`, `--name`, `--tab`, and `--no-splash` flags.
- **Automated Test Suite**: Added 32 xUnit unit and live loopback TCP/UDP integration tests.

### Fixed
- Fixed `SendMessage` overwriting manually entered `Master IP` addresses and throwing on disconnected state.
- Fixed listening port configuration being ignored and startup endpoints rendering without line breaks.
- Fixed History tab incorrectly using the Downloads item template and concatenating sender and text without spacing.
- Fixed cross-thread UI updates on connection close, stuck window Close/Minimize toggle states, and `Window_Closing` ignoring cancel confirmation.
- Fixed Settings and temporary transfer files writing to the current working directory instead of user AppData paths.
- Removed all hardcoded local machine paths, temporary ClickOnce signing keys, and static encryption secrets.

## [0.1.0-beta] - 2015-04-15

- Initial unofficial beta release (`.NET Framework 4.0`, WPF, `NetworkComms.Net`) with basic LAN chat and drag-and-drop file sharing on Windows 7.
