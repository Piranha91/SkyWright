using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

// overlapprobe --self-test, Gate C: the nudge judge's rule (NudgeJudge.JudgeAll) on synthetic placed boxes, no plugins.
// A candidate is rejected when it crosses the other object of the row, or crosses any object it did not cross at its
// load-order place (another mod's, the same mod's or the base game's); a crossing already there at home is not held
// against it. Boxes are closed render boxes, half extent 10 u, unrotated:
//   S subject (NjMod.esp) home (0,0,0); O the row's other (NjOther.esp) (15,0,0), crossed at home;
//   H (NjOther.esp) (0,15,0), crossed at home; X (NjMod.esp, the subject's own mod) (-40,0,0); B (Skyrim.esm) (0,-40,0).
//   Candidates: 1 (5,0,0) crosses O; 2 (-25,0,0) crosses X only; 3 (0,-25,0) crosses B only; 4 (-8,22,0) crosses H only;
//   5 (0,60,0) crosses nothing.
static class NudgeSelfTest
{
    static readonly string[] Plugins = { "Skyrim.esm", "NjMod.esp", "NjOther.esp" };
    static readonly ModKey Mod = ModKey.FromNameAndExtension("NjMod.esp"), Other = ModKey.FromNameAndExtension("NjOther.esp"), Sky = ModKey.FromNameAndExtension("Skyrim.esm");
    internal static readonly FormKey S = new(Mod, 0x801), O = new(Other, 0x801), H = new(Other, 0x802), X = new(Mod, 0x802), B = new(Sky, 0x801);
    static readonly FormKey Cell = new(Sky, 0x900);

    static TriangleSoup Box(float h)
    {
        var v = new Vector3[8];
        for (int i = 0; i < 8; i++) v[i] = new Vector3((i & 1) == 0 ? -h : h, (i & 2) == 0 ? -h : h, (i & 4) == 0 ? -h : h);
        int[] f = { 0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5 };
        return new TriangleSoup(v, f);
    }

    internal static SurfaceOverlapCandidate Placed(FormKey key, int plugin, float x, float y, float z, TriangleSoup? shape = null, Vec3 rot = default)
    {
        var model = shape ?? Box(10f);
        var snap = new Snap(plugin, new Vec3(x, y, z), Cell, false, false, FormKey.Null, rot, 1f);
        var world = SpatialOverlap.TransformSoup(model, snap.Pos, snap.Rot, snap.Scale);
        return new SurfaceOverlapCandidate(key, snap, shape is null ? new FormKey(Sky, 0x800) : new FormKey(Sky, 0x80A), SpatialOverlap.SoupBounds(world), world, 'm', model);
    }

    public static void Run(ProbeSelfTest t)
    {
        var s = Placed(S, 1, 0, 0, 0);
        var near = new[] { Placed(O, 2, 15, 0, 0), Placed(H, 2, 0, 15, 0), Placed(X, 1, -40, 0, 0), Placed(B, 0, 0, -40, 0) };
        var poses = new (int, Vec3)[] { (1, new Vec3(5, 0, 0)), (2, new Vec3(-25, 0, 0)), (3, new Vec3(0, -25, 0)), (4, new Vec3(-8, 22, 0)), (5, new Vec3(0, 60, 0)) };
        var (home, c) = NudgeJudge.JudgeAll(s, O, near, poses, p => BaseGamePlugins.IsCoreMaster(Plugins[p]), p => Plugins[p]);
        NudgeVerdict V(int n) => c.Single(x => x.N == n);
        string Said(NudgeVerdict v) => $"clear {v.Clear}, other {v.OtherHit}, new [{string.Join(", ", v.NewCrossings.Select(h => $"{h.Key} {h.Who}"))}], inherited [{string.Join(", ", v.Inherited)}]";
        t.Check("NJ-1 at home the subject crosses the row's other object and H", home.OtherHit && home.Inherited.Contains(H), Said(home));
        t.Check("NJ-2 a candidate that still crosses the other object is rejected", !V(1).Clear && V(1).OtherHit, Said(V(1)));
        t.Check("NJ-3 a candidate with a new crossing with an object of the subject's own mod is rejected",
                !V(2).Clear && V(2).NewCrossings.Any(h => h.Key == X && h.Who == "same mod"), Said(V(2)));
        t.Check("NJ-4 a candidate with a new crossing with a base-game object is rejected",
                !V(3).Clear && V(3).NewCrossings.Any(h => h.Key == B && h.Who == "base game"), Said(V(3)));
        t.Check("NJ-5 a crossing already there at home is not held against a candidate",
                V(4).Clear && V(4).Inherited.Contains(H) && V(4).NewCrossings.Count == 0, Said(V(4)));
        t.Check("NJ-6 a candidate that crosses nothing is clear", V(5).Clear && V(5).NewCrossings.Count == 0 && !V(5).OtherHit, Said(V(5)));

        // Gate F: the app's quick judge reads the neighbourhood the probe writes (NudgeScope) and judges it with the same rule
        // (NudgeQuick over NudgeJudgeRule). A plank turned 45 degrees (PL, at (100,0,0); its long side runs south-east, as
        // SpatialOverlap.RefrRotation turns it) stands where its bounds, but not its shape, reach the subject at candidate 6 (118,18,0); candidate 7 crosses it. NJ-7: the same word from both paths on every candidate. NJ-8: the
        // footprint and height range come from the soup, not the base's object bounds (set wrong here: 2 units across).
        var plank = Placed(PL, 2, 100, 0, 0, Plank());
        var nearF = near.Append(plank).ToArray();
        var posesF = poses.Concat(new (int, Vec3)[] { (6, new Vec3(118, 18, 0)), (7, new Vec3(100, 0, 0)) }).ToArray();
        var (_, direct) = NudgeJudge.JudgeAll(s, O, nearF, posesF, p => BaseGamePlugins.IsCoreMaster(Plugins[p]), p => Plugins[p]);
        var idx = new OverlapIndex();
        foreach (var nb in nearF.Append(s)) idx.BaseObnd[nb.Base] = new Vec3(2, 2, 2);
        var file = Path.Combine(t.Root, "nudge-scope-nj7.bin");
        NudgeJudge.Scope(idx, nearF.Append(s).ToList(), new[] { S }, Array.Empty<(FormKey, Snap)>(), p => BaseGamePlugins.IsCoreMaster(Plugins[p]), p => Plugins[p], "NJ fixture").Write(file);
        var scope = NudgeScope.Read(file);
        var (quick, refused) = NudgeQuick.Prepare(scope, S.ToString(), O.ToString(), new Vec3(0, 0, 0), 137f);
        var viaScope = quick is null ? new List<(int N, NudgeWord Word)>() : quick.Judge(posesF.Select(p => (p.Item1, p.Item2)).ToList()).ToList();
        string W(bool clear, IEnumerable<string> fresh) => $"{(clear ? "clear" : "not clear")} [{string.Join(", ", fresh.OrderBy(x => x))}]";
        var pairs = posesF.Select(p => (p.Item1, Direct: W(direct.Single(d => d.N == p.Item1).Clear, direct.Single(d => d.N == p.Item1).NewCrossings.Select(h => h.Key.ToString())),
                                        Scope: viaScope.Where(v => v.N == p.Item1).Select(v => W(v.Word.Clear, v.Word.NewCrossings.Select(h => h.Key))).FirstOrDefault() ?? "missing")).ToList();
        t.Check("NJ-7 the app's quick judge over the written neighbourhood gives overlapprobe --nudge's word on every candidate (6 clear of the turned plank, 7 not)",
                refused is null && pairs.All(x => x.Direct == x.Scope) && direct.Single(d => d.N == 6).Clear && !direct.Single(d => d.N == 7).Clear,
                refused ?? string.Join("; ", pairs.Select(x => $"{x.Item1}: --nudge {x.Direct}, quick {x.Scope}")));
        var fp = quick?.Subject.Footprint;
        float span(Func<System.Numerics.Vector2, float> f) => fp is { } q && q.Outline.Length > 0 ? q.Outline.Max(f) - q.Outline.Min(f) : 0;
        t.Check("NJ-8 the subject's footprint and height range come from its mesh (20 units across and high), not its object bounds (2 units)",
                fp is { } g && MathF.Abs(span(v => v.X) - 20) < 1e-3f && MathF.Abs(span(v => v.Y) - 20) < 1e-3f && MathF.Abs(g.ZMax - g.ZMin - 20) < 1e-3f,
                fp is { } g2 ? $"outline {span(v => v.X):0.###} x {span(v => v.Y):0.###}, height {g2.ZMax - g2.ZMin:0.###}" : refused ?? "no footprint");
    }

    internal static readonly FormKey PL = new(Other, 0x803);

    /// <summary>A thin plank, half extents 40 x 2 x 10, as a closed soup turned 45 degrees in its own model (as
    /// SpatialOverlap.RefrRotation turns a reference by (0, 0, pi/4)), so its model's box is far larger than the plank:
    /// a judge that read the box instead of the soup would find candidate 6 crossing it.</summary>
    static TriangleSoup Plank()
    {
        var b = Box(1f);
        var r = SpatialOverlap.RefrRotation(new Vec3(0, 0, MathF.PI / 4));
        return new TriangleSoup(b.Vertices.Select(v => Vector3.Transform(new Vector3(v.X * 40, v.Y * 2, v.Z * 10), r)).ToArray(), b.Indices);
    }
}
