using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SkyWright.Engine;
using Xunit;
using static SkyWright.Engine.Tests.Access.Findings.ResultBuilder;

namespace SkyWright.Engine.Tests.Access.Findings;

/// <summary>A run with the NPC check and no player check: no number, sentence or recheck says anything about the player but
/// that its check did not run.</summary>
public class AccessPlayerAbsentTests
{
    static readonly RepairUnit Wall = Ref("000B01", "Walls.esp"), Box = Ref("000B02", "BoxA.esp");
    const string Why = "The player check was not planned in this run, so its uses are not in this view.";
    static readonly AccessCheckFile NoPlayer = new(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, "", "") { Why = Why };

    static AccessCheckFile File(ResultBuilder npc) => new(AccessCheckKind.NpcAccess, AccessProgramState.Ran, AccessArms.Combined, "inputs-1") { ResultText = AccessJson.Write(npc.Build()) };
    static AccessJoinSaved Save(ResultBuilder npc) => AccessJoinStep.Make(File(npc), NoPlayer, [], AccessWordsTests.Names);

    static ResultBuilder Found() => Npcs().Lost(Npc("000A01"), R(Wall)).Lost(Npc("000A02"), new Rep([Wall, Box], Needed: [Wall, Box])).Lost(Npc("000A07"))
                                          .Accessible(Npc("000A08")).NotAssessedAt(Npc("000A09"), AccessStep.WalkingGroundAtUsePoint);
    static ResultBuilder NothingFound() => Npcs().Accessible(Npc("000A01"));

    /// <summary>Every text of a saved file, with the path it stands at.</summary>
    static IEnumerable<(string Path, string Text)> Texts(JsonNode? n) => n switch
    {
        JsonObject o => o.SelectMany(p => Texts(p.Value)),
        JsonArray a => a.SelectMany(Texts),
        JsonValue v when v.TryGetValue<string>(out var s) => [(v.GetPath(), s)],
        _ => [],
    };

    [Fact]
    public void Every_player_number_of_the_saved_file_is_absent_and_none_is_zero()
    {
        foreach (var npc in new[] { Found(), NothingFound() })
        {
            var node = JsonNode.Parse(AccessJoinFile.Write(Save(npc)))!;
            var totals = node["join"]!["totals"]!.AsObject();
            Assert.True(totals.ContainsKey("npcImpacts") && totals["npcImpacts"] is not null);
            foreach (var number in new[] { "playerImpacts", "playerAccessible" })
                Assert.True(totals.ContainsKey(number) && totals[number] is null, $"{number} is {totals[number]}");
            Assert.Equal("NpcAccess", (string?)Assert.Single(node["join"]!["checks"]!.AsArray()));
            Assert.Null(node["combinedWarnings"]);
            Assert.Null(node["join"]!["playerConfiguration"]);
        }
    }

    [Fact]
    public void The_result_says_the_player_check_did_not_run_and_no_sentence_counts_player_interactions()
    {
        foreach (var (npc, warnings) in new[]
        {
            (Found(), "2 warnings list 2 interactions by NPCs; the player check did not run. 1 interaction is listed under more than one warning and counted once. 1 more is blocked with no single change found for it."),
            (NothingFound(), "No warning lists an interaction by NPCs; the player check did not run."),
        })
        {
            var s = AccessJoinFile.Read(AccessJoinFile.Write(Save(npc))).Saved!;
            Assert.Equal("This view holds the NPC check's results, one check only: the player check did not run. Whether its uses here are lost, and whether they share a warning with these, depends on a result of the player check that this view does not hold.", s.Join.View);
            Assert.Equal((AccessProgramState.Skipped, Why), (s.Receipts[1].State, s.Receipts[1].Why));
            Assert.Equal(warnings, s.Join.Words!.Warnings);
            Assert.Equal("findings in this check", s.CountLabel);
            string[] about = ["$.join.view", "$.join.words.warnings", "$.join.words.keepAccess", "$.join.withoutNumber[0]", "$.receipts[1].why", "$.receipts[1].kind"];
            foreach (var (path, text) in Texts(JsonNode.Parse(AccessJoinFile.Write(s))))
            {
                if (!about.Contains(path)) Assert.DoesNotContain("player", text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotMatch(new Regex(@"\b(0|no) player", RegexOptions.IgnoreCase), text);
            }
        }
    }

    [Fact]
    public void A_recheck_without_the_player_check_answers_the_npc_rows_and_says_nothing_of_the_player()
    {
        string earlier = AccessJoinFile.Write(Save(Npcs().Lost(Npc("000A01"), R(Wall)).Lost(Npc("000A07"), R(Wall))));
        var r = AccessJoinStep.Recheck(earlier, File(Npcs().Accessible(Npc("000A01")).Lost(Npc("000A07"), R(Wall))), NoPlayer, names: AccessWordsTests.Names);
        Assert.Null(r.Refusal);
        string text = AccessJoinFile.WriteRecheck(r.Saved!);
        Assert.Equal([AccessMemberState.ClearAgain, AccessMemberState.StillBlocked], r.Saved!.Recheck.Members.Select(m => m.State));
        Assert.Equal((false, 1, 1, 0), r.Saved.Recheck.Warnings.Select(w => (w.Cleared, w.UsesWorkAgain, w.UsesStillOut, w.UsesNotMeasured)).Single());
        Assert.Null(r.Saved.Recheck.Refusal);
        foreach (var (path, said) in Texts(JsonNode.Parse(text)))
            if (path is not ("$.receipts[1].why" or "$.receipts[1].kind")) Assert.DoesNotContain("player", said, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void An_earlier_player_loss_is_not_called_clear_when_the_later_run_has_no_player_check()
    {
        // two results are joined only when both say which mod the scan was for
        var cfg = Cfg() with { Arms = AccessArmSelection.InPlace(new AccessSelectedMod("More Walls", ["Walls.esp"], [])) };
        var player = new AccessCheckFile(AccessCheckKind.PlayerAccess, AccessProgramState.Ran, AccessArms.Combined, "inputs-1")
        { ResultText = AccessJson.Write(new ResultBuilder(AccessCheckKind.PlayerAccess, cfg).Lost(Player("000A01"), R(Wall)).Build()) };
        var both = AccessJoinStep.Make(File(new ResultBuilder(AccessCheckKind.NpcAccess, cfg).Lost(Npc("000A01"), R(Wall))), player, [], AccessWordsTests.Names);
        Assert.True(both.Join.Verified, string.Join(" ", both.Join.Refusals));
        var r = AccessJoinStep.Recheck(AccessJoinFile.Write(both), File(new ResultBuilder(AccessCheckKind.NpcAccess, cfg).Accessible(Npc("000A01"))), NoPlayer, names: AccessWordsTests.Names).Saved!.Recheck;
        Assert.Equal([AccessMemberState.ClearAgain, AccessMemberState.NotMeasured], r.Members.Select(m => m.State));
        Assert.False(Assert.Single(r.Warnings).Cleared);
        Assert.Contains("The player check left no later result to compare, so whether the approach is clear is still open.", r.Members[1].Words);
    }
}
