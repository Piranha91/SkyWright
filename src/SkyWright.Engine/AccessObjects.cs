namespace SkyWright.Engine;

/// <summary>Which placed objects a line of a joined result speaks of, for the app and the reports alike: the sentences say what was
/// measured and carry no id, and what a modder needs to find the object stands beside them (plan 13.209). Every object has its id: another
/// of its name can stand in the same room with the opposite result, and a clear one is on no line and has no name in the scan's files.</summary>
public static class AccessObjects
{
    /// <summary>At most this many objects are named after one reason; the others are counted.</summary>
    public const int NamedAtMost = 40;

    /// <summary>The sentence of each interaction that is no warning although it is out of reach, by its key, with its object's id.</summary>
    public static IReadOnlyDictionary<string, string> NotLost(AccessJoinResult j, AccessNames names)
    {
        var target = j.NotLost.GroupBy(u => AccessIdentity.Use(u.Use), AccessIdentity.Same).ToDictionary(g => g.Key, g => g.First().Use.Target, AccessIdentity.Same);
        return j.NotLostWords.GroupBy(x => x.Use, AccessIdentity.Same).Select(g => g.First())
                .ToDictionary(x => x.Use, x => target.TryGetValue(x.Use, out var t) ? names.WithReference(x.Words, AccessNames.Reference(t)) : x.Words, AccessIdentity.Same);
    }

    /// <summary>The objects of one reason's interactions not settled, with their room and id: each counted and named once, however many
    /// interactions it has.</summary>
    public static string? NotSettled(AccessJoinResult j, AccessNotSettledGroup g, AccessNames names)
    {
        var of = g.Uses.ToHashSet(AccessIdentity.Same);
        var said = j.NotSettled.Where(u => of.Contains(AccessIdentity.Use(u.Use))).OrderBy(u => AccessIdentity.Use(u.Use), StringComparer.Ordinal)
                    .DistinctBy(u => u.Use.Target.Trim(), AccessIdentity.SameSlot).Select(u => names.WithReference($"{names.Object(u.Use.Target)} in {names.Place(u.Cell)}", AccessNames.Reference(u.Use.Target))).ToList();
        if (said.Count == 0) return null;
        return (said.Count == 1 ? "Object: " : $"{said.Count} objects: ") + string.Join("; ", said.Take(NamedAtMost)) + (said.Count > NamedAtMost ? $"; and {said.Count - NamedAtMost} more." : ".");
    }

    /// <summary>One interaction of a recheck: its sentence, and after it what tells it from another that reads the same.</summary>
    public static string Rechecked(AccessMemberRecheck m, AccessNames names) => names.WithReference(m.Words, m.Reference);

    /// <summary>The interactions of one earlier warning at a recheck, or of none (null), each with its line. One interaction that says the same for two changes is listed once; two that read the same are two lines, and so is every one whose record does not say which interaction it is.</summary>
    public static IReadOnlyList<string> Rechecked(AccessRecheckResult r, string? finding, AccessNames names) =>
        r.Members.Where(m => finding is null ? r.Warnings.All(w => w.FindingId != m.FindingId) : m.FindingId == finding)
            .Select((m, i) => (At: i, Use: AccessIdentity.UseOf(m.Identity), Words: Rechecked(m, names))).GroupBy(x => x.Use ?? "", AccessIdentity.Same)
            // one interaction may say two things for its two changes; the case of a plugin's name is no difference
            .SelectMany(g => g.Key.Length == 0 ? g : g.DistinctBy(x => x.Words, StringComparer.OrdinalIgnoreCase)).OrderBy(x => x.At).Select(x => x.Words).ToList();

    /// <summary>What stands over a recheck that holds lines whose record does not say which interaction they are about, or null.</summary>
    public static string? WithoutIdentity(AccessRecheckResult r) => r.Members.Any(m => AccessIdentity.UseOf(m.Identity) is null)
        ? "This recheck was saved without a full record of which interaction some of its lines are about, so each of those has its own line here, and two of them may be about the same interaction." : null;

    /// <summary>What a recheck says where the earlier scan had neither a warning nor a lost interaction, so that a comparison that was made is never silent. Null: it had one, or was not compared.</summary>
    public static string? NothingToCompare(AccessRecheckResult r) => r is { Refusal: null, Warnings.Count: 0, Members.Count: 0 }
        ? "This scan was compared with the earlier one, which had no NPC warnings, so there was nothing to check again." : null;

    /// <summary>What stands over the interactions of a recheck that are under none of its warnings: that they were in none, or that the recheck was saved before it kept which warning each belongs to. Null: there are none.</summary>
    public static string? WithoutWarning(AccessRecheckResult r) => Rechecked(r, null, AccessNames.None).Count switch
    {
        0 => null,
        _ when r.Warnings.Count > 0 && r.Members.All(m => m.FindingId is null) => "This recheck was saved without a record of which warning each interaction belongs to, so they are listed together here.",
        1 => "This interaction was in no warning.",
        _ => "These interactions were in no warning.",
    };
}
