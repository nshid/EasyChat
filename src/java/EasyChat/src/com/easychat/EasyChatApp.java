package com.easychat;

import com.easychat.net.ChatNetworkService;
import com.easychat.net.LanDiscoveryService;
import com.easychat.net.UpnpPortMapper;
import com.easychat.util.JsonUtil;

import javax.imageio.ImageIO;
import javax.sound.sampled.*;
import javax.swing.*;
import javax.swing.border.EmptyBorder;
import javax.swing.event.HyperlinkEvent;
import java.awt.*;
import java.awt.datatransfer.DataFlavor;
import java.awt.datatransfer.StringSelection;
import java.awt.dnd.*;
import java.awt.event.*;
import java.io.*;
import java.net.URI;
import java.nio.charset.StandardCharsets;
import java.nio.file.*;
import java.time.*;
import java.time.format.DateTimeFormatter;
import java.util.*;
import java.util.List;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

/**
 * Cross-platform Java Swing edition of EasyChat (Windows, macOS, Linux).
 * Wire-compatible with EasyChat v1.0 (.NET 8 Windows).
 */
public final class EasyChatApp extends JFrame {
    private static final DateTimeFormatter TIME_FMT = DateTimeFormatter.ofPattern("h:mm a");
    private static final DateTimeFormatter LOG_FMT = DateTimeFormatter.ofPattern("HH:mm:ss");
    private static final Pattern URL_PATTERN = Pattern.compile("(?<!\\S)(?:https?://|www\\.)[^\\s<>\"']+", Pattern.CASE_INSENSITIVE);

    private final Path dataDir;
    private final Path settingsPath;
    private final Path historyPath;
    private final ChatNetworkService.Settings settings;
    private final ChatNetworkService network;
    private final LanDiscoveryService discovery;
    private final UpnpPortMapper upnpMapper = new UpnpPortMapper();

    private final DefaultComboBoxModel<PeerChoice> peerModel = new DefaultComboBoxModel<>();
    private final JComboBox<PeerChoice> peerCombo = new JComboBox<>(peerModel);
    private final JButton connectBtn = new JButton("Connect");
    private final JButton muteBtn = new JButton("Sound: On");
    private final JLabel statusLabel = new JLabel("Online");
    private final JLabel badgesLabel = new JLabel();

    private final JPanel directPanel = new JPanel(new BorderLayout(8, 6));
    private final JTextField quickHostField = new JTextField();
    private final JTextField quickPortField = new JTextField("10000", 6);
    private final JLabel inviteStatusLabel = new JLabel("Share your LAN or Internet invite link.");
    private final JButton copyInternetBtn = new JButton("Copy Internet Invite");

    private final JEditorPane chatPane = new JEditorPane("text/html", "");
    private final StringBuilder chatHtml = new StringBuilder();
    private final JTextField messageInput = new JTextField();
    private final JLabel typingLabel = new JLabel(" ");
    private final JProgressBar sendProgress = new JProgressBar(0, 100);

    private final DefaultListModel<String> downloadsModel = new DefaultListModel<>();
    private final JList<String> downloadsList = new JList<>(downloadsModel);
    private final List<ChatNetworkService.ReceivedFile> receivedFiles = new ArrayList<>();

    private final DefaultListModel<String> historyModel = new DefaultListModel<>();
    private final JList<String> historyList = new JList<>(historyModel);
    private final List<String> allHistoryLines = new ArrayList<>();
    private final JTextField historySearchField = new JTextField();

    private final JTextArea logsArea = new JTextArea();

    // Settings controls
    private final JTextField displayNameField = new JTextField();
    private final JTextField workgroupField = new JTextField();
    private final JTextField masterIpField = new JTextField();
    private final JTextField portField = new JTextField();
    private final JTextField downloadFolderField = new JTextField();
    private final JTextField publicHostField = new JTextField();
    private final JCheckBox encryptCheck = new JCheckBox("Automatic Encryption (ECDH P-256 + AES-256-GCM)");
    private final JCheckBox compressCheck = new JCheckBox("Use Compression (GZip)");
    private final JCheckBox relayCheck = new JCheckBox("Relay messages to connected peers");
    private final JCheckBox internetCheck = new JCheckBox("Enable Internet access (UPnP auto port-forward)");
    private final JCheckBox autoAcceptCheck = new JCheckBox("Auto-accept & save incoming files");
    private final JCheckBox darkModeCheck = new JCheckBox("Dark Mode");

    private volatile String publicIp;

    public static void main(String[] args) {
        try {
            UIManager.setLookAndFeel(UIManager.getSystemLookAndFeelClassName());
        } catch (Exception ignored) {
        }

        Path customDir = null;
        Integer portOverride = null;
        String nameOverride = null;
        for (int i = 0; i < args.length; i++) {
            if ("--data-dir".equalsIgnoreCase(args[i]) && i + 1 < args.length) {
                customDir = Paths.get(args[++i]);
            } else if ("--port".equalsIgnoreCase(args[i]) && i + 1 < args.length) {
                try { portOverride = Integer.parseInt(args[++i]); } catch (NumberFormatException ignored) {}
            } else if ("--name".equalsIgnoreCase(args[i]) && i + 1 < args.length) {
                nameOverride = args[++i];
            }
        }

        final Path dir = customDir != null ? customDir : defaultDataDirectory();
        final Integer port = portOverride;
        final String name = nameOverride;

        SwingUtilities.invokeLater(() -> {
            EasyChatApp app = new EasyChatApp(dir, port, name);
            app.setVisible(true);
        });
    }

    public EasyChatApp(Path dataDir, Integer portOverride, String nameOverride) {
        super("EasyChat v1.0 (Cross-Platform Java)");
        this.dataDir = dataDir;
        this.settingsPath = dataDir.resolve("settings.json");
        this.historyPath = dataDir.resolve("history.txt");

        this.settings = loadSettings();
        if (portOverride != null && portOverride >= 1024 && portOverride <= 65535) this.settings.port = portOverride;
        if (nameOverride != null && !nameOverride.isBlank()) this.settings.displayName = nameOverride.trim();

        this.network = new ChatNetworkService(settings, dataDir.resolve("temp"));
        this.discovery = new LanDiscoveryService(network.localPeerId);

        loadIcon();
        buildUi();
        populateSettingsUi();
        loadHistory();
        applyTheme();
        wireEvents();
        startNetworking();

        setSize(800, 620);
        setMinimumSize(new Dimension(660, 520));
        setLocationRelativeTo(null);
        setDefaultCloseOperation(DO_NOTHING_ON_CLOSE);
        addWindowListener(new WindowAdapter() {
            @Override
            public void windowClosing(WindowEvent e) {
                shutdownApp();
            }
        });
    }

    private void loadIcon() {
        try (InputStream is = getClass().getResourceAsStream("/assets/easychat-logo.png")) {
            if (is != null) {
                setIconImage(ImageIO.read(is));
            }
        } catch (Exception ignored) {
        }
    }

    private void buildUi() {
        setLayout(new BorderLayout());

        // Top Header + Peer Toolbar
        JPanel topWrapper = new JPanel(new BorderLayout());

        JPanel header = new JPanel(new BorderLayout());
        header.setBackground(new Color(0x1D4ED8));
        header.setBorder(new EmptyBorder(10, 14, 10, 14));

        JPanel leftBrand = new JPanel(new FlowLayout(FlowLayout.LEFT, 8, 0));
        leftBrand.setOpaque(false);
        JLabel title = new JLabel("EasyChat v1.0");
        title.setForeground(Color.WHITE);
        title.setFont(title.getFont().deriveFont(Font.BOLD, 16f));
        badgesLabel.setForeground(new Color(0xDBEAFE));
        badgesLabel.setFont(badgesLabel.getFont().deriveFont(Font.PLAIN, 12f));
        leftBrand.add(title);
        leftBrand.add(badgesLabel);

        JPanel rightStatus = new JPanel(new FlowLayout(FlowLayout.RIGHT, 8, 0));
        rightStatus.setOpaque(false);
        statusLabel.setForeground(new Color(0x86EFAC));
        statusLabel.setFont(statusLabel.getFont().deriveFont(Font.BOLD, 12f));
        muteBtn.addActionListener(e -> {
            settings.muteNotifications = !settings.muteNotifications;
            muteBtn.setText(settings.muteNotifications ? "Sound: Muted" : "Sound: On");
            saveSettings();
        });
        rightStatus.add(statusLabel);
        rightStatus.add(muteBtn);

        header.add(leftBrand, BorderLayout.WEST);
        header.add(rightStatus, BorderLayout.EAST);
        topWrapper.add(header, BorderLayout.NORTH);

        // Peer selector row
        JPanel peerBar = new JPanel(new BorderLayout(8, 6));
        peerBar.setBorder(new EmptyBorder(8, 12, 8, 12));
        JPanel peerRow = new JPanel(new BorderLayout(8, 0));
        peerRow.add(new JLabel("Peer:"), BorderLayout.WEST);
        peerRow.add(peerCombo, BorderLayout.CENTER);

        JPanel peerBtns = new JPanel(new FlowLayout(FlowLayout.RIGHT, 6, 0));
        JButton refreshBtn = new JButton("Refresh");
        refreshBtn.addActionListener(e -> {
            discovery.broadcastNow();
            appendLog("INFO", "Broadcasted LAN peer discovery ping.");
        });
        JButton internetBtn = new JButton("Internet / IP");
        internetBtn.addActionListener(e -> directPanel.setVisible(!directPanel.isVisible()));
        connectBtn.addActionListener(e -> onConnectDisconnect());
        peerBtns.add(refreshBtn);
        peerBtns.add(internetBtn);
        peerBtns.add(connectBtn);
        peerRow.add(peerBtns, BorderLayout.EAST);
        peerBar.add(peerRow, BorderLayout.NORTH);

        // Collapsible Direct / Internet Connect panel
        directPanel.setBorder(new EmptyBorder(6, 8, 4, 8));
        directPanel.setVisible(false);
        JPanel addrRow = new JPanel(new BorderLayout(6, 0));
        addrRow.add(new JLabel("Invite / Host:"), BorderLayout.WEST);
        addrRow.add(quickHostField, BorderLayout.CENTER);
        JPanel portAndGo = new JPanel(new FlowLayout(FlowLayout.RIGHT, 6, 0));
        portAndGo.add(new JLabel("Port:"));
        portAndGo.add(quickPortField);
        JButton addConnBtn = new JButton("Add & Connect");
        addConnBtn.addActionListener(e -> onQuickConnect());
        portAndGo.add(addConnBtn);
        addrRow.add(portAndGo, BorderLayout.EAST);

        JPanel inviteRow = new JPanel(new BorderLayout(6, 0));
        inviteRow.add(inviteStatusLabel, BorderLayout.CENTER);
        JPanel inviteBtns = new JPanel(new FlowLayout(FlowLayout.RIGHT, 6, 0));
        JButton copyLanBtn = new JButton("Copy LAN Invite");
        copyLanBtn.addActionListener(e -> copyLanInvite());
        copyInternetBtn.addActionListener(e -> copyInternetInvite());
        inviteBtns.add(copyLanBtn);
        inviteBtns.add(copyInternetBtn);
        inviteRow.add(inviteBtns, BorderLayout.EAST);

        directPanel.add(addrRow, BorderLayout.NORTH);
        directPanel.add(inviteRow, BorderLayout.SOUTH);
        peerBar.add(directPanel, BorderLayout.SOUTH);
        topWrapper.add(peerBar, BorderLayout.SOUTH);

        add(topWrapper, BorderLayout.NORTH);

        // Tabs
        JTabbedPane tabs = new JTabbedPane();
        tabs.addTab("Chat", buildChatTab());
        tabs.addTab("Downloads", buildDownloadsTab());
        tabs.addTab("History", buildHistoryTab());
        tabs.addTab("Logs", buildLogsTab());
        tabs.addTab("Settings", buildSettingsTab());
        add(tabs, BorderLayout.CENTER);
    }

    private JPanel buildChatTab() {
        JPanel panel = new JPanel(new BorderLayout(6, 6));
        panel.setBorder(new EmptyBorder(8, 12, 12, 12));

        chatPane.setEditable(false);
        chatPane.addHyperlinkListener(e -> {
            if (e.getEventType() == HyperlinkEvent.EventType.ACTIVATED && e.getURL() != null) {
                try { Desktop.getDesktop().browse(e.getURL().toURI()); } catch (Exception ignored) {}
            }
        });

        // Drag & drop files onto chat pane
        new DropTarget(chatPane, new DropTargetAdapter() {
            @Override
            public void drop(DropTargetDropEvent dtde) {
                try {
                    dtde.acceptDrop(DnDConstants.ACTION_COPY);
                    @SuppressWarnings("unchecked")
                    List<File> files = (List<File>) dtde.getTransferable().getTransferData(DataFlavor.javaFileListFlavor);
                    sendFiles(files);
                } catch (Exception ex) {
                    appendSystem("File drop failed: " + ex.getMessage());
                }
            }
        });

        JScrollPane scroll = new JScrollPane(chatPane);
        panel.add(scroll, BorderLayout.CENTER);

        JPanel south = new JPanel(new BorderLayout(6, 4));
        JPanel statusAndProg = new JPanel(new BorderLayout(8, 0));
        typingLabel.setFont(typingLabel.getFont().deriveFont(Font.ITALIC, 11.5f));
        sendProgress.setVisible(false);
        sendProgress.setStringPainted(true);
        statusAndProg.add(typingLabel, BorderLayout.WEST);
        statusAndProg.add(sendProgress, BorderLayout.CENTER);
        south.add(statusAndProg, BorderLayout.NORTH);

        JPanel inputRow = new JPanel(new BorderLayout(6, 0));
        JButton fileBtn = new JButton("Send File");
        fileBtn.addActionListener(e -> chooseAndSendFiles());
        JButton sendBtn = new JButton("Send");
        sendBtn.addActionListener(e -> sendCurrentMessage());
        messageInput.addActionListener(e -> sendCurrentMessage());
        messageInput.addKeyListener(new KeyAdapter() {
            @Override
            public void keyTyped(KeyEvent e) {
                network.sendTyping(!messageInput.getText().isBlank());
            }
        });

        inputRow.add(fileBtn, BorderLayout.WEST);
        inputRow.add(messageInput, BorderLayout.CENTER);
        inputRow.add(sendBtn, BorderLayout.EAST);
        south.add(inputRow, BorderLayout.SOUTH);

        panel.add(south, BorderLayout.SOUTH);
        return panel;
    }

    private JPanel buildDownloadsTab() {
        JPanel panel = new JPanel(new BorderLayout(6, 6));
        panel.setBorder(new EmptyBorder(8, 12, 12, 12));

        JPanel top = new JPanel(new BorderLayout());
        top.add(new JLabel("Received files (SHA-256 verified):"), BorderLayout.WEST);
        JButton openDirBtn = new JButton("Open Downloads Folder");
        openDirBtn.addActionListener(e -> {
            try {
                Files.createDirectories(settings.downloadFolder);
                Desktop.getDesktop().open(settings.downloadFolder.toFile());
            } catch (Exception ex) {
                JOptionPane.showMessageDialog(this, "Could not open folder: " + ex.getMessage());
            }
        });
        top.add(openDirBtn, BorderLayout.EAST);
        panel.add(top, BorderLayout.NORTH);

        panel.add(new JScrollPane(downloadsList), BorderLayout.CENTER);

        JPanel btns = new JPanel(new FlowLayout(FlowLayout.RIGHT, 6, 0));
        JButton saveBtn = new JButton("Save Selected...");
        saveBtn.addActionListener(e -> saveSelectedFile());
        JButton delBtn = new JButton("Remove");
        delBtn.addActionListener(e -> {
            int idx = downloadsList.getSelectedIndex();
            if (idx >= 0 && idx < receivedFiles.size()) {
                receivedFiles.remove(idx).cleanup();
                downloadsModel.remove(idx);
            }
        });
        btns.add(saveBtn);
        btns.add(delBtn);
        panel.add(btns, BorderLayout.SOUTH);
        return panel;
    }

    private JPanel buildHistoryTab() {
        JPanel panel = new JPanel(new BorderLayout(6, 6));
        panel.setBorder(new EmptyBorder(8, 12, 12, 12));

        JPanel top = new JPanel(new BorderLayout(6, 0));
        top.add(new JLabel("Filter:"), BorderLayout.WEST);
        top.add(historySearchField, BorderLayout.CENTER);
        historySearchField.getDocument().addDocumentListener(new javax.swing.event.DocumentListener() {
            public void insertUpdate(javax.swing.event.DocumentEvent e) { refreshHistoryView(); }
            public void removeUpdate(javax.swing.event.DocumentEvent e) { refreshHistoryView(); }
            public void changedUpdate(javax.swing.event.DocumentEvent e) { refreshHistoryView(); }
        });
        JButton clearBtn = new JButton("Clear All");
        clearBtn.addActionListener(e -> {
            allHistoryLines.clear();
            refreshHistoryView();
            saveHistory();
        });
        top.add(clearBtn, BorderLayout.EAST);
        panel.add(top, BorderLayout.NORTH);

        panel.add(new JScrollPane(historyList), BorderLayout.CENTER);
        return panel;
    }

    private JPanel buildLogsTab() {
        JPanel panel = new JPanel(new BorderLayout(6, 6));
        panel.setBorder(new EmptyBorder(8, 12, 12, 12));

        logsArea.setEditable(false);
        logsArea.setFont(new Font(Font.MONOSPACED, Font.PLAIN, 12));
        panel.add(new JScrollPane(logsArea), BorderLayout.CENTER);

        JPanel btns = new JPanel(new FlowLayout(FlowLayout.RIGHT, 6, 0));
        JButton copyBtn = new JButton("Copy Log");
        copyBtn.addActionListener(e -> Toolkit.getDefaultToolkit().getSystemClipboard().setContents(new StringSelection(logsArea.getText()), null));
        JButton clearBtn = new JButton("Clear");
        clearBtn.addActionListener(e -> logsArea.setText(""));
        btns.add(copyBtn);
        btns.add(clearBtn);
        panel.add(btns, BorderLayout.SOUTH);
        return panel;
    }

    private JPanel buildSettingsTab() {
        JPanel outer = new JPanel(new BorderLayout(8, 8));
        outer.setBorder(new EmptyBorder(10, 14, 12, 14));

        JPanel form = new JPanel(new GridLayout(0, 2, 12, 8));
        form.add(labeled("Display Name:", displayNameField));
        form.add(labeled("Workgroup / Room:", workgroupField));
        form.add(labeled("Master / Remote IP (optional):", masterIpField));
        form.add(labeled("Listening Port (1024-65535):", portField));
        form.add(labeled("Downloads Folder:", downloadFolderField));
        form.add(labeled("Public Hostname / DDNS (optional):", publicHostField));

        JPanel checks = new JPanel(new GridLayout(0, 2, 10, 6));
        checks.add(encryptCheck);
        checks.add(internetCheck);
        checks.add(compressCheck);
        checks.add(autoAcceptCheck);
        checks.add(relayCheck);
        checks.add(darkModeCheck);

        JPanel content = new JPanel(new BorderLayout(10, 12));
        content.add(form, BorderLayout.NORTH);
        content.add(checks, BorderLayout.CENTER);
        outer.add(content, BorderLayout.NORTH);

        JButton saveBtn = new JButton("Save Settings");
        saveBtn.addActionListener(e -> onSaveSettings());
        JPanel footer = new JPanel(new FlowLayout(FlowLayout.RIGHT));
        footer.add(saveBtn);
        outer.add(footer, BorderLayout.SOUTH);
        return outer;
    }

    private static JPanel labeled(String label, JComponent field) {
        JPanel p = new JPanel(new BorderLayout(4, 2));
        p.add(new JLabel(label), BorderLayout.NORTH);
        p.add(field, BorderLayout.CENTER);
        return p;
    }

    private void wireEvents() {
        discovery.setListener(new LanDiscoveryService.Listener() {
            @Override
            public void onPeerDiscovered(LanDiscoveryService.DiscoveredPeer peer) {
                SwingUtilities.invokeLater(() -> upsertPeer(peer.toString(), peer.endpoint(), peer.shortName(), false));
            }
            @Override
            public void onPeerExpired(String peerId) {}
            @Override
            public void onLog(String level, String message) {
                appendLog(level, message);
            }
        });

        network.setEvents(new ChatNetworkService.Events() {
            @Override
            public void onChatMessage(String senderName, String text, String timestampIso, boolean isLocal) {
                SwingUtilities.invokeLater(() -> {
                    typingLabel.setText(" ");
                    appendChatBubble(senderName, text, isLocal);
                    String line = "[" + LocalDateTime.now().format(DateTimeFormatter.ofPattern("yyyy-MM-dd h:mm a")) + "] " + senderName + ": " + text;
                    allHistoryLines.add(0, line);
                    refreshHistoryView();
                    saveHistory();
                    if (!isLocal && !settings.muteNotifications) playBeep();
                });
            }

            @Override
            public void onSystemMessage(String text) {
                SwingUtilities.invokeLater(() -> appendSystem(text));
            }

            @Override
            public void onPeerConnected(String endpoint, String displayName, String ip, int port) {
                SwingUtilities.invokeLater(() -> {
                    upsertPeer(displayName + " (" + endpoint + ")", endpoint, displayName, true);
                    updateConnectButton();
                    appendSystem("Connected to " + displayName + " (" + endpoint + ").");
                });
            }

            @Override
            public void onPeerDisconnected(String endpoint, String displayName) {
                SwingUtilities.invokeLater(() -> {
                    for (int i = 0; i < peerModel.getSize(); i++) {
                        PeerChoice pc = peerModel.getElementAt(i);
                        if (pc.endpoint.equalsIgnoreCase(endpoint)) pc.connected = false;
                    }
                    updateConnectButton();
                    appendSystem("Disconnected from " + displayName + ".");
                });
            }

            @Override
            public void onTypingChanged(String senderName, boolean isTyping) {
                SwingUtilities.invokeLater(() -> typingLabel.setText(isTyping ? senderName + " is typing..." : " "));
            }

            @Override
            public boolean confirmIncomingFile(String fileName, long totalBytes, String senderName, String endpoint) {
                final boolean[] ans = {false};
                try {
                    SwingUtilities.invokeAndWait(() -> {
                        int res = JOptionPane.showConfirmDialog(EasyChatApp.this,
                                "Accept file '" + fileName + "' (" + totalBytes + " bytes) from " + senderName + "?",
                                "Incoming File", JOptionPane.YES_NO_OPTION);
                        ans[0] = (res == JOptionPane.YES_OPTION);
                    });
                } catch (Exception ignored) {}
                return ans[0];
            }

            @Override
            public void onFileStarted(ChatNetworkService.ReceivedFile file) {
                SwingUtilities.invokeLater(() -> {
                    receivedFiles.add(0, file);
                    downloadsModel.add(0, file.fileName + " [" + file.sourceEndpoint + "] - Receiving...");
                    appendSystem("Receiving '" + file.fileName + "' (" + file.totalBytes + " bytes) from " + file.senderName + "...");
                });
            }

            @Override
            public void onFileProgress(ChatNetworkService.ReceivedFile file) {
                SwingUtilities.invokeLater(() -> updateDownloadRow(file));
            }

            @Override
            public void onFileCompleted(ChatNetworkService.ReceivedFile file) {
                SwingUtilities.invokeLater(() -> {
                    updateDownloadRow(file);
                    String status = file.verified ? "SHA-256 verified" : "Integrity check FAILED";
                    appendSystem("Received '" + file.fileName + "' (" + status + ")" + (file.savedPath != null ? " -> " + file.savedPath : "."));
                    if (!settings.muteNotifications) playBeep();
                });
            }

            @Override
            public void onLog(String level, String message) {
                appendLog(level, message);
            }
        });
    }

    private void startNetworking() {
        try {
            network.startListening(settings.port);
            discovery.start(settings.displayName, settings.workgroup, network.getBoundPort());
            updateBadges();
            appendSystem("EasyChat ready as '" + settings.displayName + "' (Workgroup: " + settings.workgroup + ") on TCP port " + network.getBoundPort() + ".");

            if (settings.enableInternetAccess) {
                new Thread(() -> {
                    UpnpPortMapper.MappingResult res = upnpMapper.tryMapPort(network.getBoundPort(), network.getBoundPort());
                    publicIp = res.externalIp();
                    appendLog(res.portMapped() ? "INFO" : "WARNING", res.message());
                    SwingUtilities.invokeLater(this::updateInviteBanner);
                }, "EasyChat-UPnP").start();
            }
            updateInviteBanner();
        } catch (Exception ex) {
            appendLog("ERROR", "Failed starting networking: " + ex.getMessage());
        }
    }

    private void onConnectDisconnect() {
        PeerChoice selected = (PeerChoice) peerCombo.getSelectedItem();
        if (selected == null) return;
        if (selected.connected) {
            network.disconnectPeer(selected.endpoint);
            selected.connected = false;
            updateConnectButton();
            return;
        }
        new Thread(() -> {
            try {
                String[] parts = selected.endpoint.split(":");
                network.connectToPeer(parts[0], Integer.parseInt(parts[1]));
            } catch (Exception ex) {
                SwingUtilities.invokeLater(() -> JOptionPane.showMessageDialog(this, "Connection failed: " + ex.getMessage()));
            }
        }).start();
    }

    private void onQuickConnect() {
        int fallbackPort = 10000;
        try { fallbackPort = Integer.parseInt(quickPortField.getText().trim()); } catch (NumberFormatException ignored) {}
        UpnpPortMapper.ParsedAddress parsed = UpnpPortMapper.parseAddress(quickHostField.getText(), fallbackPort);
        if (parsed == null) {
            JOptionPane.showMessageDialog(this, "Enter a valid IP, hostname, host:port, or easychat:// invite link.");
            return;
        }
        if (parsed.workgroup() != null && !parsed.workgroup().equalsIgnoreCase(settings.workgroup)) {
            settings.workgroup = parsed.workgroup();
            workgroupField.setText(settings.workgroup);
            discovery.start(settings.displayName, settings.workgroup, network.getBoundPort());
            updateBadges();
        }
        new Thread(() -> {
            try {
                network.connectToPeer(parsed.host(), parsed.port());
                SwingUtilities.invokeLater(() -> directPanel.setVisible(false));
            } catch (Exception ex) {
                SwingUtilities.invokeLater(() -> JOptionPane.showMessageDialog(this, "Could not connect: " + ex.getMessage()));
            }
        }).start();
    }

    private void sendCurrentMessage() {
        String text = messageInput.getText().trim();
        if (text.isEmpty()) return;
        PeerChoice selected = (PeerChoice) peerCombo.getSelectedItem();
        String targetEp = selected != null ? selected.endpoint : null;
        messageInput.setText("");
        network.sendTyping(false);

        new Thread(() -> {
            try {
                network.sendChatMessage(text, targetEp);
            } catch (Exception ex) {
                SwingUtilities.invokeLater(() -> {
                    messageInput.setText(text);
                    appendSystem("Send failed: " + ex.getMessage());
                });
            }
        }).start();
    }

    private void chooseAndSendFiles() {
        JFileChooser fc = new JFileChooser();
        fc.setMultiSelectionEnabled(true);
        if (fc.showOpenDialog(this) == JFileChooser.APPROVE_OPTION) {
            sendFiles(Arrays.asList(fc.getSelectedFiles()));
        }
    }

    private void sendFiles(List<File> files) {
        PeerChoice selected = (PeerChoice) peerCombo.getSelectedItem();
        if (selected == null) {
            JOptionPane.showMessageDialog(this, "Select or connect to a peer before sending files.");
            return;
        }
        List<File> valid = files.stream().filter(File::isFile).toList();
        if (valid.isEmpty()) return;

        int confirm = JOptionPane.showConfirmDialog(this, "Send " + valid.size() + " file(s) to " + selected.shortName + "?", "Send File", JOptionPane.YES_NO_OPTION);
        if (confirm != JOptionPane.YES_OPTION) return;

        sendProgress.setVisible(true);
        new Thread(() -> {
            try {
                for (File f : valid) {
                    SwingUtilities.invokeLater(() -> {
                        sendProgress.setValue(0);
                        appendSystem("Offering '" + f.getName() + "' to " + selected.shortName + "...");
                    });
                    boolean ok = network.sendFile(f.toPath(), selected.endpoint, pct ->
                            SwingUtilities.invokeLater(() -> sendProgress.setValue((int) Math.round(pct * 100))));
                    SwingUtilities.invokeLater(() -> appendSystem(ok ? "Sent '" + f.getName() + "'." : "'" + f.getName() + "' was declined."));
                }
            } catch (Exception ex) {
                SwingUtilities.invokeLater(() -> appendSystem("File transfer failed: " + ex.getMessage()));
            } finally {
                SwingUtilities.invokeLater(() -> sendProgress.setVisible(false));
            }
        }).start();
    }

    private void saveSelectedFile() {
        int idx = downloadsList.getSelectedIndex();
        if (idx < 0 || idx >= receivedFiles.size()) return;
        ChatNetworkService.ReceivedFile rf = receivedFiles.get(idx);
        if (!rf.completed) return;

        JFileChooser fc = new JFileChooser(settings.downloadFolder.toFile());
        fc.setSelectedFile(new File(rf.fileName));
        if (fc.showSaveDialog(this) == JFileChooser.APPROVE_OPTION) {
            try {
                rf.saveTo(fc.getSelectedFile().toPath());
                updateDownloadRow(rf);
            } catch (IOException ex) {
                JOptionPane.showMessageDialog(this, "Save failed: " + ex.getMessage());
            }
        }
    }

    private void updateDownloadRow(ChatNetworkService.ReceivedFile rf) {
        int idx = receivedFiles.indexOf(rf);
        if (idx < 0) return;
        String state = rf.completed
                ? (rf.savedPath != null ? "Saved (" + (rf.verified ? "SHA-256 Verified" : "Unverified") + ")" : (rf.verified ? "Ready (SHA-256 Verified)" : "Failed"))
                : (rf.totalBytes > 0 ? ((rf.receivedBytes * 100 / rf.totalBytes) + "%") : "Receiving");
        downloadsModel.set(idx, rf.fileName + " [" + rf.sourceEndpoint + "] - " + state);
    }

    private void appendChatBubble(String sender, String text, boolean isLocal) {
        String time = LocalTime.now().format(TIME_FMT);
        String bg = isLocal ? "#2563EB" : (settings.darkMode ? "#263449" : "#EEF3FA");
        String fg = isLocal ? "#FFFFFF" : (settings.darkMode ? "#F1F5F9" : "#182230");
        String linkColor = isLocal ? "#DBEAFE" : (settings.darkMode ? "#60A5FA" : "#1D4ED8");
        String align = isLocal ? "right" : "left";

        chatHtml.append("<div style='margin:6px 0; text-align:").append(align).append(";'>")
                .append("<span style='display:inline-block; background:").append(bg).append("; color:").append(fg)
                .append("; padding:8px 12px; border-radius:10px;'>")
                .append("<b>").append(esc(sender)).append("</b> <span style='font-size:10px; opacity:0.8;'>").append(time).append("</span><br/>")
                .append(linkifyHtml(text, linkColor))
                .append("</span></div>");
        renderChatHtml();
    }

    private void appendSystem(String text) {
        String bg = settings.darkMode ? "#1E3A5F" : "#E6EFFB";
        String fg = settings.darkMode ? "#CBD5E1" : "#475569";
        chatHtml.append("<div style='margin:5px 0; text-align:center;'>")
                .append("<span style='background:").append(bg).append("; color:").append(fg)
                .append("; padding:4px 10px; font-size:11px;'>").append(esc(text)).append("</span></div>");
        renderChatHtml();
    }

    private void renderChatHtml() {
        String bodyBg = settings.darkMode ? "#1E293B" : "#FFFFFF";
        chatPane.setText("<html><body style='font-family:sans-serif; font-size:12px; background:" + bodyBg + "; margin:8px;'>"
                + chatHtml + "</body></html>");
        chatPane.setCaretPosition(chatPane.getDocument().getLength());
    }

    private static String linkifyHtml(String raw, String linkColor) {
        Matcher m = URL_PATTERN.matcher(raw);
        StringBuilder out = new StringBuilder();
        int last = 0;
        while (m.find()) {
            out.append(esc(raw.substring(last, m.start())));
            String url = m.group();
            String href = url.toLowerCase(Locale.ROOT).startsWith("www.") ? "https://" + url : url;
            out.append("<a style='color:").append(linkColor).append(";' href='").append(esc(href)).append("'>").append(esc(url)).append("</a>");
            last = m.end();
        }
        out.append(esc(raw.substring(last)));
        return out.toString();
    }

    private static String esc(String s) {
        return s.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;").replace("\"", "&quot;");
    }

    private void appendLog(String level, String msg) {
        String line = LocalTime.now().format(LOG_FMT) + " [" + level + "] " + msg;
        SwingUtilities.invokeLater(() -> {
            logsArea.append(line + "\n");
            logsArea.setCaretPosition(logsArea.getDocument().getLength());
        });
    }

    private void upsertPeer(String label, String endpoint, String shortName, boolean connected) {
        for (int i = 0; i < peerModel.getSize(); i++) {
            PeerChoice pc = peerModel.getElementAt(i);
            if (pc.endpoint.equalsIgnoreCase(endpoint)) {
                pc.label = label;
                pc.shortName = shortName;
                if (connected) pc.connected = true;
                peerCombo.repaint();
                return;
            }
        }
        PeerChoice added = new PeerChoice(label, endpoint, shortName, connected);
        peerModel.addElement(added);
        if (peerCombo.getSelectedItem() == null) peerCombo.setSelectedItem(added);
    }

    private void updateConnectButton() {
        PeerChoice sel = (PeerChoice) peerCombo.getSelectedItem();
        connectBtn.setEnabled(sel != null);
        connectBtn.setText(sel != null && sel.connected ? "Disconnect" : "Connect");
    }

    private void copyLanInvite() {
        String invite = UpnpPortMapper.createInviteLink(UpnpPortMapper.getPrimaryLocalIpv4(), network.getBoundPort(), settings.workgroup);
        Toolkit.getDefaultToolkit().getSystemClipboard().setContents(new StringSelection(invite), null);
        inviteStatusLabel.setText("Copied LAN invite: " + invite);
    }

    private void copyInternetInvite() {
        String host = !settings.publicHostOverride.isBlank() ? settings.publicHostOverride : publicIp;
        if (host == null || host.isBlank()) return;
        String invite = UpnpPortMapper.createInviteLink(host, network.getBoundPort(), settings.workgroup);
        Toolkit.getDefaultToolkit().getSystemClipboard().setContents(new StringSelection(invite), null);
        inviteStatusLabel.setText("Copied Internet invite: " + invite);
    }

    private void updateInviteBanner() {
        String host = !settings.publicHostOverride.isBlank() ? settings.publicHostOverride : publicIp;
        if (host != null && !host.isBlank()) {
            copyInternetBtn.setEnabled(true);
            inviteStatusLabel.setText("Internet invite: " + UpnpPortMapper.createInviteLink(host, network.getBoundPort(), settings.workgroup));
        } else {
            copyInternetBtn.setEnabled(false);
            inviteStatusLabel.setText("LAN invite: " + UpnpPortMapper.createInviteLink(UpnpPortMapper.getPrimaryLocalIpv4(), network.getBoundPort(), settings.workgroup));
        }
    }

    private void updateBadges() {
        badgesLabel.setText("  ·  " + settings.workgroup + (settings.useEncryption ? "  ·  E2E AES-256" : "") + (settings.enableInternetAccess ? "  ·  LAN + Internet" : ""));
    }

    private void populateSettingsUi() {
        displayNameField.setText(settings.displayName);
        workgroupField.setText(settings.workgroup);
        masterIpField.setText(settings.masterIp);
        portField.setText(String.valueOf(settings.port));
        downloadFolderField.setText(settings.downloadFolder.toString());
        publicHostField.setText(settings.publicHostOverride);
        encryptCheck.setSelected(settings.useEncryption);
        compressCheck.setSelected(settings.useCompression);
        relayCheck.setSelected(settings.enableRelay);
        internetCheck.setSelected(settings.enableInternetAccess);
        autoAcceptCheck.setSelected(settings.autoAcceptFiles);
        darkModeCheck.setSelected(settings.darkMode);
        muteBtn.setText(settings.muteNotifications ? "Sound: Muted" : "Sound: On");
    }

    private void onSaveSettings() {
        int port;
        try {
            port = Integer.parseInt(portField.getText().trim());
            if (port < 1024 || port > 65535) throw new NumberFormatException();
        } catch (NumberFormatException ex) {
            JOptionPane.showMessageDialog(this, "Listening port must be between 1024 and 65535.");
            return;
        }

        int oldPort = settings.port;
        settings.displayName = displayNameField.getText().isBlank() ? settings.displayName : displayNameField.getText().trim();
        settings.workgroup = workgroupField.getText().isBlank() ? "WORKGROUP" : workgroupField.getText().trim().toUpperCase(Locale.ROOT);
        settings.masterIp = masterIpField.getText().trim();
        settings.port = port;
        settings.downloadFolder = Paths.get(downloadFolderField.getText().trim());
        settings.publicHostOverride = publicHostField.getText().trim();
        settings.useEncryption = encryptCheck.isSelected();
        settings.useCompression = compressCheck.isSelected();
        settings.enableRelay = relayCheck.isSelected();
        settings.enableInternetAccess = internetCheck.isSelected();
        settings.autoAcceptFiles = autoAcceptCheck.isSelected();
        settings.darkMode = darkModeCheck.isSelected();

        saveSettings();
        network.updateSettings(settings);
        applyTheme();
        updateBadges();
        updateInviteBanner();

        if (oldPort != settings.port) {
            try {
                network.startListening(settings.port);
                discovery.start(settings.displayName, settings.workgroup, network.getBoundPort());
            } catch (IOException ex) {
                JOptionPane.showMessageDialog(this, "Could not restart listener: " + ex.getMessage());
            }
        } else {
            discovery.updateIdentity(settings.displayName, settings.workgroup, network.getBoundPort());
        }
        JOptionPane.showMessageDialog(this, "Settings saved!");
    }

    private void applyTheme() {
        Color bg = settings.darkMode ? new Color(0x0F172A) : new Color(0xF4F7FB);
        Color surface = settings.darkMode ? new Color(0x1E293B) : Color.WHITE;
        Color fg = settings.darkMode ? new Color(0xF1F5F9) : new Color(0x182230);
        getContentPane().setBackground(bg);
        chatPane.setBackground(surface);
        logsArea.setBackground(surface);
        logsArea.setForeground(fg);
        downloadsList.setBackground(surface);
        downloadsList.setForeground(fg);
        historyList.setBackground(surface);
        historyList.setForeground(fg);
        renderChatHtml();
    }

    private void playBeep() {
        try (InputStream is = getClass().getResourceAsStream("/assets/button-46.wav")) {
            if (is != null) {
                try (AudioInputStream ais = AudioSystem.getAudioInputStream(new BufferedInputStream(is))) {
                    Clip clip = AudioSystem.getClip();
                    clip.open(ais);
                    clip.start();
                    return;
                }
            }
        } catch (Exception ignored) {
        }
        Toolkit.getDefaultToolkit().beep();
    }

    private ChatNetworkService.Settings loadSettings() {
        ChatNetworkService.Settings s = new ChatNetworkService.Settings();
        try {
            if (Files.exists(settingsPath)) {
                Map<String, Object> map = JsonUtil.parseObject(Files.readString(settingsPath, StandardCharsets.UTF_8));
                s.displayName = JsonUtil.str(map, "DisplayName", s.displayName);
                s.workgroup = JsonUtil.str(map, "Workgroup", s.workgroup);
                s.masterIp = JsonUtil.str(map, "MasterIp", "");
                s.port = JsonUtil.numInt(map, "Port", 10000);
                s.downloadFolder = Paths.get(JsonUtil.str(map, "DownloadFolder", s.downloadFolder.toString()));
                s.useEncryption = JsonUtil.bool(map, "UseEncryption", true);
                s.useCompression = JsonUtil.bool(map, "UseCompression", true);
                s.enableRelay = JsonUtil.bool(map, "EnableMessageRelay", true);
                s.enableInternetAccess = JsonUtil.bool(map, "EnableInternetAccess", true);
                s.publicHostOverride = JsonUtil.str(map, "PublicHostOverride", "");
                s.autoAcceptFiles = JsonUtil.bool(map, "AutoAcceptFiles", false);
                s.muteNotifications = JsonUtil.bool(map, "MuteNotifications", false);
                s.darkMode = JsonUtil.bool(map, "DarkMode", false);
            }
        } catch (Exception ignored) {
        }
        return s;
    }

    private void saveSettings() {
        try {
            Files.createDirectories(dataDir);
            Map<String, Object> map = new LinkedHashMap<>();
            map.put("DisplayName", settings.displayName);
            map.put("Workgroup", settings.workgroup);
            map.put("MasterIp", settings.masterIp);
            map.put("Port", settings.port);
            map.put("DownloadFolder", settings.downloadFolder.toString());
            map.put("UseEncryption", settings.useEncryption);
            map.put("UseCompression", settings.useCompression);
            map.put("EnableMessageRelay", settings.enableRelay);
            map.put("EnableInternetAccess", settings.enableInternetAccess);
            map.put("PublicHostOverride", settings.publicHostOverride);
            map.put("AutoAcceptFiles", settings.autoAcceptFiles);
            map.put("MuteNotifications", settings.muteNotifications);
            map.put("DarkMode", settings.darkMode);
            Files.writeString(settingsPath, JsonUtil.stringify(map), StandardCharsets.UTF_8);
        } catch (IOException ignored) {
        }
    }

    private void loadHistory() {
        try {
            if (Files.exists(historyPath)) {
                allHistoryLines.addAll(Files.readAllLines(historyPath, StandardCharsets.UTF_8));
                refreshHistoryView();
            }
        } catch (IOException ignored) {
        }
    }

    private void saveHistory() {
        try {
            Files.createDirectories(dataDir);
            Files.write(historyPath, allHistoryLines, StandardCharsets.UTF_8);
        } catch (IOException ignored) {
        }
    }

    private void refreshHistoryView() {
        String q = historySearchField.getText().trim().toLowerCase(Locale.ROOT);
        historyModel.clear();
        for (String line : allHistoryLines) {
            if (q.isEmpty() || line.toLowerCase(Locale.ROOT).contains(q)) {
                historyModel.addElement(line);
            }
        }
    }

    private void shutdownApp() {
        upnpMapper.removeMapping();
        discovery.close();
        network.close();
        for (ChatNetworkService.ReceivedFile rf : receivedFiles) rf.cleanup();
        dispose();
        System.exit(0);
    }

    private static Path defaultDataDirectory() {
        String appData = System.getenv("APPDATA");
        if (appData != null && !appData.isBlank()) return Paths.get(appData, "EasyChat");
        return Paths.get(System.getProperty("user.home"), ".easychat");
    }

    private static final class PeerChoice {
        String label;
        final String endpoint;
        String shortName;
        boolean connected;

        PeerChoice(String label, String endpoint, String shortName, boolean connected) {
            this.label = label;
            this.endpoint = endpoint;
            this.shortName = shortName;
            this.connected = connected;
        }

        @Override
        public String toString() {
            return label;
        }
    }
}
