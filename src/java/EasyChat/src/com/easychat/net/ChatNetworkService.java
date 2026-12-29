package com.easychat.net;

import com.easychat.util.JsonUtil;

import java.io.*;
import java.net.*;
import java.nio.file.*;
import java.security.GeneralSecurityException;
import java.time.Instant;
import java.util.*;
import java.util.concurrent.*;
import java.util.concurrent.atomic.AtomicLong;

/**
 * Pure JDK TCP peer-to-peer chat, relay, typing, and SHA-256 verified file transfer engine.
 * Fully interoperable with the .NET 8 Windows EasyChat client.
 */
public final class ChatNetworkService implements AutoCloseable {
    private static final int CHUNK_SIZE = 64 * 1024;
    private static final int MAX_RELAY_HOPS = 3;

    public static final class Settings {
        public String displayName = defaultHostName();
        public String workgroup = "WORKGROUP";
        public String masterIp = "";
        public int port = 10000;
        public Path downloadFolder = defaultDownloadFolder();
        public boolean useEncryption = true;
        public boolean useCompression = true;
        public boolean enableRelay = true;
        public boolean enableInternetAccess = true;
        public String publicHostOverride = "";
        public boolean autoAcceptFiles = false;
        public boolean muteNotifications = false;
        public boolean darkMode = false;

        private static String defaultHostName() {
            try { return InetAddress.getLocalHost().getHostName(); } catch (Exception e) { return "EasyChat-Java"; }
        }

        public static Path defaultDownloadFolder() {
            return Paths.get(System.getProperty("user.home"), "Documents", "EasyChat");
        }
    }

    public static final class ReceivedFile {
        public final String transferId;
        public final String fileName;
        public final String senderName;
        public final String sourceEndpoint;
        public final long totalBytes;
        public final String expectedSha256;
        public final Path tempFile;
        public volatile long receivedBytes;
        public volatile boolean completed;
        public volatile boolean verified;
        public volatile boolean canceled;
        public volatile Path savedPath;

        public ReceivedFile(String transferId, String fileName, String senderName, String sourceEndpoint,
                            long totalBytes, String expectedSha256, Path tempDir) throws IOException {
            this.transferId = transferId;
            this.fileName = sanitizeFileName(fileName);
            this.senderName = senderName;
            this.sourceEndpoint = sourceEndpoint;
            this.totalBytes = Math.max(0, totalBytes);
            this.expectedSha256 = expectedSha256 == null ? "" : expectedSha256;
            Files.createDirectories(tempDir);
            String hashPrefix = this.expectedSha256.isEmpty()
                    ? transferId
                    : this.expectedSha256.substring(0, Math.min(16, this.expectedSha256.length())).toLowerCase(Locale.ROOT);
            this.tempFile = tempDir.resolve(hashPrefix + "_" + this.fileName + ".part");
            long existing = 0;
            if (Files.exists(this.tempFile)) {
                long len = Files.size(this.tempFile);
                if (len > 0 && len < this.totalBytes) existing = len;
            }
            this.receivedBytes = existing;
            if (existing == 0) Files.write(this.tempFile, new byte[0]);
        }

        public synchronized void writeChunk(long offset, byte[] data) throws IOException {
            try (RandomAccessFile raf = new RandomAccessFile(tempFile.toFile(), "rw")) {
                raf.seek(offset);
                raf.write(data);
            }
            receivedBytes = Math.min(totalBytes, receivedBytes + data.length);
        }

        public void saveTo(Path dest) throws IOException {
            if (dest.getParent() != null) Files.createDirectories(dest.getParent());
            Files.copy(tempFile, dest, StandardCopyOption.REPLACE_EXISTING);
            this.savedPath = dest;
        }

        public void cleanup() {
            try { Files.deleteIfExists(tempFile); } catch (IOException ignored) {}
        }

        public static String sanitizeFileName(String raw) {
            if (raw == null || raw.isBlank()) return "received_file";
            String name = Paths.get(raw).getFileName().toString().trim();
            return name.replaceAll("[\\\\/:*?\"<>|]", "_");
        }
    }

    public interface Events {
        void onChatMessage(String senderName, String text, String timestampIso, boolean isLocal);
        void onSystemMessage(String text);
        void onPeerConnected(String endpoint, String displayName, String ip, int port);
        void onPeerDisconnected(String endpoint, String displayName);
        void onTypingChanged(String senderName, boolean isTyping);
        boolean confirmIncomingFile(String fileName, long totalBytes, String senderName, String endpoint);
        void onFileStarted(ReceivedFile file);
        void onFileProgress(ReceivedFile file);
        void onFileCompleted(ReceivedFile file);
        void onLog(String level, String message);
    }

    public final String localPeerId = UUID.randomUUID().toString();
    private final Path tempDir;
    private final ConcurrentHashMap<String, PeerConnection> connections = new ConcurrentHashMap<>();
    private final ConcurrentHashMap<String, Long> seenMessageIds = new ConcurrentHashMap<>();
    private final ConcurrentHashMap<String, CompletableFuture<Long>> pendingOffers = new ConcurrentHashMap<>();
    private final ConcurrentHashMap<String, ReceivedFile> incomingFiles = new ConcurrentHashMap<>();
    private final AtomicLong sendIndex = new AtomicLong(0);

    private volatile Settings settings;
    private ServerSocket serverSocket;
    private volatile boolean running;
    private volatile int boundPort;
    private Events events;

    public ChatNetworkService(Settings settings, Path tempDir) {
        this.settings = settings;
        this.tempDir = tempDir;
    }

    public void setEvents(Events events) {
        this.events = events;
    }

    public void updateSettings(Settings s) {
        this.settings = s;
    }

    public int getBoundPort() {
        return boundPort;
    }

    public boolean isListening() {
        return running && serverSocket != null && !serverSocket.isClosed();
    }

    public void startListening(int requestedPort) throws IOException {
        stopListening();
        try {
            serverSocket = new ServerSocket(requestedPort);
        } catch (IOException ex) {
            if (requestedPort != 0) {
                serverSocket = new ServerSocket(0);
                log("WARNING", "Port " + requestedPort + " unavailable. Listening on fallback port " + serverSocket.getLocalPort());
            } else {
                throw ex;
            }
        }
        boundPort = serverSocket.getLocalPort();
        running = true;
        log("INFO", "TCP listener started on port " + boundPort + ".");

        Thread acceptThread = new Thread(this::acceptLoop, "EasyChat-Accept");
        acceptThread.setDaemon(true);
        acceptThread.start();

        Thread keepAliveThread = new Thread(this::keepAliveLoop, "EasyChat-KeepAlive");
        keepAliveThread.setDaemon(true);
        keepAliveThread.start();
    }

    public void stopListening() {
        running = false;
        if (serverSocket != null) {
            try { serverSocket.close(); } catch (IOException ignored) {}
            serverSocket = null;
        }
        boundPort = 0;
        for (PeerConnection c : connections.values()) c.close();
        connections.clear();
    }

    public PeerConnection connectToPeer(String host, int port) throws Exception {
        String key = host.trim() + ":" + port;
        PeerConnection existing = connections.get(key);
        if (existing != null && !existing.socket.isClosed()) {
            return existing;
        }
        Socket sock = new Socket();
        sock.connect(new InetSocketAddress(host.trim(), port), 10_000);
        sock.setTcpNoDelay(true);
        sock.setKeepAlive(true);

        PeerConnection conn = new PeerConnection(sock, host.trim(), port, settings.useEncryption);
        connections.put(conn.endpointKey, conn);
        log("INFO", "Connected to peer " + conn.endpointKey + ".");

        Thread readThread = new Thread(() -> readLoop(conn), "EasyChat-Read-" + conn.endpointKey);
        readThread.setDaemon(true);
        readThread.start();

        initiateHandshake(conn);
        if (events != null) events.onPeerConnected(conn.endpointKey, conn.displayName, conn.ip, conn.port);
        return conn;
    }

    public void disconnectPeer(String endpointKey) {
        PeerConnection conn = connections.remove(endpointKey);
        if (conn == null) return;
        try {
            Map<String, Object> disc = new LinkedHashMap<>();
            disc.put("PeerId", localPeerId);
            disc.put("DisplayName", settings.displayName);
            sendPacket(conn, PacketCodec.TYPE_DISCONNECT, disc, null);
        } catch (Exception ignored) {
        } finally {
            conn.close();
            if (events != null) events.onPeerDisconnected(conn.endpointKey, conn.displayName);
        }
    }

    public void sendChatMessage(String text, String targetEndpoint) throws Exception {
        String trimmed = text == null ? "" : text.trim();
        if (trimmed.isEmpty()) return;

        String msgId = UUID.randomUUID().toString();
        String nowIso = Instant.now().toString();
        long idx = sendIndex.incrementAndGet();
        seenMessageIds.put(msgId, System.currentTimeMillis());

        Map<String, Object> payload = new LinkedHashMap<>();
        payload.put("MessageId", msgId);
        payload.put("SenderId", localPeerId);
        payload.put("SenderName", settings.displayName);
        payload.put("Text", trimmed);
        payload.put("TimestampUtc", nowIso);
        payload.put("MessageIndex", idx);
        payload.put("RelayCount", 0);

        List<PeerConnection> targets = new ArrayList<>();
        if (targetEndpoint != null && connections.containsKey(targetEndpoint)) {
            targets.add(connections.get(targetEndpoint));
        }
        if (settings.enableRelay || targets.isEmpty()) {
            for (PeerConnection c : connections.values()) {
                if (!targets.contains(c)) targets.add(c);
            }
        }
        if (targets.isEmpty()) {
            throw new IllegalStateException("No peer connected. Select a peer or connect via Internet / IP.");
        }

        for (PeerConnection conn : targets) {
            sendPacket(conn, PacketCodec.TYPE_CHAT_MESSAGE, payload, null);
        }

        if (events != null) {
            events.onChatMessage(settings.displayName, trimmed, nowIso, true);
        }
    }

    public void sendTyping(boolean isTyping) {
        Map<String, Object> payload = new LinkedHashMap<>();
        payload.put("SenderId", localPeerId);
        payload.put("SenderName", settings.displayName);
        payload.put("IsTyping", isTyping);
        for (PeerConnection conn : connections.values()) {
            try { sendPacket(conn, PacketCodec.TYPE_TYPING_INDICATOR, payload, null); } catch (Exception ignored) {}
        }
    }

    public boolean sendFile(Path filePath, String targetEndpoint, java.util.function.DoubleConsumer progressCb) throws Exception {
        PeerConnection conn = connections.get(targetEndpoint);
        if (conn == null) throw new IllegalStateException("Target peer is not connected.");

        String fileName = filePath.getFileName().toString();
        long totalBytes = Files.size(filePath);
        String sha256 = CryptoCompressionPipeline.computeFileSha256(filePath);
        String transferId = UUID.randomUUID().toString();

        CompletableFuture<Long> offerResp = new CompletableFuture<>();
        pendingOffers.put(transferId, offerResp);

        Map<String, Object> offer = new LinkedHashMap<>();
        offer.put("TransferId", transferId);
        offer.put("FileName", fileName);
        offer.put("TotalBytes", totalBytes);
        offer.put("Sha256Hash", sha256);
        offer.put("SenderId", localPeerId);
        offer.put("SenderName", settings.displayName);

        sendPacket(conn, PacketCodec.TYPE_FILE_OFFER, offer, null);
        long resumeOffset = offerResp.get(60, TimeUnit.SECONDS);
        pendingOffers.remove(transferId);
        if (resumeOffset < 0) return false;
        resumeOffset = Math.min(resumeOffset, totalBytes);

        if (totalBytes > 0 && resumeOffset < totalBytes) {
            byte[] buf = new byte[CHUNK_SIZE];
            long offset = resumeOffset;
            try (RandomAccessFile raf = new RandomAccessFile(filePath.toFile(), "r")) {
                raf.seek(resumeOffset);
                int read;
                while ((read = raf.read(buf)) > 0) {
                    byte[] chunk = read == buf.length ? buf : Arrays.copyOf(buf, read);
                    Map<String, Object> hdr = new LinkedHashMap<>();
                    hdr.put("TransferId", transferId);
                    hdr.put("Offset", offset);
                    hdr.put("Length", read);
                    sendPacket(conn, PacketCodec.TYPE_FILE_CHUNK, hdr, chunk);
                    offset += read;
                    if (progressCb != null) progressCb.accept((double) offset / totalBytes);
                }
            }
        }

        Map<String, Object> complete = new LinkedHashMap<>();
        complete.put("TransferId", transferId);
        complete.put("Sha256Hash", sha256);
        sendPacket(conn, PacketCodec.TYPE_FILE_COMPLETE, complete, null);
        if (progressCb != null) progressCb.accept(1.0);
        log("INFO", "Completed sending '" + fileName + "' (" + totalBytes + " B) to " + conn.displayName + ".");
        return true;
    }

    private void acceptLoop() {
        while (running && serverSocket != null && !serverSocket.isClosed()) {
            try {
                Socket sock = serverSocket.accept();
                sock.setTcpNoDelay(true);
                sock.setKeepAlive(true);
                String ip = sock.getInetAddress().getHostAddress();
                int port = sock.getPort();
                PeerConnection conn = new PeerConnection(sock, ip, port, settings.useEncryption);
                connections.put(conn.endpointKey, conn);
                log("INFO", "Accepted TCP connection from " + conn.endpointKey + ".");

                Thread rt = new Thread(() -> readLoop(conn), "EasyChat-Read-" + conn.endpointKey);
                rt.setDaemon(true);
                rt.start();

                Thread ht = new Thread(() -> {
                    try { initiateHandshake(conn); } catch (Exception ex) { log("ERROR", "Handshake failed: " + ex.getMessage()); }
                }, "EasyChat-Handshake-" + conn.endpointKey);
                ht.setDaemon(true);
                ht.start();
            } catch (Exception ignored) {
                if (!running) break;
            }
        }
    }

    private void keepAliveLoop() {
        while (running) {
            try { Thread.sleep(25_000); } catch (InterruptedException e) { break; }
            Map<String, Object> ping = Map.of("TimestampTicks", System.currentTimeMillis());
            for (PeerConnection c : connections.values()) {
                if (!c.socket.isClosed()) {
                    try { sendPacket(c, PacketCodec.TYPE_PING, ping, null); } catch (Exception ignored) {}
                }
            }
        }
    }

    private void initiateHandshake(PeerConnection conn) throws Exception {
        if (conn.useEncryption) {
            Map<String, Object> kx = new LinkedHashMap<>();
            kx.put("PublicKeySpkiBase64", Base64.getEncoder().encodeToString(conn.ecdh.publicKeySpki()));
            kx.put("SaltBase64", Base64.getEncoder().encodeToString(conn.ecdh.salt()));
            synchronized (conn.writeLock) {
                PacketCodec.writeFrame(conn.out, PacketCodec.TYPE_KEY_EXCHANGE, kx, null, false, false, null);
            }
            conn.sessionKeyFuture.get(10, TimeUnit.SECONDS);
        }

        Map<String, Object> hello = new LinkedHashMap<>();
        hello.put("PeerId", localPeerId);
        hello.put("DisplayName", settings.displayName);
        hello.put("MachineName", InetAddress.getLocalHost().getHostName());
        hello.put("ListeningPort", boundPort);
        hello.put("Workgroup", settings.workgroup);
        sendPacket(conn, PacketCodec.TYPE_HELLO, hello, null);
    }

    private void readLoop(PeerConnection conn) {
        try {
            while (running && !conn.socket.isClosed()) {
                PacketCodec.DecodedPacket pkt = PacketCodec.readFrame(conn.in, conn.sessionKey, conn.useEncryption);
                if (pkt == null) break;
                dispatchPacket(conn, pkt);
            }
        } catch (GeneralSecurityException ex) {
            log("ERROR", "Security error from " + conn.endpointKey + ": " + ex.getMessage());
            conn.sessionKeyFuture.completeExceptionally(ex);
        } catch (IOException ignored) {
        } catch (Exception ex) {
            if (running) log("ERROR", "Connection error with " + conn.endpointKey + ": " + ex.getMessage());
        } finally {
            connections.remove(conn.endpointKey);
            conn.close();
            if (events != null) events.onPeerDisconnected(conn.endpointKey, conn.displayName);
        }
    }

    private void dispatchPacket(PeerConnection conn, PacketCodec.DecodedPacket pkt) throws Exception {
        switch (pkt.type()) {
            case PacketCodec.TYPE_KEY_EXCHANGE -> {
                byte[] remotePub = Base64.getDecoder().decode(JsonUtil.str(pkt.header(), "PublicKeySpkiBase64", ""));
                byte[] remoteSalt = Base64.getDecoder().decode(JsonUtil.str(pkt.header(), "SaltBase64", ""));
                CryptoCompressionPipeline.DerivedSession derived = CryptoCompressionPipeline.deriveSessionKey(
                        conn.ecdh.keyPair(), conn.ecdh.publicKeySpki(), conn.ecdh.salt(), remotePub, remoteSalt);
                conn.sessionKey = derived.key();
                conn.sessionKeyFuture.complete(derived.key());
                log("INFO", "Secured session with " + conn.endpointKey + " using ECDH P-256 + AES-256-GCM (fingerprint: " + derived.fingerprint() + ").");
            }
            case PacketCodec.TYPE_HELLO -> {
                conn.displayName = JsonUtil.str(pkt.header(), "DisplayName", conn.ip);
                int listenPort = JsonUtil.numInt(pkt.header(), "ListeningPort", conn.port);
                if (listenPort > 0) conn.port = listenPort;
                log("INFO", "Handshake completed with '" + conn.displayName + "' (" + conn.endpointKey + ").");
                if (events != null) events.onPeerConnected(conn.endpointKey, conn.displayName, conn.ip, conn.port);
            }
            case PacketCodec.TYPE_CHAT_MESSAGE -> {
                String msgId = JsonUtil.str(pkt.header(), "MessageId", "");
                if (seenMessageIds.putIfAbsent(msgId, System.currentTimeMillis()) != null) return;
                String sender = JsonUtil.str(pkt.header(), "SenderName", conn.displayName);
                String text = JsonUtil.str(pkt.header(), "Text", "");
                String ts = JsonUtil.str(pkt.header(), "TimestampUtc", Instant.now().toString());
                int relayCount = JsonUtil.numInt(pkt.header(), "RelayCount", 0);
                if (events != null) events.onChatMessage(sender, text, ts, false);

                if (settings.enableRelay && relayCount < MAX_RELAY_HOPS) {
                    Map<String, Object> relayed = new LinkedHashMap<>(pkt.header());
                    relayed.put("RelayCount", relayCount + 1);
                    for (PeerConnection other : connections.values()) {
                        if (other != conn) {
                            try { sendPacket(other, PacketCodec.TYPE_CHAT_MESSAGE, relayed, null); } catch (Exception ignored) {}
                        }
                    }
                }
            }
            case PacketCodec.TYPE_TYPING_INDICATOR -> {
                String sender = JsonUtil.str(pkt.header(), "SenderName", conn.displayName);
                boolean typing = JsonUtil.bool(pkt.header(), "IsTyping", false);
                if (events != null) events.onTypingChanged(sender, typing);
            }
            case PacketCodec.TYPE_FILE_OFFER -> {
                String tid = JsonUtil.str(pkt.header(), "TransferId", "");
                String fname = JsonUtil.str(pkt.header(), "FileName", "file");
                long total = JsonUtil.numLong(pkt.header(), "TotalBytes", 0);
                String sha = JsonUtil.str(pkt.header(), "Sha256Hash", "");
                String sender = JsonUtil.str(pkt.header(), "SenderName", conn.displayName);
                boolean accept = settings.autoAcceptFiles || (events == null || events.confirmIncomingFile(fname, total, sender, conn.endpointKey));
                long resumeOffset = -1;
                if (accept) {
                    ReceivedFile rf = new ReceivedFile(tid, fname, sender, conn.endpointKey, total, sha, tempDir);
                    incomingFiles.put(tid, rf);
                    resumeOffset = rf.receivedBytes;
                    if (events != null) events.onFileStarted(rf);
                }
                Map<String, Object> resp = new LinkedHashMap<>();
                resp.put("TransferId", tid);
                resp.put("Accepted", accept);
                resp.put("Reason", accept ? "" : "Declined by recipient");
                resp.put("ResumeOffset", Math.max(0L, resumeOffset));
                sendPacket(conn, PacketCodec.TYPE_FILE_OFFER_RESPONSE, resp, null);
            }
            case PacketCodec.TYPE_FILE_OFFER_RESPONSE -> {
                String tid = JsonUtil.str(pkt.header(), "TransferId", "");
                boolean accepted = JsonUtil.bool(pkt.header(), "Accepted", false);
                long resumeOffset = JsonUtil.numLong(pkt.header(), "ResumeOffset", 0L);
                CompletableFuture<Long> fut = pendingOffers.remove(tid);
                if (fut != null) fut.complete(accepted ? resumeOffset : -1L);
            }
            case PacketCodec.TYPE_FILE_CHUNK -> {
                String tid = JsonUtil.str(pkt.header(), "TransferId", "");
                long offset = JsonUtil.numLong(pkt.header(), "Offset", 0);
                ReceivedFile rf = incomingFiles.get(tid);
                if (rf != null) {
                    rf.writeChunk(offset, pkt.binaryBody());
                    if (events != null) events.onFileProgress(rf);
                }
            }
            case PacketCodec.TYPE_FILE_COMPLETE -> {
                String tid = JsonUtil.str(pkt.header(), "TransferId", "");
                String expectedSha = JsonUtil.str(pkt.header(), "Sha256Hash", "");
                ReceivedFile rf = incomingFiles.remove(tid);
                if (rf != null) {
                    String actual = CryptoCompressionPipeline.computeFileSha256(rf.tempFile);
                    rf.verified = expectedSha.isEmpty() || expectedSha.equalsIgnoreCase(actual);
                    rf.completed = true;
                    if (rf.verified && settings.autoAcceptFiles && settings.downloadFolder != null) {
                        Path dest = uniqueDest(settings.downloadFolder, rf.fileName);
                        rf.saveTo(dest);
                    }
                    log("INFO", "Received '" + rf.fileName + "' (" + rf.totalBytes + " B, SHA-256 verified=" + rf.verified + ") from " + rf.senderName + ".");
                    if (events != null) events.onFileCompleted(rf);
                }
            }
            case PacketCodec.TYPE_DISCONNECT -> {
                connections.remove(conn.endpointKey);
                conn.close();
                if (events != null) events.onPeerDisconnected(conn.endpointKey, conn.displayName);
            }
            case PacketCodec.TYPE_PING -> sendPacket(conn, PacketCodec.TYPE_PONG, pkt.header(), null);
            default -> {}
        }
    }

    private void sendPacket(PeerConnection conn, int type, Map<String, Object> header, byte[] body) throws Exception {
        byte[] key = null;
        if (conn.useEncryption) {
            key = conn.sessionKeyFuture.get(10, TimeUnit.SECONDS);
        }
        synchronized (conn.writeLock) {
            PacketCodec.writeFrame(conn.out, type, header, body, settings.useCompression, conn.useEncryption, key);
        }
    }

    private static Path uniqueDest(Path folder, String name) throws IOException {
        Files.createDirectories(folder);
        Path candidate = folder.resolve(name);
        if (!Files.exists(candidate)) return candidate;
        int dot = name.lastIndexOf('.');
        String stem = dot > 0 ? name.substring(0, dot) : name;
        String ext = dot > 0 ? name.substring(dot) : "";
        for (int i = 1; i < 10_000; i++) {
            Path next = folder.resolve(stem + " (" + i + ")" + ext);
            if (!Files.exists(next)) return next;
        }
        return folder.resolve(stem + "_" + UUID.randomUUID() + ext);
    }

    private void log(String level, String msg) {
        if (events != null) events.onLog(level, msg);
    }

    @Override
    public void close() {
        stopListening();
        for (ReceivedFile f : incomingFiles.values()) f.cleanup();
        incomingFiles.clear();
    }

    public static final class PeerConnection implements Closeable {
        public final Socket socket;
        public final InputStream in;
        public final OutputStream out;
        public final String ip;
        public volatile int port;
        public final String endpointKey;
        public volatile String displayName;
        public final boolean useEncryption;
        public final CryptoCompressionPipeline.EphemeralKeyPair ecdh;
        public final CompletableFuture<byte[]> sessionKeyFuture = new CompletableFuture<>();
        public volatile byte[] sessionKey;
        public final Object writeLock = new Object();

        PeerConnection(Socket socket, String ip, int port, boolean useEncryption) throws IOException, GeneralSecurityException {
            this.socket = socket;
            this.in = socket.getInputStream();
            this.out = socket.getOutputStream();
            this.ip = ip;
            this.port = port;
            this.endpointKey = ip + ":" + port;
            this.displayName = ip;
            this.useEncryption = useEncryption;
            this.ecdh = useEncryption ? CryptoCompressionPipeline.createEphemeralSessionKeyPair() : null;
        }

        @Override
        public void close() {
            sessionKeyFuture.cancel(true);
            if (sessionKey != null) {
                Arrays.fill(sessionKey, (byte) 0);
                sessionKey = null;
            }
            try { socket.close(); } catch (IOException ignored) {}
        }
    }
}
