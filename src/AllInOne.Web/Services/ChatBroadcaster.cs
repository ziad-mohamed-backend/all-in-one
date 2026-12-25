using AllInOne.Application.Chat;

namespace AllInOne.Web.Services;

public sealed class ChatBroadcaster
{
    public event Action<ChatMessageDto>? MessagePosted;
    public event Action<ChatMessageDto>? MessageUpdated;
    public event Action? StarsChanged;
    public event Action<Guid, string>? MessageDeleted;

    public void PublishDelete(Guid messageId, string conversationKey) => MessageDeleted?.Invoke(messageId, conversationKey);

    public void Publish(ChatMessageDto message) => MessagePosted?.Invoke(message);

    public void PublishUpdate(ChatMessageDto message) => MessageUpdated?.Invoke(message);

    public void PublishStars() => StarsChanged?.Invoke();
}
