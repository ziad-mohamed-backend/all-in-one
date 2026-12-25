namespace AllInOne.Domain;

/// <summary>A pull request pulled from GitHub plus its internal review workflow state.</summary>
public class PullRequestRecord
{
    public int Id { get; set; }
    public int RepositoryId { get; set; }
    public int PrNumber { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string HtmlUrl { get; set; } = string.Empty;
    public string State { get; set; } = PrStates.Open;
    public string AuthorGitHubLogin { get; set; } = string.Empty;
    public string? AuthorUserId { get; set; }
    public string? AssignedReviewerId { get; set; }
    public int ChangedFilesCount { get; set; }
    public int Additions { get; set; }
    public int Deletions { get; set; }
    public string HeadSha { get; set; } = string.Empty;
    public string ComplexityTag { get; set; } = PrComplexity.Simple;
    public string ReviewStatus { get; set; } = PrReviewStatus.NeedsReview;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public DateTime? MergedAtUtc { get; set; }

    /// <summary>Root chat message posted in #prs for this PR; its thread holds the PR discussion.</summary>
    public Guid? AnnouncementMessageId { get; set; }

    public ReviewRepository? Repository { get; set; }
    public ICollection<PullRequestReviewAction> ReviewActions { get; set; } = [];
    public ICollection<AiPrReviewResult> AiReviews { get; set; } = [];
}

public static class PrStates
{
    public const string Open = "Open";
    public const string Merged = "Merged";
    public const string Closed = "Closed";
}

public static class PrComplexity
{
    public const string Simple = "Simple";
    public const string Moderate = "Moderate";
    public const string Complex = "Complex";

    public static readonly string[] All = [Simple, Moderate, Complex];

    public static string Normalize(string? value) =>
        All.FirstOrDefault(t => string.Equals(t, value?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? Moderate;
}

public static class PrReviewStatus
{
    public const string NeedsReview = "NeedsReview";
    public const string ChangesRequested = "ChangesRequested";
    public const string Approved = "Approved";
}
