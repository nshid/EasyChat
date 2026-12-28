using System.IO;
using EasyChat.Models;
using EasyChat.Services;
using Xunit;

namespace EasyChat.Tests;

public sealed class StoresTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"EasyChat_Tests_{Guid.NewGuid():N}");

    [Fact]
    public void SettingsStore_SavesAndReloadsNormalizedSettings()
    {
        var store = new SettingsStore(_tempDir);
        var settings = new AppSettings
        {
            DisplayName = "  Alex  ",
            Workgroup = "engineering",
            MasterIp = "192.168.1.50",
            Port = 12345,
            UseEncryption = true,
            UseCompression = false,
            EnableInternetAccess = true,
            PublicHostOverride = "chat.example.com",
            DownloadFolder = Path.Combine(_tempDir, "Downloads"),
            DarkMode = true
        };

        store.Save(settings);
        var reloaded = store.Load();

        Assert.Equal("Alex", reloaded.DisplayName);
        Assert.Equal("ENGINEERING", reloaded.Workgroup);
        Assert.Equal("192.168.1.50", reloaded.MasterIp);
        Assert.Equal(12345, reloaded.Port);
        Assert.True(reloaded.UseEncryption);
        Assert.False(reloaded.UseCompression);
        Assert.True(reloaded.EnableInternetAccess);
        Assert.Equal("chat.example.com", reloaded.PublicHostOverride);
        Assert.True(reloaded.DarkMode);
    }

    [Fact]
    public void SettingsStore_RecoversGracefullyFromCorruptFile()
    {
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(Path.Combine(_tempDir, "settings.json"), "{ not valid json");

        var store = new SettingsStore(_tempDir);
        var loaded = store.Load();

        Assert.Equal("WORKGROUP", loaded.Workgroup);
        Assert.Equal(10000, loaded.Port);
    }

    [Fact]
    public void HistoryStore_PersistsSearchesExportsAndClears()
    {
        var store = new HistoryStore(_tempDir);
        store.Load();

        var e1 = new HistoryEntry { SenderName = "Alex", PeerName = "Jordan", Direction = "Sent", MessageText = "Deploying build 1.0" };
        var e2 = new HistoryEntry { SenderName = "Jordan", PeerName = "Alex", Direction = "Received", MessageText = "Looks great!" };
        store.Add(e1);
        store.Add(e2);

        var reloadedStore = new HistoryStore(_tempDir);
        var all = reloadedStore.Load();
        Assert.Equal(2, all.Count);

        var matches = reloadedStore.Search("deploying");
        Assert.Single(matches);
        Assert.Equal("Alex", matches[0].SenderName);

        var exportPath = Path.Combine(_tempDir, "export.txt");
        reloadedStore.ExportToTextFile(exportPath);
        var exported = File.ReadAllText(exportPath);
        Assert.Contains("Deploying build 1.0", exported);
        Assert.Contains("Looks great!", exported);

        reloadedStore.Remove(e1.Id);
        Assert.Single(reloadedStore.Search(null));

        reloadedStore.Clear();
        Assert.Empty(reloadedStore.Load());
    }

    [Fact]
    public void ReceivedFileItem_SanitizesPathTraversalFilenames()
    {
        Assert.Equal("evil.exe", ReceivedFileItem.SanitizeFileName(@"..\..\Windows\System32\evil.exe"));
        Assert.Equal("report.pdf", ReceivedFileItem.SanitizeFileName("/etc/passwd/../report.pdf"));
        Assert.Equal("received_file", ReceivedFileItem.SanitizeFileName("   "));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
        }
    }
}
