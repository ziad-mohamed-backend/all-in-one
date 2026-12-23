namespace AllInOne.Domain;

public class ChatMessage
{
    public Guid Id { get; set; }
    public string ConversationKey { get; set; } = string.Empty;
    public string SenderId { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public Guid? LinkedTaskId { get; set; }
    public DateTime CreatedAt { get; set; }
}
