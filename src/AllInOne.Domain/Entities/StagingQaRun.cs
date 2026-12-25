namespace AllInOne.Domain;

/// <summary>One Staging QA execution (AI-generated or fallback Playwright spec) for a pull request.</summary>
public class StagingQaRun
{
    public Guid Id { get; set; }

    /// <summary>FK to <see cref="PullRequestRecord"/>. The PR key is an int in this codebase.</summary>
    public int PullRequestRecordId { get; set; }

    public string Status { get; set; } = StagingQaStatuses.Queued;
    public string TriggeredBy { get; set; } = StagingQaTriggers.Manual;
    public string StagingUrl { get; set; } = string.Empty;
    public string? GeneratedSpecCode { get; set; }
    public int TotalTests { get; set; }
    public int PassedTests { get; set; }
    public int FailedTests { get; set; }
    public int RetryCount { get; set; }
    public string? AiSummaryMarkdown { get; set; }
    public string? RawReportJson { get; set; }

    /// <summary>JSON array of relative web URLs such as <c>/qa-screenshots/&lt;runId&gt;/failure-1.png</c>.</summary>
    public string? ScreenshotPathsJson { get; set; }

    public string? ErrorMessage { get; set; }
    public DateTime? StartedAtUtc { get; set; }
    public DateTime? CompletedAtUtc { get; set; }
    public DateTime CreatedAtUtc { get; set; }

    public PullRequestRecord? PullRequest { get; set; }
}

public static class StagingQaStatuses
{
    public const string Queued = "Queued";
    public const string Running = "Running";
    public const string Passed = "Passed";
    public const string Failed = "Failed";
    public const string Error = "Error";
    public const string Skipped = "Skipped";
}

public static class StagingQaTriggers
{
    public const string Manual = "Manual";
    public const string PrApproved = "PrApproved";
    public const string PrMerged = "PrMerged";
}
