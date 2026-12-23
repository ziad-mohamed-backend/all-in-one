using Microsoft.AspNetCore.Identity;

namespace AllInOne.Web.Data;

public class ApplicationUser : IdentityUser
{
    public string DisplayName { get; set; } = string.Empty;
}
