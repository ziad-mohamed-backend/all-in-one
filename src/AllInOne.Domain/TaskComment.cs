namespace AllInOne.Domain;

public class TaskComment
{
    public Guid Id { get; set; }
    public Guid TaskId { get; set; }
    public string AuthorId { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }

    public WorkTask? Task { get; set; }
}
