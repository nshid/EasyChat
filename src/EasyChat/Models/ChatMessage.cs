namespace EasyChat.Models;

/// <summary>
/// Represents a chat message sent or received over the LAN.
/// </summary>
public sealed class ChatMessage
{
    public Guid MessageId { get; set; } = Guid.NewGuid();
    public Guid SenderId { get; set; }
    public string SenderName { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public long MessageIndex { get; set; }
    public int RelayCount { get; set; }
    public bool IsLocal { get; set; }
    public bool IsSystem { get; set; }
    public string PeerContext { get; set; } = string.Empty;

    public string LocalTimeDisplay => TimestampUtc.ToLocalTime().ToString("h:mm tt");

    public ChatMessage WithIncrementedRelay() => new()
    {
        MessageId = MessageId,
        SenderId = SenderId,
        SenderName = SenderName,
        Text = Text,
        TimestampUtc = TimestampUtc,
        MessageIndex = MessageIndex,
        RelayCount = RelayCount + 1,
        IsLocal = false,
        IsSystem = IsSystem,
        PeerContext = PeerContext
    };
}
