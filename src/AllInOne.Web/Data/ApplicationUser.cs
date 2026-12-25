using Microsoft.AspNetCore.Identity;

namespace AllInOne.Web.Data;

public class ApplicationUser : IdentityUser
{
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>"Backend", "Frontend" or null (not on a dev team).</summary>
    public string? Team { get; set; }

    /// <summary>GitHub login used to match pull request authors to this account.</summary>
    public string? GitHubUsername { get; set; }

    /// <summary>Teammate who reviews this developer's pull requests by default (plain user id, no FK).</summary>
    public string? DefaultReviewerUserId { get; set; }
}
