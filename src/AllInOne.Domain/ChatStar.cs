namespace AllInOne.Domain;

public class ChatStar
{
    public Guid Id { get; set; }
    public string UserId { get; set; } = string.Empty;
    public string ConversationKey { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
}
