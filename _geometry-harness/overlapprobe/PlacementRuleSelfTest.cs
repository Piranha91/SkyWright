using HarnessShared;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

// overlapprobe --self-test: who a change belongs to and how deep it goes, over references recorded straight into the index.
// Plugin 0 places a wall (a closed 100 u cube at the origin, its face at x = 50); plugin 1 places a cup (a closed 20 u cube);
// plugin 2 overrides the cup. No plugin masters another. A cup at x = c reaches 60 - c units behind the wall's face.
static class PlacementRuleSelfTest
{
    static readonly ModKey Mod = new("Rules", ModType.Plugin);
    static FormKey K(uint id) => new(Mod, id);
    static readonly FormKey Cell = K(1), Wall = K(2), Cup = K(3), WallBase = K(101), CupBase = K(102), AsideBase = K(103);
    static readonly HashSet<string> Types = new(OverlapIndex.ComparedTypes, StringComparer.OrdinalIgnoreCase);

    static TriangleSoup Cube(float half, float x = 0) => ContactIndex.BoxSoup(new(new(x - half, -half, -half), new(x + half, half, half), false));
    static (TriangleSoup?, char, string?) Shape(FormKey b) => b == WallBase ? (Cube(50), 'm', null) : b == CupBase ? (Cube(10), 'm', null)
        : b == AsideBase ? (Cube(10, 500), 'm', null) : (null, '-', "no model");

    sealed record Scene(OverlapIndex Index, EnableArms Arms, List<SurfaceOverlapRow> Rows)
    {
        public OverlapCredit Credit => new(Index, PopulationMode.LoadTime, Arms, Shape, 1e-5, 2_000_000, 60);
        public SurfaceOverlapRow? Row => Rows.SingleOrDefault();
        public bool Listed => OverlapClass.Of(Rows, _ => OverlapPopulation.ModOnMod).Class.Count == 1;
        public override string ToString() => Row is { } r ? $"later {r.Later}, {r.Origin}, deepened {r.Deepened}, {r.WithoutDepth} -> {r.Depth}, {r.Why}" : $"{Rows.Count} rows";
    }

    static Scene Build(params (float X, FormKey? Base)[] cups)
    {
        var idx = new OverlapIndex();
        foreach (var b in new[] { WallBase, CupBase, AsideBase }) idx.BaseInfo[b] = ("Static", "Base" + b.ID);
        void Place(int plugin, FormKey key, float x, FormKey? b) =>
            idx.Record(plugin, Cell, FormKey.Null, new(key, "PlacedObject", null, new(x, 0, 0), default, 1, b, false, false, false, null, false));
        Place(0, Wall, 0, WallBase);
        for (int i = 0; i < cups.Length; i++) Place(i + 1, Cup, cups[i].X, cups[i].Base);
        var closure = DetectorModel.MasterClosure(Enumerable.Range(0, cups.Length + 1).Select(_ => new HashSet<int>()).ToArray());
        var arms = new EnableArms(idx);
        var found = idx.SurfaceCandidates(Shape, Types, _ => false, out _);
        var rows = OverlapIndex.SurfacePairs(found, closure).CrossHits
            .Select(h => idx.JudgeSurface(h, closure, Shape, 1e-5, 2_000_000, TimeSpan.FromSeconds(60), arms)).ToList();
        return new(idx, arms, rows);
    }

    public static void Run(ProbeSelfTest t)
    {
        // A winner that moves the cup and names no base: the older plugin's model must not answer for it.
        var noBase = Build((45, CupBase), (300, null));
        var (state, why) = noBase.Credit.Predicate(Cup, Wall);
        t.Check("PR-1 a winner without a base is not measured, never resolved", state == PhysicalState.Unmeasured && why == "a ref has no base record"
                && !noBase.Index.RefBase.ContainsKey(Cup) && noBase.Credit.Endpoint(Cup, Types).Reason == "base-unknown", $"{state}: {why}");
        var moved = Build((45, CupBase), (300, CupBase)).Credit.Predicate(Cup, Wall);
        t.Check("PR-1 control: the same move with its base is measured clear", moved.State == PhysicalState.Gone, moved.ToString());

        var swap = Build((45, AsideBase), (45, CupBase));
        t.Check("PR-2 a model swap with no move belongs to the plugin that swapped it", swap.Row is { Later: 2 } && swap.Listed && $"{swap.Row.Why}".Contains("another model"), swap.ToString());
        var forwarded = Build((45, CupBase), (45, CupBase));
        t.Check("PR-2 control: an unchanged copy leaves it with the plugin that placed it", forwarded.Row is { Later: 1 } && forwarded.Listed, forwarded.ToString());

        var deeper = Build((55, CupBase), (45, CupBase));
        t.Check("PR-3 pushed from 5 to 15 units deep: listed as deepened", deeper.Row is { Deepened: true, Later: 2, Depth: { } now, WithoutDepth: { } was }
                && MathF.Abs(now - 15) < .1f && MathF.Abs(was - 5) < .1f && deeper.Listed, deeper.ToString());
        var nudged = Build((55, CupBase), (53, CupBase));
        t.Check("PR-3 control: 2 units deeper stays inherited", nudged.Row is { Deepened: false } && !nudged.Listed, nudged.ToString());
        t.Check("PR-3 recheck: a deepened pair holds, and is gone once back at its earlier depth",
                deeper.Credit.Predicate(Cup, Wall, 5f).State == PhysicalState.Holds && nudged.Credit.Predicate(Cup, Wall, 5f).State == PhysicalState.Gone
                && nudged.Credit.Predicate(Cup, Wall).State == PhysicalState.Holds, $"{nudged.Credit.Predicate(Cup, Wall, 5f)}");

        var thin = Build((59, CupBase));
        t.Check("PR-4 a crossing 1 unit deep is still listed, and reads as thin", thin.Listed && thin.Row!.Depth is <= OverlapDepth.Thin and > 0, thin.ToString());
        var panel = new TriangleSoup([new(0, -10, -10), new(0, 10, -10), new(0, 10, 10), new(0, -10, 10)], [0, 1, 2, 0, 2, 3]);
        var beam = ContactIndex.BoxSoup(new(new(-60, -5, -5), new(60, 5, 5), false));
        t.Check("PR-4 a beam clean through an open panel is not called thin", OverlapDepth.Of(beam, panel) is null, $"{OverlapDepth.Of(beam, panel)}");

        // Without a depth the row says what the surfaces were measured to do, and no more.
        string Words(string relation, float? depth) => OverlapClass.DepthWords(thin.Row! with { Depth = depth, Deepened = false,
            Hit = thin.Row.Hit with { Query = thin.Row.Hit.Query with { SurfaceRelation = relation } } }, "Later.esp");
        t.Check("PR-6 crossing, depth not measured", Words("crossing", null) == "they go through each other, how deep was not measured", Words("crossing", null));
        foreach (var relation in new[] { "touching", "coplanar_overlap" })
            t.Check($"PR-6 {relation}, depth not measured: never said to go through", Words(relation, null)
                    == "their surfaces touch, how deep they go into each other was not measured", Words(relation, null));
        t.Check("PR-6 enclosed with the surfaces apart: neither a crossing nor a touch", Words("separated", null) == "one is inside the other, how deep was not measured", Words("separated", null));
        t.Check("PR-6 a measured thin crossing keeps its own words", Words("crossing", 1f) == "barely touching, 1 u deep", Words("crossing", 1f));

        // A model measured shut, on a reference that starts open and on one that does not.
        (TriangleSoup?, char, string?) Shut(FormKey b) => b == CupBase ? (Cube(10), OverlapIndex.ShutModel, null) : Shape(b);
        foreach (bool open in new[] { true, false })
        {
            var s = Build((45, CupBase));
            if (open) s.Index.RefOpenByDefault.Add(Cup);
            int found = s.Index.SurfaceCandidates(Shut, Types, _ => false, out var skips).Count;
            var p = (s.Credit with { Geometry = Shut }).Predicate(Cup, Wall).State;
            t.Check($"PR-5 a container measured shut, starts open {open}", open ? found == 1 && skips.NoGeometry == 1 && p == PhysicalState.Unmeasured
                    : found == 2 && p == PhysicalState.Holds, $"{found} candidates, {skips.NoGeometry} unread, {p}");
        }
    }
}
