using SkyWright.Engine;
using Xunit;
using static SkyWright.Engine.Tests.Access.Findings.ResultBuilder;

namespace SkyWright.Engine.Tests.Access.Findings;

/// <summary>The reviewer's two-chair comparison: a wall across the room keeps NPCs from both chairs, and a box around chair A
/// keeps them from it as well. Taking the wall away gives chair B back; chair A still needs its box gone.</summary>
public class AccessTwoChairTests
{
    static readonly RepairUnit Wall = Ref("000B01", "Walls.esp"), Box = Ref("000B02", "BoxA.esp");
    static readonly AccessUse A = Npc("000A01"), B = Npc("000A07");

    static ResultBuilder Both() => Npcs().Lost(A, new Rep([Wall, Box], Needed: [Wall, Box], Restores: [Blocks(Wall), Blocks(Box)])).Lost(B, new Rep([Wall], Restores: [Blocks(Wall)]));
    static ResultBuilder WallGone() => Npcs().Lost(A, new Rep([Box], Restores: [Blocks(Box)])).Accessible(B);

    static AccessCheckFile File(ResultBuilder npc) => new(AccessCheckKind.NpcAccess, AccessProgramState.Ran, AccessArms.Combined, "inputs-1") { ResultText = AccessJson.Write(npc.Build()) };
    static readonly AccessCheckFile NoPlayer = new(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, "", "") { Why = "The player check was not planned in this run, so its uses are not in this view." };
    static AccessJoinSaved Save(ResultBuilder npc) => AccessJoinStep.Make(File(npc), NoPlayer, [], AccessWordsTests.Names);

    static AccessFinding Finding(AccessJoinResult j, RepairUnit u) => Assert.Single(j.Warnings, w => w.Units.Any(x => x.Identity == u.Identity));
    static IEnumerable<string> Uses(AccessFinding f) => f.Impacts.Select(i => i.Use.Target).Order(StringComparer.Ordinal);

    [Fact]
    public void The_shared_wall_is_one_warning_listing_both_chairs_and_the_box_stays_a_repair_of_its_own()
    {
        var j = AccessJoinFile.Read(AccessJoinFile.Write(Save(Both()))).Saved!.Join;
        Assert.Equal(2, j.Warnings.Count);
        var wall = Finding(j, Wall);
        var box = Finding(j, Box);
        Assert.Equal([A.Target, B.Target], Uses(wall));
        Assert.Equal([A.Target], Uses(box));
        Assert.Equal("ShackWall01 added by More Walls blocks the walk to 2 NPC interactions.", wall.Words!.Title);
        Assert.Equal("The approach is clear again once you remove ShackWall01 added by More Walls. For Noble Chair, also remove Crate added by BoxA.esp.", wall.Words.Repair);
        Assert.Equal("The approach is clear again once you remove Crate added by BoxA.esp, and also remove ShackWall01 added by More Walls.", box.Words!.Repair);
        // two warnings, two interactions; the chair behind both is counted once
        var c = AccessCounting.Of(j)!;
        Assert.Equal((2, 2, 1, 0), (c.Warnings, c.Interactions, c.ListedUnderSeveral, c.HostedElsewhere));
        Assert.Equal((2, 2), (j.Totals.Warnings, j.Totals.LostUses));
    }

    static AccessRecheckResult Recheck(ResultBuilder after)
    {
        var r = AccessJoinStep.Recheck(AccessJoinFile.Write(Save(Both())), File(after), NoPlayer, names: AccessWordsTests.Names);
        Assert.Null(r.Refusal);
        Assert.Null(r.Saved!.Recheck.Refusal);
        return AccessJoinFile.ReadRecheck(AccessJoinFile.WriteRecheck(r.Saved))!.Recheck;
    }

    static string States(AccessRecheckResult r) => string.Join("; ", r.Members.Select(m => $"{(m.Identity.Contains(A.Target, StringComparison.Ordinal) ? "A" : "B")} {m.State}").Order(StringComparer.Ordinal).Distinct());
    static WarningRecheck Of(AccessRecheckResult r, RepairUnit u) => r.Warnings.Single(w => w.FindingId == Finding(Save(Both()).Join, u).FindingId);

    [Fact]
    public void With_only_the_wall_gone_the_open_chair_is_clear_again_and_the_boxed_one_is_still_blocked()
    {
        var r = Recheck(WallGone());
        Assert.Equal("A StillBlocked; B ClearAgain", States(r));
        // the wall is out of it for both chairs, which is not said of the box; the warning stays while one of them is out of reach
        Assert.Equal((false, 1, 1, 0), (Of(r, Wall).Cleared, Of(r, Wall).UsesWorkAgain, Of(r, Wall).UsesStillOut, Of(r, Wall).UsesNotMeasured));
        Assert.Equal((false, 0, 1, 0), (Of(r, Box).Cleared, Of(r, Box).UsesWorkAgain, Of(r, Box).UsesStillOut, Of(r, Box).UsesNotMeasured));
        Assert.Equal("ShackWall01 added by More Walls no longer blocks any of these interactions. Of 2 interactions, 1 is clear again and 1 is still blocked by something else. "
                     + "The earlier change no longer blocks Noble Chair in Dengeir's Hall, but another one does: NPCs' walk to Noble Chair in Dengeir's Hall is blocked.", Of(r, Wall).Words);
        Assert.StartsWith("Crate added by BoxA.esp still blocks this interaction. ", Of(r, Box).Words);
        var left = Assert.Single(Save(WallGone()).Join.Warnings);
        Assert.Equal([A.Target], Uses(left));
    }

    [Fact]
    public void With_only_the_box_gone_neither_chair_is_clear_and_the_wall_still_stands()
    {
        var r = Recheck(Npcs().Lost(A, new Rep([Wall], Restores: [Blocks(Wall)])).Lost(B, new Rep([Wall], Restores: [Blocks(Wall)])));
        Assert.Equal("A StillBlocked; B StillBlocked", States(r));
        Assert.False(Of(r, Wall).Cleared);
        Assert.False(Of(r, Box).Cleared);   // neither chair was measured to work again
    }

    [Fact]
    public void A_change_missing_from_the_later_repair_is_called_cleared_only_when_the_others_alone_clear_the_way()
    {
        // the wall now needs a cupboard gone beside it: that says nothing of whether the box still blocks
        var cupboard = Ref("000B07", "Cupboard.esp");
        var r = Recheck(Npcs().Lost(A, new Rep([Wall, cupboard], Needed: [Wall, cupboard])).Accessible(B));
        Assert.Equal("A StillBlocked; B ClearAgain", States(r));
        Assert.False(Of(r, Box).Cleared);
        Assert.False(Of(r, Wall).Cleared);
    }

    [Fact]
    public void With_both_gone_both_are_clear_and_with_both_back_neither_is()
    {
        var gone = Recheck(Npcs().Accessible(A).Accessible(B));
        Assert.Equal("A ClearAgain; B ClearAgain", States(gone));
        Assert.All(gone.Warnings, w => Assert.True(w.Cleared));
        var back = Recheck(Both());
        Assert.Equal("A StillBlocked; B StillBlocked", States(back));
        Assert.All(back.Warnings, w => Assert.False(w.Cleared));
    }
}
