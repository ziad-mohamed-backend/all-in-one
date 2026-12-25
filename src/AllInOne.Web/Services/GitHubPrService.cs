using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using AllInOne.Domain;
using AllInOne.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace AllInOne.Web.Services;

/// <summary>Reads pull requests and their diffs from the GitHub REST API (no local clone needed).</summary>
public sealed class GitHubPrService(
    IHttpClientFactory httpClientFactory,
    ApplicationDbContext db,
    ILogger<GitHubPrService> logger)
{
    public const string HttpClientName = "github";
    private const int MaxPatchChars = 60_000;

    public static string EstimateComplexity(int additions, int deletions, int changedFiles)
    {
        var lines = additions + deletions;
        if (lines > 600 || changedFiles > 20)
        {
            return PrComplexity.Complex;
        }

        return lines > 150 || changedFiles > 6 ? PrComplexity.Moderate : PrComplexity.Simple;
    }

    public async Task<GitHubSyncResult> SyncRepositoryAsync(ReviewRepository repo, string? token, CancellationToken cancellationToken = default)
    {
        var list = await GetJsonAsync(
            $"repos/{Uri.EscapeDataString(repo.Owner)}/{Uri.EscapeDataString(repo.Name)}/pulls?state=all&sort=updated&direction=desc&per_page=30",
            repo, token, cancellationToken);
        if (list.Error is not null || list.Json is null)
        {
            return new GitHubSyncResult(0, 0, list.Error ?? "GitHub returned an empty response.");
        }

        using var document = list.Json;
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            return new GitHubSyncResult(0, 0, "Unexpected response from GitHub.");
        }

        var usersByLogin = (await db.Users.AsNoTracking()
                .Where(u => u.GitHubUsername != null && u.GitHubUsername != "")
                .Select(u => new { u.Id, u.GitHubUsername })
                .ToListAsync(cancellationToken))
            .GroupBy(u => u.GitHubUsername!.Trim().ToLowerInvariant())
            .ToDictionary(g => g.Key, g => g.First().Id);
        var defaultReviewers = await DefaultReviewersAsync(cancellationToken);

        var existing = await db.PullRequests
            .Where(p => p.RepositoryId == repo.Id)
            .ToDictionaryAsync(p => p.PrNumber, cancellationToken);
        var aiReviewed = (await db.AiPrReviewResults.AsNoTracking()
                .Where(r => r.PullRequest!.RepositoryId == repo.Id)
                .Select(r => r.PullRequestId)
                .Distinct()
                .ToListAsync(cancellationToken))
            .ToHashSet();

        var created = 0;
        var updated = 0;
        foreach (var item in document.RootElement.EnumerateArray())
        {
            var number = item.GetProperty("number").GetInt32();
            var headSha = Str(item, "head", "sha");
            var updatedAt = Date(item, "updated_at") ?? DateTime.UtcNow;
            existing.TryGetValue(number, out var pr);

            if (pr is not null && pr.UpdatedAtUtc == updatedAt && pr.HeadSha == headSha)
            {
                continue;
            }

            // The list endpoint has no size stats; fetch the single PR for additions/deletions/files.
            int additions = pr?.Additions ?? 0, deletions = pr?.Deletions ?? 0, files = pr?.ChangedFilesCount ?? 0;
            var detail = await GetJsonAsync(
                $"repos/{Uri.EscapeDataString(repo.Owner)}/{Uri.EscapeDataString(repo.Name)}/pulls/{number}",
                repo, token, cancellationToken);
            if (detail.Json is not null)
            {
                using var d = detail.Json;
                additions = Int(d.RootElement, "additions");
                deletions = Int(d.RootElement, "deletions");
                files = Int(d.RootElement, "changed_files");
            }
            else if (detail.IsRateLimit)
            {
                await db.SaveChangesAsync(cancellationToken);
                return new GitHubSyncResult(created, updated, detail.Error);
            }

            var isNew = pr is null;
            if (pr is null)
            {
                pr = new PullRequestRecord
                {
                    RepositoryId = repo.Id,
                    PrNumber = number,
                    ReviewStatus = PrReviewStatus.NeedsReview
                };
                db.PullRequests.Add(pr);
                created++;
            }
            else
            {
                updated++;
                if (!string.IsNullOrEmpty(pr.HeadSha) && pr.HeadSha != headSha && pr.ReviewStatus == PrReviewStatus.ChangesRequested)
                {
                    // New commits after "Request Changes" put the PR back in the queue.
                    pr.ReviewStatus = PrReviewStatus.NeedsReview;
                }
            }

            var login = Str(item, "user", "login");
            pr.Title = Trim(Str(item, "title"), 300);
            pr.Description = Trim(Str(item, "body"), 8000);
            pr.HtmlUrl = Trim(Str(item, "html_url"), 500);
            pr.AuthorGitHubLogin = Trim(login, 100);
            pr.AuthorUserId = usersByLogin.GetValueOrDefault(login.Trim().ToLowerInvariant());
            pr.HeadSha = Trim(headSha, 64);
            pr.Additions = additions;
            pr.Deletions = deletions;
            pr.ChangedFilesCount = files;
            pr.CreatedAtUtc = Date(item, "created_at") ?? DateTime.UtcNow;
            pr.UpdatedAtUtc = updatedAt;
            pr.MergedAtUtc = Date(item, "merged_at");
            pr.State = pr.MergedAtUtc is not null ? PrStates.Merged
                : Str(item, "state") == "closed" ? PrStates.Closed
                : PrStates.Open;

            if (isNew || !aiReviewed.Contains(pr.Id))
            {
                pr.ComplexityTag = EstimateComplexity(additions, deletions, files);
            }

            if (pr.AssignedReviewerId is not null && pr.AssignedReviewerId == pr.AuthorUserId)
            {
                pr.AssignedReviewerId = null;
            }

            if (isNew && pr.State == PrStates.Open)
            {
                AssignDefaultReviewer(pr, defaultReviewers);
            }
        }

        repo.LastSyncedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        return new GitHubSyncResult(created, updated, null);
    }

    /// <summary>Creates or updates a PR from a GitHub webhook <c>pull_request</c> object (no extra API calls).</summary>
    public async Task<WebhookUpsertResult> UpsertFromWebhookAsync(ReviewRepository repo, JsonElement item, CancellationToken cancellationToken = default)
    {
        var number = Int(item, "number");
        var pr = await db.PullRequests.FirstOrDefaultAsync(p => p.RepositoryId == repo.Id && p.PrNumber == number, cancellationToken);
        var isNew = pr is null;
        var headSha = Str(item, "head", "sha");
        if (pr is null)
        {
            pr = new PullRequestRecord
            {
                RepositoryId = repo.Id,
                PrNumber = number,
                ReviewStatus = PrReviewStatus.NeedsReview
            };
            db.PullRequests.Add(pr);
        }

        var headChanged = !isNew && !string.IsNullOrEmpty(pr.HeadSha) && !string.IsNullOrEmpty(headSha) && pr.HeadSha != headSha;
        var login = Str(item, "user", "login").Trim();
        var loginLower = login.ToLowerInvariant();
        var authorId = login.Length == 0
            ? null
            : await db.Users.AsNoTracking()
                .Where(u => u.GitHubUsername != null && u.GitHubUsername.Trim().ToLower() == loginLower)
                .Select(u => u.Id)
                .FirstOrDefaultAsync(cancellationToken);

        var additions = Int(item, "additions");
        var deletions = Int(item, "deletions");
        var files = Int(item, "changed_files");
        var merged = item.TryGetProperty("merged", out var mergedEl) && mergedEl.ValueKind == JsonValueKind.True;

        pr.Title = Trim(Str(item, "title"), 300);
        pr.Description = Trim(Str(item, "body"), 8000);
        pr.HtmlUrl = Trim(Str(item, "html_url"), 500);
        pr.AuthorGitHubLogin = Trim(login, 100);
        pr.AuthorUserId = authorId;
        if (headSha.Length > 0)
        {
            pr.HeadSha = Trim(headSha, 64);
        }

        pr.Additions = additions;
        pr.Deletions = deletions;
        pr.ChangedFilesCount = files;
        pr.CreatedAtUtc = Date(item, "created_at") ?? pr.CreatedAtUtc;
        if (pr.CreatedAtUtc == default)
        {
            pr.CreatedAtUtc = DateTime.UtcNow;
        }

        pr.UpdatedAtUtc = Date(item, "updated_at") ?? DateTime.UtcNow;
        pr.MergedAtUtc = Date(item, "merged_at");
        pr.State = merged || pr.MergedAtUtc is not null ? PrStates.Merged
            : Str(item, "state") == "closed" ? PrStates.Closed
            : PrStates.Open;

        if (isNew || !await db.AiPrReviewResults.AnyAsync(r => r.PullRequestId == pr.Id, cancellationToken))
        {
            pr.ComplexityTag = EstimateComplexity(additions, deletions, files);
        }

        if (pr.AssignedReviewerId is not null && pr.AssignedReviewerId == pr.AuthorUserId)
        {
            pr.AssignedReviewerId = null;
        }

        if (pr.State == PrStates.Open)
        {
            AssignDefaultReviewer(pr, await DefaultReviewersAsync(cancellationToken));
        }

        await db.SaveChangesAsync(cancellationToken);
        return new WebhookUpsertResult(pr, isNew, headChanged);
    }

    /// <summary>Author user id → their default reviewer's user id (only valid, non-self pairs).</summary>
    public async Task<IReadOnlyDictionary<string, string>> DefaultReviewersAsync(CancellationToken cancellationToken = default)
    {
        var rows = await db.Users.AsNoTracking()
            .Select(u => new { u.Id, u.DefaultReviewerUserId })
            .ToListAsync(cancellationToken);
        var ids = rows.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        return rows
            .Where(r => !string.IsNullOrWhiteSpace(r.DefaultReviewerUserId) && r.DefaultReviewerUserId != r.Id && ids.Contains(r.DefaultReviewerUserId!))
            .ToDictionary(r => r.Id, r => r.DefaultReviewerUserId!, StringComparer.Ordinal);
    }

    /// <summary>Assigns the author's default reviewer when nobody is assigned yet.</summary>
    public static bool AssignDefaultReviewer(PullRequestRecord pr, IReadOnlyDictionary<string, string> defaultReviewers)
    {
        if (pr.AssignedReviewerId is not null || pr.AuthorUserId is null ||
            !defaultReviewers.TryGetValue(pr.AuthorUserId, out var reviewerId) || reviewerId == pr.AuthorUserId)
        {
            return false;
        }

        pr.AssignedReviewerId = reviewerId;
        return true;
    }

    public async Task<(IReadOnlyList<GitHubPrFileDto> Files, string? Error)> GetPullRequestFilesAsync(
        ReviewRepository repo, int prNumber, string? token, CancellationToken cancellationToken = default)
    {
        var response = await GetJsonAsync(
            $"repos/{Uri.EscapeDataString(repo.Owner)}/{Uri.EscapeDataString(repo.Name)}/pulls/{prNumber}/files?per_page=30",
            repo, token, cancellationToken);
        if (response.Json is null)
        {
            return ([], response.Error ?? "GitHub returned an empty response.");
        }

        using var document = response.Json;
        var files = new List<GitHubPrFileDto>();
        var budget = MaxPatchChars;
        foreach (var item in document.RootElement.EnumerateArray())
        {
            var patch = item.TryGetProperty("patch", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
            if (patch is not null && patch.Length > budget)
            {
                patch = budget > 500 ? patch[..budget] + "\n... (diff truncated)" : null;
            }

            budget -= patch?.Length ?? 0;
            files.Add(new GitHubPrFileDto(Str(item, "filename"), Str(item, "status"), Int(item, "additions"), Int(item, "deletions"), patch));
        }

        return (files, null);
    }

    private sealed record ApiResponse(JsonDocument? Json, string? Error, bool IsRateLimit = false);

    private async Task<ApiResponse> GetJsonAsync(string path, ReviewRepository repo, string? token, CancellationToken cancellationToken)
    {
        try
        {
            var client = httpClientFactory.CreateClient(HttpClientName);
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            if (!string.IsNullOrWhiteSpace(token))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
            }

            using var response = await client.SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                return new ApiResponse(await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken), null);
            }

            var remaining = response.Headers.TryGetValues("x-ratelimit-remaining", out var values) ? values.FirstOrDefault() : null;
            if ((response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests) && remaining == "0")
            {
                var reset = response.Headers.TryGetValues("x-ratelimit-reset", out var r) && long.TryParse(r.FirstOrDefault(), out var epoch)
                    ? DateTimeOffset.FromUnixTimeSeconds(epoch).ToLocalTime().ToString("HH:mm")
                    : "later";
                var hint = string.IsNullOrWhiteSpace(token) ? " Add a GitHub token in Setup to raise the limit from 60 to 5,000 requests/hour." : "";
                return new ApiResponse(null, $"GitHub rate limit reached. Try again after {reset}.{hint}", true);
            }

            var error = response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => "GitHub rejected the token (401). Update the Personal Access Token in Setup.",
                HttpStatusCode.Forbidden => "GitHub denied access (403). Make sure the token has read access to pull requests for this repository.",
                HttpStatusCode.NotFound => string.IsNullOrWhiteSpace(token)
                    ? $"Repository {repo.FullName} was not found. If it is private, add a GitHub token in Setup."
                    : $"Repository {repo.FullName} or the pull request was not found, or the token cannot access it.",
                _ => $"GitHub returned {(int)response.StatusCode} {response.ReasonPhrase}."
            };
            return new ApiResponse(null, error);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ApiResponse(null, "GitHub did not respond in time. Check the server's internet connection and try again.");
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "GitHub request failed for {Repo}", repo.FullName);
            return new ApiResponse(null, "Could not reach GitHub. Check the server's internet connection.");
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "GitHub returned invalid JSON for {Repo}", repo.FullName);
            return new ApiResponse(null, "GitHub returned an unexpected response.");
        }
    }

    private static string Str(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static string Str(JsonElement element, string parent, string name) =>
        element.TryGetProperty(parent, out var value) && value.ValueKind == JsonValueKind.Object ? Str(value, name) : "";

    private static int Int(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt32() : 0;

    private static DateTime? Date(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.TryGetDateTime(out var date)
            ? DateTime.SpecifyKind(date.ToUniversalTime(), DateTimeKind.Utc)
            : null;

    private static string Trim(string value, int max) => value.Length <= max ? value : value[..max];
}
