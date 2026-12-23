using System.Collections.Concurrent;

namespace AllInOne.Web.Services;

public sealed class PresenceTracker
{
    private readonly ConcurrentDictionary<string, int> _counts = new(StringComparer.Ordinal);

    public event Action? Changed;

    public void Join(string userId)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return;
        }

        _counts.AddOrUpdate(userId, 1, (_, count) => count + 1);
        Changed?.Invoke();
    }

    public void Leave(string userId)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return;
        }

        _counts.AddOrUpdate(userId, 0, (_, count) => Math.Max(0, count - 1));
        Changed?.Invoke();
    }

    public bool IsOnline(string? userId) =>
        !string.IsNullOrWhiteSpace(userId) &&
        _counts.TryGetValue(userId, out var count) &&
        count > 0;
}
