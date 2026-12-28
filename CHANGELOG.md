# Changelog

All notable changes to EasyChat are documented in this file.

## [1.0.0] - 2026-12-28

### Added
- **Built-in .NET 8 Networking Engine**: Replaced legacy third-party `NetworkCommsDotNetComplete.dll` with a clean, dependency-free `System.Net.Sockets` TCP/UDP implementation.
- **UDP LAN Auto-Discovery**: Fast Workgroup-filtered peer discovery on Windows 10/11 (replaces legacy SMB/WinNT directory enumeration) plus a **Refresh** button and collapsible **Direct IP** connect bar.
- **Uniform AES-256-GCM Encryption & GZip Compression**: Authenticated encryption (with optional shared room passphrase) and GZip compression now protect both chat messages and file transfers.
- **Complete File Transfer Workflow**: Multi-file drag-and-drop with visual drop overlay, **Send File** picker button, accept/decline offer handshake, mid-transfer cancel, 0-byte file support, SHA-256 integrity verification, safe temp staging, Downloads tab unread badge, optional auto-save, and **Open / Open Downloads Folder** actions.
- **Clickable URLs & Chat Search**: Safe HTTP/HTTPS/WWW link detection inside chat bubbles plus an inline chat search bar.
- **Persistent Searchable History**: Saves sent and received messages locally to `%AppData%\EasyChat\history.json` with keyword filtering, single-item delete, clear all, and `.txt` export.
- **Modern WPF Interface**: Always-visible tabs (`Chat`, `Downloads`, `History`, `Logs`, `Settings`), editable Display Name, Light & Dark Mode themes, crisp vector Mute/Unmute toggle, typing indicators, and non-intrusive bottom-right desktop toast notifications when minimized.
- **Portable CLI Options**: Added `--data-dir`, `--port`, `--name`, `--tab`, and `--no-splash` flags.
- **Automated Test Suite**: Added 22 xUnit unit and live loopback TCP/UDP integration tests.

### Fixed
- Fixed `SendMessage` overwriting manually entered `Master IP` addresses and throwing on disconnected state.
- Fixed listening port configuration being ignored and startup endpoints rendering without line breaks.
- Fixed History tab incorrectly using the Downloads item template and concatenating sender and text without spacing.
- Fixed cross-thread UI updates on connection close, stuck window Close/Minimize toggle states, and `Window_Closing` ignoring cancel confirmation.
- Fixed Settings and temporary transfer files writing to the current working directory instead of user AppData paths.
- Removed all hardcoded local machine paths, temporary ClickOnce signing keys, and static encryption secrets.

## [0.1.0-beta] - 2015-04-15

- Initial unofficial beta release (`.NET Framework 4.0`, WPF, `NetworkComms.Net`) with basic LAN chat and drag-and-drop file sharing on Windows 7.
