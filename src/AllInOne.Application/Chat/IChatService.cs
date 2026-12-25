namespace AllInOne.Application.Chat;

public interface IChatService
{
    Task<IReadOnlyList<ChatMessageDto>> GetMessagesAsync(string conversationKey, string? viewerId = null, CancellationToken cancellationToken = default);
    Task<ChatMessageDto> SendAsync(string conversationKey, string senderId, string body, Guid? linkedTaskId = null, CancellationToken cancellationToken = default);
    Task<ChatMessageDto> SendAsync(string conversationKey, string senderId, string body, Guid? linkedTaskId, IReadOnlyList<ChatMediaUpload>? media, CancellationToken cancellationToken = default);
    Task<ChatMessageDto> SendAsync(string conversationKey, string senderId, string body, Guid? linkedTaskId, IReadOnlyList<ChatMediaUpload>? media, Guid? parentMessageId, CancellationToken cancellationToken = default);
    Task<ChatMessageDto?> GetMessageAsync(Guid messageId, string? viewerId = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ChatMessageDto>> GetThreadRepliesAsync(Guid parentMessageId, string? viewerId = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ChatThreadDto>> GetThreadsAsync(string userId, CancellationToken cancellationToken = default);
    Task MarkConversationReadAsync(string userId, string conversationKey, DateTime? readAtUtc = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyDictionary<string, int>> GetUnreadCountsAsync(string userId, CancellationToken cancellationToken = default);
    Task<(ChatAttachmentDto Meta, string StoredPath)?> GetAttachmentAsync(Guid attachmentId, CancellationToken cancellationToken = default);
    Task<ChatMessageDto> ToggleReactionAsync(Guid messageId, string userId, string emoji, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ChatFileDto>> GetFilesAsync(string conversationKey, CancellationToken cancellationToken = default);
    Task<ChatMessageDto> TogglePinAsync(Guid messageId, string userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ChatMessageDto>> GetPinnedAsync(string conversationKey, string? viewerId = null, CancellationToken cancellationToken = default);
    Task<bool> ToggleStarAsync(string conversationKey, string userId, CancellationToken cancellationToken = default);
    Task<bool> IsStarredAsync(string conversationKey, string userId, CancellationToken cancellationToken = default);
    Task<ChatMessageDto> EditAsync(Guid messageId, string userId, string body, bool isAdmin, CancellationToken cancellationToken = default);
    Task DeleteAsync(Guid messageId, string userId, bool isAdmin, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<string>> GetStarredKeysAsync(string userId, CancellationToken cancellationToken = default);
}
