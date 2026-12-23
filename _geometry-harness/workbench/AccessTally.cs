using SkyWright.Engine;

namespace Workbench;

/// <summary>The access counts, kept apart and never added: warnings (each listed finding once; a hosted one is counted by its
/// host row, not here) and interactions (each lost interaction once, however many warnings list it), NPC and player apart.
/// Only a joined view or a view of one check carries counts; a refused, missing or unreadable result has none (null), never
/// a zero.</summary>
internal sealed record AccessCounts(AccessCountKind Kind, int Warnings, int Interactions, int NpcInteractions, int PlayerInteractions,
                                    int ListedUnderSeveral, int NotAttributed, int NotLost);

/// <summary>One warning as a filter to one room or one check shows it: the warning whole (its own totals unchanged), the
/// interactions inside the filter, and how many of its interactions are outside it (shown beside it, never dropped).</summary>
internal sealed record AccessFilteredWarning(AccessWarningRow Warning, IReadOnlyList<AccessImpactRow> Shown, int OutsideFilter);

internal static class AccessTally
{
    internal static AccessCounts? Of(AccessView v)
    {
        if (v.CountKind == AccessCountKind.None) return null;
        // every interaction once, listed or hosted, however many warnings list it
        var uses = v.All.SelectMany(w => w.Impacts).GroupBy(i => i.UseKey, StringComparer.Ordinal).Select(g => g.First()).ToList();
        return new AccessCounts(v.CountKind,
            Warnings: v.Warnings.Select(w => w.FindingId).Distinct(StringComparer.Ordinal).Count(),
            Interactions: uses.Count,
            NpcInteractions: uses.Count(i => i.Who == ActorClass.Npc),
            PlayerInteractions: uses.Count(i => i.Who == ActorClass.Player),
            ListedUnderSeveral: uses.Count(i => i.ListedUnder > 1),
            NotAttributed: v.NotAttributed.Select(x => x.UseKey).Distinct(StringComparer.Ordinal).Count(),
            NotLost: v.NotLost.Select(x => x.UseKey).Distinct(StringComparer.Ordinal).Count());
    }

    /// <summary>One warning's own interactions, each once, NPC and player apart.</summary>
    internal static (int Interactions, int Npc, int Player) Of(AccessWarningRow w)
    {
        var uses = w.Impacts.GroupBy(i => i.UseKey, StringComparer.Ordinal).Select(g => g.First()).ToList();
        return (uses.Count, uses.Count(i => i.Who == ActorClass.Npc), uses.Count(i => i.Who == ActorClass.Player));
    }

    /// <summary>The warnings with at least one interaction in the room <paramref name="cell"/> (null: any room) and of the check
    /// <paramref name="checkId"/> (null: either), each once, listed or hosted.</summary>
    internal static IReadOnlyList<AccessFilteredWarning> Filter(AccessView v, string? cell, string? checkId)
    {
        bool In(AccessImpactRow i) => (cell is null || string.Equals(i.Cell, cell, StringComparison.Ordinal))
                                      && (checkId is null || string.Equals(AccessRows.CheckOf(i.Use.Kind), checkId, StringComparison.OrdinalIgnoreCase));
        return v.All.Select(w => (w, shown: w.Impacts.Where(In).ToList()))
                    .Where(x => x.shown.Count > 0)
                    .Select(x => new AccessFilteredWarning(x.w, x.shown, Of(x.w).Interactions - x.shown.Select(i => i.UseKey).Distinct(StringComparer.Ordinal).Count()))
                    .ToList();
    }

    /// <summary>Per access check id, the listed warnings with at least one interaction of that check; empty when the view has no count.</summary>
    internal static IReadOnlyDictionary<string, int> PerCheck(AccessView v)
    {
        var per = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (v.CountKind == AccessCountKind.None) return per;
        foreach (var id in new[] { AccessRows.NpcCheckId, AccessRows.PlayerCheckId })
            per[id] = v.Warnings.Count(w => w.Impacts.Any(i => AccessRows.CheckOf(i.Use.Kind) == id));
        return per;
    }
}
