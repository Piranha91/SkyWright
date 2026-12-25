namespace SkyWright.Engine;

/// <summary>Which placed objects a line of a joined result speaks of, for the app and the reports alike: the sentences say what was
/// measured and carry no id, and what a modder needs to find the object stands beside them (plan 13.209).</summary>
public static class AccessObjects
{
    /// <summary>At most this many objects are named after one reason; the others are counted.</summary>
    public const int NamedAtMost = 40;

    /// <summary>The sentence of each interaction that is no warning although it is out of reach, by its key. Two that would read the same
    /// carry the id of their object.</summary>
    public static IReadOnlyDictionary<string, string> NotLost(AccessJoinResult j)
    {
        var target = j.NotLost.GroupBy(u => AccessIdentity.Use(u.Use), AccessIdentity.Same).ToDictionary(g => g.Key, g => g.First().Use.Target, AccessIdentity.Same);
        var said = j.NotLostWords.GroupBy(x => x.Use, AccessIdentity.Same).Select(g => g.First()).ToList();
        var alike = said.GroupBy(x => x.Words, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        return said.ToDictionary(x => x.Use, x => alike.Contains(x.Words) && target.TryGetValue(x.Use, out var t) && AccessNames.Reference(t) is { } id ? $"{x.Words} ({id})" : x.Words, AccessIdentity.Same);
    }

    /// <summary>The objects of one reason's interactions not settled, each once with its room, and its id where another object not
    /// settled in <paramref name="j"/> has both, or where the object has no name in the game.</summary>
    public static string? NotSettled(AccessJoinResult j, AccessNotSettledGroup g, AccessNames names)
    {
        var all = j.NotSettled.DistinctBy(u => u.Use.Target.Trim(), AccessIdentity.Same).ToList();
        var alike = all.GroupBy(u => (names.Object(u.Use.Target), names.Place(u.Cell))).Where(x => x.Count() > 1)
                       .SelectMany(x => x).Select(u => u.Use.Target.Trim()).ToHashSet(AccessIdentity.Same);
        var of = g.Uses.ToHashSet(AccessIdentity.Same);
        var said = j.NotSettled.Where(u => of.Contains(AccessIdentity.Use(u.Use))).OrderBy(u => AccessIdentity.Use(u.Use), StringComparer.Ordinal)
                    .DistinctBy(u => u.Use.Target.Trim(), AccessIdentity.Same)
                    .Select(u => $"{names.Object(u.Use.Target)} in {names.Place(u.Cell)}"
                                 + (alike.Contains(u.Use.Target.Trim()) || !names.HasName(u.Use.Target) ? $" ({AccessNames.Reference(u.Use.Target)})" : "")).ToList();
        if (said.Count == 0) return null;
        return (said.Count == 1 ? "Object: " : "Objects: ") + string.Join("; ", said.Take(NamedAtMost)) + (said.Count > NamedAtMost ? $"; and {said.Count - NamedAtMost} more." : ".");
    }
}
