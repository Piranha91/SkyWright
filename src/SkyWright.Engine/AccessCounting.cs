namespace SkyWright.Engine;

/// <summary>The counts of a view or of a filtered part of it (plan 13.129 rulings 2 and 3): warnings and interactions apart.
/// A warning hosted by another check's row is in <see cref="HostedElsewhere"/> and not in <see cref="Warnings"/>; its
/// interactions are counted. A finding blocked inside one mod is no clash between mods, so neither it nor its interactions are
/// counted. A warning with NPC and player interactions is in <see cref="WithNpc"/>, in
/// <see cref="WithPlayer"/> and in <see cref="WithBoth"/>, and once in <see cref="Warnings"/>. A number of a check that is not in the view is
/// null, never a zero. <see cref="OutsideFilter"/>: interactions of the warnings shown that the filter leaves out.</summary>
public sealed record AccessCounts(int Warnings, int? WithNpc, int? WithPlayer, int WithBoth, int HostedElsewhere, int Interactions, int? Npc,
                                  int? Player, int ListedUnderSeveral, int NotAttributed, int NotLost, int OutsideFilter)
{
    /// <summary>Why a check has no number here, one clause for each check without one ("the player check did not run"); empty when both
    /// have.</summary>
    public string NoNumber { get; init; } = "";

    /// <summary>How many of <see cref="Npc"/> are walks to a load door, counted apart from the objects behind it.</summary>
    public int? NpcLoadDoors { get; init; }

    /// <summary>NPC interactions that are blocked or risky now and are no loss: listed as warnings of their own, and in none of the numbers above.</summary>
    public int Current { get; init; }
}

/// <summary>The only code that counts access warnings and interactions: the join's totals, the app's whole view and its
/// filtered views call it (plan 13.129 ruling 2).</summary>
public static class AccessCounting
{
    /// <summary>The counts of <paramref name="view"/>, or of the interactions <paramref name="inside"/> keeps (by use and room);
    /// null for a refused join, which has no count (its <see cref="AccessJoinResult.CheckViews"/> have their own).</summary>
    public static AccessCounts? Of(AccessJoinResult view, Func<AccessUse, string?, bool>? inside = null)
    {
        if (view.Refusals.Count > 0) return null;
        inside ??= (_, _) => true;
        var t = Tally(view.Warnings, inside);
        bool npc = view.Checks.Contains(AccessCheckKind.NpcAccess), player = view.Checks.Contains(AccessCheckKind.PlayerAccess);
        return new AccessCounts(t.Warnings, npc ? t.WithNpc : null, player ? t.WithPlayer : null, t.WithBoth, t.Hosted, t.Npc + t.Player,
            npc ? t.Npc : null, player ? t.Player : null, t.Several,
            Distinct(view.Rows.Where(r => r.FindingId is null && inside(r.Use, r.Cell)).Select(r => r.Use)),
            Distinct(view.NotLost.Where(u => inside(u.Use, u.Cell)).Select(u => u.Use)), t.Outside)
        { NpcLoadDoors = npc ? t.Doors : null, Current = Distinct(view.CurrentWarnings.Select(w => w.Result).Where(u => inside(u.Use, u.Cell)).Select(u => u.Use)), NoNumber = string.Join(" and ", view.WithoutNumber) };
    }

    internal static int Distinct(IEnumerable<AccessUse> uses) => uses.Select(AccessIdentity.Use).Distinct(AccessIdentity.Same).Count();

    internal static (int Warnings, int Hosted, int WithNpc, int WithPlayer, int WithBoth, int Npc, int Player, int Several, int Outside, int Doors)
        Tally(IReadOnlyList<AccessFinding> findings, Func<AccessUse, string?, bool> inside)
    {
        var shown = findings.Where(f => f.InsideOneMod is null).DistinctBy(f => f.FindingId).Select(f => (Finding: f, In: f.Impacts.Where(i => inside(i.Use, i.Cell)).ToList()))
                            .Where(x => x.In.Count > 0).ToList();
        var own = shown.Where(x => x.Finding.HostedBy is null).ToList();
        bool Has((AccessFinding Finding, List<AccessImpact> In) x, AccessCheckKind k) => x.In.Any(i => i.Use.Kind == k);
        var impacts = shown.SelectMany(x => x.In).DistinctBy(i => AccessIdentity.Use(i.Use), AccessIdentity.Same).ToList();
        int all = Distinct(shown.SelectMany(x => x.Finding.Impacts).Select(i => i.Use));
        return (own.Count, shown.Count - own.Count, own.Count(x => Has(x, AccessCheckKind.NpcAccess)), own.Count(x => Has(x, AccessCheckKind.PlayerAccess)),
                own.Count(x => Has(x, AccessCheckKind.NpcAccess) && Has(x, AccessCheckKind.PlayerAccess)),
                impacts.Count(i => i.Use.Kind == AccessCheckKind.NpcAccess), impacts.Count(i => i.Use.Kind == AccessCheckKind.PlayerAccess),
                impacts.Count(i => i.ListedUnder > 1), all - impacts.Count, impacts.Count(i => AccessActions.IsLoadDoor(i.Use)));
    }
}
