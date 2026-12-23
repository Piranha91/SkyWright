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

/// <summary>The access counts, asked of the engine (<see cref="AccessCounting"/>, the only code that counts access warnings and
/// interactions: plan 13.129 ruling 2) for the whole view, one warning or a filtered part. Nothing is counted here. A
/// refused, missing or unreadable result, or one with neither check in it, has no count (null), never a zero.</summary>
internal static class AccessTally
{
    internal static AccessCounts? Of(AccessView v) => Counted(v) is { } r ? AccessCounting.Of(r) : null;

    /// <summary>One warning's own counts, whatever a filter shows of it.</summary>
    internal static AccessCounts Of(AccessView v, AccessWarningRow w) => Of(v, w, null);

    static AccessJoinResult? Counted(AccessView v) => v.CountKind == AccessCountKind.None ? null : v.Source;

    static AccessCounts Of(AccessView v, AccessWarningRow w, Func<AccessUse, string?, bool>? inside)
    {
        var r = Counted(v) ?? throw new InvalidOperationException("This access result has no count; open one that was read whole.");
        return AccessCounting.Of(r with { Warnings = r.Warnings.Where(f => f.FindingId == w.FindingId).ToList(), Rows = [], NotLost = [] }, inside)!;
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

    /// <summary>Per access check id, the listed warnings with at least one interaction of that check; empty when the view has no count.</summary>
    internal static IReadOnlyDictionary<string, int> PerCheck(AccessView v)
    {
        var per = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (Of(v) is not { } c) return per;
        per[AccessRows.NpcCheckId] = c.WithNpc ?? 0;
        per[AccessRows.PlayerCheckId] = c.WithPlayer ?? 0;
        return per;
    }
}
