namespace AllInOne.Domain;

/// <summary>A GitHub repository tracked by the Code Review module, owned by one team.</summary>
public class ReviewRepository
{
    public int Id { get; set; }
    public string Owner { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Team { get; set; } = DevTeams.Backend;
    public string DefaultBranch { get; set; } = "main";
    public string? ReviewGuidelines { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime? LastSyncedAtUtc { get; set; }
    public DateTime CreatedAtUtc { get; set; }

    public string FullName => $"{Owner}/{Name}";

    public ICollection<PullRequestRecord> PullRequests { get; set; } = [];
}
