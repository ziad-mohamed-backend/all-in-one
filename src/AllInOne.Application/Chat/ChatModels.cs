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
    bool IsPinned = false,
    Guid? ParentMessageId = null,
    int ReplyCount = 0,
    DateTime? LastReplyAt = null,
    IReadOnlyList<ChatReplyAuthorDto>? ReplyAuthors = null)
{
    public bool IsReply => ParentMessageId is not null;

    public IReadOnlyList<ChatReplyAuthorDto> Authors => ReplyAuthors ?? [];
}

public sealed record ChatReplyAuthorDto(
    string Id,
    string Name);

/// <summary>A thread the user takes part in, for the Threads view.</summary>
public sealed record ChatThreadDto(
    ChatMessageDto Parent,
    IReadOnlyList<ChatMessageDto> LatestReplies);

public static class ChatKeys
{
    public const string General = "channel:general";
    public const string Prs = "channel:prs";
    public const string ProjectPrefix = "channel:p:";

    public static string Project(Guid projectId) => $"{ProjectPrefix}{projectId:N}";

    public static bool IsChannel(string key) => key.StartsWith("channel:", StringComparison.Ordinal);

    public static Guid? ProjectId(string key) =>
        key.StartsWith(ProjectPrefix, StringComparison.Ordinal) && Guid.TryParse(key[ProjectPrefix.Length..], out var id) ? id : null;

    public static bool Involves(string key, string userId) =>
        IsChannel(key) || (key.StartsWith("dm:", StringComparison.Ordinal) && key.Split(':').Skip(1).Contains(userId));

    public static string Direct(string userA, string userB)
    {
        var first = string.CompareOrdinal(userA, userB) <= 0 ? userA : userB;
        var second = first == userA ? userB : userA;
        return $"dm:{first}:{second}";
    }
}
