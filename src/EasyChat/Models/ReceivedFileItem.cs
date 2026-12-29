using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;

namespace EasyChat.Models;

public enum FileTransferStatus
{
    PendingApproval,
    Receiving,
    Completed,
    Saved,
    Canceled,
    Failed
}

/// <summary>
/// Tracks an incoming or received file transfer and exposes observable progress for WPF bindings.
/// </summary>
public sealed class ReceivedFileItem : INotifyPropertyChanged, IDisposable
{
    private readonly object _syncRoot = new();
    private FileStream? _tempStream;
    private long _receivedBytes;
    private FileTransferStatus _status = FileTransferStatus.Receiving;
    private string? _savedFilePath;
    private bool _integrityVerified;
    private string _statusDetail = string.Empty;
    private bool _disposed;

    public Guid TransferId { get; }
    public string FileName { get; }
    public string SenderName { get; }
    public string SourceEndpoint { get; }
    public long TotalBytes { get; }
    public string ExpectedSha256 { get; }
    public string TempFilePath { get; }
    public DateTime StartedUtc { get; } = DateTime.UtcNow;

    public long ReceivedBytes
    {
        get => _receivedBytes;
        private set
        {
            if (_receivedBytes != value)
            {
                _receivedBytes = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CompletedPercent));
                OnPropertyChanged(nameof(PercentText));
                OnPropertyChanged(nameof(ProgressSummary));
            }
        }
    }

    public double CompletedPercent
    {
        get
        {
            if (TotalBytes <= 0)
            {
                return Status is FileTransferStatus.Completed or FileTransferStatus.Saved ? 1.0 : 0.0;
            }

            return Math.Clamp((double)ReceivedBytes / TotalBytes, 0.0, 1.0);
        }
    }

    public string PercentText => $"{(int)Math.Round(CompletedPercent * 100)}%";

    public string FormattedSize => FormatBytes(TotalBytes);

    public string ProgressSummary => Status switch
    {
        FileTransferStatus.PendingApproval => $"Waiting approval ({FormattedSize})",
        FileTransferStatus.Receiving => $"{FormatBytes(ReceivedBytes)} / {FormattedSize} ({PercentText})",
        FileTransferStatus.Completed => IntegrityVerified ? $"{FormattedSize} · Verified" : FormattedSize,
        FileTransferStatus.Saved => IntegrityVerified ? $"Saved · {FormattedSize} · Verified" : $"Saved · {FormattedSize}",
        FileTransferStatus.Canceled => string.IsNullOrWhiteSpace(StatusDetail) ? "Canceled" : $"Canceled ({StatusDetail})",
        FileTransferStatus.Failed => string.IsNullOrWhiteSpace(StatusDetail) ? "Failed" : $"Failed: {StatusDetail}",
        _ => FormattedSize
    };

    public string SourceInfoDisplay => string.IsNullOrWhiteSpace(SenderName)
        ? $"[{SourceEndpoint}]"
        : $"{SenderName} [{SourceEndpoint}]";

    public FileTransferStatus Status
    {
        get => _status;
        private set
        {
            if (_status != value)
            {
                _status = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsCompleted));
                OnPropertyChanged(nameof(CanSave));
                OnPropertyChanged(nameof(CanCancel));
                OnPropertyChanged(nameof(CanOpenSaved));
                OnPropertyChanged(nameof(CompletedPercent));
                OnPropertyChanged(nameof(PercentText));
                OnPropertyChanged(nameof(ProgressSummary));
            }
        }
    }

    public bool IntegrityVerified
    {
        get => _integrityVerified;
        private set
        {
            if (_integrityVerified != value)
            {
                _integrityVerified = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ProgressSummary));
            }
        }
    }

    public string? SavedFilePath
    {
        get => _savedFilePath;
        private set
        {
            if (_savedFilePath != value)
            {
                _savedFilePath = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CanOpenSaved));
            }
        }
    }

    public string StatusDetail
    {
        get => _statusDetail;
        private set
        {
            if (_statusDetail != value)
            {
                _statusDetail = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ProgressSummary));
            }
        }
    }

    public bool IsCompleted => Status is FileTransferStatus.Completed or FileTransferStatus.Saved;
    public bool CanSave => Status is FileTransferStatus.Completed or FileTransferStatus.Saved && File.Exists(TempFilePath);
    public bool CanCancel => Status is FileTransferStatus.Receiving or FileTransferStatus.PendingApproval;
    public bool CanOpenSaved => !string.IsNullOrWhiteSpace(SavedFilePath) && File.Exists(SavedFilePath);

    public event PropertyChangedEventHandler? PropertyChanged;

    public ReceivedFileItem(
        Guid transferId,
        string fileName,
        string senderName,
        string sourceEndpoint,
        long totalBytes,
        string expectedSha256,
        string tempDirectory)
    {
        TransferId = transferId;
        FileName = SanitizeFileName(fileName);
        SenderName = senderName;
        SourceEndpoint = sourceEndpoint;
        TotalBytes = Math.Max(0, totalBytes);
        ExpectedSha256 = expectedSha256 ?? string.Empty;

        Directory.CreateDirectory(tempDirectory);
        var hashPrefix = string.IsNullOrWhiteSpace(ExpectedSha256)
            ? transferId.ToString("N")
            : ExpectedSha256[..Math.Min(16, ExpectedSha256.Length)].ToLowerInvariant();
        TempFilePath = Path.Combine(tempDirectory, $"{hashPrefix}_{FileName}.part");

        long existingBytes = 0;
        if (File.Exists(TempFilePath))
        {
            var info = new FileInfo(TempFilePath);
            if (info.Length > 0 && info.Length < TotalBytes)
            {
                existingBytes = info.Length;
            }
        }

        _receivedBytes = existingBytes;
        _tempStream = new FileStream(TempFilePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read, 64 * 1024);
        if (existingBytes == 0)
        {
            _tempStream.SetLength(0);
        }
    }

    public void WriteChunk(long offset, byte[] buffer, int count)
    {
        lock (_syncRoot)
        {
            if (_disposed || _tempStream is null)
            {
                throw new ObjectDisposedException(nameof(ReceivedFileItem));
            }

            if (offset < 0 || offset + count > TotalBytes)
            {
                throw new InvalidDataException($"Chunk range [{offset}, {offset + count}) exceeds declared total size {TotalBytes}.");
            }

            _tempStream.Seek(offset, SeekOrigin.Begin);
            _tempStream.Write(buffer, 0, count);
            _receivedBytes = Math.Min(TotalBytes, _receivedBytes + count);
        }

        OnPropertyChanged(nameof(ReceivedBytes));
        OnPropertyChanged(nameof(CompletedPercent));
        OnPropertyChanged(nameof(PercentText));
        OnPropertyChanged(nameof(ProgressSummary));
    }

    public void MarkCompleted(bool integrityVerified)
    {
        lock (_syncRoot)
        {
            _tempStream?.Flush();
            _tempStream?.Dispose();
            _tempStream = null;
        }

        ReceivedBytes = TotalBytes;
        IntegrityVerified = integrityVerified;
        Status = FileTransferStatus.Completed;
    }

    public void MarkCanceled(string reason = "")
    {
        CloseStream();
        StatusDetail = reason;
        Status = FileTransferStatus.Canceled;
        TryDeleteTempFile();
    }

    public void MarkFailed(string reason, bool preservePartialForResume = false)
    {
        CloseStream();
        StatusDetail = reason;
        Status = FileTransferStatus.Failed;
        if (!preservePartialForResume)
        {
            TryDeleteTempFile();
        }
    }

    public void SaveToDisk(string destinationPath)
    {
        if (!IsCompleted)
        {
            throw new InvalidOperationException("Cannot save a file before transfer has completed.");
        }

        if (!File.Exists(TempFilePath))
        {
            throw new FileNotFoundException("Temporary transfer file is no longer available.", TempFilePath);
        }

        var dir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        File.Copy(TempFilePath, destinationPath, overwrite: true);
        SavedFilePath = destinationPath;
        Status = FileTransferStatus.Saved;
    }

    public static string SanitizeFileName(string rawName)
    {
        var nameOnly = Path.GetFileName(rawName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(nameOnly))
        {
            return "received_file";
        }

        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(nameOnly.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "received_file" : cleaned;
    }

    public static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double size = Math.Max(0, bytes);
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        return unit == 0 ? $"{(long)size} {units[unit]}" : $"{size:0.##} {units[unit]}";
    }

    private void CloseStream()
    {
        lock (_syncRoot)
        {
            _tempStream?.Dispose();
            _tempStream = null;
        }
    }

    private void TryDeleteTempFile()
    {
        try
        {
            if (File.Exists(TempFilePath))
            {
                File.Delete(TempFilePath);
            }
        }
        catch
        {
            // Ignore best-effort temp cleanup failure.
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CloseStream();
        TryDeleteTempFile();
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
