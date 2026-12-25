using AllInOne.Application.Chat;
using AllInOne.Application.Tasks;

namespace AllInOne.Web.Services;

/// <summary>Builds the list of conversations a user can see (channels and DMs) for the Slack-style views.</summary>
public static class ConversationDirectory
{
    public sealed record Conversation(string Key, string Name, string Href, bool IsChannel, PersonDto? Person);

    public static List<Conversation> For(string userId, IReadOnlyList<PersonDto> people, IReadOnlyList<ProjectDto> projects)
    {
        var list = new List<Conversation>
        {
            new(ChatKeys.General, "general", "chat?channel=general", true, null),
            new(ChatKeys.Prs, "prs", "chat?channel=prs", true, null)
        };
        var seen = new HashSet<string>(StringComparer.Ordinal) { "general", "prs" };
        foreach (var project in projects.OrderBy(p => p.Name))
        {
            var slug = SlackText.Slug(project.Name);
            if (!seen.Add(slug))
            {
                continue;
            }

            list.Add(new Conversation(ChatKeys.Project(project.Id), slug, $"chat?channel={slug}", true, null));
        }

        foreach (var person in people.Where(p => p.Id != userId))
        {
            list.Add(new Conversation(ChatKeys.Direct(userId, person.Id), person.Name, $"chat?dm={Uri.EscapeDataString(person.Email)}", false, person));
        }

        return list;
    }
}
