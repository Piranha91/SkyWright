using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;
using static SkyWright.Engine.Tests.Access.Acceptance.Say;
using Step = SkyWright.Engine.AccessStep;
using Code = SkyWright.Engine.NotAssessedCode;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Plan section 5, cases 1, 1b and 2, in the chair hall (1792 x 1024, Scene.BuildChairHall): 20 chairs in four rows of five,
// 96 u apart and with 128 u in front of each row. The hall's master navmesh covers the room; a later plugin's navmesh leaves
// out the strip x 512..576 (or keeps it and removes only the stored links across x = 512), so the hall door's arrival (west) no
// longer joins the 20 chairs (east). The floor under the strip is intact, so the player still walks to every chair and sits.
// The oracle tests (AccessChairRowOracleTests) show every seat usable in the baseline, and that the cupboard closes chair07's
// front while its other sides stay open (plan 11.7: possible, with the seat note).

static class StrandedHall
{
    public static (Scene S, FixtureRoom Hall, List<FixtureRef> Chairs, FixturePlugin Strip) Build(bool linksOnly = false)
    {
        var s = new Scene("Ac1");
        var hall = s.BuildChairHall();
        var chairs = s.Chairs(hall);
        var strip = s.F.Plugin("Strip");
        strip.Navmesh(hall, linksOnly ? s.HallNavWithDoor().UnlinkAt(512, vertical: true) : s.HallNavWithDoor((x, y) => x > 512 && x < 576));
        s.Focus(chairs);
        return (s, hall, chairs, strip);
    }

    /// <summary>A plugin after Strip that puts the master's navmesh back.</summary>
    public static FixturePlugin Restore(Scene s, FixtureRoom hall, FixturePlugin strip)
    {
        var fix = s.F.Plugin("Fix", s.F.Master, strip);
        fix.Navmesh(hall, s.HallNavWithDoor());
        return fix;
    }
}

public class AccessCase1StrandedChairsTests
{
    [Theory]
    [InlineData(Cal.Test)]
    [InlineData(Cal.Shipped)]
    public void A_missing_strip_of_walking_ground_strands_20_chairs_and_the_player_still_sits(Cal cal) =>
        A_missing_strip_of_walking_ground_strands_20_chairs_and_the_player_still_sits_in(Half.Npc, cal);

    [Theory(Skip = PlayerDeferred.Why)]
    [InlineData(Cal.Test)]
    public void A_missing_strip_of_walking_ground_strands_20_chairs_and_the_player_still_sits_player_half(Cal cal) =>
        A_missing_strip_of_walking_ground_strands_20_chairs_and_the_player_still_sits_in(Half.Both, cal);

    static void A_missing_strip_of_walking_ground_strands_20_chairs_and_the_player_still_sits_in(Half half, Cal cal)
    {
        var (s, hall, chairs, strip) = StrandedHall.Build();
        using var _s = s;
        var run = s.Run(half, cal, [s.F.Master, strip]);
        if (cal == Cal.Test)
            s.Check(half, new Expect().Warnings(1)
                     .Finding($"finding OneUnit [navmesh Hall by {strip.FileName}] npc 20 player 0")
                     .Npc(20, (20, Lost(Step.OnTheWay)))
                     .Player(20, (20, Ok(Step.Completion)))
                     .Totals(1, 20, 20, 0), run);
        else
            s.Check(half, new Expect().Warnings(0)
                     .Npc(20, chairs.Select(c => (1, NA(Step.WalkingGroundAtUsePoint, Code.NpcGapUnmeasured, [("target", s.Name(c)), ("width", "64"), ("place", hall.EditorId), ("floor", NotAssessedReason.FloorAllAlong), .. Held(cal, AccessBehaviours.NpcWalkingGroundGap)]))).ToArray()),
                    run, Show.Warnings | Show.NpcUses);
    }

    [Fact]
    public void Restoring_the_strip_clears_all_20()
    {
        var (s, hall, _, strip) = StrandedHall.Build();
        using var _s = s;
        var fix = StrandedHall.Restore(s, hall, strip);
        var before = s.Run(Cal.Test, [s.F.Master, strip]);
        var after = s.Input(Cal.Test, [s.F.Master, strip, fix]);
        var rec = AccessRecheck.Of(before.Join, NpcAccessCheck.Run(after), PlayerAccessCheck.Run(after), fixPlugins: [fix.FileName]);
        Assert.Null(rec.Refusal);
        Assert.Equal($"rows: 20\n  20 x cause Cleared, use WorksAgain\nwarning [navmesh Hall by {strip.FileName}]: cleared, 20 work again, 0 still out, 0 not measured\n",
                     s.RenderRecheck(before, rec));
    }

    [Fact]
    public void Another_checks_row_naming_the_same_broken_edge_hosts_the_one_warning()
    {
        var (s, hall, chairs, strip) = StrandedHall.Build();
        using var _s = s;
        Vector3 ea = new(512, 256, 0), eb = new(512, 320, 0);
        var (from, to) = Scene.TrianglesAcross(s.HallNavWithDoor(), ea, eb);
        var edge = AccessConnections.NavmeshEdge(hall.Navmesh.ToString(), from, to, ea, eb);
        var host = $"ROUTE|{s.HallDoor!.Key}|{chairs[0].Key}";
        var run = s.Run(Cal.Test, [s.F.Master, strip], others: [new OtherCheckRow("functional.route-connectivity", host, edge, hall.Navmesh.ToString())]);
        s.Check(new Expect().Warnings(1)
                 .Finding($"finding OneUnit [navmesh Hall by {strip.FileName}] npc 20 player 0 hosted by {host}")
                 .Totals(1, 20, 20, 0), run, Show.Warnings | Show.Totals);
    }

    [Fact]
    public void A_row_saying_only_that_the_navmesh_record_was_overridden_is_referred_to_not_merged()
    {
        var (s, hall, _, strip) = StrandedHall.Build();
        using var _s = s;
        var other = $"NAVM|{hall.Navmesh}";
        var run = s.Run(Cal.Test, [s.F.Master, strip], others: [new OtherCheckRow("record.navmesh-override", other, null, hall.Navmesh.ToString())]);
        s.Check(new Expect().Warnings(1)
                 .Finding($"finding OneUnit [navmesh Hall by {strip.FileName}] npc 20 player 0 refers to {other}")
                 .Totals(1, 20, 20, 0), run, Show.Warnings | Show.Totals);
    }

    [Fact]
    public void A_mesh_replacer_with_no_plugin_on_the_route_leaves_the_loss_measured()
    {
        var (s, _, _, strip) = StrandedHall.Build();
        using var _s = s;
        // the hall floor's model, replaced by a loose-file mod: same box, another provider, held as installed in both orders
        var floor = s.F.Meshes.Single(m => m.Key.Contains($"_{Scene.ChairHallX}x{Scene.ChairHallY}x16_", StringComparison.Ordinal));
        s.F.ReplaceMesh(floor.Key, floor.Value with { Provider = "Loose Floor Replacer" });
        var run = s.Run(Cal.Test, [s.F.Master, strip]);
        s.Check(new Expect().Warnings(1)
                 .Finding($"finding OneUnit [navmesh Hall by {strip.FileName}] npc 20 player 0")
                 .Npc(20, (20, Lost(Step.OnTheWay)))
                 .Totals(1, 20, 20, 0), run, Show.Warnings | Show.NpcUses | Show.Totals);
    }
}

public class AccessCase1bRemovedLinkTests
{
    [Theory]
    [InlineData(Cal.Test)]
    [InlineData(Cal.Shipped)]
    public void Only_a_stored_link_removed_with_the_triangles_still_touching_is_not_a_loss(Cal cal)
    {
        var (s, hall, chairs, strip) = StrandedHall.Build(linksOnly: true);
        using var _s = s;
        var run = s.Run(cal, [s.F.Master, strip]);
        s.Check(new Expect().Warnings(0)
                 .Npc(20, chairs.Select(c => (1, NA(cal == Cal.Test ? Step.OnTheWay : Step.WalkingGroundAtUsePoint, Code.RemovedLinkOnly, [("mod", strip.FileName), ("place", hall.EditorId), ("target", s.Name(c)), .. Held(cal, AccessBehaviours.NpcWalkingGroundUnlinkedEdges)]))).ToArray()),
                run, Show.Warnings | Show.NpcUses);
    }
}

public class AccessCase2CupboardTests
{
    /// <summary>Case 2: a cupboard 96 x 40 x 180 (a fixture's size, not the lab's 100 x 34 box) stands 12 u in front of chair07
    /// (the second chair of the second row), closing its only flagged (front) entry within the last stretch the test file
    /// declares (seat.last-stretch, 64 u). Its left, right and back stay physically open (96 u to each neighbour, 128 u behind),
    /// so by plan 11.7 (<see cref="AccessSeatSides.Of"/>) the chair is not enclosed and nothing is lost to the cupboard. The open
    /// side alone earns no sit: neither actor's use of chair07 is accessible past the cupboard; it is not assessed with
    /// <see cref="NotAssessedCode.SeatOpenSideUnmeasured"/>, naming its left as the space still open (the first open side in the
    /// order left, right, back), at the NPC's body room at the entry and at the player's completion (its stance and aim line
    /// pass in their own right; the oracle shows both).</summary>
    internal static (Scene S, FixtureRoom Hall, List<FixtureRef> Chairs, FixturePlugin Strip, FixturePlugin Cupboard, FixtureRef Box) Build()
    {
        var (s, hall, chairs, strip) = StrandedHall.Build();
        var cupboardPlugin = s.F.Plugin("Cupboard");
        var c7 = chairs[6];
        var box = s.L(cupboardPlugin.Solid(hall, new Vector3(c7.Position.X, c7.Position.Y - 56, 0), new Vector3(96, 40, 180)), "cupboard");
        return (s, hall, chairs, strip, cupboardPlugin, box);
    }

    static string SitOpen(Scene s, FixturePlugin cupboard, FixtureRef box, FixtureRef chair, AccessStep step) =>
        NA(step, Code.SeatOpenSideUnmeasured, ("object", s.Name(box)), ("mod", cupboard.FileName), ("side", "left"), ("target", s.Name(chair)));

    [Theory]
    [InlineData(Cal.Test)]
    [InlineData(Cal.Shipped)]
    public void A_cupboard_in_front_of_one_stranded_chair_with_its_sides_open_adds_no_warning(Cal cal) =>
        A_cupboard_in_front_of_one_stranded_chair_with_its_sides_open_adds_no_warning_in(Half.Npc, cal);

    [Theory(Skip = PlayerDeferred.Why)]
    [InlineData(Cal.Test)]
    public void A_cupboard_in_front_of_one_stranded_chair_with_its_sides_open_adds_no_warning_player_half(Cal cal) =>
        A_cupboard_in_front_of_one_stranded_chair_with_its_sides_open_adds_no_warning_in(Half.Both, cal);

    static void A_cupboard_in_front_of_one_stranded_chair_with_its_sides_open_adds_no_warning_in(Half half, Cal cal)
    {
        var (s, hall, chairs, strip, cupboard, box) = Build();
        using var _s = s;
        var run = s.Run(half, cal, [s.F.Master, strip, cupboard]);
        if (cal == Cal.Test)
        {
            // after output (turn 20): with the strip put back the cupboard still stands before chair07 and on a short way to chair08, so for those two the
            // strip is a likely repair and not a proved one: they are lost all the same, their rows are kept, and the likely repair says why
            string route = $"finding OneUnit [navmesh Hall by {strip.FileName}] npc 18 player 0";
            var kept = run.Npc!.Uses.Where(u => u.Repairs.Any(r => r.Strength == RepairStrength.Likely)).Select(u => $"{s.Sub(u.Use.Target)} {u.Outcome.Kind} {string.Join(" or ", u.Repairs.Select(r => $"[{s.Sub(r.Combination)}] {r.Strength} {r.Unknown?.Code}".Trim()).Order(StringComparer.Ordinal))}").Order(StringComparer.Ordinal).ToList();
            string both = kept.Count == 0 ? "" : kept[0][kept[0].IndexOf('[')..];
            Assert.Equal(["chair07 Lost " + both, "chair08 Lost " + both], kept);
            Assert.EndsWith("] Proved or [navmesh Hall] Likely NpcWayRoundUnmeasured", both);
            // after ruling (turn 20): the strip and the cupboard together are proved for the two, so they have a warning of their own beside the strip's, and each of the two warnings refers to the other once
            var joint = Assert.Single(run.Findings.Findings, f => f.LikelyRepairs is not null); var alone = Assert.Single(run.Findings.Findings, f => f.LikelyRepairs is null);
            Assert.Equal(["chair07 in the joint warning", "chair08 in the joint warning"], run.Findings.Rows.Where(r => kept.Any(k => k.StartsWith(s.Sub(r.Use.Target) + " ", StringComparison.Ordinal)))
                .Select(r => $"{s.Sub(r.Use.Target)} in {(r.FindingId == joint.FindingId ? "the joint" : r.FindingId == alone.FindingId ? "the strip's" : "no")} warning").Distinct().Order(StringComparer.Ordinal));
            Assert.True(alone.SeeAlso is { Count: > 0 }, "no cross-reference from the strip's warning to the joint one"); Assert.True(joint.SeeAlso is { Count: > 0 }, "no cross-reference from the joint warning to the strip's");
            Assert.Equal((joint.FindingId, alone.FindingId), (Assert.Single(alone.SeeAlso!).FindingId, Assert.Single(joint.SeeAlso!).FindingId));
            Assert.Equal(20, run.Findings.Rows.Select(r => r.Use.Target).Distinct().Count());
            for (int i = 0; i < 20; i++)
                if (i is not (6 or 7)) route += $"\n  impact NPC-ACCESS|sit|chair{i + 1:00}|npcs-in-room|-: {Lost(Step.OnTheWay)}; repaired by navmesh Hall";
            string pair = $"finding Alternatives [navmesh Hall by {strip.FileName} | cupboard by {cupboard.FileName}] or likely [navmesh Hall by {strip.FileName}] npc 2 player 0"
                        + string.Concat(new[] { 7, 8 }.Select(i => $"\n  impact NPC-ACCESS|sit|chair{i:00}|npcs-in-room|-: {Lost(Step.OnTheWay)}; repaired by [navmesh Hall + cupboard]"));
            s.Check(half, new Expect().Warnings(2)
                     .Finding(route).Finding(pair)
                     .Npc(20, (20, Lost(Step.OnTheWay)))
                     .Player(20, (19, Ok(Step.Completion)), (1, SitOpen(s, cupboard, box, chairs[6], Step.Completion)))
                     .Totals(2, 20, 20, 0), run, Show.Warnings | Show.Impacts | Show.NpcUses | Show.PlayerUses | Show.Totals);
        }
        else
            s.Check(half, new Expect().Warnings(0)
                     .Npc(20, chairs.Select(c => (1, NA(Step.WalkingGroundAtUsePoint, Code.NpcGapUnmeasured, [("target", s.Name(c)), ("width", "64"), ("place", hall.EditorId), ("floor", NotAssessedReason.FloorAllAlong), .. Held(cal, AccessBehaviours.NpcWalkingGroundGap)]))).ToArray()),
                    run, Show.Warnings | Show.NpcUses);
    }

    [Fact]
    public void With_the_route_restored_chair07s_sit_past_the_cupboard_is_not_settled_for_either_actor() =>
        With_the_route_restored_chair07s_sit_past_the_cupboard_is_not_settled_for_either_actor_in(Half.Npc);

    [Fact(Skip = PlayerDeferred.Why)]
    public void With_the_route_restored_chair07s_sit_past_the_cupboard_is_not_settled_for_either_actor_player_half() =>
        With_the_route_restored_chair07s_sit_past_the_cupboard_is_not_settled_for_either_actor_in(Half.Both);

    static void With_the_route_restored_chair07s_sit_past_the_cupboard_is_not_settled_for_either_actor_in(Half half)
    {
        var (s, hall, chairs, strip, cupboard, box) = Build();
        var fix = StrandedHall.Restore(s, hall, strip);
        using var _s = s;
        var run = s.Run(half, Cal.Test, [s.F.Master, strip, cupboard, fix]);
        // the cupboard also stands on the straight way from the hall's door to chair08, the next in the row
        s.Check(half, new Expect().Warnings(0)
                 // after output (turn 20): the way to chair07 itself is not settled either, and is said first; the seat's open side stays beside it
                 .Npc(20, (18, Ok(Step.Completion)),
                      (1, NA(Step.OnTheWay, Code.NpcWayRoundUnmeasured, ("object", s.Name(box)), ("mod", cupboard.FileName), ("target", s.Name(chairs[6]))) + "; also withheld: " + SitOpen(s, cupboard, box, chairs[6], Step.BodyRoomAtEntry)["NotAssessed at BodyRoomAtEntry: ".Length..]),
                      (1, NA(Step.OnTheWay, Code.NpcWayRoundUnmeasured, ("object", s.Name(box)), ("mod", cupboard.FileName), ("target", s.Name(chairs[7])))))
                 .Player(20, (19, Ok(Step.Completion)), (1, SitOpen(s, cupboard, box, chairs[6], Step.Completion))), run, Show.Warnings | Show.Uses);
    }

    [Fact]
    public void Restoring_the_route_clears_it_for_all_20_and_chair07_past_the_cupboard_is_not_measured_as_working_again()
    {
        var (s, hall, _, strip, cupboard, _) = Build();
        using var _s = s;
        var fix = StrandedHall.Restore(s, hall, strip);
        var before = s.Run(Cal.Test, [s.F.Master, strip, cupboard]);
        var after = s.Input(Cal.Test, [s.F.Master, strip, cupboard, fix]);
        var rec = AccessRecheck.Of(before.Join, NpcAccessCheck.Run(after), PlayerAccessCheck.Run(after), fixPlugins: [fix.FileName]);
        Assert.Null(rec.Refusal);
        // the cupboard is still there. It stands on a short way to chairs 07 and 08, so both belong to the repair of strip and cupboard together, and putting the strip back clears neither the cupboard nor these two
        Assert.Equal($"rows: 20\n  18 x cause Cleared, use WorksAgain\n  2 x cause NotMeasured, use NotMeasured\n" +
                     $"warning [navmesh Hall by {strip.FileName} | cupboard by {cupboard.FileName}]: not cleared, 0 work again, 0 still out, 2 not measured\n" +
                     $"warning [navmesh Hall by {strip.FileName}]: cleared, 18 work again, 0 still out, 0 not measured\n",
                     s.RenderRecheck(before, rec));
        Assert.Equal(["NPC-ACCESS|sit|chair07|npcs-in-room|-|navmesh Hall", "NPC-ACCESS|sit|chair08|npcs-in-room|-|navmesh Hall"],
                     rec.Rows.Where(r => r.Value.Use == UseStatus.NotMeasured).Select(r => s.Sub(r.Key)).Order(StringComparer.Ordinal));
    }
}

/// <summary>Cases 2b and 2c: the local seat cases the delivery table needs, in the rows of case 1 without the strip. Chairs
/// 01 to 19 stand in the rows as in case 1; chair20 is moved 272 u east of its place in the rows, to (1936, 352), so that a
/// 370 x 370 enclosure round it stands clear of every other chair; the hall is widened to 2208 for it.</summary>
public class AccessCase2bAnd2cSeatTests
{
    internal const float HallX = 2208;
    internal static readonly Vector3 Chair20 = new(1936, 352, 0);

    static (Scene S, FixtureRoom Hall, List<FixtureRef> Chairs) Rows(string prefix)
    {
        var s = new Scene(prefix);
        var hall = s.BuildHall(width: HallX, depth: Scene.ChairHallY);
        var chairs = s.Chairs(hall, 19);
        chairs.Add(s.L(s.F.Master.Place(hall, chairs[0].Base, Chair20, MathF.PI), "chair20"));
        s.Focus(chairs);
        return (s, hall, chairs);
    }

    /// <summary>2b: a later plugin's solid, 370 x 370 x 256 (the lab's enclosure size), centred on chair20: every side of the
    /// chair is closed whatever its entry flags allow. The player cannot stand within reach (161 u from the box's face to the
    /// chair's), so the player's loss is at StanceReached; the NPC's at BodyRoomAtEntry.</summary>
    internal static (Scene S, FixtureRoom Hall, List<FixtureRef> Chairs, FixturePlugin Enclosure, FixtureRef Box) BuildEnclosed()
    {
        var (s, hall, chairs) = Rows("Ac2b");
        var p = s.F.Plugin("Enclosure");
        var box = s.L(p.Solid(hall, Chair20, new Vector3(370, 370, 256)), "enclosure");
        return (s, hall, chairs, p, box);
    }

    /// <summary>2c: a later plugin's four pieces, each 256 high and 16 thick, round chair20 (facing south, so its left is
    /// east): three flush against its front, back and right, and the left piece standing 24 u from its left side, leaving a slot
    /// 24 wide (x 1960..1984) open to the hall at both ends. A body (44 or 40 across) does not get into it; 24 u lies between
    /// the lab's two layouts (a side fully open, every side closed), which the test file declares open (seat.side-opening).</summary>
    internal static (Scene S, FixtureRoom Hall, List<FixtureRef> Chairs, FixturePlugin Pieces, FixtureRef Left) BuildNarrowed()
    {
        var (s, hall, chairs) = Rows("Ac2c");
        var p = s.F.Plugin("Pieces");
        var c = Chair20;
        s.L(p.Solid(hall, c + new Vector3(-8, -32, 0), new Vector3(64, 16, 256)), "front piece");
        s.L(p.Solid(hall, c + new Vector3(-8, 32, 0), new Vector3(64, 16, 256)), "back piece");
        s.L(p.Solid(hall, c + new Vector3(-32, 0, 0), new Vector3(16, 48, 256)), "right piece");
        var left = s.L(p.Solid(hall, c + new Vector3(56, 0, 0), new Vector3(16, 80, 256)), "left piece");
        return (s, hall, chairs, p, left);
    }

    [Fact]
    public void Case_2b_an_enclosure_on_every_side_of_one_chair_is_one_warning_for_that_use_alone() =>
        Case_2b_an_enclosure_on_every_side_of_one_chair_is_one_warning_for_that_use_alone_in(Half.Npc);

    [Fact(Skip = PlayerDeferred.Why)]
    public void Case_2b_an_enclosure_on_every_side_of_one_chair_is_one_warning_for_that_use_alone_player_half() =>
        Case_2b_an_enclosure_on_every_side_of_one_chair_is_one_warning_for_that_use_alone_in(Half.Both);

    static void Case_2b_an_enclosure_on_every_side_of_one_chair_is_one_warning_for_that_use_alone_in(Half half)
    {
        var (s, _, chairs, p, box) = BuildEnclosed();
        using var _s = s;
        var run = s.Run(half, Cal.Test, [s.F.Master, p]);
        var closed = Note(AccessSentences.SeatEverySideClosed(s.Name(chairs[19]), s.Name(box)));
        s.Check(half, new Expect().Warnings(1)
                 .Finding($"finding OneUnit [enclosure by {p.FileName}] npc 1 player 1")
                 .Npc(20, (19, Ok(Step.Completion)), (1, Lost(Step.BodyRoomAtEntry) + closed))
                 .Player(20, (19, Ok(Step.Completion)), (1, Lost(Step.StanceReached) + closed))
                 .Totals(1, 2, 1, 1), run);
    }

    [Fact]
    public void Case_2b_undoing_the_enclosure_makes_both_uses_work_again() =>
        Case_2b_undoing_the_enclosure_makes_both_uses_work_again_in(Half.Npc);

    [Fact(Skip = PlayerDeferred.Why)]
    public void Case_2b_undoing_the_enclosure_makes_both_uses_work_again_player_half() =>
        Case_2b_undoing_the_enclosure_makes_both_uses_work_again_in(Half.Both);

    static void Case_2b_undoing_the_enclosure_makes_both_uses_work_again_in(Half half)
    {
        var (s, _, _, p, box) = BuildEnclosed();
        using var _s = s;
        var undo = s.F.Plugin("Undo", s.F.Master, p);
        undo.Remove(box);
        var before = s.Run(half, Cal.Test, [s.F.Master, p]);
        var after = s.Input(Cal.Test, [s.F.Master, p, undo]);
        var rec = AccessRecheck.Of(before.Join, NpcAccessCheck.Run(after), half == Half.Both ? PlayerAccessCheck.Run(after) : null, fixPlugins: [undo.FileName]);
        Assert.Null(rec.Refusal);
        int uses = half == Half.Both ? 2 : 1;
        Assert.Equal($"rows: {uses}\n  {uses} x cause Cleared, use WorksAgain\nwarning [enclosure by {p.FileName}]: cleared, {uses} work again, 0 still out, 0 not measured\n",
                     s.RenderRecheck(before, rec));
    }

    [Fact]
    public void Case_2c_a_side_left_open_narrower_than_the_lab_tried_is_not_settled_for_either_actor() =>
        Case_2c_a_side_left_open_narrower_than_the_lab_tried_is_not_settled_for_either_actor_in(Half.Npc);

    [Fact(Skip = PlayerDeferred.Why)]
    public void Case_2c_a_side_left_open_narrower_than_the_lab_tried_is_not_settled_for_either_actor_player_half() =>
        Case_2c_a_side_left_open_narrower_than_the_lab_tried_is_not_settled_for_either_actor_in(Half.Both);

    static void Case_2c_a_side_left_open_narrower_than_the_lab_tried_is_not_settled_for_either_actor_in(Half half)
    {
        var (s, _, chairs, p, left) = BuildNarrowed();
        using var _s = s;
        var run = s.Run(half, Cal.Test, [s.F.Master, p]);
        (string, string)[] values = [("object", s.Name(left)), ("mod", p.FileName), ("width", "24"), ("side", "left"), ("target", s.Name(chairs[19]))];
        s.Check(half, new Expect().Warnings(0)
                 .Npc(20, (19, Ok(Step.Completion)), (1, NA(Step.BodyRoomAtEntry, Code.LastStretchUnmeasured, values)))
                 .Player(20, (19, Ok(Step.Completion)), (1, NA(Step.Completion, Code.LastStretchUnmeasured, values))), run, Show.Warnings | Show.Uses);
    }

    // the slot is 24 u wide: with the shipped corridor row (48 walked, 44 refused) neither body fits into it, and an opening
    // no body fits is still not a side the lab closed
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Case_2c_the_NPC_check_alone_leaves_the_narrowed_seat_open_and_names_the_piece_beside_the_slot(bool corridorMeasured)
    {
        var (s, _, chairs, p, left) = BuildNarrowed();
        using var _s = s;
        var input = s.Input(Cal.Test, [s.F.Master, p]);
        if (corridorMeasured) input = input with { Calibration = BodyRows.With((AccessBehaviours.NpcCorridorGap, 48, 44)) };
        var uses = NpcAccessCheck.Run(input).Uses.Where(u => s.InFocus(u.Use.Target)).ToList();
        Assert.Equal(19, uses.Count(u => u.Outcome.Kind == AccessOutcomeKind.Accessible));
        var open = Assert.Single(uses, u => u.Outcome.Kind != AccessOutcomeKind.Accessible);
        Assert.Equal(AccessOutcomeKind.NotAssessed, open.Outcome.Kind);
        Assert.Equal(Step.BodyRoomAtEntry, open.Outcome.Step);
        Assert.Equal(Code.LastStretchUnmeasured, open.Outcome.Reason!.Code);
        var parts = open.Outcome.Reason.Parts;
        Assert.Equal(("24", "left", p.FileName), (parts["width"], parts["side"], parts["mod"]));
        Assert.Contains(left.Key.ToString(), parts["object"]);
        Assert.Equal(chairs[19].Key.ToString(), open.Use.Target);
    }
}
