namespace AllInOne.Application.Chat;

public sealed record ChatAttachmentDto(
    Guid Id,
    string FileName,
    string ContentType,
    string Kind,
    long Size);

public sealed record ChatMediaUpload(
    string FileName,
    string ContentType,
    string TempPath);

public sealed record ChatReactionDto(
    string Emoji,
    int Count,
    bool Mine);

public sealed record ChatFileDto(
    Guid Id,
    Guid MessageId,
    string FileName,
    string Kind,
    long Size,
    string SenderName,
    DateTime CreatedAt);

public sealed record ChatMessageDto(
    Guid Id,
    string ConversationKey,
    string SenderId,
    string SenderName,
    string Body,
    Guid? LinkedTaskId,
    string? LinkedTaskTitle,
    DateTime CreatedAt,
    IReadOnlyList<ChatAttachmentDto> Attachments,
    IReadOnlyList<ChatReactionDto> Reactions,
    bool IsPinned = false);

public static class ChatKeys
{
    public const string General = "channel:general";

    public static string Direct(string userA, string userB)
    {
        var first = string.CompareOrdinal(userA, userB) <= 0 ? userA : userB;
        var second = first == userA ? userB : userA;
        return $"dm:{first}:{second}";
    }
}
