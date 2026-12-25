using AllInOne.Application.Tasks;
using AllInOne.Domain;
using AllInOne.Web.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace AllInOne.Web.Services;

public sealed class TaskService(
    ApplicationDbContext db,
    UserManager<ApplicationUser> userManager,
    IWebHostEnvironment environment) : ITaskService
{
    private const long MaxAttachmentBytes = 10 * 1024 * 1024;

    public async Task EnsureSeedAsync(CancellationToken cancellationToken = default)
    {
        if (await db.Projects.AnyAsync(cancellationToken))
        {
            return;
        }

        db.Projects.Add(new Project
        {
            Id = Guid.NewGuid(),
            Name = "General",
            Description = "Default project for team work.",
            CreatedAt = DateTime.UtcNow,
            CreatedById = "system"
        });
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ProjectDto>> GetProjectsAsync(CancellationToken cancellationToken = default)
    {
        var projects = await db.Projects.AsNoTracking().OrderBy(p => p.Name).ToListAsync(cancellationToken);
        var openCounts = await db.WorkTasks.AsNoTracking()
            .Where(t => t.Status != WorkTaskStatus.Done)
            .GroupBy(t => t.ProjectId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, cancellationToken);

        return projects
            .Select(p => new ProjectDto(p.Id, p.Name, p.Description, openCounts.GetValueOrDefault(p.Id)))
            .ToList();
    }

    public async Task<ProjectDto> CreateProjectAsync(string name, string description, string actorId, bool canManage, CancellationToken cancellationToken = default)
    {
        if (!canManage)
        {
            throw new InvalidOperationException("Only Owner or TeamLead can create projects.");
        }

        name = name.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new InvalidOperationException("Project name is required.");
        }

        var project = new Project
        {
            Id = Guid.NewGuid(),
            Name = name,
            Description = description.Trim(),
            CreatedAt = DateTime.UtcNow,
            CreatedById = actorId
        };
        db.Projects.Add(project);
        await db.SaveChangesAsync(cancellationToken);
        return new ProjectDto(project.Id, project.Name, project.Description, 0);
    }

    public async Task<IReadOnlyList<PersonDto>> GetPeopleAsync(CancellationToken cancellationToken = default)
    {
        var users = await userManager.Users.AsNoTracking().OrderBy(u => u.DisplayName).ToListAsync(cancellationToken);
        return users
            .Select(u => new PersonDto(u.Id, DisplayName(u), u.Email ?? ""))
            .ToList();
    }

    public async Task<IReadOnlyList<TaskCardDto>> GetBoardAsync(TaskBoardFilter filter, string actorId, CancellationToken cancellationToken = default)
    {
        var query = db.WorkTasks.AsNoTracking().Include(t => t.Project).AsQueryable();

        if (filter.ProjectId is Guid projectId)
        {
            query = query.Where(t => t.ProjectId == projectId);
        }

        if (filter.MineOnly)
        {
            query = query.Where(t => t.AssigneeId == actorId);
        }
        else if (!string.IsNullOrWhiteSpace(filter.AssigneeId))
        {
            query = query.Where(t => t.AssigneeId == filter.AssigneeId);
        }

        var today = DateTime.UtcNow.Date;
        if (filter.OverdueOnly)
        {
            query = query.Where(t => t.DueDate != null && t.DueDate < today && t.Status != WorkTaskStatus.Done);
        }

        var tasks = await query.OrderBy(t => t.DueDate ?? DateTime.MaxValue).ThenBy(t => t.Title).ToListAsync(cancellationToken);
        var names = await NameMapAsync(cancellationToken);

        return tasks.Select(t => new TaskCardDto(
            t.Id,
            t.ProjectId,
            t.Project?.Name ?? "Project",
            t.Title,
            t.AssigneeId,
            t.AssigneeId is null ? null : names.GetValueOrDefault(t.AssigneeId),
            t.Priority,
            t.DueDate,
            t.Status,
            t.Labels,
            IsOverdue(t, today),
            t.Description)).ToList();
    }

    public async Task<TaskDetailDto?> GetTaskAsync(Guid taskId, CancellationToken cancellationToken = default)
    {
        var task = await db.WorkTasks.AsNoTracking()
            .Include(t => t.Project)
            .Include(t => t.Comments)
            .Include(t => t.Activities)
            .Include(t => t.Attachments)
            .FirstOrDefaultAsync(t => t.Id == taskId, cancellationToken);

        if (task is null)
        {
            return null;
        }

        var names = await NameMapAsync(cancellationToken);
        return new TaskDetailDto(
            task.Id,
            task.ProjectId,
            task.Project?.Name ?? "Project",
            task.Title,
            task.Description,
            task.AssigneeId,
            task.AssigneeId is null ? null : names.GetValueOrDefault(task.AssigneeId),
            task.Priority,
            task.DueDate,
            task.Status,
            task.Labels,
            task.CreatedAt,
            task.UpdatedAt,
            task.Comments.OrderBy(c => c.CreatedAt).Select(c => new TaskCommentDto(c.Id, names.GetValueOrDefault(c.AuthorId, "User"), c.Body, c.CreatedAt)).ToList(),
            task.Activities.OrderByDescending(a => a.CreatedAt).Select(a => new TaskActivityDto(a.Id, names.GetValueOrDefault(a.ActorId, "User"), a.Message, a.CreatedAt)).ToList(),
            task.Attachments.OrderByDescending(a => a.CreatedAt).Select(a => new TaskAttachmentDto(a.Id, a.FileName, a.Size, a.CreatedAt)).ToList());
    }

    public async Task<Guid> CreateTaskAsync(TaskUpsertModel model, string actorId, bool canManage, CancellationToken cancellationToken = default)
    {
        if (!canManage)
        {
            throw new InvalidOperationException("Only Owner or TeamLead can create and assign tasks.");
        }

        Validate(model);
        await EnsureProjectAsync(model.ProjectId, cancellationToken);

        var now = DateTime.UtcNow;
        var task = new WorkTask
        {
            Id = Guid.NewGuid(),
            ProjectId = model.ProjectId,
            Title = model.Title.Trim(),
            Description = model.Description.Trim(),
            AssigneeId = EmptyToNull(model.AssigneeId),
            Priority = model.Priority,
            DueDate = model.DueDate?.Date,
            Status = model.Status,
            Labels = model.Labels.Trim(),
            CreatedAt = now,
            UpdatedAt = now,
            CreatedById = actorId
        };

        db.WorkTasks.Add(task);
        AddActivity(task.Id, actorId, "created this task");
        if (task.AssigneeId is not null)
        {
            AddActivity(task.Id, actorId, "assigned this task");
        }

        await db.SaveChangesAsync(cancellationToken);
        return task.Id;
    }

    public async Task UpdateTaskAsync(Guid taskId, TaskUpsertModel model, string actorId, bool canManage, CancellationToken cancellationToken = default)
    {
        var task = await db.WorkTasks.FirstOrDefaultAsync(t => t.Id == taskId, cancellationToken)
            ?? throw new InvalidOperationException("Task was not found.");

        if (!canManage && task.AssigneeId != actorId)
        {
            throw new InvalidOperationException("You can only update tasks assigned to you.");
        }

        Validate(model);
        await EnsureProjectAsync(model.ProjectId, cancellationToken);

        if (!canManage)
        {
            model.AssigneeId = task.AssigneeId;
            model.ProjectId = task.ProjectId;
        }

        var previousStatus = task.Status;
        var previousAssignee = task.AssigneeId;

        task.ProjectId = model.ProjectId;
        task.Title = model.Title.Trim();
        task.Description = model.Description.Trim();
        task.AssigneeId = EmptyToNull(model.AssigneeId);
        task.Priority = model.Priority;
        task.DueDate = model.DueDate?.Date;
        task.Status = model.Status;
        task.Labels = model.Labels.Trim();
        task.UpdatedAt = DateTime.UtcNow;

        if (previousStatus != task.Status)
        {
            AddActivity(task.Id, actorId, $"moved this task to {StatusLabel(task.Status)}");
        }

        if (!string.Equals(previousAssignee, task.AssigneeId, StringComparison.Ordinal))
        {
            AddActivity(task.Id, actorId, "changed the assignee");
        }

        AddActivity(task.Id, actorId, "updated this task");
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task MoveTaskAsync(Guid taskId, WorkTaskStatus status, string actorId, bool canManage, CancellationToken cancellationToken = default)
    {
        var task = await db.WorkTasks.FirstOrDefaultAsync(t => t.Id == taskId, cancellationToken)
            ?? throw new InvalidOperationException("Task was not found.");

        if (!canManage && task.AssigneeId != actorId)
        {
            throw new InvalidOperationException("You can only move tasks assigned to you.");
        }

        if (task.Status == status)
        {
            return;
        }

        task.Status = status;
        task.UpdatedAt = DateTime.UtcNow;
        AddActivity(task.Id, actorId, $"moved this task to {StatusLabel(status)}");
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task AddCommentAsync(Guid taskId, string body, string actorId, CancellationToken cancellationToken = default)
    {
        body = body.Trim();
        if (string.IsNullOrWhiteSpace(body))
        {
            throw new InvalidOperationException("Comment cannot be empty.");
        }

        if (!await db.WorkTasks.AnyAsync(t => t.Id == taskId, cancellationToken))
        {
            throw new InvalidOperationException("Task was not found.");
        }

        db.TaskComments.Add(new TaskComment
        {
            Id = Guid.NewGuid(),
            TaskId = taskId,
            AuthorId = actorId,
            Body = body,
            CreatedAt = DateTime.UtcNow
        });
        AddActivity(taskId, actorId, "commented");
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<TaskAttachmentDto> AddAttachmentAsync(Guid taskId, string fileName, string contentType, Stream content, string actorId, CancellationToken cancellationToken = default)
    {
        if (!await db.WorkTasks.AnyAsync(t => t.Id == taskId, cancellationToken))
        {
            throw new InvalidOperationException("Task was not found.");
        }

        fileName = Path.GetFileName(fileName);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            throw new InvalidOperationException("File name is required.");
        }

        var folder = AttachmentFolder();
        Directory.CreateDirectory(folder);
        var storedName = $"{Guid.NewGuid():N}{Path.GetExtension(fileName)}";
        var path = Path.Combine(folder, storedName);

        await using (var file = File.Create(path))
        {
            await content.CopyToAsync(file, cancellationToken);
        }

        var size = new FileInfo(path).Length;
        if (size > MaxAttachmentBytes)
        {
            File.Delete(path);
            throw new InvalidOperationException("Attachments must be 10 MB or smaller.");
        }

        var attachment = new TaskAttachment
        {
            Id = Guid.NewGuid(),
            TaskId = taskId,
            FileName = fileName,
            StoredName = storedName,
            ContentType = string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType,
            Size = size,
            UploadedById = actorId,
            CreatedAt = DateTime.UtcNow
        };
        db.TaskAttachments.Add(attachment);
        AddActivity(taskId, actorId, $"attached {fileName}");
        await db.SaveChangesAsync(cancellationToken);
        return new TaskAttachmentDto(attachment.Id, attachment.FileName, attachment.Size, attachment.CreatedAt);
    }

    public async Task<(TaskAttachmentDto Meta, string StoredPath)?> GetAttachmentAsync(Guid attachmentId, CancellationToken cancellationToken = default)
    {
        var attachment = await db.TaskAttachments.AsNoTracking().FirstOrDefaultAsync(a => a.Id == attachmentId, cancellationToken);
        if (attachment is null)
        {
            return null;
        }

        var path = Path.Combine(AttachmentFolder(), attachment.StoredName);
        if (!File.Exists(path))
        {
            return null;
        }

        return (new TaskAttachmentDto(attachment.Id, attachment.FileName, attachment.Size, attachment.CreatedAt), path);
    }

    public Task<int> CountOpenAssignedAsync(string userId, CancellationToken cancellationToken = default) =>
        db.WorkTasks.CountAsync(t => t.AssigneeId == userId && t.Status != WorkTaskStatus.Done, cancellationToken);

    public Task<int> CountOverdueAsync(CancellationToken cancellationToken = default)
    {
        var today = DateTime.UtcNow.Date;
        return db.WorkTasks.CountAsync(t => t.DueDate != null && t.DueDate < today && t.Status != WorkTaskStatus.Done, cancellationToken);
    }

    private async Task EnsureProjectAsync(Guid projectId, CancellationToken cancellationToken)
    {
        if (!await db.Projects.AnyAsync(p => p.Id == projectId, cancellationToken))
        {
            throw new InvalidOperationException("Project was not found.");
        }
    }

    private void AddActivity(Guid taskId, string actorId, string message)
    {
        db.TaskActivities.Add(new TaskActivity
        {
            Id = Guid.NewGuid(),
            TaskId = taskId,
            ActorId = actorId,
            Message = message,
            CreatedAt = DateTime.UtcNow
        });
    }

    private async Task<Dictionary<string, string>> NameMapAsync(CancellationToken cancellationToken)
    {
        var users = await userManager.Users.AsNoTracking().ToListAsync(cancellationToken);
        return users.ToDictionary(u => u.Id, DisplayName);
    }

    private string AttachmentFolder() => Path.Combine(environment.ContentRootPath, "App_Data", "attachments");

    private static void Validate(TaskUpsertModel model)
    {
        if (string.IsNullOrWhiteSpace(model.Title))
        {
            throw new InvalidOperationException("Task title is required.");
        }
    }

    private static string DisplayName(ApplicationUser user) =>
        string.IsNullOrWhiteSpace(user.DisplayName) ? user.Email ?? "User" : user.DisplayName;

    private static string? EmptyToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static bool IsOverdue(WorkTask task, DateTime today) =>
        task.DueDate is DateTime due && due.Date < today && task.Status != WorkTaskStatus.Done;

    public static string StatusLabel(WorkTaskStatus status) => status switch
    {
        WorkTaskStatus.ToDo => "To Do",
        WorkTaskStatus.InProgress => "In Progress",
        WorkTaskStatus.InReview => "In Review",
        WorkTaskStatus.Done => "Done",
        _ => status.ToString()
    };
}
