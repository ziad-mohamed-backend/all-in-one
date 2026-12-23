namespace AllInOne.Domain;

public class WorkTask
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string? AssigneeId { get; set; }
    public WorkTaskPriority Priority { get; set; } = WorkTaskPriority.Normal;
    public DateTime? DueDate { get; set; }
    public WorkTaskStatus Status { get; set; } = WorkTaskStatus.ToDo;
    public string Labels { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public string CreatedById { get; set; } = string.Empty;

    public Project? Project { get; set; }
    public ICollection<TaskComment> Comments { get; set; } = [];
    public ICollection<TaskActivity> Activities { get; set; } = [];
    public ICollection<TaskAttachment> Attachments { get; set; } = [];
}
