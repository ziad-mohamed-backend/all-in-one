namespace AllInOne.Domain;

public static class AppRoles
{
    public const string Owner = "Owner";
    public const string TeamLead = "TeamLead";
    public const string Developer = "Developer";

    public static readonly string[] All = [Owner, TeamLead, Developer];
}
