using AllInOne.Domain;

namespace AllInOne.Application.Tasks;

public sealed record ProjectDto(Guid Id, string Name, string Description, int OpenTaskCount);

public sealed record PersonDto(string Id, string Name, string Email);

public sealed record TaskCardDto(
    Guid Id,
    Guid ProjectId,
    string ProjectName,
    string Title,
    string? AssigneeId,
    string? AssigneeName,
    WorkTaskPriority Priority,
    DateTime? DueDate,
    WorkTaskStatus Status,
    string Labels,
    bool Overdue,
    string Description = "");

public sealed record TaskCommentDto(Guid Id, string AuthorName, string Body, DateTime CreatedAt);

public sealed record TaskActivityDto(Guid Id, string ActorName, string Message, DateTime CreatedAt);

public sealed record TaskAttachmentDto(Guid Id, string FileName, long Size, DateTime CreatedAt);

public sealed record TaskDetailDto(
    Guid Id,
    Guid ProjectId,
    string ProjectName,
    string Title,
    string Description,
    string? AssigneeId,
    string? AssigneeName,
    WorkTaskPriority Priority,
    DateTime? DueDate,
    WorkTaskStatus Status,
    string Labels,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    IReadOnlyList<TaskCommentDto> Comments,
    IReadOnlyList<TaskActivityDto> Activities,
    IReadOnlyList<TaskAttachmentDto> Attachments);

public sealed class TaskBoardFilter
{
    public Guid? ProjectId { get; set; }
    public string? AssigneeId { get; set; }
    public bool MineOnly { get; set; }
    public bool OverdueOnly { get; set; }
}

public sealed class TaskUpsertModel
{
    public Guid ProjectId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string? AssigneeId { get; set; }
    public WorkTaskPriority Priority { get; set; } = WorkTaskPriority.Normal;
    public DateTime? DueDate { get; set; }
    public WorkTaskStatus Status { get; set; } = WorkTaskStatus.ToDo;
    public string Labels { get; set; } = string.Empty;
}
