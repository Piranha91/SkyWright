using System.Numerics;
using Xunit;

namespace SkyWright.Engine.Tests;

/// <summary>Gate F: the nudge's footprint prefilter. Footprints apart in plan are never two shapes that cross (the pair test
/// overlapprobe pairs with, <see cref="SurfaceQueryOutcome.QueryPlaced"/>, is the judge), so the quick judge with the prefilter
/// gives the same word as without it. Seeded random shapes and poses, every rotation axis used; real lab pairs are measured in
/// GATE-F-DESIGN.md (M1, "prefilterViolations").</summary>
[Trait("tier", "unit")]
public sealed class NudgeFootprintTests
{
    static TriangleSoup Box(float hx, float hy, float hz)
    {
        var v = new Vector3[8];
        for (int i = 0; i < 8; i++) v[i] = new Vector3((i & 1) == 0 ? -hx : hx, (i & 2) == 0 ? -hy : hy, (i & 4) == 0 ? -hz : hz);
        int[] f = { 0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5 };
        return new TriangleSoup(v, f);
    }

    /// <summary>An open, non-convex soup: two tilted sheets meeting in a ridge, the kind a footprint's hull grows around.</summary>
    static TriangleSoup Ridge(float w, float d, float h)
    {
        var v = new[] { new Vector3(-w, -d, 0), new Vector3(w, -d, 0), new Vector3(-w, 0, h), new Vector3(w, 0, h), new Vector3(-w, d, 0), new Vector3(w, d, 0) };
        return new TriangleSoup(v, new[] { 0, 1, 2, 1, 3, 2, 2, 3, 4, 3, 5, 4 });
    }

    static TriangleSoup Shape(Random r) => r.Next(3) switch
    {
        0 => Box(1 + (float)r.NextDouble() * 20, 1 + (float)r.NextDouble() * 20, 1 + (float)r.NextDouble() * 20),
        1 => Box(0.5f + (float)r.NextDouble() * 40, 0.5f + (float)r.NextDouble() * 3, 1 + (float)r.NextDouble() * 15),
        _ => Ridge(2 + (float)r.NextDouble() * 20, 2 + (float)r.NextDouble() * 20, 1 + (float)r.NextDouble() * 20),
    };

    static NudgeShape Placed(string key, TriangleSoup m, Random r, float spread)
    {
        float A() => (float)(r.NextDouble() * 2 * Math.PI);
        float S() => (float)((r.NextDouble() * 2 - 1) * spread);
        var rot = r.Next(4) == 0 ? new Vec3(0, 0, A()) : new Vec3(A(), A(), A());
        return new NudgeShape(key, m, new Vec3(S(), S(), S() * 0.3f), rot, 0.5f + (float)r.NextDouble() * 1.5f);
    }

    [Fact]
    public void Footprints_apart_in_plan_are_never_two_shapes_that_cross()
    {
        var r = new Random(20261127);
        int apart = 0, crossing = 0, wrong = 0;
        string? first = null;
        for (int i = 0; i < 3000; i++)
        {
            var a = Placed("a", Shape(r), r, 30); var b = Placed("b", Shape(r), r, 30);
            if (SpatialOverlap.BoxDistance(a.Bounds, b.Bounds) > 1e-3f) continue;      // the judge never asks those
            var q = SurfaceQueryOutcome.QueryPlaced(a.World, a.Placed, b.World, b.Placed, NudgeJudgeRule.Tolerance, NudgeJudgeRule.MaxTrianglePairs, NudgeJudgeRule.PairTimeout);
            bool isApart = Footprint.Apart(a.Footprint, b.Footprint, NudgeJudgeRule.PlanMargin);
            if (q.Intersects == true) crossing++;
            if (!isApart) continue;
            apart++;
            if (q.Intersects != false) { wrong++; first ??= $"pair {i}: footprints apart, the pair test says {q.Intersects?.ToString() ?? "undecided"} ({q.SurfaceRelation}) at {a.Pos} rot {a.Rot} / {b.Pos} rot {b.Rot}"; }
        }
        Assert.True(wrong == 0, $"{wrong} pair(s) ruled out by their footprints are not apart by the pair test; the first: {first}");
        Assert.True(apart >= 100 && crossing >= 100, $"the sample does not exercise both sides: {apart} pair(s) apart in plan, {crossing} crossing");
    }

    [Fact]
    public void The_quick_judge_gives_the_same_word_with_and_without_the_footprint_prefilter()
    {
        var r = new Random(4711);
        int ruledOut = 0, places = 0;
        for (int scene = 0; scene < 40; scene++)
        {
            var near = Enumerable.Range(0, 12).Select(i => Placed("n" + i, Shape(r), r, 60)).ToList();
            var subject = Placed("s", Shape(r), r, 10);
            var home = NudgeJudgeRule.At(subject, subject.Pos, near, "n0");
            var homeAll = NudgeJudgeRule.At(subject, subject.Pos, near, "n0", prefilter: false);
            for (int k = 0; k < 15; k++)
            {
                var pos = new Vec3(subject.Pos.X + (float)(r.NextDouble() * 2 - 1) * 60, subject.Pos.Y + (float)(r.NextDouble() * 2 - 1) * 60, subject.Pos.Z);
                var fast = NudgeJudgeRule.At(subject, pos, near, "n0");
                var all = NudgeJudgeRule.At(subject, pos, near, "n0", prefilter: false);
                var wf = NudgeJudgeRule.Word(home, fast); var wa = NudgeJudgeRule.Word(homeAll, all);
                string Said(NudgePlace p, NudgeWord w) => $"{w.Clear} other {p.OtherHit} hits [{string.Join(",", p.Hits.Select(h => h.Key).Order())}] unknown [{string.Join(",", p.Unknown.Order())}]";
                Assert.True(Said(fast, wf) == Said(all, wa), $"scene {scene}, place {k}: with the prefilter {Said(fast, wf)}, without {Said(all, wa)}");
                ruledOut += fast.RuledOut; places++;
            }
        }
        Assert.True(ruledOut > 0, $"the prefilter ruled out no pair in {places} places; the test does not exercise it");
    }

    /// <summary>Review round 2 (F4): a plank made of two boxes that cross each other (a self-touching mesh, which the pair query
    /// refuses to decide), turned 45 degrees in its own model, beside the subject: their bounds meet, their footprints are apart.</summary>
    static TriangleSoup CrossedPlank()
    {
        var a = Box(40, 2, 10); var r = SpatialOverlap.RefrRotation(new Vec3(0, 0, MathF.PI / 4));
        var v = a.Vertices.Select(x => x).Concat(a.Vertices.Select(x => x + new Vector3(5, 0, 1))).Select(x => Vector3.Transform(x, r)).ToArray();
        return new TriangleSoup(v, a.Indices.Concat(a.Indices.Select(i => i + 8)).ToArray());
    }

    [Fact]
    public void A_place_whose_only_new_neighbour_is_an_undecidable_pair_apart_in_plan_is_not_clear()
    {
        var plank = new NudgeShape("plank", CrossedPlank(), new Vec3(100, 0, 0), new Vec3(0, 0, 0), 1f);
        var subject = new NudgeShape("subject", Box(10, 10, 10), new Vec3(300, 300, 0), new Vec3(0, 0, 0), 1f);
        var near = new[] { plank };
        var place = new Vec3(118, 18, 0);
        var at = Footprint.Of(subject.Summary, place, subject.Rot, subject.Scale);
        var world = SpatialOverlap.TransformSoup(subject.Summary.Model, place, subject.Rot, subject.Scale);
        var q = SurfaceQueryOutcome.QueryPlaced(world, new SurfaceQueryOutcome.Placed(subject.Summary.Model, place, subject.Rot, subject.Scale), plank.World, plank.Placed,
                                               NudgeJudgeRule.Tolerance, NudgeJudgeRule.MaxTrianglePairs, NudgeJudgeRule.PairTimeout);
        // the fixture's own premise: bounds meet, footprints apart, and the pair query cannot decide the pair
        Assert.True(SpatialOverlap.BoxDistance(SpatialOverlap.SoupBounds(world), plank.Bounds) <= 1e-3f && Footprint.Apart(at, plank.Footprint, NudgeJudgeRule.PlanMargin) && q.Intersects is null,
            $"the fixture is not what it says: box distance {SpatialOverlap.BoxDistance(SpatialOverlap.SoupBounds(world), plank.Bounds)}, apart {Footprint.Apart(at, plank.Footprint, NudgeJudgeRule.PlanMargin)}, query {q.Intersects?.ToString() ?? "undecided"} ({q.Reason})");
        var home = NudgeJudgeRule.At(subject, subject.Pos, near, "other");
        var word = NudgeJudgeRule.Word(home, NudgeJudgeRule.At(subject, place, near, "other"));
        Assert.True(!word.Clear && word.NewUnknown.Contains("plank"),
            $"a place whose only new neighbour is a pair the query cannot decide reads {(word.Clear ? "clear" : "not clear")} (new undecided: [{string.Join(", ", word.NewUnknown)}]); apart in plan does not make the probe decide it");
    }

    [Fact]
    public void The_neighbourhood_said_as_squares_is_the_neighbourhood_rule()
    {
        var r = new Random(99);
        for (int i = 0; i < 20000; i++)
        {
            bool ia = r.Next(5) == 0, ib = r.Next(5) == 0;
            string sa = r.Next(2) == 0 ? "W" : "C1", sb = r.Next(2) == 0 ? "W" : "C1";
            var a = new Vec3((float)(r.NextDouble() * 40000 - 20000), (float)(r.NextDouble() * 40000 - 20000), 0);
            var b = new Vec3((float)(r.NextDouble() * 40000 - 20000), (float)(r.NextDouble() * 40000 - 20000), 0);
            bool rule = NudgeQuick.InNeighbourhood(ia, sa, a, ib, sb, b);
            bool squares = NudgeQuick.NeighbourSquares(ia, sa, a).Contains(NudgeQuick.Square(ib, sb, b));
            Assert.True(rule == squares, $"{ia} {sa} {a} / {ib} {sb} {b}: the rule says {rule}, the squares {squares}");
        }
    }

    [Fact]
    public void A_footprint_is_the_outline_of_the_placed_mesh_seen_from_above()
    {
        var plank = Box(40, 2, 10);
        var s = new NudgeShape("p", plank, new Vec3(100, 50, 7), new Vec3(0, 0, 0), 1.5f);
        var o = s.Footprint.Outline;
        Assert.True(MathF.Abs(o.Max(v => v.X) - o.Min(v => v.X) - 120) < 1e-3f && MathF.Abs(o.Max(v => v.Y) - o.Min(v => v.Y) - 6) < 1e-3f,
            $"the outline spans {o.Max(v => v.X) - o.Min(v => v.X)} x {o.Max(v => v.Y) - o.Min(v => v.Y)}, not the placed plank's 120 x 6");
        Assert.True(MathF.Abs(s.Footprint.ZMin - (7 - 15)) < 1e-3f && MathF.Abs(s.Footprint.ZMax - (7 + 15)) < 1e-3f, $"height range {s.Footprint.ZMin}..{s.Footprint.ZMax}, not -8..22");
        Assert.Equal(4, o.Length);
    }
}
