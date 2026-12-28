using System.IO;

namespace EasyChat.Models;

/// <summary>
/// Persistent user configuration for EasyChat.
/// </summary>
public sealed class AppSettings
{
    public string DisplayName { get; set; } = Environment.MachineName;
    public string Workgroup { get; set; } = "WORKGROUP";
    public string MasterIp { get; set; } = string.Empty;
    public int Port { get; set; } = 10000;
    public string LastSelectedPeer { get; set; } = string.Empty;
    public bool UseEncryption { get; set; } = true;
    public bool UseCompression { get; set; } = true;
    public string DownloadFolder { get; set; } = GetDefaultDownloadFolder();
    public bool AutoAcceptFiles { get; set; } = false;
    public bool MuteNotifications { get; set; } = false;
    public bool ShowDesktopNotifications { get; set; } = true;
    public bool EnableMessageRelay { get; set; } = true;
    public bool EnableInternetAccess { get; set; } = true;
    public string PublicHostOverride { get; set; } = string.Empty;
    public bool DarkMode { get; set; } = false;

    public static string GetDefaultDownloadFolder()
    {
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrWhiteSpace(docs))
        {
            docs = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        return Path.Combine(docs, "EasyChat");
    }

    public AppSettings Clone() => new()
    {
        DisplayName = DisplayName,
        Workgroup = Workgroup,
        MasterIp = MasterIp,
        Port = Port,
        LastSelectedPeer = LastSelectedPeer,
        UseEncryption = UseEncryption,
        UseCompression = UseCompression,
        DownloadFolder = DownloadFolder,
        AutoAcceptFiles = AutoAcceptFiles,
        MuteNotifications = MuteNotifications,
        ShowDesktopNotifications = ShowDesktopNotifications,
        EnableMessageRelay = EnableMessageRelay,
        EnableInternetAccess = EnableInternetAccess,
        PublicHostOverride = PublicHostOverride,
        DarkMode = DarkMode
    };

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(DisplayName))
        {
            DisplayName = Environment.MachineName;
        }
        else
        {
            DisplayName = DisplayName.Trim();
        }

        Workgroup = string.IsNullOrWhiteSpace(Workgroup)
            ? "WORKGROUP"
            : Workgroup.Trim().ToUpperInvariant();

        MasterIp = MasterIp?.Trim() ?? string.Empty;

        if (Port is < 1024 or > 65535)
        {
            Port = 10000;
        }

        LastSelectedPeer = LastSelectedPeer?.Trim() ?? string.Empty;
        PublicHostOverride = PublicHostOverride?.Trim() ?? string.Empty;

        if (string.IsNullOrWhiteSpace(DownloadFolder))
        {
            DownloadFolder = GetDefaultDownloadFolder();
        }
        else
        {
            DownloadFolder = DownloadFolder.Trim();
        }
    }
}
