namespace AllInOne.Domain;

public class ChatPin
{
    public Guid Id { get; set; }
    public Guid MessageId { get; set; }
    public string ConversationKey { get; set; } = string.Empty;
    public string PinnedById { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }

    public ChatMessage? Message { get; set; }
}
