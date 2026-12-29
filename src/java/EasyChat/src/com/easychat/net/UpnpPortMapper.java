package com.easychat.net;

import java.io.*;
import java.net.*;
import java.net.http.HttpClient;
import java.net.http.HttpRequest;
import java.net.http.HttpResponse;
import java.nio.charset.StandardCharsets;
import java.time.Duration;
import java.util.*;

/**
 * Pure JDK UPnP IGD router port mapper & public IPv4 lookup for Internet connectivity.
 */
public final class UpnpPortMapper {
    public record MappingResult(boolean portMapped, String externalIp, int externalPort, String message) {}

    private static final HttpClient HTTP = HttpClient.newBuilder().connectTimeout(Duration.ofSeconds(4)).build();

    private volatile URI controlUrl;
    private volatile String serviceType;
    private volatile int mappedExternalPort;

    public MappingResult tryMapPort(int internalPort, int externalPort) {
        String localIp = getPrimaryLocalIpv4();
        String externalIp = null;

        try {
            GatewayInfo gw = discoverGateway();
            if (gw != null && localIp != null) {
                this.controlUrl = gw.controlUrl;
                this.serviceType = gw.serviceType;

                boolean mapped = addPortMapping(gw.controlUrl, gw.serviceType, externalPort, internalPort, localIp);
                externalIp = getExternalIpFromGateway(gw.controlUrl, gw.serviceType);
                if (mapped) {
                    this.mappedExternalPort = externalPort;
                    if (externalIp == null) externalIp = tryFetchPublicIpFallback();
                    return new MappingResult(true, externalIp, externalPort,
                            externalIp != null
                                    ? "UPnP active: " + externalIp + ":" + externalPort + " -> " + localIp + ":" + internalPort
                                    : "UPnP mapped port " + externalPort + " -> " + localIp + ":" + internalPort);
                }
            }
        } catch (Exception ignored) {
        }

        if (externalIp == null) externalIp = tryFetchPublicIpFallback();
        return new MappingResult(false, externalIp, externalPort,
                externalIp != null
                        ? "UPnP router not found. Public IP is " + externalIp + " — forward TCP port " + externalPort + " for inbound Internet connections."
                        : "UPnP router not found. Forward TCP port " + externalPort + " on your router for inbound Internet connections.");
    }

    public void removeMapping() {
        URI url = controlUrl;
        String st = serviceType;
        int port = mappedExternalPort;
        mappedExternalPort = 0;
        if (url == null || st == null || port <= 0) return;

        try {
            String body = "<u:DeletePortMapping xmlns:u=\"" + st + "\">"
                    + "<NewRemoteHost></NewRemoteHost>"
                    + "<NewExternalPort>" + port + "</NewExternalPort>"
                    + "<NewProtocol>TCP</NewProtocol>"
                    + "</u:DeletePortMapping>";
            sendSoap(url, st, "DeletePortMapping", body);
        } catch (Exception ignored) {
        }
    }

    public static String getPrimaryLocalIpv4() {
        try (DatagramSocket s = new DatagramSocket()) {
            s.connect(InetAddress.getByName("1.1.1.1"), 53);
            return s.getLocalAddress().getHostAddress();
        } catch (Exception ignored) {
        }
        try {
            Enumeration<NetworkInterface> nics = NetworkInterface.getNetworkInterfaces();
            while (nics.hasMoreElements()) {
                NetworkInterface nic = nics.nextElement();
                if (!nic.isUp() || nic.isLoopback()) continue;
                Enumeration<InetAddress> addrs = nic.getInetAddresses();
                while (addrs.hasMoreElements()) {
                    InetAddress addr = addrs.nextElement();
                    if (addr instanceof Inet4Address && !addr.isLoopbackAddress()) {
                        return addr.getHostAddress();
                    }
                }
            }
        } catch (Exception ignored) {
        }
        return "127.0.0.1";
    }

    public static String tryFetchPublicIpFallback() {
        for (String endpoint : List.of("https://api.ipify.org", "https://ipv4.icanhazip.com")) {
            try {
                HttpRequest req = HttpRequest.newBuilder(URI.create(endpoint)).timeout(Duration.ofSeconds(4)).GET().build();
                HttpResponse<String> resp = HTTP.send(req, HttpResponse.BodyHandlers.ofString());
                if (resp.statusCode() == 200) {
                    String ip = resp.body().trim();
                    if (InetAddress.getByName(ip) instanceof Inet4Address) return ip;
                }
            } catch (Exception ignored) {
            }
        }
        return null;
    }

    public static String createInviteLink(String host, int port, String workgroup) {
        String h = host.trim();
        if (h.contains(":") && !h.startsWith("[")) h = "[" + h + "]";
        String g = (workgroup == null || workgroup.isBlank()) ? null : URLEncoder.encode(workgroup.trim().toUpperCase(Locale.ROOT), StandardCharsets.UTF_8);
        return g == null ? "easychat://" + h + ":" + port : "easychat://" + h + ":" + port + "?group=" + g;
    }

    public record ParsedAddress(String host, int port, String workgroup) {}

    public static ParsedAddress parseAddress(String rawInput, int defaultPort) {
        if (rawInput == null || rawInput.isBlank()) return null;
        String input = rawInput.trim();
        if (input.toLowerCase(Locale.ROOT).startsWith("easychat://")) {
            try {
                URI uri = URI.create(input);
                if (uri.getHost() == null || uri.getHost().isBlank()) return null;
                int port = uri.getPort() > 0 ? uri.getPort() : defaultPort;
                String group = null;
                if (uri.getQuery() != null) {
                    for (String pair : uri.getQuery().split("&")) {
                        String[] kv = pair.split("=", 2);
                        if (kv.length == 2 && kv[0].equalsIgnoreCase("group")) {
                            group = URLDecoder.decode(kv[1], StandardCharsets.UTF_8).trim().toUpperCase(Locale.ROOT);
                        }
                    }
                }
                return new ParsedAddress(uri.getHost().replace("[", "").replace("]", ""), port, group);
            } catch (Exception e) {
                return null;
            }
        }
        int colon = input.lastIndexOf(':');
        if (colon > 0 && !input.contains("]") && input.indexOf(':') == colon) {
            String host = input.substring(0, colon).trim();
            try {
                int port = Integer.parseInt(input.substring(colon + 1).trim());
                if (port >= 1 && port <= 65535 && !host.isBlank()) return new ParsedAddress(host, port, null);
            } catch (NumberFormatException ignored) {
                return null;
            }
        }
        if (input.contains(" ")) return null;
        return new ParsedAddress(input, defaultPort, null);
    }

    private record GatewayInfo(URI controlUrl, String serviceType) {}

    private static GatewayInfo discoverGateway() throws Exception {
        String[] targets = {
                "urn:schemas-upnp-org:device:InternetGatewayDevice:1",
                "urn:schemas-upnp-org:service:WANIPConnection:1",
                "urn:schemas-upnp-org:service:WANPPPConnection:1"
        };
        try (DatagramSocket udp = new DatagramSocket()) {
            udp.setSoTimeout(1500);
            InetAddress mcast = InetAddress.getByName("239.255.255.250");
            for (String st : targets) {
                String msg = "M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: " + st + "\r\n\r\n";
                byte[] b = msg.getBytes(StandardCharsets.US_ASCII);
                udp.send(new DatagramPacket(b, b.length, mcast, 1900));
            }
            byte[] buf = new byte[4096];
            long deadline = System.currentTimeMillis() + 2500;
            while (System.currentTimeMillis() < deadline) {
                try {
                    DatagramPacket resp = new DatagramPacket(buf, buf.length);
                    udp.receive(resp);
                    String text = new String(resp.getData(), 0, resp.getLength(), StandardCharsets.US_ASCII);
                    for (String line : text.split("\n")) {
                        if (line.trim().toUpperCase(Locale.ROOT).startsWith("LOCATION:")) {
                            String loc = line.trim().substring(9).trim();
                            GatewayInfo info = fetchControlUrl(URI.create(loc));
                            if (info != null) return info;
                        }
                    }
                } catch (SocketTimeoutException e) {
                    break;
                }
            }
        }
        return null;
    }

    private static GatewayInfo fetchControlUrl(URI descUri) throws Exception {
        HttpRequest req = HttpRequest.newBuilder(descUri).timeout(Duration.ofSeconds(3)).GET().build();
        HttpResponse<String> resp = HTTP.send(req, HttpResponse.BodyHandlers.ofString());
        if (resp.statusCode() != 200) return null;
        String xml = resp.body();
        for (String svc : List.of("urn:schemas-upnp-org:service:WANIPConnection:1", "urn:schemas-upnp-org:service:WANIPConnection:2", "urn:schemas-upnp-org:service:WANPPPConnection:1")) {
            int idx = xml.indexOf(svc);
            if (idx >= 0) {
                int ctrlStart = xml.indexOf("<controlURL>", idx);
                int ctrlEnd = ctrlStart >= 0 ? xml.indexOf("</controlURL>", ctrlStart) : -1;
                if (ctrlStart >= 0 && ctrlEnd > ctrlStart) {
                    String ctrl = xml.substring(ctrlStart + 12, ctrlEnd).trim();
                    return new GatewayInfo(descUri.resolve(ctrl), svc);
                }
            }
        }
        return null;
    }

    private static boolean addPortMapping(URI url, String st, int extPort, int intPort, String localIp) throws Exception {
        String body = "<u:AddPortMapping xmlns:u=\"" + st + "\">"
                + "<NewRemoteHost></NewRemoteHost>"
                + "<NewExternalPort>" + extPort + "</NewExternalPort>"
                + "<NewProtocol>TCP</NewProtocol>"
                + "<NewInternalPort>" + intPort + "</NewInternalPort>"
                + "<NewInternalClient>" + localIp + "</NewInternalClient>"
                + "<NewEnabled>1</NewEnabled>"
                + "<NewPortMappingDescription>EasyChat TCP</NewPortMappingDescription>"
                + "<NewLeaseDuration>0</NewLeaseDuration>"
                + "</u:AddPortMapping>";
        return sendSoap(url, st, "AddPortMapping", body).statusCode() == 200;
    }

    private static String getExternalIpFromGateway(URI url, String st) throws Exception {
        String body = "<u:GetExternalIPAddress xmlns:u=\"" + st + "\" />";
        HttpResponse<String> resp = sendSoap(url, st, "GetExternalIPAddress", body);
        if (resp.statusCode() != 200) return null;
        String xml = resp.body();
        int s = xml.indexOf("<NewExternalIPAddress>");
        int e = s >= 0 ? xml.indexOf("</NewExternalIPAddress>", s) : -1;
        return (s >= 0 && e > s) ? xml.substring(s + 22, e).trim() : null;
    }

    private static HttpResponse<String> sendSoap(URI url, String st, String action, String body) throws Exception {
        String env = "<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body>"
                + body + "</s:Body></s:Envelope>";
        HttpRequest req = HttpRequest.newBuilder(url)
                .timeout(Duration.ofSeconds(4))
                .header("Content-Type", "text/xml")
                .header("SOAPAction", "\"" + st + "#" + action + "\"")
                .POST(HttpRequest.BodyPublishers.ofString(env))
                .build();
        return HTTP.send(req, HttpResponse.BodyHandlers.ofString());
    }
}
