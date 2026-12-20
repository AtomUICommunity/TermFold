using System.Collections.Concurrent;

namespace TermFold.Desktop;

/// <summary>
/// Process-local ownership of sessions across windows. A session may be attached by only one window at
/// a time; tearing a workspace off transfers its claims to the new window before the old one releases it.
/// </summary>
internal static class SessionWindowClaimTable
{
    private static readonly ConcurrentDictionary<string, object> Owners = new(StringComparer.Ordinal);

    public static bool TryClaim(string sessionId, object owner)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || owner is null) return false;
        var existing = Owners.GetOrAdd(sessionId, owner);
        return ReferenceEquals(existing, owner);
    }

    public static bool Claim(string sessionId, object owner) => TryClaim(sessionId, owner);

    public static object? OwnerOf(string sessionId) =>
        Owners.TryGetValue(sessionId, out var owner) ? owner : null;

    public static bool IsClaimedByOther(string sessionId, object owner) =>
        Owners.TryGetValue(sessionId, out var existing) && !ReferenceEquals(existing, owner);

    public static bool Transfer(string sessionId, object from, object to)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || from is null || to is null) return false;
        if (ReferenceEquals(from, to)) return Owners.TryGetValue(sessionId, out var same) && ReferenceEquals(same, to);
        var current = Owners.GetOrAdd(sessionId, from);
        if (!ReferenceEquals(current, from)) return false;
        return Owners.TryUpdate(sessionId, to, from);
    }

    public static void Release(string sessionId, object owner)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || owner is null) return;
        if (Owners.TryGetValue(sessionId, out var existing) && ReferenceEquals(existing, owner))
            Owners.TryRemove(new KeyValuePair<string, object>(sessionId, owner));
    }

    public static void ReleaseAll(object owner)
    {
        if (owner is null) return;
        foreach (var pair in Owners)
            if (ReferenceEquals(pair.Value, owner)) Owners.TryRemove(pair);
    }

    public static IReadOnlyList<string> ClaimsOf(object owner) =>
        Owners.Where(pair => ReferenceEquals(pair.Value, owner)).Select(pair => pair.Key).ToList();

    public static void ClearForTests() => Owners.Clear();
}

/// <summary>Which window owns process-wide concerns in the single-process multi-window architecture.</summary>
internal static class MultiWindowPolicy
{
    /// <summary>Only the primary window decides to stop/restart the shared session host on close.</summary>
    public static bool ShouldStopHostOnClose(bool isPrimaryWindow) => isPrimaryWindow;

    public static bool ShouldPersistLayout(bool isPrimaryWindow) => isPrimaryWindow;

    public static bool ShouldOwnTray(bool isPrimaryWindow) => isPrimaryWindow;

    public static bool ShouldRunUpdateChecks(bool isPrimaryWindow) => isPrimaryWindow;

    public static bool ShouldRunHostEventSubscription(bool isPrimaryWindow) => isPrimaryWindow;
}
