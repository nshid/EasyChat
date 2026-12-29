using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using EasyChat.Models;
using EasyChat.Networking;
using Xunit;

namespace EasyChat.Tests;

public sealed class ChatNetworkServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"EasyChat_NetTests_{Guid.NewGuid():N}");

    [Fact]
    public async Task PeerToPeerChat_EncryptedAndCompressed_DeliversMessage()
    {
        var settingsA = CreateSettings("Alex", "LABROOM", "shared-key", encrypt: true, compress: true);
        var settingsB = CreateSettings("Jordan", "LABROOM", "shared-key", encrypt: true, compress: true);

        await using var peerA = new ChatNetworkService(settingsA, Path.Combine(_tempDir, "tempA"));
        await using var peerB = new ChatNetworkService(settingsB, Path.Combine(_tempDir, "tempB"));

        var receivedTcs = new TaskCompletionSource<ChatMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        peerB.ChatMessageReceived += msg => receivedTcs.TrySetResult(msg);

        peerA.StartListening(0, allowEphemeralFallback: false);
        peerB.StartListening(0, allowEphemeralFallback: false);

        var targetB = new PeerInfo { IpAddress = "127.0.0.1", Port = peerB.BoundPort, DisplayName = "Jordan" };
        await peerA.SendChatMessageAsync("Hello over encrypted LAN! https://example.org", targetB);

        var received = await receivedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Alex", received.SenderName);
        Assert.Equal("Hello over encrypted LAN! https://example.org", received.Text);
        Assert.False(received.IsLocal);
    }

    [Fact]
    public async Task FileTransfer_EndToEnd_VerifiesSha256AndSavesToDisk()
    {
        Directory.CreateDirectory(_tempDir);
        var sourcePath = Path.Combine(_tempDir, "sample_report.bin");
        var payload = new byte[220 * 1024]; // Multi-chunk (> 3 chunks at 64 KB)
        Random.Shared.NextBytes(payload);
        await File.WriteAllBytesAsync(sourcePath, payload);

        var settingsA = CreateSettings("Alex", "WORKGROUP", "file-key", encrypt: true, compress: true);
        var settingsB = CreateSettings("Jordan", "WORKGROUP", "file-key", encrypt: true, compress: true);

        await using var sender = new ChatNetworkService(settingsA, Path.Combine(_tempDir, "senderTemp"));
        await using var receiver = new ChatNetworkService(settingsB, Path.Combine(_tempDir, "receiverTemp"));

        receiver.ConfirmIncomingFileAsync = _ => Task.FromResult(true);

        var completedTcs = new TaskCompletionSource<ReceivedFileItem>(TaskCreationOptions.RunContinuationsAsynchronously);
        receiver.IncomingFileCompleted += item => completedTcs.TrySetResult(item);

        sender.StartListening(0, allowEphemeralFallback: false);
        receiver.StartListening(0, allowEphemeralFallback: false);

        var target = new PeerInfo { IpAddress = "127.0.0.1", Port = receiver.BoundPort, DisplayName = "Jordan" };
        var sendResult = await sender.SendFileAsync(sourcePath, target);

        Assert.True(sendResult.Succeeded, sendResult.Message);

        var receivedItem = await completedTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("sample_report.bin", receivedItem.FileName);
        Assert.True(receivedItem.IsCompleted);
        Assert.True(receivedItem.IntegrityVerified);
        Assert.Equal(1.0, receivedItem.CompletedPercent, precision: 3);

        var savedPath = Path.Combine(_tempDir, "saved_report.bin");
        receivedItem.SaveToDisk(savedPath);
        var savedBytes = await File.ReadAllBytesAsync(savedPath);
        Assert.Equal(payload, savedBytes);

        receivedItem.Dispose();
    }

    [Fact]
    public async Task FileTransfer_ZeroByteFile_CompletesCleanly()
    {
        Directory.CreateDirectory(_tempDir);
        var emptyFile = Path.Combine(_tempDir, "empty.txt");
        await File.WriteAllBytesAsync(emptyFile, []);

        var settingsA = CreateSettings("Alex", "WORKGROUP", "", encrypt: true, compress: true);
        var settingsB = CreateSettings("Jordan", "WORKGROUP", "", encrypt: true, compress: true);

        await using var sender = new ChatNetworkService(settingsA, Path.Combine(_tempDir, "emptyA"));
        await using var receiver = new ChatNetworkService(settingsB, Path.Combine(_tempDir, "emptyB"));
        receiver.ConfirmIncomingFileAsync = _ => Task.FromResult(true);

        var completedTcs = new TaskCompletionSource<ReceivedFileItem>(TaskCreationOptions.RunContinuationsAsynchronously);
        receiver.IncomingFileCompleted += item => completedTcs.TrySetResult(item);

        sender.StartListening(0, allowEphemeralFallback: false);
        receiver.StartListening(0, allowEphemeralFallback: false);

        var target = new PeerInfo { IpAddress = "127.0.0.1", Port = receiver.BoundPort, DisplayName = "Jordan" };
        var result = await sender.SendFileAsync(emptyFile, target);

        Assert.True(result.Succeeded);
        var item = await completedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, item.TotalBytes);
        Assert.Equal(1.0, item.CompletedPercent);
        Assert.True(item.IntegrityVerified);
        item.Dispose();
    }

    [Fact]
    public async Task FileTransfer_DeclinedByRecipient_ReturnsDeclinedResult()
    {
        Directory.CreateDirectory(_tempDir);
        var sourcePath = Path.Combine(_tempDir, "notes.txt");
        await File.WriteAllTextAsync(sourcePath, "Decline test");

        var settingsA = CreateSettings("Alex", "WORKGROUP", "", encrypt: false, compress: false);
        var settingsB = CreateSettings("Jordan", "WORKGROUP", "", encrypt: false, compress: false);

        await using var sender = new ChatNetworkService(settingsA, Path.Combine(_tempDir, "decA"));
        await using var receiver = new ChatNetworkService(settingsB, Path.Combine(_tempDir, "decB"));
        receiver.ConfirmIncomingFileAsync = _ => Task.FromResult(false);

        sender.StartListening(0, allowEphemeralFallback: false);
        receiver.StartListening(0, allowEphemeralFallback: false);

        var target = new PeerInfo { IpAddress = "127.0.0.1", Port = receiver.BoundPort, DisplayName = "Jordan" };
        var result = await sender.SendFileAsync(sourcePath, target);

        Assert.False(result.Succeeded);
        Assert.True(result.Declined);
    }

    [Fact]
    public async Task FileTransfer_ResumesFromExistingPartialFileAndVerifiesSha256()
    {
        Directory.CreateDirectory(_tempDir);
        var sourcePath = Path.Combine(_tempDir, "resume_sample.bin");
        var payload = new byte[180 * 1024];
        Random.Shared.NextBytes(payload);
        await File.WriteAllBytesAsync(sourcePath, payload);

        var sha256 = await CryptoCompressionPipeline.ComputeFileSha256Async(sourcePath);
        var receiverTemp = Path.Combine(_tempDir, "recResumeTemp");
        Directory.CreateDirectory(receiverTemp);

        // Pre-populate the first 90 KB in the .part file as if an earlier transfer dropped mid-way.
        var existingLen = 90 * 1024;
        var partPath = Path.Combine(receiverTemp, $"{sha256[..16]}_resume_sample.bin.part");
        await File.WriteAllBytesAsync(partPath, payload[..existingLen]);

        var settingsA = CreateSettings("Alex", "WORKGROUP", "", encrypt: true, compress: true);
        var settingsB = CreateSettings("Jordan", "WORKGROUP", "", encrypt: true, compress: true);

        await using var sender = new ChatNetworkService(settingsA, Path.Combine(_tempDir, "sendResumeTemp"));
        await using var receiver = new ChatNetworkService(settingsB, receiverTemp);
        receiver.ConfirmIncomingFileAsync = _ => Task.FromResult(true);

        var completedTcs = new TaskCompletionSource<ReceivedFileItem>(TaskCreationOptions.RunContinuationsAsynchronously);
        receiver.IncomingFileCompleted += item => completedTcs.TrySetResult(item);

        var firstProgressReported = -1L;
        var progress = new Progress<FileSendProgress>(p =>
        {
            if (firstProgressReported < 0)
            {
                firstProgressReported = p.BytesSent;
            }
        });

        sender.StartListening(0, allowEphemeralFallback: false);
        receiver.StartListening(0, allowEphemeralFallback: false);

        var target = new PeerInfo { IpAddress = "127.0.0.1", Port = receiver.BoundPort, DisplayName = "Jordan" };
        var result = await sender.SendFileAsync(sourcePath, target, progress);

        Assert.True(result.Succeeded, result.Message);
        Assert.True(firstProgressReported >= existingLen, $"Expected resume from >= {existingLen}, got {firstProgressReported}");

        var item = await completedTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(item.IntegrityVerified);

        var savedPath = Path.Combine(_tempDir, "resumed_final.bin");
        item.SaveToDisk(savedPath);
        Assert.Equal(payload, await File.ReadAllBytesAsync(savedPath));
        item.Dispose();
    }

    [Fact]
    public async Task MessageRelay_ForwardsFromAToCThroughBWithoutDuplicates()
    {
        var settingsA = CreateSettings("Alex", "WORKGROUP", "", encrypt: true, compress: true);
        var settingsB = CreateSettings("RelayHub", "WORKGROUP", "", encrypt: true, compress: true);
        var settingsC = CreateSettings("Sam", "WORKGROUP", "", encrypt: true, compress: true);

        await using var peerA = new ChatNetworkService(settingsA, Path.Combine(_tempDir, "rA"));
        await using var peerB = new ChatNetworkService(settingsB, Path.Combine(_tempDir, "rB"));
        await using var peerC = new ChatNetworkService(settingsC, Path.Combine(_tempDir, "rC"));

        var receivedByC = new List<ChatMessage>();
        var cGotMessage = new TaskCompletionSource<ChatMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        peerC.ChatMessageReceived += msg =>
        {
            receivedByC.Add(msg);
            cGotMessage.TrySetResult(msg);
        };

        peerA.StartListening(0, allowEphemeralFallback: false);
        peerB.StartListening(0, allowEphemeralFallback: false);
        peerC.StartListening(0, allowEphemeralFallback: false);

        // B connects to C; A sends to B; B relays to C.
        await peerB.ConnectToPeerAsync("127.0.0.1", peerC.BoundPort);
        await Task.Delay(150);

        var targetB = new PeerInfo { IpAddress = "127.0.0.1", Port = peerB.BoundPort, DisplayName = "RelayHub" };
        await peerA.SendChatMessageAsync("Relayed hello!", targetB);

        var msgAtC = await cGotMessage.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(150);

        Assert.Equal("Alex", msgAtC.SenderName);
        Assert.Equal("Relayed hello!", msgAtC.Text);
        Assert.Equal(1, msgAtC.RelayCount);
        Assert.Single(receivedByC);
    }

    [Fact]
    public void LanDiscovery_FiltersByWorkgroupAndIgnoresSelf()
    {
        var selfId = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        using var discovery = new LanDiscoveryService(selfId);
        discovery.UpdateLocalIdentity("Alex", "TEAM_ALPHA", 10000);

        PeerInfo? discovered = null;
        discovery.PeerDiscoveredOrUpdated += p => discovered = p;

        // Self beacon should be ignored.
        var selfBeacon = JsonSerializer.SerializeToUtf8Bytes(new DiscoveryBeacon("EasyChat", 1, selfId, "Alex", "PC1", 10000, "TEAM_ALPHA"));
        discovery.HandleBeacon(selfBeacon, IPAddress.Parse("192.168.1.10"));
        Assert.Null(discovered);

        // Wrong workgroup should be ignored.
        var otherGroupBeacon = JsonSerializer.SerializeToUtf8Bytes(new DiscoveryBeacon("EasyChat", 1, otherId, "Jordan", "PC2", 10000, "OTHER"));
        discovery.HandleBeacon(otherGroupBeacon, IPAddress.Parse("192.168.1.20"));
        Assert.Null(discovered);

        // Matching workgroup should be added.
        var matchBeacon = JsonSerializer.SerializeToUtf8Bytes(new DiscoveryBeacon("EasyChat", 1, otherId, "Jordan", "PC2", 10005, "team_alpha"));
        discovery.HandleBeacon(matchBeacon, IPAddress.Parse("192.168.1.20"));
        Assert.NotNull(discovered);
        Assert.Equal("Jordan", discovered!.DisplayName);
        Assert.Equal("192.168.1.20", discovered.IpAddress);
        Assert.Equal(10005, discovered.Port);
    }

    private AppSettings CreateSettings(string name, string workgroup, string _, bool encrypt, bool compress)
        => new()
        {
            DisplayName = name,
            Workgroup = workgroup,
            UseEncryption = encrypt,
            UseCompression = compress,
            EnableMessageRelay = true,
            DownloadFolder = Path.Combine(_tempDir, $"dl_{name}")
        };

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
