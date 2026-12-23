using System.Numerics;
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
        var table = r.Configuration is { } c ? new AccessMeasurementTable(c.Key, r.Measurements) : null;
        var problems = u.Repairs.Select(x => table is null ? "no table" : x.ProofProblem(table)).Concat(u.Needed.Select(x => table is null ? "no table" : x.ProofProblem(table)))
                        .Where(p => p is not null).ToList();
        return s.Sub($"{u.Outcome.Kind} at {u.Outcome.Step}; repairs: {(u.Repairs.Count == 0 ? "none" : string.Join(" or ", u.Repairs.Select(x => $"[{x.Combination}] {x.Strength}").Order(StringComparer.Ordinal)))}"
                     + $"; needed: {(u.Needed.Count == 0 ? "none" : string.Join(" + ", u.Needed.Select(x => x.Unit.FormKey).Order(StringComparer.Ordinal)))}"
                     + $"; in every repair: {(u.Search?.InEveryRepair is { Count: > 0 } e ? string.Join(" + ", e.Select(x => x.FormKey).Order(StringComparer.Ordinal)) : "none")}"
                     + $"; proofs: {(problems.Count == 0 ? "hold" : string.Join(" / ", problems))}");
    }

    [Fact]
    public void One_broken_connection_is_one_proved_and_needed_repair_for_all_20_chairs_from_one_remeasurement()
    {
        var (s, hall, chairs, strip) = StrandedHall.Build();
        using var _s = s;
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, strip]));
        var lines = chairs.Select(c => Say(s, r, Use(r, c))).Distinct().ToList();
        Assert.Equal([$"Lost at WalkingGroundAtUsePoint; repairs: [navmesh Hall] Proved; needed: navmesh Hall; in every repair: none; proofs: hold"], lines);
        var u = Use(r, chairs[0]);
        Assert.Equal("navmesh Hall NavmeshBackToBaseline by " + strip.FileName, string.Join(", ", u.Search!.Candidates.Select(x => s.Sub(x.FormKey) + " " + x.Undo + " by " + x.Plugin)));
        // the restored edge the other check's row of case 1 names is among what the proof restores
        Vector3 ea = new(512, 256, 0), eb = new(512, 320, 0);
        var (from, to) = Scene.TrianglesAcross(s.HallNavWithDoor(), ea, eb);
        var edge = AccessConnections.NavmeshEdge(hall.Navmesh.ToString(), from, to, ea, eb);
        Assert.Null(AccessConnections.Resolve(edge, u.Repairs[0].Restores).Problem);
        // one re-measurement of the hall with the strip undone answers every chair (and the hall door)
        Assert.Equal("searches 20+, undo sets 1, budget stops 0, hall generous 1, hall strict 1",
                     $"searches {(r.Work.CauseSearches >= 20 ? "20+" : r.Work.CauseSearches.ToString())}, undo sets {r.Work.UndoSetsTried}, budget stops {r.Work.BudgetStops}, " +
                     string.Join(", ", r.Work.Remeasured.Where(x => x.Cell == hall.Cell.ToString()).Select(x => $"hall {x.Pass.ToString().ToLowerInvariant()} {x.UndoSets}")));
    }

    [Fact]
    public void A_pair_of_undos_neither_of_which_alone_reopens_the_way_is_one_proved_repair_of_two()
    {
        var (s, _, a, b) = AccessFurtherAttributionTests.BuildPairOfBoxes();
        using var _s = s;
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, a, b]));
        var chair = r.Uses.Single(u => s.Sub(u.Use.Target) == "chair01");
        Assert.Equal("Lost at WalkingGroundAtUsePoint; repairs: [box A + box B] Proved; needed: none; in every repair: box A + box B; proofs: hold", Say(s, r, chair));
    }

    [Fact]
    public void Two_alternatives_one_of_them_a_pair_are_both_kept_and_nothing_is_needed()
    {
        var (s, _, north, south) = AccessCase6AlternativesTests.BuildTwoPieces();
        using var _s = s;
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, north, south]));
        var chair = r.Uses.Single(u => s.Sub(u.Use.Target) == "chair01");
        Assert.Equal("Lost at WalkingGroundAtUsePoint; repairs: [north box] Proved or [south box 1 + south box 2] Proved; needed: none; in every repair: none; proofs: hold", Say(s, r, chair));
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
    public void A_bridge_added_and_blocked_gives_two_single_repairs_and_the_bridges_own_changes_are_tried_and_are_none()
    {
        var (s, chair, order) = Bridge();
        using var _s = s;
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, order));
        var u = Use(r, chair);
        Assert.Equal("Lost at WalkingGroundAtUsePoint; repairs: [blocking box] Proved or [closing box] Proved; needed: none; in every repair: none; proofs: hold", Say(s, r, u));
        Assert.Equal("blocking box ReferenceRemoved, bridge floor ReferenceRemoved, closing box ReferenceRemoved, navmesh Hall NavmeshBackToBaseline, north piece ReferenceRestored",
                     string.Join(", ", u.Search!.Candidates.Select(x => s.Sub(x.FormKey) + " " + x.Undo).Order(StringComparer.Ordinal)));
        Assert.True(u.Search.Complete);
    }

    [Fact]
    public void An_undo_that_cannot_be_performed_is_named_and_leaves_the_search_incomplete()
    {
        var (s, hall, c1) = DividedHall.Build("Ac6u");
        using var _s = s;
        var north = s.F.Plugin("North"); var nb = DividedHall.North(s, north, hall, "north box");
        var south = s.F.Plugin("South"); DividedHall.South(s, south, hall, "south box");
        var input = s.Input(Cal.Test, [s.F.Master, north, south]);
        ((FixtureSceneSource)input.Scenes!).Refuse[nb.Key.ToString()] = "the test refuses it";
        var r = NpcAccessCheck.Run(input);
        var u = r.Uses.Single(x => s.Sub(x.Use.Target) == "chair01");
        Assert.Equal("Lost at WalkingGroundAtUsePoint; repairs: [south box] Proved; needed: none; in every repair: south box; proofs: hold", Say(s, r, u));
        Assert.Equal($"complete False; UndoNotPerformed \"{s.Sub(NotAssessedReason.Of(NotAssessedCode.UndoNotPerformed, ("unit", s.Name(nb)), ("target", s.Name(c1)), ("why", "the test refuses it")).Sentence)}\"",
                     $"complete {u.Search!.Complete}; " + string.Join("; ", u.Search.UntestedUndos.Select(x => $"{x.Code} \"{s.Sub(x.Sentence)}\"")));
    }

    [Fact]
    public void A_repair_reached_only_in_the_generous_pass_is_likely_and_names_what_is_unknown()
    {
        // The divided hall with a beam over the north opening (underside 100 u: the generous body walks under it; the strict
        // body's top is open while the head-room row is); North and South each close an opening.
        var (s, hall, _) = DividedHall.Build("Ac6l");
        using var _s = s;
        s.F.Master.Solid(hall, new Vector3(544, 448, 100), new Vector3(32, 128, 20));
        var north = s.F.Plugin("North"); DividedHall.North(s, north, hall, "north box");
        var south = s.F.Plugin("South"); DividedHall.South(s, south, hall, "south box");
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, north, south]));
        var u = r.Uses.Single(x => s.Sub(x.Use.Target) == "chair01");
        Assert.Equal("Lost at WalkingGroundAtUsePoint; repairs: [north box] Likely or [south box] Proved; needed: none; in every repair: south box; proofs: hold", Say(s, r, u));
        // the strict pass stops at the beam: no NPC tied to the chair, so whether NPCs walk under it is the unknown
        Assert.Equal(NotAssessedCode.NpcNoneTiedToUse, u.Repairs.Single(x => x.Strength == RepairStrength.Likely).Unknown?.Code);
    }

    [Fact]
    public void The_budget_stops_the_search_and_the_row_says_where_with_the_repairs_found_so_far()
    {
        var (s, _, north, south) = AccessCase6AlternativesTests.BuildTwoPieces();
        using var _s = s;
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, north, south], limits: AccessLimits.Default with { MeasurementsPerCell = 1, ContinuedMeasurementsPerCell = 2 }));
        var u = r.Uses.Single(x => s.Sub(x.Use.Target) == "chair01");
        Assert.Equal("Lost at WalkingGroundAtUsePoint; tried 2; complete False; budget stops 1; stop said: True",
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
        copy.Navmesh(hall, s.HallNavWithDoor((x, y) => x > 512 && x < 576));
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, strip, copy]));
        var u = Use(r, chairs[0]);
        Assert.Equal("Lost at WalkingGroundAtUsePoint; repairs: [navmesh Hall] Proved; needed: navmesh Hall; in every repair: none; proofs: hold", Say(s, r, u));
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
        Assert.Equal("Lost at WalkingGroundAtUsePoint; repairs: [crate] Proved; needed: crate; in every repair: none; proofs: hold; undo ReferencePutBack",
                     Say(s, r, u) + "; undo " + string.Join(", ", u.Search!.Candidates.Select(x => x.Undo)));
    }

    [Fact]
    public void Candidates_are_tried_those_the_earlier_way_touched_first_then_the_reach_as_it_is_now_then_the_rest()
    {
        // The divided hall with a pen before its closed north opening; the chair is reached by the south. South closes that
        // way (the box touches what the earlier setup reached). Open takes the pen's wall away and Inner puts a small box in the
        // pen (only the reach as it is now touches it). Aaa's box stands outside the hall.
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
        Assert.Equal("south box, inner box, far box", string.Join(", ", u.Search!.Candidates.Select(x => s.Sub(x.FormKey)).Where(x => x != "pen wall")));
    }

    [Fact]
    public void Putting_the_target_back_is_a_repair_only_where_the_use_then_works_and_the_box_is_not_called_needed_beside_it()
    {
        // Both also moves the chair 4 units: put back it is still out of reach, and the box is not the only change
        var (s, hall, chair) = DividedHall.Build("Ac6t");
        using var _s = s;
        DividedHall.North(s, s.F.Master, hall, "master box");
        var both = s.F.Plugin("Both"); DividedHall.South(s, both, hall, "south box");
        both.Move(chair, chair.Position + new Vector3(4, 0, 0));
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, both]));
        var u = r.Uses.Single(x => s.Sub(x.Use.Target) == "chair01");
        Assert.Equal("Lost at WalkingGroundAtUsePoint; repairs: [south box] Proved; needed: none; in every repair: south box; proofs: hold; tried chair01, south box",
                     Say(s, r, u) + "; tried " + string.Join(", ", u.Search!.Candidates.Select(x => s.Sub(x.FormKey)).Order(StringComparer.Ordinal)));
    }

    [Fact]
    public void Putting_the_target_back_where_its_body_room_is_taken_is_a_repair_only_together_with_what_takes_it()
    {
        // The master's chair stands in the open; Mover puts it in the north-east corner, Walls closes the corner, and Block's
        // enclosure (case 2b's) stands where the chair was: put back alone, an NPC walks up to it and has no room to sit;
        // put back with the enclosure undone, the chair works.
        var s = new Scene("Ac6r");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 320, 320, 256)[0];
        var mover = s.F.Plugin("Mover"); mover.Move(chair, new Vector3(960, 440, 0));
        var walls = LossBeforeMod.CornerWalls(s, hall);
        var block = s.F.Plugin("Block"); s.L(block.Solid(hall, new Vector3(320, 256, 0), new Vector3(370, 370, 256)), "enclosure");
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, mover, walls, block]));
        var u = Use(r, chair);
        Assert.Equal("Lost at WalkingGroundAtUsePoint; repairs: [enclosure + chair01] Proved or [wall] Proved; needed: none; in every repair: none; proofs: hold; tried chair01, enclosure, wall",
                     Say(s, r, u) + "; tried " + string.Join(", ", u.Search!.Candidates.Select(x => s.Sub(x.FormKey)).Order(StringComparer.Ordinal)));
    }

    [Fact]
    public void Putting_the_target_back_is_no_repair_where_an_NPC_gets_to_it_and_cannot_use_it_and_nothing_is_built_on_that()
    {
        // As above, but what stands by the chair's old place is a thin post in the way of the body at its front: put back, the
        // chair's ground is reached, which is the step that was lost, and an NPC has no room to sit. That is no repair. The
        // chair and the post together are not offered either: with the chair alone put back the lost step is not out of reach,
        // so the pair would have no proof.
        var s = new Scene("Ac6p");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 320, 320, 256)[0];
        var mover = s.F.Plugin("Mover"); mover.Move(chair, new Vector3(960, 440, 0));
        var walls = LossBeforeMod.CornerWalls(s, hall);
        var block = s.F.Plugin("Block"); s.L(block.Solid(hall, new Vector3(338, 208, 0), new Vector3(4, 4, 256)), "post");
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, mover, walls, block]));
        var u = Use(r, chair);
        Assert.Equal("Lost at WalkingGroundAtUsePoint; repairs: [wall] Proved; needed: none; in every repair: wall; proofs: hold; tried chair01, post, wall",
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
