namespace SkyWright.Engine;

/// <summary>Which placed objects a line of a joined result speaks of, for the app and the reports alike: the sentences say what was
/// measured and carry no id, and what a modder needs to find the object stands beside them (plan 13.209). Every object has its id: another
/// of its name can stand in the same room with the opposite result, and a clear one is on no line and has no name in the scan's files.</summary>
public static class AccessObjects
{
    /// <summary>At most this many objects are named after one reason; the others are counted.</summary>
    public const int NamedAtMost = 40;

    /// <summary>The sentence of each interaction that is no warning although it is out of reach, by its key, with its object's id.</summary>
    public static IReadOnlyDictionary<string, string> NotLost(AccessJoinResult j)
    {
        var target = j.NotLost.GroupBy(u => AccessIdentity.Use(u.Use), AccessIdentity.Same).ToDictionary(g => g.Key, g => g.First().Use.Target, AccessIdentity.Same);
        return j.NotLostWords.GroupBy(x => x.Use, AccessIdentity.Same).Select(g => g.First())
                .ToDictionary(x => x.Use, x => target.TryGetValue(x.Use, out var t) ? x.Words + Id(t) : x.Words, AccessIdentity.Same);
    }

    /// <summary>The objects of one reason's interactions not settled, with their room and id: each counted and named once, however many
    /// interactions it has.</summary>
    public static string? NotSettled(AccessJoinResult j, AccessNotSettledGroup g, AccessNames names)
    {
        var of = g.Uses.ToHashSet(AccessIdentity.Same);
        var said = j.NotSettled.Where(u => of.Contains(AccessIdentity.Use(u.Use))).OrderBy(u => AccessIdentity.Use(u.Use), StringComparer.Ordinal)
                    .DistinctBy(u => u.Use.Target.Trim(), AccessIdentity.Same).Select(u => $"{names.Object(u.Use.Target)} in {names.Place(u.Cell)}{Id(u.Use.Target)}").ToList();
        if (said.Count == 0) return null;
        return (said.Count == 1 ? "Object: " : $"{said.Count} objects: ") + string.Join("; ", said.Take(NamedAtMost)) + (said.Count > NamedAtMost ? $"; and {said.Count - NamedAtMost} more." : ".");
    }

    /// <summary>One interaction of a recheck: its sentence, and after it what tells it from another that reads the same.</summary>
    public static string Rechecked(AccessMemberRecheck m) => m.Reference is { } id ? $"{m.Words} ({id})" : m.Words;

    /// <summary>The interactions of one earlier warning at a recheck, or of none (null), each with its line: two that differ in nothing a modder can see are one line.</summary>
    public static IReadOnlyList<string> Rechecked(AccessRecheckResult r, string? finding) =>
        r.Members.Where(m => finding is null ? r.Warnings.All(w => w.FindingId != m.FindingId) : m.FindingId == finding).Select(Rechecked).Distinct(StringComparer.Ordinal).ToList();

    static string Id(string key) => AccessNames.Reference(key) is { } id ? $" ({id})" : "";
}
