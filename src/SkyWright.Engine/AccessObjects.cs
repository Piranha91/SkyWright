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

    /// <summary>An interaction that is clear inside its room only: its object with its room and id, then for whom it is clear and what is known of each named NPC's walk.</summary>
    public static string InRoomOnly(AccessClearInRoom c, AccessNames names) => $"{names.WithReference($"{names.Object(c.Use.Target, c.TargetName)} in {names.Place(c.Cell)}", AccessNames.Reference(c.Use.Target))}: {c.Words}";

    /// <summary>One way that is blocked or risky now and is no loss, with what tells its object from another of its name.</summary>
    public static string Current(AccessCurrentWarning w, AccessNames names) => names.WithReference(w.Words, AccessNames.Reference(w.Result.Use.Target));

    /// <summary>What a recheck says of each such way of the earlier scan. Where the comparison was refused, the reason is said once (<see cref="NotCompared"/>).</summary>
    public static IReadOnlyList<string> CurrentAgain(AccessRecheckResult r, AccessNames names) =>
        r.NotCompared?.Contains(AccessCheckKind.NpcAccess) == true ? [] : [.. r.Current.Select(c => names.WithReference(c.Words, AccessIdentity.TargetOf(c.Use) is { } t ? AccessNames.Reference(t) : null))];

    /// <summary>What stands under the sentence of one reason: the line of its objects, then a line for each further reason one of its interactions is not settled for.</summary>
    public static IReadOnlyList<string> Under(AccessJoinResult j, AccessNotSettledGroup g, AccessNames names)
    {
        var its = Of(j, g);
        return Objects(its, names) is { } objects ? [objects, .. Further(its, names)] : [];
    }

    /// <summary>The objects of one reason's interactions not settled, with their room and id: each counted and named once, however many
    /// interactions it has.</summary>
    public static string? NotSettled(AccessJoinResult j, AccessNotSettledGroup g, AccessNames names) => Objects(Of(j, g), names);

    /// <summary>The objects of <paramref name="g"/>, with their room and id.</summary>
    public static string? OnlyCreatures(AccessJoinResult j, AccessCreaturesGroup g, AccessNames names)
    {
        var of = g.Uses.ToHashSet(AccessIdentity.Same);
        return Objects([.. j.OnlyCreatures.Where(u => of.Contains(AccessIdentity.Use(u.Use)))], names);
    }

    static List<AccessUseResult> Of(AccessJoinResult j, AccessNotSettledGroup g)
    {
        var of = g.Uses.ToHashSet(AccessIdentity.Same);
        return j.NotSettled.Select(u => (Key: AccessIdentity.Use(u.Use), Use: u)).Where(x => of.Contains(x.Key)).OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => x.Use).ToList();
    }

    /// <param name="who">Whose interaction it is, where that is said.</param>
    /// <param name="apart">What else tells it from the object's others.</param>
    static string Named(AccessUseResult u, AccessNames names, string? who = null, IReadOnlyList<string>? apart = null) =>
        names.WithReference($"{(who is null ? "" : who + " at ")}{names.Object(u.Use.Target)} in {names.Place(u.Cell)}", AccessNames.Reference(u.Use.Target) is { } id ? string.Join(", ", (apart ?? []).Prepend(id)) : null);

    static string? Objects(IReadOnlyList<AccessUseResult> its, AccessNames names)
    {
        var said = AccessIdentity.PerObject(its, u => u.Use).Select(u => Named(u, names)).ToList();
        if (said.Count == 0) return null;
        return (said.Count == 1 ? "Object: " : $"{said.Count} objects: ") + string.Join("; ", said.Take(NamedAtMost)) + (said.Count > NamedAtMost ? $"; and {said.Count - NamedAtMost} more." : ".");
    }

    /// <summary>Each further reason with the object it belongs to, said as the engine says it where it is the first (<see cref="AccessWords.Said"/>). It is said once for an object that has it in all its interactions here, else once for each that has it, with what tells that one from the others (<see cref="AccessWords.Apart"/>); one that reads as the first does is left out. The door positions the reasons were found in follow, as a note.</summary>
    static IEnumerable<string> Further(IReadOnlyList<AccessUseResult> its, AccessNames names)
    {
        var words = AccessWords.Of(names, []);
        foreach (var one in its.Where(u => AccessReasons.Of(u.Outcome).Count > 1).Select(u => u.Use.Target.Trim()).Distinct(AccessIdentity.SameSlot))
        {
            var uses = its.Where(u => AccessIdentity.SameSlot.Equals(u.Use.Target.Trim(), one)).ToList();
            var said = uses.SelectMany(u => AccessReasons.Of(u.Outcome).Skip(1).Select(w => (Use: u, AccessWords.Said(w.Reason, u, names).Text)).Distinct().Where(x => u.Outcome.Reason is not { } first || AccessWords.Said(first, u, names).Text != x.Text)).ToList();
            foreach (var same in said.GroupBy(x => x.Text, StringComparer.Ordinal))
                foreach (string of in same.Count() == uses.Count ? [Named(uses[0], names)] : same.Select(x => Named(x.Use, names, words.Who(x.Use.Use), words.Apart(x.Use.Use, uses.Select(u => u.Use).ToList()))))
                    yield return $"Also not settled for {of}: {same.Key}";
        }
    }

    /// <summary>One interaction of a recheck: its sentence, and after it what tells it from another that reads the same.</summary>
    public static string Rechecked(AccessMemberRecheck m, AccessNames names) => names.WithReference(m.Words, m.Reference);

    /// <summary>The interactions of one earlier warning at a recheck, or of none (null), each with its line. One interaction that says the same for two changes is listed once; two that read the same are two lines, and so is every one whose record does not say which interaction it is.</summary>
    public static IReadOnlyList<string> Rechecked(AccessRecheckResult r, string? finding, AccessNames names) =>
        Answered(r).Where(m => finding is null ? r.Warnings.All(w => w.FindingId != m.FindingId) : m.FindingId == finding)
            .Select((m, i) => (At: i, Use: AccessIdentity.UseOf(m.Identity), Words: Rechecked(m, names))).GroupBy(x => x.Use ?? "", AccessIdentity.Same)
            // one interaction may say two things for its two changes; the case of a plugin's name is no difference
            .SelectMany(g => g.Key.Length == 0 ? g : g.DistinctBy(x => x.Words, StringComparer.OrdinalIgnoreCase)).OrderBy(x => x.At).Select(x => x.Words).ToList();

    /// <summary>The interactions a recheck answers. Where a check's comparison was refused because the two scans were not made alike, its interactions have no answer: the reason is said once (<see cref="NotCompared"/>), not beside each of them. What a check that was compared left open keeps its own reason.</summary>
    public static IReadOnlyList<AccessMemberRecheck> Answered(AccessRecheckResult r) =>
        r.Refusal is null ? r.Members : r.Members.Where(m => r.NotCompared?.Any(k => m.Identity.StartsWith(AccessKinds.Of(k) + "|", StringComparison.Ordinal)) != true).ToList();

    /// <summary>The earlier warnings that hold such an interaction, or every one where nothing was refused.</summary>
    public static IReadOnlyList<WarningRecheck> AnsweredWarnings(AccessRecheckResult r) =>
        r.Refusal is null ? r.Warnings : r.Warnings.Where(w => Answered(r).Any(m => m.FindingId == w.FindingId)).ToList();

    /// <summary>Why a recheck compared nothing, or not both checks, with what to do where a new scan of the earlier load order would be compared; or null.</summary>
    public static string? NotCompared(AccessRecheckResult r) => r.Refusal is not { } why ? null
        : (Answered(r).Count == 0 ? $"{AccessJoinFile.NoneCompared} " : "") + why.Text + (AccessConfigurationIdentity.SettledByThisVersion(why) ? " To compare the scans, scan the earlier load order again with this version of SkyWright." : "");

    /// <summary>What stands over a recheck that holds lines whose record does not say which interaction they are about, or null.</summary>
    public static string? WithoutIdentity(AccessRecheckResult r) => Answered(r).Any(m => AccessIdentity.UseOf(m.Identity) is null)
        ? "This recheck was saved without a full record of which interaction some of its lines are about, so each of those has its own line here, and two of them may be about the same interaction." : null;

    /// <summary>What a recheck says where the earlier scan had neither a warning nor a lost interaction, so that a comparison that was made is never silent. Null: it had one, or was not compared.</summary>
    public static string? NothingToCompare(AccessRecheckResult r) => r is { Refusal: null, Warnings.Count: 0, Members.Count: 0, Current.Count: 0 }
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
