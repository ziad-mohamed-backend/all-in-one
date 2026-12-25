using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AllInOne.Domain;
using AllInOne.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace AllInOne.Web.Services;

/// <summary>
/// Receives GitHub webhook deliveries (POST /api/webhooks/github): verifies the HMAC signature, upserts the
/// pull request and then — in the background, so GitHub gets a fast 202 — writes the AI description, posts the
/// PR to #prs, notifies the default reviewer and keeps the PR's #prs thread updated.
/// </summary>
public sealed class GitHubWebhookHandler(
    ApplicationDbContext db,
    GitHubPrService github,
    ReviewNotifier notifier,
    IServiceScopeFactory scopeFactory,
    IHostApplicationLifetime lifetime,
    StagingQaQueue stagingQa,
    ILogger<GitHubWebhookHandler> logger)
{
    public const string Path = "/api/webhooks/github";
    public const string SignatureHeader = "X-Hub-Signature-256";
    public const string EventHeader = "X-GitHub-Event";
    private const int MaxBodyBytes = 5 * 1024 * 1024;

    // Serialises background processing so two quick deliveries for one PR can't double-post to #prs.
    private static readonly SemaphoreSlim ProcessingLock = new(1, 1);

    /// <summary>Constant-time check of GitHub's <c>sha256=&lt;hex&gt;</c> signature over the raw body.</summary>
    public static bool VerifySignature(ReadOnlySpan<byte> body, string secret, string? signatureHeader)
    {
        const string prefix = "sha256=";
        if (string.IsNullOrWhiteSpace(secret) || string.IsNullOrWhiteSpace(signatureHeader) ||
            !signatureHeader.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        byte[] provided;
        try
        {
            provided = Convert.FromHexString(signatureHeader.AsSpan(prefix.Length).Trim());
        }
        catch (FormatException)
        {
            return false;
        }

        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body);
        return CryptographicOperations.FixedTimeEquals(expected, provided);
    }

    public static string ComputeSignature(ReadOnlySpan<byte> body, string secret) =>
        "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body));

    public async Task<IResult> HandleAsync(HttpRequest request, CancellationToken cancellationToken = default)
    {
        if (request.ContentLength > MaxBodyBytes)
        {
            return Results.Json(new { error = "Payload too large." }, statusCode: StatusCodes.Status413PayloadTooLarge);
        }

        byte[] body;
        using (var buffer = new MemoryStream())
        {
            await request.Body.CopyToAsync(buffer, cancellationToken);
            if (buffer.Length > MaxBodyBytes)
            {
                return Results.Json(new { error = "Payload too large." }, statusCode: StatusCodes.Status413PayloadTooLarge);
            }

            body = buffer.ToArray();
        }

        var secret = await db.ReviewSettings.AsNoTracking()
            .Where(s => s.Id == ReviewSettings.SingletonId)
            .Select(s => s.WebhookSecret)
            .FirstOrDefaultAsync(cancellationToken);
        if (!string.IsNullOrWhiteSpace(secret) &&
            !VerifySignature(body, secret.Trim(), request.Headers[SignatureHeader].ToString()))
        {
            logger.LogWarning("Rejected GitHub webhook with a missing or invalid signature.");
            return Results.Json(new { error = "Missing or invalid X-Hub-Signature-256." }, statusCode: StatusCodes.Status401Unauthorized);
        }

        var eventName = request.Headers[EventHeader].ToString();
        if (string.Equals(eventName, "ping", StringComparison.OrdinalIgnoreCase))
        {
            return Results.Ok(new { ok = true, @event = "ping" });
        }

        if (!string.Equals(eventName, "pull_request", StringComparison.OrdinalIgnoreCase))
        {
            return Results.Ok(new { ignored = true });
        }

        PullRequestEvent? parsed;
        try
        {
            using var document = JsonDocument.Parse(body);
            parsed = await ApplyPullRequestEventAsync(document.RootElement, cancellationToken);
        }
        catch (JsonException)
        {
            return Results.BadRequest(new { error = "Invalid JSON payload." });
        }

        if (parsed is null)
        {
            return Results.Ok(new { ignored = true, reason = "repo not tracked" });
        }

        var baseUrl = $"{request.Scheme}://{request.Host}{request.PathBase}";
        var work = parsed with { PublicBaseUrl = baseUrl };
        _ = Task.Run(() => ProcessInBackgroundAsync(work), CancellationToken.None);

        return Results.Accepted(value: new { ok = true, action = work.Action, pr = work.PrId });
    }

    /// <summary>Parses and stores a pull_request payload. Returns null when the repository isn't tracked.</summary>
    public async Task<PullRequestEvent?> ApplyPullRequestEventAsync(JsonElement root, CancellationToken cancellationToken = default)
    {
        var action = root.TryGetProperty("action", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() ?? "" : "";
        if (!root.TryGetProperty("repository", out var repoEl) || repoEl.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("pull_request", out var prEl) || prEl.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("Missing repository or pull_request.");
        }

        var owner = repoEl.TryGetProperty("owner", out var ownerEl) && ownerEl.ValueKind == JsonValueKind.Object &&
                    ownerEl.TryGetProperty("login", out var loginEl) ? loginEl.GetString() ?? "" : "";
        var name = repoEl.TryGetProperty("name", out var nameEl) ? nameEl.GetString() ?? "" : "";
        var ownerLower = owner.Trim().ToLowerInvariant();
        var nameLower = name.Trim().ToLowerInvariant();
        var repo = await db.ReviewRepositories
            .FirstOrDefaultAsync(r => r.IsActive && r.Owner.ToLower() == ownerLower && r.Name.ToLower() == nameLower, cancellationToken);
        if (repo is null)
        {
            return null;
        }

        var upsert = await github.UpsertFromWebhookAsync(repo, prEl, cancellationToken);
        var pr = upsert.Pr;
        var backToQueue = false;
        if (action == "synchronize" && pr.ReviewStatus == PrReviewStatus.ChangesRequested)
        {
            // New commits after "Request Changes" put the PR back in the queue.
            pr.ReviewStatus = PrReviewStatus.NeedsReview;
            backToQueue = true;
            await db.SaveChangesAsync(cancellationToken);
        }

        var isDraft = prEl.TryGetProperty("draft", out var draftEl) && draftEl.ValueKind == JsonValueKind.True;
        notifier.NotifyChanged();
        return new PullRequestEvent(pr.Id, action, upsert.IsNew, isDraft, backToQueue, pr.State, pr.HeadSha, null);
    }

    private async Task ProcessInBackgroundAsync(PullRequestEvent work)
    {
        var cancellationToken = lifetime.ApplicationStopping;
        await ProcessingLock.WaitAsync(cancellationToken);
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var reviews = scope.ServiceProvider.GetRequiredService<ReviewService>();
            var scopedDb = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await ProcessAsync(reviews, scopedDb, stagingQa, work, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "GitHub webhook processing failed for PR {PrId} ({Action})", work.PrId, work.Action);
        }
        finally
        {
            ProcessingLock.Release();
            notifier.NotifyChanged();
        }
    }

    private static async Task ProcessAsync(ReviewService reviews, ApplicationDbContext scopedDb, StagingQaQueue stagingQa, PullRequestEvent work, CancellationToken cancellationToken)
    {
        var pr = await scopedDb.PullRequests.AsNoTracking().FirstOrDefaultAsync(p => p.Id == work.PrId, cancellationToken);
        if (pr is null)
        {
            return;
        }

        var announced = pr.AnnouncementMessageId.HasValue;
        var isOpen = pr.State == PrStates.Open;
        switch (work.Action)
        {
            case "closed":
                await reviews.PostThreadReplyAsync(pr, null,
                    pr.State == PrStates.Merged ? ":tada: **PR merged** on GitHub." : ":no_entry_sign: **PR closed** without merging.",
                    cancellationToken);
                if (pr.State == PrStates.Merged)
                {
                    stagingQa.EnqueueAuto(pr.Id, StagingQaTriggers.PrMerged);
                }

                return;

            case "synchronize":
                if (!announced)
                {
                    if (isOpen && !work.IsDraft)
                    {
                        await reviews.AnnouncePullRequestAsync(pr.Id, null, work.PublicBaseUrl, cancellationToken);
                    }

                    return;
                }

                var ai = await reviews.RunAiReviewAsync(pr.Id, cancellationToken);
                var aiNote = ai.Ok ? " The AI review was refreshed." : "";
                var shortSha = pr.HeadSha.Length > 7 ? pr.HeadSha[..7] : pr.HeadSha;
                await reviews.PostThreadReplyAsync(pr, null,
                    work.BackToQueue
                        ? $":arrows_counterclockwise: New commits pushed (`{shortSha}`) — status back to **Needs Review**.{aiNote}"
                        : $":arrow_up: New commits pushed (`{shortSha}`).{aiNote}",
                    cancellationToken);
                return;

            case "reopened" when announced:
                await reviews.PostThreadReplyAsync(pr, null, ":leftwards_arrow_with_hook: **PR reopened** on GitHub.", cancellationToken);
                return;

            default:
                var shouldAnnounce = work.Action is "opened" or "reopened" or "ready_for_review" || work.IsNew;
                if (!announced && isOpen && !work.IsDraft && shouldAnnounce)
                {
                    await reviews.AnnouncePullRequestAsync(pr.Id, null, work.PublicBaseUrl, cancellationToken);
                }

                return;
        }
    }

    public sealed record PullRequestEvent(int PrId, string Action, bool IsNew, bool IsDraft, bool BackToQueue, string State, string HeadSha, string? PublicBaseUrl);
}
