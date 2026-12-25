namespace AllInOne.Domain;

/// <summary>The AI (or built-in analyzer) first-pass review for a specific PR head commit.</summary>
public class AiPrReviewResult
{
    public int Id { get; set; }
    public int PullRequestId { get; set; }
    public string HeadSha { get; set; } = string.Empty;
    public string Provider { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    /// <summary>JSON array of { Severity, Category, File, LineHint, Title, Detail }.</summary>
    public string FindingsJson { get; set; } = "[]";
    public string ComplexityTag { get; set; } = PrComplexity.Moderate;
    /// <summary>JSON array of comprehension questions for the PR author.</summary>
    public string QuestionsForAuthorJson { get; set; } = "[]";
    /// <summary>JSON array of tech topics detected in this PR (e.g. "EF Core / SQL").</summary>
    public string TopicsJson { get; set; } = "[]";
    public int CriticalCount { get; set; }
    public int WarningCount { get; set; }
    public int SuggestionCount { get; set; }
    public DateTime CreatedAtUtc { get; set; }

    public PullRequestRecord? PullRequest { get; set; }
}
