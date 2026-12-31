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
    static AccessCheckResult NpcResultOf(string text) => AccessJson.Read<AccessCheckResult>(text)!;
}
