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
    static readonly NotAssessedReason Search = NotAssessedReason.Of(NotAssessedCode.NpcLinksUnread, ("target", "chair A"), ("why", "a door of the hall leads nowhere"));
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
        var seat = NotAssessedReason.Of(NotAssessedCode.NpcSeatEntryUnread, ("target", "chair A"), ("why", "its model names no side"));
        var o = NotAssessedOrder.Outcome(c, [(later, seat), (S.Start, Search)]);
        Assert.Equal(S.Start, o.Step);
        Assert.Equal([new AccessWithheld(later, seat)], o.AlsoWithheldBy);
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

}
