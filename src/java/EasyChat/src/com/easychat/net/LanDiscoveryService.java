package com.easychat.net;

import com.easychat.util.JsonUtil;

import java.net.*;
import java.nio.charset.StandardCharsets;
import java.util.*;
import java.util.concurrent.*;

/**
 * Discovers EasyChat peers on the local network using UDP presence broadcasts on port 10001.
 */
public final class LanDiscoveryService implements AutoCloseable {
    public static final int DEFAULT_DISCOVERY_PORT = 10001;

    public static final class DiscoveredPeer {
        public final String peerId;
        public volatile String displayName;
        public volatile String machineName;
        public volatile String ipAddress;
        public volatile int port;
        public volatile String workgroup;
        public volatile long lastSeenMillis;
        public volatile boolean isConnected;
        public volatile boolean isManual;

        public DiscoveredPeer(String peerId, String displayName, String machineName, String ipAddress, int port, String workgroup) {
            this.peerId = peerId;
            this.displayName = displayName;
            this.machineName = machineName;
            this.ipAddress = ipAddress;
            this.port = port;
            this.workgroup = workgroup;
            this.lastSeenMillis = System.currentTimeMillis();
        }

        public String endpoint() { return ipAddress + ":" + port; }

        public String shortName() {
            if (displayName != null && !displayName.isBlank()) return displayName;
            if (machineName != null && !machineName.isBlank()) return machineName;
            return endpoint();
        }

        @Override
        public String toString() {
            return shortName() + " (" + endpoint() + ")";
        }
    }

    public interface Listener {
        void onPeerDiscovered(DiscoveredPeer peer);
        void onPeerExpired(String peerId);
        void onLog(String level, String message);
    }

    private final String localPeerId;
    private final ConcurrentHashMap<String, DiscoveredPeer> peers = new ConcurrentHashMap<>();
    private DatagramSocket socket;
    private volatile boolean running;
    private volatile String displayName;
    private volatile String workgroup = "WORKGROUP";
    private volatile int tcpPort = 10000;
    private Listener listener;

    public LanDiscoveryService(String localPeerId) {
        this.localPeerId = localPeerId;
        try {
            this.displayName = InetAddress.getLocalHost().getHostName();
        } catch (Exception e) {
            this.displayName = "EasyChat-Java";
        }
    }

    public void setListener(Listener listener) {
        this.listener = listener;
    }

    public void updateIdentity(String displayName, String workgroup, int tcpPort) {
        this.displayName = (displayName == null || displayName.isBlank()) ? "EasyChat-Java" : displayName.trim();
        this.workgroup = (workgroup == null || workgroup.isBlank()) ? "WORKGROUP" : workgroup.trim().toUpperCase(Locale.ROOT);
        this.tcpPort = tcpPort;
    }

    public void start(String displayName, String workgroup, int tcpPort) {
        stop();
        updateIdentity(displayName, workgroup, tcpPort);

        try {
            socket = new DatagramSocket(null);
            socket.setReuseAddress(true);
            socket.setBroadcast(true);
            socket.bind(new InetSocketAddress(DEFAULT_DISCOVERY_PORT));
            running = true;
            if (listener != null) {
                listener.onLog("INFO", "LAN peer discovery active on UDP port " + DEFAULT_DISCOVERY_PORT + " (Workgroup: " + this.workgroup + ").");
            }
        } catch (Exception ex) {
            if (listener != null) {
                listener.onLog("WARNING", "UDP discovery could not bind port " + DEFAULT_DISCOVERY_PORT + ": " + ex.getMessage());
            }
            return;
        }

        Thread listenThread = new Thread(this::listenLoop, "EasyChat-Discovery-Listen");
        listenThread.setDaemon(true);
        listenThread.start();

        Thread broadcastThread = new Thread(this::broadcastLoop, "EasyChat-Discovery-Broadcast");
        broadcastThread.setDaemon(true);
        broadcastThread.start();
    }

    public void broadcastNow() {
        DatagramSocket s = socket;
        if (s == null || s.isClosed()) return;

        Map<String, Object> beacon = new LinkedHashMap<>();
        beacon.put("App", "EasyChat");
        beacon.put("ProtocolVersion", 1);
        beacon.put("PeerId", localPeerId);
        beacon.put("DisplayName", displayName);
        beacon.put("MachineName", getMachineName());
        beacon.put("TcpPort", tcpPort);
        beacon.put("Workgroup", workgroup);

        byte[] data = JsonUtil.stringify(beacon).getBytes(StandardCharsets.UTF_8);

        for (InetAddress target : getBroadcastTargets()) {
            try {
                DatagramPacket pkt = new DatagramPacket(data, data.length, target, DEFAULT_DISCOVERY_PORT);
                s.send(pkt);
            } catch (Exception ignored) {
            }
        }
    }

    public void stop() {
        running = false;
        if (socket != null) {
            try { socket.close(); } catch (Exception ignored) {}
            socket = null;
        }
        peers.clear();
    }

    @Override
    public void close() {
        stop();
    }

    private void listenLoop() {
        byte[] buf = new byte[4096];
        while (running && socket != null && !socket.isClosed()) {
            try {
                DatagramPacket pkt = new DatagramPacket(buf, buf.length);
                socket.receive(pkt);
                String json = new String(pkt.getData(), pkt.getOffset(), pkt.getLength(), StandardCharsets.UTF_8);
                Map<String, Object> map = JsonUtil.parseObject(json);
                if (!"EasyChat".equals(JsonUtil.str(map, "App", ""))) continue;

                String peerId = JsonUtil.str(map, "PeerId", "");
                if (peerId.isEmpty() || peerId.equalsIgnoreCase(localPeerId)) continue;

                String group = JsonUtil.str(map, "Workgroup", "WORKGROUP").toUpperCase(Locale.ROOT);
                if (!group.equalsIgnoreCase(workgroup)) continue;

                int port = JsonUtil.numInt(map, "TcpPort", 10000);
                if (port < 1 || port > 65535) continue;

                String ip = pkt.getAddress().getHostAddress();
                String name = JsonUtil.str(map, "DisplayName", ip);
                String machine = JsonUtil.str(map, "MachineName", ip);

                DiscoveredPeer peer = peers.compute(peerId, (k, existing) -> {
                    if (existing == null) {
                        return new DiscoveredPeer(peerId, name, machine, ip, port, group);
                    }
                    existing.displayName = name;
                    existing.machineName = machine;
                    existing.ipAddress = ip;
                    existing.port = port;
                    existing.workgroup = group;
                    existing.lastSeenMillis = System.currentTimeMillis();
                    return existing;
                });

                if (listener != null) listener.onPeerDiscovered(peer);
            } catch (Exception ignored) {
                if (!running) break;
            }
        }
    }

    private void broadcastLoop() {
        while (running) {
            broadcastNow();
            long cutoff = System.currentTimeMillis() - 15_000;
            for (Map.Entry<String, DiscoveredPeer> e : peers.entrySet()) {
                if (e.getValue().lastSeenMillis < cutoff && peers.remove(e.getKey()) != null) {
                    if (listener != null) listener.onPeerExpired(e.getKey());
                }
            }
            try {
                Thread.sleep(4000);
            } catch (InterruptedException e) {
                break;
            }
        }
    }

    private static List<InetAddress> getBroadcastTargets() {
        Set<InetAddress> targets = new LinkedHashSet<>();
        try {
            targets.add(InetAddress.getByName("255.255.255.255"));
            targets.add(InetAddress.getLoopbackAddress());
            Enumeration<NetworkInterface> nics = NetworkInterface.getNetworkInterfaces();
            while (nics.hasMoreElements()) {
                NetworkInterface nic = nics.nextElement();
                if (!nic.isUp() || nic.isLoopback()) continue;
                for (InterfaceAddress ia : nic.getInterfaceAddresses()) {
                    if (ia.getBroadcast() != null) targets.add(ia.getBroadcast());
                }
            }
        } catch (Exception ignored) {
        }
        return new ArrayList<>(targets);
    }

    private static String getMachineName() {
        try {
            return InetAddress.getLocalHost().getHostName();
        } catch (Exception e) {
            return "EasyChat-Java";
        }
    }
}
