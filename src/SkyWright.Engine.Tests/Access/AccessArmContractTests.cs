using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Contracts;

/// <summary>The contract consequences of plan 10R: arms by id and the selection record in the configuration identity and the
/// join check, the previous state stored with each row and named by each saved measurement, the scene source, the mesh-file
/// unit, the outcomes of 10R.5 (b) to (d) and the lock reason of 10R.8. Green from S0 on.</summary>
public class AccessArmContractTests
{
    static AccessSelectedMod Mod(string name, params string[] plugins) => new(name, plugins, []);

    static AccessConfigurationIdentity Id(AccessArmSelection? arms) =>
        new AccessConfigurationIdentity("aaaa", ActiveSetup.OrdinaryStated("test"), [new ShapeDependency(@"meshes\a.nif", "Skyrim - Meshes0.bsa", "0101")],
                                        "87de8aee", AccessConfigurationIdentity.CurrentModelVersion) { Arms = arms };

    [Fact]
    public void Only_the_two_pairings_of_10R1_are_accepted_and_any_other_is_refused_in_two_parts()
    {
        Assert.Null(AccessArmSelection.InPlace(Mod("Walls", "Walls.esp")).Problem());
        Assert.Null(new AccessArmSelection(AccessEntryKind.Lab, AccessArms.Dependencies, AccessArms.Combined, [Mod("Walls", "Walls.esp")], "unit:2").Problem());
        Assert.Null(new AccessArmSelection(AccessEntryKind.Lab, AccessArms.Dependencies, AccessArms.Combined, [Mod("Walls", "Walls.esp")], AccessArms.Subject).Problem());
        var wrong = new AccessArmSelection(AccessEntryKind.InPlace, AccessArms.Dependencies, AccessArms.Combined, [Mod("Walls", "Walls.esp")]).Problem();
        Assert.Equal("The access checks compare the load order with and without the selected mods. " +
                     "This run compared the selected mods' masters alone with the whole load order, so no access result was made.", wrong!.Text);
        Assert.NotNull(new AccessArmSelection(AccessEntryKind.Lab, AccessArms.Dependencies, AccessArms.Subject, [Mod("Walls", "Walls.esp")]).Problem());
        Assert.NotNull(new AccessArmSelection(AccessEntryKind.InPlace, AccessArms.WithoutSelection, AccessArms.Combined, [Mod("Walls", "Walls.esp")], AccessArms.Subject).Problem());
        Assert.NotNull(new AccessArmSelection(AccessEntryKind.Lab, AccessArms.Dependencies, AccessArms.Combined, [Mod("Walls", "Walls.esp")], "unit:02").Problem());
        Assert.NotNull(AccessArmSelection.InPlace().Problem());
        Assert.NotNull(AccessArmSelection.InPlace(Mod("Walls", "Walls.esp"), Mod("walls", "Other.esp")).Problem());
        Assert.NotNull(AccessArmSelection.InPlace(new AccessSelectedMod("Empty", [], [])).Problem());
        Assert.Null(AccessArmSelection.InPlace(new AccessSelectedMod("Meshes only", [], [@"mods\Meshes only"])).Problem());
        foreach (var s in new[] { wrong, AccessArmSelection.InPlace().Problem()! }) Assert.Null(AccessWording.Problem(s));
    }

    [Fact]
    public void The_arms_and_the_selection_record_are_part_of_the_configuration_identity()
    {
        var a = Id(AccessArmSelection.InPlace(Mod("Walls", "Walls.esp"), Mod("Rugs", "Rugs.esp")));
        // the same selection in another order and case is the same identity
        var same = Id(AccessArmSelection.InPlace(Mod("rugs", "RUGS.esp"), Mod("Walls", "Walls.esp")));
        Assert.Equal(a.Key, same.Key);
        Assert.Null(AccessConfigurationIdentity.RefuseComparison(a, same));

        var otherMods = Id(AccessArmSelection.InPlace(Mod("Walls", "Walls.esp")));
        Assert.NotEqual(a.Key, otherMods.Key);
        Assert.Equal("The selected mods differ: Rugs only in the first result.",
                     AccessConfigurationIdentity.RefuseComparison(a, otherMods)!.Established);

        var otherPlugins = Id(AccessArmSelection.InPlace(Mod("Walls", "Walls.esp", "Walls - Extra.esp"), Mod("Rugs", "Rugs.esp")));
        Assert.NotEqual(a.Key, otherPlugins.Key);
        Assert.Contains("The selected mod Walls has other plugins or folders in the first result than in the second: Walls - Extra.esp only in the second.", AccessConfigurationIdentity.RefuseComparison(a, otherPlugins)!.Established);

        var lab = Id(new AccessArmSelection(AccessEntryKind.Lab, AccessArms.Dependencies, AccessArms.Combined, [Mod("Walls", "Walls.esp"), Mod("Rugs", "Rugs.esp")], AccessArms.Subject));
        Assert.NotEqual(a.Key, lab.Key);
        Assert.Equal("The first result compared the load order without the selected mods with the whole load order, " +
                     "the second the selected mods' masters alone with the whole load order and measured the selected mod with its masters.",
                     AccessConfigurationIdentity.RefuseComparison(a, lab)!.Established);

        Assert.NotNull(AccessConfigurationIdentity.RefuseComparison(a, Id(null)));
        // a run with a pairing outside 10R.1 is its own fault, refused before any comparison
        var bad = Id(new AccessArmSelection(AccessEntryKind.InPlace, AccessArms.Combined, AccessArms.Combined, [Mod("Walls", "Walls.esp")]));
        Assert.Equal(bad.Problem(), AccessConfigurationIdentity.RefuseComparison(bad, bad));
        foreach (var x in new[] { otherMods, otherPlugins, lab, Id(null) }) Assert.Null(AccessWording.Problem(AccessConfigurationIdentity.RefuseComparison(a, x)!));
    }

    [Fact]
    public void The_join_check_compares_arm_ids_and_the_selection_record()
    {
        var arms = AccessArmSelection.InPlace(Mod("Walls", "Walls.esp"));
        AccessReceipt R(AccessCheckKind k, AccessArmSelection? s, string arm = AccessArms.Combined) =>
            new(k, AccessProgramState.Ran, null, arm, "inputs-1", AccessPreviousState.OfArm(AccessArms.WithoutSelection).Key, "ordinary", AccessConfigurationIdentity.CurrentModelVersion) { Arms = s };
        Assert.Null(AccessReceipt.Disagreement(R(AccessCheckKind.NpcAccess, arms), R(AccessCheckKind.PlayerAccess, AccessArmSelection.InPlace(Mod("walls", "WALLS.esp")))));
        var other = AccessReceipt.Disagreement(R(AccessCheckKind.NpcAccess, arms), R(AccessCheckKind.PlayerAccess, AccessArmSelection.InPlace(Mod("Rugs", "Rugs.esp"))));
        Assert.Equal("The selected mods differ: Rugs only in the player check; Walls only in the NPC check.",
                     other!.Established);
        Assert.Null(AccessWording.Problem(other));
        var arm = AccessReceipt.Disagreement(R(AccessCheckKind.NpcAccess, arms), R(AccessCheckKind.PlayerAccess, arms, AccessArms.WithoutSelection));
        Assert.Equal("The NPC check measured the whole load order and the player check the load order without the selected mods.",
                     arm!.Established);
        Assert.NotNull(AccessReceipt.Disagreement(R(AccessCheckKind.NpcAccess, arms), R(AccessCheckKind.PlayerAccess, null)));
    }

    [Fact]
    public void Each_row_stores_its_previous_state_and_each_measurement_names_one()
    {
        Assert.Equal("arm:without-selection", AccessPreviousState.OfArm(AccessArms.WithoutSelection).Key);
        Assert.Equal("i:mod:8:rugs.esp;mod:9:walls.esp;", AccessPreviousState.ModsOwnArm("Walls.esp", "Rugs.esp").Key);
        Assert.Equal("ii:walls.esp", AccessPreviousState.MastersAlone("Walls.esp").Key);
        foreach (var s in new[] { AccessPreviousState.OfArm(AccessArms.Dependencies), AccessPreviousState.ModsOwnArm("Walls.esp", "Rugs.esp"), AccessPreviousState.MastersAlone("Walls.esp") })
            Assert.Equal(s.Key, AccessPreviousState.Parse(s.Key)!.Key);
        foreach (var bad in new[] { "arm:combined", "arm:subject", "i:", "i:walls.esp,walls.esp", "i:Walls.esp", "ii:", "baseline:Master.esm", "" })
            Assert.Null(AccessPreviousState.Parse(bad));
        Assert.NotNull(AccessPreviousState.OfArm(AccessArms.Combined).Problem());
        Assert.NotNull(new AccessPreviousState(AccessPreviousKind.MastersAlone, null, ["a.esp", "b.esp"]).Problem());

        var use = new AccessUse(AccessCheckKind.NpcAccess, "sit", "000801:AxMaster.esm", AccessActors.NpcsInRoom);
        var row = new AccessRow(AccessIdentity.Row(use, null), use, AccessIdentity.UnknownCause, null, new AccessOutcome(AccessOutcomeKind.Lost, AccessStep.Completion), null)
                  { PreviousState = AccessPreviousState.ModsOwnArm("Walls.esp") };
        Assert.Equal("i:mod:9:walls.esp;", row.PreviousState!.Key);
        var result = new AccessUseResult(use, "cell", row.Outcome, [], [], [], null, "test", []) { PreviousState = AccessPreviousState.MastersAlone("Walls.esp") };
        Assert.Equal("ii:walls.esp", result.PreviousState!.Key);

        var m = new AccessMeasurement("m1", AccessIdentity.Use(use), "ordinary", "cfg", AccessArms.Combined, "baseline:Master.esm", [], AccessPass.Strict,
                                      AccessMeasurementStatus.Completed, AccessStep.Completion);
        Assert.Equal("The measurement m1 names the previous state 'baseline:Master.esm', which is not a previous state an evaluation decides against.", m.Problem());
        Assert.Equal("The measurement m1 names the setup 'arm-a', which is not a setup an evaluation builds.", (m with { Arm = "arm-a", Baseline = "ii:walls.esp" }).Problem());
        Assert.Null((m with { Baseline = "ii:walls.esp" }).Problem());
    }

    [Fact]
    public void A_mesh_file_a_mod_replaces_is_a_unit_undone_from_the_previous_arm()
    {
        var u = RepairUnit.MeshFile("Better Rocks", "Meshes/Landscape/Rock01.nif");
        Assert.Equal("Better Rocks's replacement of landscape\\rock01.nif", u.Label);
        Assert.Equal(UndoKind.MeshFileFromPreviousArm, u.Undo);
        Assert.Null(u.Problem());
        Assert.Equal("MeshFile|landscape\\rock01.nif|better rocks|MeshFileFromPreviousArm", u.Identity);
        Assert.Equal(u.Identity, RepairUnit.MeshFile("better rocks", "\\MESHES\\landscape\\rock01.nif").Identity);
        Assert.False(RepairUnit.UndoFits(RepairUnitKind.MeshFile, UndoKind.ReferenceRemoved));
        Assert.False(RepairUnit.UndoFits(RepairUnitKind.PlacedReference, UndoKind.MeshFileFromPreviousArm));
        Assert.NotNull((u with { FormKey = "a|b.nif" }).Problem());
        // the cause slot of its row
        var use = new AccessUse(AccessCheckKind.PlayerAccess, "sit", "000801:AxMaster.esm", AccessActors.Player);
        Assert.EndsWith("|player|-|mesh:landscape\\rock01.nif", AccessIdentity.Row(use, u.Cause));
        Assert.Equal(AccessIdentity.Row(use, u.Cause), AccessIdentity.Row(use, "mesh:Meshes/Landscape/Rock01.nif"));
        Assert.Throws<ArgumentException>(() => AccessIdentity.Row(use, "mesh:"));
    }

    [Fact]
    public void The_outcomes_of_10R5_b_c_d_name_their_mods_and_read_as_the_plan_words_them()
    {
        var c = new AccessOutcome(AccessOutcomeKind.OutOfReachWithItsMastersAlone, AccessStep.Completion, Mod: "Walls.esp");
        Assert.Null(c.Problem());
        Assert.Equal("chair07 is out of reach with Walls.esp and its masters alone.", c.Words("chair07"));
        var d = new AccessOutcome(AccessOutcomeKind.AlreadyOutOfReachWithoutOtherMod, AccessStep.Completion, Mod: "Walls.esp") { OtherMod = "Rugs.esp" };
        Assert.Null(d.Problem());
        Assert.Equal("chair07 is already out of reach without Rugs.esp: Walls.esp against the rest of the load order.", d.Words("chair07"));
        var b = new AccessOutcome(AccessOutcomeKind.ClosedByEachAlone, AccessStep.Completion, Mod: "Walls.esp") { OtherMod = "Rugs.esp" };
        Assert.Null(b.Problem());
        Assert.Equal("Each of Walls.esp and Rugs.esp closes chair07 alone.", b.Words("chair07"));
        Assert.NotNull((d with { OtherMod = null }).Problem());
        Assert.NotNull((b with { OtherMod = "walls.esp" }).Problem());
        Assert.NotNull((c with { OtherMod = "Rugs.esp" }).Problem());
        Assert.NotNull((c with { Mod = null }).Problem());
        Assert.Null(new AccessOutcome(AccessOutcomeKind.Lost, AccessStep.Completion).Words("chair07"));
    }

    [Fact]
    public void A_door_locked_without_a_key_is_its_own_reason_with_the_lock_level()
    {
        var r = NotAssessedReason.Of(NotAssessedCode.LockedDoorUnmeasured, ("target", "chest01"), ("object", "Door (000803:AxMaster.esm)"), ("level", "25"));
        Assert.Equal("The way to chest01 passes Door (000803:AxMaster.esm), locked at level 25 and needing no key. " +
                     "Whether the player gets through depends on whether the game lets the player pick a lock of that level.", r.Sentence);
        Assert.Contains(NotAssessedCode.LockedDoorUnmeasured, NotAssessedOrder.Fixed);
    }

    [Fact]
    public void The_fixtures_build_each_arm_and_answer_an_undo_set_they_cannot_write()
    {
        using var s = new SkyWright.Engine.Tests.Access.Acceptance.Scene("Arm");
        var hall = s.BuildHall();
        var walls = s.F.Plugin("Walls");
        walls.Wall(hall, SkyWright.Engine.Tests.Access.Acceptance.Scene.CornerWall.From, SkyWright.Engine.Tests.Access.Acceptance.Scene.CornerWall.To);
        var rugs = s.F.Plugin("Rugs");
        var input = s.Input(SkyWright.Engine.Tests.Access.Acceptance.Cal.Test, [s.F.Master, walls, rugs]);
        Assert.Null(input.Arms!.Problem());
        var src = input.Scenes!;
        Assert.Equal(3, src.Build(AccessArms.Combined, []).LoadOrder.Count);
        Assert.Single(src.Build(AccessArms.WithoutSelection, []).LoadOrder);
        Assert.Equal(2, src.Build(AccessPreviousState.ModsOwnArm(walls.FileName).Key, []).LoadOrder.Count);
        Assert.Equal(2, src.Build(AccessPreviousState.MastersAlone(rugs.FileName).Key, []).LoadOrder.Count);
        Assert.False(src.Build("arm-a", []).Built);
        var undo = src.Build(AccessArms.Combined, [RepairUnit.MeshFile("Walls", "meshes\\wall.nif")]);
        Assert.False(undo.Built);
        Assert.Equal("the test scene cannot write its plugins with Walls's replacement of wall.nif undone", undo.Failure);
    }

    static AccessCalibrationEntry Row(float? strict, float? generous) =>
        new("t1", "step", "step height", AccessEntryType.Threshold, AccessFavours.Higher, "u", strict is null || generous is null ? "open" : "measured",
            new AccessBand(generous, false, strict, true), "", [], [], "2026-12-21", "lab", "", "");

    [Fact]
    public void A_reason_cites_the_lab_bracket_when_the_calibration_row_holds_one_and_says_what_it_depends_on_otherwise()
    {
        var bracket = NotAssessedReason.Bracket(Row(strict: 30, generous: 48.5f));
        Assert.Equal([("passed", "30"), ("refused", "48.5")], bracket);
        var measured = NotAssessedReason.Of(NotAssessedCode.PlayerBodyUnmeasured, [("target", "chest01"), ("width", "40"), ("object", "Crate (000B02:AxC.esp)"), .. bracket]);
        Assert.Equal("The way to chest01 passes a 40-unit opening by Crate (000B02:AxC.esp). In the lab the player passed an opening of 30 units and was refused at 48.5; " +
                     "40 lies between them.", measured.Sentence);
        // the row is still open: the "depends on" form stands
        Assert.Empty(NotAssessedReason.Bracket(Row(strict: 30, generous: null)));
        Assert.Empty(NotAssessedReason.Bracket(null));
        var open = NotAssessedReason.Of(NotAssessedCode.PlayerBodyUnmeasured, ("target", "chest01"), ("width", "40"), ("object", "Crate (000B02:AxC.esp)"));
        Assert.Equal("The way to chest01 passes a 40-unit opening by Crate (000B02:AxC.esp). " +
                     "Whether the player fits through an opening that narrow depends on the size of the player's body in the game.", open.Sentence);
        // every quantity with a bracket form reads both forms under the wording rule, cites both ends and the value
        foreach (var (code, form) in NotAssessedReason.MeasuredStillOpen)
        {
            var parts = NotAssessedReason.Placeholders(code).Select(p => (p, AccessContractTests.Sample(p))).ToList();
            var r = NotAssessedReason.Of(code, [.. parts, ("passed", "7"), ("refused", "9")]);
            Assert.Null(AccessWording.Problem(r.Words));
            Assert.StartsWith("In the lab ", r.StillOpen);
            Assert.Contains("7", r.StillOpen); Assert.Contains("9", r.StillOpen);
            Assert.EndsWith("12 lies between them.", r.StillOpen);
            Assert.Null(AccessWording.Problem(NotAssessedReason.Of(code, [.. parts]).Words));
            // one end alone is not a bracket
            Assert.Throws<ArgumentException>(() => NotAssessedReason.Of(code, [.. parts, ("passed", "7")]));
            Assert.Throws<ArgumentException>(() => NotAssessedReason.Of(code, [.. parts, ("passed", "7"), ("refused", "wide")]));
        }
        // a reason without a measured quantity takes no bracket
        Assert.Throws<ArgumentException>(() => NotAssessedReason.Of(NotAssessedCode.OutdoorTarget, ("target", "t"), ("place", "p"), ("passed", "7"), ("refused", "9")));
    }

    [Fact]
    public void The_stubs_not_implemented_state_is_never_a_reason_on_a_row_the_app_or_a_report_shows()
    {
        Assert.False(NotAssessedReason.IsVisible(NotAssessedCode.NotImplemented));
        Assert.All(Enum.GetValues<NotAssessedCode>().Where(c => c != NotAssessedCode.NotImplemented), c => Assert.True(NotAssessedReason.IsVisible(c)));
        var stub = NotAssessedReason.Of(NotAssessedCode.NotImplemented, ("part", "that joins the NPC and player results"));
        var outcome = new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.Completion, stub);
        Assert.Equal("an outcome the app or a report shows cannot carry the stubs' internal not-implemented state", outcome.Problem());
        var gap = NotAssessedReason.Of(NotAssessedCode.NpcGapUnmeasured, ("target", "c"), ("width", "64"), ("place", "Hall"));
        Assert.Null(new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.Completion, gap).Problem());
        Assert.NotNull((new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.Completion, gap) { AlsoWithheldBy = [new AccessWithheld(AccessStep.Completion, stub)] }).Problem());
        // the outcome check is the one every row of a use result, an impact and a saved row carries
        var use = new AccessUse(AccessCheckKind.NpcAccess, "sit", "000801:AxMaster.esm", AccessActors.NpcsInRoom);
        var row = new AccessRow(AccessIdentity.Row(use, null), use, AccessIdentity.UnknownCause, null, outcome, null);
        Assert.NotNull(row.Outcome.Problem());
    }
}
