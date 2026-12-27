using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>The look for short ways, over made-up rooms with holes in the navmesh and solids in them, against a pass that leaves nothing out: the objects that stand across a short way are the same. (Asking
/// only by places near an object, the sets differed in 23 of 399 such pairs; asking once for the places between the same two bends, in 14.)</summary>
public class AccessWaySweepTests
{
    static int Rooms => int.TryParse(Environment.GetEnvironmentVariable("ACCESS_SWEEP_ROOMS"), out int n) ? n : 8;

    /// <summary>What the made-up solids are like: all high; some low; some low or hanging. The underside and the height, by the solid's turn.</summary>
    public enum Solids { High, SomeLow, SomeHanging }
    static (int Under, int High) Shape(Solids kind, int turn) => kind switch
    {
        Solids.SomeLow => (0, new[] { 256, 40, 256, 256, 70, 256, 12 }[turn % 7]),
        Solids.SomeHanging => new[] { (0, 256), (30, 20), (100, 60), (150, 60), (60, 200), (10, 30), (0, 12) }[turn % 7],
        _ => (0, 256),
    };

    /// <summary>One made-up room: holes in a hall's navmesh and seven solids; solid <paramref name="byTheMod"/> is a mod's (-1: none), the others the game's own.</summary>
    static (Scene S, FixtureRoom Hall, FixturePlugin Mod, List<FixtureRef> Solids, Random Rnd) Room(string prefix, int seed, int byTheMod, bool door, Solids kind = Solids.High)
    {
        var rnd = new Random(1000 + seed); var holes = new HashSet<(int, int)>();
        for (int i = 0; i < 16; i++) holes.Add((rnd.Next(1, 16), rnd.Next(0, 8)));
        var s = new Scene(prefix); var hall = s.BuildHall(omitNav: (x, y) => holes.Contains(((int)(x / 64), (int)(y / 64))), outsideDoor: door);
        var mod = s.F.Plugin("Mod"); var solids = new List<FixtureRef>();
        for (int i = 0; i < 7; i++)
        {
            var (under, high) = Shape(kind, seed + i);
            solids.Add((i == byTheMod ? mod : s.F.Master).Solid(hall, new Vector3(rnd.Next(100, 980), rnd.Next(20, 490), under), new Vector3(rnd.Next(8, 60), rnd.Next(8, 60), high)));
        }
        return (s, hall, mod, solids, rnd);
    }

    static (Vector3 From, Vector3 To) Pair(Random rnd, int pair)
    {
        Vector3 P() => new(rnd.Next(20, 1000), rnd.Next(20, 490), 0);
        for (int i = 0; i < pair; i++) { P(); P(); }
        return (P(), P());
    }

    static AccessUseResult Judged(int seed, int pair, int byTheMod, out Scene s, out string solid, Solids kind = Solids.High)
    {
        var (from, to) = Pair(Room("Swq", seed, -1, true, kind).Rnd, pair);
        var (scene, hall, mod, solids, _) = Room("Swr", seed, byTheMod, false, kind); s = scene; var m = s.F.Master;
        var idle = s.L(m.Place(hall, s.F.IdleMarker("Idle"), to), "idle01"); s.Focus(idle); solid = s.Name(solids[byTheMod]);
        s.L(m.Actor(hall, s.F.Npc("Guest").Npc, from), "guest");
        return NpcAccessCheck.Run(s.Input(Cal.Shipped, [m, mod])).Uses.Single(u => u.Use.Target == idle.Key.ToString());
    }

    /// <summary>Rooms of the comparison in which an object across a short way was missed: it alone is the mod's, the game's own solids stand on other short ways or on none.</summary>
    [Theory]
    [InlineData(0, 2, 3)] [InlineData(3, 6, 1)] [InlineData(5, 22, 0)] [InlineData(8, 0, 5)] [InlineData(23, 11, 6)]
    public void The_one_object_the_mod_brings_is_named_whatever_else_stands_on_the_short_ways(int seed, int pair, int solid)
    {
        var o = Judged(seed, pair, solid, out var s, out string brought).Outcome; using var _s = s;
        Assert.Equal((AccessOutcomeKind.NotAssessed, NotAssessedCode.NpcWayRoundUnmeasured, brought), (o.Kind, o.Reason?.Code, o.Reason?.Parts["object"]));
    }

    /// <summary>A bar 20 u high that hangs 30 u over the floor: its top is no more than the step (64 u), but it hangs over the 14 u up to which NPCs stepped over a hanging object, so the strict body is not taken over it. The mod brings it, and nothing else is on those ways.</summary>
    [Theory]
    [InlineData(6, 13, 2)] [InlineData(7, 2, 1)] [InlineData(8, 9, 0)]
    public void A_low_bar_that_hangs_across_a_short_way_is_named(int seed, int pair, int solid)
    {
        Assert.Equal((30, 20), Shape(Solids.SomeHanging, seed + solid));
        var (s, hall, _, solids, rnd) = Room("Sws", seed, -1, true, Solids.SomeHanging); using var _s = s;
        var idle = s.L(s.F.Master.Place(hall, s.F.IdleMarker("Idle"), new Vector3(1000, 200, 0)), "idle01"); s.Focus(idle);
        AccessNpcGround? g = null;
        NpcAccessCheck.Run(s.Input(Cal.Shipped, [s.F.Master]), new NpcAccessOptions { WaysRound = false, GroundBuilt = x => g ??= x });
        var (from, to) = Pair(rnd, pair);
        Assert.Equal([solids[solid].Key.ToString()], g!.ShortWays(from, to, null).SelectMany(w => g.Across(w, null, true)!).Select(x => g.Scene.Refs[x.Object].Key.ToString()).Distinct());
        var o = Judged(seed, pair, solid, out var t, out string brought, Solids.SomeHanging).Outcome; using var _t = t;
        Assert.Equal((AccessOutcomeKind.NotAssessed, NotAssessedCode.NpcWayRoundUnmeasured, brought), (o.Kind, o.Reason?.Code, o.Reason?.Parts["object"]));
    }

    /// <summary>The search under test and the pass it is held to each work on their own ground, built by its own run of the check. The second remembers nothing, reads what stands round every line, and asks a
    /// way by every place; it shares the code that reads one line, so it is no check of that.</summary>
    [Theory]
    [InlineData(Solids.High)] [InlineData(Solids.SomeLow)] [InlineData(Solids.SomeHanging)]
    public void The_objects_across_the_short_ways_are_those_a_pass_that_leaves_nothing_out_finds(Solids kind)
    {
        var work = new AccessWayWork(); var said = new List<string>(); var missed = new List<string>(); var met = new Dictionary<(int Under, int High), int>(); int pairs = 0, straight = 0, off = 0, apart = 0, several = 0, across = 0; string body = "";
        for (int seed = 0; seed < Rooms; seed++)
        {
            var (s, hall, _, solids, rnd) = Room("Swp", seed, -1, true, kind); using var _s = s;
            var idle = s.L(s.F.Master.Place(hall, s.F.IdleMarker("Idle"), new Vector3(1000, 200, 0)), "idle01"); s.Focus(idle);
            AccessNpcGround Fresh(bool remember)
            {
                AccessNpcGround? g = null;
                NpcAccessCheck.Run(s.Input(Cal.Shipped, [s.F.Master]), new NpcAccessOptions { WaysRound = false, GroundBuilt = x => { if (g is null) { g = x; x.RememberWays = remember; } } });
                Assert.Equal((0, new AccessWayWork()), (g!.WaysRemembered, g.WayWork));
                return g;
            }
            var (search, whole) = (Fresh(true), Fresh(false));
            Assert.NotSame(search, whole); Assert.Equal(search.Scene.Refs.Select(x => x.Key), whole.Scene.Refs.Select(x => x.Key));
            var strict = search.Body(AccessPass.Strict);
            body = $"steps up to {strict.StepRow.Strict}: " + string.Join(", ", new[] { 12, 40, 70, 256 }.Select(h => $"{h} {(strict.StepsUp(h) ? "taken" : "not taken")}"));
            for (int i = 0; i < 25; i++)
            {
                Vector3 P() => new(rnd.Next(20, 1000), rnd.Next(20, 490), 0);
                var (a, b) = (P(), P()); pairs++;
                (int o, int n) = (search.WaysOffNavmesh, search.WaysNotJoined);
                var asked = search.ShortWays(a, b, null); var on = asked.Select(w => search.Across(w, null, true)!.ToList()).ToList();
                int held = search.WaysRemembered; var spent = search.WayWork;
                var every = whole.ShortWays(a, b, null, every: true); var onEvery = every.Select(w => whole.Across(w, null, true)!.ToList()).ToList(); var again = asked.Select(w => whole.Across(w, null, true)!.ToList()).ToList();
                Assert.Equal((0, held, spent), (whole.WaysRemembered, search.WaysRemembered, search.WayWork));
                if (asked.Count == 0) { Assert.Empty(every); off += search.WaysOffNavmesh - o; apart += search.WaysNotJoined - n; Assert.Equal(1, search.WaysOffNavmesh - o + search.WaysNotJoined - n); continue; }
                Assert.Equal(asked.Select(Long).Order(), asked.Select(Long));
                bool direct = asked[0].Count == 2; if (direct) straight++; else if (asked.Count > 1) several++;
                var (found, all) = (on.SelectMany(x => x).Select(x => x.Object).ToHashSet(), onEvery.SelectMany(x => x).Select(x => x.Object).ToHashSet());
                if (all.Count > 0) across++;
                foreach (int x in all) { var shape = Shape(kind, seed + solids.FindIndex(q => q.Key.ToString() == whole.Scene.Refs[x].Key.ToString())); met[shape] = met.GetValueOrDefault(shape) + 1; }
                int otherwise = on.Zip(again).Count(x => !x.First.SequenceEqual(x.Second));
                string line = FormattableString.Invariant($"{seed} {i} {a.X},{a.Y} {b.X},{b.Y} asked {asked.Count} ways from {Long(asked[0]):0.00} met {string.Join(",", found.Order())} every {every.Count} from {Long(every[0]):0.00} met {string.Join(",", all.Order())}{(direct ? " straight" : "")}");
                said.Add(line);
                if (!found.SetEquals(all) || otherwise > 0) missed.Add($"{line} LOST {string.Join(",", all.Except(found).Order())} EXTRA {string.Join(",", found.Except(all).Order())} ways read otherwise {otherwise}");
            }
            work += search.WayWork;
        }
        said.Add($"{kind} rooms {Rooms} pairs {pairs}: an end off the navmesh {off}, not joined by links {apart}, compared {said.Count} ({straight} straight), several ways {several}, something across {across}, pairs that differ {missed.Count}; met {string.Join(", ", met.OrderBy(x => x.Key).Select(x => $"{x.Value} standing {x.Key.Under}..{x.Key.Under + x.Key.High}"))}; {body}; {work}");
        if (Environment.GetEnvironmentVariable("ACCESS_SWEEP_TO") is { Length: > 0 } to) File.WriteAllLines($"{to}-{kind}.txt", said.Concat(missed));
        // the comparison says something of a kind of solid only where ways meet it: those the body does not step onto or go under
        foreach (var shape in Enumerable.Range(0, 7).Select(i => Shape(kind, i)).Distinct().Where(x => x is not ((0, <= 64) or (<= 14, <= 54))))
            Assert.True(met.GetValueOrDefault(shape) >= 2, $"PREMISE NOT MET: {met.GetValueOrDefault(shape)} ways' objects are solids standing {shape.Under}..{shape.Under + shape.High}; {said[^1]}");
        Assert.True(missed.Count == 0, "PAIRS THAT DIFFER\n" + string.Join("\n", missed.Take(12).Append(said[^1])));
        Assert.True(across > 0 && several > 0 && straight > 0, said[^1]);
        Assert.True(work.LinesMade < work.Lines && work.PiecesMade < work.Pieces && work.PiecesMade > 0 && work.RoundReadings < work.BareReadings, work.ToString());
    }

    static float Long(IReadOnlyList<Vector3> way) => Enumerable.Range(1, way.Count - 1).Sum(i => Vector3.Distance(way[i - 1], way[i]));
}
