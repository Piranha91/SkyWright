using System.Numerics;
using System.Text.Json.Nodes;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Brief S2 turn 14 item 6 (review finding B6, N2): a loss is claimed where the strict body gets there before and the generous
// body does not get there now, so it holds only while the generous body can do whatever the strict body can. Whether an object
// stands on the floor or floats is one answer for both bodies, read from its joined shape round the place.

/// <summary>The test calibration with other ends for rows of an NPC's body.</summary>
static class BodyRows
{
    /// <summary>The ends of the shipped file's rows: the step 64 / 76, the floating wall 14 / 22, the head room 136 / 128.</summary>
    public static AccessCalibration Shipped() => With((AccessBehaviours.NpcStepUp, 64, 76), (AccessBehaviours.NpcFloatWall, 14, 22), (AccessBehaviours.NpcHeadRoom, 136, 128));

    public static AccessCalibration With(params (string Id, float? Strict, float? Generous)[] rows)
    {
        var doc = JsonNode.Parse(File.ReadAllText(Contracts.AccessCalibrationTests.TestPath()))!.AsObject();
        foreach (var (id, strict, generous) in rows)
        {
            var row = doc["behaviours"]!.AsArray().Select(n => n!.AsObject()).Single(o => (string?)o["id"] == id);
            if (strict is null && generous is null) { row["status"] = "open"; row["strict"] = null; row["generous"] = null; row["strictInclusive"] = false; row["generousInclusive"] = false; continue; }
            row["status"] = "measured";
            row["strict"] = strict; row["strictInclusive"] = strict is not null;
            row["generous"] = generous; row["generousInclusive"] = false;
            if (row["evidence"] is JsonArray ev && ev.Count == 0) ev.Add("test: ends declared");
        }
        return AccessCalibration.Parse(System.Text.Encoding.UTF8.GetBytes(doc.ToJsonString()), "test-body-rows.json", allowTest: true);
    }

    /// <summary>The head-room band of a calibration whose row speaks for every NPC.</summary>
    public static AccessBand? Head(AccessCalibration cal) => cal.ForVerdict(AccessBehaviours.NpcHeadRoom).Band is { } b && (b.Strict ?? b.Generous) is not null ? b : null;
}

public class AccessLowBoxTests
{
    /// <summary>Which bodies walk from the room's west side to its east side over a box from wall to wall, <paramref name="deep"/>
    /// units deep and <paramref name="high"/> high, on intact navmesh.</summary>
    static string Across(string prefix, float deep, float high, float underside = 0)
    {
        var s = new Scene(prefix);
        using var _s = s;
        var room = RealShapes.Plain(s, "Room");
        s.L(s.F.Master.Solid(room, new Vector3(200, 128, underside), new Vector3(deep, 256, high)), "box");
        var cal = BodyRows.Shipped();
        var g = RealShapes.Ground(s, room, cal, BodyRows.Head(cal));
        string Pass(AccessPass pass)
        {
            var reach = g.Reach(g.StartAt(new Vector3(40, 136, 0), pass), pass);
            return g.StartAt(new Vector3(344, 136, 0), pass).Any(reach.Contains) ? "yes" : "no";
        }
        return $"strict {Pass(AccessPass.Strict)}, generous {Pass(AccessPass.Generous)}";
    }

    // the review's table: feet at 0, step 64 / 76, floating 14 / 22, head room 136 / 128. A box on the floor is a step for both
    // bodies wherever in it they stand; whether an NPC climbs a top too deep to step over is not known, so only the generous
    // body is given it
    [Theory]
    [InlineData("Lb1", 20, 48, "strict yes, generous yes")]
    [InlineData("Lb2", 10, 48, "strict yes, generous yes")]
    [InlineData("Lb3", 100, 48, "strict no, generous yes")]
    [InlineData("Lb4", 100, 20, "strict no, generous yes")]
    public void A_low_box_on_the_floor_is_a_step_for_the_generous_body_wherever_it_is_one_for_the_strict_body(string prefix, float deep, float high, string bodies) =>
        Assert.Equal(bodies, Across(prefix, deep, high));

    [Theory]
    [InlineData("Lb5", 20)]
    [InlineData("Lb6", 100)]
    public void A_slab_floating_30_units_over_the_floor_stops_both_bodies(string prefix, float deep) =>
        Assert.Equal("strict no, generous no", Across(prefix, deep, 16, underside: 30));

    // the shipped file's ends written into a test file (the rows' numbers are this test's own): tops up to 64 were got up every time (64 itself inside), 76 was refused every time (76 itself is no step); undersides up to 14
    // were stepped over every time (14 inside), 22 was refused every time (22 itself floats). Between the ends only the generous body goes on
    [Theory]
    [InlineData("a", 0, 64, "strict yes, generous yes")]
    [InlineData("b", 0, 64.5f, "strict no, generous yes")]
    [InlineData("c", 0, 75.5f, "strict no, generous yes")]
    [InlineData("d", 0, 76, "strict no, generous no")]
    [InlineData("e", 0, 80, "strict no, generous no")]
    [InlineData("f", 14, 44, "strict yes, generous yes")]
    [InlineData("g", 14.5f, 44, "strict no, generous yes")]
    [InlineData("h", 21.5f, 44, "strict no, generous yes")]
    [InlineData("i", 22, 44, "strict no, generous no")]
    [InlineData("j", 23, 44, "strict no, generous no")]
    public void A_beam_at_an_end_of_a_measured_row_goes_the_way_the_row_says_of_that_end(string prefix, float underside, float top, string bodies) =>
        Assert.Equal(bodies, Across("Lbe" + prefix, 20, top - underside, underside));

    // the same with the shipped calibration file itself: its ends, inside or not as the file states them
    [Theory]
    [InlineData("a", 0, 64, "strict yes, generous yes")]
    [InlineData("c", 0, 75.5f, "strict no, generous yes")]
    [InlineData("d", 0, 76, "strict no, generous no")]
    [InlineData("f", 14, 44, "strict yes, generous yes")]
    [InlineData("h", 21.5f, 44, "strict no, generous yes")]
    [InlineData("i", 22, 44, "strict no, generous no")]
    public void The_shipped_files_ends_are_inside_or_not_as_the_file_says(string prefix, float underside, float top, string bodies)
    {
        // read off the bodies: in a room the generous one goes through any solid while the shipped row for a solid across the way settles no wall
        var cal = Scene.Calibration(Cal.Shipped);
        string Goes(AccessPass pass) => AccessNpcBody.Of(cal, pass) is var b && b.StepsUp(top) && !b.Floats(underside) ? "yes" : "no";
        Assert.Equal((prefix, bodies), (prefix, $"strict {Goes(AccessPass.Strict)}, generous {Goes(AccessPass.Generous)}"));
    }

    // navmesh alone: a slope whose places 16 units apart differ by a height, and a break whose far side lies that much higher over a whole floor
    [Theory]
    [InlineData(64, "yes", "yes")]
    [InlineData(64.5f, "no", "yes")]
    [InlineData(75.5f, "no", "yes")]
    [InlineData(76, "no", "no")]
    public void Ground_as_high_above_the_next_place_as_a_refused_step_is_not_reached(float rise, string strict, string generous)
    {
        foreach (bool slope in new[] { true, false })
        {
            var s = new Scene("Lbh" + (int)(rise * 2) + (slope ? "s" : "g"));
            using var _s = s;
            var room = s.L(s.F.Room("Room"));
            s.F.Master.Floor(room, 0, 0, 1056, 512);
            // over the slope the places x 520 and 536 lie at a quarter and three quarters of its height
            float far = slope ? 2 * rise : rise;
            var nav = NavShape.Grid(0, 0, 512, 512, 0, 64).AddGrid(544, 0, 1056, 512, far, 64);
            for (int y = 0; slope && y < 512; y += 64)
            {
                nav.Triangles.Add((new(512, y, 0), new(544, y, far), new(544, y + 64, far), false));
                nav.Triangles.Add((new(512, y, 0), new(544, y + 64, far), new(512, y + 64, 0), false));
            }
            s.F.Master.Navmesh(room, nav);
            var g = RealShapes.Ground(s, room, Scene.Calibration(Cal.Shipped), null);
            int At(float x) => Enumerable.Range(0, g.Samples.Count).Single(k => MathF.Abs(g.Samples[k].P.X - x) < 1 && MathF.Abs(g.Samples[k].P.Y - 264) < 1);
            var (from, to) = slope ? (At(520), At(536)) : (At(504), At(552));
            Assert.Equal(rise, g.Samples[to].P.Z - g.Samples[from].P.Z, 0.001);
            foreach (var (pass, gets) in new[] { (AccessPass.Strict, strict), (AccessPass.Generous, generous) })
            {
                var west = g.Reach([At(200)], pass, strips: false, gaps: false);
                Assert.Contains(from, west);
                if (slope) { Assert.Equal((pass, gets), (pass, west.Contains(to) ? "yes" : "no")); continue; }
                Assert.DoesNotContain(to, west);
                Assert.Equal((pass, gets), (pass, g.Gaps(from, pass, true, any: true).Any(x => x.To == to) ? "yes" : "no"));
                Assert.Equal((pass, gets), (pass, g.FloorWithoutNavmesh(west, new HashSet<int> { to }, pass) ? "yes" : "no"));
            }
        }
    }

    // the walk by record: what a beam across the whole hall does to a guest's way to a chair
    [Theory]
    [InlineData("a", 0, 75.5f, "the test's ends: NotAssessed at OnTheWay: NotImplemented part=that names what narrows an NPC's way where only the strict pass is stopped; the shipped file: NotAssessed at OnTheWay: NpcWayClosedUnmeasured actor=guest depth=20 mod=LbfaMod.esp object=beam target=chair01")]
    [InlineData("b", 0, 76, "the test's ends: Lost at OnTheWay; the shipped file: NotAssessed at OnTheWay: NpcWayClosedUnmeasured actor=guest depth=20 mod=LbfbMod.esp object=beam target=chair01")]
    [InlineData("c", 21.5f, 44, "the test's ends: NotAssessed at OnTheWay: NpcDeepTopUnmeasured height=44 mod=LbfcMod.esp object=beam target=chair01; the shipped file: NotAssessed at OnTheWay: NpcWayClosedUnmeasured actor=guest depth=20 mod=LbfcMod.esp object=beam target=chair01")]
    [InlineData("d", 22, 44, "the test's ends: Lost at OnTheWay; the shipped file: NotAssessed at OnTheWay: NpcWayClosedUnmeasured actor=guest depth=20 mod=LbfdMod.esp object=beam target=chair01")]
    public void What_the_check_says_of_a_beam_at_an_end_and_just_under_it(string prefix, float underside, float top, string both)
    {
        var s = new Scene("Lbf" + prefix);
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        AccessSavedMovesTests.Guest(s, hall, "Guest", new Vector3(200, 256, 0), chair);
        var mod = s.F.Plugin("Mod");
        s.L(mod.Solid(hall, new Vector3(600, 256, underside), new Vector3(20, 512, top - underside)), "beam");
        string Of(AccessCalibration cal) => AccessHeadRoomTests.Line(s, NpcAccessCheck.Run(s.Input(Cal.Shipped, [s.F.Master, mod]) with { Calibration = cal }).Uses.Single(x => s.InFocus(x.Use.Target) && x.Use.OriginOrPackage is not null));
        string said = "the test's ends: " + Of(BodyRows.Shipped()) + "; the shipped file: " + Of(Scene.Calibration(Cal.Shipped));
        Assert.True(both == said, said);
    }

    [Theory]
    [InlineData("a", 0, 76)]
    [InlineData("b", 22, 44)]
    public void What_stops_a_body_at_a_refused_end_is_named(string prefix, float underside, float top)
    {
        var s = new Scene("Lbg" + prefix);
        using var _s = s;
        var room = RealShapes.Plain(s, "Room");
        var beam = s.F.Master.Solid(room, new Vector3(200, 128, underside), new Vector3(20, 256, top - underside));
        var cal = BodyRows.Shipped();
        var g = RealShapes.Ground(s, room, cal, BodyRows.Head(cal));
        foreach (var pass in new[] { AccessPass.Strict, AccessPass.Generous })
        {
            var run = Assert.Single(g.RunsAt(new Vector3(200, 136, 0), pass), r => r.Top > 1);
            Assert.True(run.Stops, $"the beam does not stop the {pass} body");
            Assert.Equal(beam.Key, g.Scene.Refs[Assert.Single(run.Named)].Key);
        }
    }

    // a plate 30 to 40 u over the floor whose foot is 12 u beside the place and 1 u over the floor, so the floor is no part of the
    // object: the point the generous body is meets the plate alone, but the object it belongs to reaches down past what floats, so
    // it is a step for both bodies; without the foot it floats
    [Theory]
    [InlineData("Lbc", true, "strict stands, generous stands")]
    [InlineData("Lbd", false, "strict stopped, generous stopped")]
    public void A_plate_whose_foot_stands_beside_the_place_is_a_step_for_both_bodies_and_without_the_foot_it_floats(string prefix, bool foot, string bodies)
    {
        var s = new Scene(prefix);
        using var _s = s;
        var room = RealShapes.Plain(s, "Room");
        if (foot) s.L(s.F.Master.Solid(room, new Vector3(190, 128, 1), new Vector3(20, 256, 39)), "foot");
        s.L(s.F.Master.Solid(room, new Vector3(208, 128, 30), new Vector3(16, 256, 10)), "plate");
        var cal = BodyRows.Shipped();
        var g = RealShapes.Ground(s, room, cal, BodyRows.Head(cal));
        string At(AccessPass pass) => g.StoppersAt(new Vector3(212, 136, 0), pass).Any() ? "stopped" : "stands";
        Assert.Equal(bodies, $"strict {At(AccessPass.Strict)}, generous {At(AccessPass.Generous)}");
    }

    [Fact]
    public void A_box_too_high_to_step_on_stops_both_bodies_however_deep_it_is()
    {
        Assert.Equal("strict no, generous no", Across("Lb7", 20, 100));
        Assert.Equal("strict no, generous no", Across("Lb8", 100, 100));
    }

    [Theory]
    [InlineData("Lb9", 100f, 48f, "NotAssessed at OnTheWay: NpcDeepTopUnmeasured height=48 mod=Lb9Mod.esp object=platform target=chair01")]
    [InlineData("Lba", 20f, 48f, "Accessible at Completion")]
    [InlineData("Lbb", 100f, 100f, "Lost at OnTheWay")]
    public void A_low_top_too_deep_to_step_across_is_never_a_loss_and_says_what_is_not_known(string prefix, float deep, float high, string line)
    {
        var s = new Scene(prefix);
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        AccessSavedMovesTests.Guest(s, hall, "Guest", new Vector3(200, 256, 0), chair);
        var mod = s.F.Plugin("Mod");
        s.L(mod.Solid(hall, new Vector3(600, 256, 0), new Vector3(deep, 512, high)), "platform");
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, mod], testFile: "test-diagnostic-solids.json"));
        var u = r.Uses.Single(x => s.InFocus(x.Use.Target) && x.Use.OriginOrPackage is not null);
        Assert.StartsWith(line, AccessHeadRoomTests.Line(s, u));
        if (u.Outcome.Reason is { } why)
            Assert.Contains("Whether NPCs climb onto a top that deep and walk over it depends on how the game moves an NPC up onto it", why.Sentence);
    }

    static readonly (string Name, (string, float?, float?)[] Rows)[] Bodies =
    [
        ("shipped ends", [(AccessBehaviours.NpcStepUp, 64, 76), (AccessBehaviours.NpcFloatWall, 14, 22), (AccessBehaviours.NpcHeadRoom, 136, 128)]),
        ("head room open", [(AccessBehaviours.NpcStepUp, 64, 76), (AccessBehaviours.NpcFloatWall, 14, 22), (AccessBehaviours.NpcHeadRoom, null, null)]),
        ("one end each", [(AccessBehaviours.NpcStepUp, 64, 64), (AccessBehaviours.NpcFloatWall, 20, 20), (AccessBehaviours.NpcHeadRoom, 136, 128)]),
        ("step open", [(AccessBehaviours.NpcStepUp, null, null), (AccessBehaviours.NpcFloatWall, 14, 22), (AccessBehaviours.NpcHeadRoom, 136, 128)]),
        ("floating wall open", [(AccessBehaviours.NpcStepUp, 64, 76), (AccessBehaviours.NpcFloatWall, null, null), (AccessBehaviours.NpcHeadRoom, 144, 120)]),
        ("gap crossed", [(AccessBehaviours.NpcStepUp, 16, 76), (AccessBehaviours.NpcFloatWall, 14, 22), (AccessBehaviours.NpcHeadRoom, 136, 128), (AccessBehaviours.NpcWalkingGroundGap, 64, 128)]),
    ];

    /// <summary>A room of generated boxes, beams and slabs, some joined, some a hair apart, some on a layer the calibration holds
    /// open, over navmesh with strips and gaps cut out of it and a part of it raised.</summary>
    static (Scene S, FixtureRoom Room, string What) Generated(int seed)
    {
        var rnd = new Random(seed);
        var s = new Scene("Gb" + seed);
        var room = s.L(s.F.Room("Room"));
        s.L(s.F.Master.Floor(room, 0, 0, RealShapes.RoomX, RealShapes.RoomY), "floor");
        var what = new List<string>();
        int cut = rnd.Next(3), rise = rnd.Next(4) * 24;
        var nav = NavShape.Grid(0, 0, 160, 256, 0);
        // a gap of 0, 24 or 48 u over intact floor, then the rest of the room, its last part raised by a step the floor follows
        nav.AddGrid(160 + 24 * cut, 0, 288, 256, 0);
        nav.AddGrid(288, 0, 384, 256, rise);
        if (rise > 0) s.F.Master.Solid(room, new Vector3(336, 128, 0), new Vector3(96, 256, rise));
        s.F.Master.Navmesh(room, nav);
        what.Add($"gap {24 * cut}, rise {rise}");
        float[] deeps = [4, 10, 20, 44, 100], highs = [8, 20, 48, 62, 70, 90], unders = [0, 0, 0, 10, 16, 24, 40, 124, 132];
        for (int i = 0; i < 5; i++)
        {
            float x = 40 + rnd.Next(300), y = 40 + rnd.Next(180), dx = deeps[rnd.Next(5)], dy = rnd.Next(3) == 0 ? 256 : deeps[rnd.Next(5)] * 2, h = highs[rnd.Next(6)], u = unders[rnd.Next(9)];
            string layer = rnd.Next(3) == 0 ? "SKYL_ANIMSTATIC" : AccessFixture.Static;
            Place($"piece {i}", new Vector3(x, y, u), new Vector3(dx, dy, h), layer);
            // a second piece beside the first, touching it, joined within the tolerance or a real gap away
            if (rnd.Next(2) == 0)
                Place($"beside {i}", new Vector3(x + dx / 2 + 8 + (rnd.Next(3) switch { 0 => 0f, 1 => 0.005f, _ => 0.5f }), y, unders[rnd.Next(9)]), new Vector3(16, MathF.Min(dy, 64), highs[rnd.Next(6)]),
                      rnd.Next(3) == 0 ? "SKYL_ANIMSTATIC" : AccessFixture.Static);
        }
        return (s, room, string.Join("; ", what));

        void Place(string name, Vector3 at, Vector3 size, string layer)
        {
            what.Add($"{name} {at} {size} {layer}");
            Vector3 a = at - new Vector3(size.X / 2, size.Y / 2, 0), b = at + new Vector3(size.X / 2, size.Y / 2, size.Z);
            Vector3 P(int i) => new((i & 1) == 0 ? a.X : b.X, (i & 2) == 0 ? a.Y : b.Y, (i & 4) == 0 ? a.Z : b.Z);
            var tris = new List<FixtureTriangle>();
            foreach (var (p, q, r, t) in new[] { (0, 2, 3, 1), (4, 5, 7, 6), (0, 1, 5, 4), (2, 6, 7, 3), (0, 4, 6, 2), (1, 3, 7, 5) })
            { tris.Add(new(P(p), P(q), P(r), layer)); tris.Add(new(P(p), P(r), P(t), layer)); }
            RealShapes.Piece(s, room, name.Replace(" ", ""), tris);
        }
    }

    [Fact]
    public void Whatever_the_strict_body_can_do_the_generous_body_can_do_for_every_body_the_calibration_gives()
    {
        var wrong = new List<string>(); int stood = 0, moved = 0;
        for (int seed = 1; seed <= 40; seed++)
        {
            var (s, room, what) = Generated(seed);
            using var _s = s;
            var first = RealShapes.Ground(s, room);
            foreach (var (name, rows) in Bodies)
            {
                var cal = BodyRows.With(rows);
                var g = new AccessNpcGround(first.Scene, cal, BodyRows.Head(cal));
                for (int k = 0; k < g.Samples.Count; k += 3)
                {
                    var p = g.Samples[k].P;
                    if (g.StoppersAt(p, AccessPass.Strict).Any()) continue;
                    stood++;
                    if (g.StoppersAt(p, AccessPass.Generous).Any()) { wrong.Add($"seed {seed}, {name}: stands at {p}; {what}"); break; }
                    var reach = g.Reach([k], AccessPass.Strict);
                    var wide = g.Reach([k], AccessPass.Generous);
                    moved += reach.Count;
                    if (reach.Where(n => !wide.Contains(n)).Select(n => (int?)n).FirstOrDefault() is { } n) { wrong.Add($"seed {seed}, {name}: walks from {p} to {g.Samples[n].P}; {what}"); break; }
                }
            }
        }
        Assert.True(wrong.Count == 0, $"{wrong.Count} rooms and bodies where only the strict body gets there:\n" + string.Join("\n", wrong.Take(6)));
        // the rooms are not empty of what the rule is about
        Assert.True(stood > 1000 && moved > 10000, $"only {stood} places and {moved} walks were compared");
    }
}
