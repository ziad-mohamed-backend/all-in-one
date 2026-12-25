using System.Text.Json;
using System.Text.RegularExpressions;

namespace AllInOne.Web.Services;

public sealed record GitHubPrFileDto(string Filename, string Status, int Additions, int Deletions, string? Patch);

/// <summary>Outcome of applying a GitHub webhook pull_request payload.</summary>
public sealed record WebhookUpsertResult(AllInOne.Domain.PullRequestRecord Pr, bool IsNew, bool HeadChanged);

public sealed record GitHubSyncResult(int Created, int Updated, string? Error)
{
    public bool Ok => Error is null;
}

public sealed record ReviewOperationResult(bool Ok, string Message)
{
    public static ReviewOperationResult Success(string message) => new(true, message);
    public static ReviewOperationResult Fail(string message) => new(false, message);
}

/// <summary>Settings as shown to the UI. Secrets are never returned, only a masked preview.</summary>
public sealed record ReviewSettingsView(
    bool HasGitHubToken,
    string GitHubTokenPreview,
    string AiProvider,
    string AiModel,
    bool HasAiApiKey,
    string AiApiKeyPreview,
    DateTime? UpdatedAtUtc,
    bool HasWebhookSecret = false,
    string WebhookSecretPreview = "Not configured",
    string? StagingBaseUrl = null,
    string? StagingLoginPath = "/login",
    string? StagingTestEmail = null,
    bool HasStagingTestPassword = false,
    string StagingTestPasswordPreview = "Not configured",
    bool HasStagingShopifyWebhookSecret = false,
    string StagingShopifyWebhookSecretPreview = "Not configured",
    bool StagingQaAutoOnMerge = true,
    bool StagingQaAutoOnApprove = false);

public sealed class ReviewSettingsInput
{
    /// <summary>Leave blank to keep the existing token.</summary>
    public string? GitHubToken { get; set; }
    public string AiProvider { get; set; } = "OpenAI";
    public string AiModel { get; set; } = "gpt-4.1-mini";
    /// <summary>Leave blank to keep the existing key.</summary>
    public string? AiApiKey { get; set; }
    public bool ClearGitHubToken { get; set; }
    public bool ClearAiApiKey { get; set; }
    /// <summary>Leave blank to keep the existing webhook secret.</summary>
    public string? WebhookSecret { get; set; }
    public bool ClearWebhookSecret { get; set; }
    public string? StagingBaseUrl { get; set; }
    public string? StagingLoginPath { get; set; }
    public string? StagingTestEmail { get; set; }
    public string? StagingTestPassword { get; set; }
    public bool ClearStagingTestPassword { get; set; }
    public string? StagingShopifyWebhookSecret { get; set; }
    public bool ClearStagingShopifyWebhookSecret { get; set; }
    public bool StagingQaAutoOnMerge { get; set; } = true;
    public bool StagingQaAutoOnApprove { get; set; }
}

public sealed class ReviewRepositoryInput
{
    public string Owner { get; set; } = "";
    public string Name { get; set; } = "";
    public string Team { get; set; } = "Backend";
    public string DefaultBranch { get; set; } = "main";
    public string? ReviewGuidelines { get; set; }
}

public sealed record ReviewRepositoryView(
    int Id,
    string Owner,
    string Name,
    string Team,
    string DefaultBranch,
    string? ReviewGuidelines,
    bool IsActive,
    DateTime? LastSyncedAtUtc,
    int OpenPrCount)
{
    public string FullName => $"{Owner}/{Name}";
}

public sealed record ReviewPersonView(string Id, string Name, string Email, string? Team, string? GitHubUsername, string Role);

public sealed record PrListItem(
    int Id,
    int RepositoryId,
    string RepoFullName,
    string Team,
    int PrNumber,
    string Title,
    string HtmlUrl,
    string State,
    string AuthorGitHubLogin,
    string? AuthorUserId,
    string? AuthorName,
    string? AssignedReviewerId,
    string? ReviewerName,
    int ChangedFilesCount,
    int Additions,
    int Deletions,
    string ComplexityTag,
    string ReviewStatus,
    int? CriticalCount,
    int? WarningCount,
    DateTime UpdatedAtUtc,
    Guid? AnnouncementMessageId = null);

public sealed record AiFinding(string Severity, string Category, string File, string LineHint, string Title, string Detail);

public sealed record AiReviewView(
    int Id,
    string HeadSha,
    string Provider,
    string Model,
    string Summary,
    string ComplexityTag,
    IReadOnlyList<AiFinding> Findings,
    IReadOnlyList<string> QuestionsForAuthor,
    IReadOnlyList<string> Topics,
    int CriticalCount,
    int WarningCount,
    int SuggestionCount,
    DateTime CreatedAtUtc);

public sealed record ReviewActionView(int Id, string ReviewerUserId, string ReviewerName, string Decision, string? Comment, DateTime CreatedAtUtc);

public sealed record PrDetailView(PrListItem Pr, string Description, string HeadSha, AiReviewView? LatestAiReview, IReadOnlyList<ReviewActionView> Timeline);

public sealed record AiReviewOutcome(
    string Provider,
    string Model,
    string Summary,
    string ComplexityTag,
    IReadOnlyList<AiFinding> Findings,
    IReadOnlyList<string> QuestionsForAuthor,
    IReadOnlyList<string> Topics);

public sealed record StudyPlanItem(string Topic, string Why, string SuggestedGoal);

/// <summary>Raw, evidence-based numbers for one developer in one month (input to the growth brief).</summary>
public sealed record DeveloperMetricsSnapshot(
    string UserId,
    string DisplayName,
    string? Team,
    string PeriodKey,
    string PeriodLabel,
    int ShippedPrCount,
    int ComplexPrCount,
    int CompletedTaskCount,
    double OnTimeTaskRate,
    int AvgPrLines,
    int ReviewsGivenCount,
    int CriticalIssuesCount,
    int WarningIssuesCount,
    IReadOnlyList<string> CompletedTaskTitles);

public sealed record GrowthInsights(
    IReadOnlyList<string> Strengths,
    IReadOnlyList<string> RecurringPatterns,
    IReadOnlyList<string> ResolvedFromPrevPeriod,
    IReadOnlyList<string> CoachingActions,
    string Narrative,
    IReadOnlyList<string> TopicsObserved,
    string BreadthSummary,
    IReadOnlyList<StudyPlanItem> NextMonthStudyPlan);

public sealed record GrowthBriefView(
    int Id,
    string UserId,
    string PeriodKey,
    string PeriodLabel,
    int ShippedPrCount,
    int ComplexPrCount,
    int CompletedTaskCount,
    double OnTimeTaskRate,
    int AvgPrLines,
    int ReviewsGivenCount,
    int CriticalIssuesCount,
    int WarningIssuesCount,
    IReadOnlyList<string> Strengths,
    IReadOnlyList<string> RecurringPatterns,
    IReadOnlyList<string> ResolvedFromPrevPeriod,
    IReadOnlyList<string> CoachingActions,
    IReadOnlyList<string> TopicsObserved,
    string BreadthSummary,
    IReadOnlyList<StudyPlanItem> NextMonthStudyPlan,
    string Narrative,
    DateTime CreatedAtUtc);

public sealed record HomeReviewSummary(int NeedsReviewCount, int AssignedToMeCount, IReadOnlyList<PrListItem> Top);

public static class ReviewJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.General)
    {
        PropertyNameCaseInsensitive = true
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static List<T> ReadList<T>(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<T>>(json, Options) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}

/// <summary>Detects the technical areas a developer touched from file paths, titles and diff text.</summary>
public static class TechTopics
{
    public const string DotNet = ".NET / ASP.NET Core";
    public const string EfSql = "EF Core / SQL";
    public const string Blazor = "Blazor / UI";
    public const string JsTs = "JavaScript / TypeScript";
    public const string Css = "CSS / Styling";
    public const string Security = "Security / Auth";
    public const string Realtime = "Real-time / SignalR";
    public const string Testing = "Testing";
    public const string DevOps = "Docker / DevOps";
    public const string Performance = "Performance / Caching";
    public const string Integrations = "APIs & Integrations";
    public const string Background = "Background Jobs";

    public static readonly string[] BackendTopics = [DotNet, EfSql, Security, Realtime, Background, Integrations];
    public static readonly string[] FrontendTopics = [Blazor, JsTs, Css];

    private static readonly (string Topic, Regex Path, Regex? Text)[] Rules =
    [
        (DotNet, Rx(@"\.(cs|csproj|sln)$"), Rx(@"\b(ASP\.NET|\.NET|Minimal API|controller)\b")),
        (EfSql, Rx(@"(migrations?/|dbcontext|\.sql$|repository)"), Rx(@"\b(DbContext|ToListAsync|FirstOrDefaultAsync|SaveChangesAsync|FromSql|HasIndex|SELECT |INSERT |migration|EF Core|LINQ)\b")),
        (Blazor, Rx(@"\.(razor|cshtml)$"), Rx(@"\b(Blazor|@code|razor)\b")),
        (JsTs, Rx(@"\.(js|jsx|ts|tsx|mjs|vue)$"), Rx(@"\b(TypeScript|JavaScript|React|useState|npm)\b")),
        (Css, Rx(@"\.(css|scss|sass|less)$"), Rx(@"\b(CSS|styling|layout|responsive)\b")),
        (Security, Rx(@"(auth|identity|login|account|jwt|token|permission)"), Rx(@"(\[Authorize|Jwt|OAuth|password|IdentityUser|ClaimsPrincipal|XSS|CSRF|security)")),
        (Realtime, Rx(@"(hub|signalr|websocket|broadcast)"), Rx(@"\b(SignalR|HubConnection|WebSocket|real-?time)\b")),
        (Testing, Rx(@"(test|spec)s?[./]|\.tests?/"), Rx(@"(\[Fact\]|\[Theory\]|xunit|NUnit|Assert\.|describe\(|expect\(|unit test|integration test)")),
        (DevOps, Rx(@"(dockerfile|docker-compose|\.github/workflows|\.ya?ml$|\.ps1$|\.sh$|pipeline|deploy)"), Rx(@"\b(Docker|CI/CD|GitHub Actions|pipeline|deploy)\b")),
        (Performance, Rx(@"(cache|perf)"), Rx(@"\b(IMemoryCache|IDistributedCache|Redis|AsNoTracking|caching|performance|N\+1|index)\b")),
        (Integrations, Rx(@"(client|integration|webhook|gateway)"), Rx(@"\b(HttpClient|IHttpClientFactory|webhook|REST|third-party|API integration)\b")),
        (Background, Rx(@"(jobs?/|worker|hangfire|scheduler)"), Rx(@"\b(Hangfire|BackgroundService|IHostedService|cron|queue)\b"))
    ];

    private static Regex Rx(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static List<string> Detect(IEnumerable<string> paths, string? text)
    {
        var pathList = paths.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Replace('\\', '/')).ToList();
        var found = new List<string>();
        foreach (var (topic, path, textRule) in Rules)
        {
            if (pathList.Any(p => path.IsMatch(p)) || (!string.IsNullOrWhiteSpace(text) && textRule is not null && textRule.IsMatch(text)))
            {
                found.Add(topic);
            }
        }

        return found;
    }

    public static string DescribeBreadth(IReadOnlyCollection<string> topics, IReadOnlyCollection<string> previousTopics)
    {
        if (topics.Count == 0)
        {
            return "Not enough activity to assess breadth yet";
        }

        var backend = topics.Count(t => BackendTopics.Contains(t));
        var frontend = topics.Count(t => FrontendTopics.Contains(t));
        var newTopics = topics.Except(previousTopics).Count();

        if (backend > 0 && frontend > 0 && topics.Count >= 4)
        {
            return "Cross-stack contributor";
        }

        if (previousTopics.Count > 0 && newTopics >= 2)
        {
            return "Expanding beyond core stack";
        }

        if (topics.Count <= 2 && frontend == 0)
        {
            return "Focused on .NET backend only";
        }

        if (topics.Count <= 2 && backend == 0)
        {
            return "Focused on frontend UI only";
        }

        return topics.Count >= 4 ? "Expanding beyond core stack" : "Focused on core stack";
    }
}

public static class ReviewPeriods
{
    public static string KeyFor(DateTime utc) => $"{utc:yyyy-MM}";

    public static bool TryParse(string periodKey, out DateTime startUtc, out DateTime endUtc)
    {
        startUtc = default;
        endUtc = default;
        if (!DateTime.TryParseExact(periodKey, "yyyy-MM", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var parsed))
        {
            return false;
        }

        startUtc = new DateTime(parsed.Year, parsed.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        endUtc = startUtc.AddMonths(1);
        return true;
    }

    public static string Label(string periodKey) =>
        TryParse(periodKey, out var start, out _) ? start.ToString("MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture) : periodKey;

    public static string Previous(string periodKey) =>
        TryParse(periodKey, out var start, out _) ? KeyFor(start.AddMonths(-1)) : periodKey;

    public static IReadOnlyList<string> Recent(int count)
    {
        var now = DateTime.UtcNow;
        var first = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        return Enumerable.Range(0, count).Select(i => KeyFor(first.AddMonths(-i))).ToList();
    }
}

/// <summary>Live refresh signal for the reviews page and Home card.</summary>
public sealed class ReviewNotifier
{
    public event Action? Changed;

    public void NotifyChanged() => Changed?.Invoke();
}
