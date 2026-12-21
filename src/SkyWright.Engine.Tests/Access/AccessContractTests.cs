using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Contracts;

/// <summary>The access contracts that are code already in stage S0: the row identity, the not-assessed sentences, the repair
/// and "needed" proof shapes, and the configuration identity. Green from S0 on.</summary>
public class AccessContractTests
{
    const string Chair = "000801:AxMaster.esm", Chest = "000802:AxMaster.esm", DoorA = "000803:AxMaster.esm";

    [Fact]
    public void Row_identity_is_directional_and_keeps_its_slots_in_order()
    {
        var doorBlocksChest = new AccessUse(AccessCheckKind.PlayerAccess, "take", Chest, AccessActors.Player);
        var chestBlocksDoor = new AccessUse(AccessCheckKind.PlayerAccess, "open", DoorA, AccessActors.Player);
        string a = AccessIdentity.Row(doorBlocksChest, DoorA), b = AccessIdentity.Row(chestBlocksDoor, Chest);
        Assert.Equal("PLAYER-ACCESS|take|000802:AxMaster.esm|player|-|000803:AxMaster.esm", a);
        Assert.Equal("PLAYER-ACCESS|open|000803:AxMaster.esm|player|-|000802:AxMaster.esm", b);
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void Row_identity_names_unknown_when_no_cause_is_isolated()
    {
        var use = new AccessUse(AccessCheckKind.NpcAccess, "sit", Chair, AccessActors.NpcsInRoom);
        Assert.Equal("NPC-ACCESS|sit|000801:AxMaster.esm|npcs-in-room|-|unknown", AccessIdentity.Row(use, null));
    }

    [Fact]
    public void Two_tasks_on_one_chair_and_actor_have_two_identities()
    {
        const string actor = "000900:AxA.esp";
        var morning = new AccessUse(AccessCheckKind.NpcAccess, "sit", Chair, actor, "000A01:AxA.esp");
        var evening = new AccessUse(AccessCheckKind.NpcAccess, "sit", Chair, actor, "000A02:AxA.esp");
        Assert.NotEqual(AccessIdentity.Row(morning, AccessIdentity.UnknownCause), AccessIdentity.Row(evening, AccessIdentity.UnknownCause));
        Assert.Equal("NPC-ACCESS|sit|000801:AxMaster.esm|000900:AxA.esp|000A01:AxA.esp", AccessIdentity.Use(morning));
    }

    [Fact]
    public void A_slot_cannot_forge_another_slot()
    {
        var forged = new AccessUse(AccessCheckKind.NpcAccess, "sit|x", Chair, AccessActors.NpcsInRoom);
        Assert.Equal("NPC-ACCESS|sit%7Cx|000801:AxMaster.esm|npcs-in-room|-|unknown", AccessIdentity.Row(forged, null));
        Assert.Throws<ArgumentException>(() => AccessIdentity.Row(new AccessUse(AccessCheckKind.NpcAccess, "sit", Chair, AccessActors.NpcsInRoom, "-"), null));
        Assert.Throws<ArgumentException>(() => AccessIdentity.Row(new AccessUse(AccessCheckKind.NpcAccess, "", Chair, AccessActors.NpcsInRoom), null));
    }

    [Fact]
    public void Every_not_assessed_code_has_a_sentence_that_names_its_parts()
    {
        foreach (var code in Enum.GetValues<NotAssessedCode>())
        {
            Assert.True(NotAssessedReason.Templates.ContainsKey(code), $"{code} has no sentence");
            var parts = NotAssessedReason.Placeholders(code).Select(p => (p, $"<{p}>")).ToArray();
            string s = NotAssessedReason.Of(code, parts).Sentence;
            Assert.EndsWith(".", s);
            Assert.DoesNotContain("{", s);
            foreach (var (p, v) in parts) Assert.Contains(v, s);
        }
    }

    [Fact]
    public void The_plan_sentences_read_as_written()
    {
        Assert.Equal("Whether the player can step up the 70-unit ledge by StoneWall01 has not been measured.",
            NotAssessedReason.Of(NotAssessedCode.PlayerStepUnmeasured, ("height", "70"), ("object", "StoneWall01")).Sentence);
        Assert.Equal("The search stopped after 64 measurements; scan this cell alone to finish it.",
            NotAssessedReason.Of(NotAssessedCode.SearchLimit, ("limit", "64 measurements")).Sentence);
        Assert.Equal("Whether NPCs cross a gap in their walking ground on an intact floor has not been measured.",
            NotAssessedReason.Of(NotAssessedCode.NpcGapUnmeasured).Sentence);
    }

    [Fact]
    public void A_reason_refuses_a_missing_or_extra_part()
    {
        Assert.Throws<ArgumentException>(() => NotAssessedReason.Of(NotAssessedCode.ShapeUnread, ("object", "X")));
        Assert.Throws<ArgumentException>(() => NotAssessedReason.Of(NotAssessedCode.NpcGapUnmeasured, ("object", "X")));
        Assert.Equal(NotAssessedReason.Of(NotAssessedCode.ShapeUnread, ("object", "X"), ("target", "Y")),
                     NotAssessedReason.Of(NotAssessedCode.ShapeUnread, ("target", "Y"), ("object", "X")));
    }

    static readonly RepairUnit Nav = new(RepairUnitKind.NavmeshRecord, "000C01:AxMaster.esm", "AxB.esp", UndoKind.NavmeshBackToBaseline);
    static readonly RepairUnit Wall = new(RepairUnitKind.PlacedReference, "000B01:AxC.esp", "AxC.esp", UndoKind.ReferenceRemoved);
    static AccessMeasurement M(string id, AccessPass pass, bool reached, params string[] undone) => new(id, undone, pass, reached, AccessStep.Completion, "ordinary");

    [Fact]
    public void A_repair_is_proved_by_strict_reach_and_every_proper_subset_failing_generously()
    {
        var pair = new AccessRepair([Nav, Wall], RepairStrength.Proved, M("all", AccessPass.Strict, true, Nav.FormKey, Wall.FormKey),
            [M("none", AccessPass.Generous, false), M("nav", AccessPass.Generous, false, Nav.FormKey), M("wall", AccessPass.Generous, false, Wall.FormKey)]);
        Assert.Null(pair.ProofProblem());
        Assert.Equal("000C01:AxMaster.esm + 000B01:AxC.esp", pair.Combination);
        var notMinimal = pair with { ProperSubsets = [M("none", AccessPass.Generous, false), M("nav", AccessPass.Generous, true, Nav.FormKey), M("wall", AccessPass.Generous, false, Wall.FormKey)] };
        Assert.Equal("the use was reached with 000C01:AxMaster.esm, so the set is not minimal", notMinimal.ProofProblem());
        var missing = pair with { ProperSubsets = [M("none", AccessPass.Generous, false), M("nav", AccessPass.Generous, false, Nav.FormKey)] };
        Assert.Equal("no saved measurement with 000B01:AxC.esp", missing.ProofProblem());
        var generousOnly = pair with { WithAll = M("all", AccessPass.Generous, true, Nav.FormKey, Wall.FormKey) };
        Assert.Equal("a proved repair needs the use reached in the strict pass", generousOnly.ProofProblem());
        var wrongUndo = new AccessRepair([Nav with { Undo = UndoKind.ReferenceRemoved }], RepairStrength.Proved,
            M("all", AccessPass.Strict, true, Nav.FormKey), [M("none", AccessPass.Generous, false)]);
        Assert.Equal("000C01:AxMaster.esm: a NavmeshRecord cannot be undone by ReferenceRemoved", wrongUndo.ProofProblem());
    }

    [Fact]
    public void Needed_is_its_own_generous_proof_with_the_unit_left_alone()
    {
        var ok = new NeededFact(Wall, M("world", AccessPass.Generous, false, Nav.FormKey), ["base record", "placement", "support", "roots", "geometry", "entry flags"]);
        Assert.Null(ok.ProofProblem());
        Assert.Equal("the use was reached in the most generous world without the unit, so the unit is not needed",
            (ok with { MostGenerousWorld = M("world", AccessPass.Generous, true, Nav.FormKey) }).ProofProblem());
        Assert.Equal("the most generous world must leave the unit alone",
            (ok with { MostGenerousWorld = M("world", AccessPass.Generous, false, Wall.FormKey) }).ProofProblem());
        Assert.Equal("needed is proved only in the generous pass",
            (ok with { MostGenerousWorld = M("world", AccessPass.Strict, false) }).ProofProblem());
    }

    [Fact]
    public void Steps_are_ordered_per_class()
    {
        Assert.Equal([AccessStep.Start, AccessStep.WalkingGroundAtUsePoint, AccessStep.BodyRoomAtEntry, AccessStep.SweepIntoSeat, AccessStep.Completion],
                     AccessSteps.Of(ActorClass.Npc));
        Assert.Equal([AccessStep.Start, AccessStep.StanceReached, AccessStep.AimLine, AccessStep.Completion], AccessSteps.Of(ActorClass.Player));
        Assert.False(AccessSteps.Belongs(ActorClass.Player, AccessStep.SweepIntoSeat));
    }

    [Fact]
    public void An_outcome_states_what_its_kind_needs()
    {
        Assert.Equal("a not-assessed outcome needs a reason from the fixed list", new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.Start).Problem());
        Assert.Equal("a StateChanged outcome needs the mod it names", new AccessOutcome(AccessOutcomeKind.StateChanged, AccessStep.Start).Problem());
        Assert.Null(new AccessOutcome(AccessOutcomeKind.Lost, AccessStep.WalkingGroundAtUsePoint).Problem());
    }

    static AccessConfigurationIdentity Id(string cal) => new(cal, "ordinary", SetupIdentification.Stated,
        [new ShapeProvider(@"meshes\a.nif", "Skyrim - Meshes0.bsa")], "87de8aee", AccessConfigurationIdentity.CurrentModelVersion);

    [Fact]
    public void A_changed_calibration_changes_the_identity_and_refuses_the_comparison()
    {
        var a = Id("aaaa"); var b = Id("bbbb");
        Assert.NotEqual(a.Key, b.Key);
        Assert.Null(AccessConfigurationIdentity.RefuseComparison(a, Id("AAAA")));
        Assert.Equal("These two access results cannot be compared because the access calibration file changed between them; scan both load orders again with this version of SkyWright.",
                     AccessConfigurationIdentity.RefuseComparison(a, b));
        var otherProvider = a with { ShapeProviders = [new ShapeProvider(@"meshes\a.nif", "LooseMod")] };
        Assert.Equal("These two access results cannot be compared because a shape was read from a different mod or archive between them; scan both load orders again with this version of SkyWright.",
                     AccessConfigurationIdentity.RefuseComparison(a, otherProvider));
        var otherSetup = a with { ActiveSetup = "better-jumping-ng" };
        Assert.Contains("the active movement setup", AccessConfigurationIdentity.RefuseComparison(a, otherSetup));
    }
}
