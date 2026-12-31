using System.Text.Json.Nodes;
using SkyWright.Engine;
using Xunit;
using static SkyWright.Engine.Tests.Access.Findings.ResultBuilder;

namespace SkyWright.Engine.Tests.Access.Findings;

/// <summary>With either check off, or both, every number that check would give is absent and every sentence that would hold it says
/// what became of the check; no zero stands for a check that did not run.</summary>
public class AccessCheckAbsentTests
{
    static readonly RepairUnit Wall = Ref("000B01", "Walls.esp");

    static AccessCheckFile Off(AccessCheckKind k, AccessProgramState state = AccessProgramState.Skipped) => new(k, state, "", "") { Why = "It was not planned in this run." };
    static AccessCheckFile Ran(ResultBuilder b) => b.Build() is var r ? new(r.Kind, AccessProgramState.Ran, AccessArms.Combined, "inputs-1") { ResultText = AccessJson.Write(r) } : null!;
    static ResultBuilder Player() => Players().Lost(ResultBuilder.Player("000A01"), R(Wall)).Accessible(ResultBuilder.Player("000A02")).NotAssessedAt(ResultBuilder.Player("000A07"), AccessStep.StanceReached);
    static ResultBuilder Npc() => Npcs().Lost(ResultBuilder.Npc("000A01"), R(Wall)).Accessible(ResultBuilder.Npc("000A02")).NotAssessedAt(ResultBuilder.Npc("000A07"), AccessStep.WalkingGroundAtUsePoint);
    static AccessJoinSaved Save(AccessCheckFile npc, AccessCheckFile player) => AccessJoinFile.Read(AccessJoinFile.Write(AccessJoinStep.Make(npc, player, [], AccessWordsTests.Names))).Saved!;

    static void Absent(AccessJoinSaved s, params string[] numbers)
    {
        var totals = JsonNode.Parse(AccessJoinFile.Write(s))!["join"]!["totals"]!.AsObject();
        foreach (var n in totals.Select(p => p.Key).Where(k => k.StartsWith("npc", StringComparison.Ordinal) || k.StartsWith("player", StringComparison.Ordinal)))
            Assert.True(totals[n] is null == numbers.Contains(n), $"{n} is {totals[n]?.ToJsonString() ?? "null"}");
    }

    [Fact]
    public void With_the_player_check_off_every_player_number_reads_that_it_did_not_run()
    {
        var s = Save(Ran(Npc()), Off(AccessCheckKind.PlayerAccess));
        Absent(s, "playerImpacts", "playerAccessible");
        Assert.Equal(["the player check did not run"], s.Join.WithoutNumber);
        Assert.Equal(new AccessViewWords("1 warning lists 1 interaction by NPCs; the player check did not run.", "The approach was measured clear for 1 NPC interaction; the player check did not run.",
                                         "1 NPC interaction could not be settled, for 1 reason listed with it."), s.Join.Words);
        var c = AccessCounting.Of(s.Join, (_, _) => false)!;                    // a filter that leaves nothing gives a zero to the check that ran only
        Assert.Equal(((int?)0, (int?)null), (c.Npc, c.Player));
        Assert.Equal("No warning lists an interaction by NPCs; the player check did not run.", AccessWords.Counts(c));
    }

    [Fact]
    public void With_the_NPC_check_off_every_NPC_number_reads_that_it_did_not_run()
    {
        var s = Save(Off(AccessCheckKind.NpcAccess), Ran(Player()));
        Absent(s, "npcImpacts", "npcAccessible", "npcLoadDoors", "npcOnlyCreatures", "npcCurrentWarnings");
        Assert.Equal(["the NPC check did not run"], s.Join.WithoutNumber);
        Assert.Equal(new AccessViewWords("1 warning lists 1 interaction by the player; the NPC check did not run.", "The approach was measured clear for 1 player interaction; the NPC check did not run.",
                                         "1 player interaction could not be settled, for 1 reason listed with it."), s.Join.Words);
        Assert.Null(AccessJoinFile.TotalsDisagreement(s));
    }

    [Fact]
    public void A_check_this_version_does_not_have_is_said_to_be_no_part_of_it()
    {
        const string gone = "the player check is not part of this version of SkyWright";
        var s = Save(Ran(Npc()), Off(AccessCheckKind.PlayerAccess) with { NotInThisVersion = true });
        Absent(s, "playerImpacts", "playerAccessible");
        Assert.Equal([gone], s.Join.WithoutNumber);
        Assert.Equal(($"1 warning lists 1 interaction by NPCs; {gone}.", $"The approach was measured clear for 1 NPC interaction; {gone}."), (s.Join.Words!.Warnings, s.Join.Words.KeepAccess));
        // the same check in this version, not chosen for the run
        Assert.Equal(["the player check did not run"], Save(Ran(Npc()), Off(AccessCheckKind.PlayerAccess)).Join.WithoutNumber);
    }

    [Fact]
    public void With_both_off_nothing_is_counted()
    {
        var s = Save(Off(AccessCheckKind.NpcAccess), Off(AccessCheckKind.PlayerAccess));
        Absent(s, "npcImpacts", "npcAccessible", "npcLoadDoors", "npcOnlyCreatures", "npcCurrentWarnings", "playerImpacts", "playerAccessible");
        Assert.Equal(new AccessViewWords("No warnings are counted here: the NPC check did not run and the player check did not run.", "", ""), s.Join.Words);
        Assert.Equal(AccessJoinFile.NoResultLabel, s.CountLabel);
        Assert.DoesNotContain("0", AccessWords.Counts(AccessCounting.Of(s.Join)!));
    }

    [Theory]
    [InlineData(AccessProgramState.Failed, "the player check failed")]
    [InlineData(AccessProgramState.Stopped, "the player check was stopped before it finished")]
    [InlineData(AccessProgramState.NotStarted, "the player check had not started when the scan ended")]
    [InlineData(AccessProgramState.Absent, "the player check left no result")]
    [InlineData(AccessProgramState.Stale, "the player check holds a result saved for other inputs")]
    public void A_check_that_ran_and_left_nothing_to_count_is_not_said_not_to_have_run(AccessProgramState state, string said)
    {
        var s = Save(Ran(Npc()), Off(AccessCheckKind.PlayerAccess, state));
        Assert.Equal($"1 warning lists 1 interaction by NPCs; {said}.", s.Join.Words!.Warnings);
        Assert.DoesNotContain("did not run", s.Join.Words.KeepAccess);
    }

    [Fact]
    public void Two_results_that_were_not_joined_each_say_so_where_the_others_number_would_stand()
    {
        var s = Save(Ran(Npc()), Ran(Player()) with { InputDigest = "inputs-2" });
        Assert.Equal(["1 warning lists 1 interaction by NPCs; the player check's results were not joined with these.",
                      "1 warning lists 1 interaction by the player; the NPC check's results were not joined with these."], s.Join.CheckViews.Select(v => v.Words!.Warnings));
    }

    [Fact]
    public void With_both_checks_on_no_sentence_says_that_one_is_absent()
    {
        var cfg = Cfg() with { Arms = AccessArmSelection.InPlace(new AccessSelectedMod("More Walls", ["Walls.esp"], [])) };
        var s = Save(Ran(new ResultBuilder(AccessCheckKind.NpcAccess, cfg).Accessible(ResultBuilder.Npc("000A01"))), Ran(new ResultBuilder(AccessCheckKind.PlayerAccess, cfg).Accessible(ResultBuilder.Player("000A01"))));
        Assert.True(s.Join.Verified);
        Assert.Empty(s.Join.WithoutNumber);
        Assert.Equal(("No warning lists an interaction.", "The approach was measured clear for 1 NPC interaction and 1 player interaction."), (s.Join.Words!.Warnings, s.Join.Words.KeepAccess));
    }
}
