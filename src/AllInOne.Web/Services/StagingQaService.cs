using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AllInOne.Domain;
using AllInOne.Web.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace AllInOne.Web.Services;

/// <summary>
/// Hybrid Staging QA: one AI call writes a Playwright spec, Playwright runs it locally,
/// and a short result is posted into the PR's #prs thread.
/// </summary>
public sealed class StagingQaService(
    ApplicationDbContext db,
    UserManager<ApplicationUser> userManager,
    GitHubPrService github,
    ReviewService reviews,
    StagingQaQueue queue,
    IHttpClientFactory httpClientFactory,
    IWebHostEnvironment environment,
    ReviewNotifier notifier,
    ILogger<StagingQaService> logger)
{
    public const string InstallCommand = "npm i -D @playwright/test && npx playwright install chromium";
    public const string ShopifySecretEnv = "STAGING_SHOPIFY_SECRET";
    private const int ProcessTimeoutSeconds = 90;
    private const int MaxDiffChars = 40_000;

    private static readonly string[] ForbiddenTokens =
    [
        "child_process",
        "require('fs')",
        "require(\"fs\")",
        "from 'fs'",
        "from \"fs\"",
        "node:fs",
        "node:child_process",
        "require('os')",
        "require('net')",
        "process.env",
        "eval(",
        "new Function",
        "execSync",
        "spawnSync"
    ];

    private static readonly Regex UrlRx = new(@"https?://\S+", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string WorkDirectory
    {
        get
        {
            if (OperatingSystem.IsWindows())
            {
                var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                return Path.Combine(local, "AllInOne", "playwright-qa");
            }

            return "/tmp/allinone-playwright-qa";
        }
    }

    public async Task<StagingQaRunView?> GetLatestRunAsync(int prId, CancellationToken cancellationToken = default)
    {
        var run = await db.StagingQaRuns.AsNoTracking()
            .Where(r => r.PullRequestRecordId == prId)
            .OrderByDescending(r => r.CreatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);
        return run is null ? null : ToView(run);
    }

    public async Task<bool> CanTriggerAsync(string userId, int prId, CancellationToken cancellationToken = default)
    {
        var user = await userManager.FindByIdAsync(userId);
        if (user is null)
        {
            return false;
        }

        var roles = await userManager.GetRolesAsync(user);
        if (roles.Contains(AppRoles.Owner) || roles.Contains(AppRoles.TeamLead))
        {
            return true;
        }

        var assigned = await db.PullRequests.AsNoTracking()
            .Where(p => p.Id == prId)
            .Select(p => p.AssignedReviewerId)
            .FirstOrDefaultAsync(cancellationToken);
        return roles.Contains(AppRoles.Developer) && assigned == userId;
    }

    public async Task<PlaywrightEnvironmentStatus> DetectPlaywrightAsync(CancellationToken cancellationToken = default)
    {
        var node = await TryRunAsync("node", "--version", WorkDirectoryOrTemp(), 8_000, cancellationToken);
        if (!node.Started || node.ExitCode != 0)
        {
            return new PlaywrightEnvironmentStatus(false, "Install required",
                $"Node.js was not found on this server. Install Node.js, then in {WorkDirectory} run: {InstallCommand}");
        }

        var packageJson = Path.Combine(WorkDirectory, "node_modules", "@playwright", "test", "package.json");
        if (!File.Exists(packageJson))
        {
            return new PlaywrightEnvironmentStatus(false, "Install required",
                $"Playwright is not installed yet. In {WorkDirectory} run: {InstallCommand}");
        }

        return new PlaywrightEnvironmentStatus(true, "Playwright Ready", $"Node {node.Output.Trim()} · {WorkDirectory}");
    }

    public async Task<ReviewOperationResult> QueueManualRunAsync(int prId, string userId, CancellationToken cancellationToken = default)
    {
        if (!await CanTriggerAsync(userId, prId, cancellationToken))
        {
            return ReviewOperationResult.Fail("Only the Owner, a TeamLead, or the assigned reviewer can run Staging QA.");
        }

        return await QueueRunAsync(prId, StagingQaTriggers.Manual, applyTrivialFilter: false, cancellationToken);
    }

    public async Task TryAutoQueueAsync(int prId, string triggeredBy, CancellationToken cancellationToken = default)
    {
        try
        {
            var settings = await reviews.GetSettingsEntityAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(settings.StagingBaseUrl))
            {
                return;
            }

            var enabled = triggeredBy switch
            {
                StagingQaTriggers.PrMerged => settings.StagingQaAutoOnMerge,
                StagingQaTriggers.PrApproved => settings.StagingQaAutoOnApprove,
                _ => false
            };
            if (!enabled)
            {
                return;
            }

            await QueueRunAsync(prId, triggeredBy, applyTrivialFilter: true, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not auto-queue Staging QA for PR {PrId}", prId);
        }
    }

    private async Task<ReviewOperationResult> QueueRunAsync(int prId, string triggeredBy, bool applyTrivialFilter, CancellationToken cancellationToken)
    {
        var pr = await db.PullRequests.Include(p => p.Repository).FirstOrDefaultAsync(p => p.Id == prId, cancellationToken);
        if (pr is null)
        {
            return ReviewOperationResult.Fail("Pull request not found.");
        }

        var settings = await reviews.GetSettingsEntityAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(settings.StagingBaseUrl) || !TryNormalizeBaseUrl(settings.StagingBaseUrl, out var stagingUrl))
        {
            return ReviewOperationResult.Fail("Set a Staging Base URL in Reviews → Setup before running Staging QA.");
        }

        var busy = await db.StagingQaRuns.AnyAsync(
            r => r.PullRequestRecordId == prId && (r.Status == StagingQaStatuses.Queued || r.Status == StagingQaStatuses.Running),
            cancellationToken);
        if (busy)
        {
            return ReviewOperationResult.Fail("Staging QA is already queued or running for this PR.");
        }

        var run = new StagingQaRun
        {
            Id = Guid.NewGuid(),
            PullRequestRecordId = pr.Id,
            Status = StagingQaStatuses.Queued,
            TriggeredBy = triggeredBy,
            StagingUrl = stagingUrl,
            CreatedAtUtc = DateTime.UtcNow
        };

        if (applyTrivialFilter)
        {
            IReadOnlyList<GitHubPrFileDto> files = [];
            string? error = "Repository missing.";
            if (pr.Repository is not null)
            {
                (files, error) = await github.GetPullRequestFilesAsync(pr.Repository, pr.PrNumber, settings.GitHubToken, cancellationToken);
            }

            if (error is null && files.Count > 0 && files.All(f => IsTrivialPath(f.Filename)))
            {
                run.Status = StagingQaStatuses.Skipped;
                run.CompletedAtUtc = DateTime.UtcNow;
                run.ErrorMessage = "Skipped: the PR only changes docs, styles, images, or lockfiles.";
                db.StagingQaRuns.Add(run);
                await db.SaveChangesAsync(cancellationToken);
                notifier.NotifyChanged();
                return ReviewOperationResult.Success("Staging QA skipped for a docs/styles-only PR.");
            }
        }

        db.StagingQaRuns.Add(run);
        await db.SaveChangesAsync(cancellationToken);
        queue.Enqueue(run.Id);
        notifier.NotifyChanged();
        return ReviewOperationResult.Success("Staging QA queued.");
    }

    public static bool IsTrivialPath(string path)
    {
        var name = path.Replace('\\', '/').Trim();
        var file = name.Contains('/') ? name[(name.LastIndexOf('/') + 1)..] : name;
        var lower = file.ToLowerInvariant();
        if (lower is "package-lock.json" or "yarn.lock" or "pnpm-lock.yaml" or "packages.lock.json" or "composer.lock" or "cargo.lock")
        {
            return true;
        }

        var ext = Path.GetExtension(lower);
        return ext is ".md" or ".markdown" or ".txt" or ".css" or ".scss" or ".sass" or ".png" or ".svg" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".ico";
    }

    public async Task ExecuteRunAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        var run = await db.StagingQaRuns.FirstOrDefaultAsync(r => r.Id == runId, cancellationToken);
        if (run is null || run.Status is StagingQaStatuses.Skipped or StagingQaStatuses.Passed or StagingQaStatuses.Failed or StagingQaStatuses.Error)
        {
            return;
        }

        run.Status = StagingQaStatuses.Running;
        run.StartedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        notifier.NotifyChanged();

        try
        {
            await ExecuteCoreAsync(run, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            run.Status = StagingQaStatuses.Error;
            run.ErrorMessage = "Staging QA stopped because the server is shutting down.";
            run.CompletedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Staging QA run {RunId} errored", runId);
            run.Status = StagingQaStatuses.Error;
            run.ErrorMessage = Short(ex.Message, 1500);
            run.CompletedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(CancellationToken.None);
        }

        notifier.NotifyChanged();
        await ReportAsync(run, cancellationToken.IsCancellationRequested ? CancellationToken.None : cancellationToken);
    }

    private async Task ExecuteCoreAsync(StagingQaRun run, CancellationToken cancellationToken)
    {
        var pr = await db.PullRequests.Include(p => p.Repository).FirstOrDefaultAsync(p => p.Id == run.PullRequestRecordId, cancellationToken);
        if (pr is null)
        {
            Fail(run, StagingQaStatuses.Error, "Pull request not found.");
            await db.SaveChangesAsync(cancellationToken);
            return;
        }

        var settings = await reviews.GetSettingsEntityAsync(cancellationToken);
        if (!TryNormalizeBaseUrl(settings.StagingBaseUrl, out var stagingUrl))
        {
            Fail(run, StagingQaStatuses.Error, "Staging Base URL is missing or invalid.");
            await db.SaveChangesAsync(cancellationToken);
            return;
        }

        run.StagingUrl = stagingUrl;
        var envStatus = await DetectPlaywrightAsync(cancellationToken);
        if (!envStatus.Ready)
        {
            Fail(run, StagingQaStatuses.Error, envStatus.Detail);
            await db.SaveChangesAsync(cancellationToken);
            return;
        }

        IReadOnlyList<GitHubPrFileDto> files = [];
        if (pr.Repository is not null)
        {
            var fetched = await github.GetPullRequestFilesAsync(pr.Repository, pr.PrNumber, settings.GitHubToken, cancellationToken);
            if (fetched.Error is null)
            {
                files = fetched.Files;
            }
        }

        var loginPath = string.IsNullOrWhiteSpace(settings.StagingLoginPath) ? "/login" : settings.StagingLoginPath.Trim();
        var shopifyConfigured = !string.IsNullOrWhiteSpace(settings.StagingShopifyWebhookSecret);
        string spec;
        if (AiCodeReviewService.HasAi(settings))
        {
            try
            {
                spec = await GenerateSpecAsync(settings, pr, files, stagingUrl, loginPath, shopifyConfigured, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "AI spec generation failed for Staging QA {RunId}; using the fallback spec.", run.Id);
                spec = BuildFallbackSpec(loginPath);
            }
        }
        else
        {
            spec = BuildFallbackSpec(loginPath);
        }

        spec = ExtractSpec(spec);
        var guard = ValidateGeneratedSpec(spec, stagingUrl);
        if (!guard.Ok)
        {
            logger.LogWarning("Generated Staging QA spec rejected for {RunId}: {Error}", run.Id, guard.Error);
            spec = BuildFallbackSpec(loginPath);
            guard = ValidateGeneratedSpec(spec, stagingUrl);
            if (!guard.Ok)
            {
                Fail(run, StagingQaStatuses.Error, "Generated spec was rejected: " + guard.Error);
                await db.SaveChangesAsync(cancellationToken);
                return;
            }
        }

        run.GeneratedSpecCode = spec;
        await db.SaveChangesAsync(cancellationToken);

        var work = Path.Combine(WorkDirectory, run.Id.ToString("N"));
        Directory.CreateDirectory(work);
        PrepareWorkspace(work, stagingUrl);

        string? storageState = null;
        if (!string.IsNullOrWhiteSpace(settings.StagingTestEmail) && !string.IsNullOrWhiteSpace(settings.StagingTestPassword))
        {
            storageState = await TryBootstrapLoginAsync(work, stagingUrl, loginPath, settings.StagingTestEmail!, settings.StagingTestPassword!, cancellationToken);
        }

        var outcome = await RunPlaywrightAsync(work, spec, storageState, settings.StagingShopifyWebhookSecret, cancellationToken);
        if (!outcome.Passed && run.RetryCount == 0 && AiCodeReviewService.HasAi(settings) && IsSelectorFailure(outcome.CombinedOutput))
        {
            try
            {
                var fixedSpec = ExtractSpec(await RepairSpecAsync(settings, spec, outcome.CombinedOutput, stagingUrl, cancellationToken));
                var fixedGuard = ValidateGeneratedSpec(fixedSpec, stagingUrl);
                if (fixedGuard.Ok)
                {
                    run.RetryCount = 1;
                    run.GeneratedSpecCode = fixedSpec;
                    spec = fixedSpec;
                    await db.SaveChangesAsync(cancellationToken);
                    outcome = await RunPlaywrightAsync(work, spec, storageState, settings.StagingShopifyWebhookSecret, cancellationToken);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Staging QA selector retry failed for {RunId}", run.Id);
            }
        }

        ApplyOutcome(run, outcome);
        await db.SaveChangesAsync(cancellationToken);
    }

    private void ApplyOutcome(StagingQaRun run, PlaywrightOutcome outcome)
    {
        run.RawReportJson = Short(outcome.ReportJson, 200_000);
        run.TotalTests = outcome.Report.Total;
        run.PassedTests = outcome.Report.Passed;
        run.FailedTests = outcome.Report.Failed;
        run.ScreenshotPathsJson = JsonSerializer.Serialize(CopyScreenshots(run.Id, outcome.WorkDirectory, outcome.Report.ScreenshotFiles));
        run.CompletedAtUtc = DateTime.UtcNow;

        if (outcome.TimedOut)
        {
            run.Status = StagingQaStatuses.Error;
            run.ErrorMessage = "Playwright exceeded the 90 second limit and was stopped.";
            return;
        }

        if (outcome.LaunchError is not null)
        {
            run.Status = StagingQaStatuses.Error;
            run.ErrorMessage = Short(outcome.LaunchError, 1500);
            return;
        }

        if (outcome.Report.Total == 0 && !outcome.Passed)
        {
            run.Status = StagingQaStatuses.Error;
            run.ErrorMessage = Short(string.IsNullOrWhiteSpace(outcome.CombinedOutput) ? "Playwright produced no test report." : outcome.CombinedOutput, 1500);
            return;
        }

        if (outcome.Passed && outcome.Report.Failed == 0)
        {
            run.Status = StagingQaStatuses.Passed;
            run.ErrorMessage = null;
            return;
        }

        run.Status = StagingQaStatuses.Failed;
        run.ErrorMessage = Short(outcome.Report.CombinedErrors, 1500);
    }

    private static void Fail(StagingQaRun run, string status, string message)
    {
        run.Status = status;
        run.ErrorMessage = Short(message, 1500);
        run.CompletedAtUtc = DateTime.UtcNow;
    }

    public static (bool Ok, string? Error) ValidateGeneratedSpec(string? spec, string? stagingBaseUrl)
    {
        if (string.IsNullOrWhiteSpace(spec))
        {
            return (false, "The spec is empty.");
        }

        if (!spec.Contains("@playwright/test", StringComparison.Ordinal) || !spec.Contains("test(", StringComparison.Ordinal))
        {
            return (false, "The spec must import @playwright/test and contain test(.");
        }

        var scrubbed = spec
            .Replace("process.env.STAGING_SHOPIFY_SECRET", "SHOPIFY_SECRET", StringComparison.Ordinal)
            .Replace("process.env[\"STAGING_SHOPIFY_SECRET\"]", "SHOPIFY_SECRET", StringComparison.Ordinal)
            .Replace("process.env['STAGING_SHOPIFY_SECRET']", "SHOPIFY_SECRET", StringComparison.Ordinal);
        foreach (var token in ForbiddenTokens)
        {
            if (scrubbed.Contains(token, StringComparison.Ordinal))
            {
                return (false, $"The spec uses a forbidden token: {token}");
            }
        }

        if (scrubbed.Contains("file://", StringComparison.OrdinalIgnoreCase))
        {
            return (false, "The spec must not open file:// URLs.");
        }

        if (!TryNormalizeBaseUrl(stagingBaseUrl, out var normalized) || !Uri.TryCreate(normalized, UriKind.Absolute, out var staging))
        {
            return (false, "Staging Base URL is missing or invalid.");
        }

        var stagingLocal = IsLocalHost(staging.Host);
        foreach (Match match in UrlRx.Matches(spec))
        {
            var raw = match.Value.TrimEnd('.', ',', ';', ':');
            if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri))
            {
                continue;
            }

            if (string.Equals(uri.Host, staging.Host, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (IsLocalHost(uri.Host) && stagingLocal)
            {
                continue;
            }

            return (false, $"The spec contains a URL outside the staging host: {uri.Host}");
        }

        return (true, null);
    }

    private static bool IsLocalHost(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
        host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
        host.Equals("::1", StringComparison.OrdinalIgnoreCase);

    public static bool TryNormalizeBaseUrl(string? value, out string normalized)
    {
        normalized = "";
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim().TrimEnd('/');
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(uri.Host))
        {
            return false;
        }

        normalized = trimmed;
        return true;
    }

    public static bool IsSelectorFailure(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return false;
        }

        return output.Contains("waiting for locator", StringComparison.OrdinalIgnoreCase)
            || output.Contains("strict mode violation", StringComparison.OrdinalIgnoreCase)
            || output.Contains("SyntaxError", StringComparison.OrdinalIgnoreCase);
    }

    public static string BuildFallbackSpec(string? loginPath)
    {
        var login = string.IsNullOrWhiteSpace(loginPath) ? "/login" : loginPath.Trim();
        if (!login.StartsWith('/'))
        {
            login = "/" + login;
        }

        var loginLiteral = JsonSerializer.Serialize(login);
        return FallbackSpecTemplate.Replace("__LOGIN__", loginLiteral, StringComparison.Ordinal);
    }

    private const string FallbackSpecTemplate = "import { test, expect } from '@playwright/test';\n\ntest('staging route loads without server or console errors', async ({ page }) => {\n  const serverErrors = [];\n  const consoleErrors = [];\n  page.on('response', (response) => {\n    if (response.status() >= 500) serverErrors.push(response.status() + ' ' + response.url());\n  });\n  page.on('pageerror', (error) => consoleErrors.push(String(error)));\n  page.on('console', (message) => {\n    if (message.type() === 'error') consoleErrors.push(message.text());\n  });\n\n  const response = await page.goto('/');\n  expect(response, 'navigation should return a response').toBeTruthy();\n  expect(response.status(), 'primary route should not be 5xx').toBeLessThan(500);\n  await page.waitForTimeout(800);\n  expect(serverErrors, serverErrors.join('\\n')).toEqual([]);\n  expect(consoleErrors, consoleErrors.join('\\n')).toEqual([]);\n});\n\ntest('login page or primary route is reachable', async ({ page }) => {\n  const response = await page.goto(__LOGIN__);\n  expect(response, 'login navigation should return a response').toBeTruthy();\n  expect(response.status(), 'login route should not be 5xx').toBeLessThan(500);\n});\n\ntest('rapid double-click on the primary action stays safe', async ({ page }) => {\n  const serverErrors = [];\n  page.on('response', (response) => {\n    if (response.status() >= 500) serverErrors.push(response.status() + ' ' + response.url());\n  });\n  await page.goto('/');\n  const button = page.getByRole('button', { name: /generate|save|submit|sign in|log in|continue/i }).first();\n  if (await button.count() === 0) {\n    return;\n  }\n\n  await Promise.all([\n    button.click({ timeout: 5000 }).catch(() => {}),\n    button.click({ timeout: 5000 }).catch(() => {}),\n  ]);\n  await page.waitForTimeout(1200);\n  expect(serverErrors, serverErrors.join('\\n')).toEqual([]);\n});\n";

    private async Task<string> GenerateSpecAsync(
        ReviewSettings settings,
        PullRequestRecord pr,
        IReadOnlyList<GitHubPrFileDto> files,
        string stagingUrl,
        string loginPath,
        bool shopifyConfigured,
        CancellationToken cancellationToken)
    {
        var system = "You write one Playwright test file for staging QA. Reply with JSON only: {\"spec\":\"<javascript source>\"}.\nThe source must be a complete @playwright/test spec (import { test, expect } from '@playwright/test').\nUse relative paths with the configured baseURL. Do not hardcode hosts other than the staging host.\nDo not use fs, child_process, os, net, eval, or process.env, except process.env.STAGING_SHOPIFY_SECRET when Shopify checks are requested.\nNever put the Shopify secret itself in the spec.\nCover:\n1. Happy path: the affected route loads, zero console errors, zero 5xx responses.\n2. Double-click / idempotency: Promise.all([btn.click(), btn.click()]) on primary mutation buttons like Generate/Save/Submit, and verify there is no duplicate POST and no 500.\n3. Slow network / race: use page.route() to delay the first matching API response by about 2000ms while triggering a second action, and verify stale data does not overwrite newer state.\n4. Backend API edge cases with the request fixture: validation, unauthorized, malformed input.\n5. Only if Shopify webhook signing is configured: send a signed X-Shopify-Hmac-Sha256 webhook twice and expect idempotent handling, then send an invalid HMAC and expect 401. Compute HMAC with crypto.createHmac('sha256', process.env.STAGING_SHOPIFY_SECRET) or Web Crypto. Read the secret only from STAGING_SHOPIFY_SECRET.\nKeep the spec focused on the changed files. Prefer role and label locators.";
        var user = new StringBuilder();
        user.AppendLine("PR title: " + pr.Title);
        user.AppendLine("PR description:");
        user.AppendLine(Short(pr.Description, 4000));
        user.AppendLine("StagingBaseUrl: " + stagingUrl);
        user.AppendLine("StagingLoginPath: " + loginPath);
        user.AppendLine("Shopify webhook secret configured: " + (shopifyConfigured ? "yes" : "no"));
        user.AppendLine("Changed files and diff:");
        user.AppendLine(BuildDiff(files));
        var json = await CallModelAsync(settings, system, user.ToString(), cancellationToken);
        return ExtractSpec(json);
    }

    private async Task<string> RepairSpecAsync(ReviewSettings settings, string spec, string error, string stagingUrl, CancellationToken cancellationToken)
    {
        var system = "You fix a Playwright spec that failed because of a locator, selector, or syntax error.\nReply with JSON only: {\"spec\":\"<javascript source>\"}.\nKeep the same test intent. Do not add fs, child_process, or process.env except process.env.STAGING_SHOPIFY_SECRET.\nDo not hardcode hosts other than the staging host.";
        var user = $"StagingBaseUrl: {stagingUrl}\n\nError:\n{Short(error, 6000)}\n\nSpec:\n{spec}";
        var json = await CallModelAsync(settings, system, user, cancellationToken);
        return ExtractSpec(json);
    }

    private async Task<string?> SummarizeFailureAsync(ReviewSettings settings, StagingQaRun run, StagingQaReport report, CancellationToken cancellationToken)
    {
        if (!AiCodeReviewService.HasAi(settings))
        {
            return null;
        }

        try
        {
            var system = "You explain a failed staging QA run to developers. Reply with JSON only: {\"summary\":\"3 to 5 short plain-English lines\"}. No markdown headings.";
            var user = $"Failed tests: {string.Join("; ", report.FailedTitles)}\nErrors:\n{Short(report.CombinedErrors, 4000)}\nStaging: {run.StagingUrl}";
            var json = await CallModelAsync(settings, system, user, cancellationToken);
            using var doc = JsonDocument.Parse(ExtractJsonObject(json) ?? json);
            if (doc.RootElement.TryGetProperty("summary", out var summary) && summary.ValueKind == JsonValueKind.String)
            {
                return summary.GetString();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not summarize Staging QA failure {RunId}", run.Id);
        }

        return null;
    }

    private static string BuildDiff(IReadOnlyList<GitHubPrFileDto> files)
    {
        var sb = new StringBuilder();
        foreach (var file in files)
        {
            sb.Append("FILE ").Append(file.Filename).Append(" (").Append(file.Status).Append(" +").Append(file.Additions).Append(" -").Append(file.Deletions).AppendLine(")");
            if (!string.IsNullOrWhiteSpace(file.Patch))
            {
                sb.AppendLine(file.Patch);
            }

            if (sb.Length > MaxDiffChars)
            {
                sb.Length = MaxDiffChars;
                sb.AppendLine("\n[diff truncated]");
                break;
            }
        }

        return sb.Length == 0 ? "(no diff available)" : sb.ToString();
    }

    public static string ExtractSpec(string content)
    {
        var trimmed = content.Trim();
        if (trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNl = trimmed.IndexOf('\n');
            var lastFence = trimmed.LastIndexOf("```", StringComparison.Ordinal);
            if (firstNl > 0 && lastFence > firstNl)
            {
                trimmed = trimmed[(firstNl + 1)..lastFence].Trim();
            }
        }

        if (trimmed.StartsWith('{'))
        {
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                if (doc.RootElement.TryGetProperty("spec", out var spec) && spec.ValueKind == JsonValueKind.String)
                {
                    return spec.GetString()?.Trim() ?? "";
                }
            }
            catch (JsonException)
            {
            }
        }

        return trimmed;
    }

    private async Task<string> CallModelAsync(ReviewSettings settings, string system, string user, CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient(AiCodeReviewService.HttpClientName);
        var key = settings.AiApiKey!.Trim();
        var model = string.IsNullOrWhiteSpace(settings.AiModel) ? "gpt-4.1-mini" : settings.AiModel.Trim();
        HttpRequestMessage request;
        var gemini = string.Equals(settings.AiProvider, ReviewAiProviders.Gemini, StringComparison.OrdinalIgnoreCase);

        if (gemini)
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
                throw new InvalidOperationException($"AI provider returned HTTP {(int)response.StatusCode}.");
            }

            using var doc = JsonDocument.Parse(text);
            string? content = gemini
                ? doc.RootElement.GetProperty("candidates")[0].GetProperty("content").GetProperty("parts")[0].GetProperty("text").GetString()
                : doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();
            return content ?? "";
        }
    }

    private static void PrepareWorkspace(string work, string stagingUrl)
    {
        Directory.CreateDirectory(Path.Combine(work, "tests"));
        Directory.CreateDirectory(WorkDirectory);
        var rootPackage = Path.Combine(WorkDirectory, "package.json");
        if (!File.Exists(rootPackage))
        {
            File.WriteAllText(rootPackage, "{\"name\":\"allinone-playwright-qa\",\"private\":true,\"type\":\"module\"}");
        }

        var link = Path.Combine(work, "node_modules");
        var sharedModules = Path.Combine(WorkDirectory, "node_modules");
        if (Directory.Exists(sharedModules) && !Directory.Exists(link) && !File.Exists(link))
        {
            try
            {
                Directory.CreateSymbolicLink(link, sharedModules);
            }
            catch (Exception)
            {
                // Windows may deny symlink creation; NODE_PATH is set when launching.
            }
        }

        var config = PlaywrightConfigTemplate.Replace("__BASEURL__", JsonSerializer.Serialize(stagingUrl), StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(work, "playwright.config.mjs"), config);
        File.WriteAllText(Path.Combine(work, "package.json"), "{\"name\":\"allinone-playwright-qa-run\",\"private\":true,\"type\":\"module\"}");
    }

    private const string PlaywrightConfigTemplate = "import { defineConfig } from '@playwright/test';\n\nexport default defineConfig({\n  testDir: './tests',\n  timeout: 30000,\n  fullyParallel: false,\n  workers: 1,\n  reporter: [['json', { outputFile: 'report.json' }]],\n  outputDir: './test-results',\n  use: {\n    baseURL: __BASEURL__,\n    screenshot: 'only-on-failure',\n    headless: true,\n  },\n});\n";
    private const string LoginBootstrapScript = "import { chromium } from '@playwright/test';\n\nconst base = process.env.STAGING_BASE_URL;\nconst loginPath = process.env.STAGING_LOGIN_PATH || '/login';\nconst email = process.env.STAGING_TEST_EMAIL || '';\nconst password = process.env.STAGING_TEST_PASSWORD || '';\nconst browser = await chromium.launch({ headless: true });\nconst page = await browser.newPage();\nconst target = new URL(loginPath, base.endsWith('/') ? base : base + '/').toString();\nawait page.goto(target, { waitUntil: 'domcontentloaded', timeout: 30000 });\nconst emailBox = page.locator('input[type=\"email\"], input[name=\"email\"], input[name=\"Email\"], input[autocomplete=\"username\"]').first();\nconst passwordBox = page.locator('input[type=\"password\"]').first();\nawait emailBox.fill(email, { timeout: 10000 });\nawait passwordBox.fill(password, { timeout: 10000 });\nconst submit = page.locator('button[type=\"submit\"], input[type=\"submit\"]').first();\nawait submit.click({ timeout: 10000 });\nawait page.waitForLoadState('networkidle', { timeout: 15000 }).catch(() => {});\nawait page.context().storageState({ path: 'storageState.json' });\nawait browser.close();\n";

    private async Task<string?> TryBootstrapLoginAsync(
        string work,
        string stagingUrl,
        string loginPath,
        string email,
        string password,
        CancellationToken cancellationToken)
    {
        await File.WriteAllTextAsync(Path.Combine(work, "login-bootstrap.mjs"), LoginBootstrapScript, cancellationToken);
        var result = await RunNodeAsync(work, ["login-bootstrap.mjs"], new Dictionary<string, string?>
        {
            ["STAGING_BASE_URL"] = stagingUrl,
            ["STAGING_LOGIN_PATH"] = loginPath,
            ["STAGING_TEST_EMAIL"] = email,
            ["STAGING_TEST_PASSWORD"] = password
        }, cancellationToken);

        var state = Path.Combine(work, "storageState.json");
        if (result.ExitCode == 0 && File.Exists(state))
        {
            return state;
        }

        logger.LogWarning("Staging login bootstrap did not produce storageState.json: {Output}", Short(result.Output, 500));
        return null;
    }

    private async Task<PlaywrightOutcome> RunPlaywrightAsync(
        string work,
        string spec,
        string? storageState,
        string? shopifySecret,
        CancellationToken cancellationToken)
    {
        var specPath = Path.Combine(work, "tests", "pr.spec.js");
        await File.WriteAllTextAsync(specPath, spec, cancellationToken);
        var reportPath = Path.Combine(work, "report.json");
        if (File.Exists(reportPath))
        {
            File.Delete(reportPath);
        }

        var results = Path.Combine(work, "test-results");
        if (Directory.Exists(results))
        {
            Directory.Delete(results, true);
        }

        if (storageState is not null)
        {
            var configPath = Path.Combine(work, "playwright.config.mjs");
            var config = await File.ReadAllTextAsync(configPath, cancellationToken);
            if (!config.Contains("storageState", StringComparison.Ordinal))
            {
                config = config.Replace("headless: true,", "headless: true,\n    storageState: 'storageState.json',", StringComparison.Ordinal);
                await File.WriteAllTextAsync(configPath, config, cancellationToken);
            }
        }

        var args = new List<string> { "playwright", "test", "tests/pr.spec.js", "--config=playwright.config.mjs", "--reporter=json" };
        var extraEnv = new Dictionary<string, string?>
        {
            ["PLAYWRIGHT_JSON_OUTPUT_NAME"] = reportPath,
            ["NODE_PATH"] = Path.Combine(WorkDirectory, "node_modules")
        };
        if (!string.IsNullOrWhiteSpace(shopifySecret))
        {
            extraEnv[ShopifySecretEnv] = shopifySecret;
        }

        var launched = await RunNpxPlaywrightAsync(work, args, extraEnv, cancellationToken);
        var reportJson = File.Exists(reportPath) ? await File.ReadAllTextAsync(reportPath, cancellationToken) : ExtractJsonObject(launched.Output);
        var report = ParseReport(reportJson, launched.Output);
        var passed = launched.Started && !launched.TimedOut && launched.ExitCode == 0 && report.Failed == 0 && report.Total > 0;
        return new PlaywrightOutcome(work, passed, launched.TimedOut, launched.Started ? null : launched.Output, reportJson, report, launched.Output);
    }

    public static StagingQaReport ParseReport(string? reportJson, string? fallbackOutput = null)
    {
        var failedTitles = new List<string>();
        var errorLines = new List<string>();
        var screenshots = new List<string>();
        var total = 0;
        var passed = 0;
        var failed = 0;

        if (!string.IsNullOrWhiteSpace(reportJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(reportJson);
                WalkSuites(doc.RootElement, failedTitles, errorLines, screenshots, ref total, ref passed, ref failed);
                if (doc.RootElement.TryGetProperty("stats", out var stats))
                {
                    var expected = ReadInt(stats, "expected");
                    var unexpected = ReadInt(stats, "unexpected");
                    var flaky = ReadInt(stats, "flaky");
                    var skipped = ReadInt(stats, "skipped");
                    if (expected + unexpected + flaky + skipped > 0)
                    {
                        passed = expected + flaky;
                        failed = unexpected;
                        total = passed + failed + skipped;
                    }
                }
            }
            catch (JsonException)
            {
            }
        }

        if (errorLines.Count == 0 && !string.IsNullOrWhiteSpace(fallbackOutput))
        {
            errorLines.Add(Short(fallbackOutput, 2000));
        }

        var combined = string.Join("\n", errorLines.Where(l => !string.IsNullOrWhiteSpace(l)));
        return new StagingQaReport(total, passed, failed, failedTitles, errorLines, screenshots, combined);
    }

    private static void WalkSuites(JsonElement node, List<string> failedTitles, List<string> errorLines, List<string> screenshots, ref int total, ref int passed, ref int failed)
    {
        if (node.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (node.TryGetProperty("suites", out var suites) && suites.ValueKind == JsonValueKind.Array)
        {
            foreach (var suite in suites.EnumerateArray())
            {
                WalkSuites(suite, failedTitles, errorLines, screenshots, ref total, ref passed, ref failed);
            }
        }

        if (!node.TryGetProperty("specs", out var specs) || specs.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var spec in specs.EnumerateArray())
        {
            var title = spec.TryGetProperty("title", out var titleEl) ? titleEl.GetString() ?? "test" : "test";
            if (!spec.TryGetProperty("tests", out var tests) || tests.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var test in tests.EnumerateArray())
            {
                total++;
                var status = test.TryGetProperty("status", out var statusEl) ? statusEl.GetString() : null;
                var ok = string.Equals(status, "expected", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(status, "flaky", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(status, "skipped", StringComparison.OrdinalIgnoreCase);
                if (ok)
                {
                    passed++;
                    continue;
                }

                failed++;
                failedTitles.Add(title);
                if (!test.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var result in results.EnumerateArray())
                {
                    if (result.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object &&
                        error.TryGetProperty("message", out var message))
                    {
                        errorLines.Add(StripAnsi(message.GetString() ?? ""));
                    }

                    if (result.TryGetProperty("attachments", out var attachments) && attachments.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var attachment in attachments.EnumerateArray())
                        {
                            var path = attachment.TryGetProperty("path", out var pathEl) ? pathEl.GetString() : null;
                            if (!string.IsNullOrWhiteSpace(path) && path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                            {
                                screenshots.Add(path);
                            }
                        }
                    }
                }
            }
        }
    }

    private static int ReadInt(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var value) && value.TryGetInt32(out var n) ? n : 0;

    private List<string> CopyScreenshots(Guid runId, string work, IReadOnlyList<string> reported)
    {
        var destDir = Path.Combine(environment.WebRootPath ?? Path.Combine(environment.ContentRootPath, "wwwroot"), "qa-screenshots", runId.ToString("N"));
        Directory.CreateDirectory(destDir);
        var sources = new List<string>();
        foreach (var path in reported)
        {
            if (File.Exists(path))
            {
                sources.Add(path);
            }
        }

        var results = Path.Combine(work, "test-results");
        if (Directory.Exists(results))
        {
            sources.AddRange(Directory.GetFiles(results, "*.png", SearchOption.AllDirectories));
        }

        var urls = new List<string>();
        var index = 1;
        foreach (var source in sources.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var name = $"failure-{index}.png";
            File.Copy(source, Path.Combine(destDir, name), overwrite: true);
            urls.Add($"/qa-screenshots/{runId:N}/{name}");
            index++;
        }

        return urls;
    }

    private async Task ReportAsync(StagingQaRun run, CancellationToken cancellationToken)
    {
        if (run.Status is StagingQaStatuses.Skipped or StagingQaStatuses.Queued or StagingQaStatuses.Running)
        {
            return;
        }

        var pr = await db.PullRequests.Include(p => p.Repository).FirstOrDefaultAsync(p => p.Id == run.PullRequestRecordId, cancellationToken);
        if (pr is null)
        {
            return;
        }

        if (!pr.AnnouncementMessageId.HasValue)
        {
            await reviews.AnnouncePullRequestAsync(pr.Id, null, null, cancellationToken);
            await db.Entry(pr).ReloadAsync(cancellationToken);
        }

        if (run.Status == StagingQaStatuses.Passed)
        {
            await reviews.PostThreadReplyAsync(pr, null, $"✅ Staging QA Passed ({run.PassedTests}/{run.TotalTests} tests) on {run.StagingUrl}", cancellationToken);
            return;
        }

        var shots = ReadShots(run.ScreenshotPathsJson);
        if (run.Status == StagingQaStatuses.Error)
        {
            var errorBody = $"⚠️ Staging QA could not finish on {run.StagingUrl}\n{run.ErrorMessage}";
            await reviews.PostThreadReplyAsync(pr, null, errorBody, cancellationToken);
            return;
        }

        var settings = await reviews.GetSettingsEntityAsync(cancellationToken);
        var report = ParseReport(run.RawReportJson, run.ErrorMessage);
        var summary = await SummarizeFailureAsync(settings, run, report, cancellationToken);
        if (string.IsNullOrWhiteSpace(summary))
        {
            summary = BuildStructuredSummary(run, report);
        }

        run.AiSummaryMarkdown = Short(summary, 4000);
        await db.SaveChangesAsync(cancellationToken);

        var body = new StringBuilder();
        body.AppendLine($"❌ Staging QA Failed ({run.PassedTests}/{run.TotalTests} tests) on {run.StagingUrl}");
        body.AppendLine(summary.Trim());
        foreach (var shot in shots)
        {
            body.AppendLine(shot);
        }

        await reviews.PostThreadReplyAsync(pr, null, body.ToString().Trim(), cancellationToken);
        notifier.NotifyChanged();
    }

    private static string BuildStructuredSummary(StagingQaRun run, StagingQaReport report)
    {
        var lines = new List<string>();
        if (report.FailedTitles.Count > 0)
        {
            lines.Add("Failed: " + string.Join("; ", report.FailedTitles.Take(4)));
        }

        foreach (var line in report.ErrorLines.SelectMany(e => e.Split('\n')).Select(e => e.Trim()).Where(e => e.Length > 0).Take(4))
        {
            lines.Add(Short(line, 240));
        }

        if (lines.Count == 0 && !string.IsNullOrWhiteSpace(run.ErrorMessage))
        {
            lines.Add(run.ErrorMessage);
        }

        return string.Join("\n", lines.Take(5));
    }

    private static IReadOnlyList<string> ReadShots(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<string>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static StagingQaRunView ToView(StagingQaRun run) => new(
        run.Id,
        run.PullRequestRecordId,
        run.Status,
        run.TriggeredBy,
        run.StagingUrl,
        run.GeneratedSpecCode,
        run.TotalTests,
        run.PassedTests,
        run.FailedTests,
        run.RetryCount,
        run.AiSummaryMarkdown,
        ReadShots(run.ScreenshotPathsJson),
        run.ErrorMessage,
        run.StartedAtUtc,
        run.CompletedAtUtc,
        run.CreatedAtUtc);

    private async Task<ProcessResult> RunNpxPlaywrightAsync(string work, IReadOnlyList<string> playwrightArgs, Dictionary<string, string?> extraEnv, CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsWindows())
        {
            var command = "npx --no-install " + string.Join(" ", playwrightArgs.Select(QuoteCmd));
            return await RunProcessAsync("cmd.exe", ["/c", command], work, extraEnv, cancellationToken);
        }

        var args = new List<string> { "--no-install" };
        args.AddRange(playwrightArgs);
        return await RunProcessAsync("npx", args, work, extraEnv, cancellationToken);
    }

    private async Task<ProcessResult> RunNodeAsync(string work, IReadOnlyList<string> args, Dictionary<string, string?> extraEnv, CancellationToken cancellationToken) =>
        await RunProcessAsync("node", args, work, extraEnv, cancellationToken);

    private static async Task<ProcessResult> TryRunAsync(string file, string args, string work, int timeoutMs, CancellationToken cancellationToken)
    {
        try
        {
            return await RunProcessAsync(file, [args], work, new Dictionary<string, string?>(), cancellationToken, timeoutMs);
        }
        catch (Exception ex)
        {
            return new ProcessResult(false, -1, false, ex.Message);
        }
    }

    private static async Task<ProcessResult> RunProcessAsync(
        string fileName,
        IReadOnlyList<string> args,
        string work,
        Dictionary<string, string?> extraEnv,
        CancellationToken cancellationToken,
        int timeoutMs = ProcessTimeoutSeconds * 1000)
    {
        Directory.CreateDirectory(work);
        var start = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = work,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        foreach (var pair in extraEnv)
        {
            if (pair.Value is null)
            {
                start.Environment.Remove(pair.Key);
            }
            else
            {
                start.Environment[pair.Key] = pair.Value;
            }
        }

        using var process = new Process { StartInfo = start };
        try
        {
            if (!process.Start())
            {
                return new ProcessResult(false, -1, false, $"Could not start {fileName}.");
            }
        }
        catch (Exception ex)
        {
            return new ProcessResult(false, -1, false, $"Could not start {fileName}: {ex.Message}. If Node.js / Playwright is missing, run: {InstallCommand}");
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(timeoutMs);
        var timedOut = false;
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            timedOut = !cancellationToken.IsCancellationRequested;
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception)
            {
            }

            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
        }

        var stdout = await stdoutTask;
        var stderr = await stderrTask;
        var output = (stdout + "\n" + stderr).Trim();
        if (timedOut)
        {
            output = "Playwright exceeded the 90 second limit and was stopped.\n" + output;
        }

        return new ProcessResult(true, timedOut ? -1 : process.ExitCode, timedOut, output);
    }

    private static string QuoteCmd(string value) =>
        value.Contains(' ') || value.Contains('"') ? "\"" + value.Replace("\"", "\\\"") + "\"" : value;

    private static string WorkDirectoryOrTemp()
    {
        try
        {
            Directory.CreateDirectory(WorkDirectory);
            return WorkDirectory;
        }
        catch (Exception)
        {
            return Path.GetTempPath();
        }
    }

    private static string? ExtractJsonObject(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start >= 0 && end > start)
        {
            return text[start..(end + 1)];
        }
        return null;
    }

    private static string StripAnsi(string value) => Regex.Replace(value, @"\x1B\[[0-9;]*[A-Za-z]", "");

    private static string Short(string? value, int max)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "";
        }

        return value.Length <= max ? value : value[..max];
    }

    private sealed record ProcessResult(bool Started, int ExitCode, bool TimedOut, string Output);

    private sealed record PlaywrightOutcome(
        string WorkDirectory,
        bool Passed,
        bool TimedOut,
        string? LaunchError,
        string? ReportJson,
        StagingQaReport Report,
        string CombinedOutput);
}
