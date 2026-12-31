using System.Numerics;
using HarnessShared;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Brief S2 turn 13 item 2: the NPC check's cause search (plan 2.8, 12.4, 13.2, 13.5). Each test states the NPC side alone:
// the lost use's repairs with their strength, what is needed, the units in every repair, the candidates in the order tried,
// whether every proof holds against the result's own saved measurements, and the search's state and counters.

public class AccessS2CauseSearchTests
{
    static AccessUseResult Use(AccessCheckResult r, FixtureRef target) => r.Uses.Single(u => u.Use.Target == target.Key.ToString());

    /// <summary>The cause search's answer for one use, in labels: outcome, repairs, needed, in every repair, candidates, and
    /// whether every repair and needed proof holds against the result's own table (plan 2.8: each measurement saved as the proof).</summary>
    static string Say(Scene s, AccessCheckResult r, AccessUseResult u)
    {
        SkyWright.Engine.Tests.Access.Findings.LossPlaces.Check(AccessCauses.Findings([r]), r);
        var table = r.Configuration is { } c ? new AccessMeasurementTable(c.Key, r.Measurements) : null;
        var problems = u.Repairs.Select(x => table is null ? "no table" : x.ProofProblem(table)).Concat(u.Needed.Select(x => table is null ? "no table" : x.ProofProblem(table)))
                        .Where(p => p is not null).ToList();
        return s.Sub($"{u.Outcome.Kind} at {u.Outcome.Step}; repairs: {(u.Repairs.Count == 0 ? "none" : string.Join(" or ", u.Repairs.Select(x => $"[{x.Combination}] {x.Strength}").Order(StringComparer.Ordinal)))}"
                     + $"; needed: {(u.Needed.Count == 0 ? "none" : string.Join(" + ", u.Needed.Select(x => x.Unit.FormKey).Order(StringComparer.Ordinal)))}"
                     + $"; in every repair: {(u.Search?.InEveryRepair is { Count: > 0 } e ? string.Join(" + ", e.Select(x => x.FormKey).Order(StringComparer.Ordinal)) : "none")}"
                     + $"; proofs: {(problems.Count == 0 ? "hold" : string.Join(" / ", problems))}");
    }

    [Fact]
    public void A_pair_of_undos_neither_of_which_alone_reopens_the_way_is_one_proved_repair_of_two()
    {
        var (s, _, a, b) = AccessFurtherAttributionTests.BuildPairOfBoxes();
        using var _s = s;
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, a, b]));
        var chair = r.Uses.Single(u => s.Sub(u.Use.Target) == "chair01");
        Assert.Equal("Lost at OnTheWay; repairs: [box A + box B] Proved; needed: none; in every repair: box A + box B; proofs: hold", Say(s, r, chair));
    }

    [Fact]
    public void A_pair_that_closes_another_entrance_than_the_one_the_answer_is_told_from_is_found()
    {
        // Codex's pre-merge case of 2026-12-31: the chair between two outside entrances, three walls west of it and two east. One wall undone gives no way on
        // either side; the two east walls undone do. The west entrance speaks for the use, and the inner east wall stands behind the outer one.
        using var s = new Scene("Ac6t");
        var hall = s.BuildHall(width: 1792); var chair = s.L(s.F.Master.Place(hall, s.F.Chair(), new Vector3(896, 320, 0), 0), "chair01");
        s.F.Master.LoadDoorOutside(hall, new Vector3(1784, 256, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(1728, 256, 0), new Vector3(6000, 5000, 0), 0, new Vector3(6064, 5000, 0));
        FixturePlugin west = s.F.Plugin("West"), inner = s.F.Plugin("Inner"), outer = s.F.Plugin("Outer");
        foreach (int x in new[] { 260, 440, 620 }) s.L(west.Solid(hall, new Vector3(x, 256, 0), new Vector3(16, 700, 256)), "W" + x);
        s.L(inner.Solid(hall, new Vector3(1200, 256, 0), new Vector3(16, 700, 256)), "E1200"); s.L(outer.Solid(hall, new Vector3(1500, 256, 0), new Vector3(16, 700, 256)), "E1500");
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, west, inner, outer])); var u = Use(r, chair);
        Assert.Equal("Lost at OnTheWay; repairs: [E1500 + E1200] Proved; needed: none; in every repair: E1200 + E1500; proofs: hold; candidates E1200, E1500, W260, W440, W620; complete True; budget stops 0",
                     Say(s, r, u) + $"; candidates {string.Join(", ", u.Search!.Candidates.Select(x => s.Sub(x.FormKey)).Order(StringComparer.Ordinal))}; complete {u.Search.Complete}; budget stops {r.Work.BudgetStops}");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_pair_on_the_way_a_second_resident_walked_before_is_found_though_the_first_ones_was_clear(bool eastFirst)
    {
        // Nobody comes in from outside. Before the mods either resident gets to the chair. Then three walls close the west, and the east one is moved to the west and a
        // wall put where that one's way led: nothing walked now passes that wall.
        using var s = new Scene("Ac6u");
        var hall = s.BuildHall(outsideDoor: false, width: 1792); var m = s.F.Master; var chair = s.L(m.Place(hall, s.F.Chair(), new Vector3(896, 320, 0), 0), "chair01");
        FixtureRef Resident(string name, float x) => s.L(m.Actor(hall, s.F.Npc(name).Npc, new Vector3(x, 256, 0)), name);
        FixtureRef east; if (eastFirst) { east = Resident("East", 1700); Resident("West", 100); } else { Resident("West", 100); east = Resident("East", 1700); }
        FixturePlugin west = s.F.Plugin("Walls"), mover = s.F.Plugin("Mover"), wall = s.F.Plugin("Wall");
        foreach (int x in new[] { 260, 440, 620 }) s.L(west.Solid(hall, new Vector3(x, 256, 0), new Vector3(16, 700, 256)), "W" + x);
        mover.MoveActor(east, new Vector3(100, 400, 0)); s.L(wall.Solid(hall, new Vector3(1500, 256, 0), new Vector3(16, 700, 256)), "E1500");
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [m, west, mover, wall])); var u = Use(r, chair);
        Assert.Equal("Lost at OnTheWay; repairs: [East + E1500] Proved; proofs hold: True; candidates E1500, East, W260, W440, W620; complete True",
                     $"{u.Outcome.Kind} at {u.Outcome.Step}; repairs: {string.Join(" or ", u.Repairs.Select(x => $"[{string.Join(" + ", x.Units.Select(y => s.Sub(y.FormKey)).OrderDescending(StringComparer.Ordinal))}] {x.Strength}"))}; proofs hold: {Say(s, r, u).EndsWith("proofs: hold")}; " +
                     $"candidates {string.Join(", ", u.Search!.Candidates.Select(x => s.Sub(x.FormKey)).Order(StringComparer.Ordinal))}; complete {u.Search.Complete}");
    }

    /// <summary>Case 6e's scene (the bridge): Close blocks the old way; Bridge takes the master's northern piece out, lays a floor
    /// slab and its navmesh; Block blocks the bridge.</summary>
    static (Scene S, FixtureRef Chair, FixturePlugin[] Order) Bridge()
    {
        var s = new Scene("Ac6eS");
        var hall = s.L(s.BuildHall(omitNav: (x, y) => x > 512 && x < 576 && y > 128));
        s.F.Master.Wall(hall, new Vector2(544, 128), new Vector2(544, 384));
        var north = s.L(s.F.Master.Wall(hall, new Vector2(544, 384), new Vector2(544, 512)), "north piece");
        var chair = s.L(s.Chairs(hall, 1, 960, 960, 440)[0], "chair01");
        var close = s.F.Plugin("Close"); DividedHall.South(s, close, hall, "closing box");
        var bridge = s.F.Plugin("Bridge"); bridge.Remove(north);
        s.L(bridge.Floor(hall, 512, 384, 576, 512, 2, 8), "bridge floor");
        bridge.Navmesh(hall, s.HallNavWithDoor((x, y) => x > 512 && x < 576 && y > 128 && y < 384));
        var block = s.F.Plugin("Block", s.F.Master, bridge); DividedHall.North(s, block, hall, "blocking box");
        return (s, chair, [s.F.Master, close, bridge, block]);
    }

    [Fact]
    public void The_budget_stops_the_search_and_the_row_says_where_with_the_repairs_found_so_far()
    {
        // one box in each opening: either undone opens a way, and one undo is all the budget allows
        var (s, hall, _) = DividedHall.Build("Ac6c"); using var _s = s;
        var north = s.F.Plugin("North"); DividedHall.North(s, north, hall, "north box"); var south = s.F.Plugin("South"); DividedHall.South(s, south, hall, "south box");
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, north, south], limits: AccessLimits.Default with { MeasurementsPerCell = 1, ContinuedMeasurementsPerCell = 1 }));
        var u = r.Uses.Single(x => s.Sub(x.Use.Target) == "chair01");
        Assert.Equal("Lost at OnTheWay; tried 1; complete False; budget stops 1; stop said: True",
                     $"{u.Outcome.Kind} at {u.Outcome.Step}; tried {u.Search!.Measurements}; complete {u.Search.Complete}; budget stops {r.Work.BudgetStops}; " +
                     $"stop said: {(u.Repairs.Count > 0 ? u.Search.StoppedAfterRepairs is not null && u.Search.StoppedAt is null : u.Search.StoppedAt?.Code == NotAssessedCode.BlameSearchLimit)}");
    }

    [Fact]
    public void The_search_never_changes_what_is_detected_and_a_use_that_works_starts_none()
    {
        // every use's outcome, step and reason are the same with the search's candidates refused (no undo can be built)
        var (s, hall, _) = DividedHall.Build("Ac6n");
        using var _s = s;
        var north = s.F.Plugin("North"); var nb = DividedHall.North(s, north, hall, "north box");
        var south = s.F.Plugin("South"); var sb = DividedHall.South(s, south, hall, "south box");
        var free = s.F.Plugin("Free"); s.L(free.Solid(hall, new Vector3(100, 900, 0), new Vector3(16, 16, 16)), "pebble");
        var with = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, north, south]));
        var input = s.Input(Cal.Test, [s.F.Master, north, south]);
        ((FixtureSceneSource)input.Scenes!).Refuse[nb.Key.ToString()] = "refused";
        ((FixtureSceneSource)input.Scenes!).Refuse[sb.Key.ToString()] = "refused";
        var without = NpcAccessCheck.Run(input);
        string Outcomes(AccessCheckResult x) => string.Join("\n", x.Uses.Select(u => $"{u.Use.Target} {u.Outcome.Kind} {u.Outcome.Step} {u.Outcome.Reason?.Sentence}"));
        Assert.Equal(Outcomes(with), Outcomes(without));
        // with every undo refused: no repair, nothing needed, the cause not isolated among the two changes, the loss stands
        var lost = without.Uses.Single(u => s.Sub(u.Use.Target) == "chair01");
        Assert.Equal("Lost; repairs 0; needed 0; not isolated among 2; untested 2",
                     $"{lost.Outcome.Kind}; repairs {lost.Repairs.Count}; needed {lost.Needed.Count}; not isolated among {lost.Search?.NotIsolatedAmong}; untested {lost.Search?.UntestedUndos.Count}");
        Assert.Equal(with.Uses.Count(u => u.Outcome.Kind == AccessOutcomeKind.Lost), with.Work.CauseSearches);
        // a setup where every use works: no search
        var ok = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, free]));
        Assert.Equal("lost 0, searches 0, undo sets 0", $"lost {ok.Uses.Count(u => u.Outcome.Kind == AccessOutcomeKind.Lost)}, searches {ok.Work.CauseSearches}, undo sets {ok.Work.UndoSetsTried}");
    }

    [Fact]
    public void An_undo_goes_back_to_the_earlier_setups_version_past_a_second_mod_that_changed_the_record_too()
    {
        // Strip takes the hall's strip of navmesh out; Copy carries the same navmesh on. Leaving out Copy's version alone
        // leaves Strip's: the undo is the master's version.
        var (s, hall, chairs, strip) = StrandedHall.Build();
        using var _s = s;
        var copy = s.F.Plugin("Copy", s.F.Master, strip);
        copy.Navmesh(hall, s.HallNavWithDoor((x, y) => x > 512));
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, strip, copy]));
        var u = Use(r, chairs[0]);
        Assert.Equal("Lost at WalkingGroundAtUsePoint; repairs: [navmesh Hall] Proved; needed: none; in every repair: navmesh Hall; proofs: hold", Say(s, r, u));
        Assert.Equal(copy.FileName, u.Repairs.Single().Units.Single().Plugin);
    }

    [Fact]
    public void A_moved_box_is_put_back()
    {
        // the master keeps a box in the hall's west part and one in the north opening; Mover pushes the first into the south opening
        var (s, hall, _) = DividedHall.Build("Ac6m");
        using var _s = s;
        DividedHall.North(s, s.F.Master, hall, "master box");
        var crate = s.L(s.F.Master.Solid(hall, new Vector3(400, 64, 0), new Vector3(32, 128, 256)), "crate");
        var mover = s.F.Plugin("Mover"); mover.Move(crate, new Vector3(544, 64, 0));
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, mover]));
        var u = r.Uses.Single(x => s.Sub(x.Use.Target) == "chair01");
        Assert.Equal("Lost at OnTheWay; repairs: [crate] Proved; needed: none; in every repair: crate; proofs: hold; undo ReferencePutBack",
                     Say(s, r, u) + "; undo " + string.Join(", ", u.Search!.Candidates.Select(x => x.Undo)));
    }

    [Fact]
    public void Only_what_stands_on_the_way_is_a_candidate_and_not_what_the_reach_touches_elsewhere_or_what_lies_far_off()
    {
        // The divided hall with a pen before its closed north opening; the chair is reached by the south. South closes that
        // way. Open takes the pen's wall away and Inner puts a small box in the pen, where no way to the chair leads. Aaa's box
        // stands outside the hall.
        var (s, hall, _) = DividedHall.Build("Ac6o");
        using var _s = s;
        var m = s.F.Master;
        DividedHall.North(s, m, hall, "master box");
        var pen = s.L(m.Wall(hall, new Vector2(224, 256), new Vector2(224, 512)), "pen wall");
        s.L(m.Wall(hall, new Vector2(224, 256), new Vector2(544, 256)), "pen side");
        var aaa = s.F.Plugin("Aaa"); s.L(aaa.Solid(hall, new Vector3(3000, 3000, 0), new Vector3(16, 16, 16)), "far box");
        var inner = s.F.Plugin("Inner"); s.L(inner.Solid(hall, new Vector3(384, 384, 0), new Vector3(16, 16, 16)), "inner box");
        var open = s.F.Plugin("Open"); open.Remove(pen);
        var south = s.F.Plugin("South"); DividedHall.South(s, south, hall, "south box");
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [m, aaa, inner, open, south]));
        var u = r.Uses.Single(x => s.Sub(x.Use.Target) == "chair01");
        Assert.Equal("south box", string.Join(", ", u.Search!.Candidates.Select(x => s.Sub(x.FormKey)).Where(x => x != "pen wall")));
    }

    /// <summary>Two boxes that each alone close the only opening left: each put back alone is measured to fail, and the budget ends before the pair. Nothing is proved and nothing is likely: no change is named, alone
    /// or together, and the reason is the budget's.</summary>
    [Fact]
    public void Two_changes_measured_to_fail_alone_and_a_pair_that_was_not_tried_give_no_joint_claim()
    {
        var (s, hall, _) = DividedHall.Build("Ac6w");
        using var _s = s;
        DividedHall.North(s, s.F.Master, hall, "master box");
        var south = s.F.Plugin("South"); DividedHall.South(s, south, hall, "south box 1", 536); DividedHall.South(s, south, hall, "south box 2", 552);
        AccessCheckResult Run(int budget) => NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, south], limits: AccessLimits.Default with { MeasurementsPerCell = 1, ContinuedMeasurementsPerCell = budget }));
        AccessUseResult Of(AccessCheckResult r) => r.Uses.Single(x => s.Sub(x.Use.Target) == "chair01");
        var r = Run(2); var u = Of(r); var found = AccessCauses.Findings([r]);
        Assert.Equal(("Lost at OnTheWay; repairs: none; needed: none; in every repair: none; proofs: hold", NotAssessedCode.BlameSearchLimit), (Say(s, r, u), u.Search!.StoppedAt!.Code));
        Assert.Equal((0, 0, 0), (r.Work.UndoSetsLookedAt, found.Findings.Count, found.Rows.Count(x => x.Cause != AccessIdentity.UnknownCause)));
        // the control: with the pair in the budget it is a proved repair of two needed changes, with nothing likely
        var whole = Run(3); var pair = Of(whole);
        Assert.Equal("Lost at OnTheWay; repairs: [south box 1 + south box 2] Proved; needed: none; in every repair: south box 1 + south box 2; proofs: hold", Say(s, whole, pair));
        Assert.All(AccessCauses.Findings([whole]).Findings, f => Assert.Null(f.LikelyRepairs));
    }

    [Fact]
    public void Putting_the_target_back_is_no_repair_where_an_NPC_gets_to_it_and_cannot_use_it_and_nothing_is_built_on_that()
    {
        // As above, but what stands by the chair's old place is a board across its front: put back, the
        // chair's ground is reached, which is the step that was lost, and an NPC has no room to sit. That is no repair. The
        // chair and the board together are not offered either: with the chair alone put back the lost step is not out of reach,
        // so the pair would have no proof.
        var s = new Scene("Ac6p");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 320, 320, 256)[0];
        var mover = s.F.Plugin("Mover"); mover.Move(chair, new Vector3(960, 440, 0));
        var walls = LossBeforeMod.CornerWalls(s, hall);
        var block = s.F.Plugin("Block"); s.L(block.Solid(hall, new Vector3(320, 208, 0), new Vector3(128, 8, 256)), "board");
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, mover, walls, block]));
        var u = Use(r, chair);
        Assert.Equal("Lost at BodyRoomAtEntry; repairs: [wall] Proved; needed: none; in every repair: wall; proofs: hold; tried board, chair01, wall",
                     Say(s, r, u) + "; tried " + string.Join(", ", u.Search!.Candidates.Select(x => s.Sub(x.FormKey)).Order(StringComparer.Ordinal)));
    }

    [Fact]
    public void A_mod_that_only_replaces_a_mesh_is_named_by_its_file_and_left_untested()
    {
        // the master's crate is thin; a loose mod's replacement of its mesh fills the south opening
        var (s, hall, _) = DividedHall.Build("Ac6x");
        using var _s = s;
        DividedHall.North(s, s.F.Master, hall, "master box");
        s.L(s.F.Master.Solid(hall, new Vector3(544, 14, 0), new Vector3(33, 12, 256)), "crate");
        s.LooseMods.Add("Crate Remesh");
        var path = s.F.Meshes.Keys.Single(k => k.Contains("33x12x256", StringComparison.Ordinal));
        s.ArmMeshes.Add((path, new FixtureMesh([new FixtureBox(new(-16, -14, 0), new(16, 114, 256), AccessFixture.Static)], []) { Provider = "Crate Remesh" }, "Crate Remesh"));
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master]));
        var u = r.Uses.Single(x => s.Sub(x.Use.Target) == "chair01");
        Assert.Equal("Lost; repairs 0; needed 0; units MeshFile by Crate Remesh; complete False; untested UndoNotPerformed; not isolated among 1",
                     $"{u.Outcome.Kind}; repairs {u.Repairs.Count}; needed {u.Needed.Count}; units {string.Join(", ", (u.Search?.Candidates ?? []).Select(x => x.Kind + " by " + x.Plugin))}; " +
                     $"complete {u.Search?.Complete}; untested {string.Join(", ", (u.Search?.UntestedUndos ?? []).Select(x => x.Code))}; not isolated among {u.Search?.NotIsolatedAmong}");
    }
}
