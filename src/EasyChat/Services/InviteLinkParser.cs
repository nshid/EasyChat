using System.Net;

namespace EasyChat.Services;

public sealed record ParsedPeerAddress(
    string Host,
    int Port,
    string? Workgroup);

/// <summary>
/// Formats and parses EasyChat connection addresses for both LAN and Internet peers:
/// - easychat://host:port?group=WORKGROUP
/// - host:port or [ipv6]:port
/// - bare hostname or IPv4/IPv6 (using default port)
/// </summary>
public static class InviteLinkParser
{
    public const string Scheme = "easychat";

    public static string CreateInviteLink(string host, int port, string? workgroup = null)
    {
        var trimmedHost = host.Trim();
        var formattedHost = IPAddress.TryParse(trimmedHost, out var ip) &&
                            ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6
            ? $"[{trimmedHost}]"
            : trimmedHost;

        var group = string.IsNullOrWhiteSpace(workgroup) ? null : Uri.EscapeDataString(workgroup.Trim().ToUpperInvariant());
        return group is null
            ? $"{Scheme}://{formattedHost}:{port}"
            : $"{Scheme}://{formattedHost}:{port}?group={group}";
    }

    public static bool TryParse(string? rawInput, int defaultPort, out ParsedPeerAddress? parsed)
    {
        parsed = null;
        if (string.IsNullOrWhiteSpace(rawInput))
        {
            return false;
        }

        var input = rawInput.Trim();

        // 1. easychat:// URI form
        if (input.StartsWith($"{Scheme}://", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(input, UriKind.Absolute, out var uri) || string.IsNullOrWhiteSpace(uri.Host))
            {
                return false;
            }

            var port = uri.IsDefaultPort || uri.Port <= 0 ? defaultPort : uri.Port;
            if (port is < 1 or > 65535)
            {
                return false;
            }

            string? group = null;
            if (!string.IsNullOrWhiteSpace(uri.Query))
            {
                foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
                {
                    var parts = pair.Split('=', 2);
                    if (parts.Length == 2 && parts[0].Equals("group", StringComparison.OrdinalIgnoreCase))
                    {
                        group = Uri.UnescapeDataString(parts[1]).Trim().ToUpperInvariant();
                    }
                }
            }

            var host = uri.Host.Trim('[', ']');
            parsed = new ParsedPeerAddress(host, port, string.IsNullOrWhiteSpace(group) ? null : group);
            return true;
        }

        // 2. Bracketed IPv6 with optional port: [2001:db8::1]:10000
        if (input.StartsWith('['))
        {
            var closeIdx = input.IndexOf(']');
            if (closeIdx <= 1)
            {
                return false;
            }

            var ipv6 = input[1..closeIdx];
            if (!IPAddress.TryParse(ipv6, out _))
            {
                return false;
            }

            var remainder = input[(closeIdx + 1)..];
            var port = defaultPort;
            if (remainder.StartsWith(':'))
            {
                if (!int.TryParse(remainder[1..], out port) || port is < 1 or > 65535)
                {
                    return false;
                }
            }
            else if (!string.IsNullOrEmpty(remainder))
            {
                return false;
            }

            parsed = new ParsedPeerAddress(ipv6, port, null);
            return true;
        }

        // 3. Bare IPv6 address (contains multiple colons)
        if (IPAddress.TryParse(input, out var bareIp))
        {
            parsed = new ParsedPeerAddress(bareIp.ToString(), defaultPort, null);
            return true;
        }

        // 4. host:port
        var lastColon = input.LastIndexOf(':');
        if (lastColon > 0 && lastColon < input.Length - 1)
        {
            var hostPart = input[..lastColon].Trim();
            var portPart = input[(lastColon + 1)..].Trim();
            if (!string.IsNullOrWhiteSpace(hostPart) &&
                int.TryParse(portPart, out var parsedPort) &&
                parsedPort is >= 1 and <= 65535 &&
                IsValidHostToken(hostPart))
            {
                parsed = new ParsedPeerAddress(hostPart, parsedPort, null);
                return true;
            }

            return false;
        }

        // 5. Bare hostname or IPv4
        if (IsValidHostToken(input))
        {
            parsed = new ParsedPeerAddress(input, defaultPort, null);
            return true;
        }

        return false;
    }

    private static bool IsValidHostToken(string host)
    {
        if (host.Length > 253 || host.Any(char.IsWhiteSpace))
        {
            return false;
        }

        return Uri.CheckHostName(host) != UriHostNameType.Unknown;
    }
}
