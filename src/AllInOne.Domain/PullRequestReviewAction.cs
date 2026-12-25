namespace AllInOne.Domain;

/// <summary>A human review decision (technical only, no peer score) on a pull request.</summary>
public class PullRequestReviewAction
{
    public int Id { get; set; }
    public int PullRequestId { get; set; }
    public string ReviewerUserId { get; set; } = string.Empty;
    public string Decision { get; set; } = ReviewDecisions.Commented;
    public string? Comment { get; set; }
    public DateTime CreatedAtUtc { get; set; }

    public PullRequestRecord? PullRequest { get; set; }
}

public static class ReviewDecisions
{
    public const string Approved = "Approved";
    public const string ChangesRequested = "ChangesRequested";
    public const string Commented = "Commented";

    public static readonly string[] All = [Approved, ChangesRequested, Commented];
}
