using SkyWright.Engine;

namespace Workbench;

/// <summary>One warning as a filter to one room or one check shows it: the warning whole (its own totals unchanged), the
/// interactions inside the filter, and how many of its interactions are outside it (shown beside it, never dropped).</summary>
internal sealed record AccessFilteredWarning(AccessWarningRow Warning, IReadOnlyList<AccessImpactRow> Shown, int OutsideFilter);

/// <summary>A view as a filter shows it: its warnings with an interaction inside, and the engine's counts of that part.</summary>
internal sealed record AccessFilteredView(IReadOnlyList<AccessFilteredWarning> Warnings, AccessCounts? Counts)
{
    /// <summary>The engine's count sentence for this part of the view; null when the view has no count.</summary>
    internal string? CountWords => Counts is { } c ? AccessWords.Counts(c) : null;
}

/// <summary>One access check's own line: the listed warnings with at least one of its interactions, or, when its results are
/// not in the view or the view has no count, no number (never a zero) and the sentence that says why.</summary>
internal sealed record AccessCheckLine(AccessCheckKind Kind, int? Warnings, string? NoNumber)
{
    internal string CheckId => AccessRows.CheckOf(Kind);
}

/// <summary>The access counts, asked of the engine (<see cref="AccessCounting"/>, the only code that counts access warnings and
/// interactions: plan 13.129 ruling 2) for the whole view, one warning or a filtered part. Nothing is counted here. A
/// refused, missing or unreadable result, or one with neither check in it, has no count (null), never a zero.</summary>
internal static class AccessTally
{
    internal static AccessCounts? Of(AccessView v) => Counted(v) is { } r ? AccessCounting.Of(r) : null;

    /// <summary>The warnings shown under another check's row that this scan does not count as a clash (the load order without the mods
    /// has it too, or it is one mod's own issue), by finding id: no other number holds them, so they count themselves.
    /// <paramref name="findings"/>: the other checks' rows listed; null when they are not known, and then every such row is taken as counted.</summary>
    internal static IReadOnlySet<string> CountedAlone(AccessView v, IReadOnlyList<FindingRow>? findings)
    {
        if (findings is null || v.CountKind == AccessCountKind.None) return new HashSet<string>();
        var counted = findings.Where(f => f.Standing == RowScope.Conflict && f.Role != "counted, not a clash").ToLookup(f => f.Identity, StringComparer.OrdinalIgnoreCase);
        // rows of one identity can start from different triangles: the one that names the warning's own connection counts it
        bool Holds(FindingRow f, AccessWarningRow w) => f.FromTriangle is not { } from
            || w.LostConnections.Any(c => c.Transition.From == from.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return v.HostedUnder.SelectMany(h => h.Value.Where(w => !counted[h.Key].Any(f => Holds(f, w)))).Select(w => w.FindingId).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>One warning's own counts, whatever a filter shows of it.</summary>
    internal static AccessCounts Of(AccessView v, AccessWarningRow w) => Of(v, w, null);

    static AccessJoinResult? Counted(AccessView v) => v.CountKind == AccessCountKind.None ? null : v.Source;

    static AccessCounts Of(AccessView v, AccessWarningRow w, Func<AccessUse, string?, bool>? inside)
    {
        var r = Counted(v) ?? throw new InvalidOperationException("This access result has no count; open one that was read whole.");
        return AccessCounting.Of(r with { Warnings = r.Warnings.Where(f => f.FindingId == w.FindingId).ToList(), Rows = [], NotLost = [], CurrentWarnings = [] }, inside)!;
    }

    /// <summary>The warnings with at least one interaction in the room <paramref name="cell"/> (null: any room) and of the check
    /// <paramref name="checkId"/> (null: either), each once, listed or hosted, and the counts of what is shown.</summary>
    internal static AccessFilteredView Filter(AccessView v, string? cell, string? checkId)
    {
        if (Counted(v) is not { } r) return new([], null);
        bool In(AccessUse use, string? room) => (cell is null || string.Equals(room, cell, StringComparison.OrdinalIgnoreCase))
                                                && (checkId is null || string.Equals(AccessRows.CheckOf(use.Kind), checkId, StringComparison.OrdinalIgnoreCase));
        var shown = v.All.Select(w => (w, shown: w.Impacts.Where(i => In(i.Use, i.Cell)).ToList())).Where(x => x.shown.Count > 0)
                         .Select(x => new AccessFilteredWarning(x.w, x.shown, Of(v, x.w, In).OutsideFilter)).ToList();
        return new(shown, AccessCounting.Of(r, In));
    }

    /// <summary>The words after a room in which nothing is blocked and something is not settled, so choosing it never reads as clear.</summary>
    internal const string OnlyNotSettled = " (not settled)";

    /// <summary>The rooms the room box offers: all of them, then each room a warning's, an unexplained blocked or a not settled
    /// interaction is in, by the name the scan gives it (with its FormID when two rooms share a name). None when there is one room.</summary>
    internal static IReadOnlyList<AccessChoice> Rooms(AccessView v)
    {
        var rooms = v.CheckViews.Prepend(v)
            .SelectMany(one => one.All.SelectMany(w => w.Impacts).Select(i => (Cell: i.Cell, Name: i.Words?.Place, Open: false))
                                  .Concat(one.NotAttributed.Select(u => (Cell: u.Cell, Name: u.Words?.Place, Open: false)))
                                  .Concat((one.Source?.CurrentWarnings ?? []).Select(w => (Cell: (string?)w.Result.Cell, Name: (string?)one.Names.Place(w.Result.Cell), Open: false)))
                                  .Concat((one.Source?.NotSettled ?? []).Select(u => (Cell: (string?)u.Cell, Name: (string?)one.Names.Place(u.Cell), Open: true))))
            .Where(x => x.Cell is { Length: > 0 }).GroupBy(x => x.Cell!, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.Key, Name: g.Select(x => x.Name).FirstOrDefault(p => p is { Length: > 0 }) ?? g.Key, Open: g.All(x => x.Open))).ToList();
        if (rooms.Count < 2) return [];
        var shared = rooms.GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return rooms.Select(r => new AccessChoice(r.Key, (shared.Contains(r.Name) && r.Name != r.Key ? $"{r.Name} ({r.Key})" : r.Name) + (r.Open ? OnlyNotSettled : "")))
                    .OrderBy(r => r.Words, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Key, StringComparer.Ordinal).Prepend(new(null, AccessFilter.AllRooms)).ToList();
    }

    /// <summary>The checks the check box offers; none when the results hold one check only.</summary>
    internal static IReadOnlyList<AccessChoice> Checks(AccessView v)
    {
        var ran = v.CheckViews.Prepend(v).SelectMany(one => one.Source?.Checks ?? []).ToHashSet();
        return ran.Count < 2 ? [] : [new(null, AccessFilter.AllChecks), new(AccessRows.NpcCheckId, AccessFilter.NpcsOnly), new(AccessRows.PlayerCheckId, AccessFilter.PlayerOnly)];
    }

    /// <summary>What the view says of the interactions not settled that <paramref name="f"/> keeps, in the engine's words: how many
    /// there are, and each reason one of them has, said of the objects kept and of no other.</summary>
    internal static (string? Words, IReadOnlyList<AccessNotSettledGroup> Groups) NotSettled(AccessView v, AccessFilter f)
    {
        if (v.Source is not { } r) return (v.Words?.NotSettled, v.NotSettled);
        var kept = r.NotSettled.Where(u => f.Keeps(u.Use, u.Cell)).ToList();
        var byUse = kept.GroupBy(u => AccessIdentity.Use(u.Use), AccessIdentity.Same).ToDictionary(g => g.Key, g => g.First(), AccessIdentity.Same);
        var groups = v.NotSettled.SelectMany(g => Part(g, g.Uses.Where(byUse.ContainsKey).Select(k => byUse[k]).ToList(), v.Names)).ToList();
        return f.Any || groups.Count != v.NotSettled.Count ? (AccessWords.View(r with { NotSettled = kept, NotSettledGroups = groups }).NotSettled, groups) : (v.Words?.NotSettled, groups);
    }

    /// <summary>What the view says of the objects only animals or monsters are sent to, of those <paramref name="f"/> keeps: how many interactions, and each group with its objects.</summary>
    internal static (string? Words, IReadOnlyList<(string Text, string? Objects)> Groups) OnlyCreatures(AccessView v, AccessFilter f)
    {
        if (v.Source is not { } r) return (null, []);
        var kept = r.OnlyCreatures.Where(u => f.Keeps(u.Use, u.Cell)).ToList(); var part = r with { OnlyCreatures = kept };
        return (f.Any ? AccessWords.View(part).OnlyCreatures : v.Words?.OnlyCreatures, [.. (f.Any ? AccessWords.OnlyCreatures(kept, v.Names) : r.OnlyCreaturesGroups).Select(g => (g.Words, AccessObjects.OnlyCreatures(part, g, v.Names)))]);
    }

    /// <summary>One reason said of <paramref name="kept"/>, the members of its group a filter keeps; none when it keeps none, and several when
    /// the reasons the file saved as one are not one as they are read now (each names its own object). The
    /// engine composes the sentence and counts its objects (<see cref="AccessWords.NotSettled"/>).</summary>
    static IReadOnlyList<AccessNotSettledGroup> Part(AccessNotSettledGroup g, IReadOnlyList<AccessUseResult> kept, AccessNames names)
    {
        // a reason that is read under another code now is said as it is read, and not as it was saved; a sentence about an object with several interactions may be saved with the number of these
        bool asSaved = kept.Count == g.Uses.Count && AccessIdentity.PerObject(kept, u => u.Use).Count == kept.Count && kept.All(u => u.Outcome.Reason?.Code == g.Code);
        return kept.Count == 0 ? [] : asSaved ? [g] : AccessWords.NotSettled(kept, names);
    }

    /// <summary>Each access check's line, NPC first. A warning with NPC and player interactions is on both lines; the engine's
    /// <see cref="AccessCounts.WithBoth"/> says how many are, so the lines and the total agree.</summary>
    internal static IReadOnlyList<AccessCheckLine> PerCheck(AccessView v)
    {
        var c = Of(v);
        AccessCheckLine Line(AccessCheckKind k, int? n) => new(k, n, n is not null ? null : v.NotInView.FirstOrDefault(x => x.Kind == k)?.Why ?? v.Reason);
        return [Line(AccessCheckKind.NpcAccess, c?.WithNpc), Line(AccessCheckKind.PlayerAccess, c?.WithPlayer)];
    }

    /// <summary>The engine's count sentence of the view, or null when it has no count.</summary>
    internal static string? CountWords(AccessView v) => Of(v) is { } c ? AccessWords.Counts(c) : null;

    /// <summary>What an access check's own line in the results says, in the joined file's words: the view's count (which says
    /// how many warnings are on both lines and names a check that is not in it), or why there is none. For a refused join,
    /// the refusal and then that check's own count.</summary>
    internal static string LineWords(AccessView v, AccessCheckKind k)
    {
        var line = PerCheck(v).Single(l => l.Kind == k);
        if (line.Warnings is not null)
            return k == AccessCheckKind.NpcAccess && AccessWords.CurrentCount(v.Source?.CurrentWarnings.Count ?? 0) is { } current ? CountWords(v) + " " + current : CountWords(v)!;
        var own = v.CheckViews.FirstOrDefault(x => x.Source?.Checks.Contains(k) == true);
        return own is not null && CountWords(own) is { } said ? line.NoNumber + " " + said : line.NoNumber!;
    }
}
