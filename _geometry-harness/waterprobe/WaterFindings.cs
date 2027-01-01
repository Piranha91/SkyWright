using HarnessShared;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

// waterprobe's decisions, out of the top-level statements so --self-test calls the code the run calls: the seam pass and
// which seams are rows, which cells are missing water, who a seam row names, and how a --base row is re-measured.
static class WaterFindings
{
    /// <summary>The seam pass over every border with water on a side, now or in the base game: the pairs that differ in either
    /// (<paramref name="Rows"/>), how many were judged, and how many were not, by reason.</summary>
    public sealed record SeamPass(List<SeamRow> Rows, int Judged, Dictionary<string, long> Unjudged);

    /// <summary>Every edge-adjacent pair of exterior cells, the base game's border against the winner's. A pair at a grid square
    /// two records share, one with a water height no record states, and one with no readable ground are counted as not judged.</summary>
    public static SeamPass Seams(List<Row> ext, CellBoundaryIndex idx, Dictionary<FormKey, Row> byKey, float eps)
    {
        var rows = new List<SeamRow>(); int judged = 0;
        var unjudged = new Dictionary<string, long>(); var shared = new HashSet<(FormKey, int, int, CellEdge)>();
        void Skip(string why) => unjudged[why] = unjudged.GetValueOrDefault(why) + 1;
        static bool Watered(Row r) => r.RWin.Has || r.RTruth.Has;
        foreach (var a in ext)
        {
            if (!a.Cell.HasGrid) continue;     // a worldspace's persistent cell has no grid, so no edge neighbours
            foreach (var edge in new[] { CellEdge.East, CellEdge.North })
            {
                var at = (a.Cell.Worldspace, a.Cell.GX + (edge == CellEdge.East ? 1 : 0), a.Cell.GY + (edge == CellEdge.North ? 1 : 0));
                if (idx.AtGrid(at.Item1, at.Item2, at.Item3) is not { } keys) continue;
                var beside = keys.Where(byKey.ContainsKey).Select(k => byKey[k]).ToList();
                if (beside.Count == 0 || !Watered(a) && !beside.Any(Watered)) continue;
                if (a.Dup || keys.Count > 1)
                {
                    if (shared.Add((a.Cell.Worldspace, a.Cell.GX, a.Cell.GY, edge))) Skip("DuplicateCell");
                    continue;
                }
                var b = beside[0];
                var now = CellBoundaryIndex.BorderOf(a.J.Steps[^1], b.J.Steps[^1], edge, eps);
                // With no ground to measure, a border no mod touches is still the base game's.
                if (now == WaterBorder.NoGround && !a.J.Touched && !b.J.Touched) { judged++; continue; }
                var verdict = DetectorModel.WaterSeam(CellBoundaryIndex.BorderOf(a.J.TruthStep, b.J.TruthStep, edge, eps), now);
                if (verdict == WaterSeamVerdict.Unmeasured) { Skip(now == WaterBorder.NoHeight ? "NoWaterHeight" : "NoReadableGround"); continue; }
                judged++;
                if (verdict == WaterSeamVerdict.None) continue;
                var by = verdict == WaterSeamVerdict.Seam ? CellBoundaryIndex.BorderBrokenBy(a.J, b.J, edge, eps) : null;
                rows.Add(new SeamRow(a, b, edge == CellEdge.East ? "E" : "N", verdict, by?.Plugin ?? -1, by?.SideA ?? true, by?.Ground ?? false, DetectorModel.BorderState(now)));
            }
        }
        return new SeamPass(rows, judged, unjudged);
    }

    /// <summary>The order a run lists cells in: nearest a --near cell first (another worldspace than --world after it),
    /// else Tamriel first, then by distance from the origin. A cell with no grid (a worldspace's persistent cell) comes
    /// after every cell with one, never by its sentinel (the held-out run's waterprobe died on Math.Abs of it).</summary>
    public static double Rank(CellInfo c, (int X, int Y)? near, bool outsideWorldFilter, bool tamriel)
    {
        if (!c.HasGrid) return 1e9;
        if (near is { } n) return Math.Max(Math.Abs((long)c.GX - n.X), Math.Abs((long)c.GY - n.Y)) + (outsideWorldFilter ? 10_000 : 0);
        return (tamriel ? 0 : 100_000) + Math.Abs((long)c.GX) + Math.Abs((long)c.GY);
    }

    /// <summary>The seam rows a run lists and emits: Seam only (Inherited is the floor, Joined a fixer's shape).</summary>
    public static IEnumerable<SeamRow> SeamRows(IEnumerable<SeamRow> seams) => seams.Where(s => s.Verdict == WaterSeamVerdict.Seam);

    /// <summary>The missing-water candidates.</summary>
    public static IEnumerable<Row> Missing(IEnumerable<Row> ext) => ext.Where(r => r.Missing);

    /// <summary>A seam row is filed under the side whose change made it, and names the plugin whose water stands on the other.</summary>
    public static (Row Attributed, Row Other) Attribute(SeamRow s) => s.SideA ? (s.A, s.B) : (s.B, s.A);

    static string U(float? z) => (z ?? 0f).ToString("0.#");

    /// <summary>A missing-water row in the modder's words: where, and what the plugin did.</summary>
    public static string MissingSentence(Row r, Func<CellInfo, string> cell, Func<int, string> plugin)
    {
        var (was, now) = (r.J.Loss!.Before, r.J.Loss.After); string by = plugin(r.J.Loss.By);
        string how = !now.Water.Has && !DetectorModel.HasSurface(now.Tuple.Height) ? $"{by} gives the cell a water height the game reads as no water."
            : !now.Water.Has ? $"{by} turns off the cell's water."
            : was.Water.Z == now.Water.Z ? $"{by} raises the ground above the water, which stands at {U(now.Water.Z)}."
            : was.Tuple == now.Tuple ? $"{by} moves the worldspace's default water height from {U(was.Water.Z)} to {U(now.Water.Z)}, which is under the ground here."
            : $"{by} moves the water from {U(was.Water.Z)} to {U(now.Water.Z)}, which is under the ground here.";
        return $"The water in {cell(r.Cell)} is gone. {how}";
    }

    /// <summary>A seam row in the modder's words: where, how the two differ, and which plugin's change did it.</summary>
    public static string SeamSentence(SeamRow s, Func<CellInfo, string> cell, Func<int, string> plugin, Func<string?, string> water, float eps)
        => $"The water does not match between {cell(s.A.Cell)} and {cell(s.B.Cell)}. {Differs(s.A, s.B, water, eps)}"
           + (s.By < 0 ? "" : s.Ground ? $" {plugin(s.By)} lowers the ground so that it shows." : $" {plugin(s.By)} made the change.");

    static string Differs(Row a, Row b, Func<string?, string> water, float eps)
        => a.RWin.Z is { } za && b.RWin.Z is { } zb && MathF.Abs(za - zb) > eps ? $"It stands at {U(za)} on one side and {U(zb)} on the other."
         : $"The two sides use different water types, {water(a.RWin.Water)} and {water(b.RWin.Water)}.";

    /// <summary>--base: each base row re-measured under this order. A cell or border that cannot be measured here is Unmeasured,
    /// never Gone: nothing unread is credited as repaired.</summary>
    public static List<Predicate> Predicates(IReadOnlyList<Conflict> baseRows, Dictionary<FormKey, Row> byKey, float eps, Func<string?, string> water)
    {
        var predicates = new List<Predicate>();
        foreach (var c in baseRows)
        {
            string? other = c.Alternative is { Count: > 0 } alt ? alt[0].FormKey : null;
            foreach (var rec in c.Necessary)
            {
                void Add(PhysicalState state, string why) => predicates.Add(new Predicate(c.Kind, c.A, c.B, rec.FormKey, other, state, why));
                if (!FormKey.TryFactory(rec.FormKey, out var fk) || !byKey.TryGetValue(fk, out var r)) Add(PhysicalState.Unmeasured, "the cell is not in this order");
                // An untouched cell with no ground is clean in a scan, but it does not show that water lost elsewhere is back.
                else if (c.Kind == "WATER-MISSING" && r.J.Steps[^1].Shown is null && r.Physical == PhysicalState.Gone)
                    Add(PhysicalState.Unmeasured, "There is no landscape here to measure the water against, so whether it shows again is not known.");
                else if (c.Kind == "WATER-MISSING") Add(r.Physical, r.MissingWhy);
                else if (c.Kind == "WATER-SEAM" && other is not null && FormKey.TryFactory(other, out var ok) && byKey.TryGetValue(ok, out var o) && EdgeTo(r.Cell, o.Cell) is { } edge)
                {
                    if (r.Dup || o.Dup) { Add(PhysicalState.Unmeasured, "Two cell records share one of these grid squares."); continue; }
                    var now = CellBoundaryIndex.BorderOf(r.J.Steps[^1], o.J.Steps[^1], edge, eps);
                    Add(DetectorModel.BorderState(now), now switch
                    {
                        WaterBorder.Dry => "One side has no water now.",
                        WaterBorder.Joined => "The water matches along this border.",
                        WaterBorder.Buried => "The water on both sides is under the ground at this border.",
                        WaterBorder.NoHeight => "No record states the height of the water on one side.",
                        WaterBorder.NoGround => "The landscape on one side cannot be measured, so whether the water shows is not known.",
                        _ => Differs(r, o, water, eps),
                    });
                }
                else Add(PhysicalState.Unmeasured, "not a water row");
            }
        }
        return predicates;
    }

    static CellEdge? EdgeTo(CellInfo a, CellInfo b) => a.Worldspace != b.Worldspace || !a.HasGrid || !b.HasGrid ? null : (b.GX - a.GX, b.GY - a.GY) switch
    { (1, 0) => CellEdge.East, (-1, 0) => CellEdge.West, (0, 1) => CellEdge.North, (0, -1) => CellEdge.South, _ => null };
}
