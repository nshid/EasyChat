# Cross-Platform Java & CLI

## Running the Portable Java Edition (`EasyChat.jar`)

Download `EasyChat-v1.0.0-crossplatform.jar` (or `EasyChat.jar`) from [GitHub Releases](https://github.com/nshid/EasyChat/releases) on any **Windows, macOS, or Linux** machine with **Java 17+**:

```bash
java -jar EasyChat.jar
```

The Java Swing client uses the exact same binary wire protocol, ECDH P-256 + AES-256-GCM encryption, GZip compression, SHA-256 file verification, and resumable transfers as the `.NET 8` Windows app.

## Building `EasyChat.jar` from Source

No Maven or Gradle required—only a standard **JDK 17+**:

```powershell
# Windows (PowerShell)
.\scripts\build-java.ps1
```

```bash
# macOS / Linux
./scripts/build-java.sh
```

## Command-Line Options

Both `EasyChat.exe` and `EasyChat.jar` support portable flags for running multiple isolated profiles or custom ports:

```bash
EasyChat.exe --data-dir "C:\Portable\ProfileA" --port 10050 --name "Alex" --no-splash
```

| Flag | Description |
| --- | --- |
| `--data-dir <path>` | Custom directory for `settings.json`, `history.json`/`history.txt`, and `.part` temp files |
| `--port <number>` | Override the TCP listening port (`1024`–`65535`) for this session |
| `--name <displayName>` | Override the Display Name for this session |
| `--tab <name>` | Start directly on `chat`, `downloads`, `history`, `logs`, or `settings` *(Windows `.NET 8`)* |
| `--no-splash` | Skip the startup splash screen *(Windows `.NET 8`)* |
