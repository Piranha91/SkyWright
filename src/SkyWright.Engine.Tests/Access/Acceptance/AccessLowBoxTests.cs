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

    static int Place(AccessNpcGround g, float x, float y) => Enumerable.Range(0, g.Samples.Count).Single(k => MathF.Abs(g.Samples[k].P.X - x) < 1 && MathF.Abs(g.Samples[k].P.Y - y) < 1);

    /// <summary>Whether open floor with no navmesh leads from the ground round one place to that round another, for the generous body, with the wall row settled by the test's own ends.</summary>
    static bool OverOpenFloor(AccessNpcGround g, float fromX, float toX) =>
        g.FloorWithoutNavmesh(g.Reach([Place(g, fromX, 136)], AccessPass.Generous, strips: false, gaps: false), g.Reach([Place(g, toX, 136)], AccessPass.Generous, strips: false, gaps: false), AccessPass.Generous);

    // the navmesh stops at x 512 and goes on at 576; the floor leaves out x 570 to 574, which lies between the last open place read (x 568) and the first place of the far navmesh (584)
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void A_pit_narrower_than_the_places_read_ends_the_open_floor_before_the_far_navmesh(bool pit, bool leads)
    {
        var s = new Scene("Lbp" + (pit ? "p" : "f"));
        using var _s = s;
        var room = s.L(s.F.Room("Room"));
        if (pit) { s.F.Master.Floor(room, 0, 0, 570, 256); s.F.Master.Floor(room, 574, 0, 1056, 256); } else s.F.Master.Floor(room, 0, 0, 1056, 256);
        s.F.Master.Navmesh(room, NavShape.Grid(0, 0, 512, 256, 0, 64).AddGrid(576, 0, 1088, 256, 0, 64));
        var cal = BodyRows.With((AccessBehaviours.NpcStepUp, 64, 76), (AccessBehaviours.NpcFloatWall, 14, 22), (AccessBehaviours.NpcHeadRoom, 136, 128), (AccessBehaviours.NpcWalkingGroundGap, null, null));
        var g = RealShapes.Ground(s, room, cal, BodyRows.Head(cal));
        Assert.Equal((leads, leads), (OverOpenFloor(g, 504, 584), OverOpenFloor(g, 584, 504)));
    }

    // two thin walls over the open floor between the navmeshes, one place apart, each with one opening 16 units wide: past the first the way goes along between the two.
    // Every place between them but one is met first straight through the first wall, where the way is shut, and only then from beside, where it is clear
    [Theory]
    [InlineData(136, 200, true)]
    [InlineData(200, 136, true)]
    [InlineData(40, 216, true)]
    [InlineData(136, 0, false)]
    [InlineData(0, 136, false)]
    public void A_place_shut_off_from_one_side_is_still_come_to_from_another(int first, int second, bool leads)
    {
        var s = new Scene($"Lbq{first}x{second}");
        using var _s = s;
        var room = s.L(s.F.Room("Room"));
        s.F.Master.Floor(room, 0, 0, 1056, 256);
        s.F.Master.Navmesh(room, NavShape.Grid(0, 0, 512, 256, 0, 64).AddGrid(576, 0, 1088, 256, 0, 64));
        void Wall(string name, float x, int at)
        {
            if (at == 0) { RealShapes.Piece(s, room, name, AccessStartPlacesTests.Box(new(x, -8, 0), new(x + 4, 264, 200))); return; }
            RealShapes.Piece(s, room, name + " south", AccessStartPlacesTests.Box(new(x, -8, 0), new(x + 4, at - 8, 200)));
            RealShapes.Piece(s, room, name + " north", AccessStartPlacesTests.Box(new(x, at + 8, 0), new(x + 4, 264, 200)));
        }
        Wall("near wall", 526, first); Wall("far wall", 542, second);
        var cal = BodyRows.With((AccessBehaviours.NpcStepUp, 64, 76), (AccessBehaviours.NpcFloatWall, 14, 22), (AccessBehaviours.NpcHeadRoom, 136, 128), (AccessBehaviours.NpcWalkingGroundGap, null, null));
        var g = RealShapes.Ground(s, room, cal, BodyRows.Head(cal));
        Assert.Equal((leads, leads), (OverOpenFloor(g, 504, 584), OverOpenFloor(g, 584, 504)));
    }

    /// <summary>One of the things put in the room: solid boxes, or the bounds of a model that cannot be read.</summary>
    sealed record Thing(string Name, params (Vector3 From, Vector3 To)[] Boxes) { public bool Unread { get; init; } }

    /// <summary>A wall across the room at x 196 to 204 with openings from y 8 to 104 and 152 to 248, and the things given.</summary>
    static (AccessNpcGround G, Dictionary<string, int> At, IReadOnlySet<int> West, int East) Walled(Scene s, IEnumerable<Thing> things)
    {
        var room = RealShapes.Plain(s, "Room");
        foreach (var (name, from, to) in new[] { ("south wall", -8f, 8f), ("middle wall", 104f, 152f), ("north wall", 248f, 264f) })
            RealShapes.Piece(s, room, name, AccessStartPlacesTests.Box(new(196, from, 0), new(204, to, 200)));
        var put = things.ToDictionary(t => t.Name, t => t.Unread ? s.L(s.F.Master.Place(room, s.F.UnreadStatic(t.Name, (t.Boxes[0].From, t.Boxes[0].To)), Vector3.Zero), t.Name)
                                                                 : RealShapes.Piece(s, room, t.Name, [.. t.Boxes.SelectMany(b => AccessStartPlacesTests.Box(b.From, b.To))]));
        var cal = BodyRows.Shipped();
        var g = RealShapes.Ground(s, room, cal, BodyRows.Head(cal));
        return (g, put.ToDictionary(p => p.Key, p => g.Scene.Refs.Single(x => x.Key == p.Value.Key).Index), g.Reach([Place(g, 40, 56)], AccessPass.Strict), Place(g, 360, 56));
    }

    /// <summary>Whether the narrow-margin body walks from the west to the east of the room built with these things and no others: the walk itself, nothing left out of it.</summary>
    static bool Walks(string prefix, IEnumerable<Thing> things)
    {
        using var s = new Scene(prefix);
        var (_, _, west, east) = Walled(s, things);
        return west.Contains(east);
    }

    static readonly Thing Shut = new("shut", (new(196, 8, 0), new(204, 104, 200)));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_thing_the_walk_is_for_is_never_what_stands_in_the_way_to_it(bool shut)
    {
        // the walk ends inside the thing it is for; the openings are clear, or a box stands in each
        using var s = new Scene("Lbt" + (shut ? "s" : "c"));
        var target = new Thing("target", (new(330, 26, 0), new(390, 86, 70))); var box = new Thing("box", (new(198, 8, 0), new(202, 104, 70)), (new(198, 152, 0), new(202, 248, 70)));
        var (g, at, west, east) = Walled(s, shut ? [target, box] : [target]);
        // what the code is given: the end is not among the places come to, the ground right before the thing is unless a box is in the way
        Assert.DoesNotContain(east, west);
        Assert.Equal(!shut, west.Contains(Place(g, 296, 56)));
        List<int> Stops(int? except) => g.StoppersTowards(west, [east], except).SelectMany(x => x).ToList();
        Assert.Contains(at["target"], Stops(null));   // a way is found, and the thing stops a walk that is not for it
        Assert.DoesNotContain(at["target"], Stops(at["target"]));
        Assert.Equal(shut, Stops(at["target"]).Count > 0);
    }

    [Fact]
    public void A_low_thing_the_walk_steps_over_is_not_what_stops_it()
    {
        // a sill 20 units high lies across the whole room before the wall, and a box stands in each opening
        using var s = new Scene("Lbu");
        var (g, at, west, east) = Walled(s, [new Thing("sill", (new(100, 0, 0), new(108, 256, 20))), new Thing("box", (new(198, 8, 0), new(202, 104, 70)), (new(198, 152, 0), new(202, 248, 70)))]);
        Assert.DoesNotContain(east, west);
        Assert.Contains(Place(g, 152, 56), west);   // the walk goes over the sill
        // from the ground before the sill alone, so that the way crosses it
        var stops = g.StoppersTowards(west.Where(k => g.Samples[k].P.X < 90).ToHashSet(), [east], null).SelectMany(x => x).ToList();
        Assert.NotEmpty(stops);
        Assert.DoesNotContain(at["sill"], stops);
    }

    /// <summary>A hall with a wall across it at x 596 to 604 and openings from y 72 to 168 and 344 to 440, a guest west of it and a chair east of it. Crate a stands in the south opening, b in the
    /// north; <paramref name="oneOpening"/>: the south one is walled up; <paramref name="veil"/>: the bounds of a model that cannot be read lie over the north one.</summary>
    static (string Said, AccessOutcome Outcome) Hall(string prefix, bool a, bool b, bool oneOpening = false, bool veil = false, bool unlinked = false, bool halves = false, bool moved = false, Cal cal = Cal.Shipped, (float X, float Thick)? sheet = null, bool own = false, Func<bool>? stop = null)
    {
        var s = new Scene(prefix);
        using var _s = s;
        var hall = s.BuildHall(addNav: nav => { if (unlinked) nav.UnlinkAt(640, vertical: true); });
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        AccessSavedMovesTests.Guest(s, hall, "Guest", new Vector3(200, 256, 0), chair);
        foreach (var (name, from, to) in new[] { ("south wall", -8f, oneOpening ? 168f : 72f), ("middle wall", 168f, 344f), ("north wall", 440f, 520f) })
            RealShapes.Piece(s, hall, name, AccessStartPlacesTests.Box(new(596, from, 0), new(604, to, 200)));
        FixturePlugin pa = s.F.Plugin("A"), pb = s.F.Plugin("B"), pv = s.F.Plugin("V");
        if (a) s.L(pa.Solid(hall, new Vector3(600, 120, 0), new Vector3(4, 96, 100)), "crate a");
        if (moved) pb.Move(s.L(s.F.Master.Solid(hall, new Vector3(300, 60, 0), new Vector3(4, 96, 100)), "crate b"), new Vector3(600, 392, 0));
        else if (b && !halves) s.L(pb.Solid(hall, new Vector3(600, 392, 0), new Vector3(4, 96, 100)), "crate b");
        if (halves) { s.L(pb.Solid(hall, new Vector3(600, 372, 0), new Vector3(4, 56, 100)), "crate c"); s.L(pb.Solid(hall, new Vector3(600, 412, 0), new Vector3(4, 56, 100)), "crate d"); }
        if (own) s.L(s.F.Master.Solid(hall, new Vector3(600, 392, 0), new Vector3(4, 96, 100)), "own crate");
        if (sheet is { } thin) s.L(pa.Solid(hall, new Vector3(thin.X, 392, 0), new Vector3(thin.Thick, 96, 200)), "sheet");
        if (veil) s.L(pv.Place(hall, s.F.UnreadStatic("Veil", (new Vector3(-10, -48, 0), new Vector3(10, 48, 100))), new Vector3(600, 392, 0)), "veil");
        var use = NpcAccessCheck.Run(s.Input(cal, [s.F.Master, pa, pb, pv]), new NpcAccessOptions { Stop = stop }).Uses.Single(u => s.InFocus(u.Use.Target) && !AccessActors.IsToken(u.Use.ActorOrClass));
        return (use.Outcome.Reason is null ? "" : s.Sub(AccessJson.Read<AccessOutcome>(AccessJson.Write(use.Outcome)).Reason!.Sentence), use.Outcome);
    }

    static NotAssessedReason Wall(string part, string of = "Crate (000801:B.esp)", string width = "96") => NotAssessedReason.Of(NotAssessedCode.NpcWallUnmeasured,
        ("object", of), ("mod", "B.esp"), ("target", "Chair"), ("width", width), part == "met" ? ("met", NotAssessedReason.OneWayTried) : (NotAssessedReason.AtUsePart, NotAssessedReason.AtUse));

    /// <summary>What the check itself gives for a crate it met on a way, written to a result file and read back: the same reason in the same words, and no earlier scan in it.</summary>
    [Fact]
    public void A_crate_the_check_met_on_a_way_reads_back_from_its_file_in_the_same_words()
    {
        var reason = Hall("Lbyq", a: false, b: true, oneOpening: true).Outcome.Reason!;
        Assert.Equal((NotAssessedCode.NpcWallUnmeasured, NotAssessedReason.OneWayTried), (reason.Code, reason.Parts["met"]));
        var back = AccessJson.Read<NotAssessedReason>(AccessJson.Write(reason));
        Assert.Equal(reason, back);
        Assert.Equal(reason.Sentence, back.Sentence);
        Assert.DoesNotContain("earlier scan", back.Sentence, StringComparison.Ordinal);
    }

    [Fact]
    public void One_solid_met_on_a_way_and_right_at_the_use_is_told_once_with_both()
    {
        foreach (var two in new[] { new[] { Wall("met"), Wall("at") }, new[] { Wall("at"), Wall("met") } })
        {
            var one = Assert.Single(NotAssessedOrder.Sort(ActorClass.Npc, two.Select(r => (AccessStep.OnTheWay, r)))).Reason;
            Assert.Contains("the navmesh under it is still there. It is also in the way right where the use is entered. This check met it on one way there. It looked at that way with every object in place, ",
                            one.Sentence, StringComparison.Ordinal);
            Assert.Equal(one, NotAssessedReason.FromSaved("NpcWallUnmeasured", one.Parts));
        }
        // another crate of the same name and measurements is another reference; and another measurement of the same crate is another reason, each with its own number
        Assert.Equal(2, NotAssessedOrder.Sort(ActorClass.Npc, [(AccessStep.OnTheWay, Wall("met")), (AccessStep.OnTheWay, Wall("at", "Crate (000802:B.esp)"))]).Count);
        var widths = NotAssessedOrder.Sort(ActorClass.Npc, [(AccessStep.OnTheWay, Wall("met")), (AccessStep.OnTheWay, Wall("at", width: "40"))]).Select(w => w.Reason.Sentence).ToList();
        Assert.Contains(widths, w => w.Contains("across 96 units", StringComparison.Ordinal));
        Assert.Contains(widths, w => w.Contains("across 40 units", StringComparison.Ordinal));
    }

    static NotAssessedReason Side(string of) => NotAssessedReason.Of(NotAssessedCode.SeatOpenSideUnmeasured, ("object", of), ("mod", "B.esp"), ("target", "Chair"), ("side", "left"));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Two_walks_that_stop_at_the_same_solid_tell_it_once_with_what_each_found_beside_it(bool besideFirst)
    {
        // the first walk ends on the way, the one with the head room left aside further on, at the use itself
        NotAssessedReason one = Side("Barrel (000803:B.esp)"), two = Side("Bucket (000804:B.esp)");
        var o = NpcAccessRun.BothWalks(new NpcStepResult(AccessStep.OnTheWay, AccessStep.Start, Wall("met"), []) { Beside = besideFirst ? one : null },
                                       new NpcStepResult(AccessStep.WalkingGroundAtUsePoint, AccessStep.OnTheWay, Wall("at"), []) { Beside = two });
        Assert.Equal((AccessStep.OnTheWay, NotAssessedCode.NpcWallUnmeasured), (o.Step, o.Reason!.Code));
        Assert.True(o.Reason.Parts.ContainsKey("met") && o.Reason.Parts.ContainsKey("at"), o.Reason.ToString());
        NotAssessedReason[] beside = besideFirst ? [one, two] : [two];
        Assert.Equal(beside.Select(r => r.Sentence).Order(), o.AlsoWithheldBy.Select(w => w.Reason.Sentence).Order());
    }

    [Fact]
    public void What_the_first_walk_found_beside_its_reason_is_told_also_where_the_second_stops_at_something_else()
    {
        var o = NpcAccessRun.BothWalks(new NpcStepResult(AccessStep.OnTheWay, AccessStep.Start, Wall("met"), []) { Beside = Side("Barrel (000803:B.esp)") },
                                       new NpcStepResult(AccessStep.WalkingGroundAtUsePoint, AccessStep.OnTheWay, Wall("at", "Crate (000802:B.esp)"), []));
        Assert.Equal(AccessStep.OnTheWay, o.Step);
        var said = o.AlsoWithheldBy.Select(w => w.Reason).Append(o.Reason!).Select(r => (r.Code, r.Parts["object"])).Order().ToList();
        Assert.Equal(new[] { (NotAssessedCode.NpcWallUnmeasured, "Crate (000801:B.esp)"), (NotAssessedCode.NpcWallUnmeasured, "Crate (000802:B.esp)"), (NotAssessedCode.SeatOpenSideUnmeasured, "Barrel (000803:B.esp)") }.Order(), said);
    }

    [Fact]
    public void Where_only_the_rooms_own_solids_are_in_the_way_one_of_them_is_named_and_said_to_be_the_rooms_own()
    {
        // the south opening is walled up and a crate of the room itself stands in the north one: no way goes past things of other plugins alone
        var (said, outcome) = Hall("Lbyo", a: false, b: false, oneOpening: true, own: true);
        Assert.Equal((NotAssessedCode.NpcWallUnmeasured, "LbyoMaster.esm"), (outcome.Reason!.Code, outcome.Reason.Parts["mod"]));
        Assert.Contains("It is the room's own: its record is that of the plugin that made the room. This check met it on one way there. ", said, StringComparison.Ordinal);
        // a crate a mod put there is not said to be, and the wall beside it is not named
        var (mods, other) = Hall("Lbyp", a: false, b: true, oneOpening: true);
        Assert.Equal("LbypB.esp", other.Reason!.Parts["mod"]);
        Assert.DoesNotContain("the room's own", mods, StringComparison.Ordinal);
    }

    [Fact]
    public void The_two_searches_for_a_way_ask_each_step_once_between_them()
    {
        // the room's own wall is shut, so the search with the room's own solids standing finds no way and the one without them is made too
        using var s = new Scene("Lbw");
        var (g, _, west, east) = Walled(s, [Shut, new Thing("box", (new(198, 152, 0), new(202, 248, 70)))]);
        var asked = new List<(int, int, AccessPass)>(); g.StepAsked = (a, b, pass) => asked.Add((a, b, pass));
        int before = g.WaysWalked;
        Assert.NotEmpty(g.StoppersTowards(west, [east], null));
        Assert.Equal(2, g.WaysWalked - before);
        Assert.Contains(asked, x => x.Item3 == AccessPass.Strict);
        Assert.Equal(asked.Distinct().Count(), asked.Count);
    }

    [Fact]
    public void A_scan_whose_time_ends_while_it_looks_for_what_is_in_the_way_says_so_and_names_nothing()
    {
        // the limit is reached the first time it is asked from inside that search; the same hall with no limit names the crate
        bool inside = false;
        var (said, o) = Hall("Lbz", a: false, b: true, oneOpening: true, stop: () => inside |= Environment.StackTrace.Contains("StoppersTowards", StringComparison.Ordinal));
        Assert.True(inside, "the search never asked whether the scan's time was up; it said: " + said);
        Assert.Equal((AccessOutcomeKind.NotAssessed, NotAssessedCode.RunBudgetReached), (o.Kind, o.Reason!.Code));
        Assert.False(o.Reason.Parts.ContainsKey("object"), said);
        Assert.Empty(o.AlsoWithheldBy);
        var (whole, _) = Hall("Lbzw", a: false, b: true, oneOpening: true);
        Assert.Contains("crate", whole, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_solid_an_earlier_scan_named_is_shown_with_what_that_scan_did_not_look_at()
    {
        Dictionary<string, string> saved = new() { ["object"] = "Crate", ["mod"] = "B.esp", ["target"] = "Chair", ["width"] = "96" };
        const string limit = "An earlier scan named it where the walk stopped, and looked at no way with it moved, so something else could still block the way if this one were moved. ";
        Assert.Contains(limit, NotAssessedReason.FromSaved("NpcWallUnmeasured", saved).Sentence, StringComparison.Ordinal);
        // a result of today says which of the two it is, and reads back as it was written
        saved["at"] = "the use";
        string here = NotAssessedReason.FromSaved("NpcWallUnmeasured", saved).Sentence;
        Assert.Equal("Crate from B.esp now stands across 96 units of the navmesh on the way to Chair, and the navmesh under it is still there. "
                     + "Whether NPCs find a way past it depends on how the game steers them round an object their navmesh does not avoid.", here);
    }

    [Fact]
    public void A_crate_on_a_way_toward_the_use_is_named_with_what_was_not_worked_out_about_it()
    {
        // crate b stands in the opening nearer the chair, crate a in the other: with either gone there is a way, and this sentence claims neither
        var (said, outcome) = Hall("Lbyb", a: true, b: true);
        Assert.Equal(NotAssessedCode.NpcWallUnmeasured, outcome.Reason!.Code);
        Assert.True(said.Contains("(crate b) from LbybB.esp now stands across 96 units of the navmesh on the way to ", StringComparison.Ordinal)
                    && said.EndsWith("and the navmesh under it is still there. This check met it on one way there. It looked at that way with every object in place, so something else could still block it if this one were moved. "
                                     + "Whether NPCs find a way past it depends on how the game steers them round an object their navmesh does not avoid.", StringComparison.Ordinal), said);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(8)]
    public void A_wall_that_shuts_the_only_opening_between_two_places_read_stops_the_walk_however_thin_it_is(float thick)
    {
        // the places lie at x 600 and 616 (200 and 216 in the plain room): the whole of the wall is between them
        var place = new Thing("sheet", (new(208 - thick / 2, 152, 0), new(208 + thick / 2, 248, 200)));
        Assert.False(Walks("Lcl" + (int)thick, [Shut, place]));
        Assert.True(Walks("Lcm" + (int)thick, [Shut]));
        // the whole check where walls stop the least restrictive body too: the use is not called reached by either body
        var shut = Hall("Lcn" + (int)thick, a: false, b: false, oneOpening: true, cal: Cal.Test, sheet: (608, thick));
        var open = Hall("Lco" + (int)thick, a: false, b: false, oneOpening: true, cal: Cal.Test);
        Assert.Equal(AccessOutcomeKind.Accessible, open.Outcome.Kind);
        Assert.True(shut.Outcome.Kind != AccessOutcomeKind.Accessible && shut.Outcome.Reason is null, shut.Outcome.ToString());
        var shipped = Hall("Lcp" + (int)thick, a: false, b: false, oneOpening: true, sheet: (608, thick));
        Assert.Contains("(sheet) from Lcp" + (int)thick + "A.esp now stands across 96 units of the navmesh on the way to ", shipped.Said, StringComparison.Ordinal);
        Assert.Contains(", and the navmesh under it is still there. This check met it on one way there. It looked at that way with every object in place, so something else could still block it if this one were moved. ", shipped.Said, StringComparison.Ordinal);
    }

    [Fact]
    public void A_crate_of_the_room_that_another_plugin_moved_into_the_way_is_named_with_that_plugin_as_one_it_added_is()
    {
        // the numbers of the made-up names differ, the words do not
        static string Words(string said, string prefix) => System.Text.RegularExpressions.Regex.Replace(said.Replace(prefix, "", StringComparison.OrdinalIgnoreCase), "Box[0-9]+", "Box");
        foreach (var (way, a, one) in new[] { ("t", true, false), ("o", false, true) })
        {
            var added = Hall("Lcj" + way, a, b: true, one); var moved = Hall("Lck" + way, a, b: true, one, moved: true);
            Assert.True(added.Said.Contains($"(crate b) from Lcj{way}B.esp", StringComparison.Ordinal), added.Said);
            Assert.Equal(Words(added.Said, "Lcj" + way), Words(moved.Said, "Lck" + way));
            Assert.Equal(NotAssessedCode.NpcWallUnmeasured, moved.Outcome.Reason!.Code);
            Assert.DoesNotContain("wall)", moved.Said, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(1016)]
    [InlineData(300)]
    public void What_is_in_the_way_to_a_door_is_looked_for_toward_the_place_NPCs_come_through_it_at_and_not_its_reference(float doorX)
    {
        var s = new Scene("Lch" + doorX);
        using var _s = s;
        var m = s.F.Master;
        var hall = s.BuildHall();
        var annex = s.L(s.F.Room("Annex"));
        m.Floor(annex, 0, 0, 512, 512); m.Navmesh(annex, NavShape.Grid(0, 0, 512, 512, 0));
        var (east, _) = m.LoadDoors(hall, new Vector3(doorX, 256, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(950, 256, 0),
                                    annex, new Vector3(8, 256, 0), Scene.FacingYaw(new Vector2(1, 0)), new Vector3(64, 256, 0));
        s.L(east, "east door");
        s.Focus(east);
        var (npc, _) = s.F.Npc("Cook", east);
        var cook = s.L(m.Actor(hall, npc, new Vector3(320, 400, 0)), "cook").Key.ToString();
        foreach (var (name, from, to) in new[] { ("south wall", -8f, 72f), ("middle wall", 168f, 344f), ("north wall", 440f, 520f) })
            RealShapes.Piece(s, hall, name, AccessStartPlacesTests.Box(new(596, from, 0), new(604, to, 200)));
        var p = s.F.Plugin("A"); p.Navmesh(hall, s.HallNavWithDoor().DoorAt(new Vector2(992, 256), east.Key));
        s.L(p.Solid(hall, new Vector3(600, 120, 0), new Vector3(4, 96, 100)), "crate a"); s.L(p.Solid(hall, new Vector3(600, 392, 0), new Vector3(4, 96, 100)), "crate b");
        var o = NpcAccessCheck.Run(s.Input(Cal.Shipped, [m, p])).Uses.Single(u => u.Use.Target == east.Key.ToString() && u.Use.ActorOrClass == cook).Outcome;
        Assert.True(o.Reason is { Code: NotAssessedCode.NpcWallUnmeasured } why && why.Parts.ContainsKey("met") && s.Sub(why.Parts["object"]).Contains("(crate ", StringComparison.Ordinal), o.ToString());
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
