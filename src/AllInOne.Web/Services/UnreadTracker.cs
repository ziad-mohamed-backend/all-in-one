using System.Collections.Concurrent;
using AllInOne.Application.Chat;
using AllInOne.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace AllInOne.Web.Services;

/// <summary>
/// Slack-style unread and mention tracking. Hydrates from SQL Server on startup (messages plus each user's
/// <c>ChatReadState</c>), stays live from <see cref="ChatBroadcaster"/>, and persists every "mark read" so
/// unread badges survive server restarts.
/// </summary>
public sealed class UnreadTracker
{
    private const int MaxPerConversation = 500;
    private readonly ConcurrentDictionary<string, List<Entry>> _messages = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTime> _lastRead = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _names = new(StringComparer.Ordinal);
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<UnreadTracker> _logger;
    private readonly SemaphoreSlim _persistLock = new(1, 1);

    public UnreadTracker(ChatBroadcaster broadcaster, IServiceScopeFactory scopeFactory, ILogger<UnreadTracker> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        broadcaster.MessagePosted += OnPosted;
        broadcaster.MessageDeleted += OnDeleted;
    }

    public event Action? Changed;

    /// <summary>Loads recent top-level messages and every saved read position from the database.</summary>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var rows = await db.ChatMessages.AsNoTracking()
            .Where(m => m.ParentMessageId == null)
            .OrderBy(m => m.CreatedAt)
            .Select(m => new { m.Id, m.ConversationKey, m.SenderId, m.Body, m.CreatedAt })
            .ToListAsync(cancellationToken);
        foreach (var group in rows.GroupBy(r => r.ConversationKey))
        {
            var list = group.TakeLast(MaxPerConversation)
                .Select(r => new Entry(r.Id, r.SenderId, r.Body ?? "", r.CreatedAt))
                .ToList();
            _messages[group.Key] = list;
        }

        var reads = await db.ChatReadStates.AsNoTracking().ToListAsync(cancellationToken);
        foreach (var read in reads)
        {
            _lastRead.AddOrUpdate(Key(read.UserId, read.ConversationKey), read.LastReadAt,
                (_, existing) => existing > read.LastReadAt ? existing : read.LastReadAt);
        }

        _logger.LogInformation("Unread tracker loaded {Messages} messages and {Reads} read states.", rows.Count, reads.Count);
        Changed?.Invoke();
    }

    public void RegisterName(string userId, string displayName)
    {
        if (!string.IsNullOrWhiteSpace(userId) && !string.IsNullOrWhiteSpace(displayName))
        {
            _names[userId] = displayName;
        }
    }

    public void MarkRead(string userId, string conversationKey)
    {
        if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(conversationKey))
        {
            return;
        }

        var now = DateTime.UtcNow;
        var hadUnread = Unread(userId, conversationKey) > 0;
        _lastRead[Key(userId, conversationKey)] = now;
        _ = PersistAsync(userId, conversationKey, now);
        if (hadUnread)
        {
            Changed?.Invoke();
        }
    }

    public int Unread(string userId, string conversationKey) => Entries(userId, conversationKey).Count;

    public int Mentions(string userId, string conversationKey)
    {
        if (!_names.TryGetValue(userId, out var name))
        {
            return 0;
        }

        var token = "@" + name;
        return Entries(userId, conversationKey).Count(e =>
            e.Body.Contains(token, StringComparison.OrdinalIgnoreCase) ||
            e.Body.Contains("@here", StringComparison.OrdinalIgnoreCase) ||
            e.Body.Contains("@channel", StringComparison.OrdinalIgnoreCase));
    }

    public int TotalDirectUnread(string userId) =>
        _messages.Keys.Where(k => k.StartsWith("dm:", StringComparison.Ordinal) && ChatKeys.Involves(k, userId))
            .Sum(k => Unread(userId, k));

    public int TotalMentions(string userId) => _messages.Keys.Sum(k => Mentions(userId, k));

    private List<Entry> Entries(string userId, string conversationKey)
    {
        if (string.IsNullOrWhiteSpace(userId) || !ChatKeys.Involves(conversationKey, userId) ||
            !_messages.TryGetValue(conversationKey, out var list))
        {
            return [];
        }

        lock (list)
        {
            // Without a saved read position, the user's own latest message is the baseline:
            // anything they posted after has clearly been seen.
            var since = _lastRead.TryGetValue(Key(userId, conversationKey), out var read)
                ? read
                : list.Where(e => e.SenderId == userId).Select(e => e.CreatedAt).DefaultIfEmpty(DateTime.MinValue).Max();
            return list.Where(e => e.SenderId != userId && e.CreatedAt > since).ToList();
        }
    }

    private void OnPosted(ChatMessageDto message)
    {
        if (message.ParentMessageId is not null)
        {
            return;
        }

        var list = _messages.GetOrAdd(message.ConversationKey, _ => []);
        lock (list)
        {
            list.Add(new Entry(message.Id, message.SenderId, message.Body ?? "", message.CreatedAt));
            if (list.Count > MaxPerConversation)
            {
                list.RemoveRange(0, list.Count - MaxPerConversation);
            }
        }

        var readAt = message.CreatedAt > DateTime.UtcNow ? message.CreatedAt : DateTime.UtcNow;
        _lastRead[Key(message.SenderId, message.ConversationKey)] = readAt;
        _ = PersistAsync(message.SenderId, message.ConversationKey, readAt);
        Changed?.Invoke();
    }

    private void OnDeleted(Guid messageId, string conversationKey)
    {
        if (_messages.TryGetValue(conversationKey, out var list))
        {
            int removed;
            lock (list)
            {
                removed = list.RemoveAll(e => e.Id == messageId);
            }

            if (removed > 0)
            {
                Changed?.Invoke();
            }
        }
    }

    private async Task PersistAsync(string userId, string conversationKey, DateTime readAt)
    {
        await _persistLock.WaitAsync();
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var chat = scope.ServiceProvider.GetRequiredService<IChatService>();
            await chat.MarkConversationReadAsync(userId, conversationKey, readAt);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not save the read position for {ConversationKey}.", conversationKey);
        }
        finally
        {
            _persistLock.Release();
        }
    }

    private static string Key(string userId, string conversationKey) => $"{userId}|{conversationKey}";

    private sealed record Entry(Guid Id, string SenderId, string Body, DateTime CreatedAt);
}
