using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AllInOne.Domain;

namespace AllInOne.Web.Services;

/// <summary>
/// First-pass PR review and monthly growth insights. Uses OpenAI or Gemini when an API key is configured,
/// otherwise a deterministic built-in analyzer so the module always works.
/// </summary>
public sealed class AiCodeReviewService(IHttpClientFactory httpClientFactory, ILogger<AiCodeReviewService> logger)
{
    public const string HttpClientName = "ai-review";
    public const string BuiltInProvider = "Built-in Analyzer (Configure OpenAI/Gemini in Setup for deep AI review)";
    public const string BuiltInModel = "heuristics-v1";
    private const int MaxPromptDiffChars = 45_000;

    private static readonly string[] Severities = ["Critical", "Warning", "Suggestion"];
    private static readonly string[] Categories = ["Security", "Performance", "Architecture", "Bug", "Style"];

    public static bool HasAi(ReviewSettings settings) => !string.IsNullOrWhiteSpace(settings.AiApiKey);

    // ------------------------------------------------------------------ PR review

    public async Task<AiReviewOutcome> ReviewPullRequestAsync(
        PullRequestRecord pr,
        ReviewRepository repo,
        IReadOnlyList<GitHubPrFileDto> files,
        ReviewSettings settings,
        CancellationToken cancellationToken = default)
    {
        var heuristic = AnalyzeHeuristically(pr, files);
        if (!HasAi(settings))
        {
            return heuristic;
        }

        try
        {
            var system = """
                You are a senior Staff Engineer doing a first-pass code review of a pull request for a small product team.
                Be precise and practical: only report real, actionable issues visible in the diff. Prefer fewer, high-signal findings.
                Focus on: Security (secrets, injection, auth, XSS), Performance (N+1 queries, blocking async, missing pagination/indexes),
                Bug (null handling, edge cases, race conditions, error handling), Architecture (layering, duplication, conventions), Style.
                Also identify which technical areas (topics) the PR touches.
                Respond with STRICT JSON only, exactly this shape:
                {
                  "summary": "2-4 sentence plain-English summary of what the PR does and its main risk",
                  "complexityTag": "Simple" | "Moderate" | "Complex",
                  "findings": [ { "severity": "Critical" | "Warning" | "Suggestion", "category": "Security" | "Performance" | "Architecture" | "Bug" | "Style", "file": "path", "lineHint": "e.g. L42 or method name", "title": "short title", "detail": "why it matters and how to fix" } ],
                  "questionsForAuthor": [ "question 1", "question 2" ],
                  "topics": [ "one or more of: .NET / ASP.NET Core, EF Core / SQL, Blazor / UI, JavaScript / TypeScript, CSS / Styling, Security / Auth, Real-time / SignalR, Testing, Docker / DevOps, Performance / Caching, APIs & Integrations, Background Jobs" ]
                }
                questionsForAuthor must contain exactly 2 comprehension questions that check the author truly understands this change
                (design decisions, failure modes, edge cases) rather than having blindly pasted AI-generated code. Never grade the developer.
                """;

            var prompt = new StringBuilder();
            prompt.AppendLine($"Repository: {repo.FullName} (team: {repo.Team}, default branch: {repo.DefaultBranch})");
            if (!string.IsNullOrWhiteSpace(repo.ReviewGuidelines))
            {
                prompt.AppendLine("Team review guidelines (apply them strictly):");
                prompt.AppendLine(repo.ReviewGuidelines);
            }

            prompt.AppendLine($"PR #{pr.PrNumber}: {pr.Title}");
            prompt.AppendLine($"Author: {pr.AuthorGitHubLogin} | +{pr.Additions} / -{pr.Deletions} across {pr.ChangedFilesCount} files");
            if (!string.IsNullOrWhiteSpace(pr.Description))
            {
                prompt.AppendLine("Description:");
                prompt.AppendLine(Truncate(pr.Description, 3000));
            }

            prompt.AppendLine();
            prompt.AppendLine("Unified diff per file:");
            var budget = MaxPromptDiffChars;
            foreach (var file in files)
            {
                prompt.AppendLine($"--- {file.Filename} ({file.Status}, +{file.Additions}/-{file.Deletions})");
                if (string.IsNullOrEmpty(file.Patch))
                {
                    prompt.AppendLine("(binary or too large to show)");
                    continue;
                }

                if (budget <= 0)
                {
                    prompt.AppendLine("(omitted: prompt size budget reached)");
                    continue;
                }

                var patch = Truncate(file.Patch, budget);
                budget -= patch.Length;
                prompt.AppendLine(patch);
            }

            var json = await CallJsonAsync(settings, system, prompt.ToString(), cancellationToken);
            var root = JsonNode.Parse(json) as JsonObject ?? throw new InvalidOperationException("AI returned a non-object JSON response.");

            var findings = new List<AiFinding>();
            if (root["findings"] is JsonArray array)
            {
                foreach (var node in array.OfType<JsonObject>())
                {
                    findings.Add(new AiFinding(
                        Pick(Get(node, "severity"), Severities, "Suggestion"),
                        Pick(Get(node, "category"), Categories, "Bug"),
                        Get(node, "file"),
                        Get(node, "lineHint"),
                        Truncate(Get(node, "title"), 200),
                        Truncate(Get(node, "detail"), 1500)));
                }
            }

            var questions = Strings(root["questionsForAuthor"]).Take(2).ToList();
            if (questions.Count < 2)
            {
                questions.AddRange(heuristic.QuestionsForAuthor.Skip(questions.Count).Take(2 - questions.Count));
            }

            var topics = Strings(root["topics"]).Union(heuristic.Topics).Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToList();
            var summary = Get(root, "summary");

            return new AiReviewOutcome(
                settings.AiProvider,
                settings.AiModel,
                string.IsNullOrWhiteSpace(summary) ? heuristic.Summary : summary,
                PrComplexity.Normalize(Get(root, "complexityTag")),
                SortFindings(findings).Take(30).ToList(),
                questions,
                topics);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "AI review failed for PR #{Number}; falling back to built-in analyzer", pr.PrNumber);
            return heuristic with
            {
                Summary = $"{settings.AiProvider} review failed ({ShortError(ex)}), so the built-in analyzer was used. {heuristic.Summary}"
            };
        }
    }

    private static readonly Regex SecretRx = new(
        @"((password|passwd|secret|api[_-]?key|access[_-]?token|client[_-]?secret|connectionstring)\s*[:=]\s*[""'][^""'\s]{6,}[""'])|(sk-[A-Za-z0-9_-]{20,})|(ghp_[A-Za-z0-9]{20,})|(AKIA[0-9A-Z]{16})|(AIza[0-9A-Za-z_-]{30,})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex BlockingRx = new(@"(\.Result\b(?!s)|\.Wait\(\)|\.GetAwaiter\(\)\.GetResult\(\))", RegexOptions.Compiled);
    private static readonly Regex TodoRx = new(@"\b(TODO|FIXME|HACK|XXX)\b", RegexOptions.Compiled);
    private static readonly Regex ConsoleRx = new(@"\bconsole\.(log|debug)\(", RegexOptions.Compiled);
    private static readonly Regex EmptyCatchRx = new(@"catch\s*(\([^)]*\))?\s*\{\s*\}", RegexOptions.Compiled);
    private static readonly Regex RawSqlRx = new(@"(FromSqlRaw|ExecuteSqlRaw|SqlCommand)\s*\(\s*(\$""|.*\+\s*\w)", RegexOptions.Compiled);
    private static readonly Regex HtmlInjectRx = new(@"(innerHTML\s*=|dangerouslySetInnerHTML|\(MarkupString\)|Html\.Raw\()", RegexOptions.Compiled);
    private static readonly Regex LoopRx = new(@"^\s*(foreach|for)\s*\(|\.ForEach\(", RegexOptions.Compiled);
    private static readonly Regex DbCallRx = new(@"(await\s+(_?db|_?context|_?dbContext)\.|\.(ToListAsync|FirstOrDefaultAsync|SingleOrDefaultAsync|SaveChangesAsync|CountAsync)\()", RegexOptions.Compiled);
    private static readonly Regex NullForgivingRx = new(@"\w[!]\.(?!=)", RegexOptions.Compiled);
    private static readonly Regex AllowAnonRx = new(@"\[AllowAnonymous\]", RegexOptions.Compiled);
    private static readonly Regex HunkRx = new(@"^@@ -\d+(?:,\d+)? \+(\d+)", RegexOptions.Compiled);

    /// <summary>Deterministic static diff analysis used when no AI key is configured (or the AI call fails).</summary>
    public static AiReviewOutcome AnalyzeHeuristically(PullRequestRecord pr, IReadOnlyList<GitHubPrFileDto> files)
    {
        var findings = new List<AiFinding>();
        var addedText = new StringBuilder();
        var totalLines = pr.Additions + pr.Deletions;
        if (totalLines == 0)
        {
            totalLines = files.Sum(f => f.Additions + f.Deletions);
        }

        if (totalLines > 600)
        {
            findings.Add(new AiFinding("Warning", "Architecture", "(whole PR)", "",
                $"Large PR ({totalLines} changed lines)",
                "Large PRs are hard to review properly and often hide bugs. Consider splitting it into smaller, focused PRs (e.g. data layer, service, UI)."));
        }

        foreach (var file in files)
        {
            if (string.IsNullOrEmpty(file.Patch))
            {
                continue;
            }

            var ext = Path.GetExtension(file.Filename).ToLowerInvariant();
            var isCSharp = ext is ".cs" or ".razor" or ".cshtml";
            var isJs = ext is ".js" or ".ts" or ".tsx" or ".jsx" or ".mjs" or ".vue" or ".razor" or ".html";
            var counts = new Dictionary<string, int>();
            var lineNo = 0;
            var lastLoopLine = -100;
            var addedIndex = 0;

            void Add(string key, string severity, string category, int line, string title, string detail)
            {
                counts[key] = counts.GetValueOrDefault(key) + 1;
                if (counts[key] <= 2)
                {
                    findings.Add(new AiFinding(severity, category, file.Filename, line > 0 ? $"L{line}" : "", title, detail));
                }
            }

            foreach (var raw in file.Patch.Split('\n'))
            {
                var hunk = HunkRx.Match(raw);
                if (hunk.Success)
                {
                    lineNo = int.Parse(hunk.Groups[1].Value) - 1;
                    continue;
                }

                if (raw.StartsWith('-'))
                {
                    continue;
                }

                lineNo++;
                if (!raw.StartsWith('+') || raw.StartsWith("+++"))
                {
                    continue;
                }

                var line = raw[1..];
                addedIndex++;
                addedText.AppendLine(line);
                var trimmed = line.Trim();
                if (trimmed.StartsWith("//") && !TodoRx.IsMatch(trimmed))
                {
                    continue;
                }

                if (SecretRx.IsMatch(line))
                {
                    Add("secret", "Critical", "Security", lineNo, "Possible hardcoded secret",
                        "A credential-like value is committed in source. Move it to configuration/user-secrets/environment variables and rotate the exposed value.");
                }

                if (isCSharp && RawSqlRx.IsMatch(line))
                {
                    Add("sql", "Critical", "Security", lineNo, "Raw SQL built from strings",
                        "String-concatenated/interpolated raw SQL can allow SQL injection. Use parameters, FromSqlInterpolated or LINQ.");
                }

                if (HtmlInjectRx.IsMatch(line))
                {
                    Add("xss", "Warning", "Security", lineNo, "Raw HTML rendering",
                        "Rendering raw HTML can open XSS holes if any part comes from user input. Make sure the content is sanitized/encoded.");
                }

                if (AllowAnonRx.IsMatch(line))
                {
                    Add("anon", "Warning", "Security", lineNo, "Endpoint opened to anonymous users",
                        "Double-check this endpoint really must be public and does not expose data or actions.");
                }

                if (isCSharp && BlockingRx.IsMatch(line))
                {
                    Add("blocking", "Warning", "Performance", lineNo, "Blocking call on async code",
                        ".Result / .Wait() / GetResult() can deadlock and exhausts thread-pool threads under load. Use await all the way.");
                }

                if (isCSharp && LoopRx.IsMatch(line))
                {
                    lastLoopLine = addedIndex;
                }
                else if (isCSharp && addedIndex - lastLoopLine <= 6 && DbCallRx.IsMatch(line))
                {
                    Add("n+1", "Warning", "Performance", lineNo, "Database call inside a loop (possible N+1)",
                        "Querying the database per item multiplies round-trips. Load the data once (Include/Where Contains/projection) before the loop.");
                    lastLoopLine = -100;
                }

                if (EmptyCatchRx.IsMatch(line))
                {
                    Add("catch", "Warning", "Bug", lineNo, "Exception swallowed silently",
                        "An empty catch hides failures. Log the exception or handle the specific error case explicitly.");
                }

                if (isCSharp && NullForgivingRx.IsMatch(line) && !line.Contains("!=", StringComparison.Ordinal))
                {
                    Add("null", "Suggestion", "Bug", lineNo, "Null-forgiving operator used",
                        "The ! operator silences the compiler instead of handling null. Add an explicit null check or guard clause.");
                }

                if (TodoRx.IsMatch(line))
                {
                    Add("todo", "Suggestion", "Style", lineNo, "TODO/FIXME left in code",
                        "Track unfinished work as a task instead of leaving it in the code, or finish it before merging.");
                }

                if (isJs && ConsoleRx.IsMatch(line))
                {
                    Add("console", "Suggestion", "Style", lineNo, "console.log left in code",
                        "Remove debug logging before merging or use a proper logger.");
                }
            }
        }

        var hasTests = files.Any(f => Regex.IsMatch(f.Filename, @"(test|spec)", RegexOptions.IgnoreCase));
        if (!hasTests && totalLines > 150 && files.Any(f => f.Filename.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || f.Filename.EndsWith(".ts", StringComparison.OrdinalIgnoreCase)))
        {
            findings.Add(new AiFinding("Suggestion", "Architecture", "(whole PR)", "", "No automated tests in this change",
                "A change of this size has no test files. Consider adding unit/integration tests for the main paths and edge cases."));
        }

        var topics = TechTopics.Detect(files.Select(f => f.Filename), pr.Title + "\n" + addedText);
        var complexity = GitHubPrService.EstimateComplexity(pr.Additions, pr.Deletions, Math.Max(pr.ChangedFilesCount, files.Count));
        var sorted = SortFindings(findings).Take(30).ToList();
        var critical = sorted.Count(f => f.Severity == "Critical");
        var warnings = sorted.Count(f => f.Severity == "Warning");

        var summary = new StringBuilder();
        summary.Append($"{files.Count} file(s) changed (+{pr.Additions}/-{pr.Deletions}), touching {(topics.Count == 0 ? "general code" : string.Join(", ", topics))}. ");
        summary.Append(critical + warnings == 0
            ? "The automatic checks found no critical or warning-level issues; a human review is still needed for logic and design."
            : $"The automatic checks flagged {critical} critical and {warnings} warning item(s) worth verifying.");

        var biggest = files.OrderByDescending(f => f.Additions + f.Deletions).FirstOrDefault()?.Filename ?? "the main file";
        var topFinding = sorted.FirstOrDefault(f => f.Severity != "Suggestion");
        var questions = new List<string>
        {
            $"Walk me through the main change in {biggest}: what problem does it solve, and what would break if it were reverted?",
            topFinding is not null
                ? $"About \"{topFinding.Title}\" in {topFinding.File}: is this intentional, and how would you handle it safely?"
                : "Which edge cases (empty data, nulls, concurrent users, failures from external calls) did you consider, and how did you test them?"
        };

        return new AiReviewOutcome(BuiltInProvider, BuiltInModel, summary.ToString().Trim(), complexity, sorted, questions, topics);
    }

    // ------------------------------------------------------------------ growth brief

    public async Task<GrowthInsights> GenerateGrowthBriefAsync(
        DeveloperMetricsSnapshot current,
        DeveloperGrowthBrief? previousBrief,
        IReadOnlyList<AiPrReviewResult> periodReviews,
        IReadOnlyList<PullRequestRecord> periodPrs,
        ReviewSettings settings,
        CancellationToken cancellationToken = default)
    {
        var baseline = BuildDeterministicInsights(current, previousBrief, periodReviews, periodPrs);
        if (!HasAi(settings) || (periodPrs.Count == 0 && current.CompletedTaskCount == 0))
        {
            return baseline;
        }

        try
        {
            var system = """
                You are an experienced engineering manager writing a private monthly Impact & Growth brief about one developer for their TeamLead/Owner.
                Rules: base every statement on the evidence provided; be specific, fair and constructive; consider task/PR complexity;
                NEVER give a numeric grade, score or ranking. Recurring patterns are mistakes that repeat across PRs (e.g. missing validation, N+1 queries,
                blindly pasted AI code). "resolvedFromPrevPeriod" lists issues from last month's recurring patterns that no longer appear (the learning curve).
                Assess technical breadth from the topics touched and recommend a next-month study plan that pushes the developer beyond their comfort zone
                (e.g. EF Core Performance & Indexing, Automated Testing (xUnit / Integration Tests), Docker & CI/CD, Frontend State / TypeScript, System Design / Caching).
                Respond with STRICT JSON only:
                {
                  "strengths": [string], "recurringPatterns": [string], "resolvedFromPrevPeriod": [string],
                  "coachingActions": [2-3 concrete steps the TeamLead can take in 1-on-1s],
                  "narrative": "3-5 sentence executive summary, no grade",
                  "topicsObserved": [string], "breadthSummary": "short label, e.g. Focused on .NET backend only / Expanding beyond core stack / Cross-stack contributor",
                  "nextMonthStudyPlan": [ { "topic": string, "why": "why it fits this developer now", "suggestedGoal": "concrete measurable goal for next month" } ]  (2-3 items)
                }
                """;

            var evidence = new
            {
                developer = new { current.DisplayName, current.Team },
                period = current.PeriodLabel,
                metrics = new
                {
                    current.ShippedPrCount, current.ComplexPrCount, current.CompletedTaskCount,
                    OnTimeTaskRatePercent = Math.Round(current.OnTimeTaskRate), current.AvgPrLines, current.ReviewsGivenCount,
                    current.CriticalIssuesCount, current.WarningIssuesCount
                },
                pullRequests = periodPrs.Take(25).Select(p => new { p.Title, p.State, p.ComplexityTag, Lines = p.Additions + p.Deletions, p.ChangedFilesCount }),
                aiFindings = periodReviews.SelectMany(r => ReviewJson.ReadList<AiFinding>(r.FindingsJson))
                    .Where(f => f.Severity != "Suggestion").Take(40).Select(f => new { f.Severity, f.Category, f.Title }),
                completedTasks = current.CompletedTaskTitles.Take(25),
                previousMonth = previousBrief is null ? null : new
                {
                    previousBrief.PeriodLabel, previousBrief.CriticalIssuesCount, previousBrief.WarningIssuesCount, previousBrief.OnTimeTaskRate,
                    previousBrief.ComplexPrCount, previousBrief.ReviewsGivenCount,
                    RecurringPatterns = ReviewJson.ReadList<string>(previousBrief.RecurringPatternsJson),
                    Topics = ReviewJson.ReadList<string>(previousBrief.TopicsObservedJson)
                },
                computedHints = baseline
            };

            var json = await CallJsonAsync(settings, system, JsonSerializer.Serialize(evidence), cancellationToken);
            var root = JsonNode.Parse(json) as JsonObject ?? throw new InvalidOperationException("AI returned a non-object JSON response.");

            var plan = new List<StudyPlanItem>();
            if (root["nextMonthStudyPlan"] is JsonArray planArray)
            {
                foreach (var node in planArray.OfType<JsonObject>())
                {
                    var topic = Get(node, "topic");
                    if (!string.IsNullOrWhiteSpace(topic))
                    {
                        plan.Add(new StudyPlanItem(Truncate(topic, 120), Truncate(Get(node, "why"), 600), Truncate(Get(node, "suggestedGoal"), 600)));
                    }
                }
            }

            List<string> Or(string key, IReadOnlyList<string> fallback, int max)
            {
                var values = Strings(root[key]).Select(s => Truncate(s, 400)).Take(max).ToList();
                return values.Count > 0 ? values : fallback.ToList();
            }

            var topics = Strings(root["topicsObserved"]).Union(baseline.TopicsObserved).Distinct(StringComparer.OrdinalIgnoreCase).Take(10).ToList();
            var breadth = Get(root, "breadthSummary");
            var narrative = Get(root, "narrative");

            return new GrowthInsights(
                Or("strengths", baseline.Strengths, 6),
                Or("recurringPatterns", baseline.RecurringPatterns, 6),
                Or("resolvedFromPrevPeriod", baseline.ResolvedFromPrevPeriod, 6),
                Or("coachingActions", baseline.CoachingActions, 3),
                string.IsNullOrWhiteSpace(narrative) ? baseline.Narrative : Truncate(narrative, 2000),
                topics,
                string.IsNullOrWhiteSpace(breadth) ? baseline.BreadthSummary : Truncate(breadth, 200),
                plan.Count >= 2 ? plan.Take(3).ToList() : baseline.NextMonthStudyPlan);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "AI growth brief failed for {User}; using deterministic brief", current.UserId);
            return baseline;
        }
    }

    public static GrowthInsights BuildDeterministicInsights(
        DeveloperMetricsSnapshot m,
        DeveloperGrowthBrief? previous,
        IReadOnlyList<AiPrReviewResult> periodReviews,
        IReadOnlyList<PullRequestRecord> periodPrs)
    {
        var findings = periodReviews
            .SelectMany(r => ReviewJson.ReadList<AiFinding>(r.FindingsJson).Select(f => (r.PullRequestId, Finding: f)))
            .ToList();

        // ---- topics & breadth
        var topics = periodReviews
            .SelectMany(r => ReviewJson.ReadList<string>(r.TopicsJson))
            .Concat(TechTopics.Detect([], string.Join("\n", periodPrs.Select(p => p.Title).Concat(m.CompletedTaskTitles))))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var previousTopics = previous is null ? [] : ReviewJson.ReadList<string>(previous.TopicsObservedJson);
        var breadth = TechTopics.DescribeBreadth(topics, previousTopics);

        // ---- recurring patterns: same category flagged (Critical/Warning) in 2+ different PRs
        var recurringCategories = findings
            .Where(x => x.Finding.Severity is "Critical" or "Warning")
            .GroupBy(x => x.Finding.Category)
            .Where(g => g.Select(x => x.PullRequestId).Distinct().Count() >= 2)
            .OrderByDescending(g => g.Count())
            .ToList();
        var recurring = recurringCategories
            .Select(g => $"{g.Key}: {g.Count()} findings across {g.Select(x => x.PullRequestId).Distinct().Count()} PRs (e.g. \"{g.First().Finding.Title}\")")
            .ToList();
        var repeatedTitles = findings
            .Where(x => x.Finding.Severity != "Suggestion")
            .GroupBy(x => x.Finding.Title, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Select(x => x.PullRequestId).Distinct().Count() >= 3 && recurringCategories.All(c => c.Key != g.First().Finding.Category))
            .Select(g => $"{g.First().Finding.Category}: \"{g.Key}\" repeated in {g.Select(x => x.PullRequestId).Distinct().Count()} PRs");
        recurring.AddRange(repeatedTitles);
        if (m.AvgPrLines > 600 && periodPrs.Count >= 2)
        {
            recurring.Add($"PR size: average PR is ~{m.AvgPrLines} changed lines, which makes reviews slow and risky");
        }

        if (m.CompletedTaskCount >= 3 && m.OnTimeTaskRate < 60)
        {
            recurring.Add($"Delivery: only {m.OnTimeTaskRate:0}% of completed tasks met their due date");
        }

        // ---- resolved since last month (learning curve)
        var resolved = new List<string>();
        if (previous is not null)
        {
            var currentKeys = recurring.Select(PatternKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var pattern in ReviewJson.ReadList<string>(previous.RecurringPatternsJson))
            {
                var key = PatternKey(pattern);
                if (!string.IsNullOrWhiteSpace(key) && !currentKeys.Contains(key))
                {
                    resolved.Add($"{key} issues no longer recurring (was: {Truncate(pattern, 120)})");
                }
            }

            if (previous.CriticalIssuesCount > m.CriticalIssuesCount)
            {
                resolved.Add($"Critical findings dropped from {previous.CriticalIssuesCount} to {m.CriticalIssuesCount}");
            }

            if (previous.WarningIssuesCount > m.WarningIssuesCount && m.ShippedPrCount > 0)
            {
                resolved.Add($"Warning findings dropped from {previous.WarningIssuesCount} to {m.WarningIssuesCount}");
            }

            if (previous.CompletedTaskCount > 0 && previous.OnTimeTaskRate + 10 <= m.OnTimeTaskRate && m.CompletedTaskCount > 0)
            {
                resolved.Add($"On-time delivery improved from {previous.OnTimeTaskRate:0}% to {m.OnTimeTaskRate:0}%");
            }

            if (previous.AvgPrLines > 600 && m.AvgPrLines > 0 && m.AvgPrLines <= 400)
            {
                resolved.Add($"PRs became smaller and easier to review (~{previous.AvgPrLines} → ~{m.AvgPrLines} lines)");
            }
        }

        // ---- strengths
        var strengths = new List<string>();
        if (m.ComplexPrCount > 0)
        {
            strengths.Add($"Delivered {m.ComplexPrCount} complex PR(s) out of {m.ShippedPrCount} shipped");
        }
        else if (m.ShippedPrCount > 0)
        {
            strengths.Add($"Shipped {m.ShippedPrCount} merged PR(s) this month");
        }

        if (m.CompletedTaskCount > 0 && m.OnTimeTaskRate >= 80)
        {
            strengths.Add($"Reliable delivery: {m.OnTimeTaskRate:0}% of {m.CompletedTaskCount} completed task(s) were on time");
        }

        if (periodReviews.Count > 0 && m.CriticalIssuesCount == 0)
        {
            strengths.Add("No critical issues flagged in first-pass reviews of their PRs");
        }

        if (m.ReviewsGivenCount >= 3)
        {
            strengths.Add($"Active reviewer: gave {m.ReviewsGivenCount} reviews on teammates' PRs");
        }

        if (m.AvgPrLines is > 0 and <= 300 && periodPrs.Count >= 2)
        {
            strengths.Add($"Keeps PRs small and reviewable (~{m.AvgPrLines} lines on average)");
        }

        if (topics.Count >= 3)
        {
            strengths.Add($"Worked across {topics.Count} tech areas: {string.Join(", ", topics.Take(5))}");
        }

        if (strengths.Count == 0)
        {
            strengths.Add("Not enough tracked activity this month to identify strengths yet — link the GitHub username and assign tasks to build the picture.");
        }

        // ---- coaching actions for the TeamLead
        var coaching = new List<string>();
        foreach (var group in recurringCategories.Take(1))
        {
            coaching.Add($"In the next 1-on-1, walk through 2 of their recent PRs together focusing on {group.Key.ToLowerInvariant()} issues, and agree on one personal pre-PR checklist item to stop the repeat.");
        }

        if (m.AvgPrLines > 400)
        {
            coaching.Add("Pair with them on slicing the next feature into 2–3 small stacked PRs (< 400 lines each) before they start coding.");
        }

        if (m.CompletedTaskCount >= 2 && m.OnTimeTaskRate < 70)
        {
            coaching.Add("Break their next tasks into ≤ 2-day subtasks with due dates and do a short mid-week check-in to unblock early.");
        }

        if (m.ReviewsGivenCount < 2)
        {
            coaching.Add("Assign them as reviewer on 2–3 teammates' PRs per week to grow codebase knowledge and review skills.");
        }

        if (m.ComplexPrCount == 0 && m.ShippedPrCount >= 3)
        {
            coaching.Add("Give them one moderately complex feature next month and ask for a short design note (approach, risks, tests) before coding.");
        }

        if (coaching.Count < 2)
        {
            var area = topics.FirstOrDefault() ?? "their strongest area";
            coaching.Add($"Ask them to lead a 15-minute knowledge-share on {area} to consolidate what they learned this month.");
        }

        if (coaching.Count < 2)
        {
            coaching.Add("Agree on one stretch goal for next month and review progress in the next 1-on-1.");
        }

        // ---- study plan
        var plan = BuildStudyPlan(m, topics, recurringCategories.Select(g => g.Key).ToList(), findings.Select(x => x.Finding).ToList());

        // ---- narrative (no grade)
        var narrative = new StringBuilder();
        narrative.Append($"In {m.PeriodLabel}, {m.DisplayName} shipped {m.ShippedPrCount} PR(s) ({m.ComplexPrCount} complex) and completed {m.CompletedTaskCount} task(s)");
        narrative.Append(m.CompletedTaskCount > 0 ? $" with {m.OnTimeTaskRate:0}% on time. " : ". ");
        narrative.Append($"They gave {m.ReviewsGivenCount} review(s) to teammates. ");
        if (topics.Count > 0)
        {
            narrative.Append($"Tech breadth: {breadth.ToLowerInvariant()} ({string.Join(", ", topics.Take(4))}). ");
        }

        if (previous is not null)
        {
            narrative.Append($"Compared with {previous.PeriodLabel}, critical findings went {previous.CriticalIssuesCount} → {m.CriticalIssuesCount} and warnings {previous.WarningIssuesCount} → {m.WarningIssuesCount}. ");
        }

        narrative.Append(recurring.Count > 0
            ? $"Main focus for coaching: {PatternKey(recurring[0]).ToLowerInvariant()}."
            : "No recurring issue patterns were detected this month.");

        return new GrowthInsights(strengths, recurring, resolved, coaching.Take(3).ToList(), narrative.ToString(), topics, breadth, plan);
    }

    private static List<StudyPlanItem> BuildStudyPlan(DeveloperMetricsSnapshot m, List<string> topics, List<string> recurringCategories, List<AiFinding> findings)
    {
        var plan = new List<StudyPlanItem>();
        var has = (string t) => topics.Contains(t, StringComparer.OrdinalIgnoreCase);
        var isFrontend = string.Equals(m.Team, DevTeams.Frontend, StringComparison.OrdinalIgnoreCase)
            || (topics.Any(t => TechTopics.FrontendTopics.Contains(t)) && !topics.Any(t => TechTopics.BackendTopics.Contains(t)));

        if (recurringCategories.Contains("Security") || findings.Any(f => f is { Severity: "Critical", Category: "Security" }))
        {
            plan.Add(new StudyPlanItem("Secure Coding & Secrets Management",
                "Security findings showed up in their PRs this month (secrets, injection or unsafe rendering).",
                "Read the OWASP Top 10 for their stack, move all secrets to configuration/user-secrets, and ship 2 PRs with zero security findings."));
        }

        if (!isFrontend && (recurringCategories.Contains("Performance") || (has(TechTopics.EfSql) && !has(TechTopics.Performance))))
        {
            plan.Add(new StudyPlanItem("EF Core Performance & Indexing",
                recurringCategories.Contains("Performance")
                    ? "Performance issues (N+1 queries / blocking calls) repeated across their PRs."
                    : "They work with EF Core/SQL regularly but haven't touched query performance yet.",
                "Profile one real slow query with SQL logging/execution plan, fix it with projection/AsNoTracking/an index, and present the before/after."));
        }

        if (!has(TechTopics.Testing))
        {
            plan.Add(new StudyPlanItem(isFrontend ? "Automated UI & Component Testing" : "Automated Testing (xUnit / Integration Tests)",
                "None of their changes this month included automated tests, so regressions depend on manual checks.",
                isFrontend
                    ? "Add component/unit tests for 2 UI features they build next month and one end-to-end happy-path test."
                    : "Add xUnit tests to 2 PRs and write one WebApplicationFactory integration test for an API endpoint."));
        }

        if (recurringCategories.Contains("Architecture") || m.AvgPrLines > 600)
        {
            plan.Add(new StudyPlanItem("Clean Architecture & PR Slicing",
                "Their PRs are large or flagged for architecture/layering issues.",
                "Study vertical-slice / clean-architecture boundaries and split every feature next month into PRs under 400 lines."));
        }

        if (!has(TechTopics.DevOps))
        {
            plan.Add(new StudyPlanItem("Docker & CI/CD",
                "They haven't worked on build/deploy pipelines yet — a key skill beyond writing features.",
                "Containerize one service locally with Docker and add a GitHub Actions workflow that builds and runs tests on every PR."));
        }

        if (!isFrontend && !topics.Any(t => TechTopics.FrontendTopics.Contains(t)))
        {
            plan.Add(new StudyPlanItem("Frontend State / TypeScript",
                "Their work is backend-only; understanding how the UI consumes their APIs makes them a stronger full-stack teammate.",
                "Pair with a frontend teammate on one feature and build a small typed client/component that calls an endpoint they wrote."));
        }

        if (isFrontend && !topics.Any(t => TechTopics.BackendTopics.Contains(t)))
        {
            plan.Add(new StudyPlanItem("API Design & ASP.NET Core Basics",
                "Their work is UI-only; knowing how the backend APIs are built helps them design better data flows.",
                "Build one small ASP.NET Core endpoint end-to-end (DTO, validation, EF Core query) with a backend teammate's review."));
        }

        if (m.ComplexPrCount == 0 || !has(TechTopics.Performance))
        {
            plan.Add(new StudyPlanItem("System Design / Caching",
                "They haven't yet owned a complex, performance-sensitive change.",
                "Write a 1-page design note for a caching or background-processing improvement and implement it behind a small PR."));
        }

        return plan.DistinctBy(p => p.Topic).Take(3).ToList();
    }

    private static string PatternKey(string pattern)
    {
        var index = pattern.IndexOf(':');
        return index > 0 ? pattern[..index].Trim() : Truncate(pattern, 40);
    }

    // ------------------------------------------------------------------ provider plumbing

    private async Task<string> CallJsonAsync(ReviewSettings settings, string system, string user, CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient(HttpClientName);
        var key = settings.AiApiKey!.Trim();
        var model = string.IsNullOrWhiteSpace(settings.AiModel) ? "gpt-4.1-mini" : settings.AiModel.Trim();
        HttpRequestMessage request;

        if (string.Equals(settings.AiProvider, ReviewAiProviders.Gemini, StringComparison.OrdinalIgnoreCase))
        {
            var body = new JsonObject
            {
                ["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = system }) },
                ["contents"] = new JsonArray(new JsonObject
                {
                    ["role"] = "user",
                    ["parts"] = new JsonArray(new JsonObject { ["text"] = user })
                }),
                ["generationConfig"] = new JsonObject { ["responseMimeType"] = "application/json", ["temperature"] = 0.2 }
            };
            request = new HttpRequestMessage(HttpMethod.Post,
                $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:generateContent")
            {
                Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
            };
            // Key sent as a header (equivalent to ?key=) so it never appears in request-URL logs.
            request.Headers.Add("x-goog-api-key", key);
        }
        else
        {
            var body = new JsonObject
            {
                ["model"] = model,
                ["temperature"] = 0.2,
                ["response_format"] = new JsonObject { ["type"] = "json_object" },
                ["messages"] = new JsonArray(
                    new JsonObject { ["role"] = "system", ["content"] = system },
                    new JsonObject { ["role"] = "user", ["content"] = user })
            };
            request = new HttpRequestMessage(HttpMethod.Post, "https://api.openai.com/v1/chat/completions")
            {
                Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }

        using (request)
        using (var response = await client.SendAsync(request, cancellationToken))
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException(((int)response.StatusCode) switch
                {
                    401 or 403 => "the API key was rejected",
                    404 => $"model '{model}' was not found",
                    429 => "rate limit or quota exceeded",
                    _ => $"HTTP {(int)response.StatusCode}"
                });
            }

            using var doc = JsonDocument.Parse(text);
            string? content;
            if (string.Equals(settings.AiProvider, ReviewAiProviders.Gemini, StringComparison.OrdinalIgnoreCase))
            {
                content = doc.RootElement.GetProperty("candidates")[0].GetProperty("content").GetProperty("parts")[0].GetProperty("text").GetString();
            }
            else
            {
                content = doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();
            }

            return StripFences(content ?? "{}");
        }
    }

    private static string StripFences(string content)
    {
        var trimmed = content.Trim();
        if (trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            var start = trimmed.IndexOf('{');
            var end = trimmed.LastIndexOf('}');
            if (start >= 0 && end > start)
            {
                return trimmed[start..(end + 1)];
            }
        }

        return trimmed;
    }

    private static string ShortError(Exception ex) => ex switch
    {
        InvalidOperationException => ex.Message,
        HttpRequestException => "provider unreachable",
        TaskCanceledException => "timed out",
        JsonException => "invalid JSON response",
        _ => "unexpected error"
    };

    private static IEnumerable<AiFinding> SortFindings(IEnumerable<AiFinding> findings) =>
        findings.OrderBy(f => Array.IndexOf(Severities, f.Severity)).ThenBy(f => f.File);

    private static string Get(JsonObject node, string name) =>
        node[name] is JsonValue value && value.TryGetValue<string>(out var s) ? s.Trim() : "";

    private static string Pick(string value, string[] allowed, string fallback) =>
        allowed.FirstOrDefault(a => string.Equals(a, value, StringComparison.OrdinalIgnoreCase)) ?? fallback;

    private static List<string> Strings(JsonNode? node) =>
        node is JsonArray array
            ? array.Select(n => n is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : "").Where(s => s.Length > 0).ToList()
            : [];

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}
