using SkyWright.Engine;
using Xunit;
using static SkyWright.Engine.Tests.Access.Findings.ResultBuilder;

namespace SkyWright.Engine.Tests.Access.Findings;

/// <summary>Plan 13.117 (9): the four ways an interaction does not come back at a recheck, each with its own state and
/// sentence, and what a warning says of them.</summary>
public class AccessMemberTests
{
    static readonly RepairUnit Hall = Nav("000D01"), Box = Ref("000B02", "BoxA.esp");
    static readonly AccessUse Chair = Npc("000A01"), Bench = Npc("000A02");

    static AccessJoinResult Before() => AccessJoin.Join(Receipt(Npcs().Lost(Chair, R(Hall)).Lost(Bench, R(Hall)).Build()), Receipt(Players().Build()), [], AccessWordsTests.Names);

    static (AccessMemberRecheck Member, RowStatus Status, WarningRecheck Warning) Recheck(ResultBuilder? after, AccessRow? answer = null)
    {
        var r = AccessRecheck.Of(Before(), answer is null ? after?.Build() : after!.Build([answer]), Players().Build(), AccessWordsTests.Names);
        string id = AccessIdentity.Row(Chair, Hall.FormKey);
        return (Assert.Single(r.Members, m => m.Identity == id), r.Rows[id], Assert.Single(r.Warnings));
    }

    static AccessRow Row(RowStatus s) => Before().Rows.Single(r => r.Use.Target == Chair.Target) with { Status = s };

    [Fact]
    public void Clear_again()
    {
        var (m, _, w) = Recheck(Npcs().Accessible(Chair).Accessible(Bench));
        Assert.Equal((AccessMemberState.ClearAgain, "NPCs can walk to Noble Chair in Dengeir's Hall again."), (m.State, m.Words));
        Assert.Equal("Narrow Halls' navmesh edit no longer blocks any of these interactions. 2 of 2 interactions are clear again.", w.Words);
    }

    [Fact]
    public void Still_blocked_by_the_same_change()
    {
        var (m, _, w) = Recheck(Npcs().Lost(Chair, R(Hall)).Accessible(Bench));
        Assert.Equal((AccessMemberState.StillBlocked, "Still blocked: NPCs' walk to Noble Chair in Dengeir's Hall is blocked."), (m.State, m.Words));
        Assert.Equal("Narrow Halls' navmesh edit still blocks some of these interactions, or some were not measured to the end. 1 of 2 interactions is clear again. "
                     + "Still blocked: NPCs' walk to Noble Chair in Dengeir's Hall is blocked.", w.Words);
    }

    [Fact]
    public void Still_blocked_by_something_farther_on_says_the_earlier_change_no_longer_blocks()
    {
        var (m, s, w) = Recheck(Npcs().Add(Chair, LostAt(AccessStep.BodyRoomAtEntry), [R(Box)]).Accessible(Bench));
        Assert.Equal((CauseStatus.Cleared, UseStatus.StillOutOfReach), (s.Cause, s.Use));
        Assert.Equal((AccessMemberState.StillBlocked, "The earlier change no longer blocks Noble Chair in Dengeir's Hall, but another one does: "
                      + "There is no room left for NPCs to stand where they step up to Noble Chair in Dengeir's Hall."), (m.State, m.Words));
        Assert.True(w.Cleared);
    }

    [Fact]
    public void Not_measured_to_the_end_gives_the_reason()
    {
        var (m, _, _) = Recheck(Npcs().NotAssessedAt(Chair, AccessStep.WalkingGroundAtUsePoint).Accessible(Bench));
        Assert.Equal(AccessMemberState.NotMeasured, m.State);
        Assert.StartsWith("Noble Chair in Dengeir's Hall was not measured to the end this time. ", m.Words);
        Assert.Contains("now has a 64-unit break", m.Words);
        Assert.DoesNotContain("gives no reason", m.Words);
    }

    [Fact]
    public void Missing_from_the_later_scan_proves_nothing()
    {
        var (m, s, w) = Recheck(Npcs().Accessible(Bench));
        Assert.Equal((AccessMemberState.MissingFromLaterScan, "The later scan holds no result for Noble Chair in Dengeir's Hall, which does not show that its approach was cleared."), (m.State, m.Words));
        Assert.Equal(CauseStatus.NotMeasured, s.Cause);
        Assert.False(w.Cleared);
        // a check that left no later result at all is another thing than a use missing from one
        var none = Recheck(null);
        Assert.Equal(AccessMemberState.NotMeasured, none.Member.State);
        Assert.Contains("The NPC check left no later result to compare", none.Member.Words);
    }

    [Fact]
    public void No_longer_there_needs_the_proof_and_clears_no_cause()
    {
        // the check's own answer, with its proof
        var (m, _, w) = Recheck(Npcs().Accessible(Bench), Row(new RowStatus(CauseStatus.NotMeasured, UseStatus.NoLongerPresent, "Strip.esp deletes the chair")));
        Assert.Equal((AccessMemberState.NoLongerPresent, "Noble Chair in Dengeir's Hall is no longer there to use in the same way: Strip.esp deletes the chair."), (m.State, m.Words));
        Assert.Equal((1, 0, 0, 1), (w.UsesWorkAgain, w.UsesStillOut, w.UsesNotMeasured, w.UsesGone));
        Assert.False(w.Cleared);
        // without a proof it is only not measured
        Assert.Equal(AccessMemberState.NotMeasured, Recheck(Npcs().Accessible(Bench), Row(new RowStatus(CauseStatus.NotMeasured, UseStatus.NoLongerPresent))).Member.State);
        // a later result that says a mod switched it off is such a proof
        var off = Recheck(Npcs().Accessible(Bench).Use(new AccessUseResult(Chair, "000C01:Chairs.esp", new AccessOutcome(AccessOutcomeKind.StateChanged, AccessStep.Start, Mod: "Strip.esp"), [], [], [], null, "test", [])));
        Assert.Equal((AccessMemberState.NoLongerPresent, CauseStatus.NotMeasured), (off.Member.State, off.Status.Cause));
        Assert.Contains("Narrow Halls switches Noble Chair", off.Member.Words);
    }

    [Fact]
    public void A_recheck_without_names_uses_the_names_the_earlier_join_was_saved_with()
    {
        var r = AccessRecheck.Of(Before(), Npcs().Accessible(Bench).Build(), Players().Build());
        Assert.Contains(r.Members, m => m.Words.Contains("Noble Chair in Dengeir's Hall", StringComparison.Ordinal));
        Assert.All(r.Members.Select(m => m.Words).Concat(r.Warnings.Select(w => w.Words)), t => Assert.DoesNotContain(".esp:", t));
    }

    [Fact]
    public void A_later_result_that_spells_the_plugin_in_other_case_answers_the_same_row()
    {
        // the later result spells the plugin in capitals and finds the chair clear
        var later = Npcs().Accessible(new AccessUse(AccessCheckKind.NpcAccess, "sit", "000A01:CHAIRS.ESP", AccessActors.NpcsInRoom)).Build();
        var before = AccessJoin.Join(Receipt(Npcs().Lost(Npc("000A01"), R(Box)).Build()), Receipt(Players().Build()), []);
        Assert.Equal(new RowStatus(CauseStatus.Cleared, UseStatus.WorksAgain), Assert.Single(AccessRecheck.Of(before, later, Players().Build()).Rows).Value);
    }
}
