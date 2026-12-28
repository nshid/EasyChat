namespace EasyChat.Models;

/// <summary>
/// A persistent chat history entry shown in the History tab.
/// </summary>
public sealed class HistoryEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public string SenderName { get; set; } = string.Empty;
    public string PeerName { get; set; } = string.Empty;
    public string Direction { get; set; } = "Received";
    public string MessageText { get; set; } = string.Empty;

    public string LocalTimestampDisplay => TimestampUtc.ToLocalTime().ToString("yyyy-MM-dd h:mm tt");
    public string DirectionBadge => Direction == "Sent" ? "Sent" : "Received";
}
