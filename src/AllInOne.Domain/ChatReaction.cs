namespace AllInOne.Domain;

public class ChatReaction
{
    public Guid Id { get; set; }
    public Guid MessageId { get; set; }
    public string UserId { get; set; } = string.Empty;
    public string Emoji { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }

    public ChatMessage? Message { get; set; }
}
