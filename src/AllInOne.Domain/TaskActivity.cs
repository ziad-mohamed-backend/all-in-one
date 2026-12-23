namespace AllInOne.Domain;

public class TaskActivity
{
    public Guid Id { get; set; }
    public Guid TaskId { get; set; }
    public string ActorId { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }

    public WorkTask? Task { get; set; }
}
