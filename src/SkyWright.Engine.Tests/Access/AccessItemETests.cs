using SkyWright.Engine;
using Xunit;
using S = SkyWright.Engine.AccessStep;
using P = SkyWright.Engine.AccessPass;
using M = SkyWright.Engine.AccessMeasurementStatus;

namespace SkyWright.Engine.Tests.Access.Contracts;

/// <summary>Item E of S0fix part 3: the reviewer's cases at 7894bc37 (C:/hc-runs/2026-12-19-audit-finish/wordcheck7), each
/// reproduced on that head (impl/S0fix/repro3/itemE/console-before-E.txt) and refused here.</summary>
public class AccessItemETests
{
    static readonly NotAssessedReason Search = NotAssessedReason.Of(NotAssessedCode.SearchLimit, ("place", "the hall"), ("target", "chair A"), ("rooms", "4"), ("doors", "12"));
    static readonly NotAssessedReason Stretch = NotAssessedReason.Of(NotAssessedCode.LastStretchUnmeasured, ("object", "the box"), ("target", "chair A"), ("mod", "interiors"),
                                                                     ("width", "22"), ("side", "left"));

    [Theory]
    [InlineData(ActorClass.Npc, S.WalkingGroundAtUsePoint, S.AimLine)]
    [InlineData(ActorClass.Player, S.StanceReached, S.BodyRoomAtEntry)]
    public void E1_one_reason_at_two_steps_reports_the_first_step_in_either_order_and_a_step_of_the_other_actor_is_refused(ActorClass c, S late, S wrong)
    {
        var forward = NotAssessedOrder.Outcome(c, [(S.Start, Search), (late, Search)]);
        var reversed = NotAssessedOrder.Outcome(c, [(late, Search), (S.Start, Search)]);
        Assert.Equal(S.Start, forward.Step);
        Assert.Equal(S.Start, reversed.Step);
        // both steps and their evidence are kept
        Assert.Equal([new AccessWithheld(late, Search)], forward.AlsoWithheldBy);
        Assert.Equal(forward.AlsoWithheldBy, reversed.AlsoWithheldBy);
        // the same reason at the same step is one report
        Assert.Empty(NotAssessedOrder.Outcome(c, [(S.Start, Search), (S.Start, Search)]).AlsoWithheldBy);
        // a duplicate at a step that is not one of this actor's is refused, whichever comes first
        Assert.Throws<ArgumentException>(() => NotAssessedOrder.Outcome(c, [(S.Start, Search), (wrong, Search)]));
        Assert.Throws<ArgumentException>(() => NotAssessedOrder.Outcome(c, [(wrong, Search), (S.Start, Search)]));
    }

    [Theory]
    [InlineData(ActorClass.Npc, S.WalkingGroundAtUsePoint, S.Completion)]
    [InlineData(ActorClass.Player, S.StanceReached, S.Completion)]
    public void E2_secondary_steps_are_kept_and_an_accessible_row_with_an_outstanding_reason_is_refused(ActorClass c, S later, S done)
    {
        var o = NotAssessedOrder.Outcome(c, [(later, Stretch), (S.Start, Search)]);
        Assert.Equal(S.Start, o.Step);
        Assert.Equal([new AccessWithheld(later, Stretch)], o.AlsoWithheldBy);
        Assert.Null(o.Problem());
        var accessible = new AccessOutcome(AccessOutcomeKind.Accessible, done) { AlsoWithheldBy = o.AlsoWithheldBy };
        Assert.Equal("an outcome of the kind Accessible carries 1 outstanding reason(s); only a not-assessed outcome is withheld by reasons", accessible.Problem());
        Assert.NotNull((accessible with { Kind = AccessOutcomeKind.Lost }).Problem());
        Assert.Null((accessible with { AlsoWithheldBy = [] }).Problem());
    }

    [Fact]
    public void E3_worked_together_is_refused_over_a_contradictory_strict_measurement()
    {
        var a = new RepairUnit(RepairUnitKind.PlacedReference, "000B01:A.esp", "A.esp", UndoKind.ReferenceRemoved);
        var key = AccessIdentity.Use(new AccessUse(AccessCheckKind.NpcAccess, "sit", "000D01:A.esp", "000E01:A.esp", "000E02:A.esp"));
        var first = new AccessMeasurement("old", key, "ordinary", "hash", AccessArms.Combined, AccessPreviousState.OfArm(AccessArms.WithoutSelection).Key, [], P.Generous, M.Completed, S.Start);
        var back = first with { Id = "after", Pass = P.Strict, Undone = [a], LastStep = S.Completion };
        var claim = new AccessWorkedTogether(key, "ordinary", S.Completion, [a], back.Id);
        Assert.Null(claim.ProofProblem(new AccessMeasurementTable("hash", [first, back])));
        Assert.Equal("The saved measurements after and sameundo undo the same units with the same setup and give conflicting results, so no proof over them holds.",
                     claim.ProofProblem(new AccessMeasurementTable("hash", [first, back, back with { Id = "sameundo", LastStep = S.Start }])));
    }

    [Fact]
    public void E4_a_mod_name_with_a_comma_does_not_collide_with_two_mods()
    {
        var together = AccessPreviousState.ModsOwnArm("Cities,Interiors");
        var apart = AccessPreviousState.ModsOwnArm("Cities", "Interiors");
        Assert.NotEqual(together.Key, apart.Key);
        Assert.Equal(["cities,interiors"], AccessPreviousState.Parse(together.Key)!.Mods);
        Assert.Equal(["cities", "interiors"], AccessPreviousState.Parse(apart.Key)!.Mods);
        Assert.Null(AccessPreviousState.Parse("i:mod:6:cities;mod:9:interiors"));
        Assert.Null(AccessPreviousState.Parse("i:cities,interiors"));
        Assert.Equal(["a;b:c"], AccessPreviousState.Parse(AccessPreviousState.ModsOwnArm("a;b:c").Key)!.Mods);
    }

    [Fact]
    public void E5_a_player_use_with_the_npc_class_and_an_npc_use_with_the_player_are_refused()
    {
        Assert.Null(AccessIdentity.ParseUse("PLAYER-ACCESS|sit|000D01:A.esp|npcs-in-room|-"));
        Assert.Null(AccessIdentity.ParseUse("PLAYER-ACCESS|sit|000D01:A.esp|000E01:A.esp|-"));
        Assert.Null(AccessIdentity.ParseUse("NPC-ACCESS|sit|000D01:A.esp|player|-"));
        Assert.NotNull(AccessIdentity.ParseUse("PLAYER-ACCESS|sit|000D01:A.esp|player|-"));
        Assert.NotNull(AccessIdentity.ParseUse("NPC-ACCESS|sit|000D01:A.esp|npcs-in-room|-"));
        Assert.Throws<ArgumentException>(() => AccessIdentity.Use(new AccessUse(AccessCheckKind.NpcAccess, "sit", "000D01:A.esp", AccessActors.Player)));
    }

    [Fact]
    public void E6_one_mesh_file_spelled_with_and_without_its_meshes_folder_is_one_cause()
    {
        var cause = RepairUnit.MeshFile("test", "meshes/chair.nif").Cause;
        foreach (var spelling in new[] { "chair.nif", "Chair.NIF", "\\meshes\\chair.nif", "MESHES\\Chair.nif", "/Meshes/chair.nif" })
        {
            Assert.Equal(cause, RepairUnit.MeshFile("test", spelling).Cause);
            Assert.Equal(RepairUnit.MeshFile("test", "meshes/chair.nif").Identity, RepairUnit.MeshFile("test", spelling).Identity);
        }
        Assert.Equal("mesh:chair.nif", cause);
        // the shape dependencies use the same owner
        Assert.Equal(new ShapeDependency("chair.nif", "M.bsa", "01").Path, new ShapeDependency("/Meshes/Chair.nif", "M.bsa", "01").Path);
    }

    [Fact]
    public void E7_a_blocked_flagged_side_with_another_side_open_is_not_enclosed_and_only_a_physical_enclosure_is_a_loss()
    {
        // a front-only chair with its front blocked and its left open (the 100 by 34 box layout): not enclosed, which earns no step
        Assert.Equal(AccessSeatSides.Verdict.NotEnclosed, AccessSeatSides.Of(new Dictionary<string, SeatSideOpening>
            { ["front"] = SeatSideOpening.Closed, ["back"] = SeatSideOpening.Closed, ["left"] = SeatSideOpening.Open, ["right"] = SeatSideOpening.Closed }));
        // every side physically enclosed (the 370 by 370 box layout), whatever the flags allow
        Assert.Equal(AccessSeatSides.Verdict.Lost, AccessSeatSides.Of(new Dictionary<string, SeatSideOpening>
            { ["front"] = SeatSideOpening.Closed, ["left"] = SeatSideOpening.Closed, ["right"] = SeatSideOpening.Closed, ["back"] = SeatSideOpening.Closed }));
        Assert.Equal(AccessSeatSides.Verdict.InBetween, AccessSeatSides.Of(new Dictionary<string, SeatSideOpening>
            { ["front"] = SeatSideOpening.Closed, ["back"] = SeatSideOpening.Closed, ["left"] = SeatSideOpening.Narrowed, ["right"] = SeatSideOpening.Closed }));
        var open = AccessSentences.SeatFrontBlockedSideOpen("the box", "chair A", "left");
        var closed = AccessSentences.SeatEverySideClosed("chair A", "the box");
        Assert.Contains("100 by 34 unit box", open.StillOpen);
        Assert.Contains("370 by 370 unit box", closed.StillOpen);
        Assert.StartsWith("chair A is enclosed on every side", closed.Established);
        foreach (var x in new[] { open, closed, Stretch.Words }) { Assert.Null(AccessWording.Problem(x)); Assert.Contains("one chair tested in the lab", x.StillOpen); }
    }

    [Fact]
    public void E8_both_reason_shapes_survive_the_saved_format_and_an_earlier_row_without_values_reads_honestly()
    {
        var bracket = NotAssessedReason.Of(NotAssessedCode.PlayerBodyUnmeasured, ("target", "chest01"), ("width", "40"), ("object", "Crate"), ("passed", "30"), ("refused", "48.5"));
        var outcome = new AccessOutcome(AccessOutcomeKind.NotAssessed, S.Start, Search)
                      { AlsoWithheldBy = [new AccessWithheld(S.StanceReached, Stretch), new AccessWithheld(S.BodyRoomAtEntry, bracket)] };
        var back = AccessJson.Read<AccessOutcome>(AccessJson.Write(outcome));
        Assert.Equal(outcome.Reason, back.Reason);
        Assert.Equal(outcome.AlsoWithheldBy, back.AlsoWithheldBy);
        Assert.Equal(outcome.Step, back.Step);
        Assert.Contains("In the lab the player passed an opening of 30 units", back.AlsoWithheldBy[1].Reason.StillOpen);
        Assert.Contains("depends on how the game places the sitter", back.AlsoWithheldBy[0].Reason.StillOpen);
        foreach (var r in new[] { Search, Stretch, bracket })
        {
            var json = AccessJson.Write(r);
            Assert.Contains("\"established\"", json); Assert.Contains("\"stillOpen\"", json);
            Assert.Equal(r, AccessJson.Read<NotAssessedReason>(json));
            Assert.Equal(r.Sentence, AccessJson.Read<NotAssessedReason>(json).Sentence);
        }
        // a saved row of the use, with its two-part reason, reads back whole
        var use = new AccessUse(AccessCheckKind.PlayerAccess, "sit", "000D01:A.esp", AccessActors.Player);
        var row = new AccessRow(AccessIdentity.Row(use, null), use, AccessIdentity.UnknownCause, null, outcome, null) { PreviousState = AccessPreviousState.MastersAlone("A.esp") };
        var rowBack = AccessJson.Read<AccessRow>(AccessJson.Write(row));
        Assert.Equal(row.Identity, rowBack.Identity);
        Assert.Equal(row.Outcome.Reason, rowBack.Outcome.Reason);
        Assert.Equal("ii:a.esp", rowBack.PreviousState!.Key);

        // an earlier file: the reason as the earlier version saved it, with its object and chair and no clearance
        var earlier = AccessJson.Read<NotAssessedReason>("""{ "code": "LastStretchUnmeasured", "parts": { "object": "a box", "target": "the chair" } }""");
        Assert.Equal(NotAssessedCode.EarlierScanWithoutValues, earlier.Code);
        Assert.Equal("The earlier scan recorded a box in front of the chair. It saved no clearance, so it cannot show whether a sitter has room to sit down.", earlier.Sentence);
        Assert.Null(AccessWording.Problem(earlier.Words));
        var gap = AccessJson.Read<NotAssessedReason>("""{ "code": "NpcGapUnmeasured", "parts": {} }""");
        Assert.Equal("The earlier scan recorded a break in the navmesh on the way to the target. It saved no width, so it cannot show whether NPCs can cross it.", gap.Sentence);
        // a break saved before the floor was read for the break's own floor: its length stands, and nothing is said of a floor
        var noFloor = AccessJson.Read<NotAssessedReason>("""{ "code": "NpcGapUnmeasured", "parts": { "target": "chair07", "width": "64", "place": "Hall" } }""");
        Assert.Equal("The navmesh on the way to chair07 now has a break at Hall, 64 units long where this check crosses it. Whether NPCs walk across a break that long depends on the game's pathfinding.", noFloor.Sentence);
        var unknown = AccessJson.Read<NotAssessedReason>("""{ "code": "SomethingNew", "parts": { "x": "y" } }""");
        Assert.Equal(NotAssessedCode.EarlierScanWithoutValues, unknown.Code);
        // the earlier reading survives its own write and read
        Assert.Equal(earlier, AccessJson.Read<NotAssessedReason>(AccessJson.Write(earlier)));

        // a missing row is not a result: a saved list without the use holds no row for it, and nothing is made up
        var rows = AccessJson.Read<List<AccessRow>>(AccessJson.Write(new List<AccessRow> { row }));
        var other = AccessIdentity.Row(use with { Target = "000D02:A.esp" }, null);
        Assert.DoesNotContain(rows, r => r.Identity == other);
    }

    /// <summary>Two reasons as the version before wrote them, copied from its result files of rooms 1030B2 and 01321F: neither tells on what ground the object is named. The first is shown
    /// with what that scan did not look at; the 0 of the second also stood for an object nothing was measured of, so it is no width.</summary>
    [Fact]
    public void E9_a_solid_named_in_an_older_result_file_reads_as_one_an_earlier_scan_named()
    {
        var table = AccessJson.Read<NotAssessedReason>("""{"code": "NpcWallUnmeasured", "parts": {"mod": "COTN - Falkreath.esp", "object": "NobleTableThin01 (103221:COTN - Falkreath.esp)", "target": "FarmhouseLDoor01 (1030DB:COTN - Falkreath.esp)", "width": "156"}, "established": "NobleTableThin01 (103221:COTN - Falkreath.esp) from COTN - Falkreath.esp now stands across 156 units of the navmesh on the way to FarmhouseLDoor01 (1030DB:COTN - Falkreath.esp), and the navmesh under it is still there.", "stillOpen": "Whether NPCs find a way past it depends on how the game steers them round an object their navmesh does not avoid."}""");
        Assert.Equal((NotAssessedCode.NpcWallUnmeasured, "156"), (table.Code, table.Parts["width"]));
        Assert.Contains("the navmesh under it is still there. " + NotAssessedReason.EarlierTried + ". ", table.Sentence, StringComparison.Ordinal);
        // written again by this version it says the same
        Assert.Equal(table.Sentence, AccessJson.Read<NotAssessedReason>(AccessJson.Write(table)).Sentence);
        var axe = AccessJson.Read<NotAssessedReason>("""{"code": "NpcWallUnmeasured", "parts": {"mod": "Skyrim.esm", "object": "EnchIronWarAxeFire01 (04E884:Skyrim.esm)", "target": "CommonChair01 (039C63:Skyrim.esm)", "width": "0"}, "established": "EnchIronWarAxeFire01 (04E884:Skyrim.esm) from Skyrim.esm now stands across 0 units of the navmesh on the way to CommonChair01 (039C63:Skyrim.esm), and the navmesh under it is still there.", "stillOpen": "Whether NPCs find a way past it depends on how the game steers them round an object their navmesh does not avoid."}""");
        Assert.Equal(NotAssessedCode.EarlierScanWithoutValues, axe.Code);
        Assert.StartsWith("The earlier scan recorded EnchIronWarAxeFire01 (04E884:Skyrim.esm) in the way to CommonChair01 (039C63:Skyrim.esm)", axe.Established, StringComparison.Ordinal);
        Assert.DoesNotContain("across 0 units", axe.Sentence, StringComparison.Ordinal);
        Assert.EndsWith(" It saved no established width, so it cannot show how much of the navmesh it covers.", axe.Sentence, StringComparison.Ordinal);
    }

    /// <summary>A weakness that is known and not closed here: a saved reason carries no version, so its age is read from a part it lacks. The check never makes a reason with neither part; one made so
    /// today would be read back as an earlier scan's. When the saved form tells its version this test goes.</summary>
    [Fact]
    public void E10_known_weakness_a_reason_made_today_with_neither_part_is_read_back_as_an_earlier_scans()
    {
        var today = NotAssessedReason.Of(NotAssessedCode.NpcWallUnmeasured, ("object", "a crate"), ("mod", "A.esp"), ("target", "the chair"), ("width", "96"));
        Assert.DoesNotContain(NotAssessedReason.EarlierTried, today.Sentence, StringComparison.Ordinal);
        Assert.Contains(NotAssessedReason.EarlierTried, AccessJson.Read<NotAssessedReason>(AccessJson.Write(today)).Sentence, StringComparison.Ordinal);
    }

    /// <summary>A saved number of 0 is that number for every reason and every value, the navmesh 0 units from an entry among them. The one exception is the width across which a solid stands: an earlier version wrote 0 there for a solid it had measured
    /// nothing of.</summary>
    [Fact]
    public void E11_a_saved_0_is_a_measured_0_except_the_width_of_a_solid()
    {
        string[] numbers = ["width", "across", "height", "depth", "distance", "rooms", "doors", "count", "angle", "tried", "changes", "level", "passed", "refused", "seconds"];
        var read = new List<string>(); var not = new List<string>();
        foreach (var code in Enum.GetValues<NotAssessedCode>().Where(NotAssessedReason.IsVisible))
            foreach (string number in NotAssessedReason.Placeholders(code).Intersect(numbers))
            {
                var parts = NotAssessedReason.Placeholders(code).ToDictionary(p => p, p => p == number ? "0" : AccessContractTests.Sample(p));
                var r = NotAssessedReason.FromSaved(code.ToString(), parts); (r.Code == code && r.Parts[number] == "0" ? read : not).Add($"{code} {number}");
            }
        Assert.Equal(["NpcWallUnmeasured width"], not); Assert.Contains("EntryBandUnmeasured distance", read);
    }

    [Fact]
    public void E8_every_code_reads_back_from_its_saved_form_and_honestly_from_an_earlier_one_without_values()
    {
        foreach (var code in Enum.GetValues<NotAssessedCode>().Where(NotAssessedReason.IsVisible))
        {
            var sample = NotAssessedReason.Placeholders(code).Select(p => (p, AccessContractTests.Sample(p))).ToArray();
            // the check tells of a solid whether it met it on a way or right at the use, always one of the two: it is read back in its own words
            (string, string)[][] told = code == NotAssessedCode.NpcWallUnmeasured
                ? [[(NotAssessedReason.AtUsePart, NotAssessedReason.AtUse)], [("met", NotAssessedReason.OneWayTried)], [("met", NotAssessedReason.OneWayTriedOwn)]] : [[]];
            foreach (var also in told)
            {
                var r = NotAssessedReason.Of(code, [.. sample, .. also]);
                Assert.Equal(r, AccessJson.Read<NotAssessedReason>(AccessJson.Write(r)));
                Assert.DoesNotContain("An earlier scan named it", AccessJson.Read<NotAssessedReason>(AccessJson.Write(r)).Sentence, StringComparison.Ordinal);
            }
            var bare = AccessJson.Read<NotAssessedReason>($$"""{ "code": "{{code}}", "parts": {} }""");
            if (code != NotAssessedCode.EarlierScanWithoutValues && NotAssessedReason.Placeholders(code).Count > 0)
            {
                Assert.Equal(NotAssessedCode.EarlierScanWithoutValues, bare.Code);
                Assert.StartsWith("The earlier scan recorded ", bare.Established);
            }
            Assert.Null(AccessWording.Problem(bare.Words));
        }
    }
}
