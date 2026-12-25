namespace AllInOne.Web.Services;

/// <summary>
/// Broadcasts that tasks were created, edited, moved or completed so the sidebar list
/// counters (open tasks per list) refresh immediately instead of waiting for navigation.
/// </summary>
public sealed class TaskBoardNotifier
{
    public event Action? Changed;

    public void NotifyChanged() => Changed?.Invoke();
}
