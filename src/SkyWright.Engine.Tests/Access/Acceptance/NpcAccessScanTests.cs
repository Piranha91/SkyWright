using System.Numerics;
using System.Text.Json.Nodes;
using SkyWright.Engine;
using SkyWright.Engine.Tests.Access.Findings;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>The NPC check from the scan to the saved result, opened again and rechecked: a risk that was always there is shown and blames nobody, what a mod takes away is told as that, and only a way measured clear clears a warning.</summary>
public class NpcAccessScanTests
{
    static AccessCheckFile File(AccessCheckResult npc) => new(AccessCheckKind.NpcAccess, AccessProgramState.Ran, AccessArms.Combined, "inputs-1") { ResultText = AccessJson.Write(npc) };
    static readonly AccessCheckFile NoPlayer = new(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, "", "") { Why = "The player check was not planned in this run, so its uses are not in this view." };
    static string Saved(AccessCheckResult r) => AccessJoinFile.Write(AccessJoinStep.Make(File(r), NoPlayer, [], AccessWordsTests.Names));

    /// <summary>A hall with one chair and, in the game itself, a box in the middle of the way that can be walked round.</summary>
    static (FixtureRoom Hall, FixtureRef Chair, FixtureRef Box) BoxInTheWay(Scene s)
    {
        var hall = s.BuildHall(); var chair = s.F.Master.Place(hall, s.F.Chair(), new Vector3(900, 256, 0), -MathF.PI / 2);
        return (hall, chair, s.F.Master.Solid(hall, new Vector3(480, 256, 0), new Vector3(48, 96, 128)));
    }
    static FixturePlugin Harmless(Scene s, FixtureRoom hall, string name) { var p = s.F.Plugin(name); p.Solid(hall, new Vector3(960, 60, 0), new Vector3(16, 16, 16)); return p; }
    static AccessUseResult Of(AccessCheckResult r, FixtureRef target) => Assert.Single(r.Uses, u => u.Use.Target == target.Key.ToString());

    [Fact]
    public void A_risk_that_was_there_before_the_mods_is_shown_when_opened_again_with_no_loss_and_no_mod_blamed()
    {
        using var s = new Scene("Sc1"); var (hall, chair, _) = BoxInTheWay(s); var mod = Harmless(s, hall, "Mod");
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, mod])); var u = Of(r, chair);
        Assert.Equal((AccessOutcomeKind.NoLoss, NpcAccessState.PotentiallyProblematic, NpcAccessReason.WayRound, NpcAccessState.PotentiallyProblematic), (u.Outcome.Kind, u.Now!.State, u.Now.Reason, u.Before!.State));
        Assert.Empty(u.Repairs);
        var read = AccessJoinFile.Read(Saved(r)); Assert.Null(read.Refusal); var j = read.Saved!.Join;
        var w = Assert.Single(j.CurrentWarnings, x => x.Result.Use.Target == chair.Key.ToString());
        Assert.Equal((0, 0, 0, 1), (j.Warnings.Count, j.Rows.Count, j.Totals.LostUses, j.Totals.NpcCurrentWarnings));
        Assert.False(string.IsNullOrWhiteSpace(w.Words)); Assert.DoesNotContain(mod.FileName, w.Words, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void A_target_a_mod_deletes_or_switches_off_is_told_as_that_with_the_mod_and_is_no_loss(bool deleted)
    {
        using var s = new Scene(deleted ? "Sc2" : "Sc3"); var (_, chair, _) = BoxInTheWay(s); var mod = s.F.Plugin("Mod");
        if (deleted) mod.Remove(chair); else mod.Disable(chair);
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, mod])); var u = Of(r, chair);
        Assert.Equal((AccessOutcomeKind.StateChanged, (NpcAccessNow?)null), (u.Outcome.Kind, u.Now)); Assert.Contains("Mod", u.Outcome.Mod, StringComparison.OrdinalIgnoreCase);
        var read = AccessJoinFile.Read(Saved(r)); Assert.Null(read.Refusal);
        Assert.Equal((0, 0), (read.Saved!.Join.Totals.LostUses, read.Saved.Join.Totals.NpcCurrentWarnings));
        Assert.Contains(read.Saved.Join.NotLost, x => x.Use.Target == chair.Key.ToString());
    }

    /// <summary>The later scan with the box gone, still there, unread in its place, and the chair gone; then the clear answer missing, damaged and another user's.</summary>
    [Theory]
    [InlineData("box gone", true, NpcAccessState.Accessible)] [InlineData("nothing", false, NpcAccessState.PotentiallyProblematic)] [InlineData("blocked", false, NpcAccessState.Blocked)]
    [InlineData("unread", false, NpcAccessState.NotAssessed)] [InlineData("chair gone", false, null)]
    [InlineData("answer missing", false, null)] [InlineData("state missing", false, null)] [InlineData("state damaged", false, null)] [InlineData("another user", false, null)]
    public void Only_a_way_measured_clear_for_the_same_use_clears_an_earlier_warning(string later, bool cleared, NpcAccessState? now)
    {
        using var s = new Scene("Sc4"); var (hall, chair, box) = BoxInTheWay(s); var mod = Harmless(s, hall, "Mod"); var fix = s.F.Plugin("Fix");
        if (later is not ("nothing" or "blocked" or "chair gone")) fix.Remove(box);
        if (later == "blocked") fix.Solid(hall, new Vector3(600, 256, 0), new Vector3(16, 512, 256));
        if (later == "unread") fix.Place(hall, s.F.UnreadStatic("Lost", (new(-32, -250, 0), new(32, 250, 200))), new Vector3(600, 256, 0));
        if (later == "chair gone") fix.Remove(chair);
        if (later == "nothing") Assert.NotNull(Harmless(s, hall, "Unused"));
        fix.Solid(hall, new Vector3(960, 450, 0), new Vector3(16, 16, 16));
        string join = Saved(NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, mod])));
        var after = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, mod, fix]) with { FixPlugins = [fix.FileName] }); string target = chair.Key.ToString();
        AccessCheckResult Changed(Func<AccessUseResult, AccessUseResult?> f) => after with { Uses = [.. after.Uses.Select(u => u.Use.Target == target ? f(u) : u).OfType<AccessUseResult>()] };
        after = later switch
        {
            "answer missing" => Changed(_ => null), "state missing" => Changed(u => u with { Now = null }),
            "state damaged" => Changed(u => u with { Now = u.Now! with { Reason = NpcAccessReason.NoWayRound } }),
            "another user" => Changed(u => u with { Use = u.Use with { ActorOrClass = "00ABCD:Other.esp" } }), _ => after,
        };
        var r = AccessJoinStep.Recheck(join, File(after), NoPlayer, names: AccessWordsTests.Names, fixPlugins: [fix.FileName]);
        Assert.Null(r.Refusal); var again = AccessJoinFile.ReadRecheck(AccessJoinFile.WriteRecheck(r.Saved!)); Assert.NotNull(again);
        var one = Assert.Single(again!.Recheck.Current); Assert.Equal((cleared, now), (one.Cleared, one.Now)); Assert.False(string.IsNullOrWhiteSpace(one.Words));
    }

    [Fact]
    public void A_saved_result_with_an_unknown_reason_is_refused_and_one_of_the_format_before_asks_for_a_fresh_scan()
    {
        using var s = new Scene("Sc5"); var (hall, _, _) = BoxInTheWay(s);
        string text = Saved(NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, Harmless(s, hall, "Mod")])));
        Assert.Contains("\"WayRound\"", text); var read = AccessJoinFile.Read(text.Replace("\"WayRound\"", "\"StrictOnly\""));
        Assert.Equal((null, AccessJoinFile.Damaged), (read.Saved, read.Refusal));
        var old = JsonNode.Parse(text)!; old["schemaVersion"] = AccessJoinFile.SchemaVersion - 1; read = AccessJoinFile.Read(old.ToJsonString());
        Assert.Null(read.Saved); Assert.Equal(AccessJoinFile.OtherVersion, read.Refusal);
    }

    /// <summary>A result of the check before this one names reasons that are no more. It is another version's and no damaged file, as the scan itself and as the earlier one to compare with.</summary>
    [Fact]
    public void A_result_of_the_check_before_asks_for_a_fresh_scan_though_its_reasons_are_unknown()
    {
        using var s = new Scene("Sc6"); var (hall, _, _) = BoxInTheWay(s);
        string text = AccessJson.Write(NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, Harmless(s, hall, "Mod")])));
        string old = text.Replace(AccessConfigurationIdentity.CurrentModelVersion, "access-model-39").Replace("\"NpcNoStart\"", "\"NpcWallUnmeasured\""); Assert.NotEqual(text, old); Assert.Contains("NpcWallUnmeasured", old);
        var made = AccessJoinStep.Make(File(NpcResultOf(text)) with { ResultText = old }, NoPlayer, [], AccessWordsTests.Names); var receipt = Assert.Single(made.Receipts, r => r.Kind == AccessCheckKind.NpcAccess);
        Assert.Equal((AccessProgramState.Incompatible, "This scan used a different version of the NPC check, so scan the same mods again."), (receipt.State, receipt.Why));
        Assert.Equal((null, AccessJoinFile.EarlierNpcVersion("access-model-39")), AccessEarlierResult.Of(old));
        // the same unknown reason in a file of this version is damage
        Assert.Equal(AccessProgramState.Failed, Assert.Single(AccessJoinStep.Make(File(NpcResultOf(text)) with { ResultText = text.Replace("\"NpcNoStart\"", "\"NpcWallUnmeasured\"") }, NoPlayer, [], AccessWordsTests.Names).Receipts, r => r.Kind == AccessCheckKind.NpcAccess).State);
    }
    /// <summary>A saved answer that leaves out its state or its reason is damage and no clear way: it clears nothing, and the file with it is not opened.</summary>
    [Theory]
    [InlineData("state")] [InlineData("reason")] [InlineData("state", "reason")]
    public void An_answer_saved_without_its_state_or_reason_clears_no_warning(params string[] left)
    {
        using var s = new Scene("Sc7"); var (hall, chair, box) = BoxInTheWay(s); var mod = Harmless(s, hall, "Mod"); var fix = s.F.Plugin("Fix"); fix.Remove(box);
        string join = Saved(NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, mod]))), target = chair.Key.ToString();
        string whole = AccessJson.Write(NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, mod, fix]) with { FixPlugins = [fix.FileName] }));
        AccessCheckFile Later(string text) => new(AccessCheckKind.NpcAccess, AccessProgramState.Ran, AccessArms.Combined, "inputs-1") { ResultText = text };
        AccessCurrentRecheck? Answer(string text) => AccessJoinStep.Recheck(join, Later(text), NoPlayer, names: AccessWordsTests.Names, fixPlugins: [fix.FileName]).Saved is { } saved
            ? Assert.Single(AccessJoinFile.ReadRecheck(AccessJoinFile.WriteRecheck(saved))!.Recheck.Current) : null;
        Assert.True(Answer(whole)!.Cleared);                                    // control: the whole answer clears it
        var data = JsonNode.Parse(whole)!; var now = data["uses"]!.AsArray().Single(u => u!["use"]!["target"]!.GetValue<string>() == target)!["now"]!.AsObject();
        foreach (var field in left) Assert.True(now.Remove(field));
        string damaged = data.ToJsonString();
        Assert.Throws<System.Text.Json.JsonException>(() => AccessJson.Read<AccessCheckResult>(damaged));
        Assert.NotEqual(true, Answer(damaged)?.Cleared);
        var receipt = Assert.Single(AccessJoinStep.Make(Later(damaged), NoPlayer, [], AccessWordsTests.Names).Receipts, r => r.Kind == AccessCheckKind.NpcAccess);
        Assert.Equal(AccessProgramState.Failed, receipt.State);
    }

    /// <summary>The chair hangs on a switch, and one selected mod turns the switch off. That mod is named, whichever others carry the chair or the switch forward, move the chair or set the flag a switched object does not use.</summary>
    [Theory]
    [InlineData("alone")] [InlineData("chair forwarded")] [InlineData("chair moved")] [InlineData("chair's own flag set")] [InlineData("switch forwarded later")]
    [InlineData("hung by an earlier plugin")] [InlineData("hung by an earlier plugin, chair forwarded")]
    public void A_target_switched_off_through_its_switch_names_the_mod_that_turned_the_switch_off(string others)
    {
        using var s = new Scene("Sc8"); var (hall, chair, _) = BoxInTheWay(s); var lever = s.F.Master.Solid(hall, new Vector3(935, 60, 0), new Vector3(12, 12, 12));
        static Mutagen.Bethesda.Skyrim.PlacedObject In(FixturePlugin p, FixtureRoom room, FixtureRef r) => p.Cell(room).Temporary.OfType<Mutagen.Bethesda.Skyrim.PlacedObject>().Single(o => o.FormKey == r.Key);
        var setup = s.F.Plugin("Setup"); s.NotSelected.Add(setup); Harmlessly(setup);
        if (others.StartsWith("hung", StringComparison.Ordinal)) setup.Disable(chair, lever);
        else { var own = In(s.F.Master, hall, chair); own.EnableParent = new(); own.EnableParent.Reference.SetTo(lever.Key); }
        var forward = s.F.Plugin("Forward"); Harmlessly(forward);
        if (others.EndsWith("chair forwarded", StringComparison.Ordinal) || others == "chair's own flag set") forward.Disable(chair, lever);
        if (others == "chair's own flag set") In(forward, hall, chair).SkyrimMajorRecordFlags |= Mutagen.Bethesda.Skyrim.SkyrimMajorRecord.SkyrimMajorRecordFlag.InitiallyDisabled;
        if (others == "chair moved") forward.Disable(chair with { Position = chair.Position + new Vector3(8, 0, 0) }, lever);
        var off = s.F.Plugin("SwitchOff"); off.Disable(lever); var later = s.F.Plugin("Later"); Harmlessly(later);
        if (others == "switch forwarded later") later.Disable(lever);
        var u = Of(NpcAccessCheck.Run(AccessRealScenesTests.RealInput(s, [s.F.Master, setup, forward, off, later])), chair);
        Assert.Equal((AccessOutcomeKind.StateChanged, off.FileName), (u.Outcome.Kind, u.Outcome.Mod));
        // control: with the switch left on the chair is there, and nothing is said of a mod
        var still = Of(NpcAccessCheck.Run(AccessRealScenesTests.RealInput(s, [s.F.Master, setup, forward])), chair);
        Assert.Equal((AccessOutcomeKind.NoLoss, (string?)null, NpcAccessState.PotentiallyProblematic), (still.Outcome.Kind, still.Outcome.Mod, still.Now!.State));
        void Harmlessly(FixturePlugin p) => p.Solid(hall, new Vector3(960, 60, 0), new Vector3(16, 16, 16));
    }

    /// <summary>A mod that hangs the chair on a switch that is off takes it away itself, whoever placed the switch.</summary>
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void A_target_hung_on_a_switch_that_is_off_names_the_mod_that_hung_it_there(bool ownSwitch)
    {
        using var s = new Scene("Sc9"); var (hall, chair, _) = BoxInTheWay(s); var hang = s.F.Plugin("Hang"); var from = ownSwitch ? hang : s.F.Master;
        var lever = from.Solid(hall, new Vector3(935, 60, 0), new Vector3(12, 12, 12));
        from.Cell(hall).Temporary.OfType<Mutagen.Bethesda.Skyrim.PlacedObject>().Single(o => o.FormKey == lever.Key).SkyrimMajorRecordFlags |= Mutagen.Bethesda.Skyrim.SkyrimMajorRecord.SkyrimMajorRecordFlag.InitiallyDisabled;
        hang.Disable(chair, lever); var later = s.F.Plugin("Later", s.F.Master, hang); later.Disable(chair, lever);
        var u = Of(NpcAccessCheck.Run(AccessRealScenesTests.RealInput(s, [s.F.Master, hang, later])), chair);
        Assert.Equal((AccessOutcomeKind.StateChanged, hang.FileName), (u.Outcome.Kind, u.Outcome.Mod));
    }

    /// <summary>One mod brings a switch and hangs the chair on it, another turns that switch off: the second is named, though the earlier setup has no such switch.</summary>
    [Fact]
    public void A_target_hung_on_a_new_switch_names_the_mod_that_turned_that_switch_off()
    {
        using var s = new Scene("Sc14"); var (hall, chair, _) = BoxInTheWay(s); var hang = s.F.Plugin("Hang");
        var lever = hang.Solid(hall, new Vector3(935, 60, 0), new Vector3(12, 12, 12)); hang.Disable(chair, lever);
        var off = s.F.Plugin("SwitchOff", s.F.Master, hang); off.Disable(lever); var later = s.F.Plugin("Later", s.F.Master, hang); later.Disable(chair, lever);
        var u = Of(NpcAccessCheck.Run(AccessRealScenesTests.RealInput(s, [s.F.Master, hang, off, later])), chair);
        Assert.Equal((AccessOutcomeKind.StateChanged, off.FileName), (u.Outcome.Kind, u.Outcome.Mod));
    }

    /// <summary>A chair a selected mod switches on in a judged room is judged as it now stands, with the same answer as one that was always on, and is no loss.</summary>
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void A_target_a_mod_switches_on_is_judged_and_warned_of(bool wasOff)
    {
        using var s = new Scene("Sc10"); var (hall, chair, _) = BoxInTheWay(s); var lever = s.F.Master.Solid(hall, new Vector3(120, 42, 0), new Vector3(12, 12, 12));
        var setup = s.F.Plugin("Setup"); s.NotSelected.Add(setup); setup.Solid(hall, new Vector3(960, 60, 0), new Vector3(16, 16, 16)); if (wasOff) setup.Disable(chair);
        var on = s.F.Plugin("On"); on.Disable(chair, lever);
        var input = AccessRealScenesTests.RealInput(s, [s.F.Master, setup, on]); ((HarnessShared.AccessRealScenes)input.Scenes!).Judge = new HashSet<string> { hall.Cell.ToString() };
        var r = NpcAccessCheck.Run(input); var u = Of(r, chair);
        Assert.Equal((AccessOutcomeKind.NoLoss, NpcAccessState.PotentiallyProblematic), (u.Outcome.Kind, u.Now!.State));
        var j = AccessJoinFile.Read(Saved(r)).Saved!.Join;
        Assert.Single(j.CurrentWarnings, x => x.Result.Use.Target == chair.Key.ToString()); Assert.Equal(0, j.Totals.LostUses);
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void A_deleted_target_and_one_switched_off_are_told_apart_after_reopening(bool deleted)
    {
        using var s = new Scene(deleted ? "Sc11" : "Sc12"); var (_, chair, _) = BoxInTheWay(s); var mod = s.F.Plugin("Mod");
        if (deleted) mod.Remove(chair); else mod.Disable(chair);
        var read = AccessJoinFile.Read(Saved(NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, mod])))); Assert.Null(read.Refusal);
        string said = Assert.Single(read.Saved!.Join.NotLostWords).Words;
        Assert.Contains(deleted ? " deletes " : " switches ", said); Assert.EndsWith(deleted ? ", so this is not a blocked approach." : " off, so this is not a blocked approach.", said);
        Assert.DoesNotContain("or changes what switches it on", said); Assert.DoesNotContain(deleted ? "switches" : "deletes", said);
    }

    /// <summary>With no loss and a risk the view counts both, and nowhere says that no warning lists an interaction.</summary>
    [Fact]
    public void A_risk_beside_no_loss_is_counted_as_no_confirmed_loss_and_one_warning()
    {
        using var s = new Scene("Sc13"); var (hall, _, _) = BoxInTheWay(s);
        var j = AccessJoinFile.Read(Saved(NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, Harmless(s, hall, "Mod")])))).Saved!.Join;
        Assert.StartsWith("0 NPC interactions are confirmed as lost to these mods, beside 1 listed as a warning; ", j.Words!.Warnings);
        Assert.StartsWith("No warning lists an interaction by NPCs", AccessWords.Counts(AccessCounting.Of(j, (_, _) => false)!));      // a filter that keeps neither
    }

    /// <summary>A mod closes the hall with one wall and puts much else into it. Only what reaches into the way is undone to find the cause; a thing beside the way becomes a candidate once it stands in it.</summary>
    [Theory]
    [InlineData(false, 1)] [InlineData(true, 2)]
    public void Only_changes_that_reach_into_the_way_are_undone_in_a_room_full_of_changes(bool oneInTheWay, int candidates)
    {
        using var s = new Scene(oneInTheWay ? "Sc15" : "Sc16"); var hall = s.BuildHall(); var chair = s.F.Master.Place(hall, s.F.Chair(), new Vector3(900, 256, 0), -MathF.PI / 2);
        var mod = s.F.Plugin("Mod"); var wall = mod.Solid(hall, new Vector3(480, 256, 0), new Vector3(16, 1200, 256));
        for (int i = 0; i < 120; i++) mod.Solid(hall, new Vector3(100 + i % 40 * 20, i % 2 == 0 ? 40 : 470, i / 40 * 20), new Vector3(8, 8, 8));
        mod.Solid(hall, new Vector3(300, oneInTheWay ? 290 : 400, 0), new Vector3(16, 16, 128));
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, mod])); var u = Of(r, chair);
        Assert.Equal((AccessOutcomeKind.Lost, candidates), (u.Outcome.Kind, u.Search!.Candidates.Count));
        Assert.Equal(wall.Key.ToString(), Assert.Single(Assert.Single(u.Repairs).Units).FormKey); Assert.Equal(RepairStrength.Proved, u.Repairs[0].Strength); Assert.True(u.Search.Complete);
    }

    /// <summary>More changes stand on the way than are undone for one use: the search ends, and says that it is not complete.</summary>
    [Fact]
    public void A_way_with_very_many_changes_on_it_ends_its_search_and_says_so()
    {
        using var s = new Scene("Sc17"); var hall = s.BuildHall(); var chair = s.F.Master.Place(hall, s.F.Chair(), new Vector3(900, 256, 0), -MathF.PI / 2); var mod = s.F.Plugin("Mod");
        for (int i = 0; i < 26; i++) mod.Solid(hall, new Vector3(200 + i * 20, 256, 0), new Vector3(8, 1200, 256));
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, mod], limits: AccessLimits.Default with { MaxUndoSetSize = 1 })); var u = Of(r, chair);
        Assert.Equal((AccessOutcomeKind.Lost, 26, false, NotAssessedCode.BlameSearchLimit), (u.Outcome.Kind, u.Search!.Candidates.Count, u.Search.Complete, u.Search.StoppedAt?.Code));
        Assert.Empty(u.Repairs); Assert.Equal(26, u.Search.Measurements); Assert.Equal(0, r.Work.UndoSetsTried);
    }

    static AccessCheckResult NpcResultOf(string text) => AccessJson.Read<AccessCheckResult>(text)!;
}
