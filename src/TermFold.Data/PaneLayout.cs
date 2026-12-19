namespace TermFold.Data;

/// <summary>Operations on the binary split-pane tree persisted with a layout.</summary>
public static class PaneLayout
{
    public static IEnumerable<string> SessionIds(PaneNode? root) => EnumerateSessionIds(root, new HashSet<PaneNode>(ReferenceEqualityComparer.Instance));

    private static IEnumerable<string> EnumerateSessionIds(PaneNode? node, HashSet<PaneNode> visited)
    {
        if (node is null || !visited.Add(node)) yield break;
        if (IsLeaf(node))
        {
            yield return node.SessionId!;
            yield break;
        }
        if (node.SessionId is not null) yield break;
        foreach (var id in EnumerateSessionIds(node.First, visited)) yield return id;
        foreach (var id in EnumerateSessionIds(node.Second, visited)) yield return id;
    }

    public static PaneNode Split(PaneNode? root, string activeId, string newId, string orientation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(activeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(newId);
        if (orientation is not ("vertical" or "horizontal"))
            throw new ArgumentException("Orientation must be vertical or horizontal.", nameof(orientation));
        var found = false;
        var result = SplitCore(root, activeId, newId, orientation, ref found);
        if (!found) throw new ArgumentException($"Active session '{activeId}' is not present in the pane tree.", nameof(activeId));
        return result!;
    }

    public static PaneNode Single(string sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        return new PaneNode { SessionId = sessionId };
    }

    public static PaneNode? Normalize(PaneNode? root, ISet<string> validIds)
    {
        ArgumentNullException.ThrowIfNull(validIds);
        var retained = new HashSet<string>(StringComparer.Ordinal);
        var path = new HashSet<PaneNode>(ReferenceEqualityComparer.Instance);
        return NormalizeCore(root, validIds, retained, path);
    }

    private static PaneNode? SplitCore(PaneNode? node, string activeId, string newId, string orientation, ref bool found)
    {
        if (node is null) return null;
        if (IsLeaf(node))
        {
            if (found || !StringComparer.Ordinal.Equals(node.SessionId, activeId)) return Copy(node);
            found = true;
            return new PaneNode
            {
                First = Copy(node), Second = Single(newId), Orientation = orientation, Ratio = 0.5
            };
        }
        if (node.SessionId is not null) return Copy(node);
        var first = SplitCore(node.First, activeId, newId, orientation, ref found);
        var second = SplitCore(node.Second, activeId, newId, orientation, ref found);
        return new PaneNode { Id = node.Id, First = first, Second = second, Orientation = node.Orientation, Ratio = node.Ratio };
    }

    private static PaneNode? NormalizeCore(PaneNode? node, ISet<string> validIds, HashSet<string> retained, HashSet<PaneNode> path)
    {
        if (node is null || !path.Add(node)) return null;
        try
        {
            if (IsLeaf(node))
            {
                var id = node.SessionId!;
                return validIds.Contains(id) && retained.Add(id) ? Single(id) : null;
            }
            if (node.SessionId is not null) return null;
            var first = NormalizeCore(node.First, validIds, retained, path);
            var second = NormalizeCore(node.Second, validIds, retained, path);
            if (first is null) return second;
            if (second is null) return first;
            return new PaneNode
            {
                Id = node.Id, First = first, Second = second,
                Orientation = node.Orientation is "vertical" or "horizontal" ? node.Orientation : "vertical",
                Ratio = double.IsFinite(node.Ratio) ? Math.Clamp(node.Ratio, 0.1, 0.9) : 0.5
            };
        }
        finally { path.Remove(node); }
    }

    /// <summary>Exchanges the places of two panes; the splits and their sizes stay.</summary>
    public static PaneNode Swap(PaneNode root, string a, string b)
    {
        ArgumentNullException.ThrowIfNull(root);
        var ids = SessionIds(root).ToHashSet(StringComparer.Ordinal);
        if (!ids.Contains(a) || !ids.Contains(b)) throw new ArgumentException("Both panes must be in the tree.");
        return Map(root, id => id == a ? b : id == b ? a : id);

        static PaneNode Map(PaneNode node, Func<string, string> map) => IsLeaf(node)
            ? Single(map(node.SessionId!))
            : new PaneNode { Id = node.Id, First = node.First is null ? null : Map(node.First, map), Second = node.Second is null ? null : Map(node.Second, map),
                Orientation = node.Orientation, Ratio = node.Ratio };
    }

    /// <summary>
    /// Moves pane <paramref name="sourceId"/> next to <paramref name="targetId"/>: "left", "right", "top" or
    /// "bottom" of it, splitting the target in half. The place the source leaves closes up.
    /// </summary>
    public static PaneNode Move(PaneNode root, string sourceId, string targetId, string side)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (sourceId == targetId) throw new ArgumentException("A pane cannot move next to itself.");
        var ids = SessionIds(root).ToHashSet(StringComparer.Ordinal);
        if (!ids.Contains(sourceId) || !ids.Contains(targetId)) throw new ArgumentException("Both panes must be in the tree.");
        var orientation = side switch
        {
            "left" or "right" => "vertical",
            "top" or "bottom" => "horizontal",
            _ => throw new ArgumentException("Side must be left, right, top or bottom.", nameof(side))
        };
        ids.Remove(sourceId);
        var rest = Normalize(root, ids)!;
        var sourceFirst = side is "left" or "top";
        return Insert(rest);

        PaneNode Insert(PaneNode node)
        {
            if (IsLeaf(node))
            {
                if (node.SessionId != targetId) return Single(node.SessionId!);
                return new PaneNode
                {
                    First = sourceFirst ? Single(sourceId) : Single(targetId),
                    Second = sourceFirst ? Single(targetId) : Single(sourceId),
                    Orientation = orientation, Ratio = 0.5
                };
            }
            return new PaneNode { Id = node.Id, First = Insert(node.First!), Second = Insert(node.Second!), Orientation = node.Orientation, Ratio = node.Ratio };
        }
    }

    private static bool IsLeaf(PaneNode node) => !string.IsNullOrWhiteSpace(node.SessionId) && node.First is null && node.Second is null;

    /// <summary>Toggles the orientation (vertical ↔ horizontal) of a split node.</summary>
    public static PaneNode RotateSplit(PaneNode root, string nodeId)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeId);
        var byId = FindSplitById(root, nodeId);
        var target = byId ?? FindSplitContaining(root, nodeId);
        if (target is null) throw new ArgumentException($"Split or pane '{nodeId}' is not present in the pane tree.", nameof(nodeId));
        target.Orientation = target.Orientation == "horizontal" ? "vertical" : "horizontal";
        return root;

        static PaneNode? FindSplitById(PaneNode node, string id)
        {
            if (IsLeaf(node)) return null;
            if (string.Equals(node.Id, id, StringComparison.Ordinal)) return node;
            return (node.First is null ? null : FindSplitById(node.First, id))
                ?? (node.Second is null ? null : FindSplitById(node.Second, id));
        }

        static PaneNode? FindSplitContaining(PaneNode node, string sessionId)
        {
            if (!SessionIds(node).Contains(sessionId, StringComparer.Ordinal)) return null;
            if (IsLeaf(node)) return null;
            var first = node.First is null ? null : FindSplitContaining(node.First, sessionId);
            if (first is not null) return first;
            var second = node.Second is null ? null : FindSplitContaining(node.Second, sessionId);
            return second ?? node;
        }
    }

    /// <summary>Resets every split to an even split while keeping the tree shape.</summary>
    public static PaneNode EqualizeRatios(PaneNode root)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (IsLeaf(root)) return root;
        root.Ratio = 0.5;
        if (root.First is not null) EqualizeRatios(root.First);
        if (root.Second is not null) EqualizeRatios(root.Second);
        return root;
    }

    /// <summary>Swaps a pane with its visual neighbour in the given direction (left/up/previous or right/down/next).</summary>
    public static PaneNode SwapAdjacent(PaneNode root, string sessionId, string direction)
    {
        ArgumentNullException.ThrowIfNull(root);
        var ids = SessionIds(root).ToList();
        var index = ids.IndexOf(sessionId);
        if (index < 0) throw new ArgumentException($"Pane '{sessionId}' is not present in the pane tree.", nameof(sessionId));
        var delta = direction?.Trim().ToLowerInvariant() switch
        {
            "left" or "up" or "previous" or "prev" or "-1" => -1,
            "right" or "down" or "next" or "1" => 1,
            _ => throw new ArgumentException("Direction must be left, right, up, down, previous or next.", nameof(direction))
        };
        var neighbor = index + delta;
        return neighbor < 0 || neighbor >= ids.Count ? root : Swap(root, sessionId, ids[neighbor]);
    }

    private static PaneNode Copy(PaneNode node) => new()
    {
        Id = node.Id,
        SessionId = node.SessionId, First = node.First is null ? null : Copy(node.First),
        Second = node.Second is null ? null : Copy(node.Second), Orientation = node.Orientation, Ratio = node.Ratio
    };
}
