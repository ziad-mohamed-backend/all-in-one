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
            .Where(m => m.ConversationKey == conversationKey)
            .OrderBy(m => m.CreatedAt)
            .Take(300)
            .ToListAsync(cancellationToken);

        return await MapAsync(messages, viewerId, cancellationToken);
    }

    public Task<ChatMessageDto> SendAsync(string conversationKey, string senderId, string body, Guid? linkedTaskId = null, CancellationToken cancellationToken = default) =>
        SendAsync(conversationKey, senderId, body, linkedTaskId, null, cancellationToken);

    public async Task<ChatMessageDto> SendAsync(string conversationKey, string senderId, string body, Guid? linkedTaskId, IReadOnlyList<ChatMediaUpload>? media, CancellationToken cancellationToken = default)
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

        var message = new ChatMessage
        {
            Id = Guid.NewGuid(),
            ConversationKey = conversationKey,
            SenderId = senderId,
            Body = body,
            LinkedTaskId = linkedTaskId,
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
        return dto;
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
            pinned.Contains(m.Id))).ToList();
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

    public async Task<IReadOnlyList<string>> GetStarredKeysAsync(string userId, CancellationToken cancellationToken = default) =>
        await db.ChatStars.AsNoTracking()
            .Where(s => s.UserId == userId)
            .OrderBy(s => s.CreatedAt)
            .Select(s => s.ConversationKey)
            .ToListAsync(cancellationToken);

    private string AttachmentFolder() => Path.Combine(environment.ContentRootPath, "App_Data", "chat");
}
