using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using EasyChat.Models;

namespace EasyChat.Networking;

public sealed record FileSendProgress(
    Guid TransferId,
    string FileName,
    long BytesSent,
    long TotalBytes)
{
    public double Percent => TotalBytes <= 0 ? 1.0 : Math.Clamp((double)BytesSent / TotalBytes, 0.0, 1.0);
}

public sealed record FileSendResult(
    bool Succeeded,
    bool Declined,
    bool Canceled,
    string Message);

public sealed class IncomingFileOfferEventArgs : EventArgs
{
    public Guid TransferId { get; init; }
    public string FileName { get; init; } = string.Empty;
    public long TotalBytes { get; init; }
    public string SenderName { get; init; } = string.Empty;
    public string SourceEndpoint { get; init; } = string.Empty;
    public string ExpectedSha256 { get; init; } = string.Empty;
}

/// <summary>
/// Built-in .NET TCP peer-to-peer chat, message relay, typing indicator, and chunked file transfer service.
/// Applies GZip compression and AES-256-GCM encryption uniformly to all packets when enabled.
/// </summary>
public sealed class ChatNetworkService : IAsyncDisposable, IDisposable
{
    private const int FileChunkSizeBytes = 64 * 1024;
    private const int MaxRelayHops = 3;

    private readonly string _tempDirectory;
    private readonly ConcurrentDictionary<string, PeerConnection> _connections = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<Guid, DateTime> _seenMessageIds = new();
    private readonly ConcurrentDictionary<Guid, long> _lastIndexBySender = new();
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource<FileOfferResponsePayload>> _pendingOffers = new();
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _activeOutgoingCancels = new();
    private readonly ConcurrentDictionary<Guid, (ReceivedFileItem Item, PeerConnection Connection)> _incomingFiles = new();

    private TcpListener? _listener;
    private CancellationTokenSource? _serviceCts;
    private Task? _acceptLoopTask;
    private long _messageSendIndex;
    private AppSettings _settings;
    private bool _disposed;

    public Guid LocalPeerId { get; } = Guid.NewGuid();
    public int BoundPort { get; private set; }
    public bool IsListening => _listener is not null;

    public Func<IncomingFileOfferEventArgs, Task<bool>>? ConfirmIncomingFileAsync { get; set; }

    public event Action<ChatMessage>? ChatMessageReceived;
    public event Action<string, bool>? PeerTypingChanged;
    public event Action<PeerInfo>? PeerConnected;
    public event Action<PeerInfo>? PeerDisconnected;
    public event Action<ReceivedFileItem>? IncomingFileStarted;
    public event Action<ReceivedFileItem>? IncomingFileCompleted;
    public event Action<LogLevel, string>? LogMessage;

    public ChatNetworkService(AppSettings initialSettings, string? tempDirectory = null)
    {
        _settings = initialSettings.Clone();
        _settings.Normalize();
        _tempDirectory = string.IsNullOrWhiteSpace(tempDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EasyChat", "Temp")
            : tempDirectory;
    }

    public void UpdateSettings(AppSettings updatedSettings)
    {
        _settings = updatedSettings.Clone();
        _settings.Normalize();
    }

    public IReadOnlyList<string> GetLocalListeningEndpoints()
    {
        if (BoundPort <= 0)
        {
            return [];
        }

        var endpoints = new List<string>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up)
                {
                    continue;
                }

                foreach (var uni in nic.GetIPProperties().UnicastAddresses)
                {
                    if (uni.Address.AddressFamily == AddressFamily.InterNetwork)
                    {
                        endpoints.Add($"{uni.Address}:{BoundPort}");
                    }
                }
            }
        }
        catch
        {
            // Ignore interface enumeration issues.
        }

        if (endpoints.Count == 0)
        {
            endpoints.Add($"127.0.0.1:{BoundPort}");
        }

        return endpoints.Distinct().ToList();
    }

    public static bool IsNetworkAvailable()
    {
        try
        {
            return NetworkInterface.GetIsNetworkAvailable();
        }
        catch
        {
            return false;
        }
    }

    public void StartListening(int requestedPort, bool allowEphemeralFallback = true)
    {
        StopListening();

        _serviceCts = new CancellationTokenSource();
        Exception? lastError = null;

        foreach (var portToTry in allowEphemeralFallback && requestedPort != 0 ? new[] { requestedPort, 0 } : new[] { requestedPort })
        {
            try
            {
                var listener = TcpListener.Create(portToTry);
                listener.Start();
                _listener = listener;
                BoundPort = ((IPEndPoint)listener.LocalEndpoint).Port;
                break;
            }
            catch (Exception ex)
            {
                lastError = ex;
            }
        }

        if (_listener is null)
        {
            throw new InvalidOperationException($"Failed to start TCP listener on port {requestedPort}: {lastError?.Message}", lastError);
        }

        if (requestedPort != 0 && BoundPort != requestedPort)
        {
            LogMessage?.Invoke(LogLevel.Warning, $"Port {requestedPort} was already in use. Listening on fallback port {BoundPort} instead.");
        }

        LogMessage?.Invoke(LogLevel.Info, $"TCP listener started on port {BoundPort}.");
        foreach (var ep in GetLocalListeningEndpoints())
        {
            LogMessage?.Invoke(LogLevel.Info, $"Listening endpoint: {ep}");
        }

        var token = _serviceCts.Token;
        _acceptLoopTask = Task.Run(() => AcceptLoopAsync(token), token);
        _ = Task.Run(() => KeepAliveLoopAsync(token), token);
    }

    public void StopListening()
    {
        try
        {
            _serviceCts?.Cancel();
        }
        catch
        {
        }

        try
        {
            _listener?.Stop();
        }
        catch
        {
        }

        _listener = null;
        BoundPort = 0;

        foreach (var kvp in _connections)
        {
            kvp.Value.Dispose();
        }
        _connections.Clear();

        foreach (var kvp in _activeOutgoingCancels)
        {
            try { kvp.Value.Cancel(); } catch { }
            kvp.Value.Dispose();
        }
        _activeOutgoingCancels.Clear();

        foreach (var kvp in _pendingOffers)
        {
            kvp.Value.TrySetCanceled();
        }
        _pendingOffers.Clear();

        foreach (var kvp in _incomingFiles)
        {
            if (!kvp.Value.Item.IsCompleted)
            {
                kvp.Value.Item.MarkCanceled("Shutdown");
            }
        }
        _incomingFiles.Clear();

        _serviceCts?.Dispose();
        _serviceCts = null;
    }

    public async Task<PeerInfo> ConnectToPeerAsync(string host, int port, CancellationToken cancellationToken = default)
    {
        var conn = await GetOrCreateConnectionAsync(host, port, cancellationToken).ConfigureAwait(false);
        return conn.Peer;
    }

    public async Task DisconnectPeerAsync(string endpointKey)
    {
        if (!_connections.TryRemove(endpointKey, out var conn))
        {
            return;
        }

        try
        {
            await SendPacketAsync(conn, PacketType.Disconnect, new DisconnectPayload(LocalPeerId, _settings.DisplayName), ReadOnlyMemory<byte>.Empty, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch
        {
            // Ignore errors during graceful disconnect.
        }
        finally
        {
            CleanupConnection(conn, notify: true);
        }
    }

    public async Task<ChatMessage> SendChatMessageAsync(string text, PeerInfo? targetPeer, CancellationToken cancellationToken = default)
    {
        var trimmed = text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmed))
        {
            throw new ArgumentException("Message text cannot be empty.", nameof(text));
        }

        var index = Interlocked.Increment(ref _messageSendIndex);
        var msg = new ChatMessage
        {
            MessageId = Guid.NewGuid(),
            SenderId = LocalPeerId,
            SenderName = _settings.DisplayName,
            Text = trimmed,
            TimestampUtc = DateTime.UtcNow,
            MessageIndex = index,
            RelayCount = 0,
            IsLocal = true,
            PeerContext = targetPeer?.ShortName ?? "All Peers"
        };

        _seenMessageIds[msg.MessageId] = DateTime.UtcNow;
        _lastIndexBySender[LocalPeerId] = index;

        var payload = new ChatPayload(
            msg.MessageId,
            msg.SenderId,
            msg.SenderName,
            msg.Text,
            msg.TimestampUtc,
            msg.MessageIndex,
            msg.RelayCount);

        var targets = new List<PeerConnection>();

        if (targetPeer is not null)
        {
            var conn = await GetOrCreateConnectionAsync(targetPeer.IpAddress, targetPeer.Port, cancellationToken).ConfigureAwait(false);
            targets.Add(conn);
        }
        else if (!string.IsNullOrWhiteSpace(_settings.MasterIp))
        {
            var conn = await GetOrCreateConnectionAsync(_settings.MasterIp, _settings.Port, cancellationToken).ConfigureAwait(false);
            targets.Add(conn);
        }

        // Also deliver to any other already-connected peers when relaying or broadcasting.
        foreach (var existing in _connections.Values)
        {
            if (targetPeer is null || _settings.EnableMessageRelay)
            {
                if (!targets.Contains(existing))
                {
                    targets.Add(existing);
                }
            }
        }

        if (targets.Count == 0)
        {
            throw new InvalidOperationException("No peer selected or connected. Select a discovered peer or enter a Direct/Master IP.");
        }

        var deliveredCount = 0;
        Exception? lastFailure = null;
        foreach (var conn in targets)
        {
            try
            {
                await SendPacketAsync(conn, PacketType.ChatMessage, payload, ReadOnlyMemory<byte>.Empty, cancellationToken).ConfigureAwait(false);
                deliveredCount++;
            }
            catch (Exception ex)
            {
                lastFailure = ex;
                LogMessage?.Invoke(LogLevel.Error, $"Failed to send message to {conn.EndpointKey}: {ex.Message}");
                CleanupConnection(conn, notify: true);
            }
        }

        if (deliveredCount == 0 && lastFailure is not null)
        {
            throw new IOException($"Could not deliver message: {lastFailure.Message}", lastFailure);
        }

        return msg;
    }

    public async Task SendTypingIndicatorAsync(bool isTyping, PeerInfo? targetPeer, CancellationToken cancellationToken = default)
    {
        var payload = new TypingPayload(LocalPeerId, _settings.DisplayName, isTyping);
        IEnumerable<PeerConnection> targets = targetPeer is not null && _connections.TryGetValue(targetPeer.Endpoint, out var single)
            ? [single]
            : _connections.Values.ToArray();

        foreach (var conn in targets)
        {
            try
            {
                await SendPacketAsync(conn, PacketType.TypingIndicator, payload, ReadOnlyMemory<byte>.Empty, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                // Typing indicators are best-effort.
            }
        }
    }

    public async Task<FileSendResult> SendFileAsync(
        string filePath,
        PeerInfo targetPeer,
        IProgress<FileSendProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(filePath))
        {
            return new FileSendResult(false, false, false, $"File not found: {filePath}");
        }

        var fileInfo = new FileInfo(filePath);
        var fileName = fileInfo.Name;
        var totalBytes = fileInfo.Length;
        var transferId = Guid.NewGuid();

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _activeOutgoingCancels[transferId] = linkedCts;

        try
        {
            LogMessage?.Invoke(LogLevel.Info, $"Preparing file '{fileName}' ({ReceivedFileItem.FormatBytes(totalBytes)}) for {targetPeer.DisplayLabel}...");
            var sha256 = await CryptoCompressionPipeline.ComputeFileSha256Async(filePath, linkedCts.Token).ConfigureAwait(false);
            var conn = await GetOrCreateConnectionAsync(targetPeer.IpAddress, targetPeer.Port, linkedCts.Token).ConfigureAwait(false);

            var offerTcs = new TaskCompletionSource<FileOfferResponsePayload>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pendingOffers[transferId] = offerTcs;

            var offer = new FileOfferPayload(transferId, fileName, totalBytes, sha256, LocalPeerId, _settings.DisplayName);
            await SendPacketAsync(conn, PacketType.FileOffer, offer, ReadOnlyMemory<byte>.Empty, linkedCts.Token).ConfigureAwait(false);

            FileOfferResponsePayload response;
            using (var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(60)))
            using (var waitCts = CancellationTokenSource.CreateLinkedTokenSource(linkedCts.Token, timeoutCts.Token))
            {
                using var reg = waitCts.Token.Register(() => offerTcs.TrySetCanceled(waitCts.Token));
                try
                {
                    response = await offerTcs.Task.ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !linkedCts.IsCancellationRequested)
                {
                    await TrySendCancelAsync(conn, transferId, "Offer timed out").ConfigureAwait(false);
                    return new FileSendResult(false, false, true, $"Peer did not respond to file offer for '{fileName}' within 60 seconds.");
                }
            }

            if (!response.Accepted)
            {
                var reason = string.IsNullOrWhiteSpace(response.Reason) ? "Declined by recipient" : response.Reason;
                LogMessage?.Invoke(LogLevel.Warning, $"File transfer '{fileName}' declined by {conn.Peer.ShortName}: {reason}");
                return new FileSendResult(false, true, false, reason);
            }

            var resumeOffset = Math.Clamp(response.ResumeOffset, 0, totalBytes);
            progress?.Report(new FileSendProgress(transferId, fileName, resumeOffset, totalBytes));

            if (resumeOffset > 0)
            {
                LogMessage?.Invoke(LogLevel.Info, $"Resuming '{fileName}' from {ReceivedFileItem.FormatBytes(resumeOffset)} / {ReceivedFileItem.FormatBytes(totalBytes)}.");
            }

            if (totalBytes > 0 && resumeOffset < totalBytes)
            {
                await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, FileChunkSizeBytes, useAsync: true);
                stream.Seek(resumeOffset, SeekOrigin.Begin);
                var buffer = new byte[FileChunkSizeBytes];
                long offset = resumeOffset;

                while (offset < totalBytes)
                {
                    linkedCts.Token.ThrowIfCancellationRequested();

                    var bytesRead = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), linkedCts.Token).ConfigureAwait(false);
                    if (bytesRead <= 0)
                    {
                        break;
                    }

                    var chunkHeader = new FileChunkHeader(transferId, offset, bytesRead);
                    await SendPacketAsync(conn, PacketType.FileChunk, chunkHeader, buffer.AsMemory(0, bytesRead), linkedCts.Token).ConfigureAwait(false);
                    offset += bytesRead;
                    progress?.Report(new FileSendProgress(transferId, fileName, offset, totalBytes));
                }
            }

            await SendPacketAsync(conn, PacketType.FileComplete, new FileCompletePayload(transferId, sha256), ReadOnlyMemory<byte>.Empty, linkedCts.Token).ConfigureAwait(false);
            progress?.Report(new FileSendProgress(transferId, fileName, totalBytes, totalBytes));
            LogMessage?.Invoke(LogLevel.Info, $"Completed sending '{fileName}' ({ReceivedFileItem.FormatBytes(totalBytes)}) to {conn.Peer.ShortName}.");

            return new FileSendResult(true, false, false, $"Sent '{fileName}' successfully.");
        }
        catch (OperationCanceledException)
        {
            if (_connections.TryGetValue(targetPeer.Endpoint, out var conn))
            {
                await TrySendCancelAsync(conn, transferId, "Canceled").ConfigureAwait(false);
            }

            LogMessage?.Invoke(LogLevel.Warning, $"File send canceled for '{fileName}'.");
            return new FileSendResult(false, false, true, $"Transfer of '{fileName}' was canceled.");
        }
        catch (Exception ex)
        {
            LogMessage?.Invoke(LogLevel.Error, $"File send failed for '{fileName}': {ex.Message}");
            return new FileSendResult(false, false, false, ex.Message);
        }
        finally
        {
            _pendingOffers.TryRemove(transferId, out _);
            _activeOutgoingCancels.TryRemove(transferId, out _);
        }
    }

    public async Task CancelIncomingFileAsync(Guid transferId, string reason = "Canceled by recipient")
    {
        if (_incomingFiles.TryRemove(transferId, out var entry))
        {
            entry.Item.MarkCanceled(reason);
            await TrySendCancelAsync(entry.Connection, transferId, reason).ConfigureAwait(false);
            LogMessage?.Invoke(LogLevel.Warning, $"Canceled incoming transfer '{entry.Item.FileName}'.");
        }
    }

    public void CancelOutgoingTransfers()
    {
        foreach (var kvp in _activeOutgoingCancels)
        {
            try { kvp.Value.Cancel(); } catch { }
        }
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested && _listener is not null)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                ConfigureSocket(client);

                var remoteEp = (IPEndPoint?)client.Client.RemoteEndPoint;
                var ip = NormalizeIp(remoteEp?.Address ?? IPAddress.Loopback);
                var port = remoteEp?.Port ?? 0;

                var peer = new PeerInfo
                {
                    IpAddress = ip,
                    Port = port,
                    DisplayName = ip,
                    MachineName = ip,
                    IsConnected = true
                };

                var conn = new PeerConnection(client, peer, isInbound: true, _settings.UseEncryption);
                _connections[conn.EndpointKey] = conn;
                LogMessage?.Invoke(LogLevel.Info, $"Accepted TCP connection from {conn.EndpointKey}.");

                // Start read loop first so inbound KeyExchange is processed promptly.
                _ = Task.Run(() => ReadLoopAsync(conn, cancellationToken), cancellationToken);

                // Initiate ECDH key exchange (if encryption enabled) followed by Hello handshake.
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await InitiateHandshakeAsync(conn, cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        if (!cancellationToken.IsCancellationRequested)
                        {
                            LogMessage?.Invoke(LogLevel.Error, $"Handshake failed with {conn.EndpointKey}: {ex.Message}");
                        }
                    }
                }, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex)
            {
                if (!cancellationToken.IsCancellationRequested)
                {
                    LogMessage?.Invoke(LogLevel.Error, $"Accept loop error: {ex.Message}");
                }
            }
        }
    }

    private async Task<PeerConnection> GetOrCreateConnectionAsync(string host, int port, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            throw new ArgumentException("Remote host/IP cannot be empty.", nameof(host));
        }

        if (port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port), "Port must be between 1 and 65535.");
        }

        var endpointKey = $"{host.Trim()}:{port}";
        if (_connections.TryGetValue(endpointKey, out var existing) && existing.Client.Connected)
        {
            return existing;
        }

        // Also check by matching peer listening endpoint for inbound connections that completed Hello.
        foreach (var candidate in _connections.Values)
        {
            if (candidate.Client.Connected &&
                string.Equals(candidate.Peer.IpAddress, host.Trim(), StringComparison.OrdinalIgnoreCase) &&
                candidate.Peer.Port == port)
            {
                return candidate;
            }
        }

        var client = new TcpClient();
        ConfigureSocket(client);

        using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        connectCts.CancelAfter(TimeSpan.FromSeconds(10));
        await client.ConnectAsync(host.Trim(), port, connectCts.Token).ConfigureAwait(false);

        var peer = new PeerInfo
        {
            IpAddress = host.Trim(),
            Port = port,
            DisplayName = host.Trim(),
            MachineName = host.Trim(),
            IsConnected = true
        };

        var conn = new PeerConnection(client, peer, isInbound: false, _settings.UseEncryption);
        _connections[conn.EndpointKey] = conn;
        LogMessage?.Invoke(LogLevel.Info, $"Connected to peer {conn.EndpointKey}.");

        var loopToken = _serviceCts?.Token ?? CancellationToken.None;
        _ = Task.Run(() => ReadLoopAsync(conn, loopToken), loopToken);

        await InitiateHandshakeAsync(conn, cancellationToken).ConfigureAwait(false);
        PeerConnected?.Invoke(conn.Peer);
        return conn;
    }

    private async Task ReadLoopAsync(PeerConnection conn, CancellationToken cancellationToken)
    {
        try
        {
            var stream = conn.Client.GetStream();
            while (!cancellationToken.IsCancellationRequested && conn.Client.Connected)
            {
                var packet = await PacketCodec.ReadFrameAsync(
                    stream,
                    conn.SessionKey,
                    requireEncryption: conn.UseEncryption,
                    cancellationToken).ConfigureAwait(false);

                if (packet is null)
                {
                    break;
                }

                await DispatchPacketAsync(conn, packet, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        catch (CryptographicException ex)
        {
            LogMessage?.Invoke(LogLevel.Error, $"Security error from {conn.EndpointKey}: {ex.Message}");
            conn.FailHandshake(ex);
        }
        catch (IOException)
        {
            // Remote closed connection.
        }
        catch (Exception ex)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                LogMessage?.Invoke(LogLevel.Error, $"Connection error with {conn.EndpointKey}: {ex.Message}");
            }
        }
        finally
        {
            CleanupConnection(conn, notify: true);
        }
    }

    private async Task DispatchPacketAsync(PeerConnection conn, DecodedPacket packet, CancellationToken cancellationToken)
    {
        switch (packet.Type)
        {
            case PacketType.KeyExchange:
            {
                var kx = packet.DeserializeHeader<KeyExchangePayload>();
                if (!conn.UseEncryption)
                {
                    throw new CryptographicException("Remote peer initiated encrypted ECDH handshake, but encryption is disabled locally.");
                }

                var remotePub = Convert.FromBase64String(kx.PublicKeySpkiBase64);
                var remoteSalt = Convert.FromBase64String(kx.SaltBase64);
                var fingerprint = conn.CompleteKeyExchange(remotePub, remoteSalt);
                LogMessage?.Invoke(LogLevel.Info, $"Secured session with {conn.EndpointKey} using ECDH P-256 + AES-256-GCM (fingerprint: {fingerprint}).");
                break;
            }

            case PacketType.Hello:
            {
                var hello = packet.DeserializeHeader<HelloPayload>();
                conn.Peer.PeerId = hello.PeerId;
                conn.Peer.DisplayName = hello.DisplayName;
                conn.Peer.MachineName = hello.MachineName;
                conn.Peer.Workgroup = hello.Workgroup;
                if (hello.ListeningPort is >= 1 and <= 65535)
                {
                    conn.Peer.Port = hello.ListeningPort;
                }

                conn.Peer.IsConnected = true;
                LogMessage?.Invoke(LogLevel.Info, $"Handshake completed with '{conn.Peer.ShortName}' ({conn.Peer.Endpoint}).");
                PeerConnected?.Invoke(conn.Peer);
                break;
            }

            case PacketType.ChatMessage:
            {
                var payload = packet.DeserializeHeader<ChatPayload>();
                HandleIncomingChat(conn, payload, cancellationToken);
                break;
            }

            case PacketType.TypingIndicator:
            {
                var typing = packet.DeserializeHeader<TypingPayload>();
                PeerTypingChanged?.Invoke(typing.SenderName, typing.IsTyping);
                break;
            }

            case PacketType.FileOffer:
            {
                var offer = packet.DeserializeHeader<FileOfferPayload>();
                await HandleIncomingFileOfferAsync(conn, offer, cancellationToken).ConfigureAwait(false);
                break;
            }

            case PacketType.FileOfferResponse:
            {
                var resp = packet.DeserializeHeader<FileOfferResponsePayload>();
                if (_pendingOffers.TryRemove(resp.TransferId, out var tcs))
                {
                    tcs.TrySetResult(resp);
                }

                break;
            }

            case PacketType.FileChunk:
            {
                var chunk = packet.DeserializeHeader<FileChunkHeader>();
                if (_incomingFiles.TryGetValue(chunk.TransferId, out var entry))
                {
                    var body = packet.BinaryBody.ToArray();
                    entry.Item.WriteChunk(chunk.Offset, body, Math.Min(chunk.Length, body.Length));
                }

                break;
            }

            case PacketType.FileComplete:
            {
                var complete = packet.DeserializeHeader<FileCompletePayload>();
                await HandleIncomingFileCompleteAsync(complete, cancellationToken).ConfigureAwait(false);
                break;
            }

            case PacketType.FileCancel:
            {
                var cancel = packet.DeserializeHeader<FileCancelPayload>();
                if (_activeOutgoingCancels.TryGetValue(cancel.TransferId, out var sendCts))
                {
                    try { sendCts.Cancel(); } catch { }
                }

                if (_incomingFiles.TryRemove(cancel.TransferId, out var entry))
                {
                    entry.Item.MarkCanceled(cancel.Reason);
                    LogMessage?.Invoke(LogLevel.Warning, $"Remote canceled transfer '{entry.Item.FileName}': {cancel.Reason}");
                }

                break;
            }

            case PacketType.Disconnect:
            {
                var disc = packet.DeserializeHeader<DisconnectPayload>();
                LogMessage?.Invoke(LogLevel.Info, $"Peer '{disc.DisplayName}' disconnected.");
                CleanupConnection(conn, notify: true);
                break;
            }

            case PacketType.Ping:
            {
                var ping = packet.DeserializeHeader<PingPayload>();
                await SendPacketAsync(conn, PacketType.Pong, ping, ReadOnlyMemory<byte>.Empty, cancellationToken).ConfigureAwait(false);
                break;
            }

            case PacketType.Pong:
                break;
        }
    }

    private void HandleIncomingChat(PeerConnection sourceConn, ChatPayload payload, CancellationToken cancellationToken)
    {
        if (!_seenMessageIds.TryAdd(payload.MessageId, DateTime.UtcNow))
        {
            return;
        }

        // Prune old message IDs if cache grows large.
        if (_seenMessageIds.Count > 5000)
        {
            var cutoff = DateTime.UtcNow.AddMinutes(-30);
            foreach (var kvp in _seenMessageIds)
            {
                if (kvp.Value < cutoff)
                {
                    _seenMessageIds.TryRemove(kvp.Key, out _);
                }
            }
        }

        if (_lastIndexBySender.TryGetValue(payload.SenderId, out var lastIdx) && payload.MessageIndex <= lastIdx)
        {
            return;
        }

        _lastIndexBySender[payload.SenderId] = payload.MessageIndex;

        var chatMessage = new ChatMessage
        {
            MessageId = payload.MessageId,
            SenderId = payload.SenderId,
            SenderName = payload.SenderName,
            Text = payload.Text,
            TimestampUtc = payload.TimestampUtc,
            MessageIndex = payload.MessageIndex,
            RelayCount = payload.RelayCount,
            IsLocal = false,
            PeerContext = sourceConn.Peer.ShortName
        };

        ChatMessageReceived?.Invoke(chatMessage);

        // Relay message to other connected peers up to MaxRelayHops.
        if (_settings.EnableMessageRelay && payload.RelayCount < MaxRelayHops)
        {
            var relayed = payload with { RelayCount = payload.RelayCount + 1 };
            foreach (var other in _connections.Values)
            {
                if (ReferenceEquals(other, sourceConn))
                {
                    continue;
                }

                _ = Task.Run(async () =>
                {
                    try
                    {
                        await SendPacketAsync(other, PacketType.ChatMessage, relayed, ReadOnlyMemory<byte>.Empty, cancellationToken).ConfigureAwait(false);
                    }
                    catch
                    {
                        // Ignore single relay failure so other peers still receive message.
                    }
                }, cancellationToken);
            }
        }
    }

    private async Task HandleIncomingFileOfferAsync(PeerConnection conn, FileOfferPayload offer, CancellationToken cancellationToken)
    {
        var safeName = ReceivedFileItem.SanitizeFileName(offer.FileName);
        var args = new IncomingFileOfferEventArgs
        {
            TransferId = offer.TransferId,
            FileName = safeName,
            TotalBytes = offer.TotalBytes,
            SenderName = offer.SenderName,
            SourceEndpoint = conn.Peer.Endpoint,
            ExpectedSha256 = offer.Sha256Hash
        };

        bool accepted;
        if (_settings.AutoAcceptFiles)
        {
            accepted = true;
        }
        else if (ConfirmIncomingFileAsync is not null)
        {
            accepted = await ConfirmIncomingFileAsync(args).ConfigureAwait(false);
        }
        else
        {
            accepted = true;
        }

        if (!accepted)
        {
            await SendPacketAsync(conn, PacketType.FileOfferResponse, new FileOfferResponsePayload(offer.TransferId, false, "Declined by recipient"), ReadOnlyMemory<byte>.Empty, cancellationToken)
                .ConfigureAwait(false);
            LogMessage?.Invoke(LogLevel.Info, $"Declined incoming file '{safeName}' from {offer.SenderName}.");
            return;
        }

        var receivedItem = new ReceivedFileItem(
            offer.TransferId,
            safeName,
            offer.SenderName,
            conn.Peer.Endpoint,
            offer.TotalBytes,
            offer.Sha256Hash,
            _tempDirectory);

        _incomingFiles[offer.TransferId] = (receivedItem, conn);
        IncomingFileStarted?.Invoke(receivedItem);

        var resumeOffset = receivedItem.ReceivedBytes;
        await SendPacketAsync(conn, PacketType.FileOfferResponse, new FileOfferResponsePayload(offer.TransferId, true, string.Empty, resumeOffset), ReadOnlyMemory<byte>.Empty, cancellationToken)
            .ConfigureAwait(false);
        LogMessage?.Invoke(
            LogLevel.Info,
            resumeOffset > 0
                ? $"Resuming '{safeName}' from {ReceivedFileItem.FormatBytes(resumeOffset)} / {ReceivedFileItem.FormatBytes(offer.TotalBytes)} from {offer.SenderName}."
                : $"Receiving '{safeName}' ({ReceivedFileItem.FormatBytes(offer.TotalBytes)}) from {offer.SenderName}.");
    }

    private async Task HandleIncomingFileCompleteAsync(FileCompletePayload complete, CancellationToken cancellationToken)
    {
        if (!_incomingFiles.TryRemove(complete.TransferId, out var entry))
        {
            return;
        }

        var item = entry.Item;
        try
        {
            // Mark completed first to flush and release the write stream before hashing.
            item.MarkCompleted(integrityVerified: false);

            var expectedHash = !string.IsNullOrWhiteSpace(complete.Sha256Hash) ? complete.Sha256Hash : item.ExpectedSha256;
            var actualHash = await CryptoCompressionPipeline.ComputeFileSha256Async(item.TempFilePath, cancellationToken).ConfigureAwait(false);
            var verified = string.IsNullOrWhiteSpace(expectedHash) ||
                           string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase);

            if (!verified)
            {
                item.MarkFailed("SHA-256 integrity mismatch");
                LogMessage?.Invoke(LogLevel.Error, $"Integrity check failed for '{item.FileName}' from {item.SenderName}.");
                return;
            }

            item.MarkCompleted(integrityVerified: true);

            if (_settings.AutoAcceptFiles && !string.IsNullOrWhiteSpace(_settings.DownloadFolder))
            {
                try
                {
                    var dest = GetUniqueDestinationPath(_settings.DownloadFolder, item.FileName);
                    item.SaveToDisk(dest);
                    LogMessage?.Invoke(LogLevel.Info, $"Auto-saved '{item.FileName}' to '{dest}'.");
                }
                catch (Exception ex)
                {
                    LogMessage?.Invoke(LogLevel.Warning, $"Could not auto-save '{item.FileName}': {ex.Message}");
                }
            }

            LogMessage?.Invoke(LogLevel.Info, $"Received '{item.FileName}' ({item.FormattedSize}, SHA-256 verified) from {item.SenderName}.");
            IncomingFileCompleted?.Invoke(item);
        }
        catch (Exception ex)
        {
            item.MarkFailed(ex.Message);
            LogMessage?.Invoke(LogLevel.Error, $"Failed finalizing '{item.FileName}': {ex.Message}");
        }
    }

    private async Task InitiateHandshakeAsync(PeerConnection conn, CancellationToken cancellationToken)
    {
        if (conn.UseEncryption)
        {
            var kxPayload = new KeyExchangePayload(
                Convert.ToBase64String(conn.LocalPublicKeySpki!),
                Convert.ToBase64String(conn.LocalSalt!));

            await conn.WriteLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await PacketCodec.WriteFrameAsync(
                    conn.Client.GetStream(),
                    PacketType.KeyExchange,
                    kxPayload,
                    ReadOnlyMemory<byte>.Empty,
                    compress: false,
                    encrypt: false,
                    key: null,
                    cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                conn.WriteLock.Release();
            }

            using var handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            handshakeCts.CancelAfter(TimeSpan.FromSeconds(10));
            await conn.WaitForSessionKeyAsync(handshakeCts.Token).ConfigureAwait(false);
        }

        await SendHelloAsync(conn, cancellationToken).ConfigureAwait(false);
    }

    private async Task SendHelloAsync(PeerConnection conn, CancellationToken cancellationToken)
    {
        var hello = new HelloPayload(LocalPeerId, _settings.DisplayName, Environment.MachineName, BoundPort, _settings.Workgroup);
        await SendPacketAsync(conn, PacketType.Hello, hello, ReadOnlyMemory<byte>.Empty, cancellationToken).ConfigureAwait(false);
    }

    private async Task TrySendCancelAsync(PeerConnection conn, Guid transferId, string reason)
    {
        try
        {
            await SendPacketAsync(conn, PacketType.FileCancel, new FileCancelPayload(transferId, reason), ReadOnlyMemory<byte>.Empty, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private async Task SendPacketAsync<THeader>(
        PeerConnection conn,
        PacketType type,
        THeader header,
        ReadOnlyMemory<byte> binaryBody,
        CancellationToken cancellationToken)
    {
        byte[]? sessionKey = null;
        if (conn.UseEncryption)
        {
            sessionKey = await conn.WaitForSessionKeyAsync(cancellationToken).ConfigureAwait(false);
        }

        await conn.WriteLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await PacketCodec.WriteFrameAsync(
                conn.Client.GetStream(),
                type,
                header,
                binaryBody,
                _settings.UseCompression,
                conn.UseEncryption,
                sessionKey,
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            conn.WriteLock.Release();
        }
    }

    private void CleanupConnection(PeerConnection conn, bool notify)
    {
        var removed = false;
        foreach (var kvp in _connections)
        {
            if (ReferenceEquals(kvp.Value, conn))
            {
                if (_connections.TryRemove(kvp.Key, out _))
                {
                    removed = true;
                }
            }
        }

        // Preserve incomplete incoming .part files when connection drops so re-sending can resume from the received offset.
        foreach (var kvp in _incomingFiles)
        {
            if (ReferenceEquals(kvp.Value.Connection, conn) && _incomingFiles.TryRemove(kvp.Key, out var entry))
            {
                if (!entry.Item.IsCompleted)
                {
                    entry.Item.MarkFailed("Connection closed (partial saved for resume)", preservePartialForResume: true);
                }
            }
        }

        conn.Peer.IsConnected = false;
        conn.Dispose();

        if (notify && removed)
        {
            LogMessage?.Invoke(LogLevel.Info, $"Connection closed with {conn.Peer.ShortName} ({conn.EndpointKey}).");
            PeerDisconnected?.Invoke(conn.Peer);
        }
    }

    private async Task KeepAliveLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(25), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            var ping = new PingPayload(DateTime.UtcNow.Ticks);
            foreach (var conn in _connections.Values.ToArray())
            {
                if (!conn.Client.Connected)
                {
                    continue;
                }

                try
                {
                    await SendPacketAsync(conn, PacketType.Ping, ping, ReadOnlyMemory<byte>.Empty, cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    // Stale connection will be cleaned up by its read loop.
                }
            }
        }
    }

    private static void ConfigureSocket(TcpClient client)
    {
        client.NoDelay = true;
        client.ReceiveBufferSize = 128 * 1024;
        client.SendBufferSize = 128 * 1024;
        try
        {
            client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
        }
        catch
        {
            // Ignore on restricted sockets.
        }
    }

    private static string NormalizeIp(IPAddress address)
        => address.IsIPv4MappedToIPv6 ? address.MapToIPv4().ToString() : address.ToString();

    private static string GetUniqueDestinationPath(string folder, string fileName)
    {
        Directory.CreateDirectory(folder);
        var candidate = Path.Combine(folder, fileName);
        if (!File.Exists(candidate))
        {
            return candidate;
        }

        var stem = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        for (var i = 1; i < 10_000; i++)
        {
            var next = Path.Combine(folder, $"{stem} ({i}){ext}");
            if (!File.Exists(next))
            {
                return next;
            }
        }

        return Path.Combine(folder, $"{stem}_{Guid.NewGuid():N}{ext}");
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopListening();
    }

    private sealed class PeerConnection : IDisposable
    {
        private ECDiffieHellman? _ephemeralEcdh;
        private readonly TaskCompletionSource<byte[]> _sessionKeyTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TcpClient Client { get; }
        public PeerInfo Peer { get; }
        public bool IsInbound { get; }
        public bool UseEncryption { get; }
        public string EndpointKey { get; }
        public SemaphoreSlim WriteLock { get; } = new(1, 1);
        public byte[]? LocalPublicKeySpki { get; }
        public byte[]? LocalSalt { get; }
        public byte[]? SessionKey { get; private set; }
        public string SessionFingerprint { get; private set; } = string.Empty;

        public PeerConnection(TcpClient client, PeerInfo peer, bool isInbound, bool useEncryption)
        {
            Client = client;
            Peer = peer;
            IsInbound = isInbound;
            UseEncryption = useEncryption;
            EndpointKey = peer.Endpoint;

            if (useEncryption)
            {
                var (ecdh, spki, salt) = CryptoCompressionPipeline.CreateEphemeralSessionKeyPair();
                _ephemeralEcdh = ecdh;
                LocalPublicKeySpki = spki;
                LocalSalt = salt;
            }
        }

        public string CompleteKeyExchange(byte[] remotePublicKeySpki, byte[] remoteSalt)
        {
            if (_ephemeralEcdh is null || LocalPublicKeySpki is null || LocalSalt is null)
            {
                throw new CryptographicException("Ephemeral ECDH key material has already been consumed or was not initialized.");
            }

            var derivedKey = CryptoCompressionPipeline.DeriveSessionKey(
                _ephemeralEcdh,
                LocalPublicKeySpki,
                LocalSalt,
                remotePublicKeySpki,
                remoteSalt,
                out var fingerprint);

            SessionKey = derivedKey;
            SessionFingerprint = fingerprint;
            _ephemeralEcdh.Dispose();
            _ephemeralEcdh = null;
            _sessionKeyTcs.TrySetResult(derivedKey);
            return fingerprint;
        }

        public void FailHandshake(Exception ex) => _sessionKeyTcs.TrySetException(ex);

        public async Task<byte[]> WaitForSessionKeyAsync(CancellationToken cancellationToken)
        {
            if (SessionKey is not null)
            {
                return SessionKey;
            }

            return await _sessionKeyTcs.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        public void Dispose()
        {
            _sessionKeyTcs.TrySetCanceled();
            _ephemeralEcdh?.Dispose();
            _ephemeralEcdh = null;
            if (SessionKey is not null)
            {
                CryptographicOperations.ZeroMemory(SessionKey);
                SessionKey = null;
            }

            try { Client.Close(); } catch { }
            try { Client.Dispose(); } catch { }
            WriteLock.Dispose();
        }
    }
}
