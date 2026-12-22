using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;
using static SkyWright.Engine.Tests.Access.Acceptance.Say;
using Step = SkyWright.Engine.AccessStep;
using Code = SkyWright.Engine.NotAssessedCode;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Plan section 5, cases 6 and 7.
//
// The divided hall: the master stands a partition across the hall at x 544 (16 u thick) from y 128 to y 384, leaving a
// south opening (y 0..128) and a north opening (y 384..512); its navmesh leaves out the partition's squares. The door is
// west, one chair east at (960, 440). Blockers are full-height boxes 32 x 128 x 256 standing in an opening.

static class DividedHall
{
    public static bool UnderPartition(float x, float y) => x > 512 && x < 576 && y > 128 && y < 384;

    public static (Scene S, FixtureRoom Hall, FixtureRef Chair) Build(string prefix, string? masterName = null)
    {
        var s = new Scene(prefix, masterName);
        var hall = s.BuildHall(omitNav: UnderPartition);
        s.L(s.F.Master.Wall(hall, new Vector2(544, 128), new Vector2(544, 384)), "partition");
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        return (s, hall, chair);
    }

    public static FixtureRef North(Scene s, FixturePlugin p, FixtureRoom hall, string label, float x = 544) =>
        s.L(p.Solid(hall, new Vector3(x, 448, 0), new Vector3(32, 128, 256)), label);

    public static FixtureRef South(Scene s, FixturePlugin p, FixtureRoom hall, string label, float x = 544) =>
        s.L(p.Solid(hall, new Vector3(x, 64, 0), new Vector3(32, 128, 256)), label);
}

public class AccessCase6AlternativesTests
{
    [Theory]
    [InlineData(Cal.Test)]
    [InlineData(Cal.BeforePlayerLab)]
    public void Two_blockers_that_each_alone_leave_a_way_are_one_joint_warning_and_an_unrelated_navmesh_edit_is_named_nowhere(Cal cal)
    {
        var (s, hall, _) = DividedHall.Build("Ac6");
        using var _s = s;
        var north = s.F.Plugin("North"); DividedHall.North(s, north, hall, "north box");
        var south = s.F.Plugin("South"); DividedHall.South(s, south, hall, "south box");
        var edit = s.F.Plugin("NavEdit");
        // an unrelated edit: the south-west corner square's triangles flagged deleted, far from every way to the chair
        edit.Navmesh(hall, s.HallNavWithDoor(DividedHall.UnderPartition).Delete((x, y) => x < 64 && y < 64));
        var run = s.Run(cal, [s.F.Master, north, south, edit]);
        if (cal == Cal.Test)
            s.Check(new Expect().Warnings(1)
                     .Finding($"finding Alternatives [north box by {north.FileName} | south box by {south.FileName}] npc 1 player 1")
                     .Npc(1, (1, Lost(Step.WalkingGroundAtUsePoint)))
                     .Player(1, (1, Lost(Step.StanceReached)))
                     .Totals(1, 2, 1, 1), run);
        else
            s.Check(new Expect().Warnings(0)
                     .Npc(1, (1, NACode(Step.WalkingGroundAtUsePoint, Code.NpcWallUnmeasured)))
                     .Player(1, (1, NACode(Step.StanceReached, Code.JumpLimitsUnmeasured))), run, Show.Warnings | Show.Uses | Show.CodesOnly);
    }

    [Fact]
    public void A_base_game_target_blocked_by_two_mods_is_still_a_clash()
    {
        var (s, hall, _) = DividedHall.Build("Ac6b", masterName: "Skyrim");
        using var _s = s;
        var north = s.F.Plugin("North"); DividedHall.North(s, north, hall, "north box");
        var south = s.F.Plugin("South"); DividedHall.South(s, south, hall, "south box");
        var run = s.Run(Cal.Test, [s.F.Master, north, south]);
        s.Check(new Expect().Warnings(1)
                 .Finding($"finding Alternatives [north box by {north.FileName} | south box by {south.FileName}] npc 1 player 1")
                 .Totals(1, 2, 1, 1), run, Show.Warnings | Show.Totals);
    }

    /// <summary>The scene of 6c: the divided hall, a plugin closing the north opening, and a plugin closing the south opening
    /// with two boxes one behind the other (each alone closes it), so only undoing both reopens it.</summary>
    internal static (Scene S, FixtureRoom Hall, FixturePlugin North, FixturePlugin South) BuildTwoPieces()
    {
        var (s, hall, _) = DividedHall.Build("Ac6c");
        var north = s.F.Plugin("North"); DividedHall.North(s, north, hall, "north box");
        var south = s.F.Plugin("South"); DividedHall.South(s, south, hall, "south box 1", 528); DividedHall.South(s, south, hall, "south box 2", 560);
        return (s, hall, north, south);
    }

    [Fact]
    public void One_route_needing_two_pieces_keeps_both_alternatives()
    {
        var (s, _, north, south) = BuildTwoPieces();
        using var _s = s;
        var run = s.Run(Cal.Test, [s.F.Master, north, south]);
        s.Check(new Expect()
                 .Npc(1, (1, Lost(Step.WalkingGroundAtUsePoint) + "; repairs: [north box] Proved or [south box 1 + south box 2] Proved; needed: none")),
                run, Show.NpcUses | Show.Repairs);
    }

    [Fact]
    public void A_third_alternative_keeps_the_earlier_rows_and_their_decisions()
    {
        // The middle of the partition is a separate master piece (y 224..288). Opener removes the piece (a new middle
        // opening); Mid blocks it again. Run 1 (North, South) has two alternatives; run 2 adds
        // Opener and Mid, making a third. Every row of run 1 keeps its identity in run 2.
        var s = new Scene("Ac6d");
        using var _s = s;
        var hall = s.BuildHall(omitNav: (x, y) => x > 512 && x < 576 && y > 128 && y < 384 && !(y > 224 && y < 288));
        s.F.Master.Wall(hall, new Vector2(544, 128), new Vector2(544, 224));
        var piece = s.L(s.F.Master.Wall(hall, new Vector2(544, 224), new Vector2(544, 288)), "middle piece");
        s.F.Master.Wall(hall, new Vector2(544, 288), new Vector2(544, 384));
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var north = s.F.Plugin("North"); DividedHall.North(s, north, hall, "north box");
        var south = s.F.Plugin("South"); DividedHall.South(s, south, hall, "south box");
        var opener = s.F.Plugin("Opener"); opener.Remove(piece);
        var mid = s.F.Plugin("Mid", s.F.Master, opener); s.L(mid.Solid(hall, new Vector3(544, 256, 0), new Vector3(32, 64, 256)), "middle box");
        var one = s.Run(Cal.Test, [s.F.Master, north, south]);
        var two = s.Run(Cal.Test, [s.F.Master, north, south, opener, mid]);
        string Rows(params string[] causes) => string.Concat(causes.SelectMany(c => new[]
            { $"row NPC-ACCESS|sit|chair01|npcs-in-room|-|{c}\n", $"row PLAYER-ACCESS|sit|chair01|player|-|{c}\n" }).Order(StringComparer.Ordinal));
        Assert.Equal("run 1\n" + Rows("north box", "south box") +
                     "run 2\nwarnings: 1\n" +
                     $"finding Alternatives [middle box by {mid.FileName} | north box by {north.FileName} | south box by {south.FileName}] npc 1 player 1\n" +
                     Rows("middle box", "north box", "south box"),
                     "run 1\n" + s.Render(one, Show.Rows) + "run 2\n" + s.Render(two, Show.Warnings | Show.Rows));
    }

    [Fact]
    public void A_bridge_added_and_then_blocked_does_not_make_the_first_closing_needed()
    {
        // The old way is the south opening (the master's partition runs from y 128 to 512 in two pieces). Close blocks the
        // south opening. Bridge removes the master's northern piece (y 384..512), opening a new way, lays a floor slab on it
        // and adds its navmesh; Block blocks the new way. Undoing Close or undoing Block each reopens a way; undoing Bridge's
        // floor removes a floor, and undoing its removal puts the piece back: neither helps. Close is not needed.
        var s = new Scene("Ac6e");
        using var _s = s;
        var hall = s.BuildHall(omitNav: (x, y) => x > 512 && x < 576 && y > 128);
        s.F.Master.Wall(hall, new Vector2(544, 128), new Vector2(544, 384));
        var north = s.L(s.F.Master.Wall(hall, new Vector2(544, 384), new Vector2(544, 512)), "north piece");
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var close = s.F.Plugin("Close"); DividedHall.South(s, close, hall, "closing box");
        var bridge = s.F.Plugin("Bridge"); bridge.Remove(north);
        s.L(bridge.Floor(hall, 512, 384, 576, 512, 2, 8), "bridge floor");
        bridge.Navmesh(hall, s.HallNavWithDoor((x, y) => x > 512 && x < 576 && y > 128 && y < 384));
        var block = s.F.Plugin("Block", s.F.Master, bridge); DividedHall.North(s, block, hall, "blocking box");
        var run = s.Run(Cal.Test, [s.F.Master, close, bridge, block]);
        s.Check(new Expect().Warnings(1)
                 .Finding($"finding Alternatives [blocking box by {block.FileName} | closing box by {close.FileName}] npc 1 player 1")
                 .Npc(1, (1, Lost(Step.WalkingGroundAtUsePoint) + "; repairs: [blocking box] Proved or [closing box] Proved; needed: none"))
                 .Player(1, (1, Lost(Step.StanceReached) + "; repairs: [blocking box] Proved or [closing box] Proved; needed: none")),
                run, Show.Warnings | Show.Uses | Show.Repairs);
    }
}

public class AccessCase7UnassessedAndRecheckTests
{
    [Theory]
    [InlineData(Cal.Test)]
    [InlineData(Cal.Shipped)]
    public void An_unread_shape_on_the_only_route_is_named_per_use(Cal cal)
    {
        // The south opening is closed by the master; Rock puts a static whose model cannot be read in the north opening.
        var (s, hall, chair) = DividedHall.Build("Ac7a");
        using var _s = s;
        DividedHall.South(s, s.F.Master, hall, "master box");
        var rock = s.F.Plugin("Rock");
        var r = s.L(rock.Place(hall, s.F.UnreadStatic("Rock", (new Vector3(-16, -64, 0), new Vector3(16, 64, 256))), new Vector3(544, 448, 0)), "rock");
        var run = s.Run(cal, [s.F.Master, rock]);
        s.Check(new Expect().Warnings(0)
                 .Npc(1, (1, NA(Step.WalkingGroundAtUsePoint, Code.ShapeUnread, ("object", s.Name(r)), ("file", "ac7a\\unread_rock.nif"), ("why", NotAssessedReason.WhyNoFile), ("target", s.Name(chair)))))
                 .Player(1, (1, NA(Step.StanceReached, Code.ShapeUnread, ("object", s.Name(r)), ("file", "ac7a\\unread_rock.nif"), ("why", NotAssessedReason.WhyNoFile), ("target", s.Name(chair))))),
                run, Show.Warnings | Show.Uses);
    }

    [Fact]
    public void A_search_stopped_by_its_limit_says_where_and_keeps_the_cause_unknown()
    {
        var (s, hall, chair) = DividedHall.Build("Ac7b");
        using var _s = s;
        var north = s.F.Plugin("North"); DividedHall.North(s, north, hall, "north box");
        var south = s.F.Plugin("South"); DividedHall.South(s, south, hall, "south box");
        // the first search may measure one undo set and its own continuation two: two of the four sets of the two boxes
        var run = s.Run(Cal.Test, [s.F.Master, north, south], limits: AccessLimits.Default with { MeasurementsPerCell = 1, ContinuedMeasurementsPerCell = 2 });
        string stop = NotAssessedReason.Of(Code.BlameSearchLimit, ("place", hall.EditorId), ("tried", "2"), ("changes", "2"), ("target", s.Name(chair))).Sentence;
        s.Check(new Expect()
                 .Npc(1, (1, Lost(Step.WalkingGroundAtUsePoint) + $"; repairs: none; needed: none; search stopped: \"{stop}\""))
                 .Row("NPC-ACCESS|sit|chair01|npcs-in-room|-|unknown")
                 .Row("PLAYER-ACCESS|sit|chair01|player|-|unknown"), run, Show.NpcUses | Show.Repairs | Show.Rows);
    }

    [Fact]
    public void A_reopened_distance_only_result_is_labelled_distance_evidence_and_not_rechecked()
    {
        var label = AccessOlderResults.Label("STRANDED");
        Assert.Equal("distance evidence only: True; rechecked by access: False; says what it measured and what is open: True",
                     $"distance evidence only: {label.DistanceEvidenceOnly}; rechecked by access: {label.RecheckedByAccess}; " +
                     $"says what it measured and what is open: {label.Words == AccessSentences.OlderDistanceOnly.Text}");
    }

    [Fact]
    public void A_recheck_keeps_measured_clear_still_lost_and_could_not_assess_apart()
    {
        // Three chairs in three alcoves along the north wall, each alcove closed by its own plugin's box. Fix removes box A,
        // leaves box B, and replaces box C by a crate whose model cannot be read, in the same alcove mouth.
        var s = new Scene("Ac7d");
        using var _s = s;
        var hall = s.BuildHall();
        var m = s.F.Master;
        foreach (var x in new[] { 576f, 704, 832, 960 }) m.Wall(hall, new Vector2(x, 512), new Vector2(x, 384));
        var chairs = new[] { 640f, 768, 896 }.Select((x, i) => s.L(m.Place(hall, s.F.Chair(), new Vector3(x, 470, 0), MathF.PI), $"chair{(char)('A' + i)}")).ToArray();
        s.Focus(chairs);
        var plugins = new List<FixturePlugin>();
        var boxes = new List<FixtureRef>();
        for (int i = 0; i < 3; i++)
        {
            var p = s.F.Plugin("Box" + (char)('A' + i));
            boxes.Add(s.L(p.Solid(hall, new Vector3(chairs[i].Position.X, 392, 0), new Vector3(128, 16, 256)), "box" + (char)('A' + i)));
            plugins.Add(p);
        }
        var fix = s.F.Plugin("Fix", [s.F.Master, .. plugins]);
        fix.Remove(boxes[0]);
        fix.Remove(boxes[2]);
        s.L(fix.Place(hall, s.F.UnreadStatic("Crate", (new Vector3(-64, -8, 0), new Vector3(64, 8, 256))), new Vector3(896, 392, 0)), "crate");
        var before = s.Run(Cal.Test, [s.F.Master, .. plugins]);
        var after = s.Input(Cal.Test, [s.F.Master, .. plugins, fix]);
        var rec = AccessRecheck.Of(before.Join, NpcAccessCheck.Run(after), PlayerAccessCheck.Run(after));
        Assert.Equal("rows: 6\n" +
                     "  NPC-ACCESS|sit|chairA|npcs-in-room|-|boxA: cause Cleared, use WorksAgain\n" +
                     "  NPC-ACCESS|sit|chairB|npcs-in-room|-|boxB: cause StillBlocks, use StillOutOfReach\n" +
                     "  NPC-ACCESS|sit|chairC|npcs-in-room|-|boxC: cause Cleared, use NotMeasured\n" +
                     "  PLAYER-ACCESS|sit|chairA|player|-|boxA: cause Cleared, use WorksAgain\n" +
                     "  PLAYER-ACCESS|sit|chairB|player|-|boxB: cause StillBlocks, use StillOutOfReach\n" +
                     "  PLAYER-ACCESS|sit|chairC|player|-|boxC: cause Cleared, use NotMeasured\n" +
                     $"warning [boxA by {plugins[0].FileName}]: cleared, 2 work again, 0 still out, 0 not measured\n" +
                     $"warning [boxB by {plugins[1].FileName}]: not cleared, 0 work again, 2 still out, 0 not measured\n" +
                     $"warning [boxC by {plugins[2].FileName}]: cleared, 0 work again, 0 still out, 2 not measured\n",
                     s.RenderRecheck(before, rec, byIdentity: true));
    }
}
