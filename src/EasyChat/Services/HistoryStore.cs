using System.IO;
using System.Text;
using System.Text.Json;
using EasyChat.Models;

namespace EasyChat.Services;

/// <summary>
/// Persists, searches, exports, and clears EasyChat message history.
/// </summary>
public sealed class HistoryStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _historyPath;
    private readonly object _sync = new();
    private readonly int _maxEntries;
    private List<HistoryEntry> _entries = [];

    public HistoryStore(string? baseDirectory = null, int maxEntries = 2000)
    {
        var dir = string.IsNullOrWhiteSpace(baseDirectory)
            ? SettingsStore.GetDefaultDataDirectory()
            : baseDirectory;

        _historyPath = Path.Combine(dir, "history.json");
        _maxEntries = Math.Max(50, maxEntries);
    }

    public IReadOnlyList<HistoryEntry> Load()
    {
        lock (_sync)
        {
            try
            {
                if (File.Exists(_historyPath))
                {
                    var json = File.ReadAllText(_historyPath);
                    _entries = JsonSerializer.Deserialize<List<HistoryEntry>>(json, JsonOptions) ?? [];
                }
                else
                {
                    _entries = [];
                }
            }
            catch
            {
                _entries = [];
            }

            return _entries.ToList();
        }
    }

    public void Add(HistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        lock (_sync)
        {
            _entries.Insert(0, entry);
            if (_entries.Count > _maxEntries)
            {
                _entries.RemoveRange(_maxEntries, _entries.Count - _maxEntries);
            }

            PersistUnsafe();
        }
    }

    public IReadOnlyList<HistoryEntry> Search(string? query)
    {
        lock (_sync)
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                return _entries.ToList();
            }

            var term = query.Trim();
            return _entries
                .Where(e =>
                    e.SenderName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    e.PeerName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    e.MessageText.Contains(term, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
    }

    public void Remove(Guid entryId)
    {
        lock (_sync)
        {
            var removed = _entries.RemoveAll(e => e.Id == entryId);
            if (removed > 0)
            {
                PersistUnsafe();
            }
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            _entries.Clear();
            PersistUnsafe();
        }
    }

    public void ExportToTextFile(string destinationPath)
    {
        List<HistoryEntry> snapshot;
        lock (_sync)
        {
            snapshot = _entries.OrderBy(e => e.TimestampUtc).ToList();
        }

        var sb = new StringBuilder();
        sb.AppendLine("EasyChat Message History Export");
        sb.AppendLine($"Exported: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine(new string('-', 60));

        foreach (var entry in snapshot)
        {
            sb.AppendLine($"[{entry.LocalTimestampDisplay}] ({entry.Direction}) {entry.SenderName}: {entry.MessageText}");
        }

        var dir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        File.WriteAllText(destinationPath, sb.ToString(), Encoding.UTF8);
    }

    private void PersistUnsafe()
    {
        var dir = Path.GetDirectoryName(_historyPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var json = JsonSerializer.Serialize(_entries, JsonOptions);
        File.WriteAllText(_historyPath, json);
    }
}
