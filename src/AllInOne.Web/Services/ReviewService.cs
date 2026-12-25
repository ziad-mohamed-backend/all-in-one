using AllInOne.Application.Chat;
using AllInOne.Domain;
using AllInOne.Web.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace AllInOne.Web.Services;

/// <summary>
/// Code review workflow (settings, repos, PR queue, human decisions, AI first-pass) and the
/// monthly developer growth briefs that form each developer's learning curve.
/// </summary>
public sealed class ReviewService(
    ApplicationDbContext db,
    UserManager<ApplicationUser> userManager,
    GitHubPrService github,
    AiCodeReviewService ai,
    IChatService chat,
    ReviewNotifier notifier,
    StagingQaQueue stagingQa,
    ILogger<ReviewService> logger)
{
    // ------------------------------------------------------------------ settings

    public async Task<ReviewSettings> GetSettingsEntityAsync(CancellationToken cancellationToken = default)
    {
        var settings = await db.ReviewSettings.FirstOrDefaultAsync(s => s.Id == ReviewSettings.SingletonId, cancellationToken);
        if (settings is null)
        {
            settings = new ReviewSettings { Id = ReviewSettings.SingletonId, UpdatedAtUtc = DateTime.UtcNow };
            db.ReviewSettings.Add(settings);
            await db.SaveChangesAsync(cancellationToken);
        }

        return settings;
    }

    public async Task<ReviewSettingsView> GetSettingsAsync(CancellationToken cancellationToken = default)
    {
        var s = await GetSettingsEntityAsync(cancellationToken);
        return new ReviewSettingsView(
            !string.IsNullOrWhiteSpace(s.GitHubToken), Mask(s.GitHubToken),
            s.AiProvider, s.AiModel,
            !string.IsNullOrWhiteSpace(s.AiApiKey), Mask(s.AiApiKey),
            s.UpdatedAtUtc,
            !string.IsNullOrWhiteSpace(s.WebhookSecret), Mask(s.WebhookSecret),
            s.StagingBaseUrl,
            string.IsNullOrWhiteSpace(s.StagingLoginPath) ? "/login" : s.StagingLoginPath,
            s.StagingTestEmail,
            !string.IsNullOrWhiteSpace(s.StagingTestPassword), Mask(s.StagingTestPassword),
            !string.IsNullOrWhiteSpace(s.StagingShopifyWebhookSecret), Mask(s.StagingShopifyWebhookSecret),
            s.StagingQaAutoOnMerge,
            s.StagingQaAutoOnApprove);
    }

    public async Task<ReviewOperationResult> SaveSettingsAsync(ReviewSettingsInput input, bool canManage, CancellationToken cancellationToken = default)
    {
        if (!canManage)
        {
            return ReviewOperationResult.Fail("Only the Owner or a TeamLead can change review settings.");
        }

        var provider = ReviewAiProviders.All.FirstOrDefault(p => string.Equals(p, input.AiProvider?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (provider is null)
        {
            return ReviewOperationResult.Fail("Choose OpenAI or Gemini as the AI provider.");
        }

        var model = input.AiModel?.Trim() ?? "";
        if (model.Length is 0 or > 100)
        {
            return ReviewOperationResult.Fail("Enter a model name (e.g. gpt-4.1-mini or gemini-2.5-flash).");
        }

        var s = await GetSettingsEntityAsync(cancellationToken);
        s.AiProvider = provider;
        s.AiModel = model;

        // Blank secret inputs keep the stored secret; explicit "clear" removes it.
        if (input.ClearGitHubToken)
        {
            s.GitHubToken = null;
        }
        else if (!string.IsNullOrWhiteSpace(input.GitHubToken))
        {
            s.GitHubToken = input.GitHubToken.Trim();
        }

        if (input.ClearAiApiKey)
        {
            s.AiApiKey = null;
        }
        else if (!string.IsNullOrWhiteSpace(input.AiApiKey))
        {
            s.AiApiKey = input.AiApiKey.Trim();
        }

        if (input.ClearWebhookSecret)
        {
            s.WebhookSecret = null;
        }
        else if (!string.IsNullOrWhiteSpace(input.WebhookSecret))
        {
            var secret = input.WebhookSecret.Trim();
            if (secret.Length > 500)
            {
                return ReviewOperationResult.Fail("The webhook secret is too long (max 500 characters).");
            }

            s.WebhookSecret = secret;
        }

        if (!string.IsNullOrWhiteSpace(input.StagingBaseUrl))
        {
            if (!StagingQaService.TryNormalizeBaseUrl(input.StagingBaseUrl, out var stagingUrl))
            {
                return ReviewOperationResult.Fail("Staging Base URL must be an http or https URL, e.g. https://staging.expertex.ai.");
            }

            s.StagingBaseUrl = stagingUrl;
        }
        else
        {
            s.StagingBaseUrl = null;
        }

        var loginPath = string.IsNullOrWhiteSpace(input.StagingLoginPath) ? "/login" : input.StagingLoginPath.Trim();
        if (loginPath.Length > 200)
        {
            return ReviewOperationResult.Fail("Login path is too long (max 200 characters).");
        }

        s.StagingLoginPath = loginPath.StartsWith('/') ? loginPath : "/" + loginPath;
        s.StagingTestEmail = string.IsNullOrWhiteSpace(input.StagingTestEmail) ? null : input.StagingTestEmail.Trim();

        if (input.ClearStagingTestPassword)
        {
            s.StagingTestPassword = null;
        }
        else if (!string.IsNullOrWhiteSpace(input.StagingTestPassword))
        {
            s.StagingTestPassword = input.StagingTestPassword;
        }

        if (input.ClearStagingShopifyWebhookSecret)
        {
            s.StagingShopifyWebhookSecret = null;
        }
        else if (!string.IsNullOrWhiteSpace(input.StagingShopifyWebhookSecret))
        {
            var shopifySecret = input.StagingShopifyWebhookSecret.Trim();
            if (shopifySecret.Length > 500)
            {
                return ReviewOperationResult.Fail("The Shopify webhook secret is too long (max 500 characters).");
            }

            s.StagingShopifyWebhookSecret = shopifySecret;
        }

        s.StagingQaAutoOnMerge = input.StagingQaAutoOnMerge;
        s.StagingQaAutoOnApprove = input.StagingQaAutoOnApprove;

        s.UpdatedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        return ReviewOperationResult.Success("Settings saved.");
    }

    private static string Mask(string? secret)
    {
        if (string.IsNullOrWhiteSpace(secret))
        {
            return "Not configured";
        }

        var value = secret.Trim();
        return value.Length <= 8 ? "••••••••" : $"{value[..4]}••••••••{value[^4..]}";
    }

    // ------------------------------------------------------------------ repositories

    public async Task<IReadOnlyList<ReviewRepositoryView>> GetRepositoriesAsync(CancellationToken cancellationToken = default)
    {
        var openCounts = await db.PullRequests.AsNoTracking()
            .Where(p => p.State == PrStates.Open)
            .GroupBy(p => p.RepositoryId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, cancellationToken);

        return (await db.ReviewRepositories.AsNoTracking().OrderBy(r => r.Team).ThenBy(r => r.Owner).ThenBy(r => r.Name).ToListAsync(cancellationToken))
            .Select(r => new ReviewRepositoryView(r.Id, r.Owner, r.Name, r.Team, r.DefaultBranch, r.ReviewGuidelines, r.IsActive, r.LastSyncedAtUtc, openCounts.GetValueOrDefault(r.Id)))
            .ToList();
    }

    public async Task<ReviewOperationResult> AddRepositoryAsync(ReviewRepositoryInput input, bool canManage, CancellationToken cancellationToken = default)
    {
        if (!canManage)
        {
            return ReviewOperationResult.Fail("Only the Owner or a TeamLead can add repositories.");
        }

        var (owner, name) = ParseRepo(input.Owner, input.Name);
        if (owner.Length == 0 || name.Length == 0)
        {
            return ReviewOperationResult.Fail("Enter the GitHub owner and repository name (e.g. ziad-mohamed-backend / all-in-one).");
        }

        var team = DevTeams.Normalize(input.Team);
        if (team is null)
        {
            return ReviewOperationResult.Fail("Choose the Backend or Frontend team for this repository.");
        }

        if (await db.ReviewRepositories.AnyAsync(r => r.Owner == owner && r.Name == name, cancellationToken))
        {
            return ReviewOperationResult.Fail($"{owner}/{name} is already tracked.");
        }

        db.ReviewRepositories.Add(new ReviewRepository
        {
            Owner = owner,
            Name = name,
            Team = team,
            DefaultBranch = string.IsNullOrWhiteSpace(input.DefaultBranch) ? "main" : input.DefaultBranch.Trim(),
            ReviewGuidelines = string.IsNullOrWhiteSpace(input.ReviewGuidelines) ? null : input.ReviewGuidelines.Trim(),
            IsActive = true,
            CreatedAtUtc = DateTime.UtcNow
        });
        await db.SaveChangesAsync(cancellationToken);
        notifier.NotifyChanged();
        return ReviewOperationResult.Success($"Added {owner}/{name}. Click Sync to pull its pull requests.");
    }

    public async Task<ReviewOperationResult> UpdateRepositoryAsync(int id, ReviewRepositoryInput input, bool canManage, CancellationToken cancellationToken = default)
    {
        if (!canManage)
        {
            return ReviewOperationResult.Fail("Only the Owner or a TeamLead can edit repositories.");
        }

        var repo = await db.ReviewRepositories.FirstOrDefaultAsync(r => r.Id == id, cancellationToken);
        var team = DevTeams.Normalize(input.Team);
        if (repo is null || team is null)
        {
            return ReviewOperationResult.Fail("Repository not found or team invalid.");
        }

        repo.Team = team;
        repo.DefaultBranch = string.IsNullOrWhiteSpace(input.DefaultBranch) ? "main" : input.DefaultBranch.Trim();
        repo.ReviewGuidelines = string.IsNullOrWhiteSpace(input.ReviewGuidelines) ? null : input.ReviewGuidelines.Trim();
        await db.SaveChangesAsync(cancellationToken);
        notifier.NotifyChanged();
        return ReviewOperationResult.Success($"Updated {repo.FullName}.");
    }

    public async Task<ReviewOperationResult> SetRepositoryActiveAsync(int id, bool isActive, bool canManage, CancellationToken cancellationToken = default)
    {
        if (!canManage)
        {
            return ReviewOperationResult.Fail("Only the Owner or a TeamLead can change repositories.");
        }

        var repo = await db.ReviewRepositories.FirstOrDefaultAsync(r => r.Id == id, cancellationToken);
        if (repo is null)
        {
            return ReviewOperationResult.Fail("Repository not found.");
        }

        repo.IsActive = isActive;
        await db.SaveChangesAsync(cancellationToken);
        notifier.NotifyChanged();
        return ReviewOperationResult.Success($"{repo.FullName} is now {(isActive ? "active" : "paused")}.");
    }

    public async Task<ReviewOperationResult> DeleteRepositoryAsync(int id, bool canManage, CancellationToken cancellationToken = default)
    {
        if (!canManage)
        {
            return ReviewOperationResult.Fail("Only the Owner or a TeamLead can delete repositories.");
        }

        var repo = await db.ReviewRepositories.FirstOrDefaultAsync(r => r.Id == id, cancellationToken);
        if (repo is null)
        {
            return ReviewOperationResult.Fail("Repository not found.");
        }

        db.ReviewRepositories.Remove(repo);
        await db.SaveChangesAsync(cancellationToken);
        notifier.NotifyChanged();
        return ReviewOperationResult.Success($"Removed {repo.FullName} and its tracked pull requests.");
    }

    private static (string Owner, string Name) ParseRepo(string? owner, string? name)
    {
        owner = (owner ?? "").Trim().Trim('/');
        name = (name ?? "").Trim().Trim('/');
        if (owner.Contains("github.com", StringComparison.OrdinalIgnoreCase) || (name.Length == 0 && owner.Contains('/')))
        {
            var parts = owner.Replace("https://", "").Replace("http://", "").Replace("github.com/", "", StringComparison.OrdinalIgnoreCase)
                .Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                return (parts[0], parts[1].EndsWith(".git") ? parts[1][..^4] : parts[1]);
            }
        }

        if (name.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^4];
        }

        return (owner, name);
    }

    // ------------------------------------------------------------------ sync

    public async Task<ReviewOperationResult> SyncAllReposAsync(CancellationToken cancellationToken = default)
    {
        var repos = await db.ReviewRepositories.Where(r => r.IsActive).ToListAsync(cancellationToken);
        if (repos.Count == 0)
        {
            return ReviewOperationResult.Fail("No active repositories yet. Add one in the Setup tab.");
        }

        var settings = await GetSettingsEntityAsync(cancellationToken);
        var created = 0;
        var updated = 0;
        var errors = new List<string>();
        foreach (var repo in repos)
        {
            var result = await github.SyncRepositoryAsync(repo, settings.GitHubToken, cancellationToken);
            created += result.Created;
            updated += result.Updated;
            if (result.Error is not null)
            {
                errors.Add($"{repo.FullName}: {result.Error}");
            }
        }

        notifier.NotifyChanged();
        var summary = $"Synced {repos.Count - errors.Count}/{repos.Count} repo(s): {created} new, {updated} updated PR(s).";
        return errors.Count == 0
            ? ReviewOperationResult.Success(summary)
            : ReviewOperationResult.Fail($"{summary} {string.Join(" ", errors)}");
    }

    public async Task<ReviewOperationResult> SyncRepoAsync(int repositoryId, CancellationToken cancellationToken = default)
    {
        var repo = await db.ReviewRepositories.FirstOrDefaultAsync(r => r.Id == repositoryId, cancellationToken);
        if (repo is null)
        {
            return ReviewOperationResult.Fail("Repository not found.");
        }

        var settings = await GetSettingsEntityAsync(cancellationToken);
        var result = await github.SyncRepositoryAsync(repo, settings.GitHubToken, cancellationToken);
        notifier.NotifyChanged();
        return result.Ok
            ? ReviewOperationResult.Success($"{repo.FullName}: {result.Created} new, {result.Updated} updated PR(s).")
            : ReviewOperationResult.Fail($"{repo.FullName}: {result.Error}");
    }

    // ------------------------------------------------------------------ people

    public async Task<IReadOnlyList<ReviewPersonView>> GetPeopleAsync(CancellationToken cancellationToken = default)
    {
        var users = await db.Users.AsNoTracking().OrderBy(u => u.DisplayName).ToListAsync(cancellationToken);
        var roleRows = await (from ur in db.UserRoles
                              join r in db.Roles on ur.RoleId equals r.Id
                              select new { ur.UserId, r.Name }).ToListAsync(cancellationToken);
        var roles = roleRows.GroupBy(x => x.UserId).ToDictionary(g => g.Key, g => g.First().Name ?? AppRoles.Developer);
        return users
            .Select(u => new ReviewPersonView(u.Id, DisplayName(u), u.Email ?? "", u.Team, u.GitHubUsername, roles.GetValueOrDefault(u.Id) ?? AppRoles.Developer))
            .ToList();
    }

    private static string DisplayName(ApplicationUser user) =>
        string.IsNullOrWhiteSpace(user.DisplayName) ? user.Email ?? user.UserName ?? "Unknown" : user.DisplayName;

    // ------------------------------------------------------------------ PR queue

    public async Task<IReadOnlyList<PrListItem>> GetPullRequestsAsync(bool includeClosed = true, CancellationToken cancellationToken = default)
    {
        var query = db.PullRequests.AsNoTracking().Include(p => p.Repository).Where(p => p.Repository!.IsActive);
        if (!includeClosed)
        {
            query = query.Where(p => p.State == PrStates.Open);
        }

        var prs = await query.OrderByDescending(p => p.UpdatedAtUtc).Take(500).ToListAsync(cancellationToken);
        return await MapAsync(prs, cancellationToken);
    }

    public async Task<HomeReviewSummary> GetHomeSummaryAsync(string userId, CancellationToken cancellationToken = default)
    {
        var open = await db.PullRequests.AsNoTracking().Include(p => p.Repository)
            .Where(p => p.Repository!.IsActive && p.State == PrStates.Open && p.ReviewStatus == PrReviewStatus.NeedsReview)
            .OrderByDescending(p => p.AssignedReviewerId == userId)
            .ThenBy(p => p.CreatedAtUtc)
            .Take(50)
            .ToListAsync(cancellationToken);
        var items = await MapAsync(open, cancellationToken);
        return new HomeReviewSummary(items.Count, items.Count(i => i.AssignedReviewerId == userId), items.Take(3).ToList());
    }

    private async Task<List<PrListItem>> MapAsync(List<PullRequestRecord> prs, CancellationToken cancellationToken)
    {
        var ids = prs.Select(p => p.Id).ToList();
        var userIds = prs.SelectMany(p => new[] { p.AuthorUserId, p.AssignedReviewerId }).Where(x => x is not null).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, DisplayName, cancellationToken);
        var latestAi = (await db.AiPrReviewResults.AsNoTracking()
                .Where(r => ids.Contains(r.PullRequestId))
                .Select(r => new { r.PullRequestId, r.CreatedAtUtc, r.CriticalCount, r.WarningCount })
                .ToListAsync(cancellationToken))
            .GroupBy(r => r.PullRequestId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.CreatedAtUtc).First());

        return prs.Select(p =>
        {
            latestAi.TryGetValue(p.Id, out var aiRow);
            return new PrListItem(
                p.Id, p.RepositoryId, p.Repository?.FullName ?? "", p.Repository?.Team ?? "", p.PrNumber, p.Title, p.HtmlUrl, p.State,
                p.AuthorGitHubLogin, p.AuthorUserId, p.AuthorUserId is null ? null : names.GetValueOrDefault(p.AuthorUserId),
                p.AssignedReviewerId, p.AssignedReviewerId is null ? null : names.GetValueOrDefault(p.AssignedReviewerId),
                p.ChangedFilesCount, p.Additions, p.Deletions, p.ComplexityTag, p.ReviewStatus,
                aiRow?.CriticalCount, aiRow?.WarningCount, p.UpdatedAtUtc, p.AnnouncementMessageId);
        }).ToList();
    }

    public async Task<PrDetailView?> GetPullRequestDetailAsync(int prId, CancellationToken cancellationToken = default)
    {
        var pr = await db.PullRequests.AsNoTracking().Include(p => p.Repository).FirstOrDefaultAsync(p => p.Id == prId, cancellationToken);
        if (pr is null)
        {
            return null;
        }

        var item = (await MapAsync([pr], cancellationToken))[0];
        var aiRow = await db.AiPrReviewResults.AsNoTracking()
            .Where(r => r.PullRequestId == prId)
            .OrderByDescending(r => r.CreatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);
        var actions = await db.PullRequestReviewActions.AsNoTracking()
            .Where(a => a.PullRequestId == prId)
            .OrderBy(a => a.CreatedAtUtc)
            .ToListAsync(cancellationToken);
        var reviewerIds = actions.Select(a => a.ReviewerUserId).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => reviewerIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, DisplayName, cancellationToken);

        return new PrDetailView(
            item,
            pr.Description,
            pr.HeadSha,
            aiRow is null ? null : ToView(aiRow),
            actions.Select(a => new ReviewActionView(a.Id, a.ReviewerUserId, names.GetValueOrDefault(a.ReviewerUserId) ?? "Unknown", a.Decision, a.Comment, a.CreatedAtUtc)).ToList());
    }

    private static AiReviewView ToView(AiPrReviewResult r) => new(
        r.Id, r.HeadSha, r.Provider, r.Model, r.Summary, r.ComplexityTag,
        ReviewJson.ReadList<AiFinding>(r.FindingsJson),
        ReviewJson.ReadList<string>(r.QuestionsForAuthorJson),
        ReviewJson.ReadList<string>(r.TopicsJson),
        r.CriticalCount, r.WarningCount, r.SuggestionCount, r.CreatedAtUtc);

    public async Task<(IReadOnlyList<GitHubPrFileDto> Files, string? Error)> GetPullRequestDiffAsync(int prId, CancellationToken cancellationToken = default)
    {
        var pr = await db.PullRequests.AsNoTracking().Include(p => p.Repository).FirstOrDefaultAsync(p => p.Id == prId, cancellationToken);
        if (pr?.Repository is null)
        {
            return ([], "Pull request not found.");
        }

        var settings = await GetSettingsEntityAsync(cancellationToken);
        return await github.GetPullRequestFilesAsync(pr.Repository, pr.PrNumber, settings.GitHubToken, cancellationToken);
    }

    // ------------------------------------------------------------------ workflow

    public async Task<ReviewOperationResult> AssignReviewerAsync(int prId, string? reviewerUserId, string actorUserId, CancellationToken cancellationToken = default)
    {
        var pr = await db.PullRequests.Include(p => p.Repository).FirstOrDefaultAsync(p => p.Id == prId, cancellationToken);
        if (pr is null)
        {
            return ReviewOperationResult.Fail("Pull request not found.");
        }

        reviewerUserId = string.IsNullOrWhiteSpace(reviewerUserId) ? null : reviewerUserId;
        ApplicationUser? reviewer = null;
        if (reviewerUserId is not null)
        {
            reviewer = await userManager.FindByIdAsync(reviewerUserId);
            if (reviewer is null)
            {
                return ReviewOperationResult.Fail("Reviewer not found.");
            }

            if (IsAuthor(pr, reviewer))
            {
                return ReviewOperationResult.Fail("The PR author can't be its reviewer. Pick a teammate.");
            }
        }

        pr.AssignedReviewerId = reviewerUserId;
        await db.SaveChangesAsync(cancellationToken);
        notifier.NotifyChanged();

        if (reviewer is not null && reviewer.Id != actorUserId)
        {
            await NotifyAsync(actorUserId, reviewer.Id,
                $":eyes: You're the reviewer for *{pr.Repository?.FullName} #{pr.PrNumber}* — {pr.Title}. Open it in Reviews: /reviews?pr={pr.Id}",
                cancellationToken);
        }

        return ReviewOperationResult.Success(reviewer is null ? "Reviewer removed." : $"{DisplayName(reviewer)} is now reviewing this PR.");
    }

    public async Task<ReviewOperationResult> SubmitReviewDecisionAsync(int prId, string reviewerUserId, string decision, string? comment, CancellationToken cancellationToken = default)
    {
        var normalized = ReviewDecisions.All.FirstOrDefault(d => string.Equals(d, decision, StringComparison.OrdinalIgnoreCase));
        if (normalized is null)
        {
            return ReviewOperationResult.Fail("Unknown review decision.");
        }

        comment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
        if (comment?.Length > 4000)
        {
            comment = comment[..4000];
        }

        if (normalized != ReviewDecisions.Approved && comment is null)
        {
            return ReviewOperationResult.Fail(normalized == ReviewDecisions.ChangesRequested
                ? "Add a short comment explaining which changes are needed."
                : "Write a comment first.");
        }

        var pr = await db.PullRequests.Include(p => p.Repository).FirstOrDefaultAsync(p => p.Id == prId, cancellationToken);
        var reviewer = await userManager.FindByIdAsync(reviewerUserId);
        if (pr is null || reviewer is null)
        {
            return ReviewOperationResult.Fail("Pull request or reviewer not found.");
        }

        if (normalized != ReviewDecisions.Commented && IsAuthor(pr, reviewer))
        {
            return ReviewOperationResult.Fail("You can't approve or request changes on your own PR — a teammate has to review it.");
        }

        db.PullRequestReviewActions.Add(new PullRequestReviewAction
        {
            PullRequestId = pr.Id,
            ReviewerUserId = reviewer.Id,
            Decision = normalized,
            Comment = comment,
            CreatedAtUtc = DateTime.UtcNow
        });

        if (normalized == ReviewDecisions.Approved)
        {
            pr.ReviewStatus = PrReviewStatus.Approved;
        }
        else if (normalized == ReviewDecisions.ChangesRequested)
        {
            pr.ReviewStatus = PrReviewStatus.ChangesRequested;
        }

        if (normalized != ReviewDecisions.Commented && pr.AssignedReviewerId is null)
        {
            pr.AssignedReviewerId = reviewer.Id;
        }

        await db.SaveChangesAsync(cancellationToken);
        notifier.NotifyChanged();

        if (pr.AuthorUserId is not null && pr.AuthorUserId != reviewer.Id)
        {
            var title = $"*{pr.Repository?.FullName} #{pr.PrNumber}* — {pr.Title}";
            var message = normalized switch
            {
                ReviewDecisions.Approved => $":white_check_mark: Approved {title}{(comment is null ? "" : $"\n> {Short(comment)}")}",
                ReviewDecisions.ChangesRequested => $":arrows_counterclockwise: Requested changes on {title}\n> {Short(comment!)}",
                _ => $":speech_balloon: Commented on {title}\n> {Short(comment!)}"
            };
            await NotifyAsync(reviewer.Id, pr.AuthorUserId, $"{message}\nOpen in Reviews: /reviews?pr={pr.Id}", cancellationToken);
        }

        if (pr.AnnouncementMessageId.HasValue)
        {
            var threadReply = normalized switch
            {
                ReviewDecisions.Approved => $":white_check_mark: **Approved** by {DisplayName(reviewer)}{(comment is null ? "" : $"\n> {Short(comment)}")}",
                ReviewDecisions.ChangesRequested => $":arrows_counterclockwise: **Changes requested** by {DisplayName(reviewer)}\n> {Short(comment!)}",
                _ => $":speech_balloon: **Comment** from {DisplayName(reviewer)}\n> {Short(comment!)}"
            };
            await PostThreadReplyAsync(pr, reviewer.Id, threadReply, cancellationToken);
        }

        if (normalized == ReviewDecisions.Approved)
        {
            stagingQa.EnqueueAuto(pr.Id, StagingQaTriggers.PrApproved);
        }

        return ReviewOperationResult.Success(normalized switch
        {
            ReviewDecisions.Approved => "PR approved.",
            ReviewDecisions.ChangesRequested => "Changes requested. The author was notified.",
            _ => "Comment added."
        });
    }

    public async Task<ReviewOperationResult> RunAiReviewAsync(int prId, CancellationToken cancellationToken = default)
    {
        var pr = await db.PullRequests.Include(p => p.Repository).FirstOrDefaultAsync(p => p.Id == prId, cancellationToken);
        if (pr?.Repository is null)
        {
            return ReviewOperationResult.Fail("Pull request not found.");
        }

        var settings = await GetSettingsEntityAsync(cancellationToken);
        var (files, error) = await github.GetPullRequestFilesAsync(pr.Repository, pr.PrNumber, settings.GitHubToken, cancellationToken);
        if (error is not null)
        {
            return ReviewOperationResult.Fail(error);
        }

        var outcome = await ai.ReviewPullRequestAsync(pr, pr.Repository, files, settings, cancellationToken);
        db.AiPrReviewResults.Add(new AiPrReviewResult
        {
            PullRequestId = pr.Id,
            HeadSha = pr.HeadSha,
            Provider = Short(outcome.Provider, 120),
            Model = Short(outcome.Model, 100),
            Summary = outcome.Summary,
            FindingsJson = ReviewJson.Serialize(outcome.Findings),
            ComplexityTag = outcome.ComplexityTag,
            QuestionsForAuthorJson = ReviewJson.Serialize(outcome.QuestionsForAuthor),
            TopicsJson = ReviewJson.Serialize(outcome.Topics),
            CriticalCount = outcome.Findings.Count(f => f.Severity == "Critical"),
            WarningCount = outcome.Findings.Count(f => f.Severity == "Warning"),
            SuggestionCount = outcome.Findings.Count(f => f.Severity == "Suggestion"),
            CreatedAtUtc = DateTime.UtcNow
        });
        pr.ComplexityTag = outcome.ComplexityTag;
        await db.SaveChangesAsync(cancellationToken);
        notifier.NotifyChanged();

        return ReviewOperationResult.Success(AiCodeReviewService.HasAi(settings)
            ? $"AI review complete ({outcome.Findings.Count} finding(s))."
            : $"Built-in analysis complete ({outcome.Findings.Count} finding(s)). Add an OpenAI/Gemini key in Setup for a deeper AI review.");
    }

    // ------------------------------------------------------------------ #prs channel

    /// <summary>
    /// Posts one structured root message for the PR in #prs (its thread becomes the PR discussion room),
    /// assigns the author's default reviewer and DMs the reviewer. Idempotent: an existing announcement is reused.
    /// </summary>
    /// <param name="publicBaseUrl">Optional absolute base URL (e.g. the Cloudflare Tunnel host) so the review link is clickable.</param>
    public async Task<ReviewOperationResult> AnnouncePullRequestAsync(int prId, string? actorUserId = null, string? publicBaseUrl = null, CancellationToken cancellationToken = default)
    {
        var pr = await db.PullRequests.Include(p => p.Repository).FirstOrDefaultAsync(p => p.Id == prId, cancellationToken);
        if (pr?.Repository is null)
        {
            return ReviewOperationResult.Fail("Pull request not found.");
        }

        if (pr.AnnouncementMessageId.HasValue)
        {
            return ReviewOperationResult.Success("This PR already has a discussion thread in #prs.");
        }

        await ApplyDefaultReviewerAsync(pr, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);

        // Make sure we have a human-readable AI description for the current head commit.
        var summary = await LatestSummaryAsync(pr, cancellationToken);
        if (summary is null)
        {
            try
            {
                var aiResult = await RunAiReviewAsync(pr.Id, cancellationToken);
                if (!aiResult.Ok)
                {
                    logger.LogWarning("AI description for PR {PrId} failed: {Message}", pr.Id, aiResult.Message);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "AI description for PR {PrId} failed", pr.Id);
            }

            summary = await LatestSummaryAsync(pr, cancellationToken);
        }

        var senderId = await ResolveSenderAsync(pr.AuthorUserId ?? actorUserId, cancellationToken);
        if (senderId is null)
        {
            return ReviewOperationResult.Fail("No user account is available to post in #prs.");
        }

        var reviewer = pr.AssignedReviewerId is null ? null : await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == pr.AssignedReviewerId, cancellationToken);
        var reviewPath = ReviewLink(pr.Id, publicBaseUrl);
        var description = CleanSummary(summary) ?? CleanSummary(pr.Description) ?? "No description provided.";

        var body = new System.Text.StringBuilder();
        body.Append("**[").Append(pr.Repository.Team).Append("] ").Append(pr.Repository.FullName).Append(" #").Append(pr.PrNumber).Append(" — ").Append(pr.Title).AppendLine("**");
        body.AppendLine(description);
        body.Append("Diff: +").Append(pr.Additions).Append(" / -").Append(pr.Deletions).Append(" (").Append(pr.ChangedFilesCount).Append(" files) · Complexity: ").AppendLine(pr.ComplexityTag);
        if (pr.AuthorUserId is null)
        {
            body.Append("Author: @").Append(pr.AuthorGitHubLogin).AppendLine(" (GitHub account not linked yet)");
        }

        body.AppendLine(reviewer is null ? "Reviewer: _not assigned yet_" : $"Reviewer: @{DisplayName(reviewer)}");
        body.Append("GitHub: ").AppendLine(pr.HtmlUrl);
        body.Append("Review: ").Append(reviewPath);

        ChatMessageDto posted;
        try
        {
            posted = await chat.SendAsync(ChatKeys.Prs, senderId, body.ToString(), null, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not post PR {PrId} to #prs", pr.Id);
            return ReviewOperationResult.Fail($"Could not post to #prs: {ex.Message}");
        }

        pr.AnnouncementMessageId = posted.Id;
        await db.SaveChangesAsync(cancellationToken);
        notifier.NotifyChanged();

        if (reviewer is not null && reviewer.Id != pr.AuthorUserId && reviewer.Id != senderId)
        {
            await NotifyAsync(senderId, reviewer.Id,
                $":eyes: You were assigned to review **{pr.Repository.FullName} #{pr.PrNumber}** — {pr.Title}\nDiscussion: thread in #prs · Review: {reviewPath}",
                cancellationToken);
        }

        return ReviewOperationResult.Success(reviewer is null
            ? "Posted to #prs."
            : $"Posted to #prs and notified {DisplayName(reviewer)}.");
    }

    /// <summary>Posts a reply inside the PR's #prs thread (no-op when the PR was never announced).</summary>
    public async Task PostThreadReplyAsync(PullRequestRecord pr, string? senderUserId, string body, CancellationToken cancellationToken = default)
    {
        if (!pr.AnnouncementMessageId.HasValue)
        {
            return;
        }

        try
        {
            var senderId = await ResolveSenderAsync(senderUserId ?? pr.AuthorUserId, cancellationToken);
            if (senderId is null)
            {
                return;
            }

            await chat.SendAsync(ChatKeys.Prs, senderId, body, null, null, pr.AnnouncementMessageId.Value, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Thread updates are best-effort (the root message may have been deleted).
            logger.LogWarning(ex, "Could not post a #prs thread update for PR {PrId}", pr.Id);
        }
    }

    /// <summary>Assigns the author's default reviewer when the PR has no reviewer yet. Caller saves.</summary>
    public async Task<bool> ApplyDefaultReviewerAsync(PullRequestRecord pr, CancellationToken cancellationToken = default)
    {
        if (pr.AssignedReviewerId is not null || pr.AuthorUserId is null)
        {
            return false;
        }

        var authorId = pr.AuthorUserId;
        var defaultReviewerId = await db.Users.AsNoTracking()
            .Where(u => u.Id == authorId)
            .Select(u => u.DefaultReviewerUserId)
            .FirstOrDefaultAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(defaultReviewerId) || defaultReviewerId == pr.AuthorUserId ||
            !await db.Users.AnyAsync(u => u.Id == defaultReviewerId, cancellationToken))
        {
            return false;
        }

        pr.AssignedReviewerId = defaultReviewerId;
        return true;
    }

    private async Task<string?> LatestSummaryAsync(PullRequestRecord pr, CancellationToken cancellationToken) =>
        await db.AiPrReviewResults.AsNoTracking()
            .Where(r => r.PullRequestId == pr.Id && r.HeadSha == pr.HeadSha)
            .OrderByDescending(r => r.CreatedAtUtc)
            .Select(r => r.Summary)
            .FirstOrDefaultAsync(cancellationToken);

    /// <summary>The given user when they exist, otherwise the first Owner (so posts always have a sender).</summary>
    private async Task<string?> ResolveSenderAsync(string? preferredUserId, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(preferredUserId) && await db.Users.AnyAsync(u => u.Id == preferredUserId, cancellationToken))
        {
            return preferredUserId;
        }

        var owner = (await userManager.GetUsersInRoleAsync(AppRoles.Owner)).OrderBy(u => u.DisplayName).FirstOrDefault();
        return owner?.Id ?? await db.Users.AsNoTracking().OrderBy(u => u.DisplayName).Select(u => u.Id).FirstOrDefaultAsync(cancellationToken);
    }

    private static string ReviewLink(int prId, string? publicBaseUrl) =>
        string.IsNullOrWhiteSpace(publicBaseUrl) ? $"/reviews?pr={prId}" : $"{publicBaseUrl.TrimEnd('/')}/reviews?pr={prId}";

    /// <summary>Collapses an AI summary / PR body into 2–3 clean lines for chat.</summary>
    private static string? CleanSummary(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var lines = text.Replace("\r", "").Split('\n')
            .Select(l => l.Trim().TrimStart('#').Trim())
            .Where(l => l.Length > 0 && !l.StartsWith("<!--", StringComparison.Ordinal))
            .Take(3)
            .Select(l => Short(l, 280));
        var result = string.Join("\n", lines).Trim();
        return result.Length == 0 ? null : result;
    }

    private static bool IsAuthor(PullRequestRecord pr, ApplicationUser user) =>
        (pr.AuthorUserId is not null && pr.AuthorUserId == user.Id)
        || (!string.IsNullOrWhiteSpace(user.GitHubUsername) && string.Equals(user.GitHubUsername.Trim(), pr.AuthorGitHubLogin, StringComparison.OrdinalIgnoreCase));

    private async Task NotifyAsync(string fromUserId, string toUserId, string body, CancellationToken cancellationToken)
    {
        try
        {
            await chat.SendAsync(ChatKeys.Direct(fromUserId, toUserId), fromUserId, body, null, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Notifications are best-effort; the review itself is already saved.
            logger.LogWarning(ex, "Could not send review notification");
        }
    }

    private static string Short(string value, int max = 200) => value.Length <= max ? value : value[..(max - 1)] + "…";

    // ------------------------------------------------------------------ growth & learning curve

    public static bool CanViewGrowth(string actorUserId, bool canManage, string targetUserId) =>
        canManage || string.Equals(actorUserId, targetUserId, StringComparison.Ordinal);

    public async Task<IReadOnlyList<GrowthBriefView>> GetDeveloperGrowthHistoryAsync(string userId, CancellationToken cancellationToken = default)
    {
        var briefs = await db.DeveloperGrowthBriefs.AsNoTracking()
            .Where(b => b.UserId == userId)
            .OrderBy(b => b.PeriodKey)
            .ToListAsync(cancellationToken);
        return briefs.Select(ToView).ToList();
    }

    public async Task<IReadOnlyList<GrowthBriefView>> GetDeveloperGrowthHistoryAsync(string userId, string actorUserId, bool canManage, CancellationToken cancellationToken = default)
    {
        if (!CanViewGrowth(actorUserId, canManage, userId))
        {
            return [];
        }

        return await GetDeveloperGrowthHistoryAsync(userId, cancellationToken);
    }

    public async Task<(GrowthBriefView? Brief, string Message)> GenerateMonthlyBriefAsync(string userId, string periodKey, string actorUserId, bool canManage, CancellationToken cancellationToken = default)
    {
        if (!CanViewGrowth(actorUserId, canManage, userId))
        {
            return (null, "You can only generate your own growth brief.");
        }

        return await GenerateMonthlyBriefAsync(userId, periodKey, cancellationToken);
    }

    public async Task<(GrowthBriefView? Brief, string Message)> GenerateMonthlyBriefAsync(string userId, string periodKey, CancellationToken cancellationToken = default)
    {
        if (!ReviewPeriods.TryParse(periodKey, out var start, out var end))
        {
            return (null, "Invalid month.");
        }

        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);
        if (user is null)
        {
            return (null, "Developer not found.");
        }

        // Pull requests authored by this developer that were opened or merged during the period.
        var periodPrs = await db.PullRequests.AsNoTracking()
            .Where(p => p.AuthorUserId == userId
                && ((p.CreatedAtUtc >= start && p.CreatedAtUtc < end) || (p.MergedAtUtc >= start && p.MergedAtUtc < end)))
            .ToListAsync(cancellationToken);
        var shipped = periodPrs.Where(p => p.MergedAtUtc >= start && p.MergedAtUtc < end).ToList();
        var prIds = periodPrs.Select(p => p.Id).ToList();
        var periodReviews = (await db.AiPrReviewResults.AsNoTracking()
                .Where(r => prIds.Contains(r.PullRequestId))
                .ToListAsync(cancellationToken))
            .GroupBy(r => r.PullRequestId)
            .Select(g => g.OrderByDescending(r => r.CreatedAtUtc).First())
            .ToList();

        // Tasks completed by this developer during the period (Done, last updated in the period).
        var completedTasks = await db.WorkTasks.AsNoTracking()
            .Where(t => t.AssigneeId == userId && t.Status == WorkTaskStatus.Done && t.UpdatedAt >= start && t.UpdatedAt < end)
            .Select(t => new { t.Title, t.Labels, t.DueDate, t.UpdatedAt })
            .ToListAsync(cancellationToken);
        var onTime = completedTasks.Count(t => t.DueDate is null || t.UpdatedAt.Date <= t.DueDate.Value.Date);
        var onTimeRate = completedTasks.Count == 0 ? 0 : Math.Round(onTime * 100.0 / completedTasks.Count, 1);

        var reviewsGiven = await db.PullRequestReviewActions.AsNoTracking()
            .Where(a => a.ReviewerUserId == userId && a.CreatedAtUtc >= start && a.CreatedAtUtc < end)
            .Select(a => a.PullRequestId)
            .Distinct()
            .CountAsync(cancellationToken);

        var snapshot = new DeveloperMetricsSnapshot(
            user.Id,
            DisplayName(user),
            user.Team,
            periodKey,
            ReviewPeriods.Label(periodKey),
            shipped.Count,
            shipped.Count(p => p.ComplexityTag == PrComplexity.Complex),
            completedTasks.Count,
            onTimeRate,
            periodPrs.Count == 0 ? 0 : (int)Math.Round(periodPrs.Average(p => p.Additions + p.Deletions)),
            reviewsGiven,
            periodReviews.Sum(r => r.CriticalCount),
            periodReviews.Sum(r => r.WarningCount),
            completedTasks.Select(t => string.IsNullOrWhiteSpace(t.Labels) ? t.Title : $"{t.Title} [{t.Labels}]").ToList());

        var previousKey = ReviewPeriods.Previous(periodKey);
        var previous = await db.DeveloperGrowthBriefs.AsNoTracking()
            .FirstOrDefaultAsync(b => b.UserId == userId && b.PeriodKey == previousKey, cancellationToken);
        var settings = await GetSettingsEntityAsync(cancellationToken);
        var insights = await ai.GenerateGrowthBriefAsync(snapshot, previous, periodReviews, periodPrs, settings, cancellationToken);

        var brief = await db.DeveloperGrowthBriefs.FirstOrDefaultAsync(b => b.UserId == userId && b.PeriodKey == periodKey, cancellationToken);
        if (brief is null)
        {
            brief = new DeveloperGrowthBrief { UserId = userId, PeriodKey = periodKey };
            db.DeveloperGrowthBriefs.Add(brief);
        }

        brief.PeriodLabel = snapshot.PeriodLabel;
        brief.ShippedPrCount = snapshot.ShippedPrCount;
        brief.ComplexPrCount = snapshot.ComplexPrCount;
        brief.CompletedTaskCount = snapshot.CompletedTaskCount;
        brief.OnTimeTaskRate = snapshot.OnTimeTaskRate;
        brief.AvgPrLines = snapshot.AvgPrLines;
        brief.ReviewsGivenCount = snapshot.ReviewsGivenCount;
        brief.CriticalIssuesCount = snapshot.CriticalIssuesCount;
        brief.WarningIssuesCount = snapshot.WarningIssuesCount;
        brief.StrengthsJson = ReviewJson.Serialize(insights.Strengths);
        brief.RecurringPatternsJson = ReviewJson.Serialize(insights.RecurringPatterns);
        brief.ResolvedFromPrevPeriodJson = ReviewJson.Serialize(insights.ResolvedFromPrevPeriod);
        brief.CoachingActionsJson = ReviewJson.Serialize(insights.CoachingActions);
        brief.TopicsObservedJson = ReviewJson.Serialize(insights.TopicsObserved);
        brief.BreadthSummary = Short(insights.BreadthSummary);
        brief.NextMonthStudyPlanJson = ReviewJson.Serialize(insights.NextMonthStudyPlan);
        brief.AiNarrative = insights.Narrative;
        brief.CreatedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(cancellationToken);

        return (ToView(brief), $"Brief for {snapshot.PeriodLabel} generated{(AiCodeReviewService.HasAi(settings) ? $" with {settings.AiProvider}" : " from tracked evidence")}.");
    }

    private static GrowthBriefView ToView(DeveloperGrowthBrief b) => new(
        b.Id, b.UserId, b.PeriodKey, b.PeriodLabel,
        b.ShippedPrCount, b.ComplexPrCount, b.CompletedTaskCount, b.OnTimeTaskRate, b.AvgPrLines, b.ReviewsGivenCount,
        b.CriticalIssuesCount, b.WarningIssuesCount,
        ReviewJson.ReadList<string>(b.StrengthsJson),
        ReviewJson.ReadList<string>(b.RecurringPatternsJson),
        ReviewJson.ReadList<string>(b.ResolvedFromPrevPeriodJson),
        ReviewJson.ReadList<string>(b.CoachingActionsJson),
        ReviewJson.ReadList<string>(b.TopicsObservedJson),
        b.BreadthSummary,
        ReviewJson.ReadList<StudyPlanItem>(b.NextMonthStudyPlanJson),
        b.AiNarrative,
        b.CreatedAtUtc);
}
