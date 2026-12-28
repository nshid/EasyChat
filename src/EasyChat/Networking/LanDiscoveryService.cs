using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using EasyChat.Models;

namespace EasyChat.Networking;

public sealed record DiscoveryBeacon(
    string App,
    int ProtocolVersion,
    Guid PeerId,
    string DisplayName,
    string MachineName,
    int TcpPort,
    string Workgroup);

/// <summary>
/// Discovers EasyChat peers on the local network using UDP presence broadcasts.
/// Replaces legacy SMB/WinNT Workgroup enumeration for reliable Windows 10/11 discovery.
/// </summary>
public sealed class LanDiscoveryService : IDisposable
{
    public const int DefaultDiscoveryPort = 10001;
    private static readonly TimeSpan BroadcastInterval = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan PeerExpiration = TimeSpan.FromSeconds(15);

    private readonly Guid _localPeerId;
    private readonly int _discoveryPort;
    private readonly ConcurrentDictionary<Guid, PeerInfo> _discoveredPeers = new();

    private UdpClient? _udpClient;
    private CancellationTokenSource? _cts;
    private Task? _listenTask;
    private Task? _broadcastTask;

    private string _displayName = Environment.MachineName;
    private string _workgroup = "WORKGROUP";
    private int _tcpPort = 10000;
    private bool _disposed;

    public event Action<PeerInfo>? PeerDiscoveredOrUpdated;
    public event Action<Guid>? PeerExpired;
    public event Action<LogLevel, string>? LogMessage;

    public LanDiscoveryService(Guid localPeerId, int discoveryPort = DefaultDiscoveryPort)
    {
        _localPeerId = localPeerId;
        _discoveryPort = discoveryPort;
    }

    public IReadOnlyList<PeerInfo> GetPeers() => _discoveredPeers.Values.OrderBy(p => p.DisplayLabel).ToList();

    public void UpdateLocalIdentity(string displayName, string workgroup, int tcpPort)
    {
        _displayName = string.IsNullOrWhiteSpace(displayName) ? Environment.MachineName : displayName.Trim();
        _workgroup = string.IsNullOrWhiteSpace(workgroup) ? "WORKGROUP" : workgroup.Trim().ToUpperInvariant();
        _tcpPort = tcpPort;
    }

    public void Start(string displayName, string workgroup, int tcpPort)
    {
        Stop();
        UpdateLocalIdentity(displayName, workgroup, tcpPort);

        _cts = new CancellationTokenSource();

        try
        {
            _udpClient = new UdpClient();
            _udpClient.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _udpClient.ExclusiveAddressUse = false;
            _udpClient.EnableBroadcast = true;
            _udpClient.Client.Bind(new IPEndPoint(IPAddress.Any, _discoveryPort));

            // Suppress Windows SIO_UDP_CONNRESET ICMP port-unreachable errors on UDP receive.
            try
            {
                const int sioUdpConnReset = -1744830452;
                _udpClient.Client.IOControl((IOControlCode)sioUdpConnReset, [0, 0, 0, 0], null);
            }
            catch
            {
                // Non-critical on non-Windows or restricted sockets.
            }

            LogMessage?.Invoke(LogLevel.Info, $"LAN peer discovery active on UDP port {_discoveryPort} (Workgroup: {_workgroup}).");
        }
        catch (Exception ex)
        {
            LogMessage?.Invoke(LogLevel.Warning, $"UDP discovery could not bind port {_discoveryPort}: {ex.Message}. Manual IP connections remain available.");
            _udpClient?.Dispose();
            _udpClient = null;
            return;
        }

        var token = _cts.Token;
        _listenTask = Task.Run(() => ListenLoopAsync(token), token);
        _broadcastTask = Task.Run(() => BroadcastLoopAsync(token), token);
    }

    public async Task BroadcastNowAsync()
    {
        var client = _udpClient;
        if (client is null || _disposed)
        {
            return;
        }

        var beacon = new DiscoveryBeacon(
            App: "EasyChat",
            ProtocolVersion: 1,
            PeerId: _localPeerId,
            DisplayName: _displayName,
            MachineName: Environment.MachineName,
            TcpPort: _tcpPort,
            Workgroup: _workgroup);

        var bytes = JsonSerializer.SerializeToUtf8Bytes(beacon);

        foreach (var target in GetBroadcastTargets())
        {
            try
            {
                await client.SendAsync(bytes, bytes.Length, new IPEndPoint(target, _discoveryPort)).ConfigureAwait(false);
            }
            catch
            {
                // Ignore unreachable interface broadcast errors.
            }
        }
    }

    public void Stop()
    {
        try
        {
            _cts?.Cancel();
        }
        catch
        {
        }

        try
        {
            _udpClient?.Close();
            _udpClient?.Dispose();
        }
        catch
        {
        }

        _udpClient = null;
        _cts?.Dispose();
        _cts = null;
        _discoveredPeers.Clear();
    }

    public static bool TryParseBeacon(ReadOnlySpan<byte> data, out DiscoveryBeacon? beacon)
    {
        beacon = null;
        try
        {
            var parsed = JsonSerializer.Deserialize<DiscoveryBeacon>(data);
            if (parsed is null ||
                !string.Equals(parsed.App, "EasyChat", StringComparison.Ordinal) ||
                parsed.PeerId == Guid.Empty ||
                parsed.TcpPort is < 1 or > 65535)
            {
                return false;
            }

            beacon = parsed;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task ListenLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var client = _udpClient;
            if (client is null)
            {
                break;
            }

            try
            {
                var result = await client.ReceiveAsync(cancellationToken).ConfigureAwait(false);
                HandleBeacon(result.Buffer, result.RemoteEndPoint.Address);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }
    }

    private async Task BroadcastLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await BroadcastNowAsync().ConfigureAwait(false);
            PruneExpiredPeers();

            try
            {
                await Task.Delay(BroadcastInterval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    internal void HandleBeacon(ReadOnlySpan<byte> payload, IPAddress sourceAddress)
    {
        if (!TryParseBeacon(payload, out var beacon) || beacon is null)
        {
            return;
        }

        if (beacon.PeerId == _localPeerId)
        {
            return;
        }

        if (!string.Equals(beacon.Workgroup, _workgroup, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var ipString = sourceAddress.IsIPv4MappedToIPv6
            ? sourceAddress.MapToIPv4().ToString()
            : sourceAddress.ToString();

        var peer = _discoveredPeers.AddOrUpdate(
            beacon.PeerId,
            _ => new PeerInfo
            {
                PeerId = beacon.PeerId,
                DisplayName = beacon.DisplayName,
                MachineName = beacon.MachineName,
                IpAddress = ipString,
                Port = beacon.TcpPort,
                Workgroup = beacon.Workgroup.ToUpperInvariant(),
                LastSeenUtc = DateTime.UtcNow,
                IsManual = false
            },
            (_, existing) =>
            {
                existing.DisplayName = beacon.DisplayName;
                existing.MachineName = beacon.MachineName;
                existing.IpAddress = ipString;
                existing.Port = beacon.TcpPort;
                existing.Workgroup = beacon.Workgroup.ToUpperInvariant();
                existing.LastSeenUtc = DateTime.UtcNow;
                return existing;
            });

        PeerDiscoveredOrUpdated?.Invoke(peer);
    }

    private void PruneExpiredPeers()
    {
        var cutoff = DateTime.UtcNow - PeerExpiration;
        foreach (var kvp in _discoveredPeers)
        {
            if (kvp.Value.LastSeenUtc < cutoff && _discoveredPeers.TryRemove(kvp.Key, out _))
            {
                PeerExpired?.Invoke(kvp.Key);
            }
        }
    }

    private static IEnumerable<IPAddress> GetBroadcastTargets()
    {
        var targets = new HashSet<IPAddress> { IPAddress.Broadcast, IPAddress.Loopback };

        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                var props = nic.GetIPProperties();
                foreach (var uni in props.UnicastAddresses)
                {
                    if (uni.Address.AddressFamily != AddressFamily.InterNetwork || uni.IPv4Mask is null)
                    {
                        continue;
                    }

                    var ipBytes = uni.Address.GetAddressBytes();
                    var maskBytes = uni.IPv4Mask.GetAddressBytes();
                    var broadcastBytes = new byte[4];
                    for (var i = 0; i < 4; i++)
                    {
                        broadcastBytes[i] = (byte)(ipBytes[i] | ~maskBytes[i]);
                    }

                    targets.Add(new IPAddress(broadcastBytes));
                }
            }
        }
        catch
        {
            // Fall back to global broadcast + loopback.
        }

        return targets;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
    }
}
