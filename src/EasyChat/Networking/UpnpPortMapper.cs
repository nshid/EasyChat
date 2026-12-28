using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Xml.Linq;

namespace EasyChat.Networking;

public sealed record UpnpMappingResult(
    bool PortMapped,
    string? ExternalIpAddress,
    int ExternalPort,
    string StatusMessage);

/// <summary>
/// Pure .NET UPnP Internet Gateway Device (IGD) client for automatic router port forwarding
/// and external IPv4 discovery so EasyChat works seamlessly over the Internet without third-party DLLs.
/// </summary>
public sealed class UpnpPortMapper : IAsyncDisposable
{
    private static readonly IPAddress SsdpMulticastAddress = IPAddress.Parse("239.255.255.250");
    private const int SsdpPort = 1900;

    private static readonly string[] SearchTargets =
    [
        "urn:schemas-upnp-org:device:InternetGatewayDevice:1",
        "urn:schemas-upnp-org:service:WANIPConnection:1",
        "urn:schemas-upnp-org:service:WANPPPConnection:1"
    ];

    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(5) };

    private Uri? _controlUrl;
    private string? _serviceType;
    private int _mappedExternalPort;
    private string? _mappedInternalIp;

    public bool IsMapped => _controlUrl is not null && _mappedExternalPort > 0;
    public string? ExternalIpAddress { get; private set; }

    public async Task<UpnpMappingResult> TryMapPortAsync(int internalPort, int externalPort, CancellationToken cancellationToken = default)
    {
        var localIp = GetPrimaryLocalIpv4Address();
        string? externalIp = null;

        try
        {
            var gateway = await DiscoverGatewayControlAsync(cancellationToken).ConfigureAwait(false);
            if (gateway is not null && !string.IsNullOrWhiteSpace(localIp))
            {
                _controlUrl = gateway.Value.ControlUrl;
                _serviceType = gateway.Value.ServiceType;

                var mapped = await AddPortMappingAsync(
                    _controlUrl,
                    _serviceType,
                    externalPort,
                    internalPort,
                    localIp,
                    "EasyChat TCP",
                    cancellationToken).ConfigureAwait(false);

                externalIp = await GetExternalIpFromGatewayAsync(_controlUrl, _serviceType, cancellationToken).ConfigureAwait(false);

                if (mapped)
                {
                    _mappedExternalPort = externalPort;
                    _mappedInternalIp = localIp;
                    externalIp ??= await TryFetchPublicIpFallbackAsync(cancellationToken).ConfigureAwait(false);
                    ExternalIpAddress = externalIp;

                    return new UpnpMappingResult(
                        PortMapped: true,
                        ExternalIpAddress: externalIp,
                        ExternalPort: externalPort,
                        StatusMessage: externalIp is not null
                            ? $"UPnP active: {externalIp}:{externalPort} -> {localIp}:{internalPort}"
                            : $"UPnP mapped port {externalPort} -> {localIp}:{internalPort}");
                }
            }
        }
        catch
        {
            // Fall through to manual port-forwarding guidance + public IP lookup.
        }

        externalIp ??= await TryFetchPublicIpFallbackAsync(cancellationToken).ConfigureAwait(false);
        ExternalIpAddress = externalIp;

        return new UpnpMappingResult(
            PortMapped: false,
            ExternalIpAddress: externalIp,
            ExternalPort: externalPort,
            StatusMessage: externalIp is not null
                ? $"UPnP router not found. Public IP is {externalIp} — forward TCP port {externalPort} on your router for inbound Internet connections."
                : $"UPnP router not found. Forward TCP port {externalPort} on your router (or connect outbound to a peer's public address).");
    }

    public async Task RemoveMappingAsync(CancellationToken cancellationToken = default)
    {
        if (_controlUrl is null || string.IsNullOrWhiteSpace(_serviceType) || _mappedExternalPort <= 0)
        {
            return;
        }

        var controlUrl = _controlUrl;
        var serviceType = _serviceType;
        var port = _mappedExternalPort;

        _mappedExternalPort = 0;

        try
        {
            var body =
                $"""
                 <u:DeletePortMapping xmlns:u="{serviceType}">
                   <NewRemoteHost></NewRemoteHost>
                   <NewExternalPort>{port}</NewExternalPort>
                   <NewProtocol>TCP</NewProtocol>
                 </u:DeletePortMapping>
                 """;

            await SendSoapAsync(controlUrl, serviceType, "DeletePortMapping", body, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort unmapping during shutdown.
        }
    }

    public static string? GetPrimaryLocalIpv4Address()
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect("1.1.1.1", 53);
            if (socket.LocalEndPoint is IPEndPoint ep)
            {
                return ep.Address.ToString();
            }
        }
        catch
        {
        }

        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                foreach (var uni in nic.GetIPProperties().UnicastAddresses)
                {
                    if (uni.Address.AddressFamily == AddressFamily.InterNetwork &&
                        !IPAddress.IsLoopback(uni.Address))
                    {
                        return uni.Address.ToString();
                    }
                }
            }
        }
        catch
        {
        }

        return null;
    }

    public static async Task<string?> TryFetchPublicIpFallbackAsync(CancellationToken cancellationToken = default)
    {
        string[] endpoints =
        [
            "https://api.ipify.org",
            "https://ipv4.icanhazip.com"
        ];

        foreach (var url in endpoints)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(TimeSpan.FromSeconds(4));
                var text = (await SharedHttp.GetStringAsync(url, cts.Token).ConfigureAwait(false)).Trim();
                if (IPAddress.TryParse(text, out var parsed) && parsed.AddressFamily == AddressFamily.InterNetwork)
                {
                    return parsed.ToString();
                }
            }
            catch
            {
                // Try next endpoint.
            }
        }

        return null;
    }

    private static async Task<(Uri ControlUrl, string ServiceType)?> DiscoverGatewayControlAsync(CancellationToken cancellationToken)
    {
        using var udp = new UdpClient();
        udp.Client.ReceiveTimeout = 1500;
        var multicastEp = new IPEndPoint(SsdpMulticastAddress, SsdpPort);

        foreach (var st in SearchTargets)
        {
            var request =
                $"M-SEARCH * HTTP/1.1\r\n" +
                $"HOST: 239.255.255.250:1900\r\n" +
                $"MAN: \"ssdp:discover\"\r\n" +
                $"MX: 2\r\n" +
                $"ST: {st}\r\n\r\n";

            var bytes = Encoding.ASCII.GetBytes(request);
            await udp.SendAsync(bytes, bytes.Length, multicastEp).ConfigureAwait(false);
        }

        var seenLocations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(3));

        while (!timeoutCts.IsCancellationRequested)
        {
            try
            {
                var recv = await udp.ReceiveAsync(timeoutCts.Token).ConfigureAwait(false);
                var response = Encoding.ASCII.GetString(recv.Buffer);
                var location = ParseLocationHeader(response);
                if (string.IsNullOrWhiteSpace(location) || !seenLocations.Add(location))
                {
                    continue;
                }

                var control = await ParseGatewayDescriptionAsync(location, cancellationToken).ConfigureAwait(false);
                if (control is not null)
                {
                    return control;
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                break;
            }
        }

        return null;
    }

    internal static string? ParseLocationHeader(string ssdpResponse)
    {
        foreach (var line in ssdpResponse.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("LOCATION:", StringComparison.OrdinalIgnoreCase))
            {
                return trimmed["LOCATION:".Length..].Trim();
            }
        }

        return null;
    }

    private static async Task<(Uri ControlUrl, string ServiceType)?> ParseGatewayDescriptionAsync(string descriptionUrl, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(descriptionUrl, UriKind.Absolute, out var baseUri))
        {
            return null;
        }

        var xml = await SharedHttp.GetStringAsync(baseUri, cancellationToken).ConfigureAwait(false);
        return ExtractWanControlUrl(baseUri, xml);
    }

    internal static (Uri ControlUrl, string ServiceType)? ExtractWanControlUrl(Uri baseUri, string descriptionXml)
    {
        var doc = XDocument.Parse(descriptionXml);
        string[] acceptedServices =
        [
            "urn:schemas-upnp-org:service:WANIPConnection:1",
            "urn:schemas-upnp-org:service:WANIPConnection:2",
            "urn:schemas-upnp-org:service:WANPPPConnection:1"
        ];

        foreach (var service in doc.Descendants().Where(e => e.Name.LocalName == "service"))
        {
            var type = service.Elements().FirstOrDefault(e => e.Name.LocalName == "serviceType")?.Value?.Trim();
            var control = service.Elements().FirstOrDefault(e => e.Name.LocalName == "controlURL")?.Value?.Trim();
            if (type is not null && control is not null &&
                acceptedServices.Contains(type, StringComparer.OrdinalIgnoreCase))
            {
                var resolved = new Uri(baseUri, control);
                return (resolved, type);
            }
        }

        return null;
    }

    private static async Task<bool> AddPortMappingAsync(
        Uri controlUrl,
        string serviceType,
        int externalPort,
        int internalPort,
        string internalIp,
        string description,
        CancellationToken cancellationToken)
    {
        var body =
            $"""
             <u:AddPortMapping xmlns:u="{serviceType}">
               <NewRemoteHost></NewRemoteHost>
               <NewExternalPort>{externalPort}</NewExternalPort>
               <NewProtocol>TCP</NewProtocol>
               <NewInternalPort>{internalPort}</NewInternalPort>
               <NewInternalClient>{internalIp}</NewInternalClient>
               <NewEnabled>1</NewEnabled>
               <NewPortMappingDescription>{description}</NewPortMappingDescription>
               <NewLeaseDuration>0</NewLeaseDuration>
             </u:AddPortMapping>
             """;

        var response = await SendSoapAsync(controlUrl, serviceType, "AddPortMapping", body, cancellationToken).ConfigureAwait(false);
        return response.IsSuccessStatusCode;
    }

    private static async Task<string?> GetExternalIpFromGatewayAsync(Uri controlUrl, string serviceType, CancellationToken cancellationToken)
    {
        var body = $"""<u:GetExternalIPAddress xmlns:u="{serviceType}" />""";
        var response = await SendSoapAsync(controlUrl, serviceType, "GetExternalIPAddress", body, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        var xml = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var doc = XDocument.Parse(xml);
        var ip = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "NewExternalIPAddress")?.Value?.Trim();
        return IPAddress.TryParse(ip, out var parsed) ? parsed.ToString() : null;
    }

    private static async Task<HttpResponseMessage> SendSoapAsync(
        Uri controlUrl,
        string serviceType,
        string action,
        string actionBody,
        CancellationToken cancellationToken)
    {
        var envelope =
            $"""
             <?xml version="1.0"?>
             <s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/" s:encodingStyle="http://schemas.xmlsoap.org/soap/encoding/">
               <s:Body>
                 {actionBody}
               </s:Body>
             </s:Envelope>
             """;

        using var request = new HttpRequestMessage(HttpMethod.Post, controlUrl)
        {
            Content = new StringContent(envelope, Encoding.UTF8, "text/xml")
        };
        request.Headers.Add("SOAPAction", $"\"{serviceType}#{action}\"");

        return await SharedHttp.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await RemoveMappingAsync().ConfigureAwait(false);
    }
}
