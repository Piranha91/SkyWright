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
    public void Two_blockers_that_each_alone_leave_a_way_are_one_joint_warning_and_an_unrelated_navmesh_edit_is_named_nowhere(Cal cal) =>
        Two_blockers_that_each_alone_leave_a_way_are_one_joint_warning_and_an_unrelated_navmesh_edit_is_named_nowhere_in(Half.Npc, cal);

    [Theory(Skip = PlayerDeferred.Why)]
    [InlineData(Cal.Test)]
    [InlineData(Cal.BeforePlayerLab)]
    public void Two_blockers_that_each_alone_leave_a_way_are_one_joint_warning_and_an_unrelated_navmesh_edit_is_named_nowhere_player_half(Cal cal) =>
        Two_blockers_that_each_alone_leave_a_way_are_one_joint_warning_and_an_unrelated_navmesh_edit_is_named_nowhere_in(Half.Both, cal);

    static void Two_blockers_that_each_alone_leave_a_way_are_one_joint_warning_and_an_unrelated_navmesh_edit_is_named_nowhere_in(Half half, Cal cal)
    {
        var (s, hall, _) = DividedHall.Build("Ac6");
        using var _s = s;
        var north = s.F.Plugin("North"); DividedHall.North(s, north, hall, "north box");
        var south = s.F.Plugin("South"); DividedHall.South(s, south, hall, "south box");
        var edit = s.F.Plugin("NavEdit");
        // an unrelated edit: the south-west corner square's triangles flagged deleted, far from every way to the chair
        edit.Navmesh(hall, s.HallNavWithDoor(DividedHall.UnderPartition).Delete((x, y) => x < 64 && y < 64));
        var run = s.Run(half, cal, [s.F.Master, north, south, edit]);
        if (cal == Cal.Test)
            s.Check(half, new Expect().Warnings(1)
                     .Finding($"finding Alternatives [north box by {north.FileName}] or likely [south box by {south.FileName}] npc 1 player 1")   // after output (turn 20): with the south box alone gone the north box stands on a short way
                     .Npc(1, (1, Lost(Step.OnTheWay)))
                     .Player(1, (1, Lost(Step.StanceReached)))
                     .Totals(1, 2, 1, 1), run);
        else
            s.Check(half, new Expect().Warnings(0)
                     .Npc(1, (1, NACode(Step.WalkingGroundAtUsePoint, Code.NpcWallUnmeasured)))
                     .Player(1, (1, NACode(Step.StanceReached, Code.JumpLimitsUnmeasured))), run, Show.Warnings | Show.Uses | Show.CodesOnly);
    }

    [Fact]
    public void A_base_game_target_blocked_by_two_mods_is_still_a_clash() =>
        A_base_game_target_blocked_by_two_mods_is_still_a_clash_in(Half.Npc);

    [Fact(Skip = PlayerDeferred.Why)]
    public void A_base_game_target_blocked_by_two_mods_is_still_a_clash_player_half() =>
        A_base_game_target_blocked_by_two_mods_is_still_a_clash_in(Half.Both);

    static void A_base_game_target_blocked_by_two_mods_is_still_a_clash_in(Half half)
    {
        var (s, hall, _) = DividedHall.Build("Ac6b", masterName: "Skyrim");
        using var _s = s;
        var north = s.F.Plugin("North"); DividedHall.North(s, north, hall, "north box");
        var south = s.F.Plugin("South"); DividedHall.South(s, south, hall, "south box");
        var run = s.Run(half, Cal.Test, [s.F.Master, north, south]);
        // after output (turn 20): the south box is an alternative that is likely and not proved, because the north box then still stands on a short way
        var use = run.Npc!.Uses.Single(u => s.Sub(u.Use.Target) == "chair01");
        Assert.Equal("north box Proved, south box Likely NpcWayRoundUnmeasured", string.Join(", ", use.Repairs.Select(r => $"{s.Sub(r.Combination)} {r.Strength} {r.Unknown?.Code}".Trim()).Order(StringComparer.Ordinal)));
        s.Check(half, new Expect().Warnings(1)
                 .Finding($"finding Alternatives [north box by {north.FileName}] or likely [south box by {south.FileName}] npc 1 player 1")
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
        // after output (turn 20): with the south boxes alone undone the north box still stands on a short way, so that alternative is likely and not proved
        s.Check(new Expect()
                 .Npc(1, (1, Lost(Step.OnTheWay) + "; repairs: [north box] Proved or [south box 1 + south box 2] Likely; needed: none")),
                run, Show.NpcUses | Show.Repairs);
    }

    [Fact]
    public void A_third_alternative_keeps_the_earlier_rows_and_their_decisions() =>
        A_third_alternative_keeps_the_earlier_rows_and_their_decisions_in(Half.Npc);

    [Fact(Skip = PlayerDeferred.Why)]
    public void A_third_alternative_keeps_the_earlier_rows_and_their_decisions_player_half() =>
        A_third_alternative_keeps_the_earlier_rows_and_their_decisions_in(Half.Both);

    static void A_third_alternative_keeps_the_earlier_rows_and_their_decisions_in(Half half)
    {
        // The middle of the partition is a separate master piece (y 224..288). Opener removes the piece (a new middle
        // opening); Mid blocks it again. Run 1 (North, South) has two alternatives; run 2 adds
        // Opener and Mid, making a third. Every row of run 1 keeps its identity in run 2. This checks the rows' identities, which a
        // saved decision is kept under; that the earlier decisions stand while the warning reopens for its new member is the
        // app's AccessDecisionTests (A_warning_is_decided_only_when_every_member_is_and_a_new_member_reopens_it_by_name).
        var s = new Scene("Ac6d");
        using var _s = s;
        var hall = s.BuildHall(omitNav: (x, y) => x > 512 && x < 576 && y > 128 && y < 384 && !(y >= 224 && y <= 288));   // the two navmesh cells that meet at y 256 are centred on 224 and 288
        s.F.Master.Wall(hall, new Vector2(544, 128), new Vector2(544, 224));
        var piece = s.L(s.F.Master.Wall(hall, new Vector2(544, 224), new Vector2(544, 288)), "middle piece");
        s.F.Master.Wall(hall, new Vector2(544, 288), new Vector2(544, 384));
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var north = s.F.Plugin("North"); DividedHall.North(s, north, hall, "north box");
        var south = s.F.Plugin("South"); DividedHall.South(s, south, hall, "south box");
        var opener = s.F.Plugin("Opener"); opener.Remove(piece);
        var mid = s.F.Plugin("Mid", s.F.Master, opener); s.L(mid.Solid(hall, new Vector3(544, 256, 0), new Vector3(32, 64, 256)), "middle box");
        var one = s.Run(half, Cal.Test, [s.F.Master, north, south]);
        var two = s.Run(half, Cal.Test, [s.F.Master, north, south, opener, mid]);
        string Rows(params string[] causes) => string.Concat(causes.SelectMany(c => new[]
            { $"row NPC-ACCESS|sit|chair01|npcs-in-room|-|{c}\n", $"row PLAYER-ACCESS|sit|chair01|player|-|{c}\n" })
            .Where(row => half == Half.Both || row.StartsWith("row NPC-ACCESS|", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
        Assert.Equal("run 1\n" + Rows("north box", "south box") +
                     "run 2\nwarnings: 1\n" +
                     // after output (turn 20): with any one of the three gone another still stands on a short way; with the middle and the north one gone the south one stands on none, so these two together are proved
                     $"finding Alternatives [middle box by {mid.FileName} | north box by {north.FileName}] or likely [middle box by {mid.FileName} | north box by {north.FileName} | south box by {south.FileName}] npc 1 player {(half == Half.Both ? 1 : 0)}\n" +
                     Rows("middle box", "north box", "south box"),
                     "run 1\n" + s.Render(one, Show.Rows) + "run 2\n" + s.Render(two, Show.Warnings | Show.Rows));
    }

    [Fact]
    public void A_bridge_added_and_then_blocked_does_not_make_the_first_closing_needed() =>
        A_bridge_added_and_then_blocked_does_not_make_the_first_closing_needed_in(Half.Npc);

    [Fact(Skip = PlayerDeferred.Why)]
    public void A_bridge_added_and_then_blocked_does_not_make_the_first_closing_needed_player_half() =>
        A_bridge_added_and_then_blocked_does_not_make_the_first_closing_needed_in(Half.Both);

    static void A_bridge_added_and_then_blocked_does_not_make_the_first_closing_needed_in(Half half)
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
        var run = s.Run(half, Cal.Test, [s.F.Master, close, bridge, block]);
        s.Check(half, new Expect().Warnings(1)
                 .Finding($"finding Alternatives [blocking box by {block.FileName}] or likely [closing box by {close.FileName}] npc 1 player 1")   // after output (turn 20): with the closing box alone gone the blocking box stands on a short way
                 .Npc(1, (1, Lost(Step.OnTheWay) + "; repairs: [blocking box] Proved or [closing box] Likely; needed: none"))
                 .Player(1, (1, Lost(Step.StanceReached) + "; repairs: [blocking box] Proved or [closing box] Proved; needed: none")),
                run, Show.Warnings | Show.Uses | Show.Repairs);
        // why the closing box is only likely: with it alone gone the blocking box stands on a short way, and whether NPCs walk round it is not measured
        Assert.Equal(NotAssessedCode.NpcWayRoundUnmeasured, run.Npc!.Uses.Single(u => s.InFocus(u.Use.Target)).Repairs.Single(x => x.Strength == RepairStrength.Likely).Unknown?.Code);
    }
}

public class AccessCase7UnassessedAndRecheckTests
{
    [Theory]
    [InlineData(Cal.Test)]
    [InlineData(Cal.Shipped)]
    public void An_unread_shape_on_the_only_route_is_named_per_use(Cal cal) =>
        An_unread_shape_on_the_only_route_is_named_per_use_in(Half.Npc, cal);

    [Theory(Skip = PlayerDeferred.Why)]
    [InlineData(Cal.Test)]
    [InlineData(Cal.Shipped)]
    public void An_unread_shape_on_the_only_route_is_named_per_use_player_half(Cal cal) =>
        An_unread_shape_on_the_only_route_is_named_per_use_in(Half.Both, cal);

    static void An_unread_shape_on_the_only_route_is_named_per_use_in(Half half, Cal cal)
    {
        // The south opening is closed by the master; Rock puts a static whose model cannot be read in the north opening.
        var (s, hall, chair) = DividedHall.Build("Ac7a");
        using var _s = s;
        DividedHall.South(s, s.F.Master, hall, "master box");
        var rock = s.F.Plugin("Rock");
        var r = s.L(rock.Place(hall, s.F.UnreadStatic("Rock", (new Vector3(-16, -64, 0), new Vector3(16, 64, 256))), new Vector3(544, 448, 0)), "rock");
        var run = s.Run(half, cal, [s.F.Master, rock]);
        s.Check(half, new Expect().Warnings(0)
                 .Npc(1, (1, NA(cal == Cal.Test ? Step.OnTheWay : Step.WalkingGroundAtUsePoint, Code.ShapeUnread, ("object", s.Name(r)), ("file", "Meshes\\ac7a\\unread_rock.nif"), ("why", "no file of this path is in the load order"), ("target", s.Name(chair)))))
                 .Player(1, (1, NA(Step.StanceReached, Code.ShapeUnread, ("object", s.Name(r)), ("file", "ac7a\\unread_rock.nif"), ("why", NotAssessedReason.WhyNoFile), ("target", s.Name(chair))))),
                run, Show.Warnings | Show.Uses);
    }

    /// <summary>One use's repairs and what its search says of its end, in labels.</summary>
    static string Search(Scene s, AccessCheckResult r, FixtureRef chair)
    {
        var u = r.Uses.Single(x => x.Use.Target == chair.Key.ToString());
        return s.Sub($"{u.Outcome.Kind}; repairs: {string.Join(" or ", u.Repairs.Select(x => $"[{x.Combination}] {x.Strength}"))}; needed: {u.Needed.Count}; complete: {u.Search!.Complete}; tried {u.Search.Measurements}")
               + $"; stopped with repairs: {u.Search.StoppedAfterRepairs is not null}; stopped with none: {u.Search.StoppedAt?.Code}";
    }

    [Fact]
    public void A_search_stopped_by_its_limit_keeps_the_repair_it_proved_says_it_stopped_and_leaves_what_is_needed_open()
    {
        // board ruling of December 23 (plan 13.170 point 1). Either box undone opens a way; the search may measure one undo set
        var (s, hall, chair) = DividedHall.Build("Ac7b");
        using var _s = s;
        var north = s.F.Plugin("North"); DividedHall.North(s, north, hall, "north box");
        var south = s.F.Plugin("South"); DividedHall.South(s, south, hall, "south box");
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, north, south], limits: AccessLimits.Default with { MeasurementsPerCell = 1, ContinuedMeasurementsPerCell = 1 }));
        Assert.Matches(@"^Lost; repairs: \[(north|south) box\] Proved; needed: 0; complete: False; tried 1; stopped with repairs: True; stopped with none: $", Search(s, r, chair));
    }

    [Fact]
    public void A_search_stopped_before_any_undo_worked_proves_nothing_credits_no_repair_and_says_where_it_stopped()
    {
        // the north opening is closed by the game's own file, the south one by two boxes of one plugin that each close it: only both
        // undone open a way, and the search may measure the two single ones alone
        var (s, hall, chair) = DividedHall.Build("Ac7e");
        using var _s = s;
        DividedHall.North(s, s.F.Master, hall, "master box");
        var south = s.F.Plugin("South"); DividedHall.South(s, south, hall, "south box 1", 528); DividedHall.South(s, south, hall, "south box 2", 560);
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, south], limits: AccessLimits.Default with { MeasurementsPerCell = 1, ContinuedMeasurementsPerCell = 2 }));
        Assert.Equal("Lost; repairs: ; needed: 0; complete: False; tried 2; stopped with repairs: False; stopped with none: BlameSearchLimit", Search(s, r, chair));
        Assert.Equal(2, r.Uses.Single(x => x.Use.Target == chair.Key.ToString()).Search!.NotIsolatedAmong);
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
    public void A_recheck_keeps_measured_clear_still_lost_and_could_not_assess_apart() =>
        A_recheck_keeps_measured_clear_still_lost_and_could_not_assess_apart_in(Half.Npc);

    [Fact(Skip = PlayerDeferred.Why)]
    public void A_recheck_keeps_measured_clear_still_lost_and_could_not_assess_apart_player_half() =>
        A_recheck_keeps_measured_clear_still_lost_and_could_not_assess_apart_in(Half.Both);

    static void A_recheck_keeps_measured_clear_still_lost_and_could_not_assess_apart_in(Half half)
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
        var before = s.Run(half, Cal.Test, [s.F.Master, .. plugins]);
        var after = s.Input(Cal.Test, [s.F.Master, .. plugins, fix], baseResult: before.Npc) with { FixPlugins = [fix.FileName] };
        var rec = AccessRecheck.Of(before.Join, NpcAccessCheck.Run(after), half == Half.Both ? PlayerAccessCheck.Run(after) : null, fixPlugins: [fix.FileName]);
        Assert.Null(rec.Refusal);
        int each = half == Half.Both ? 2 : 1;
        Assert.Equal($"rows: {3 * each}\n" +
                     "  NPC-ACCESS|sit|chairA|npcs-in-room|-|boxA: cause Cleared, use WorksAgain\n" +
                     "  NPC-ACCESS|sit|chairB|npcs-in-room|-|boxB: cause StillBlocks, use StillOutOfReach\n" +
                     "  NPC-ACCESS|sit|chairC|npcs-in-room|-|boxC: cause Cleared, use NotMeasured\n" +
                     (half == Half.Npc ? "" :
                      "  PLAYER-ACCESS|sit|chairA|player|-|boxA: cause Cleared, use WorksAgain\n" +
                      "  PLAYER-ACCESS|sit|chairB|player|-|boxB: cause StillBlocks, use StillOutOfReach\n" +
                      "  PLAYER-ACCESS|sit|chairC|player|-|boxC: cause Cleared, use NotMeasured\n") +
                     // the earlier scan proved boxes B and C to block only together with box A: the three warnings it gave, each once
                     $"warning [boxA by {plugins[0].FileName} | boxB by {plugins[1].FileName}]: not cleared, 0 work again, {each} still out, 0 not measured\n" +
                     $"warning [boxA by {plugins[0].FileName} | boxC by {plugins[2].FileName}]: cleared, 0 work again, 0 still out, {each} not measured\n" +
                     $"warning [boxA by {plugins[0].FileName}]: cleared, {each} work again, 0 still out, 0 not measured\n",
                     s.RenderRecheck(before, rec, byIdentity: true));
    }
}
