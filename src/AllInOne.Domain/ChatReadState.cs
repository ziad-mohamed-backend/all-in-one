namespace AllInOne.Domain;

/// <summary>Last time a user read a conversation. Drives persistent unread badges.</summary>
public class ChatReadState
{
    public Guid Id { get; set; }
    public string UserId { get; set; } = string.Empty;
    public string ConversationKey { get; set; } = string.Empty;
    public DateTime LastReadAt { get; set; }
}
