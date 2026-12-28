using EasyChat.Networking;
using EasyChat.Services;
using Xunit;

namespace EasyChat.Tests;

public sealed class InternetSupportTests
{
    [Fact]
    public void InviteLinkParser_RoundTripsIpv4HostnameAndIpv6Links()
    {
        var link = InviteLinkParser.CreateInviteLink("chat.example.com", 10443, "team_alpha");
        Assert.Equal("easychat://chat.example.com:10443?group=TEAM_ALPHA", link);

        Assert.True(InviteLinkParser.TryParse(link, 10000, out var parsed));
        Assert.NotNull(parsed);
        Assert.Equal("chat.example.com", parsed!.Host);
        Assert.Equal(10443, parsed.Port);
        Assert.Equal("TEAM_ALPHA", parsed.Workgroup);

        var ipv6Link = InviteLinkParser.CreateInviteLink("2001:db8::42", 10000);
        Assert.Equal("easychat://[2001:db8::42]:10000", ipv6Link);
        Assert.True(InviteLinkParser.TryParse(ipv6Link, 10000, out var parsedV6));
        Assert.Equal("2001:db8::42", parsedV6!.Host);
        Assert.Equal(10000, parsedV6.Port);
    }

    [Theory]
    [InlineData("203.0.113.10:12000", 10000, "203.0.113.10", 12000)]
    [InlineData("myhome.duckdns.org", 10000, "myhome.duckdns.org", 10000)]
    [InlineData("[2001:db8::1]:15000", 10000, "2001:db8::1", 15000)]
    [InlineData("192.168.1.50", 10000, "192.168.1.50", 10000)]
    public void InviteLinkParser_ParsesHostPortAndBareAddresses(string input, int fallbackPort, string expectedHost, int expectedPort)
    {
        Assert.True(InviteLinkParser.TryParse(input, fallbackPort, out var parsed));
        Assert.NotNull(parsed);
        Assert.Equal(expectedHost, parsed!.Host);
        Assert.Equal(expectedPort, parsed.Port);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("host:99999")]
    [InlineData("bad host name")]
    public void InviteLinkParser_RejectsMalformedInput(string input)
    {
        Assert.False(InviteLinkParser.TryParse(input, 10000, out _));
    }

    [Fact]
    public void UpnpPortMapper_ParsesSsdpLocationAndWanControlUrl()
    {
        const string ssdp =
            "HTTP/1.1 200 OK\r\n" +
            "CACHE-CONTROL: max-age=120\r\n" +
            "LOCATION: http://192.168.1.1:5000/rootDesc.xml\r\n" +
            "ST: urn:schemas-upnp-org:device:InternetGatewayDevice:1\r\n\r\n";

        var location = UpnpPortMapper.ParseLocationHeader(ssdp);
        Assert.Equal("http://192.168.1.1:5000/rootDesc.xml", location);

        const string xml =
            """
            <root xmlns="urn:schemas-upnp-org:device-1-0">
              <device>
                <serviceList>
                  <service>
                    <serviceType>urn:schemas-upnp-org:service:WANIPConnection:1</serviceType>
                    <controlURL>/ctl/IPConn</controlURL>
                  </service>
                </serviceList>
              </device>
            </root>
            """;

        var extracted = UpnpPortMapper.ExtractWanControlUrl(new Uri(location!), xml);
        Assert.NotNull(extracted);
        Assert.Equal("http://192.168.1.1:5000/ctl/IPConn", extracted!.Value.ControlUrl.AbsoluteUri);
        Assert.Equal("urn:schemas-upnp-org:service:WANIPConnection:1", extracted.Value.ServiceType);
    }
}
