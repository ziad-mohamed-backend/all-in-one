using AllInOne.Application.Chat;
using AllInOne.Domain;
using AllInOne.Web.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace AllInOne.Web.Services;

public sealed class ChatService(
    ApplicationDbContext db,
    UserManager<ApplicationUser> userManager,
    ChatBroadcaster broadcaster,
    MediaCompressor compressor,
    IWebHostEnvironment environment) : IChatService
{
    public async Task<IReadOnlyList<ChatMessageDto>> GetMessagesAsync(string conversationKey, string? viewerId = null, CancellationToken cancellationToken = default)
    {
        var messages = await db.ChatMessages.AsNoTracking()
            .Where(m => m.ConversationKey == conversationKey && m.ParentMessageId == null)
            .OrderByDescending(m => m.CreatedAt)
            .Take(300)
            .ToListAsync(cancellationToken);
        messages.Reverse();

        return await MapAsync(messages, viewerId, cancellationToken);
    }

    public async Task<ChatMessageDto?> GetMessageAsync(Guid messageId, string? viewerId = null, CancellationToken cancellationToken = default)
    {
        var message = await db.ChatMessages.AsNoTracking().FirstOrDefaultAsync(m => m.Id == messageId, cancellationToken);
        return message is null ? null : (await MapAsync([message], viewerId, cancellationToken))[0];
    }

    public async Task<IReadOnlyList<ChatMessageDto>> GetThreadRepliesAsync(Guid parentMessageId, string? viewerId = null, CancellationToken cancellationToken = default)
    {
        var replies = await db.ChatMessages.AsNoTracking()
            .Where(m => m.ParentMessageId == parentMessageId)
            .OrderBy(m => m.CreatedAt)
            .Take(1000)
            .ToListAsync(cancellationToken);

        return await MapAsync(replies, viewerId, cancellationToken);
    }

    public async Task<IReadOnlyList<ChatThreadDto>> GetThreadsAsync(string userId, CancellationToken cancellationToken = default)
    {
        var replied = db.ChatMessages.Where(m => m.ParentMessageId != null && m.SenderId == userId).Select(m => m.ParentMessageId!.Value);
        var started = db.ChatMessages.Where(m => m.ParentMessageId == null && m.SenderId == userId &&
            db.ChatMessages.Any(r => r.ParentMessageId == m.Id)).Select(m => m.Id);
        var parentIds = await replied.Union(started).ToListAsync(cancellationToken);
        if (parentIds.Count == 0)
        {
            return [];
        }

        var parents = (await db.ChatMessages.AsNoTracking()
                .Where(m => parentIds.Contains(m.Id))
                .ToListAsync(cancellationToken))
            .Where(m => ChatKeys.Involves(m.ConversationKey, userId))
            .ToList();
        var mappedParents = await MapAsync(parents, userId, cancellationToken);
        var latest = mappedParents
            .OrderByDescending(p => p.LastReplyAt ?? p.CreatedAt)
            .Take(30)
            .ToList();
        var latestIds = latest.Select(p => p.Id).ToList();
        var replies = await db.ChatMessages.AsNoTracking()
            .Where(m => m.ParentMessageId != null && latestIds.Contains(m.ParentMessageId!.Value))
            .OrderByDescending(m => m.CreatedAt)
            .ToListAsync(cancellationToken);
        var recent = replies.GroupBy(r => r.ParentMessageId!.Value)
            .SelectMany(g => g.Take(2))
            .ToList();
        var mappedReplies = await MapAsync(recent, userId, cancellationToken);

        return latest.Select(parent => new ChatThreadDto(
            parent,
            mappedReplies.Where(r => r.ParentMessageId == parent.Id).OrderBy(r => r.CreatedAt).ToList())).ToList();
    }

    public async Task MarkConversationReadAsync(string userId, string conversationKey, DateTime? readAtUtc = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(conversationKey))
        {
            return;
        }

        var readAt = readAtUtc ?? DateTime.UtcNow;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var state = await db.ChatReadStates.FirstOrDefaultAsync(
                r => r.UserId == userId && r.ConversationKey == conversationKey,
                cancellationToken);
            if (state is null)
            {
                db.ChatReadStates.Add(new ChatReadState
                {
                    Id = Guid.NewGuid(),
                    UserId = userId,
                    ConversationKey = conversationKey,
                    LastReadAt = readAt
                });
            }
            else if (state.LastReadAt < readAt)
            {
                state.LastReadAt = readAt;
            }
            else
            {
                return;
            }

            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return;
            }
            catch (DbUpdateException) when (attempt == 0)
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    public async Task<IReadOnlyDictionary<string, int>> GetUnreadCountsAsync(string userId, CancellationToken cancellationToken = default)
    {
        var reads = await db.ChatReadStates.AsNoTracking()
            .Where(r => r.UserId == userId)
            .ToDictionaryAsync(r => r.ConversationKey, r => r.LastReadAt, StringComparer.Ordinal, cancellationToken);
        var rows = await db.ChatMessages.AsNoTracking()
            .Where(m => m.ParentMessageId == null)
            .Select(m => new { m.ConversationKey, m.SenderId, m.CreatedAt })
            .ToListAsync(cancellationToken);

        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var group in rows.Where(r => ChatKeys.Involves(r.ConversationKey, userId)).GroupBy(r => r.ConversationKey))
        {
            var since = reads.TryGetValue(group.Key, out var read)
                ? read
                : group.Where(r => r.SenderId == userId).Select(r => r.CreatedAt).DefaultIfEmpty(DateTime.MinValue).Max();
            var unread = group.Count(r => r.SenderId != userId && r.CreatedAt > since);
            if (unread > 0)
            {
                counts[group.Key] = unread;
            }
        }

        return counts;
    }

    public Task<ChatMessageDto> SendAsync(string conversationKey, string senderId, string body, Guid? linkedTaskId = null, CancellationToken cancellationToken = default) =>
        SendAsync(conversationKey, senderId, body, linkedTaskId, null, cancellationToken);

    public Task<ChatMessageDto> SendAsync(string conversationKey, string senderId, string body, Guid? linkedTaskId, IReadOnlyList<ChatMediaUpload>? media, CancellationToken cancellationToken = default) =>
        SendAsync(conversationKey, senderId, body, linkedTaskId, media, null, cancellationToken);

    public async Task<ChatMessageDto> SendAsync(string conversationKey, string senderId, string body, Guid? linkedTaskId, IReadOnlyList<ChatMediaUpload>? media, Guid? parentMessageId, CancellationToken cancellationToken = default)
    {
        body = body.Trim();
        var uploads = media ?? [];
        if (string.IsNullOrWhiteSpace(body) && linkedTaskId is null && uploads.Count == 0)
        {
            throw new InvalidOperationException("Message cannot be empty.");
        }

        if (string.IsNullOrWhiteSpace(body))
        {
            body = uploads.Count > 0 ? "Shared a file." : "Shared a task.";
        }

        if (linkedTaskId is Guid taskId && !await db.WorkTasks.AnyAsync(t => t.Id == taskId, cancellationToken))
        {
            throw new InvalidOperationException("Linked task was not found.");
        }

        Guid? threadParentId = null;
        if (parentMessageId is Guid requestedParent)
        {
            var parent = await db.ChatMessages.AsNoTracking()
                .Where(m => m.Id == requestedParent)
                .Select(m => new { m.Id, m.ConversationKey, m.ParentMessageId })
                .FirstOrDefaultAsync(cancellationToken)
                ?? throw new InvalidOperationException("The message you are replying to was deleted.");
            if (!string.Equals(parent.ConversationKey, conversationKey, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The thread belongs to another conversation.");
            }

            // Slack threads are one level deep: a reply to a reply joins the top-level thread.
            threadParentId = parent.ParentMessageId ?? parent.Id;
        }

        var message = new ChatMessage
        {
            Id = Guid.NewGuid(),
            ConversationKey = conversationKey,
            SenderId = senderId,
            Body = body,
            LinkedTaskId = linkedTaskId,
            ParentMessageId = threadParentId,
            CreatedAt = DateTime.UtcNow
        };
        db.ChatMessages.Add(message);

        Directory.CreateDirectory(AttachmentFolder());
        foreach (var upload in uploads)
        {
            var compressed = await compressor.CompressAsync(upload.TempPath, upload.FileName, upload.ContentType, cancellationToken);
            try
            {
                var storedName = $"{Guid.NewGuid():N}{Path.GetExtension(compressed.FileName)}";
                var storedPath = Path.Combine(AttachmentFolder(), storedName);
                File.Copy(compressed.Path, storedPath, overwrite: true);
                db.ChatAttachments.Add(new ChatAttachment
                {
                    Id = Guid.NewGuid(),
                    MessageId = message.Id,
                    FileName = compressed.FileName,
                    StoredName = storedName,
                    ContentType = compressed.ContentType,
                    Kind = compressed.Kind,
                    Size = compressed.Size,
                    CreatedAt = DateTime.UtcNow
                });
            }
            finally
            {
                if (compressed.OwnsFile && File.Exists(compressed.Path))
                {
                    File.Delete(compressed.Path);
                }
            }
        }

        await db.SaveChangesAsync(cancellationToken);

        var dto = (await MapAsync([message], senderId, cancellationToken))[0];
        broadcaster.Publish(dto);
        if (threadParentId is Guid parentId)
        {
            await PublishParentUpdateAsync(parentId, senderId, cancellationToken);
        }

        return dto;
    }

    private async Task PublishParentUpdateAsync(Guid parentId, string? viewerId, CancellationToken cancellationToken)
    {
        var parent = await db.ChatMessages.AsNoTracking().FirstOrDefaultAsync(m => m.Id == parentId, cancellationToken);
        if (parent is not null)
        {
            broadcaster.PublishUpdate((await MapAsync([parent], viewerId, cancellationToken))[0]);
        }
    }

    public async Task<ChatMessageDto> ToggleReactionAsync(Guid messageId, string userId, string emoji, CancellationToken cancellationToken = default)
    {
        emoji = emoji.Trim();
        if (string.IsNullOrWhiteSpace(emoji))
        {
            throw new InvalidOperationException("Reaction cannot be empty.");
        }

        var message = await db.ChatMessages.FirstOrDefaultAsync(m => m.Id == messageId, cancellationToken)
            ?? throw new InvalidOperationException("Message was not found.");

        var existing = await db.ChatReactions.FirstOrDefaultAsync(
            r => r.MessageId == messageId && r.UserId == userId && r.Emoji == emoji,
            cancellationToken);
        if (existing is null)
        {
            db.ChatReactions.Add(new ChatReaction
            {
                Id = Guid.NewGuid(),
                MessageId = messageId,
                UserId = userId,
                Emoji = emoji,
                CreatedAt = DateTime.UtcNow
            });
        }
        else
        {
            db.ChatReactions.Remove(existing);
        }

        await db.SaveChangesAsync(cancellationToken);
        var dto = (await MapAsync([message], userId, cancellationToken))[0];
        broadcaster.PublishUpdate(dto);
        return dto;
    }

    public async Task<IReadOnlyList<ChatFileDto>> GetFilesAsync(string conversationKey, CancellationToken cancellationToken = default)
    {
        var messages = await db.ChatMessages.AsNoTracking()
            .Where(m => m.ConversationKey == conversationKey)
            .ToListAsync(cancellationToken);
        var messageIds = messages.Select(m => m.Id).ToList();
        if (messageIds.Count == 0)
        {
            return [];
        }

        var users = await userManager.Users.AsNoTracking().ToListAsync(cancellationToken);
        var names = users.ToDictionary(
            u => u.Id,
            u => string.IsNullOrWhiteSpace(u.DisplayName) ? u.Email ?? "User" : u.DisplayName);
        var byId = messages.ToDictionary(m => m.Id);

        var files = await db.ChatAttachments.AsNoTracking()
            .Where(a => messageIds.Contains(a.MessageId))
            .OrderByDescending(a => a.CreatedAt)
            .ToListAsync(cancellationToken);

        return files.Select(a =>
        {
            var message = byId[a.MessageId];
            return new ChatFileDto(
                a.Id,
                a.MessageId,
                a.FileName,
                a.Kind,
                a.Size,
                names.GetValueOrDefault(message.SenderId, "User"),
                a.CreatedAt);
        }).ToList();
    }

    public async Task<(ChatAttachmentDto Meta, string StoredPath)?> GetAttachmentAsync(Guid attachmentId, CancellationToken cancellationToken = default)
    {
        var attachment = await db.ChatAttachments.AsNoTracking().FirstOrDefaultAsync(a => a.Id == attachmentId, cancellationToken);
        if (attachment is null)
        {
            return null;
        }

        var path = Path.Combine(AttachmentFolder(), attachment.StoredName);
        if (!File.Exists(path))
        {
            return null;
        }

        return (new ChatAttachmentDto(attachment.Id, attachment.FileName, attachment.ContentType, attachment.Kind, attachment.Size), path);
    }

    private async Task<IReadOnlyList<ChatMessageDto>> MapAsync(IReadOnlyList<ChatMessage> messages, string? viewerId, CancellationToken cancellationToken)
    {
        var users = await userManager.Users.AsNoTracking().ToListAsync(cancellationToken);
        var names = users.ToDictionary(
            u => u.Id,
            u => string.IsNullOrWhiteSpace(u.DisplayName) ? u.Email ?? "User" : u.DisplayName);

        var taskIds = messages.Where(m => m.LinkedTaskId is not null).Select(m => m.LinkedTaskId!.Value).Distinct().ToList();
        var titles = taskIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.WorkTasks.AsNoTracking()
                .Where(t => taskIds.Contains(t.Id))
                .ToDictionaryAsync(t => t.Id, t => t.Title, cancellationToken);

        var messageIds = messages.Select(m => m.Id).ToList();
        var attachments = messageIds.Count == 0
            ? []
            : await db.ChatAttachments.AsNoTracking()
                .Where(a => messageIds.Contains(a.MessageId))
                .OrderBy(a => a.CreatedAt)
                .ToListAsync(cancellationToken);
        var attachmentsByMessage = attachments
            .GroupBy(a => a.MessageId)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<ChatAttachmentDto>)g.Select(a => new ChatAttachmentDto(a.Id, a.FileName, a.ContentType, a.Kind, a.Size)).ToList());

        var reactions = messageIds.Count == 0
            ? []
            : await db.ChatReactions.AsNoTracking()
                .Where(r => messageIds.Contains(r.MessageId))
                .ToListAsync(cancellationToken);
        var reactionsByMessage = reactions
            .GroupBy(r => r.MessageId)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<ChatReactionDto>)g.GroupBy(r => r.Emoji)
                    .Select(emoji => new ChatReactionDto(
                        emoji.Key,
                        emoji.Count(),
                        viewerId is not null && emoji.Any(r => r.UserId == viewerId)))
                    .ToList());

        var pinnedIds = messageIds.Count == 0
            ? []
            : await db.ChatPins.AsNoTracking()
                .Where(p => messageIds.Contains(p.MessageId))
                .Select(p => p.MessageId)
                .ToListAsync(cancellationToken);
        var pinned = pinnedIds.ToHashSet();

        var topLevelIds = messages.Where(m => m.ParentMessageId is null).Select(m => m.Id).ToList();
        var replyRows = topLevelIds.Count == 0
            ? []
            : await db.ChatMessages.AsNoTracking()
                .Where(r => r.ParentMessageId != null && topLevelIds.Contains(r.ParentMessageId!.Value))
                .Select(r => new { ParentId = r.ParentMessageId!.Value, r.SenderId, r.CreatedAt })
                .ToListAsync(cancellationToken);
        var threads = replyRows
            .GroupBy(r => r.ParentId)
            .ToDictionary(
                g => g.Key,
                g => (
                    Count: g.Count(),
                    Last: g.Max(r => r.CreatedAt),
                    Authors: (IReadOnlyList<ChatReplyAuthorDto>)g.OrderByDescending(r => r.CreatedAt)
                        .Select(r => r.SenderId)
                        .Distinct()
                        .Take(3)
                        .Select(id => new ChatReplyAuthorDto(id, names.GetValueOrDefault(id, "User")))
                        .ToList()));

        return messages.Select(m => new ChatMessageDto(
            m.Id,
            m.ConversationKey,
            m.SenderId,
            names.GetValueOrDefault(m.SenderId, "User"),
            m.Body,
            m.LinkedTaskId,
            m.LinkedTaskId is Guid id ? titles.GetValueOrDefault(id) : null,
            m.CreatedAt,
            attachmentsByMessage.GetValueOrDefault(m.Id, []),
            reactionsByMessage.GetValueOrDefault(m.Id, []),
            pinned.Contains(m.Id),
            m.ParentMessageId,
            threads.TryGetValue(m.Id, out var thread) ? thread.Count : 0,
            threads.TryGetValue(m.Id, out var lastThread) ? lastThread.Last : null,
            threads.TryGetValue(m.Id, out var authorThread) ? authorThread.Authors : [])).ToList();
    }

    public async Task<ChatMessageDto> TogglePinAsync(Guid messageId, string userId, CancellationToken cancellationToken = default)
    {
        var message = await db.ChatMessages.FirstOrDefaultAsync(m => m.Id == messageId, cancellationToken)
            ?? throw new InvalidOperationException("Message was not found.");

        var existing = await db.ChatPins.FirstOrDefaultAsync(p => p.MessageId == messageId, cancellationToken);
        if (existing is null)
        {
            db.ChatPins.Add(new ChatPin
            {
                Id = Guid.NewGuid(),
                MessageId = messageId,
                ConversationKey = message.ConversationKey,
                PinnedById = userId,
                CreatedAt = DateTime.UtcNow
            });
        }
        else
        {
            db.ChatPins.Remove(existing);
        }

        await db.SaveChangesAsync(cancellationToken);
        var dto = (await MapAsync([message], userId, cancellationToken))[0];
        broadcaster.PublishUpdate(dto);
        return dto;
    }

    public async Task<IReadOnlyList<ChatMessageDto>> GetPinnedAsync(string conversationKey, string? viewerId = null, CancellationToken cancellationToken = default)
    {
        var pins = await db.ChatPins.AsNoTracking()
            .Where(p => p.ConversationKey == conversationKey)
            .OrderByDescending(p => p.CreatedAt)
            .ToListAsync(cancellationToken);
        if (pins.Count == 0)
        {
            return [];
        }

        var ids = pins.Select(p => p.MessageId).ToList();
        var messages = await db.ChatMessages.AsNoTracking()
            .Where(m => ids.Contains(m.Id))
            .ToListAsync(cancellationToken);
        var mapped = await MapAsync(messages, viewerId, cancellationToken);
        var byId = mapped.ToDictionary(m => m.Id);
        return pins.Where(p => byId.ContainsKey(p.MessageId)).Select(p => byId[p.MessageId]).ToList();
    }

    public async Task<bool> ToggleStarAsync(string conversationKey, string userId, CancellationToken cancellationToken = default)
    {
        var existing = await db.ChatStars.FirstOrDefaultAsync(
            s => s.UserId == userId && s.ConversationKey == conversationKey,
            cancellationToken);
        if (existing is null)
        {
            db.ChatStars.Add(new ChatStar
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                ConversationKey = conversationKey,
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync(cancellationToken);
            broadcaster.PublishStars();
            return true;
        }

        db.ChatStars.Remove(existing);
        await db.SaveChangesAsync(cancellationToken);
        broadcaster.PublishStars();
        return false;
    }

    public Task<bool> IsStarredAsync(string conversationKey, string userId, CancellationToken cancellationToken = default) =>
        db.ChatStars.AsNoTracking().AnyAsync(s => s.UserId == userId && s.ConversationKey == conversationKey, cancellationToken);

    public async Task<ChatMessageDto> EditAsync(Guid messageId, string userId, string body, bool isAdmin, CancellationToken cancellationToken = default)
    {
        body = body.Trim();
        if (string.IsNullOrWhiteSpace(body))
        {
            throw new InvalidOperationException("Message cannot be empty.");
        }

        var message = await db.ChatMessages.FirstOrDefaultAsync(m => m.Id == messageId, cancellationToken)
            ?? throw new InvalidOperationException("Message was not found.");
        if (message.SenderId != userId && !isAdmin)
        {
            throw new InvalidOperationException("You can only edit your own messages.");
        }

        message.Body = body.Length > 4000 ? body[..4000] : body;
        await db.SaveChangesAsync(cancellationToken);
        var dto = (await MapAsync([message], userId, cancellationToken))[0];
        broadcaster.PublishUpdate(dto);
        return dto;
    }

    public async Task DeleteAsync(Guid messageId, string userId, bool isAdmin, CancellationToken cancellationToken = default)
    {
        var message = await db.ChatMessages.FirstOrDefaultAsync(m => m.Id == messageId, cancellationToken)
            ?? throw new InvalidOperationException("Message was not found.");
        if (message.SenderId != userId && !isAdmin)
        {
            throw new InvalidOperationException("You can only delete your own messages.");
        }

        var replies = message.ParentMessageId is null
            ? await db.ChatMessages.Where(m => m.ParentMessageId == messageId).ToListAsync(cancellationToken)
            : [];
        var affectedIds = replies.Select(r => r.Id).Append(messageId).ToList();
        var stored = await db.ChatAttachments.AsNoTracking()
            .Where(a => affectedIds.Contains(a.MessageId))
            .Select(a => a.StoredName)
            .ToListAsync(cancellationToken);

        // The thread FK is NoAction on SQL Server, so replies are removed before their parent.
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            if (replies.Count > 0)
            {
                db.ChatMessages.RemoveRange(replies);
                await db.SaveChangesAsync(cancellationToken);
            }

            db.ChatMessages.Remove(message);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        foreach (var name in stored)
        {
            var path = Path.Combine(AttachmentFolder(), name);
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (IOException)
            {
            }
        }

        foreach (var reply in replies)
        {
            broadcaster.PublishDelete(reply.Id, reply.ConversationKey);
        }

        broadcaster.PublishDelete(messageId, message.ConversationKey);
        if (message.ParentMessageId is Guid parentId)
        {
            await PublishParentUpdateAsync(parentId, userId, cancellationToken);
        }
    }

    public async Task<IReadOnlyList<string>> GetStarredKeysAsync(string userId, CancellationToken cancellationToken = default) =>
        await db.ChatStars.AsNoTracking()
            .Where(s => s.UserId == userId)
            .OrderBy(s => s.CreatedAt)
            .Select(s => s.ConversationKey)
            .ToListAsync(cancellationToken);

    private string AttachmentFolder() => Path.Combine(environment.ContentRootPath, "App_Data", "chat");
}
