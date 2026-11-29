using System.Diagnostics;
using System.Numerics;
using Xunit;
using Xunit.Abstractions;

namespace SkyWright.Engine.Tests;

/// <summary>Proposal 04 N3 (2026-11-29): the quick judge's neighbourhood makes a neighbour's exact shape only when its placed
/// model box (<see cref="NudgeScope.ReachOf"/>) is not apart from the reach box, and still decides on the exact bounds, so the
/// judge's neighbourhood, home place and words are the ones building every shape first gives (<see cref="NudgeQuick.Exact"/>).
///   NR-1  synthetic: a far neighbour's shape is never made; a neighbour whose placed model box reaches but whose exact bounds
///         do not is still left out; one whose exact bounds touch the reach box is kept; the batch's moved places likewise;
///   NR-2  the lab (set NUDGE_LAB_SCOPE to an overlapprobe --nudge-scope file): for each of up to NUDGE_LAB_SUBJECTS seeds, the
///         neighbourhood, the home place and the words at 64 places equal the exact mode's; both modes timed.</summary>
[Trait("tier", "unit")]
public sealed class NudgeReachTests
{
    readonly ITestOutputHelper _out;
    public NudgeReachTests(ITestOutputHelper output) => _out = output;

    static TriangleSoup Box(float h)
    {
        var v = new Vector3[8];
        for (int i = 0; i < 8; i++) v[i] = new Vector3((i & 1) == 0 ? -h : h, (i & 2) == 0 ? -h : h, (i & 4) == 0 ? -h : h);
        int[] f = { 0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5 };
        return new TriangleSoup(v, f);
    }

    /// <summary>A thin rod along the model's diagonal: its model box is a 200-unit square, but turned 45 degrees it lies along X,
    /// two units wide, so its placed model box is far wider than its placed shape. (A quarter turn of +45 degrees in the
    /// references' sense, RefrRotation, lays it along X.)</summary>
    static TriangleSoup DiagonalRod()
    {
        var a = new Vector3(-100, -100, -1); var b = new Vector3(100, 100, -1); var d = new Vector3(0.7f, -0.7f, 0);
        var v = new[] { a - d, a + d, b - d, b + d, a - d + new Vector3(0, 0, 2), a + d + new Vector3(0, 0, 2), b - d + new Vector3(0, 0, 2), b + d + new Vector3(0, 0, 2) };
        int[] f = { 0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5 };
        return new TriangleSoup(v, f);
    }

    static (string Key, bool Other, IReadOnlyList<string> Near, IReadOnlyList<string> NearMoved, string Home, string Words, int Shapes, double Prepare) Judge(
        NudgeScope scope, string subject, string other, float reach, IReadOnlyDictionary<string, Vec3>? moved, IReadOnlyList<(int, Vec3)> places, bool exact)
    {
        NudgeQuick.Exact = exact;
        try
        {
            var (q, no) = NudgeQuick.Prepare(scope, subject, new HashSet<string>(StringComparer.Ordinal) { other }, null, reach, moved, null);
            Assert.True(q is not null, "the fixture's judge refused: " + no);
            string Place(NudgePlace p) => $"{p.OtherHit}|{string.Join(",", p.Hits.Select(h => h.Key + ":" + h.Relation))}|{string.Join(",", p.Unknown)}";
            var words = q!.Judge(places);
            return (subject, false, q.Near.Select(s => s.Key).ToList(), q.NearMoved.Select(s => s.Key + "@" + s.Pos).ToList(), Place(q.Home),
                    string.Join(";", words.Select(w => $"{w.N}:{w.Word.Clear}/{w.Word.OtherHit}/{string.Join(",", w.Word.NewCrossings.Select(c => c.Key))}/{string.Join(",", w.Word.NewUnknown)}")),
                    scope.ShapesMade, q.PrepareSeconds);
        }
        finally { NudgeQuick.Exact = false; }
    }

    static NudgeScope Fixture()
    {
        // S the subject (a 5-unit box at the origin), O its other (crossing it), F far, R the turned rod whose placed model box
        // reaches the subject's reach box while its shape lies 60 units north, T a box whose exact bounds touch the reach box
        var models = new[] { Box(5), DiagonalRod() };
        var at = new (string Key, int Model, Vec3 Pos, Vec3 Rot)[]
        {
            ("000801:Fx.esm", 0, new Vec3(0, 0, 0), new Vec3(0, 0, 0)),
            ("000802:Fx.esm", 0, new Vec3(6, 0, 0), new Vec3(0, 0, 0)),
            ("000803:Fx.esm", 0, new Vec3(1000, 0, 0), new Vec3(0, 0, 0)),
            ("000804:Fx.esm", 1, new Vec3(0, 60, 0), new Vec3(0, 0, MathF.PI / 4)),
            ("000805:Fx.esm", 0, new Vec3(0, -20, 0), new Vec3(0, 0, 0)),   // its bounds y [-25, -15] touch the reach box y >= -15
        };
        var entries = at.Select(a => new NudgeScope.Entry(a.Key, 0, "000900:Fx.esm", a.Model, a.Pos, a.Rot, 1f, "000A00:Fx.esm", true)).ToList();
        return new NudgeScope(new[] { "Fx.esm" }, new[] { false }, models, entries, Array.Empty<(string, string, Vec3)>(), at.Select(a => a.Key).ToList(), "fixture", new[] { "000A00:Fx.esm" });
    }

    [Fact]
    public void NR1_only_shapes_the_judge_may_need_are_made_and_the_answer_is_the_exact_ones()
    {
        var places = Enumerable.Range(0, 16).Select(i => (i + 1, new Vec3(MathF.Cos(i * MathF.PI / 8) * 12, MathF.Sin(i * MathF.PI / 8) * 12, 0))).ToList();
        // the rod's premise: its placed model box reaches the reach box, its exact bounds do not
        var probe = Fixture();
        var rod = probe.Find("000804:Fx.esm")!;
        var reachBox = new Aabb(new Vec3(-15, -15, -15), new Vec3(15, 15, 15), false);
        Assert.True(SpatialOverlap.BoxDistance(reachBox, probe.ReachOf(rod)) <= 0 && SpatialOverlap.BoxDistance(reachBox, probe.ShapeOf(rod).Bounds) > 0,
            $"premise: the rod's placed model box {probe.ReachOf(rod)} must reach the reach box and its exact bounds {probe.ShapeOf(rod).Bounds} must not");

        foreach (var moved in new IReadOnlyDictionary<string, Vec3>?[] { null, new Dictionary<string, Vec3> { ["000803:Fx.esm"] = new Vec3(2000, 0, 0), ["000805:Fx.esm"] = new Vec3(0, -21, 0) } })
        {
            var exact = Judge(Fixture(), "000801:Fx.esm", "000802:Fx.esm", 10f, moved, places, exact: true);
            var quick = Judge(Fixture(), "000801:Fx.esm", "000802:Fx.esm", 10f, moved, places, exact: false);
            string m = moved is null ? "one object" : "a batch";
            Assert.True(quick.Near.SequenceEqual(exact.Near) && quick.NearMoved.SequenceEqual(exact.NearMoved),
                $"{m}: the neighbourhood must be the exact mode's: [{string.Join(", ", quick.Near)}] / [{string.Join(", ", quick.NearMoved)}] against [{string.Join(", ", exact.Near)}] / [{string.Join(", ", exact.NearMoved)}]");
            Assert.True(quick.Near.Contains("000805:Fx.esm") && quick.Near.Contains("000802:Fx.esm") && !quick.Near.Contains("000804:Fx.esm") && !quick.Near.Contains("000803:Fx.esm"),
                $"{m}: the touching box and the other are in, the rod and the far box out: [{string.Join(", ", quick.Near)}]");
            Assert.True(quick.Home == exact.Home && quick.Words == exact.Words, $"{m}: the home place and every word must be the exact mode's:\n{quick.Home} {quick.Words}\n{exact.Home} {exact.Words}");
            Assert.True(quick.Shapes < exact.Shapes, $"{m}: the far box's shape must never be made: {quick.Shapes} shape(s) made against the exact mode's {exact.Shapes}");
        }
    }

    [NudgeLabScopeFact]
    public void NR2_lab_neighbourhoods_and_words_equal_the_exact_modes()
    {
        var path = Environment.GetEnvironmentVariable("NUDGE_LAB_SCOPE")!;
        int count = int.TryParse(Environment.GetEnvironmentVariable("NUDGE_LAB_SUBJECTS"), out var c) ? c : 40;
        var all = NudgeScope.Read(path);
        var seeds = all.Seeds.Where(k => all.Find(k) is not null).Take(count).ToList();
        const float Reach = 107f + 30f;   // the app's: the cap plus 30 units
        double tExact = 0, tQuick = 0, pExact = 0, pQuick = 0; int shapesExact = 0, shapesQuick = 0, compared = 0;
        foreach (var subject in seeds)
        {
            // a fresh scope per mode, so each first Prepare pays what a first press pays
            var se = NudgeScope.Read(path); var sq = NudgeScope.Read(path);
            var me = se.Find(subject)!;
            var other = se.Entries.Where(e => e.Key != subject && e.Space == me.Space)
                          .OrderBy(e => (e.Pos.X - me.Pos.X) * (e.Pos.X - me.Pos.X) + (e.Pos.Y - me.Pos.Y) * (e.Pos.Y - me.Pos.Y)).First().Key;
            var places = new List<(int, Vec3)>();
            for (int i = 0; i < 64; i++)
            {
                float d = 8 + (i / 16) * 24, a = (i % 16) * MathF.PI / 8;
                places.Add((i + 1, new Vec3(me.Pos.X + MathF.Cos(a) * d, me.Pos.Y + MathF.Sin(a) * d, me.Pos.Z)));
            }
            var w = Stopwatch.StartNew();
            var exact = Judge(se, subject, other, Reach, null, places, exact: true); tExact += w.Elapsed.TotalSeconds; w.Restart();
            var quick = Judge(sq, subject, other, Reach, null, places, exact: false); tQuick += w.Elapsed.TotalSeconds;
            Assert.True(quick.Near.SequenceEqual(exact.Near) && quick.Home == exact.Home && quick.Words == exact.Words,
                $"{subject}: the neighbourhood, home place or words differ from the exact mode's ({quick.Near.Count} against {exact.Near.Count} neighbour(s))");
            shapesExact += exact.Shapes; shapesQuick += quick.Shapes; pExact += exact.Prepare; pQuick += quick.Prepare; compared++;
        }
        _out.WriteLine(FormattableString.Invariant($"NR-2: {compared} subject(s) of {path}, each prepared on a fresh scope and judged at 64 places: exact mode {tExact:0.00} s ({pExact:0.00} s of it preparing), {shapesExact:N0} shapes made; N3 {tQuick:0.00} s ({pQuick:0.00} s preparing), {shapesQuick:N0} shapes made; equal"));
        Assert.True(compared > 0, "no subject of the scope was compared");
    }
}

public sealed class NudgeLabScopeFactAttribute : FactAttribute
{
    public NudgeLabScopeFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("NUDGE_LAB_SCOPE") is not { Length: > 0 })
            Skip = "set NUDGE_LAB_SCOPE to an overlapprobe --nudge-scope file (and NUDGE_LAB_SUBJECTS, default 40) to compare on a real neighbourhood";
    }
}
