using HarnessShared;
using SkyWright.Engine;
using Mutagen.Bethesda.Plugins;

// seamprobe's decisions, out of the top-level statements so --self-test calls the code the run calls: which edge-adjacent
// pairs are measured and which are the Bethesda floor, which pairs are the class, and how a --base row is re-measured.
static class SeamFindings
{
    /// <summary>The exterior grid cells with a LAND statement: heights, one that declares none, or one that cannot be read.</summary>
    public static List<CellInfo> LandCells(CellBoundaryIndex idx)
        => idx.Cells.Values.Where(c => !c.Interior && c.GX != int.MinValue && c.HasLandStatement).ToList();

    /// <summary>Pass 2: every edge-adjacent pair (east and north of each LAND cell), skipping cells at a duplicate grid
    /// point, with both-winners-Bethesda marked. MeasurePair refuses a pair where either winner's LAND gives no heights; it is
    /// counted here: Unreadable when a side cannot be read, else Heightless (a side declares no ground).</summary>
    public static (List<Pair> Pairs, int DupSkipped, int Heightless, int Unreadable) MeasurePairs(CellBoundaryIndex idx, List<CellInfo> landCells,
        IReadOnlyList<HashSet<int>> closure, float eps, Func<int, PluginKind> kind)
    {
        var pairs = new List<Pair>();
        int dupSkipped = 0, heightless = 0, unreadable = 0;
        var dupGrid = new HashSet<(FormKey, int, int)>(idx.DuplicateGridPoints().Select(d => d.Grid));
        foreach (var a in landCells)
        {
            if (dupGrid.Contains((a.Worldspace, a.GX, a.GY))) { dupSkipped++; continue; }
            foreach (var (dx, dy, ea) in new[] { (1, 0, CellEdge.East), (0, 1, CellEdge.North) })
            {
                var b = idx.Single(a.Worldspace, a.GX + dx, a.GY + dy);
                if (b is null || !b.HasLandStatement) continue;
                var m = CellBoundaryIndex.MeasurePair(a, b, ea, closure, eps, kind);
                if (m is null) { if (a.LandWinnerUnreadable || b.LandWinnerUnreadable) unreadable++; else heightless++; continue; }
                bool bothBethesda = kind(a.Land[^1].Plugin) == PluginKind.Bethesda && kind(b.Land[^1].Plugin) == PluginKind.Bethesda;
                pairs.Add(new Pair(m, dx == 1 ? "E" : "N", a.Land[^1].Plugin, b.Land[^1].Plugin, bothBethesda));
            }
        }
        return (pairs, dupSkipped, heightless, unreadable);
    }

    /// <summary>The class: pairs where a mod leaves a step of more than eps that the base game does not have, or widens one it does.
    /// A step Bethesda ships is not a row, whoever repainted or copied the ground beside it.</summary>
    public static List<Pair> Class(List<Pair> pairs) => pairs.Where(p => !p.BaseGame && p.Verdict == LandSeamVerdict.Seam).ToList();

    /// <summary>A row in the modder's words: where, how big, and which plugin's change did it.</summary>
    public static string Sentence(Pair p, Func<CellInfo, string> cell, Func<int, string> plugin)
    {
        string by = plugin(p.Later), other = plugin(p.OtherPlugin);
        string made = p.PrevDelta is null ? $"{by} adds ground on one side that does not meet the other."
            : p.Origin == SeamOrigin.Worsened ? $"There was already a step of {p.PrevDelta:0} units there. {by} made it larger."
            : $"The ground met there until {by} changed it.";
        string blind = p.Sight == SeamSight.Blind && p.Later != p.OtherPlugin ? $" {by} was not made to fit the ground from {other}." : "";
        return $"The ground does not meet between {cell(p.A)} and {cell(p.B)}. {Step(p)} {made}{blind}";
    }

    /// <summary>The size of the step, and along how much of the border it stands.</summary>
    public static string Step(Pair p) => $"There is a step of up to {p.StepDelta:0} units at {p.StepPoints} of the {LandHeight.Side} points along their border.";

    /// <summary>--base: each base row re-measured under this order. Holds while a mod's step of more than eps still stands; Gone
    /// only when the edge was measured and it does not; a pair whose ground gives no heights is Unmeasured, never Gone.</summary>
    public static List<Predicate> Predicates(IReadOnlyList<Conflict> baseRows, List<Pair> pairs, float eps)
    {
        var byPair = new Dictionary<string, Pair>();
        foreach (var p in pairs) { byPair[$"{p.A.Key}|{p.B.Key}"] = p; byPair[$"{p.B.Key}|{p.A.Key}"] = p; }
        var predicates = new List<Predicate>();
        foreach (var c in baseRows)
        {
            string? other = c.Alternative is { Count: > 0 } alt ? alt[0].FormKey : null;
            foreach (var rec in c.Necessary)
            {
                if (c.Kind != "LAND-SEAM" || other is null || !byPair.TryGetValue($"{rec.FormKey}|{other}", out var p))
                { predicates.Add(new Predicate(c.Kind, c.A, c.B, rec.FormKey, other, PhysicalState.Unmeasured, c.Kind != "LAND-SEAM" ? "not a land-seam row" : "The ground on one side could not be measured in this order.")); continue; }
                predicates.Add(new Predicate(c.Kind, c.A, c.B, rec.FormKey, other, p.StepDelta > eps && !p.BaseGame ? PhysicalState.Holds : PhysicalState.Gone,
                    p.BaseGame ? "Only the base game's own step is left." : p.StepDelta > eps ? Step(p) : "The ground meets along this border."));
            }
        }
        return predicates;
    }
}
