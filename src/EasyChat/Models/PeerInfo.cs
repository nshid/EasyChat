using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace EasyChat.Models;

/// <summary>
/// Represents a discovered or manually configured EasyChat peer on the LAN.
/// </summary>
public sealed class PeerInfo : INotifyPropertyChanged
{
    private string _displayName = string.Empty;
    private string _machineName = string.Empty;
    private string _ipAddress = string.Empty;
    private int _port = 10000;
    private string _workgroup = "WORKGROUP";
    private DateTime _lastSeenUtc = DateTime.UtcNow;
    private bool _isManual;
    private bool _isConnected;

    public Guid PeerId { get; set; } = Guid.NewGuid();

    public string DisplayName
    {
        get => _displayName;
        set { if (_displayName != value) { _displayName = value; OnPropertyChanged(); OnPropertyChanged(nameof(DisplayLabel)); } }
    }

    public string MachineName
    {
        get => _machineName;
        set { if (_machineName != value) { _machineName = value; OnPropertyChanged(); OnPropertyChanged(nameof(DisplayLabel)); } }
    }

    public string IpAddress
    {
        get => _ipAddress;
        set { if (_ipAddress != value) { _ipAddress = value; OnPropertyChanged(); OnPropertyChanged(nameof(Endpoint)); OnPropertyChanged(nameof(DisplayLabel)); } }
    }

    public int Port
    {
        get => _port;
        set { if (_port != value) { _port = value; OnPropertyChanged(); OnPropertyChanged(nameof(Endpoint)); OnPropertyChanged(nameof(DisplayLabel)); } }
    }

    public string Workgroup
    {
        get => _workgroup;
        set { if (_workgroup != value) { _workgroup = value; OnPropertyChanged(); } }
    }

    public DateTime LastSeenUtc
    {
        get => _lastSeenUtc;
        set { if (_lastSeenUtc != value) { _lastSeenUtc = value; OnPropertyChanged(); } }
    }

    public bool IsManual
    {
        get => _isManual;
        set { if (_isManual != value) { _isManual = value; OnPropertyChanged(); } }
    }

    public bool IsConnected
    {
        get => _isConnected;
        set { if (_isConnected != value) { _isConnected = value; OnPropertyChanged(); } }
    }

    public string Endpoint => $"{IpAddress}:{Port}";

    public string DisplayLabel
    {
        get
        {
            var primary = string.IsNullOrWhiteSpace(DisplayName) ? MachineName : DisplayName;
            if (string.IsNullOrWhiteSpace(primary))
            {
                return Endpoint;
            }

            return $"{primary} ({IpAddress}:{Port})";
        }
    }

    public string ShortName => string.IsNullOrWhiteSpace(DisplayName)
        ? (string.IsNullOrWhiteSpace(MachineName) ? Endpoint : MachineName)
        : DisplayName;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    public override string ToString() => DisplayLabel;
}
