using SkyWright.Engine;
using Xunit;
using static SkyWright.Engine.Tests.Access.Findings.ResultBuilder;

namespace SkyWright.Engine.Tests.Access.Findings;

/// <summary>Plan 2.9's grouping rules (with 9.4, 13.5 and 13.35 (6)), each on hand-built results: one broken route is one
/// warning however many uses it strands.</summary>
public class AccessCausesTests
{
    static readonly RepairUnit Hall = Nav("000D01"), Cupboard = Ref("000B07", "Cupboard.esp"), BoxA = Ref("000B01"), BoxB = Ref("000B02"), BoxC = Ref("000B03");
    static AccessUse Chair(int i) => Npc($"000A{i:00}");

    static AccessFindings Group(params AccessCheckResult[] results) { var f = AccessCauses.Findings(results); LossPlaces.Check(f, results); return f; }

    [Fact]
    public void One_unit_in_every_verified_repair_of_20_uses_is_one_finding_with_20_impacts()
    {
        var b = Npcs();
        for (int i = 1; i <= 20; i++) b.Lost(Chair(i), new Rep([Hall], Restores: [Edge(1, 2)]));
        var f = Group(b.Build());
        var finding = Assert.Single(f.Findings);
        Assert.Equal(FindingShape.OneUnit, finding.Shape);
        Assert.Equal(Hall.Identity, Assert.Single(finding.Units).Identity);
        Assert.Equal(20, finding.Impacts.Count);
        Assert.All(finding.Impacts, i => Assert.Equal((Hall.FormKey, 1, 0), (i.RepairedBy, i.ListedUnder, i.AlsoNeeds.Count)));
        Assert.Equal(20, f.Rows.Count);
        Assert.All(f.Rows, r => Assert.Equal((finding.FindingId, Hall.FormKey), (r.FindingId, r.Cause)));
    }

    [Fact]
    public void A_use_that_also_needs_a_second_unit_is_listed_under_the_first_and_the_second_has_its_own_finding()
    {
        var b = Npcs();
        for (int i = 1; i <= 20; i++)
            if (i == 7) b.Lost(Chair(i), new Rep([Hall, Cupboard], Needed: [Hall, Cupboard]));
            else b.Lost(Chair(i), R(Hall));
        var f = Group(b.Build());
        Assert.Equal(2, f.Findings.Count);
        var route = Of(f, Hall);
        var local = Of(f, Cupboard);
        Assert.Equal(20, route.Impacts.Count);
        var seven = Assert.Single(route.Impacts.Where(i => i.Use == Chair(7)));
        Assert.Equal($"{Hall.FormKey} + {Cupboard.FormKey}", seven.RepairedBy);
        Assert.Equal(Cupboard.Identity, Assert.Single(seven.AlsoNeeds).Identity);
        Assert.Equal(2, seven.ListedUnder);
        var own = Assert.Single(local.Impacts);
        Assert.Equal((Chair(7), 2, Hall.Identity), (own.Use, own.ListedUnder, Assert.Single(own.AlsoNeeds).Identity));
        // the two warnings name each other; the use is counted once (rows: 19 + 2 for chair07)
        Assert.Equal([local.FindingId], route.RefersTo);
        Assert.Equal([route.FindingId], local.RefersTo);
        Assert.Equal(21, f.Rows.Count);
        Assert.Equal(20, f.Rows.Select(r => AccessIdentity.Use(r.Use)).Distinct().Count());
    }

    [Fact]
    public void Also_needs_is_said_only_where_needed_is_proved()
    {
        var f = Group(Npcs().Lost(Chair(1), R(Hall)).Lost(Chair(7), new Rep([Hall, Cupboard], Needed: [Hall])).Build());
        Assert.Empty(Assert.Single(Of(f, Hall).Impacts.Where(i => i.Use == Chair(7))).AlsoNeeds);
        Assert.Equal(Hall.Identity, Assert.Single(Assert.Single(Of(f, Cupboard).Impacts).AlsoNeeds).Identity);
    }

    [Fact]
    public void Two_independent_needed_repairs_are_two_warnings_that_refer_to_each_other_also_from_one_plugin()
    {
        // chair01 needs both boxes (one plugin made both); chair02 is reopened by box A alone, chair03 by box B alone
        var f = Group(Npcs().Lost(Chair(1), new Rep([BoxA, BoxB], Needed: [BoxA, BoxB])).Lost(Chair(2), R(BoxA)).Lost(Chair(3), R(BoxB)).Build());
        var a = Of(f, BoxA);
        var b = Of(f, BoxB);
        Assert.Equal(2, f.Findings.Count);
        Assert.Equal(BoxA.Plugin, BoxB.Plugin);
        Assert.Equal([b.FindingId], a.RefersTo);
        Assert.Equal([a.FindingId], b.RefersTo);
        Assert.Equal(2, Assert.Single(a.Impacts.Where(i => i.Use == Chair(1))).ListedUnder);
    }

    [Fact]
    public void A_pair_of_units_both_needed_by_the_same_uses_is_two_warnings_that_do_not_refer_to_each_other()
    {
        // the fixture case Ag4 expects no "refers to" between the two boxes of one pair (same uses on both)
        var f = Group(Npcs().Lost(Chair(1), new Rep([BoxA, BoxB], Needed: [BoxA, BoxB])).Build());
        Assert.Equal(2, f.Findings.Count);
        Assert.All(f.Findings, x => Assert.Empty(x.RefersTo));
        Assert.All(f.Findings, x => Assert.Equal(2, Assert.Single(x.Impacts).ListedUnder));
        // listed twice, counted once
        Assert.Equal((1, 0, 0), LossPlaces.Check(f, Npcs().Lost(Chair(1), new Rep([BoxA, BoxB], Needed: [BoxA, BoxB])).Build()));
    }

    [Fact]
    public void Each_impact_of_a_pair_both_needed_identifies_the_other_changes_warning_both_ways()
    {
        // codex 18:20 on Ag4: "also needs" names the other change's warning, so the two can be linked
        var f = Group(Npcs().Lost(Chair(1), new Rep([BoxA, BoxB], Needed: [BoxA, BoxB])).Build());
        var a = Of(f, BoxA); var b = Of(f, BoxB);
        Assert.Equal([b.FindingId], Assert.Single(a.Impacts).AlsoNeedsFindings);
        Assert.Equal([a.FindingId], Assert.Single(b.Impacts).AlsoNeedsFindings);
        Assert.Equal([b.FindingId], Assert.Single(a.Impacts).RepairedWith);
        Assert.Equal([a.FindingId], Assert.Single(b.Impacts).RepairedWith);
    }

    static readonly RepairUnit Box = Ref("000B11", "Box.esp"), North = Ref("000E01", "Doors.esp"), South = Ref("000E02", "Doors.esp");
    static readonly RepairUnit East = Ref("000E03", "Doors.esp"), West = Ref("000E04", "Doors.esp"), Pillar = Ref("000B12", "Pillar.esp");

    static string[][] Choice(AccessFinding f) => f.Alternatives.Select(x => x.Select(u => u.Identity).ToArray()).ToArray();

    [Fact]
    public void A_choice_of_three_doors_after_the_common_box_is_one_joint_warning_of_three()
    {
        // 13.117 A (1)
        var f = Group(Npcs().Lost(Chair(1), R(Box, North), R(Box, South), R(Box, East)).Build());
        Assert.Equal(2, f.Findings.Count);
        var box = Of(f, Box);
        var doors = Assert.Single(f.Findings.Where(x => x.Shape == FindingShape.Alternatives));
        Assert.Equal([[North.Identity], [South.Identity], [East.Identity]], Choice(doors));
        Assert.Equal([North.Identity, South.Identity, East.Identity], doors.Units.Select(u => u.Identity));
        Assert.Equal((2, 2), (Assert.Single(box.Impacts).ListedUnder, Assert.Single(doors.Impacts).ListedUnder));
        Assert.Equal([doors.FindingId], box.Impacts[0].AlsoNeedsFindings);
    }

    [Fact]
    public void An_alternative_of_two_edits_together_keeps_them_as_one_set_once_the_common_box_is_out()
    {
        // 13.117 A (2): {box, north door} or {box, east door + west door}
        var f = Group(Npcs().Lost(Chair(1), R(Box, North), R(Box, East, West)).Build());
        Assert.Equal(2, f.Findings.Count);
        var box = Of(f, Box);
        var doors = Assert.Single(f.Findings.Where(x => x.Shape == FindingShape.Alternatives));
        Assert.Equal([[North.Identity], [East.Identity, West.Identity]], Choice(doors));
        Assert.Single(box.Units);
        Assert.Equal([box.FindingId], Assert.Single(doors.Impacts).RepairedWith);
    }

    [Fact]
    public void A_use_listed_under_three_changes_is_counted_once()
    {
        // 13.117 A (3): {box, pillar, north door} or {box, pillar, south door}: the box, the pillar and the choice of doors
        var b = Npcs().Lost(Chair(1), R(Box, Pillar, North), R(Box, Pillar, South));
        var f = Group(b.Build());
        Assert.Equal(3, f.Findings.Count);
        Assert.All(f.Findings, x => Assert.Equal(3, Assert.Single(x.Impacts).ListedUnder));
        var doors = Assert.Single(f.Findings.Where(x => x.Shape == FindingShape.Alternatives));
        Assert.Equal([[North.Identity], [South.Identity]], Choice(doors));
        Assert.Equal([Of(f, Box).FindingId, Of(f, Pillar).FindingId], doors.Impacts[0].RepairedWith);
        var t = AccessJoin.Join(Receipt(b.Build()), Receipt(Players().Build()), []).Totals;
        Assert.Equal((3, 1, 1, 1), (t.Warnings, t.LostUses, t.NpcImpacts, t.ListedUnderSeveral));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void A_unit_in_every_repair_of_a_choice_gets_its_own_warning_and_the_choice_that_remains_is_one_joint_warning(bool boxNeeded)
    {
        // codex 18:20 (a), (c): the chair's repairs are {box, north door} or {box, south door}
        RepairUnit[]? needed = boxNeeded ? [Box] : null;
        var f = Group(Npcs().Lost(Chair(1), new Rep([Box, North], Needed: needed), new Rep([Box, South], Needed: needed)).Build());
        Assert.Equal(2, f.Findings.Count);
        var box = Of(f, Box);
        var doors = Assert.Single(f.Findings.Where(x => x.Shape == FindingShape.Alternatives));
        Assert.Equal((FindingShape.OneUnit, Box.Identity), (box.Shape, Assert.Single(box.Units).Identity));
        Assert.Equal([North.Identity, South.Identity], doors.Units.Select(u => u.Identity));
        // the choice that remains, as units (13.116 ruling 3); the box's warning is no choice
        Assert.Equal([[North.Identity], [South.Identity]], doors.Alternatives.Select(x => x.Select(u => u.Identity).ToArray()).ToArray());
        Assert.Empty(box.Alternatives);
        var bi = Assert.Single(box.Impacts); var di = Assert.Single(doors.Impacts);
        Assert.Equal((2, 2), (bi.ListedUnder, di.ListedUnder));
        // the box's impact also needs one of the doors (each repair's proof shows the box alone does not reopen it)
        Assert.Equal([doors.FindingId], bi.AlsoNeedsFindings);
        Assert.Empty(bi.AlsoNeeds);
        // the doors' impact names the box as needed only where the check proved it
        Assert.Equal(boxNeeded ? [Box.Identity] : [], di.AlsoNeeds.Select(u => u.Identity));
        Assert.Equal(boxNeeded ? [box.FindingId] : [], di.AlsoNeedsFindings);
        // linked both ways whether or not the box is proved needed
        Assert.Equal([doors.FindingId], bi.RepairedWith);
        Assert.Equal([box.FindingId], di.RepairedWith);
        Assert.Equal($"[{Box.FormKey} + {North.FormKey}] or [{Box.FormKey} + {South.FormKey}]", di.RepairedBy);
        Assert.Equal(box.FindingId, f.Rows.Single(r => r.Cause == Box.Cause).FindingId);
        Assert.All(f.Rows.Where(r => r.Cause != Box.Cause), r => Assert.Equal(doors.FindingId, r.FindingId));
        var t = AccessJoin.Join(Receipt(Npcs().Lost(Chair(1), new Rep([Box, North], Needed: needed), new Rep([Box, South], Needed: needed)).Build()), Receipt(Players().Build()), []).Totals;
        Assert.Equal((2, 1, 1, 1), (t.Warnings, t.LostUses, t.NpcImpacts, t.ListedUnderSeveral));
    }

    [Fact]
    public void A_use_repaired_by_the_doors_alone_joins_the_same_joint_warning_and_not_the_box()
    {
        // codex 18:20 (b): a second chair whose repairs are {north door} or {south door}
        var f = Group(Npcs().Lost(Chair(1), new Rep([Box, North]), new Rep([Box, South])).Lost(Chair(2), R(North), R(South)).Build());
        Assert.Equal(2, f.Findings.Count);
        var box = Of(f, Box);
        var doors = Assert.Single(f.Findings.Where(x => x.Shape == FindingShape.Alternatives));
        Assert.Equal([AccessIdentity.Use(Chair(1)), AccessIdentity.Use(Chair(2))], doors.Impacts.Select(i => AccessIdentity.Use(i.Use)));
        Assert.Equal([AccessIdentity.Use(Chair(1))], box.Impacts.Select(i => AccessIdentity.Use(i.Use)));
        var second = doors.Impacts.Single(i => i.Use == Chair(2));
        Assert.Equal(1, second.ListedUnder);
        Assert.Empty(second.RepairedWith);
        Assert.Equal($"[{North.FormKey}] or [{South.FormKey}]", second.RepairedBy);
        // the two warnings share chair 1 and list different uses: they refer to each other
        Assert.Equal([doors.FindingId], box.RefersTo);
        Assert.Equal([box.FindingId], doors.RefersTo);
    }

    [Fact]
    public void Alternatives_that_reopen_the_same_uses_are_one_joint_finding_naming_each_once()
    {
        var f = Group(Npcs().Lost(Chair(1), R(BoxA), R(BoxB, BoxC)).Lost(Chair(2), R(BoxA), R(BoxB, BoxC)).Build(),
                      Players().Lost(Player("000A01"), R(BoxA), R(BoxB, BoxC)).Lost(Player("000A02"), R(BoxA), R(BoxB, BoxC)).Build());
        var joint = Assert.Single(f.Findings);
        Assert.Equal(FindingShape.Alternatives, joint.Shape);
        Assert.Equal([BoxA.Identity, BoxB.Identity, BoxC.Identity], joint.Units.Select(u => u.Identity));
        Assert.Equal(4, joint.Impacts.Count);
        Assert.All(joint.Impacts, i => Assert.Equal($"[{BoxA.FormKey}] or [{BoxB.FormKey} + {BoxC.FormKey}]", i.RepairedBy));
        // a row per (use, unit) for every alternative unit
        Assert.Equal(12, f.Rows.Count);
        Assert.All(f.Rows, r => Assert.Equal(joint.FindingId, r.FindingId));
    }

    [Fact]
    public void A_repair_that_reopens_a_strict_subset_of_a_warnings_uses_is_listed_under_it_not_a_warning_of_its_own()
    {
        // 13.35 (6): box A reopens chairs 1 and 2; box B reopens chair 1 only
        var f = Group(Npcs().Lost(Chair(1), R(BoxA), R(BoxB)).Lost(Chair(2), R(BoxA)).Build());
        var w = Assert.Single(f.Findings);
        Assert.Equal(BoxA.Identity, Assert.Single(w.Units).Identity);
        var p = Assert.Single(w.PartialRepairs);
        Assert.Equal((BoxB.Identity, AccessIdentity.Use(Chair(1))), (Assert.Single(p.Units).Identity, Assert.Single(p.Uses)));
        Assert.Equal(3, f.Rows.Count);
        Assert.All(f.Rows, r => Assert.Equal(w.FindingId, r.FindingId));
    }

    [Fact]
    public void Repairs_whose_uses_overlap_without_one_containing_the_other_are_separate_warnings_that_refer_to_each_other()
    {
        var f = Group(Npcs().Lost(Chair(1), R(BoxA)).Lost(Chair(2), R(BoxA), R(BoxB)).Lost(Chair(3), R(BoxB)).Build());
        Assert.Equal(2, f.Findings.Count);
        Assert.Equal([Of(f, BoxB).FindingId], Of(f, BoxA).RefersTo);
        Assert.Equal(2, Assert.Single(Of(f, BoxA).Impacts.Where(i => i.Use == Chair(2))).ListedUnder);
    }

    [Fact]
    public void A_local_blocker_stays_its_own_finding_also_on_a_target_with_a_broken_route()
    {
        var f = Group(Npcs().Lost(Chair(6), R(Hall)).Lost(Chair(7), new Rep([Hall, Cupboard], Needed: [Hall, Cupboard])).Build());
        var local = Of(f, Cupboard);
        Assert.Equal(FindingShape.OneUnit, local.Shape);
        Assert.Single(local.Units);
        Assert.NotEqual(Of(f, Hall).FindingId, local.FindingId);
    }

    [Fact]
    public void Out_of_reach_with_its_masters_alone_is_counted_and_listed_without_a_warning_only_with_its_proof()
    {
        var outcome = new AccessOutcome(AccessOutcomeKind.OutOfReachWithItsMastersAlone, AccessStep.WalkingGroundAtUsePoint, Mod: "Walls.esp");
        var proven = Npcs().Add(Chair(1), outcome, [R(BoxA)], AccessPreviousState.MastersAlone("Walls.esp")).Build();
        Assert.Empty(Group(proven).Findings);
        Assert.Empty(Group(proven).Rows);
        var join = AccessJoin.Join(Receipt(proven), Receipt(Players().Build()), []);
        Assert.Equal((0, 0, 1), (join.Totals.Warnings, join.Totals.LostUses, join.Totals.InsideOneMod));
        Assert.Equal(Chair(1), Assert.Single(join.NotLost).Use);

        // the same claim decided against the whole previous load order, or against another mod's masters, is a clash
        foreach (var prev in new[] { AccessPreviousState.OfArm(AccessArms.WithoutSelection), AccessPreviousState.MastersAlone("Other.esp") })
        {
            var clash = Npcs().Add(Chair(1), outcome, [R(BoxA)], prev).Build();
            Assert.Single(Group(clash).Findings);
            Assert.Equal(0, AccessJoin.Join(Receipt(clash), Receipt(Players().Build()), []).Totals.InsideOneMod);
        }
    }

    [Fact]
    public void A_lost_use_with_no_isolated_cause_is_a_row_with_cause_unknown_grouped_with_nothing()
    {
        var f = Group(Npcs().Lost(Chair(1)).Lost(Chair(2)).Lost(Chair(3), R(BoxA)).Build());
        Assert.Single(f.Findings);
        var unknown = f.Rows.Where(r => r.Cause == AccessIdentity.UnknownCause).OrderBy(r => r.Identity, StringComparer.Ordinal).ToList();
        Assert.Equal([AccessIdentity.Row(Chair(1), null), AccessIdentity.Row(Chair(2), null)], unknown.Select(r => r.Identity));
        Assert.All(unknown, r => Assert.Null(r.FindingId));
        Assert.All(unknown, r => Assert.EndsWith("|unknown", r.Identity));
    }

    [Fact]
    public void A_lead_never_forms_or_absorbs_a_finding()
    {
        // chair02's only repair of box A is likely: its row keeps the cause unknown and it is no impact of box A's proven warning; after output (turn 20): chairs 02 and 03 have warnings of their own that name
        // nothing as proved
        var f = Group(Npcs().Lost(Chair(1), R(BoxA)).Lost(Chair(2), new Rep([BoxA], Likely: true)).Lost(Chair(3), new Rep([BoxB], Likely: true)).Build());
        var w = Assert.Single(f.Findings, x => x.Shape != FindingShape.LikelyOnly);
        Assert.Equal(Chair(1), Assert.Single(w.Impacts).Use); Assert.Null(w.LikelyRepairs);
        Assert.Equal([Chair(2).Target, Chair(3).Target], f.Findings.Where(x => x.Shape == FindingShape.LikelyOnly).Select(x => Assert.Single(x.Impacts).Use.Target).Order(StringComparer.Ordinal));
        Assert.Equal(2, f.Rows.Count(r => r.Cause == AccessIdentity.UnknownCause));
    }

    [Fact]
    public void A_repair_whose_proof_does_not_hold_groups_nothing()
    {
        var f = Group(Npcs().Lost(Chair(1), R(BoxA)).Lost(Chair(2), new Rep([BoxA], BrokenProof: true)).Build());
        Assert.Equal(Chair(1), Assert.Single(Assert.Single(f.Findings).Impacts).Use);
        Assert.Null(Assert.Single(f.Rows.Where(r => r.Use == Chair(2))).FindingId);
        // a result that names no configuration proves nothing
        var none = Group(new ResultBuilder(AccessCheckKind.NpcAccess, noConfiguration: true).Lost(Chair(1), R(BoxA)).Build());
        Assert.Empty(none.Findings);
        Assert.Equal(AccessIdentity.UnknownCause, Assert.Single(none.Rows).Cause);
    }

    [Fact]
    public void Distance_record_cell_and_mod_never_group()
    {
        // two uses in one cell, both blocked by boxes from one plugin, each by its own box: two findings
        var f = Group(Npcs().Lost(Chair(1), R(BoxA)).Lost(Chair(2), R(BoxB)).Build());
        Assert.Equal(2, f.Findings.Count);
        Assert.All(f.Findings, x => Assert.Empty(x.RefersTo));
    }

    [Fact]
    public void Two_breaks_shown_apart_in_one_navmesh_record_are_two_warnings_and_breaks_not_shown_apart_are_one_not_separated()
    {
        var apart = Group(Npcs().Lost(Chair(1), new Rep([Hall], Restores: [Edge(1, 2)])).Lost(Chair(2), new Rep([Hall], Restores: [Edge(5, 6)])).Build());
        Assert.Equal(["1 impact at " + Edge(1, 2).Key, "1 impact at " + Edge(5, 6).Key],
                     apart.Findings.Select(f => $"{f.Impacts.Count} impact at {Assert.Single(f.LostConnections).Key}").Order(StringComparer.Ordinal));
        Assert.All(apart.Findings, f => Assert.Equal(FindingShape.OneUnit, f.Shape));

        var shared = Group(Npcs().Lost(Chair(1), new Rep([Hall], Restores: [Edge(1, 2)])).Lost(Chair(2), new Rep([Hall], Restores: [Edge(1, 2), Edge(5, 6)])).Build());
        var one = Assert.Single(shared.Findings);
        Assert.Equal(FindingShape.OneUnit, one.Shape);
        Assert.Equal(Edge(1, 2).Key, Assert.Single(one.LostConnections).Key);

        // no connection saved at all: nothing proves one cause
        Assert.Equal(FindingShape.RecordLevelCausesNotSeparated, Assert.Single(Group(Npcs().Lost(Chair(1), R(Hall)).Lost(Chair(2), R(Hall)).Build()).Findings).Shape);
        // one use alone is its own cause
        Assert.Equal(FindingShape.OneUnit, Assert.Single(Group(Npcs().Lost(Chair(1), R(Hall)).Build()).Findings).Shape);
    }

    [Fact]
    public void The_row_identity_is_kind_action_target_actor_origin_and_cause_in_that_order()
    {
        var use = Npc("000A01", origin: "000E01:Tasks.esp");
        var f = Group(Npcs().Lost(use, R(BoxA)).Build());
        Assert.Equal($"NPC-ACCESS|sit|000A01:Chairs.esp|npcs-in-room|000E01:Tasks.esp|{BoxA.FormKey}", Assert.Single(f.Rows).Identity);
    }

    static AccessCheckResult[] Mixed(bool reversed)
    {
        var chairs = Enumerable.Range(1, 8).ToList();
        if (reversed) chairs.Reverse();
        var n = Npcs();
        foreach (int i in chairs)
            switch (i % 4)
            {
                case 0: n.Lost(Chair(i), R(Hall)); break;
                case 1: n.Lost(Chair(i), new Rep([Hall, Cupboard], Needed: [Hall, Cupboard])); break;
                case 2: n.Lost(Chair(i), R(BoxA), R(BoxB, BoxC)); break;
                default: n.Lost(Chair(i)); break;
            }
        var p = Players().Lost(Player("000A01"), R(BoxA), R(BoxB, BoxC)).Lost(Player("000A04"), R(Hall));
        return reversed ? [p.Build(), n.Build()] : [n.Build(), p.Build()];
    }

    [Fact]
    public void Findings_and_rows_are_byte_identical_for_the_same_input_in_any_order()
    {
        string a = Dump(AccessCauses.Findings(Mixed(false))), b = Dump(AccessCauses.Findings(Mixed(true)));
        Assert.Equal(a, b);
        Assert.Contains("Alternatives", a);
    }

    [Fact]
    public void An_unrelated_use_added_changes_no_finding_id_and_no_row_identity()
    {
        var before = AccessCauses.Findings(Mixed(false));
        var more = Mixed(false);
        var extra = Npcs().Lost(Npc("000A99"), R(Ref("000B99", "Else.esp"))).Build();
        var after = AccessCauses.Findings([more[0] with { Uses = [.. more[0].Uses, .. extra.Uses], Measurements = [.. more[0].Measurements, .. extra.Measurements] }, more[1]]);
        Assert.Equal(before.Findings.Count + 1, after.Findings.Count);
        foreach (var x in before.Findings) Assert.Equal(Dump(x), Dump(Assert.Single(after.Findings.Where(y => y.FindingId == x.FindingId))));
        Assert.Subset(after.Rows.Select(r => r.Identity).ToHashSet(), before.Rows.Select(r => r.Identity).ToHashSet());
    }

    [Fact]
    public void Uses_and_warnings_are_counted_apart()
    {
        var join = AccessJoin.Join(Receipt(Npcs().Lost(Chair(6), R(Hall)).Lost(Chair(7), new Rep([Hall, Cupboard], Needed: [Hall, Cupboard])).Lost(Chair(8)).Build()),
                                   Receipt(Players().Lost(Player("000A06"), R(Hall)).Build()), []);
        var t = join.Totals;
        Assert.Equal((2, 4, 2, 1, 1), (t.Warnings, t.LostUses, t.NpcImpacts, t.PlayerImpacts, t.ListedUnderSeveral));
    }
}
