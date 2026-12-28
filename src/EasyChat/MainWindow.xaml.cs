using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using EasyChat.Models;
using EasyChat.Networking;
using EasyChat.Services;
using EasyChat.UI;
using Microsoft.Win32;

namespace EasyChat;

public partial class MainWindow : Window
{
    private readonly LaunchOptions _launchOptions;
    private readonly SettingsStore _settingsStore;
    private readonly HistoryStore _historyStore;
    private readonly SoundNotificationService _soundService;
    private readonly ChatNetworkService _networkService;
    private readonly LanDiscoveryService _discoveryService;
    private readonly UpnpPortMapper _upnpMapper = new();

    private readonly ObservableCollection<ChatMessage> _allChatMessages = [];
    private readonly ObservableCollection<ChatMessage> _visibleChatMessages = [];
    private readonly ObservableCollection<PeerInfo> _peers = [];
    private readonly ObservableCollection<ReceivedFileItem> _receivedFiles = [];
    private readonly ObservableCollection<HistoryEntry> _visibleHistory = [];

    private readonly DispatcherTimer _typingStopTimer;
    private readonly DispatcherTimer _remoteTypingClearTimer;

    private AppSettings _settings;
    private UpnpMappingResult? _lastUpnpResult;
    private bool _isSendingFile;
    private bool _localTypingActive;
    private bool _suppressThemeCheckboxEvents;
    private int _unreadDownloadsCount;
    private string _chatSearchQuery = string.Empty;

    public MainWindow() : this(App.StartupOptions)
    {
    }

    public MainWindow(LaunchOptions launchOptions)
    {
        InitializeComponent();

        _launchOptions = launchOptions;
        _settingsStore = new SettingsStore(launchOptions.DataDirectory);
        _historyStore = new HistoryStore(launchOptions.DataDirectory);
        _soundService = new SoundNotificationService();

        _settings = _settingsStore.Load();
        if (launchOptions.PortOverride is >= 1024 and <= 65535)
        {
            _settings.Port = launchOptions.PortOverride.Value;
        }

        if (!string.IsNullOrWhiteSpace(launchOptions.DisplayNameOverride))
        {
            _settings.DisplayName = launchOptions.DisplayNameOverride.Trim();
        }

        _settings.Normalize();
        App.ApplyTheme(_settings.DarkMode);

        var tempDir = string.IsNullOrWhiteSpace(launchOptions.DataDirectory)
            ? null
            : Path.Combine(launchOptions.DataDirectory, "Temp");

        _networkService = new ChatNetworkService(_settings, tempDir);
        _discoveryService = new LanDiscoveryService(_networkService.LocalPeerId);

        _typingStopTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _typingStopTimer.Tick += async (_, _) =>
        {
            _typingStopTimer.Stop();
            if (_localTypingActive)
            {
                _localTypingActive = false;
                await _networkService.SendTypingIndicatorAsync(false, GetSelectedPeer());
            }
        };

        _remoteTypingClearTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _remoteTypingClearTimer.Tick += (_, _) =>
        {
            _remoteTypingClearTimer.Stop();
            TypingIndicatorText.Visibility = Visibility.Collapsed;
        };

        ChatMessagesControl.ItemsSource = _visibleChatMessages;
        PeerComboBox.ItemsSource = _peers;
        DownloadsListControl.ItemsSource = _receivedFiles;
        HistoryListControl.ItemsSource = _visibleHistory;

        WireNetworkEvents();
        PopulateSettingsUi();
        LoadInitialHistory();
        ApplyMuteState();
        UpdateNetworkStatusIndicator();
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;

        StartNetworking();
        SelectInitialTab(launchOptions.InitialTab);
    }

    private void WireNetworkEvents()
    {
        _networkService.LogMessage += (level, msg) => AppendLog(level, msg);
        _discoveryService.LogMessage += (level, msg) => AppendLog(level, msg);

        _discoveryService.PeerDiscoveredOrUpdated += peer =>
        {
            Dispatcher.BeginInvoke(() => UpsertPeer(peer));
        };

        _discoveryService.PeerExpired += peerId =>
        {
            Dispatcher.BeginInvoke(() => RemoveDiscoveredPeer(peerId));
        };

        _networkService.PeerConnected += peer =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                UpsertPeer(peer, selectIfNone: true);
                UpdateConnectionBanner();
                AddSystemChatMessage($"Connected to {peer.ShortName} ({peer.Endpoint}).");
            });
        };

        _networkService.PeerDisconnected += peer =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                var existing = FindPeer(peer.PeerId, peer.Endpoint);
                if (existing is not null)
                {
                    existing.IsConnected = false;
                }

                UpdateConnectionBanner();
                AddSystemChatMessage($"Disconnected from {peer.ShortName}.");
            });
        };

        _networkService.ChatMessageReceived += message =>
        {
            Dispatcher.BeginInvoke(() => HandleIncomingChatUi(message));
        };

        _networkService.PeerTypingChanged += (senderName, isTyping) =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (isTyping)
                {
                    TypingIndicatorText.Text = $"{senderName} is typing...";
                    TypingIndicatorText.Visibility = Visibility.Visible;
                    _remoteTypingClearTimer.Stop();
                    _remoteTypingClearTimer.Start();
                }
                else
                {
                    TypingIndicatorText.Visibility = Visibility.Collapsed;
                    _remoteTypingClearTimer.Stop();
                }
            });
        };

        _networkService.ConfirmIncomingFileAsync = async offer =>
        {
            var accepted = false;
            await Dispatcher.InvokeAsync(() =>
            {
                var sizeText = ReceivedFileItem.FormatBytes(offer.TotalBytes);
                var result = MessageBox.Show(
                    this,
                    $"Accept incoming file '{offer.FileName}' ({sizeText}) from {offer.SenderName} ({offer.SourceEndpoint})?",
                    "Incoming File Transfer",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);
                accepted = result == MessageBoxResult.Yes;
            });

            return accepted;
        };

        _networkService.IncomingFileStarted += fileItem =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                _receivedFiles.Insert(0, fileItem);
            });
        };

        _networkService.IncomingFileCompleted += fileItem =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                _soundService.PlayNotification();
                var savedNote = fileItem.Status == FileTransferStatus.Saved
                    ? " · auto-saved to Downloads folder"
                    : " · open Downloads tab to save";
                AddSystemChatMessage($"Received '{fileItem.FileName}' ({fileItem.FormattedSize}, SHA-256 verified) from {fileItem.SenderName}{savedNote}.");

                if (!TabDownloads.IsSelected)
                {
                    _unreadDownloadsCount++;
                    UpdateDownloadsTabHeader();
                }

                ShowToastIfMinimized($"File received from {fileItem.SenderName}", $"{fileItem.FileName} ({fileItem.FormattedSize})");
            });
        };
    }

    private void StartNetworking()
    {
        try
        {
            _networkService.StartListening(_settings.Port);
            _discoveryService.Start(_settings.DisplayName, _settings.Workgroup, _networkService.BoundPort);

            var endpoints = _networkService.GetLocalListeningEndpoints();
            var epSummary = string.Join(", ", endpoints);
            AddSystemChatMessage($"EasyChat ready as '{_settings.DisplayName}' (Workgroup: {_settings.Workgroup}). Listening on {epSummary}.");

            if (!string.IsNullOrWhiteSpace(_settings.MasterIp))
            {
                UpsertPeer(new PeerInfo
                {
                    DisplayName = _settings.MasterIp,
                    MachineName = _settings.MasterIp,
                    IpAddress = _settings.MasterIp,
                    Port = _settings.Port,
                    Workgroup = _settings.Workgroup,
                    IsManual = true
                }, selectIfNone: true);
            }

            UpdateHeaderBadges();
            UpdateConnectionBanner();
            UpdateNetworkStatusIndicator();
            _ = RefreshInternetMappingAsync();
        }
        catch (Exception ex)
        {
            UpdateNetworkStatusIndicator();
            AppendLog(LogLevel.Error, $"Failed to start networking: {ex.Message}");
            AddSystemChatMessage($"Unable to start TCP listener: {ex.Message}");
        }
    }

    private async Task RefreshInternetMappingAsync()
    {
        if (!_settings.EnableInternetAccess)
        {
            await _upnpMapper.RemoveMappingAsync();
            _lastUpnpResult = null;
            await Dispatcher.InvokeAsync(UpdateInternetUi);
            return;
        }

        // If the user explicitly configured a public DDNS/hostname, honor it immediately without blocking on external IP lookup.
        if (!string.IsNullOrWhiteSpace(_settings.PublicHostOverride))
        {
            await Dispatcher.InvokeAsync(UpdateInternetUi);
        }

        var result = await _upnpMapper.TryMapPortAsync(_networkService.BoundPort, _networkService.BoundPort);
        _lastUpnpResult = result;
        AppendLog(result.PortMapped ? LogLevel.Info : LogLevel.Warning, result.StatusMessage);
        await Dispatcher.InvokeAsync(UpdateInternetUi);
    }

    private string? GetEffectivePublicHost()
    {
        if (!string.IsNullOrWhiteSpace(_settings.PublicHostOverride))
        {
            return _settings.PublicHostOverride.Trim();
        }

        return _lastUpnpResult?.ExternalIpAddress;
    }

    private void UpdateInternetUi()
    {
        var publicHost = GetEffectivePublicHost();
        if (_settings.EnableInternetAccess)
        {
            InternetBadge.Visibility = Visibility.Visible;
            InternetBadgeText.Text = _lastUpnpResult?.PortMapped == true || !string.IsNullOrWhiteSpace(_settings.PublicHostOverride)
                ? "LAN + Internet"
                : "Internet Ready";
        }
        else
        {
            InternetBadge.Visibility = Visibility.Collapsed;
        }

        var lanIp = UpnpPortMapper.GetPrimaryLocalIpv4Address() ?? "127.0.0.1";
        if (!string.IsNullOrWhiteSpace(publicHost))
        {
            var invite = InviteLinkParser.CreateInviteLink(publicHost, _networkService.BoundPort, _settings.Workgroup);
            MyInviteStatusText.Text = $"Internet invite: {invite}";
            CopyInternetInviteButton.IsEnabled = true;
        }
        else
        {
            var lanInvite = InviteLinkParser.CreateInviteLink(lanIp, _networkService.BoundPort, _settings.Workgroup);
            MyInviteStatusText.Text = _settings.EnableInternetAccess
                ? $"LAN invite: {lanInvite} (set Public Hostname or enable router UPnP for inbound Internet)"
                : $"LAN invite: {lanInvite}";
            CopyInternetInviteButton.IsEnabled = false;
        }
    }

    private void SelectInitialTab(string? tabName)
    {
        if (string.IsNullOrWhiteSpace(tabName))
        {
            return;
        }

        MainTabControl.SelectedItem = tabName.Trim().ToLowerInvariant() switch
        {
            "downloads" => TabDownloads,
            "history" => TabHistory,
            "logs" => TabLogs,
            "settings" => TabSettings,
            _ => TabChat
        };
    }

    private void PopulateSettingsUi()
    {
        _suppressThemeCheckboxEvents = true;
        try
        {
            DisplayNameTextBox.Text = _settings.DisplayName;
            WorkgroupTextBox.Text = _settings.Workgroup;
            MasterIpTextBox.Text = _settings.MasterIp;
            PortTextBox.Text = _settings.Port.ToString();
            DownloadFolderTextBox.Text = _settings.DownloadFolder;
            UseEncryptionCheckBox.IsChecked = _settings.UseEncryption;
            UseCompressionCheckBox.IsChecked = _settings.UseCompression;
            EnableRelayCheckBox.IsChecked = _settings.EnableMessageRelay;
            EnableInternetCheckBox.IsChecked = _settings.EnableInternetAccess;
            PublicHostTextBox.Text = _settings.PublicHostOverride;
            AutoAcceptFilesCheckBox.IsChecked = _settings.AutoAcceptFiles;
            DesktopNotificationsCheckBox.IsChecked = _settings.ShowDesktopNotifications;
            DarkModeCheckBox.IsChecked = _settings.DarkMode;
        }
        finally
        {
            _suppressThemeCheckboxEvents = false;
        }

        UpdateHeaderBadges();
    }

    private void LoadInitialHistory()
    {
        _historyStore.Load();
        RefreshHistoryList();
    }

    private void RefreshHistoryList()
    {
        var filtered = _historyStore.Search(HistorySearchTextBox.Text);
        _visibleHistory.Clear();
        foreach (var entry in filtered)
        {
            _visibleHistory.Add(entry);
        }
    }

    private void UpdateHeaderBadges()
    {
        WorkgroupBadgeText.Text = _settings.Workgroup;
        EncryptionBadge.Visibility = _settings.UseEncryption ? Visibility.Visible : Visibility.Collapsed;
        UpdateInternetUi();
    }

    private void UpdateDownloadsTabHeader()
    {
        TabDownloads.Header = _unreadDownloadsCount > 0
            ? $"Downloads ({_unreadDownloadsCount})"
            : "Downloads";
    }

    private void UpdateNetworkStatusIndicator()
    {
        var online = ChatNetworkService.IsNetworkAvailable() && _networkService.IsListening;
        StatusLabel.Text = online ? "Online" : "Offline";
        StatusDot.Fill = new SolidColorBrush(online
            ? Color.FromRgb(0x22, 0xC5, 0x5E)
            : Color.FromRgb(0xEF, 0x44, 0x44));
    }

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        Dispatcher.BeginInvoke(UpdateNetworkStatusIndicator);
    }

    private void ApplyMuteState()
    {
        _soundService.IsMuted = _settings.MuteNotifications;
        SoundWavesPath.Visibility = _settings.MuteNotifications ? Visibility.Collapsed : Visibility.Visible;
        MuteSlashPath.Visibility = _settings.MuteNotifications ? Visibility.Visible : Visibility.Collapsed;
        MuteButton.ToolTip = _settings.MuteNotifications
            ? "Notifications muted (click to unmute)"
            : "Notification sound on (click to mute)";
    }

    private PeerInfo? GetSelectedPeer() => PeerComboBox.SelectedItem as PeerInfo;

    private PeerInfo? FindPeer(Guid peerId, string endpoint)
    {
        return _peers.FirstOrDefault(p =>
            (peerId != Guid.Empty && p.PeerId == peerId) ||
            string.Equals(p.Endpoint, endpoint, StringComparison.OrdinalIgnoreCase));
    }

    private void UpsertPeer(PeerInfo incoming, bool selectIfNone = false)
    {
        var existing = FindPeer(incoming.PeerId, incoming.Endpoint);
        if (existing is not null)
        {
            if (incoming.PeerId != Guid.Empty) existing.PeerId = incoming.PeerId;
            if (!string.IsNullOrWhiteSpace(incoming.DisplayName)) existing.DisplayName = incoming.DisplayName;
            if (!string.IsNullOrWhiteSpace(incoming.MachineName)) existing.MachineName = incoming.MachineName;
            existing.IpAddress = incoming.IpAddress;
            existing.Port = incoming.Port;
            existing.Workgroup = incoming.Workgroup;
            existing.LastSeenUtc = DateTime.UtcNow;
            if (incoming.IsConnected) existing.IsConnected = true;
            if (incoming.IsManual) existing.IsManual = true;
        }
        else
        {
            _peers.Add(incoming);
            existing = incoming;
        }

        if (PeerComboBox.SelectedItem is null &&
            (selectIfNone || string.Equals(existing.ShortName, _settings.LastSelectedPeer, StringComparison.OrdinalIgnoreCase)))
        {
            PeerComboBox.SelectedItem = existing;
        }

        UpdateConnectionBanner();
    }

    private void RemoveDiscoveredPeer(Guid peerId)
    {
        var existing = _peers.FirstOrDefault(p => p.PeerId == peerId && !p.IsManual && !p.IsConnected);
        if (existing is not null)
        {
            _peers.Remove(existing);
            UpdateConnectionBanner();
        }
    }

    private void UpdateConnectionBanner()
    {
        var selected = GetSelectedPeer();
        if (selected is null)
        {
            ConnectionStatusPrefix.Text = "Status:";
            ConnectedPeerText.Text = _peers.Count > 0 ? $"{_peers.Count} peer(s) available" : "Listening for LAN peers";
            ConnectDisconnectButton.Content = "Connect";
            ConnectDisconnectButton.IsEnabled = false;
            return;
        }

        ConnectDisconnectButton.IsEnabled = true;
        if (selected.IsConnected)
        {
            ConnectionStatusPrefix.Text = "Connected:";
            ConnectedPeerText.Text = selected.ShortName;
            ConnectDisconnectButton.Content = "Disconnect";
        }
        else
        {
            ConnectionStatusPrefix.Text = "Selected:";
            ConnectedPeerText.Text = selected.ShortName;
            ConnectDisconnectButton.Content = "Connect";
        }
    }

    private void AddSystemChatMessage(string text)
    {
        AddChatMessageToFeed(new ChatMessage
        {
            SenderName = "System",
            Text = text,
            TimestampUtc = DateTime.UtcNow,
            IsSystem = true
        });
    }

    private void AddChatMessageToFeed(ChatMessage message)
    {
        _allChatMessages.Add(message);
        if (MatchesChatSearch(message))
        {
            _visibleChatMessages.Add(message);
            ChatScrollViewer.ScrollToEnd();
        }
    }

    private bool MatchesChatSearch(ChatMessage message)
    {
        if (string.IsNullOrWhiteSpace(_chatSearchQuery))
        {
            return true;
        }

        return message.Text.Contains(_chatSearchQuery, StringComparison.OrdinalIgnoreCase) ||
               message.SenderName.Contains(_chatSearchQuery, StringComparison.OrdinalIgnoreCase);
    }

    private void RefreshFilteredChat()
    {
        _visibleChatMessages.Clear();
        foreach (var msg in _allChatMessages.Where(MatchesChatSearch))
        {
            _visibleChatMessages.Add(msg);
        }

        ChatScrollViewer.ScrollToEnd();
    }

    private void HandleIncomingChatUi(ChatMessage message)
    {
        AddChatMessageToFeed(message);
        TypingIndicatorText.Visibility = Visibility.Collapsed;

        _historyStore.Add(new HistoryEntry
        {
            TimestampUtc = message.TimestampUtc,
            SenderName = message.SenderName,
            PeerName = message.PeerContext,
            Direction = "Received",
            MessageText = message.Text
        });
        RefreshHistoryList();

        _soundService.PlayNotification();
        ShowToastIfMinimized($"Message from {message.SenderName}", message.Text);
    }

    private void ShowToastIfMinimized(string title, string body)
    {
        if (!_settings.ShowDesktopNotifications || WindowState != WindowState.Minimized)
        {
            return;
        }

        var toast = new NotificationToastWindow(title, body, () =>
        {
            WindowState = WindowState.Normal;
            Activate();
        });
        toast.Show();
    }

    private void AppendLog(LogLevel level, string message)
    {
        var entry = new LogEntry { Level = level, Message = message };
        Dispatcher.BeginInvoke(() =>
        {
            if (LogsTextBox.Text.Length > 0)
            {
                LogsTextBox.AppendText(Environment.NewLine);
            }

            LogsTextBox.AppendText(entry.FormattedLine);
            LogsTextBox.ScrollToEnd();
        });
    }

    private async Task SendCurrentMessageAsync()
    {
        var text = MessageInputBox.Text.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var targetPeer = GetSelectedPeer();
        if (targetPeer is null && string.IsNullOrWhiteSpace(_settings.MasterIp))
        {
            MessageBox.Show(
                this,
                "Please select a LAN peer from the dropdown or use 'Direct IP' to connect before sending a message.",
                "No Peer Selected",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        MessageInputBox.Clear();
        _typingStopTimer.Stop();
        _localTypingActive = false;

        try
        {
            var sent = await _networkService.SendChatMessageAsync(text, targetPeer);
            AddChatMessageToFeed(sent);

            _historyStore.Add(new HistoryEntry
            {
                TimestampUtc = sent.TimestampUtc,
                SenderName = sent.SenderName,
                PeerName = sent.PeerContext,
                Direction = "Sent",
                MessageText = sent.Text
            });
            RefreshHistoryList();
            UpdateConnectionBanner();
        }
        catch (Exception ex)
        {
            MessageInputBox.Text = text;
            AddSystemChatMessage($"Message failed: {ex.Message}");
            AppendLog(LogLevel.Error, $"Failed sending chat message: {ex.Message}");
        }
    }

    private async Task SendFilesAsync(IEnumerable<string> filePaths)
    {
        var validFiles = filePaths.Where(File.Exists).ToList();
        if (validFiles.Count == 0)
        {
            MessageBox.Show(this, "Only files (not folders) can be transferred.", "File Transfer", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var targetPeer = GetSelectedPeer();
        if (targetPeer is null)
        {
            if (!string.IsNullOrWhiteSpace(_settings.MasterIp))
            {
                targetPeer = new PeerInfo
                {
                    DisplayName = _settings.MasterIp,
                    MachineName = _settings.MasterIp,
                    IpAddress = _settings.MasterIp,
                    Port = _settings.Port,
                    IsManual = true
                };
            }
            else
            {
                MessageBox.Show(this, "Select a peer or connect via Direct IP before sending files.", "No Peer Selected", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
        }

        if (_isSendingFile)
        {
            MessageBox.Show(this, "A file transfer is already in progress. Please wait or cancel it first.", "Transfer In Progress", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var summary = validFiles.Count == 1
            ? $"Send '{Path.GetFileName(validFiles[0])}' ({ReceivedFileItem.FormatBytes(new FileInfo(validFiles[0]).Length)}) to {targetPeer.ShortName}?"
            : $"Send {validFiles.Count} files to {targetPeer.ShortName}?";

        if (MessageBox.Show(this, summary, "Confirm File Transfer", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        _isSendingFile = true;
        SendProgressBanner.Visibility = Visibility.Visible;

        try
        {
            foreach (var path in validFiles)
            {
                var name = Path.GetFileName(path);
                SendProgressLabel.Text = name.Length > 26 ? $"Sending {name[..23]}..." : $"Sending {name}";
                SendProgressBar.Value = 0;
                SendPercentText.Text = "0%";

                var progress = new Progress<FileSendProgress>(p =>
                {
                    SendProgressBar.Value = p.Percent;
                    SendPercentText.Text = $"{(int)Math.Round(p.Percent * 100)}%";
                });

                AddSystemChatMessage($"Offering '{name}' to {targetPeer.ShortName}...");
                var result = await _networkService.SendFileAsync(path, targetPeer, progress);

                if (result.Succeeded)
                {
                    AddSystemChatMessage($"Sent '{name}' to {targetPeer.ShortName}.");
                }
                else if (result.Declined)
                {
                    AddSystemChatMessage($"'{name}' was declined by {targetPeer.ShortName}.");
                }
                else if (result.Canceled)
                {
                    AddSystemChatMessage($"Sending '{name}' was canceled.");
                    break;
                }
                else
                {
                    AddSystemChatMessage($"Failed to send '{name}': {result.Message}");
                }
            }
        }
        finally
        {
            _isSendingFile = false;
            SendProgressBanner.Visibility = Visibility.Collapsed;
            SendProgressBar.Value = 0;
        }
    }

    #region Window Chrome & Header Events

    private void MinimizeButton_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void MaximizeButton_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        MaximizeGlyph.Text = WindowState == WindowState.Maximized ? "❐" : "▢";
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void MuteButton_Click(object sender, RoutedEventArgs e)
    {
        _settings.MuteNotifications = !_settings.MuteNotifications;
        ApplyMuteState();
        _settingsStore.Save(_settings);
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        var hasActiveTransfer = _isSendingFile || _receivedFiles.Any(f => f.CanCancel);
        if (hasActiveTransfer)
        {
            var confirm = MessageBox.Show(
                this,
                "A file transfer is currently in progress. Exit EasyChat and cancel it?",
                "Exit EasyChat",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (confirm != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                return;
            }
        }

        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
        _typingStopTimer.Stop();
        _remoteTypingClearTimer.Stop();

        foreach (var file in _receivedFiles)
        {
            file.Dispose();
        }

        _discoveryService.Dispose();
        _networkService.Dispose();
        _soundService.Dispose();
        try
        {
            _upnpMapper.RemoveMappingAsync().GetAwaiter().GetResult();
        }
        catch
        {
        }
    }

    #endregion

    #region Peer Toolbar Events

    private void PeerComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var selected = GetSelectedPeer();
        if (selected is not null)
        {
            _settings.LastSelectedPeer = selected.ShortName;
        }

        UpdateConnectionBanner();
    }

    private async void RefreshPeers_Click(object sender, RoutedEventArgs e)
    {
        UpdateNetworkStatusIndicator();
        await _discoveryService.BroadcastNowAsync();
        AppendLog(LogLevel.Info, "Broadcasted LAN peer discovery ping.");
    }

    private void DirectConnectToggle_Click(object sender, RoutedEventArgs e)
    {
        DirectConnectPanel.Visibility = DirectConnectPanel.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;

        if (DirectConnectPanel.Visibility == Visibility.Visible)
        {
            if (string.IsNullOrWhiteSpace(QuickHostTextBox.Text) && !string.IsNullOrWhiteSpace(_settings.MasterIp))
            {
                QuickHostTextBox.Text = _settings.MasterIp;
            }

            QuickPortTextBox.Text = _settings.Port.ToString();
            QuickHostTextBox.Focus();
        }
    }

    private async void QuickConnect_Click(object sender, RoutedEventArgs e)
    {
        var rawInput = QuickHostTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(rawInput))
        {
            MessageBox.Show(this, "Enter a LAN IP, Internet hostname/IP, or easychat:// invite link.", "Connect to Peer", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var fallbackPort = int.TryParse(QuickPortTextBox.Text.Trim(), out var p) && p is >= 1 and <= 65535
            ? p
            : _settings.Port;

        if (!InviteLinkParser.TryParse(rawInput, fallbackPort, out var parsed) || parsed is null)
        {
            MessageBox.Show(this, "Could not parse address. Use a hostname, IP address, host:port, or easychat://host:port?group=ROOM invite link.", "Invalid Address", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!string.IsNullOrWhiteSpace(parsed.Workgroup) &&
            !string.Equals(parsed.Workgroup, _settings.Workgroup, StringComparison.OrdinalIgnoreCase))
        {
            var switchGroup = MessageBox.Show(
                this,
                $"This invite link specifies Workgroup '{parsed.Workgroup}' (your current Workgroup is '{_settings.Workgroup}'). Switch to '{parsed.Workgroup}' so encryption keys match?",
                "Switch Workgroup",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (switchGroup == MessageBoxResult.Yes)
            {
                _settings.Workgroup = parsed.Workgroup;
                _settings.Normalize();
                _networkService.UpdateSettings(_settings);
                _discoveryService.Start(_settings.DisplayName, _settings.Workgroup, _networkService.BoundPort);
                PopulateSettingsUi();
            }
        }

        try
        {
            var peer = await _networkService.ConnectToPeerAsync(parsed.Host, parsed.Port);
            peer.IsManual = true;
            UpsertPeer(peer, selectIfNone: false);
            PeerComboBox.SelectedItem = FindPeer(peer.PeerId, peer.Endpoint);
            DirectConnectPanel.Visibility = Visibility.Collapsed;
            UpdateConnectionBanner();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not connect to {parsed.Host}:{parsed.Port}.\n\n{ex.Message}", "Connection Failed", MessageBoxButton.OK, MessageBoxImage.Error);
            AppendLog(LogLevel.Error, $"Connect to {parsed.Host}:{parsed.Port} failed: {ex.Message}");
        }
    }

    private void CopyLanInvite_Click(object sender, RoutedEventArgs e)
    {
        var lanIp = UpnpPortMapper.GetPrimaryLocalIpv4Address() ?? "127.0.0.1";
        var invite = InviteLinkParser.CreateInviteLink(lanIp, _networkService.BoundPort, _settings.Workgroup);
        Clipboard.SetText(invite);
        MyInviteStatusText.Text = $"Copied LAN invite: {invite}";
        AppendLog(LogLevel.Info, $"Copied LAN invite link: {invite}");
    }

    private void CopyInternetInvite_Click(object sender, RoutedEventArgs e)
    {
        var publicHost = GetEffectivePublicHost();
        if (string.IsNullOrWhiteSpace(publicHost))
        {
            MessageBox.Show(this, "No public IP or hostname is available yet. Enable Internet Access in Settings or enter a Public Hostname / DDNS.", "Internet Invite", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var invite = InviteLinkParser.CreateInviteLink(publicHost, _networkService.BoundPort, _settings.Workgroup);
        Clipboard.SetText(invite);
        MyInviteStatusText.Text = $"Copied Internet invite: {invite}";
        AppendLog(LogLevel.Info, "Copied Internet invite link to clipboard.");
    }

    private async void ConnectDisconnect_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedPeer();
        if (selected is null)
        {
            return;
        }

        if (selected.IsConnected)
        {
            await _networkService.DisconnectPeerAsync(selected.Endpoint);
            selected.IsConnected = false;
            UpdateConnectionBanner();
            return;
        }

        try
        {
            await _networkService.ConnectToPeerAsync(selected.IpAddress, selected.Port);
            selected.IsConnected = true;
            UpdateConnectionBanner();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not connect to {selected.DisplayLabel}.\n\n{ex.Message}", "Connection Failed", MessageBoxButton.OK, MessageBoxImage.Error);
            AppendLog(LogLevel.Error, $"Connection to {selected.Endpoint} failed: {ex.Message}");
        }
    }

    #endregion

    #region Chat Events

    private async void SendButton_Click(object sender, RoutedEventArgs e)
    {
        await SendCurrentMessageAsync();
    }

    private async void MessageInputBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                var caret = MessageInputBox.CaretIndex;
                MessageInputBox.Text = MessageInputBox.Text.Insert(caret, Environment.NewLine);
                MessageInputBox.CaretIndex = caret + Environment.NewLine.Length;
                e.Handled = true;
                return;
            }

            e.Handled = true;
            await SendCurrentMessageAsync();
        }
    }

    private async void MessageInputBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(MessageInputBox.Text))
        {
            if (_localTypingActive)
            {
                _localTypingActive = false;
                _typingStopTimer.Stop();
                await _networkService.SendTypingIndicatorAsync(false, GetSelectedPeer());
            }

            return;
        }

        if (!_localTypingActive)
        {
            _localTypingActive = true;
            await _networkService.SendTypingIndicatorAsync(true, GetSelectedPeer());
        }

        _typingStopTimer.Stop();
        _typingStopTimer.Start();
    }

    private async void AttachFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select file(s) to send over LAN",
            Multiselect = true
        };

        if (dialog.ShowDialog(this) == true)
        {
            await SendFilesAsync(dialog.FileNames);
        }
    }

    private void ToggleChatSearch_Click(object sender, RoutedEventArgs e)
    {
        if (ChatSearchBar.Visibility == Visibility.Visible)
        {
            CloseChatSearch_Click(sender, e);
        }
        else
        {
            ChatSearchBar.Visibility = Visibility.Visible;
            ChatSearchTextBox.Focus();
        }
    }

    private void CloseChatSearch_Click(object sender, RoutedEventArgs e)
    {
        ChatSearchTextBox.Clear();
        _chatSearchQuery = string.Empty;
        ChatSearchBar.Visibility = Visibility.Collapsed;
        RefreshFilteredChat();
    }

    private void ChatSearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _chatSearchQuery = ChatSearchTextBox.Text.Trim();
        RefreshFilteredChat();
    }

    private void CancelOutgoingSend_Click(object sender, RoutedEventArgs e)
    {
        _networkService.CancelOutgoingTransfers();
    }

    private void ChatArea_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            var peer = GetSelectedPeer();
            DropTargetSubtitle.Text = peer is not null
                ? $"Will send to {peer.ShortName} with SHA-256 verification"
                : "Select a peer first to send dropped files";
            DropOverlay.Visibility = Visibility.Visible;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }

        e.Handled = true;
    }

    private void ChatArea_DragLeave(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
    }

    private async void ChatArea_Drop(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            return;
        }

        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            e.Handled = true;
            await SendFilesAsync(files);
        }
    }

    #endregion

    #region Downloads, History, Logs & Tab Events

    private void MainTabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, MainTabControl))
        {
            return;
        }

        if (TabDownloads.IsSelected && _unreadDownloadsCount > 0)
        {
            _unreadDownloadsCount = 0;
            UpdateDownloadsTabHeader();
        }
    }

    private void OpenDownloadsFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_settings.DownloadFolder);
            Process.Start(new ProcessStartInfo(_settings.DownloadFolder) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not open folder:\n{ex.Message}", "Downloads Folder", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void CancelIncomingFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ReceivedFileItem item })
        {
            await _networkService.CancelIncomingFileAsync(item.TransferId);
        }
    }

    private void SaveFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ReceivedFileItem item })
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(_settings.DownloadFolder);
        }
        catch
        {
        }

        var saveDialog = new SaveFileDialog
        {
            Title = "Save Received File",
            FileName = item.FileName,
            InitialDirectory = Directory.Exists(_settings.DownloadFolder) ? _settings.DownloadFolder : AppSettings.GetDefaultDownloadFolder()
        };

        if (saveDialog.ShowDialog(this) == true)
        {
            try
            {
                item.SaveToDisk(saveDialog.FileName);
                AppendLog(LogLevel.Info, $"Saved '{item.FileName}' to '{saveDialog.FileName}'.");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Failed to save file:\n{ex.Message}", "Save Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    private void OpenSavedFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ReceivedFileItem item } && item.CanOpenSaved && item.SavedFilePath is not null)
        {
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{item.SavedFilePath}\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Could not reveal file:\n{ex.Message}", "Open File", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    private void DeleteFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ReceivedFileItem item })
        {
            _receivedFiles.Remove(item);
            item.Dispose();
            AppendLog(LogLevel.Info, $"Removed '{item.FileName}' from downloads list.");
        }
    }

    private void HistorySearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        RefreshHistoryList();
    }

    private void DeleteHistoryItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: HistoryEntry entry })
        {
            _historyStore.Remove(entry.Id);
            _visibleHistory.Remove(entry);
        }
    }

    private void ExportHistory_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Export EasyChat Message History",
            Filter = "Text Files (*.txt)|*.txt",
            FileName = $"EasyChat_History_{DateTime.Now:yyyyMMdd}.txt"
        };

        if (dialog.ShowDialog(this) == true)
        {
            try
            {
                _historyStore.ExportToTextFile(dialog.FileName);
                AppendLog(LogLevel.Info, $"Exported message history to '{dialog.FileName}'.");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Failed to export history:\n{ex.Message}", "Export Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    private void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        if (_visibleHistory.Count == 0)
        {
            return;
        }

        if (MessageBox.Show(this, "Delete all saved message history?", "Clear History", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            _historyStore.Clear();
            RefreshHistoryList();
        }
    }

    private void CopyLog_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(LogsTextBox.Text))
        {
            Clipboard.SetText(LogsTextBox.Text);
        }
    }

    private void ClearLog_Click(object sender, RoutedEventArgs e)
    {
        LogsTextBox.Clear();
    }

    #endregion

    #region Settings Events

    private void BrowseDownloadFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Select Default Downloads Folder",
            InitialDirectory = Directory.Exists(DownloadFolderTextBox.Text)
                ? DownloadFolderTextBox.Text
                : AppSettings.GetDefaultDownloadFolder()
        };

        if (dialog.ShowDialog(this) == true)
        {
            DownloadFolderTextBox.Text = dialog.FolderName;
        }
    }

    private void DarkModeCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressThemeCheckboxEvents)
        {
            return;
        }

        App.ApplyTheme(DarkModeCheckBox.IsChecked == true);
    }

    private void ResetSettings_Click(object sender, RoutedEventArgs e)
    {
        var defaults = new AppSettings();
        defaults.Normalize();
        _settings = defaults;
        PopulateSettingsUi();
        App.ApplyTheme(_settings.DarkMode);
        SettingsSavedNotice.Text = "Defaults restored (click Save Settings to persist).";
    }

    private void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(PortTextBox.Text.Trim(), out var parsedPort) || parsedPort is < 1024 or > 65535)
        {
            MessageBox.Show(this, "Listening port must be a number between 1024 and 65535.", "Invalid Port", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var previousPort = _settings.Port;
        var previousWorkgroup = _settings.Workgroup;

        _settings.DisplayName = DisplayNameTextBox.Text.Trim();
        _settings.Workgroup = WorkgroupTextBox.Text.Trim();
        _settings.MasterIp = MasterIpTextBox.Text.Trim();
        _settings.Port = parsedPort;
        _settings.DownloadFolder = DownloadFolderTextBox.Text.Trim();
        _settings.UseEncryption = UseEncryptionCheckBox.IsChecked == true;
        _settings.UseCompression = UseCompressionCheckBox.IsChecked == true;
        _settings.EnableMessageRelay = EnableRelayCheckBox.IsChecked == true;
        _settings.EnableInternetAccess = EnableInternetCheckBox.IsChecked == true;
        _settings.PublicHostOverride = PublicHostTextBox.Text.Trim();
        _settings.AutoAcceptFiles = AutoAcceptFilesCheckBox.IsChecked == true;
        _settings.ShowDesktopNotifications = DesktopNotificationsCheckBox.IsChecked == true;
        _settings.DarkMode = DarkModeCheckBox.IsChecked == true;
        _settings.Normalize();

        _settingsStore.Save(_settings);
        _networkService.UpdateSettings(_settings);
        App.ApplyTheme(_settings.DarkMode);
        UpdateHeaderBadges();
        PopulateSettingsUi();

        if (previousPort != _settings.Port)
        {
            try
            {
                _networkService.StartListening(_settings.Port);
                _discoveryService.Start(_settings.DisplayName, _settings.Workgroup, _networkService.BoundPort);
                UpdateNetworkStatusIndicator();
                AddSystemChatMessage($"Restarted listener on port {_networkService.BoundPort}.");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Settings saved, but restarting listener failed:\n{ex.Message}", "Listener Warning", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        else if (!string.Equals(previousWorkgroup, _settings.Workgroup, StringComparison.OrdinalIgnoreCase))
        {
            _discoveryService.Start(_settings.DisplayName, _settings.Workgroup, _networkService.BoundPort);
            AppendLog(LogLevel.Info, $"Switched discovery workgroup to '{_settings.Workgroup}'.");
        }
        else
        {
            _discoveryService.UpdateLocalIdentity(_settings.DisplayName, _settings.Workgroup, _networkService.BoundPort);
            _ = _discoveryService.BroadcastNowAsync();
        }

        if (!string.IsNullOrWhiteSpace(_settings.MasterIp))
        {
            UpsertPeer(new PeerInfo
            {
                DisplayName = _settings.MasterIp,
                MachineName = _settings.MasterIp,
                IpAddress = _settings.MasterIp,
                Port = _settings.Port,
                Workgroup = _settings.Workgroup,
                IsManual = true
            });
        }

        SettingsSavedNotice.Text = "Settings saved successfully!";
        AppendLog(LogLevel.Info, "Settings saved and applied.");
        _ = RefreshInternetMappingAsync();
    }

    #endregion
}
