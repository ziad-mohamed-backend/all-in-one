namespace AllInOne.Domain;

/// <summary>Singleton (Id = 1) configuration for GitHub access and the AI review provider.</summary>
public class ReviewSettings
{
    public const int SingletonId = 1;

    public int Id { get; set; } = SingletonId;
    public string? GitHubToken { get; set; }
    public string AiProvider { get; set; } = ReviewAiProviders.OpenAI;
    public string AiModel { get; set; } = "gpt-4.1-mini";
    public string? AiApiKey { get; set; }

    /// <summary>Shared secret used to verify GitHub webhook deliveries (X-Hub-Signature-256).</summary>
    public string? WebhookSecret { get; set; }

    /// <summary>Staging site that Staging QA opens with Playwright, e.g. https://staging.expertex.ai.</summary>
    public string? StagingBaseUrl { get; set; }
    public string? StagingLoginPath { get; set; } = "/login";
    public string? StagingTestEmail { get; set; }
    public string? StagingTestPassword { get; set; }

    /// <summary>Optional Shopify webhook secret used only to sign duplicate / invalid-HMAC staging checks.</summary>
    public string? StagingShopifyWebhookSecret { get; set; }

    public bool StagingQaAutoOnMerge { get; set; } = true;
    public bool StagingQaAutoOnApprove { get; set; }

    public DateTime UpdatedAtUtc { get; set; }
}

public static class ReviewAiProviders
{
    public const string OpenAI = "OpenAI";
    public const string Gemini = "Gemini";

    public static readonly string[] All = [OpenAI, Gemini];
}

public static class DevTeams
{
    public const string Backend = "Backend";
    public const string Frontend = "Frontend";

    public static readonly string[] All = [Backend, Frontend];

    public static string? Normalize(string? team) =>
        All.FirstOrDefault(t => string.Equals(t, team?.Trim(), StringComparison.OrdinalIgnoreCase));
}
