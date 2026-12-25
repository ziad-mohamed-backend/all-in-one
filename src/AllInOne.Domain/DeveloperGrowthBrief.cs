namespace AllInOne.Domain;

/// <summary>
/// Monthly Impact &amp; Growth brief for one developer. Deliberately has no single numeric grade:
/// it stores evidence (metrics), qualitative insights and a coaching plan so the learning curve
/// can be followed month over month.
/// </summary>
public class DeveloperGrowthBrief
{
    public int Id { get; set; }
    public string UserId { get; set; } = string.Empty;
    public string PeriodKey { get; set; } = string.Empty;
    public string PeriodLabel { get; set; } = string.Empty;

    public int ShippedPrCount { get; set; }
    public int ComplexPrCount { get; set; }
    public int CompletedTaskCount { get; set; }
    public double OnTimeTaskRate { get; set; }
    public int AvgPrLines { get; set; }
    public int ReviewsGivenCount { get; set; }
    public int CriticalIssuesCount { get; set; }
    public int WarningIssuesCount { get; set; }

    public string StrengthsJson { get; set; } = "[]";
    public string RecurringPatternsJson { get; set; } = "[]";
    public string ResolvedFromPrevPeriodJson { get; set; } = "[]";
    public string CoachingActionsJson { get; set; } = "[]";

    /// <summary>JSON array of tech areas touched this period (e.g. ".NET / ASP.NET Core").</summary>
    public string TopicsObservedJson { get; set; } = "[]";
    public string BreadthSummary { get; set; } = string.Empty;
    /// <summary>JSON array of { Topic, Why, SuggestedGoal } study recommendations for next month.</summary>
    public string NextMonthStudyPlanJson { get; set; } = "[]";

    public string AiNarrative { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; }
}
