using AllInOne.Application.Chat;

namespace AllInOne.Web.Services;

public sealed class ChatBroadcaster
{
    public event Action<ChatMessageDto>? MessagePosted;
    public event Action<ChatMessageDto>? MessageUpdated;
    public event Action? StarsChanged;

    public void Publish(ChatMessageDto message) => MessagePosted?.Invoke(message);

    public void PublishUpdate(ChatMessageDto message) => MessageUpdated?.Invoke(message);

    public void PublishStars() => StarsChanged?.Invoke();
}
