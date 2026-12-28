namespace EasyChat.Models;

public enum LogLevel
{
    Info,
    Warning,
    Error
}

/// <summary>
/// Represents an entry in the client Logs tab.
/// </summary>
public sealed class LogEntry
{
    public DateTime Timestamp { get; init; } = DateTime.Now;
    public LogLevel Level { get; init; } = LogLevel.Info;
    public string Message { get; init; } = string.Empty;

    public string FormattedLine =>
        $"{Timestamp:HH:mm:ss} [{Level.ToString().ToUpperInvariant()}] {Message}";
}
