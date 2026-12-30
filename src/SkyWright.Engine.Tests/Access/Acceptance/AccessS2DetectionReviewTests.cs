using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;
using static SkyWright.Engine.Tests.Access.Acceptance.S2;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Plan 13.17: the reviewer's counterexamples to the NPC detection code (Access-S2-early.md). Every case follows the review's
// method: an irrelevant subject is added (a crate a selected plugin stands in a far corner) and the inputs are permuted, and
// the whole outcome, its reason, the starts it was reached from and the actors named are compared.

static class Review
{
    public const string Guest = "NPC-ACCESS|sit|chair01|guest|guest task";

    /// <summary>The guest's named use of the hall's chair only (the room's own use is left out).</summary>
    public static string Named(Scene s, IReadOnlyList<FixturePlugin> order, Part parts) =>
        LossBeforeMod.NpcUses(s, order, parts, u => u.Use.OriginOrPackage is not null);

    /// <summary>The irrelevant subject of the review's method: Rug, a selected plugin, stands a crate in the hall's south-west
    /// corner, away from every way and use.</summary>
    public static FixturePlugin Rug(Scene s, FixtureRoom hall)
    {
        var rug = s.F.Plugin("Rug");
        s.L(rug.Solid(hall, new Vector3(200, 100, 0), new Vector3(32, 32, 32)), "crate");
        return rug;
    }

    /// <summary>Replace the hall's navmesh with the standard one, its outside door's triangle and <paramref name="doors"/>.</summary>
    public static void HallNav(Scene s, FixtureRoom hall, params (Vector2 At, FixtureRef Door)[] doors)
    {
        var m = s.F.Master;
        var navs = m.Cell(hall).NavigationMeshes;
        navs.RemoveAt(navs.Select((n, i) => (n, i)).Single(x => x.n.FormKey == hall.Navmesh).i);
        var nav = s.HallNavWithDoor();
        foreach (var (at, door) in doors) nav.DoorAt(at, door.Key);
        m.Navmesh(hall, nav);
    }

    /// <summary>The guest placed in <paramref name="room"/> at <paramref name="at"/>, with a task on <paramref name="chair"/>.</summary>
    public static void PlaceGuest(Scene s, FixtureRoom room, Vector3 at, FixtureRef chair)
    {
        var (npc, packs) = s.F.Npc("Guest", chair);
        s.L(s.F.Master.Actor(room, npc, at), "guest");
        s.L(packs[0], "guest task");
    }

    /// <summary>The hall's pocket: the north-west corner x 0..256, y 384..512, closed by two master walls.</summary>
    public static void Pocket(Scene s, FixtureRoom hall)
    {
        s.F.Master.Wall(hall, new Vector2(0, 384), new Vector2(256, 384));
        s.F.Master.Wall(hall, new Vector2(256, 384), new Vector2(256, 512));
    }

    public static float Facing(float x, float y) => Scene.FacingYaw(new Vector2(x, y));

    /// <summary>Replace a room's navmesh with <paramref name="nav"/>.</summary>
    public static void Nav(Scene s, FixtureRoom room, NavShape nav)
    {
        var navs = s.F.Master.Cell(room).NavigationMeshes;
        navs.RemoveAt(navs.Select((n, i) => (n, i)).Single(x => x.n.FormKey == room.Navmesh).i);
        s.F.Master.Navmesh(room, nav);
    }
}

/// <summary>Test calibrations with one row under the lab's rule. The rule binds only a shipped file, and only the rows its
/// "earlierSourceRows" does not name (plan 13.25 (1)), so the test file is read as a shipped one that names every other row
/// there; each other row that claims measured trials gets one count per stated end at that end's own value, which changes
/// none of its ends. Plan 13.71 (3): Short is a test helper, not a calibration field; an open row it makes short still gives a
/// verdict no end (pinned for every open threshold row by AccessLabRuleShortTests).</summary>
static class LabRule
{
    /// <summary>The test calibration with <paramref name="row"/> measured, strict end <paramref name="strict"/> passed 3 of 3
    /// and generous end <paramref name="generous"/> failed 0 of 3, each in one game: short of the lab's rule at both ends. The
    /// band as measured has both ends; the band a verdict may use has neither (asserted here as each case's premise).</summary>
    public static AccessCalibration Short(string row, float strict, float generous)
    {
        var cal = Build(row, o =>
        {
            o["status"] = "measured";
            o["strict"] = strict; o["strictInclusive"] = true;
            o["generous"] = generous; o["generousInclusive"] = false;
            o["counts"] = new System.Text.Json.Nodes.JsonArray(Count($"{row} at {strict}", 3, 3, strict, "t1"), Count($"{row} at {generous}", 0, 3, generous, "t1"));
            // a jump's counts say what they landed on
            if (AccessBehaviours.StatesLanding.Contains(row))
                foreach (var c in o["counts"]!.AsArray())
                {
                    c!["landing"] = new System.Text.Json.Nodes.JsonObject { ["kind"] = "step", ["height"] = 60, ["depth"] = 48 };
                    c["technique"] = "running jump onto the step";
                }
            // the jump under a roof speaks for one depth of the top landed on
            if (row == AccessBehaviours.PlayerJumpStepRoof)
            {
                var scope = o["appliesTo"] as System.Text.Json.Nodes.JsonObject ?? new System.Text.Json.Nodes.JsonObject();
                scope["topDepth"] = new System.Text.Json.Nodes.JsonArray(48, 48);
                o["appliesTo"] = scope;
            }
            // a row the test file leaves open has no evidence, and values or counts need some
            if (o["evidence"] is System.Text.Json.Nodes.JsonArray ev && ev.Count == 0) ev.Add("test: a short row");
        });
        var raw = cal.Band(row);
        Assert.Equal((strict, generous), (raw.Strict!.Value, raw.Generous!.Value));
        Assert.Equal(((float?)null, (float?)null), (cal.StrictEnd(row), cal.GenerousEnd(row)));
        Assert.True(cal.Entry(row).UnderLabRule);
        return cal;
    }

    static System.Text.Json.Nodes.JsonObject Count(string cls, int n, int d, float at, string? game) => new()
    {
        ["class"] = cls, ["numerator"] = n, ["denominator"] = d, ["scored"] = true, ["at"] = new System.Text.Json.Nodes.JsonArray(at),
        ["games"] = game is null ? null : new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["game"] = game, ["trials"] = d }),
    };

    static AccessCalibration Build(string row, Action<System.Text.Json.Nodes.JsonObject> edit)
    {
        var doc = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Contracts.AccessCalibrationTests.TestPath()))!.AsObject();
        doc["purpose"] = "shipped";
        doc["inferences"] = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Contracts.AccessCalibrationTests.ShippedPath))!["inferences"]!.DeepClone();   // a shipped file states them
        doc["earlierSourceRows"] = new System.Text.Json.Nodes.JsonArray([.. AccessBehaviours.All.Where(b => b != row).Select(b => (System.Text.Json.Nodes.JsonNode?)b)]);
        foreach (var o in doc["behaviours"]!.AsArray().Select(n => n!.AsObject()))
        {
            if ((string?)o["id"] == row) { edit(o); continue; }
            if (o["counts"] is not System.Text.Json.Nodes.JsonArray c || c.Count > 0 || (string?)o["status"] is not ("measured" or "band" or "model")) continue;
            if (o["strict"] is System.Text.Json.Nodes.JsonValue sv) c.Add(Count("strict end", 2, 2, sv.GetValue<float>(), null));
            if (o["generous"] is System.Text.Json.Nodes.JsonValue gv) c.Add(Count("generous end", 0, 1, gv.GetValue<float>(), null));
            if (c.Count == 0) c.Add(new System.Text.Json.Nodes.JsonObject { ["class"] = "trials", ["numerator"] = 1, ["denominator"] = 1, ["scored"] = true });
        }
        return AccessCalibration.Parse(System.Text.Encoding.UTF8.GetBytes(doc.ToJsonString()), "test-under-lab-rule.json", allowTest: true);
    }
}

public class AccessS2DetectionReviewTests
{
    // ---- turn 8 (a): a short row the test file leaves open -----------------------------------------------------------------

    [Fact]
    public void Addition8_a_lab_rule_short_reads_a_row_the_test_file_leaves_open()
    {
        // The test file leaves player.gap-without-jump open with no evidence. Made short under the lab's rule, the row states
        // values and counts, so it carries one test entry as its evidence; the premises of Short (raw band 128 / 160, no end
        // a verdict may use, under the lab's rule) hold.
        const string row = AccessBehaviours.PlayerGapWithoutJump;
        var before = AccessCalibration.ReadFile(Contracts.AccessCalibrationTests.TestPath(), allowTest: true).Entry(row);
        Assert.Equal(("open", 0), (before.Status, before.Evidence.Count));
        AccessCalibration? cal = null;
        var error = Record.Exception(() => cal = LabRule.Short(row, 128, 160));
        Assert.Null(error?.Message);
        Assert.Equal(["test: a short row"], cal!.Entry(row).Evidence);
    }

    [Fact]
    public void Addition8_b_the_support_and_no_opening_sentence_forms_read_in_two_parts_and_the_old_forms_stay()
    {
        // Plan 13.34 (4), for the player lane: LayerUnmeasured for support (object, layer, target) and PlayerBodyUnmeasured
        // where there is no opening to name (target). The existing forms keep their placeholders and words.
        NotAssessedReason? support = null, body = null;
        var error = Record.Exception(() =>
        {
            support = NotAssessedReason.Of(NotAssessedCode.LayerUnmeasured, ("object", "Plank"), ("layer", "L_CLUTTER"), ("target", "chest01"));
            body = NotAssessedReason.Of(NotAssessedCode.PlayerBodyUnmeasured, ("target", "chest01"));
        });
        Assert.Null(error?.Message);
        Assert.Equal("Plank, on the collision layer L_CLUTTER, is the only surface to stand on along the way to chest01.", support!.Established);
        Assert.Equal("Whether the player can stand on it depends on what the game lets a player stand on for that kind of collision.", support.StillOpen);
        Assert.Equal("Every way to chest01 found in this load order needs room for the player's body.", body!.Established);
        Assert.Equal("Whether the player fits along it depends on the size of the player's body in the game.", body.StillOpen);
        Assert.Null(AccessWording.Problem(support.Words));
        Assert.Null(AccessWording.Problem(body.Words));
        // a saved reason in a new form reads back the same
        Assert.Equal(support, NotAssessedReason.FromSaved("LayerUnmeasured", support.Parts));
        Assert.Equal(body, NotAssessedReason.FromSaved("PlayerBodyUnmeasured", body.Parts));
        // the existing forms, unchanged
        Assert.Equal("Plank, on the collision layer L_CLUTTER, stands on the way to chest01. Whether it stops the player depends on what the game lets that layer stop.",
            NotAssessedReason.Of(NotAssessedCode.LayerUnmeasured, ("object", "Plank"), ("layer", "L_CLUTTER"), ("target", "chest01"), ("effect", "the player")).Sentence);
        Assert.Equal("The way to chest01 passes a 40-unit opening by Crate. Whether the player fits through an opening that narrow depends on the size of the player's body in the game.",
            NotAssessedReason.Of(NotAssessedCode.PlayerBodyUnmeasured, ("target", "chest01"), ("width", "40"), ("object", "Crate")).Sentence);
        // a part set that fits no form is still refused
        Assert.Throws<ArgumentException>(() => NotAssessedReason.Of(NotAssessedCode.PlayerBodyUnmeasured, ("target", "chest01"), ("object", "Crate")));
    }

    // ---- point 1: every arrival counts ---------------------------------------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Point1_two_doors_from_home_into_the_inn_one_into_a_closed_pocket_do_not_lose_the_chair_in_either_door_order(bool reversed)
    {
        // Home (512 x 512) holds the guest. Two load doors lead from Home into the hall (the inn): one arrives inside the hall's
        // closed north-west pocket, the other by the chair. The chair stays in reach whichever door the order lists first.
        var s = new Scene(reversed ? "S2r1b" : "S2r1a");
        using var _s = s;
        var hall = s.BuildHall();
        var m = s.F.Master;
        Review.Pocket(s, hall);
        var home = s.L(s.F.Room("Home")); m.Floor(home, 0, 0, 512, 512);
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        (FixtureRef H, FixtureRef I) ToPocket() => m.LoadDoors(home, new Vector3(8, 128, 0), Review.Facing(1, 0), new Vector3(64, 128, 0),
                                                              hall, new Vector3(8, 448, 0), Review.Facing(1, 0), new Vector3(64, 448, 0));
        (FixtureRef H, FixtureRef I) ToChair() => m.LoadDoors(home, new Vector3(8, 384, 0), Review.Facing(1, 0), new Vector3(64, 384, 0),
                                                             hall, new Vector3(1016, 128, 0), Review.Facing(-1, 0), new Vector3(960, 128, 0));
        (FixtureRef H, FixtureRef I) p, c;
        if (reversed) { c = ToChair(); p = ToPocket(); } else { p = ToPocket(); c = ToChair(); }
        m.Navmesh(home, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(32, 128), p.H.Key).DoorAt(new Vector2(32, 384), c.H.Key));
        Review.HallNav(s, hall, (new Vector2(32, 448), p.I), (new Vector2(992, 128), c.I));
        Review.PlaceGuest(s, home, new Vector3(256, 256, 0), chair);
        var rug = Review.Rug(s, hall);
        Assert.Equal(Expected("npc", Block(Review.Guest, "outcome Accessible at Completion", "reached from NamedActor guest")),
                     Review.Named(s, [m, rug], Part.Outcome | Part.ReachedFrom));
    }

    [Fact]
    public void Point1_a_walk_that_reenters_home_on_another_island_reaches_the_chair()
    {
        // Home is split by a wall at x 256. The guest stands on its west island. Door A leads from it into the hall's closed
        // pocket; door B leads from the pocket back into Home's east island; door C from there into the hall by the chair.
        var s = new Scene("S2r1c");
        using var _s = s;
        var hall = s.BuildHall();
        var m = s.F.Master;
        Review.Pocket(s, hall);
        var home = s.L(s.F.Room("Home")); m.Floor(home, 0, 0, 512, 512);
        m.Wall(home, new Vector2(256, 0), new Vector2(256, 512));
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var a = m.LoadDoors(home, new Vector3(8, 256, 0), Review.Facing(1, 0), new Vector3(64, 256, 0),
                            hall, new Vector3(8, 448, 0), Review.Facing(1, 0), new Vector3(64, 448, 0));
        var b = m.LoadDoors(hall, new Vector3(128, 504, 0), Review.Facing(0, -1), new Vector3(128, 448, 0),
                            home, new Vector3(384, 504, 0), Review.Facing(0, -1), new Vector3(384, 448, 0));
        var c = m.LoadDoors(home, new Vector3(504, 256, 0), Review.Facing(-1, 0), new Vector3(448, 256, 0),
                            hall, new Vector3(1016, 128, 0), Review.Facing(-1, 0), new Vector3(960, 128, 0));
        m.Navmesh(home, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(32, 256), a.Here.Key)
                                                          .DoorAt(new Vector2(384, 480), b.There.Key).DoorAt(new Vector2(480, 256), c.Here.Key));
        Review.HallNav(s, hall, (new Vector2(32, 448), a.There), (new Vector2(128, 480), b.Here), (new Vector2(992, 128), c.There));
        Review.PlaceGuest(s, home, new Vector3(128, 256, 0), chair);
        var rug = Review.Rug(s, hall);
        Assert.Equal(Expected("npc", Block(Review.Guest, "outcome Accessible at Completion", "reached from NamedActor guest")),
                     Review.Named(s, [m, rug], Part.Outcome | Part.ReachedFrom));
    }

    // ---- point 2: starts are local ------------------------------------------------------------------------------------

    [Fact]
    public void Point2_a_wall_across_one_large_triangle_between_the_guest_and_the_chair_cuts_the_guests_start()
    {
        // The hall's navmesh is two 512-unit squares, each two triangles, so the guest at (200, 256) and the hall's east half
        // share a triangle. Wall, a selected plugin, stands a wall across the whole hall at x 300, between the guest and the
        // chair, without splitting the navmesh.
        var s = new Scene("S2r2a");
        using var _s = s;
        var hall = s.BuildHall();
        Review.Nav(s, hall, NavShape.Grid(0, 0, 1024, 512, 0, 512).DoorAt(new Vector2(32, 256), s.HallDoor!.Key));
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        Review.PlaceGuest(s, hall, new Vector3(200, 256, 0), chair);
        var wall = s.F.Plugin("Wall");
        s.L(wall.Wall(hall, new Vector2(300, 0), new Vector2(300, 512)), "wall");
        var rug = Review.Rug(s, hall);
        Assert.Equal(Expected("npc", Block(Review.Guest, "outcome Lost at OnTheWay")),
                     Review.Named(s, [s.F.Master, wall, rug], Part.Outcome | Part.Codes));
    }

    [Fact]
    public void Point2_a_door_triangle_the_guest_reaches_only_on_the_far_side_of_a_wall_does_not_take_it_through_the_door()
    {
        // Home's navmesh is one 512-unit square (two triangles); its door to the hall stands at the west wall, the guest at
        // (400, 256). Wall, a selected plugin, stands a wall across Home at x 200, between the guest and the door, without
        // splitting the door's triangle.
        var s = new Scene("S2r2b");
        using var _s = s;
        var hall = s.BuildHall();
        var m = s.F.Master;
        var home = s.L(s.F.Room("Home")); m.Floor(home, 0, 0, 512, 512);
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var d = m.LoadDoors(home, new Vector3(8, 256, 0), Review.Facing(1, 0), new Vector3(64, 256, 0),
                            hall, new Vector3(1016, 128, 0), Review.Facing(-1, 0), new Vector3(960, 128, 0));
        m.Navmesh(home, NavShape.Grid(0, 0, 512, 512, 0, 512).DoorAt(new Vector2(32, 256), d.Here.Key));
        Review.HallNav(s, hall, (new Vector2(992, 128), d.There));
        Review.PlaceGuest(s, home, new Vector3(400, 256, 0), chair);
        var wall = s.F.Plugin("Wall");
        s.L(wall.Wall(home, new Vector2(200, 0), new Vector2(200, 512)), "wall");
        var rug = Review.Rug(s, hall);
        Assert.Equal(Expected("npc", Block(Review.Guest, "outcome Lost at Start")),
                     Review.Named(s, [s.F.Master, wall, rug], Part.Outcome | Part.Codes));
    }

    [Fact]
    public void Point2_a_guest_standing_just_off_the_navmesh_across_a_gap_has_no_proved_start()
    {
        // Home's floor has a 4-unit gap at x 256..260; its navmesh covers only the west part. The guest stands at (262, 248),
        // just across the gap from the navmesh's edge. The strict pass gives it no start; the generous one may.
        var s = new Scene("S2r2c");
        using var _s = s;
        var hall = s.BuildHall();
        var m = s.F.Master;
        var home = s.L(s.F.Room("Home")); m.Floor(home, 0, 0, 256, 512); m.Floor(home, 260, 0, 512, 512);
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var d = m.LoadDoors(home, new Vector3(8, 256, 0), Review.Facing(1, 0), new Vector3(64, 256, 0),
                            hall, new Vector3(1016, 128, 0), Review.Facing(-1, 0), new Vector3(960, 128, 0));
        m.Navmesh(home, NavShape.Grid(0, 0, 256, 512, 0, 64).DoorAt(new Vector2(32, 256), d.Here.Key));
        Review.HallNav(s, hall, (new Vector2(992, 128), d.There));
        Review.PlaceGuest(s, home, new Vector3(262, 248, 0), chair);
        var rug = Review.Rug(s, hall);
        // plan 13.23 (2): an actor that starts where there is no walking ground is not assessed, with its own reason
        Assert.Equal(Expected("npc", Block(Review.Guest, "outcome NotAssessed at Start: NpcStartOffWalkingGround")),
                     Review.Named(s, [s.F.Master, rug], Part.Outcome | Part.Codes));
    }

    [Fact]
    public void Point2_a_guest_left_off_the_navmesh_by_a_mod_is_not_assessed_even_where_the_generous_walk_fails()
    {
        // Plan 13.23 (2). Home's floor has a 4-unit gap at x 256..260 and the master's navmesh covers all of Home, so before
        // the selection the guest at (262, 248) starts on walking ground and walks to the chair. Trim, a selected plugin,
        // cuts Home's navmesh back to x 0..256, which leaves the guest just off it, and closes the chair's corner. What the
        // game does with an actor off the walking ground is not known from the files, so the use is not assessed (never lost).
        var s = new Scene("S2r2d");
        using var _s = s;
        var hall = s.BuildHall();
        var m = s.F.Master;
        var home = s.L(s.F.Room("Home")); m.Floor(home, 0, 0, 256, 512); m.Floor(home, 260, 0, 512, 512);
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var d = m.LoadDoors(home, new Vector3(8, 256, 0), Review.Facing(1, 0), new Vector3(64, 256, 0),
                            hall, new Vector3(1016, 128, 0), Review.Facing(-1, 0), new Vector3(960, 128, 0));
        m.Navmesh(home, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(32, 256), d.Here.Key));
        Review.HallNav(s, hall, (new Vector2(992, 128), d.There));
        Review.PlaceGuest(s, home, new Vector3(262, 248, 0), chair);
        var trim = s.F.Plugin("Trim");
        trim.Navmesh(home, NavShape.Grid(0, 0, 256, 512, 0, 64).DoorAt(new Vector2(32, 256), d.Here.Key));
        s.L(trim.Wall(hall, Scene.CornerWall.From, Scene.CornerWall.To), "wall");
        var rug = Review.Rug(s, hall);
        Assert.Equal(Expected("npc", Block(Review.Guest, "outcome NotAssessed at Start: NpcStartOffWalkingGround")),
                     Review.Named(s, [m, trim, rug], Part.Outcome | Part.Codes));
    }

    // ---- point 13 (plan 13.21 (1)): a search stopped by the depth budget is open in both passes ------------------------

    /// <summary>A small room of the master: a floor and a 64 u navmesh grid with a door triangle at each given point.</summary>
    static FixtureRoom Room(Scene s, string name, float w, float d)
    {
        var r = s.L(s.F.Room(name));
        s.F.Master.Floor(r, 0, 0, w, d);
        return r;
    }

    [Theory]
    [InlineData(false, 4, "outcome Accessible at Completion")]
    [InlineData(false, 2, "outcome NotAssessed at Start: DoorFollowDepth")]
    [InlineData(true, 4, "outcome Accessible at Completion")]
    [InlineData(true, 2, "outcome NotAssessed at OnTheWay: DoorFollowDepth")]
    public void Point13_the_direct_door_gone_and_the_only_detour_one_door_over_the_budget_is_open_never_lost(bool pocket, int depth, string outcome)
    {
        // Home holds the guest. Before the selection its west door leads straight into the hall by the chair (one door).
        // Gone, a selected plugin, stands a block over that door, so the only way left is the detour Home, C1, C2, hall
        // (three doors). With a budget of four doors the detour is followed and the chair is reached; with a budget of two the
        // search stops one door short and the use is open, never lost. With the pocket, a third door of Home leads into the
        // hall's closed north-west pocket: an arrival there does not cancel the stop (the step it stops at is the walk to the
        // chair, since the guest does start in the hall).
        var s = new Scene((pocket ? "S2r13p" : "S2r13") + depth);
        using var _s = s;
        var hall = s.BuildHall();
        var m = s.F.Master;
        if (pocket) Review.Pocket(s, hall);
        var home = Room(s, "Home", 512, 512);
        var c1 = Room(s, "CorridorOne", 256, 256);
        var c2 = Room(s, "CorridorTwo", 256, 256);
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var direct = m.LoadDoors(home, new Vector3(8, 256, 0), Review.Facing(1, 0), new Vector3(64, 256, 0),
                                 hall, new Vector3(1016, 128, 0), Review.Facing(-1, 0), new Vector3(960, 128, 0));
        var a = m.LoadDoors(home, new Vector3(504, 256, 0), Review.Facing(-1, 0), new Vector3(448, 256, 0),
                            c1, new Vector3(8, 128, 0), Review.Facing(1, 0), new Vector3(64, 128, 0));
        var b = m.LoadDoors(c1, new Vector3(248, 128, 0), Review.Facing(-1, 0), new Vector3(192, 128, 0),
                            c2, new Vector3(8, 128, 0), Review.Facing(1, 0), new Vector3(64, 128, 0));
        var c = m.LoadDoors(c2, new Vector3(248, 128, 0), Review.Facing(-1, 0), new Vector3(192, 128, 0),
                            hall, new Vector3(1016, 256, 0), Review.Facing(-1, 0), new Vector3(960, 256, 0));
        var homeNav = NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(32, 256), direct.Here.Key).DoorAt(new Vector2(480, 256), a.Here.Key);
        var hallDoors = new List<(Vector2, FixtureRef)> { (new Vector2(992, 128), direct.There), (new Vector2(992, 256), c.There) };
        if (pocket)
        {
            var p = m.LoadDoors(home, new Vector3(256, 504, 0), Review.Facing(0, -1), new Vector3(256, 448, 0),
                                hall, new Vector3(8, 448, 0), Review.Facing(1, 0), new Vector3(64, 448, 0));
            homeNav.DoorAt(new Vector2(256, 480), p.Here.Key);
            hallDoors.Add((new Vector2(32, 448), p.There));
        }
        m.Navmesh(home, homeNav);
        m.Navmesh(c1, NavShape.Grid(0, 0, 256, 256, 0, 64).DoorAt(new Vector2(32, 128), a.There.Key).DoorAt(new Vector2(224, 128), b.Here.Key));
        m.Navmesh(c2, NavShape.Grid(0, 0, 256, 256, 0, 64).DoorAt(new Vector2(32, 128), b.There.Key).DoorAt(new Vector2(224, 128), c.Here.Key));
        Review.HallNav(s, hall, [.. hallDoors]);
        Review.PlaceGuest(s, home, new Vector3(256, 256, 0), chair);
        var gone = s.F.Plugin("Gone");
        s.L(gone.Solid(home, new Vector3(40, 256, 0), new Vector3(80, 160, 256)), "block");
        var rug = Review.Rug(s, hall);
        var r = AccessWayOutdoorsNarrowedTests.Both(s.Input(Cal.Test, [m, gone, rug], limits: AccessLimits.Default with { DoorFollowDepth = depth }));
        Assert.Equal(Expected("npc", Block(Review.Guest, outcome)), Uses(s, r, Part.Outcome | Part.Codes, u => u.Use.OriginOrPackage is not null));
    }

    // ---- point 14 (plan 13.21 (2)): depth belongs to the path, not to the cell ----------------------------------------

    [Theory]
    [InlineData(false, 2, "outcome NotAssessed at Start: DoorFollowDepth")]
    [InlineData(true, 2, "outcome NotAssessed at Start: DoorFollowDepth")]
    [InlineData(false, 3, "outcome Accessible at Completion")]
    [InlineData(true, 3, "outcome Accessible at Completion")]
    public void Point14_a_short_way_into_one_island_does_not_make_a_longer_way_into_another_island_short(bool reversed, int depth, string outcome)
    {
        // Annex is split by a wall at x 256. Home's west door leads into its west island (one door); Home's east door leads into
        // Passage, whose door leads into Annex's east island (two doors). Only the east island has the door into the hall by the
        // chair, so the hall is three doors away. With a budget of two the search stops; with three the chair is reached; the
        // order in which Home lists its two doors changes nothing.
        var s = new Scene((reversed ? "S2r14b" : "S2r14a") + depth);
        using var _s = s;
        var hall = s.BuildHall();
        var m = s.F.Master;
        var home = Room(s, "Home", 512, 512);
        var passage = Room(s, "Passage", 256, 256);
        var annex = Room(s, "Annex", 512, 256);
        m.Wall(annex, new Vector2(256, 0), new Vector2(256, 256));
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        (FixtureRef Here, FixtureRef There) West() => m.LoadDoors(home, new Vector3(8, 256, 0), Review.Facing(1, 0), new Vector3(64, 256, 0),
                                                                annex, new Vector3(8, 128, 0), Review.Facing(1, 0), new Vector3(64, 128, 0));
        (FixtureRef Here, FixtureRef There) East() => m.LoadDoors(home, new Vector3(504, 256, 0), Review.Facing(-1, 0), new Vector3(448, 256, 0),
                                                                passage, new Vector3(8, 128, 0), Review.Facing(1, 0), new Vector3(64, 128, 0));
        (FixtureRef Here, FixtureRef There) w, e;
        if (reversed) { w = West(); e = East(); } else { e = East(); w = West(); }
        var pa = m.LoadDoors(passage, new Vector3(248, 128, 0), Review.Facing(-1, 0), new Vector3(192, 128, 0),
                             annex, new Vector3(504, 128, 0), Review.Facing(-1, 0), new Vector3(448, 128, 0));
        var ah = m.LoadDoors(annex, new Vector3(384, 248, 0), Review.Facing(0, -1), new Vector3(384, 192, 0),
                             hall, new Vector3(1016, 128, 0), Review.Facing(-1, 0), new Vector3(960, 128, 0));
        m.Navmesh(home, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(32, 256), w.Here.Key).DoorAt(new Vector2(480, 256), e.Here.Key));
        m.Navmesh(passage, NavShape.Grid(0, 0, 256, 256, 0, 64).DoorAt(new Vector2(32, 128), e.There.Key).DoorAt(new Vector2(224, 128), pa.Here.Key));
        m.Navmesh(annex, NavShape.Grid(0, 0, 512, 256, 0, 64).DoorAt(new Vector2(32, 128), w.There.Key)
                                                            .DoorAt(new Vector2(480, 128), pa.There.Key).DoorAt(new Vector2(384, 224), ah.Here.Key));
        Review.HallNav(s, hall, (new Vector2(992, 128), ah.There));
        Review.PlaceGuest(s, home, new Vector3(256, 256, 0), chair);
        var rug = Review.Rug(s, hall);
        var r = AccessWayOutdoorsNarrowedTests.Both(s.Input(Cal.Test, [m, rug], limits: AccessLimits.Default with { DoorFollowDepth = depth }));
        Assert.Equal(Expected("npc", Block(Review.Guest, outcome)), Uses(s, r, Part.Outcome | Part.Codes, u => u.Use.OriginOrPackage is not null));
    }

    // ---- point 15 (plan 13.25 (2)): a verdict reads only the ends the lab's rule has settled -------------------------

    /// <summary>The test calibration with the NPC gap row measured in the lab but short of the lab's rule: 64 u crossed 3 of 3
    /// and 96 u refused 0 of 3, each in one game. The band as measured crosses a 64 u gap in both passes; the band a verdict may
    /// use holds both ends open.</summary>
    static AccessCalibration ShortGapEnds() => LabRule.Short(AccessBehaviours.NpcWalkingGroundGap, 64, 96);

    [Fact]
    public void Point15_a_gap_end_the_lab_has_not_settled_leaves_the_stranded_chairs_open_not_crossed()
    {
        // The stranded hall (case 1): Strip cuts a 64 u gap in the hall's walking ground over the intact floor between the door
        // and the 20 chairs. The gap row's ends rest on one game each, so no verdict may use them: every chair is open with the
        // gap's reason, never reached by crossing a gap the lab has not settled.
        var (s, hall, chairs, strip) = StrandedHall.Build();
        using var _s = s;
        var cal = ShortGapEnds();
        var r = AccessWayOutdoorsNarrowedTests.Both(s.Input(Cal.Test, [s.F.Master, strip]) with { Calibration = cal });
        Assert.Equal(Expected("npc", [.. chairs.Select(c => Block(LossBeforeMod.Npc.Replace("chair01", s.Sub(c.Key.ToString())), "outcome NotAssessed at OnTheWay: NpcGapUnmeasured"))]),
                     Uses(s, r, Part.Outcome | Part.Codes));
        // turn 6 ruling 1: the reason carries the calibration's own held-open sentences as a field, word for word
        Assert.All(r.Uses.Where(u => s.InFocus(u.Use.Target)), u => Assert.Equal(Held(cal, AccessBehaviours.NpcWalkingGroundGap), u.Outcome.Reason!.Parts.GetValueOrDefault("held")));
    }

    /// <summary>The calibration's own sentences for the ends of <paramref name="row"/> it holds open, strict first, as a reason
    /// carries them.</summary>
    static string Held(AccessCalibration cal, string row)
    {
        var v = cal.ForVerdict(row);
        Assert.NotNull(v.StrictHeldOpen);
        Assert.NotNull(v.GenerousHeldOpen);
        return v.StrictHeldOpen + " " + v.GenerousHeldOpen;
    }

    [Fact]
    public void Point15_an_entry_band_end_the_lab_has_not_settled_leaves_the_chair_open_not_reached()
    {
        // No trial of leaving the navmesh is needed on continuous ground. Once it ends short,
        // the single-game ends (32 u walked, 48 u refused) must stay open with the lab's reason.
        var s = new Scene("S2p15e");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        Review.PlaceGuest(s, hall, new Vector3(200, 256, 0), chair);
        var rug = Review.Rug(s, hall);
        bool Named(AccessUseResult u) => u.Use.OriginOrPackage is not null;
        Assert.Equal(Expected("npc", Block(Review.Guest, "outcome Accessible at Completion")),
                     Uses(s, AccessWayOutdoorsNarrowedTests.Both(s.Input(Cal.Test, [s.F.Master, rug])), Part.Outcome | Part.Codes, Named));
        var cal = LabRule.Short(AccessBehaviours.SeatEntryOffWalkingGround, 32, 48);
        Assert.Equal(Expected("npc", Block(Review.Guest, "outcome Accessible at Completion")),
                     Uses(s, AccessWayOutdoorsNarrowedTests.Both(s.Input(Cal.Test, [s.F.Master, rug]) with { Calibration = cal }), Part.Outcome | Part.Codes, Named));
        rug.Navmesh(hall, s.HallNavWithDoor((x, y) => x > 800 && y > 384));
        s.Order.Rewrite(rug);
        var r = AccessWayOutdoorsNarrowedTests.Both(s.Input(Cal.Test, [s.F.Master, rug]) with { Calibration = cal });
        Assert.Equal(Expected("npc", Block(Review.Guest, "outcome NotAssessed at WalkingGroundAtUsePoint: EntryBandUnmeasured")),
                     Uses(s, r, Part.Outcome | Part.Codes, Named));
        Assert.Equal(Held(cal, AccessBehaviours.SeatEntryOffWalkingGround), r.Uses.Single(u => s.InFocus(u.Use.Target) && Named(u)).Outcome.Reason!.Parts.GetValueOrDefault("held"));
    }

    /// <summary>Turn 6 ruling 4: the hall with the guest by its west door and the chair by its east wall, and one object a
    /// selected plugin stands across the whole hall at x 584..616 between them, <paramref name="underside"/> to
    /// <paramref name="top"/> units above the floor. Under the test file's settled ends the guest gets past it; with
    /// <paramref name="row"/> measured as <paramref name="strict"/> to <paramref name="generous"/> but each end resting on one
    /// game, the chair is open with <paramref name="reason"/>, carrying the calibration's held-open sentences.</summary>
    static void ShortRowAcrossTheHall(string prefix, string row, float strict, float generous, float underside, float top, string reason)
    {
        var s = new Scene(prefix);
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        Review.PlaceGuest(s, hall, new Vector3(200, 256, 0), chair);
        var bar = s.F.Plugin("Bar");
        s.L(bar.Solid(hall, new Vector3(600, 256, underside), new Vector3(32, 512, top - underside)), "bar");
        var rug = Review.Rug(s, hall);
        bool Named(AccessUseResult u) => u.Use.OriginOrPackage is not null;
        Assert.Equal(Expected("npc", Block(Review.Guest, "outcome Accessible at Completion")),
                     Uses(s, AccessWayOutdoorsNarrowedTests.Both(s.Input(Cal.Test, [s.F.Master, bar, rug])), Part.Outcome | Part.Codes, Named));
        var cal = LabRule.Short(row, strict, generous);
        var r = AccessWayOutdoorsNarrowedTests.Both(s.Input(Cal.Test, [s.F.Master, bar, rug]) with { Calibration = cal });
        Assert.Equal(Expected("npc", Block(Review.Guest, "outcome NotAssessed at OnTheWay: " + reason)),
                     Uses(s, r, Part.Outcome | Part.Codes, Named));
        var why = r.Uses.Single(u => s.InFocus(u.Use.Target) && Named(u)).Outcome.Reason!;
        Assert.Equal(Held(cal, row), why.Parts.GetValueOrDefault("held"));
        Assert.Equal((underside > 0 ? underside : top).ToString(System.Globalization.CultureInfo.InvariantCulture), why.Parts["height"]);
    }

    [Fact]
    public void Ruling4_a_step_end_the_lab_has_not_settled_leaves_the_chair_beyond_a_low_bar_open()
        => ShortRowAcrossTheHall("S2t6s", AccessBehaviours.NpcStepUp, 64, 76, 0, 40, "NpcStepUnmeasured");

    [Fact]
    public void Ruling4_a_floating_wall_end_the_lab_has_not_settled_leaves_the_chair_beyond_a_low_plank_open()
        => ShortRowAcrossTheHall("S2t6f", AccessBehaviours.NpcFloatWall, 20, 30, 16, 30, "NpcFloatWallUnmeasured");

    [Fact]
    public void Point16_an_unrelated_inn_with_a_door_from_outdoors_does_not_open_a_closed_way()
    {
        // Plan 13.28 (1): the hall of the wall case (the guest by the hall's door from outdoors, Wall across the hall between
        // it and the chair, no other way in) plus an inn with its own door from outdoors and no door into the hall. The walk
        // can go outdoors and into the inn, but nothing from the inn leads to the chair: the use stays lost.
        var s = new Scene("S2p16");
        using var _s = s;
        var hall = s.BuildHall();
        var m = s.F.Master;
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var inn = Room(s, "Inn", 512, 512);
        var o = m.LoadDoorOutside(inn, new Vector3(504, 256, 0), Review.Facing(-1, 0), new Vector3(448, 256, 0),
                                  new Vector3(5000, 3000, 0), Review.Facing(0, -1), new Vector3(5000, 2940, 0));
        m.Navmesh(inn, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(480, 256), o.Inside.Key));
        Review.PlaceGuest(s, hall, new Vector3(200, 256, 0), chair);
        var wall = s.F.Plugin("Wall");
        s.L(wall.Wall(hall, new Vector2(300, 0), new Vector2(300, 512)), "wall");
        var rug = Review.Rug(s, hall);
        Assert.Equal(Expected("npc", Block(Review.Guest, "outcome Lost at OnTheWay")),
                     Review.Named(s, [m, wall, rug], Part.Outcome | Part.Codes));
    }

    [Theory]
    [InlineData(false, "outcome NotAssessed at Start: NpcStartObstructed")]
    [InlineData(true, "outcome NotAssessed at Start: ShapeUnread")]
    public void Point17_an_actor_covered_on_intact_walking_ground_is_told_apart_from_one_with_no_ground(bool unread, string outcome)
    {
        // Plan 13.28 (2): the guest stands on the hall's intact walking ground, and Cover, a selected plugin, stands an object
        // over it: a solid box, or a crate whose shape cannot be read but whose record bounds cover the guest. Neither is "no
        // walking ground": each is open with its own reason. Without Cover the chair is reached.
        var s = new Scene(unread ? "S2p17u" : "S2p17s");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        Review.PlaceGuest(s, hall, new Vector3(400, 256, 0), chair);
        var rug = Review.Rug(s, hall);
        var cover = s.F.Plugin("Cover");
        s.L(unread ? cover.Place(hall, s.F.UnreadStatic("Cover", (new Vector3(-48, -48, 0), new Vector3(48, 48, 128))), new Vector3(400, 256, 0))
                   : cover.Solid(hall, new Vector3(400, 256, 0), new Vector3(96, 96, 128)), "cover");
        Assert.Equal(Expected("npc", Block(Review.Guest, "outcome Accessible at Completion")),
                     Review.Named(s, [s.F.Master, rug], Part.Outcome | Part.Codes));
        Assert.Equal(Expected("npc", Block(Review.Guest, outcome)), Review.Named(s, [s.F.Master, cover, rug], Part.Outcome | Part.Codes));
    }

    [Fact]
    public void Ruling3_a_hall_whose_back_door_from_outdoors_arrives_beyond_a_wall_is_open_by_the_outdoor_way_not_lost()
    {
        // Turn 6 ruling 3: "somewhere the walk did not reach" is a place, not a room. The guest stands in the hall's west part,
        // by the hall's own door from outdoors; Wall, a selected plugin, stands a wall across the hall at x 300; the hall's back
        // door from outdoors arrives in the east part by the chair. The walk reached the hall, but not that arrival: the way
        // round outdoors is open, not lost.
        var s = new Scene("S2t6r3");
        using var _s = s;
        var hall = s.BuildHall();
        var m = s.F.Master;
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var back = m.LoadDoorOutside(hall, new Vector3(1016, 256, 0), Review.Facing(-1, 0), new Vector3(900, 256, 0),
                                     new Vector3(4000, 3000, 0), Review.Facing(0, -1), new Vector3(4000, 2940, 0));
        Review.HallNav(s, hall, (new Vector2(992, 256), back.Inside));
        Review.PlaceGuest(s, hall, new Vector3(200, 256, 0), chair);
        var wall = s.F.Plugin("Wall");
        s.L(wall.Wall(hall, new Vector2(300, 0), new Vector2(300, 512)), "wall");
        var rug = Review.Rug(s, hall);
        Assert.Equal(Expected("npc", Block(Review.Guest, "outcome NotAssessed at OnTheWay: OutdoorLegUnmeasured")),
                     Review.Named(s, [m, wall, rug], Part.Outcome | Part.Codes));
    }

    [Fact]
    public void Ruling7_2_a_back_door_from_outdoors_into_a_part_walled_off_from_the_chair_leaves_the_loss()
    {
        // Turn 7 ruling 2 (plan 13.30 (1)): a hall in three parts. The guest stands in the west part, by the hall's own door
        // from outdoors; the chair stands in the middle part, which Wall, a selected plugin, closes with a wall on each side
        // (x 400 and x 800); the hall's back door from outdoors arrives in the east part. The outdoor way reaches the hall, but
        // not a place from which the chair is used: the loss stays. Before the selection the guest walks to the chair.
        var s = new Scene("S2t7r2");
        using var _s = s;
        var hall = s.BuildHall();
        var m = s.F.Master;
        var chair = s.Chairs(hall, 1, 600, 600, 440)[0];
        s.Focus(chair);
        var back = m.LoadDoorOutside(hall, new Vector3(1016, 256, 0), Review.Facing(-1, 0), new Vector3(900, 256, 0),
                                     new Vector3(4000, 3000, 0), Review.Facing(0, -1), new Vector3(4000, 2940, 0));
        Review.HallNav(s, hall, (new Vector2(992, 256), back.Inside));
        Review.PlaceGuest(s, hall, new Vector3(200, 256, 0), chair);
        var wall = s.F.Plugin("Wall");
        s.L(wall.Wall(hall, new Vector2(400, 0), new Vector2(400, 512)), "west wall");
        s.L(wall.Wall(hall, new Vector2(800, 0), new Vector2(800, 512)), "east wall");
        var rug = Review.Rug(s, hall);
        Assert.Equal(Expected("npc", Block(Review.Guest, "outcome Accessible at Completion")),
                     Review.Named(s, [m, rug], Part.Outcome | Part.Codes));
        Assert.Equal(Expected("npc", Block(Review.Guest, "outcome Lost at OnTheWay")),
                     Review.Named(s, [m, wall, rug], Part.Outcome | Part.Codes));
    }

    [Theory]
    [InlineData(true, "read", "outcome NotAssessed at OnTheWay: OutdoorLegUnmeasured")]
    [InlineData(true, "geometry", "outcome NotAssessed at OnTheWay: DoorSceneUnread")]
    [InlineData(false, "geometry", "outcome Lost at OnTheWay")]
    [InlineData(true, "shed", "outcome Lost at OnTheWay")]
    [InlineData(true, "nothing", "outcome NotAssessed at OnTheWay: DoorSceneUnread")]
    public void Ruling7_3_an_unread_room_with_a_door_from_outdoors_counts_only_by_a_known_door_on_to_the_use(bool intoHall, string hide, string outcome)
    {
        // Plan 13.32 (2), which corrects turn 7 ruling 3: "geometry", Store's geometry is unread and its records are read, so
        // its doors are followed like any other: on into the hall by the chair the way is open naming Store, into Inn the loss
        // stays. "shed": Store has no door from outdoors, and Shed, another room whose geometry is unread, has one; unread rooms
        // are not taken as joined, so the loss stays. "nothing": no record of Store could be read, so where it connects is
        // undecided; its door into the hall by the chair, known from the hall's side, leaves the way open naming Store.
        // Turn 7 ruling 3 (plan 13.30 (2)): the wall case (the guest by the hall's door from outdoors, Wall across the hall at
        // x 300 between it and the chair). Store, a room with its own door from outdoors, has a door that comes out either in
        // the hall's east part by the chair, or in Inn, a room with no other door. Read, the Store way into the hall is the
        // outdoor way. Unread, Store may hold doors nobody knows of, but it connects only to other unread rooms and through the
        // doors known from the read side: by the hall's door the way is open and names Store; by Inn's door it leads nowhere
        // near the chair and the loss stays.
        var s = new Scene("S2t7r3" + (intoHall ? "h" : "i") + hide);
        using var _s = s;
        var hall = s.BuildHall();
        var m = s.F.Master;
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var store = Room(s, "Store", 256, 256);
        var outsideRoom = hide == "shed" ? Room(s, "Shed", 256, 256) : store;
        var o = m.LoadDoorOutside(outsideRoom, new Vector3(8, 128, 0), Review.Facing(1, 0), new Vector3(64, 128, 0),
                                  new Vector3(6000, 3000, 0), Review.Facing(0, -1), new Vector3(6000, 2940, 0));
        var storeNav = NavShape.Grid(0, 0, 256, 256, 0, 64);
        if (hide == "shed") m.Navmesh(outsideRoom, NavShape.Grid(0, 0, 256, 256, 0, 64).DoorAt(new Vector2(32, 128), o.Inside.Key));
        else storeNav.DoorAt(new Vector2(32, 128), o.Inside.Key);
        if (intoHall)
        {
            var d = m.LoadDoors(store, new Vector3(248, 128, 0), Review.Facing(-1, 0), new Vector3(192, 128, 0),
                                hall, new Vector3(1016, 256, 0), Review.Facing(-1, 0), new Vector3(900, 256, 0));
            Review.HallNav(s, hall, (new Vector2(992, 256), d.There));
            storeNav.DoorAt(new Vector2(224, 128), d.Here.Key);
        }
        else
        {
            var inn = Room(s, "Inn", 512, 512);
            var d = m.LoadDoors(store, new Vector3(248, 128, 0), Review.Facing(-1, 0), new Vector3(192, 128, 0),
                                inn, new Vector3(8, 256, 0), Review.Facing(1, 0), new Vector3(64, 256, 0));
            m.Navmesh(inn, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(32, 256), d.There.Key));
            storeNav.DoorAt(new Vector2(224, 128), d.Here.Key);
        }
        m.Navmesh(store, storeNav);
        Review.PlaceGuest(s, hall, new Vector3(200, 256, 0), chair);
        var wall = s.F.Plugin("Wall");
        s.L(wall.Wall(hall, new Vector2(300, 0), new Vector2(300, 512)), "wall");
        var rug = Review.Rug(s, hall);
        var input = s.Input(Cal.Test, [m, wall, rug]);
        var r = AccessWayOutdoorsNarrowedTests.Both(hide == "read" ? input : input with
        {
            Scenes = new HideScene(input.Scenes!, store.Cell.ToString(), nothing: hide == "nothing", also: hide == "shed" ? outsideRoom.Cell.ToString() : null),
        });
        Assert.Equal(Expected("npc", Block(Review.Guest, outcome)), Uses(s, r, Part.Outcome | Part.Codes, u => u.Use.OriginOrPackage is not null));
        if (outcome.EndsWith("DoorSceneUnread", StringComparison.Ordinal))
            Assert.Contains("Store", r.Uses.Single(u => s.InFocus(u.Use.Target) && u.Use.OriginOrPackage is not null).Outcome.Reason!.Parts["place"]);
    }

    [Theory]
    [InlineData(true, "read", 4, "outcome NotAssessed at OnTheWay: OutdoorLegUnmeasured")]
    [InlineData(true, "geometry", 4, "outcome NotAssessed at OnTheWay: DoorSceneUnread")]
    [InlineData(false, "geometry", 4, "outcome Lost at OnTheWay")]
    [InlineData(true, "nothing", 4, "outcome NotAssessed at OnTheWay: DoorSceneUnread")]
    [InlineData(true, "read", 1, "outcome NotAssessed at OnTheWay: DoorFollowDepth")]
    public void Turn8_b_the_onward_walk_of_a_way_outdoors_goes_through_an_unread_rooms_known_doors_and_a_depth_stop_in_it_is_open(
        bool intoHall, string hide, int depth, string outcome)
    {
        // Turn 7 open item 2 (rulings 2 and 3, plan 13.30 (1), 13.32 (2)). The wall case of ruling 3: the guest by the hall's
        // door from outdoors at x 200, Wall across the hall at x 300, the chair in the east part. Store, a read room, has a
        // door from outdoors; its other door leads into Passage, and Passage's other door comes out in the hall's east part at
        // (900, 256), by the chair (or, without intoHall, in Inn, a room with no other door). The onward walk from Store's
        // arrival from outdoors is Store (no door used), Passage (one door), the hall (two doors).
        // - Passage read, budget 4: the walk reaches the chair's ground the guest's walk did not reach: the outdoor way.
        // - Passage's geometry unread, its records read: its known doors are followed like any other, so the walk still
        //   reaches the chair, through a room nothing stands in was read of: open, naming Passage.
        // - The same into Inn: the walk leads nowhere near the chair: the loss stays.
        // - No record of Passage read: where it connects is undecided, and the walk stops at Store's door into it: open,
        //   naming Passage (plan 13.32 (2)).
        // - Passage read, budget 1: the walk stops at the door from Passage into the hall (its second door); stopped on the
        //   way, the outdoor way is open with the stop's reason, not "not reached".
        var s = new Scene("S2t8b" + (intoHall ? "h" : "i") + hide + depth);
        using var _s = s;
        var hall = s.BuildHall();
        var m = s.F.Master;
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var store = Room(s, "Store", 256, 256);
        var passage = Room(s, "Passage", 256, 256);
        var o = m.LoadDoorOutside(store, new Vector3(8, 128, 0), Review.Facing(1, 0), new Vector3(64, 128, 0),
                                  new Vector3(6000, 3000, 0), Review.Facing(0, -1), new Vector3(6000, 2940, 0));
        var a = m.LoadDoors(store, new Vector3(248, 128, 0), Review.Facing(-1, 0), new Vector3(192, 128, 0),
                            passage, new Vector3(8, 128, 0), Review.Facing(1, 0), new Vector3(64, 128, 0));
        m.Navmesh(store, NavShape.Grid(0, 0, 256, 256, 0, 64).DoorAt(new Vector2(32, 128), o.Inside.Key).DoorAt(new Vector2(224, 128), a.Here.Key));
        var passageNav = NavShape.Grid(0, 0, 256, 256, 0, 64).DoorAt(new Vector2(32, 128), a.There.Key);
        if (intoHall)
        {
            var b = m.LoadDoors(passage, new Vector3(248, 128, 0), Review.Facing(-1, 0), new Vector3(192, 128, 0),
                                hall, new Vector3(1016, 256, 0), Review.Facing(-1, 0), new Vector3(900, 256, 0));
            Review.HallNav(s, hall, (new Vector2(992, 256), b.There));
            passageNav.DoorAt(new Vector2(224, 128), b.Here.Key);
        }
        else
        {
            var inn = Room(s, "Inn", 512, 512);
            var b = m.LoadDoors(passage, new Vector3(248, 128, 0), Review.Facing(-1, 0), new Vector3(192, 128, 0),
                                inn, new Vector3(8, 256, 0), Review.Facing(1, 0), new Vector3(64, 256, 0));
            m.Navmesh(inn, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(32, 256), b.There.Key));
            passageNav.DoorAt(new Vector2(224, 128), b.Here.Key);
        }
        m.Navmesh(passage, passageNav);
        Review.PlaceGuest(s, hall, new Vector3(200, 256, 0), chair);
        var wall = s.F.Plugin("Wall");
        s.L(wall.Wall(hall, new Vector2(300, 0), new Vector2(300, 512)), "wall");
        var rug = Review.Rug(s, hall);
        var input = s.Input(Cal.Test, [m, wall, rug], limits: AccessLimits.Default with { DoorFollowDepth = depth });
        var r = AccessWayOutdoorsNarrowedTests.Both(hide == "read" ? input : input with { Scenes = new HideScene(input.Scenes!, passage.Cell.ToString(), nothing: hide == "nothing") });
        Assert.Equal(Expected("npc", Block(Review.Guest, outcome)), Uses(s, r, Part.Outcome | Part.Codes, u => u.Use.OriginOrPackage is not null));
        if (outcome.EndsWith("DoorSceneUnread", StringComparison.Ordinal))
            Assert.Contains("Passage", r.Uses.Single(u => s.InFocus(u.Use.Target) && u.Use.OriginOrPackage is not null).Outcome.Reason!.Parts["place"]);
    }

    /// <summary>Store has two ways on through rooms whose shapes were not read: by Attic and Passage, three doors to the hall, and by Passage at once, two
    /// doors. With two doors to follow the second gets there, so the reason is the unread room and not the number of doors, whichever way is met first.</summary>
    [Fact]
    public void An_unread_room_two_ways_lead_into_is_gone_through_by_the_shorter()
    {
        var s = new Scene("S2t8d");
        using var _s = s;
        var hall = s.BuildHall();
        var m = s.F.Master;
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        FixtureRoom store = Room(s, "Store", 256, 256), attic = Room(s, "Attic", 256, 256), passage = Room(s, "Passage", 256, 256);
        var o = m.LoadDoorOutside(store, new Vector3(8, 128, 0), Review.Facing(1, 0), new Vector3(64, 128, 0), new Vector3(6000, 3000, 0), Review.Facing(0, -1), new Vector3(6000, 2940, 0));
        var up = m.LoadDoors(store, new Vector3(128, 248, 0), Review.Facing(0, -1), new Vector3(128, 192, 0), attic, new Vector3(8, 128, 0), Review.Facing(1, 0), new Vector3(64, 128, 0));
        var down = m.LoadDoors(attic, new Vector3(248, 128, 0), Review.Facing(-1, 0), new Vector3(192, 128, 0), passage, new Vector3(128, 248, 0), Review.Facing(0, -1), new Vector3(128, 192, 0));
        var straight = m.LoadDoors(store, new Vector3(248, 128, 0), Review.Facing(-1, 0), new Vector3(192, 128, 0), passage, new Vector3(8, 128, 0), Review.Facing(1, 0), new Vector3(64, 128, 0));
        var b = m.LoadDoors(passage, new Vector3(248, 128, 0), Review.Facing(-1, 0), new Vector3(192, 128, 0), hall, new Vector3(1016, 256, 0), Review.Facing(-1, 0), new Vector3(900, 256, 0));
        m.Navmesh(store, NavShape.Grid(0, 0, 256, 256, 0, 64).DoorAt(new Vector2(32, 128), o.Inside.Key).DoorAt(new Vector2(128, 224), up.Here.Key).DoorAt(new Vector2(224, 128), straight.Here.Key));
        m.Navmesh(attic, NavShape.Grid(0, 0, 256, 256, 0, 64).DoorAt(new Vector2(32, 128), up.There.Key).DoorAt(new Vector2(224, 128), down.Here.Key));
        m.Navmesh(passage, NavShape.Grid(0, 0, 256, 256, 0, 64).DoorAt(new Vector2(32, 128), straight.There.Key).DoorAt(new Vector2(128, 224), down.There.Key).DoorAt(new Vector2(224, 128), b.Here.Key));
        Review.HallNav(s, hall, (new Vector2(992, 256), b.There));
        Review.PlaceGuest(s, hall, new Vector3(200, 256, 0), chair);
        var wall = s.F.Plugin("Wall");
        s.L(wall.Wall(hall, new Vector2(300, 0), new Vector2(300, 512)), "wall");
        var input = s.Input(Cal.Test, [m, wall, Review.Rug(s, hall)], limits: AccessLimits.Default with { DoorFollowDepth = 2 });
        var r = AccessWayOutdoorsNarrowedTests.Both(input with { Scenes = new HideScene(input.Scenes!, passage.Cell.ToString(), also: attic.Cell.ToString()) });
        Assert.Equal(Expected("npc", Block(Review.Guest, "outcome NotAssessed at OnTheWay: DoorSceneUnread")), Uses(s, r, Part.Outcome | Part.Codes, u => u.Use.OriginOrPackage is not null));
    }

    [Fact]
    public void Turn8_b_a_door_into_a_closet_that_lands_off_its_navmesh_leaves_the_loss()
    {
        // Turn 7 open item 3 (point 18 (b)'s relevance): the direct door from Home to the hall is blocked by Gone, so the guest
        // has no way to the chair. Home's east door leads into Closet (256 x 256, no other door) and lands at (64, 128), where
        // Closet's navmesh leaves out x < 128. That landing is not in the hall, and no walk from Closet's ground reaches the
        // chair, so it opens nothing: the loss stays, at the guest's start, as with no closet.
        var (s, hall, home, _, homeNav, hallDoors, gone) = DirectDoorGone("S2t8c");
        using var _s = s;
        var m = s.F.Master;
        var closet = Room(s, "Closet", 256, 256);
        var c = m.LoadDoors(home, new Vector3(504, 256, 0), Review.Facing(-1, 0), new Vector3(448, 256, 0),
                            closet, new Vector3(8, 128, 0), Review.Facing(1, 0), new Vector3(64, 128, 0));
        m.Navmesh(home, homeNav.DoorAt(new Vector2(480, 256), c.Here.Key));
        m.Navmesh(closet, NavShape.Grid(0, 0, 256, 256, 0, 64, (x, _) => x < 128));
        Review.HallNav(s, hall, [.. hallDoors]);
        var rug = Review.Rug(s, hall);
        Assert.Equal(Expected("npc", Block(Review.Guest, "outcome Accessible at Completion")),
                     Review.Named(s, [m, rug], Part.Outcome | Part.Codes));
        Assert.Equal(Expected("npc", Block(Review.Guest, "outcome Lost at Start")),
                     Review.Named(s, [m, gone, rug], Part.Outcome | Part.Codes));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Ruling7_4_a_guest_on_a_navmesh_strip_too_narrow_to_stand_on_is_not_said_to_have_no_navmesh(bool pillarFarAbove)
    {
        // Turn 7 ruling 4 (plan 13.30 (3)): Home's navmesh leaves out x 128..256 except a strip 12 u wide (y 250..262), and the
        // guest stands on that strip at (192, 256); the floor is whole and nothing stands there. The strip is navmesh under the
        // guest, too narrow for a strict start, so the use is open with the reason that says so and its width, never "no
        // navmesh". A pillar 3,900 u over the guest changes nothing: it does not stand there.
        var s = new Scene(pillarFarAbove ? "S2t7r4p" : "S2t7r4");
        using var _s = s;
        var hall = s.BuildHall();
        var m = s.F.Master;
        var home = Room(s, "Home", 512, 512);
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var d = m.LoadDoors(home, new Vector3(8, 256, 0), Review.Facing(1, 0), new Vector3(64, 256, 0),
                            hall, new Vector3(1016, 128, 0), Review.Facing(-1, 0), new Vector3(960, 128, 0));
        var nav = NavShape.Grid(0, 0, 512, 512, 0, 64, (x, _) => x >= 128 && x < 256).DoorAt(new Vector2(32, 256), d.Here.Key);
        Scene.Square(nav, 128, 250, 256, 262, 0, 0);
        m.Navmesh(home, nav);
        Review.HallNav(s, hall, (new Vector2(992, 128), d.There));
        Review.PlaceGuest(s, home, new Vector3(192, 256, 0), chair);
        if (pillarFarAbove) s.L(m.Solid(home, new Vector3(192, 256, 3900), new Vector3(64, 64, 512)), "pillar");
        var rug = Review.Rug(s, hall);
        var r = AccessWayOutdoorsNarrowedTests.Both(s.Input(Cal.Test, [m, rug]));
        Assert.Equal(Expected("npc", Block(Review.Guest, "outcome NotAssessed at Start: NpcStartOnNarrowNavmesh")),
                     Uses(s, r, Part.Outcome | Part.Codes, u => u.Use.OriginOrPackage is not null));
        Assert.Equal("12", r.Uses.Single(u => s.InFocus(u.Use.Target) && u.Use.OriginOrPackage is not null).Outcome.Reason!.Parts["across"]);
    }

    [Fact]
    public void Point18_a_guest_a_mod_moves_outdoors_is_open_at_its_start_not_lost()
    {
        // Plan 13.28 (3), turn 7 ruling 5 (a): before the selection the guest stands in the hall and walks to the chair. Out, a
        // selected plugin, moves the guest's placement outdoors, where this scan does not follow it: the use is open at its
        // start with that reason, never a measured loss against the hall that worked before.
        var s = new Scene("S2p18a");
        using var _s = s;
        var hall = s.BuildHall();
        var m = s.F.Master;
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var (npc, packs) = s.F.Npc("Guest", chair);
        var guest = s.L(m.Actor(hall, npc, new Vector3(200, 256, 0)), "guest");
        s.L(packs[0], "guest task");
        var rug = Review.Rug(s, hall);
        var outPlugin = s.F.Plugin("Out");
        outPlugin.MoveActorOutside(guest, new Vector3(-700, 256, 0));
        Assert.Equal(Expected("npc", Block(Review.Guest, "outcome Accessible at Completion")),
                     Review.Named(s, [m, rug], Part.Outcome | Part.Codes));
        Assert.Equal(Expected("npc", Block(Review.Guest, "outcome NotAssessed at Start: OriginNotFollowed")),
                     Review.Named(s, [m, outPlugin, rug], Part.Outcome | Part.Codes));
    }

    [Fact]
    public void Point18_a_door_that_brings_the_guest_out_off_the_navmesh_is_an_open_way_not_lost()
    {
        // Plan 13.28 (3), turn 7 ruling 5 (b): Home's door brings the guest into the hall at (960, 128), by the chair. Trim, a
        // selected plugin, cuts the hall's navmesh back round that arrival (x 896.., y ..192) and keeps the chair's ground. The
        // door now brings an NPC out where there is no navmesh; what the game does then is the lab's question, so the way is
        // open with that reason, never a dropped arrival and a loss.
        var s = new Scene("S2p18b");
        using var _s = s;
        var hall = s.BuildHall();
        var m = s.F.Master;
        var home = Room(s, "Home", 512, 512);
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var d = m.LoadDoors(home, new Vector3(8, 256, 0), Review.Facing(1, 0), new Vector3(64, 256, 0),
                            hall, new Vector3(1016, 128, 0), Review.Facing(-1, 0), new Vector3(960, 128, 0));
        m.Navmesh(home, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(32, 256), d.Here.Key));
        Review.HallNav(s, hall, (new Vector2(992, 128), d.There));
        Review.PlaceGuest(s, home, new Vector3(256, 256, 0), chair);
        var trim = s.F.Plugin("Trim");
        trim.Navmesh(hall, s.HallNavWithDoor((x, y) => x >= 896 && y < 192));
        var rug = Review.Rug(s, hall);
        Assert.Equal(Expected("npc", Block(Review.Guest, "outcome Accessible at Completion")),
                     Review.Named(s, [m, rug], Part.Outcome | Part.Codes));
        Assert.Equal(Expected("npc", Block(Review.Guest, "outcome NotAssessed at Start: NpcDoorArrivalOffNavmesh")),
                     Review.Named(s, [m, trim, rug], Part.Outcome | Part.Codes));
    }

    [Theory]
    [InlineData(false, "outcome NotAssessed at Start: NpcStartObstructed")]
    [InlineData(true, "outcome Lost at Start")]
    public void Point21_a_covered_door_from_outdoors_stays_an_open_way_only_where_its_ground_leads_to_the_use(bool wall, string outcome)
    {
        // The guest's Home has one door, outdoors; the hall has one too, and the guest comes to its chair that way. A selected
        // plugin stands a crate where the hall's door brings an NPC in: what the game does there is open. With a wall between
        // that door and the chair as well, the door leads nowhere near the chair and opens nothing.
        var s = new Scene("S2p21" + (wall ? "w" : "o"));
        using var _s = s;
        var hall = s.BuildHall();
        var m = s.F.Master;
        var home = Room(s, "Home", 512, 512);
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        // Home's second door leads into the hall by the chair, so the use worked before; the plugin walls the guest off from that door
        var d = m.LoadDoors(home, new Vector3(8, 256, 0), Review.Facing(1, 0), new Vector3(64, 256, 0),
                            hall, new Vector3(1016, 128, 0), Review.Facing(-1, 0), new Vector3(960, 128, 0));
        var o = m.LoadDoorOutside(home, new Vector3(504, 256, 0), Review.Facing(-1, 0), new Vector3(448, 256, 0),
                                  new Vector3(5000, 3000, 0), Review.Facing(0, -1), new Vector3(5000, 2940, 0));
        m.Navmesh(home, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(32, 256), d.Here.Key).DoorAt(new Vector2(480, 256), o.Inside.Key));
        Review.HallNav(s, hall, (new Vector2(992, 128), d.There));
        Review.PlaceGuest(s, home, new Vector3(256, 256, 0), chair);
        var p = s.F.Plugin("Change");
        p.Wall(home, new Vector2(128, 0), new Vector2(128, 512));
        p.Solid(hall, new Vector3(64, 256, 0), new Vector3(64, 64, 64));
        if (wall) p.Wall(hall, new Vector2(300, 0), new Vector2(300, 512));
        Assert.Equal(Expected("npc", Block(Review.Guest, outcome)), Review.Named(s, [m, p], Part.Outcome | Part.Codes));
    }

    [Theory]
    [InlineData("solid", "NpcStartObstructed")]
    [InlineData("unread", "ShapeUnread")]
    [InlineData("narrow", "NpcStartOnNarrowNavmesh")]
    [InlineData("off", "NpcDoorArrivalOffNavmesh")]
    public void Point20_a_door_arrival_with_no_start_says_which_of_the_four_results_it_is(string what, string code)
    {
        // Point 18's rooms: Home's door brings the guest into the hall at (960, 128). A selected plugin stands a crate there, or
        // one whose model cannot be read, or leaves a sliver of navmesh there too narrow for a sample, or none.
        var s = new Scene("S2p20" + what);
        using var _s = s;
        var hall = s.BuildHall();
        var m = s.F.Master;
        var home = Room(s, "Home", 512, 512);
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var d = m.LoadDoors(home, new Vector3(8, 256, 0), Review.Facing(1, 0), new Vector3(64, 256, 0),
                            hall, new Vector3(1016, 128, 0), Review.Facing(-1, 0), new Vector3(960, 128, 0));
        m.Navmesh(home, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(32, 256), d.Here.Key));
        Review.HallNav(s, hall, (new Vector2(992, 128), d.There));
        Review.PlaceGuest(s, home, new Vector3(256, 256, 0), chair);
        var p = s.F.Plugin("Change");
        if (what == "solid") p.Solid(hall, new Vector3(960, 128, 0), new Vector3(96, 96, 128));
        else if (what == "unread") p.Place(hall, s.F.UnreadStatic("Crate", (new Vector3(-48, -48, 0), new Vector3(48, 48, 64))), new Vector3(960, 128, 0));
        else
        {
            var nav = s.HallNavWithDoor((x, y) => x >= 896 && y < 192);
            if (what == "narrow") nav.Triangles.Add((new Vector3(955, 126, 0), new Vector3(965, 126, 0), new Vector3(960, 131, 0), false));
            p.Navmesh(hall, nav);
        }
        Assert.Equal(Expected("npc", Block(Review.Guest, "outcome NotAssessed at Start: " + code)),
                     Review.Named(s, [m, p], Part.Outcome | Part.Codes));
    }

    // ---- turn 7 ruling 1 (plan 13.30 (5)): a sentence a modder reads says "navmesh", never "walking ground" -------------

    [Fact]
    public void Ruling7_1_no_reason_a_modder_reads_says_walking_ground()
    {
        foreach (var code in Enum.GetValues<NotAssessedCode>())
        {
            var (established, open) = NotAssessedReason.Templates[code];
            Assert.DoesNotContain("walking ground", established, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("walking ground", open, StringComparison.OrdinalIgnoreCase);
            if (NotAssessedReason.MeasuredStillOpen.TryGetValue(code, out var bracket))
                Assert.DoesNotContain("walking ground", bracket, StringComparison.OrdinalIgnoreCase);
            // the reading of an earlier saved reason that lacks its values
            Assert.DoesNotContain("walking ground", NotAssessedReason.FromSaved(code.ToString(), new Dictionary<string, string>()).Sentence, StringComparison.OrdinalIgnoreCase);
        }
        Assert.Equal("Guest starts at Hall with its body reaching into Cover from Cover.esp, on navmesh that is still there. " +
                     "Whether Guest then walks to chair01 depends on where the game puts an actor that starts inside an object.",
            NotAssessedReason.Of(NotAssessedCode.NpcStartObstructed, ("actor", "Guest"), ("start", "Hall"), ("object", "Cover"), ("mod", "Cover.esp"), ("target", "chair01")).Sentence);
    }

    // ---- plan 13.23 (1): a door whose far side is outdoors or cannot be read is an open way, never a silent skip --------

    /// <summary>A scene source that leaves cells' scenes unread in every setup (their far side cannot be read): by default only
    /// their geometry, so their records (the cell and its doors, with where each comes out) are still known; with
    /// <paramref name="nothing"/>, no record of them either: they are not among the cells, no arrival into or out of them is
    /// known, and a door of a read room still names them as where it leads (plan 13.32 (2)).</summary>
    sealed class HideScene(IAccessSceneSource inner, string cell, bool nothing = false, string? also = null) : IAccessSceneSource
    {
        public AccessArmBuild Build(string arm, IReadOnlyList<RepairUnit> undo) => Hide(inner.Build(arm, undo));
        public AccessArmBuild Build(string arm, IReadOnlyList<RepairUnit> undo, string baseline) => Hide(inner.Build(arm, undo, baseline));

        AccessArmBuild Hide(AccessArmBuild b)
        {
            return b.View is null ? b : b with { View = new View(b.View, [cell, .. also is null ? [] : new[] { also }], nothing) };
        }

        sealed class View(IAccessArmView v, string[] hidden, bool nothing) : IAccessArmView
        {
            public IReadOnlyList<string> Cells => nothing ? [.. v.Cells.Where(c => !hidden.Contains(c))] : v.Cells;
            public AccessScene? Scene(string cell) => hidden.Contains(cell) ? null : v.Scene(cell);
            public IReadOnlyList<AccessCandidateUse> Uses(string cell) => hidden.Contains(cell) ? [] : v.Uses(cell);
            public IReadOnlyList<AccessArrival> Arrivals(string cell) =>
                !nothing ? v.Arrivals(cell) : hidden.Contains(cell) ? [] : [.. v.Arrivals(cell).Where(a => a.FromCell is null || !hidden.Contains(a.FromCell))];
            public string? CellOf(Mutagen.Bethesda.Plugins.FormKey reference) => v.CellOf(reference);
            public AccessAtLoad? AtLoad(Mutagen.Bethesda.Plugins.FormKey reference) => v.AtLoad(reference);
            public AccessUnreadSwitch? SwitchUnread(Mutagen.Bethesda.Plugins.FormKey reference) => v.SwitchUnread(reference);
            public IReadOnlyList<AccessSwitchNotRead>? SwitchesNotRead => v.SwitchesNotRead;
            public IReadOnlyList<string>? RoomsBeyond(string cell) => nothing && hidden.Contains(cell) ? ["beyond " + cell] : v.RoomsBeyond(cell);
            public string Name(Mutagen.Bethesda.Plugins.FormKey reference) => v.Name(reference);
            public string Place(string cell) => v.Place(cell);
        }
    }

    /// <summary>Home holds the guest; before the selection its west door leads straight into the hall by the chair, and Gone,
    /// a selected plugin, stands a block over that door.</summary>
    static (Scene S, FixtureRoom Hall, FixtureRoom Home, FixtureRef Chair, NavShape HomeNav, List<(Vector2, FixtureRef)> HallDoors, FixturePlugin Gone)
        DirectDoorGone(string prefix, bool block = true)
    {
        var s = new Scene(prefix);
        var hall = s.BuildHall();
        var m = s.F.Master;
        var home = Room(s, "Home", 512, 512);
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var direct = m.LoadDoors(home, new Vector3(8, 256, 0), Review.Facing(1, 0), new Vector3(64, 256, 0),
                                 hall, new Vector3(1016, 128, 0), Review.Facing(-1, 0), new Vector3(960, 128, 0));
        Review.PlaceGuest(s, home, new Vector3(256, 256, 0), chair);
        var gone = s.F.Plugin("Gone");
        if (block) s.L(gone.Solid(home, new Vector3(40, 256, 0), new Vector3(80, 160, 256)), "block");
        return (s, hall, home, chair, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(32, 256), direct.Here.Key),
                [(new Vector2(992, 128), direct.There)], gone);
    }

    /// <summary>The block over Home's door made the loss, and a fix takes it out. It is called gone only by a scan that read Home and did not find it there, and the guest's use is a thing apart: where an object of
    /// no known size stands by the chair the block is gone and the use not measured. A scan that could not read Home, one that knows no room for the block (its mod places it no longer) and one that
    /// does not hold the use any more, because the chair went too, say so. Deleted, switched off and not known to be switched on are three things: the first two are measured, the third clears nothing, whether the
    /// scene leaves the block out (its enable parent, which no plugin places, is taken as on, and the block is the opposite of it) or keeps it: the use is not assessed either way.</summary>
    [Theory]
    [InlineData("read", "Cleared, WorksAgain", null)]
    [InlineData("read, a lump by the chair", "Cleared, NotMeasured", "The object it had placed is no longer there.")]
    [InlineData("home not read", "NotMeasured, NotMeasured", "Whether the object it had placed is gone was not looked up: S2goneHome could not be read.")]
    [InlineData("not placed, a lump by the chair", "NotMeasured, NotMeasured", "Whether the object it had placed is gone was not looked up: no room is known for it in this scan.")]
    [InlineData("switched off, a lump by the chair", "Cleared, NotMeasured", "The object it had placed is switched off when the room loads.")]
    [InlineData("switch not read, a lump by the chair", "NotMeasured, NotMeasured", "Whether {block} is there when the room loads is not known: it is switched on and off by 00DEAD:S2goneMaster.esm (opposite of parent), which is placed by no plugin of this load order.")]
    [InlineData("switch not read", "NotMeasured, NotMeasured", "Whether {block} is there when the room loads is not known: it is switched on and off by 00DEAD:S2goneMaster.esm (opposite of parent), which is placed by no plugin of this load order.")]
    [InlineData("switch not read, kept in the scene", "NotMeasured, NotMeasured", "Whether {block} is there when the room loads is not known: it is switched on and off by 00DEAD:S2goneMaster.esm, which is placed by no plugin of this load order.")]
    [InlineData("chair gone too", "NotMeasured, NotMeasured", null)]
    public void A_cause_is_gone_only_where_this_scan_read_its_room_and_did_not_find_it(string what, string said, string? cause)
    {
        (Scene S, FixtureRoom Home, FixtureRef Chair, FixturePlugin[] First, FixturePlugin[] Then, Mutagen.Bethesda.Plugins.FormKey Block) Make(bool block, bool changed)
        {
            var (s, hall, home, chair, homeNav, hallDoors, gone) = DirectDoorGone("S2gone", block);
            var m = s.F.Master;
            m.Navmesh(home, homeNav); Review.HallNav(s, hall, [.. hallDoors]);
            var key = gone.Cell(home).Temporary.Concat(gone.Cell(home).Persistent).SingleOrDefault()?.FormKey ?? default;
            var fix = s.F.Plugin("Fix", [m, gone]);
            var placed = gone.Cell(home).Temporary.Concat(gone.Cell(home).Persistent).OfType<Mutagen.Bethesda.Skyrim.PlacedObject>().SingleOrDefault();
            if (changed && what.StartsWith("switched off", StringComparison.Ordinal)) placed!.SkyrimMajorRecordFlags |= Mutagen.Bethesda.Skyrim.SkyrimMajorRecord.SkyrimMajorRecordFlag.InitiallyDisabled;
            else if (changed && what.StartsWith("switch not read", StringComparison.Ordinal))
            {
                placed!.EnableParent = new Mutagen.Bethesda.Skyrim.EnableParent { Flags = what.EndsWith("kept in the scene", StringComparison.Ordinal) ? 0 : Mutagen.Bethesda.Skyrim.EnableParent.Flag.SetEnableStateToOppositeOfParent };
                placed.EnableParent.Reference.SetTo(new Mutagen.Bethesda.Plugins.FormKey(m.Key, 0xDEAD));
            }
            else if (block) fix.Remove(new FixtureRef(key, default, home, Vector3.Zero, 0));
            if (what == "chair gone too") fix.Remove(chair);
            if (what.EndsWith("a lump by the chair", StringComparison.Ordinal)) fix.Place(hall, s.F.UnreadStatic("Lump", null), chair.Position + new Vector3(0, -60, 0));
            s.NotSelected.Add(fix);   // a fix beside the mod evaluated: the two scans can be compared
            return (s, home, chair, [m, gone], [m, gone, fix], key);
        }
        var first = Make(block: true, changed: false); using var _a = first.S;
        bool unplaced = what.StartsWith("not placed", StringComparison.Ordinal), switched = what.StartsWith("switch", StringComparison.Ordinal);
        var then = unplaced || switched ? Make(block: !unplaced, changed: true) : first; using var _b = then.S;
        Assert.Equal(first.Chair.Key, then.Chair.Key);
        var before = NpcAccessCheck.Run(first.S.Input(Cal.Test, first.First));
        var was = before.Uses.Single(u => u.Use.Target == first.Chair.Key.ToString() && u.Outcome.Kind == AccessOutcomeKind.Lost);
        Assert.Equal(first.Block.ToString(), Assert.Single(Assert.Single(was.Repairs, r => r.Strength == RepairStrength.Proved).Units).FormKey);
        var input = then.S.Input(Cal.Test, then.Then, baseResult: before);
        if (what == "home not read") input = input with { Scenes = new HideScene(input.Scenes!, then.Home.Cell.ToString()) };
        var after = NpcAccessCheck.Run(input);
        Assert.Null(AccessConfigurationIdentity.RefuseComparison(before.Configuration!, after.Configuration!));
        var status = after.BaseAnswers.Single(a => a.Use.Equals(was.Use)).Status!; var now = after.Uses.SingleOrDefault(u => u.Use.Equals(was.Use));
        Assert.Equal(what != "chair gone too", now is not null);
        Assert.Equal(said, $"{status.Cause}, {status.Use}");
        Assert.Equal(now is null ? AccessRecheck.UseMissing : now.Outcome.Kind == AccessOutcomeKind.Lost ? "it now stops at " + now.Outcome.Step : now.Outcome.Reason?.Sentence, status.UseWhy);
        if (cause is null) Assert.Null(status.CauseWhy); else Assert.EndsWith(cause.Replace("{block}", input.Scenes!.Build(AccessArms.Combined, []).View!.Name(first.Block)), status.CauseWhy);
    }

    [Fact]
    public void Point1_a_way_that_continues_outdoors_is_open_not_lost()
    {
        // Home's east door leads outdoors, and the hall's own door from outdoors arrives by its west wall, so the guest may walk
        // round outside into the hall; the outdoor leg is not built yet (plan 13.9), so the use is open with that reason.
        var (s, hall, home, _, homeNav, hallDoors, gone) = DirectDoorGone("S2r1d");
        using var _s = s;
        var m = s.F.Master;
        var o = m.LoadDoorOutside(home, new Vector3(504, 256, 0), Review.Facing(-1, 0), new Vector3(448, 256, 0),
                                  new Vector3(3000, 3000, 0), Review.Facing(0, -1), new Vector3(3000, 2940, 0));
        m.Navmesh(home, homeNav.DoorAt(new Vector2(480, 256), o.Inside.Key));
        Review.HallNav(s, hall, [.. hallDoors]);
        var rug = Review.Rug(s, hall);
        Assert.Equal(Expected("npc", Block(Review.Guest, "outcome NotAssessed at Start: OutdoorLegUnmeasured")),
                     Review.Named(s, [m, gone, rug], Part.Outcome | Part.Codes));
    }

    [Fact]
    public void Point1_a_way_through_a_room_that_cannot_be_read_is_open_not_lost()
    {
        // Home's east door leads into Passage, whose far door leads into the hall by the chair; Passage's scene cannot be read.
        var (s, hall, home, _, homeNav, hallDoors, gone) = DirectDoorGone("S2r1e");
        using var _s = s;
        var m = s.F.Master;
        var passage = Room(s, "Passage", 256, 256);
        var a = m.LoadDoors(home, new Vector3(504, 256, 0), Review.Facing(-1, 0), new Vector3(448, 256, 0),
                            passage, new Vector3(8, 128, 0), Review.Facing(1, 0), new Vector3(64, 128, 0));
        var b = m.LoadDoors(passage, new Vector3(248, 128, 0), Review.Facing(-1, 0), new Vector3(192, 128, 0),
                            hall, new Vector3(1016, 256, 0), Review.Facing(-1, 0), new Vector3(960, 256, 0));
        m.Navmesh(home, homeNav.DoorAt(new Vector2(480, 256), a.Here.Key));
        m.Navmesh(passage, NavShape.Grid(0, 0, 256, 256, 0, 64).DoorAt(new Vector2(32, 128), a.There.Key).DoorAt(new Vector2(224, 128), b.Here.Key));
        Review.HallNav(s, hall, [.. hallDoors, (new Vector2(992, 256), b.There)]);
        var rug = Review.Rug(s, hall);
        var input = s.Input(Cal.Test, [m, gone, rug]);
        var r = AccessWayOutdoorsNarrowedTests.Both(input with { Scenes = new HideScene(input.Scenes!, passage.Cell.ToString()) });
        Assert.Equal(Expected("npc", Block(Review.Guest, "outcome NotAssessed at Start: DoorSceneUnread")),
                     Uses(s, r, Part.Outcome | Part.Codes, u => u.Use.OriginOrPackage is not null));
    }
}
