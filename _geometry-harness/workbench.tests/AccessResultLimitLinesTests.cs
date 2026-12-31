using SkyWright.Engine;
using Workbench;
using Xunit;
using static SkyWright.Engine.Tests.Access.Findings.AccessInnCase;

namespace WorkbenchTests;

/// <summary>What the list says of an NPC result as a whole, and the note that keeps an object's owners from being known.</summary>
[Collection("Shell")]
public sealed class AccessResultLimitLinesTests
{
    /// <summary>What a result says of itself as a whole stands once, right after its counts, in every view of it: the pace it speaks for, and what an answer for an object a faction owns rests on. The second is not said where no answer rests on a faction's members.</summary>
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void The_limits_of_the_whole_result_are_said_once_beside_the_counts(bool pace)
    {
        var saved = AccessJoinFile.Read(AccessJoinFile.Write(Saved(Of(InRoom(Clear), InRoom(Alone)) with { PaceClaim = pace ? AccessSentences.NpcPace : null }))).Saved!;
        List<string> Said(AccessFilter f) => [.. AccessLines.Of(AccessRows.Of(saved) with { Names = Names }, new HashSet<string>(), null, f).Select(l => l.Text)];
        string[] claims = pace ? [AccessSentences.NpcPace] : [];
        foreach (var f in new[] { AccessFilter.None, new AccessFilter(Inn, null) })
            Assert.Equal(claims, Said(f).Where(t => t is AccessSentences.NpcPace));
        var all = Said(AccessFilter.None); int count = all.FindIndex(t => t.Contains("measured clear", StringComparison.Ordinal)); Assert.True(count >= 0); Assert.Equal(claims, all.Skip(count + 1).Take(claims.Length));
        // the end of the other check, said later, leaves them as they are
        Assert.Equal(saved.Join.Words!.Claims, AccessJoin.WithEnd(saved, AccessCheckKind.PlayerAccess, AccessProgramState.NotStarted, "why").Join.Words!.Claims);
    }

    /// <summary>The limits are the NPC check's own, so they stand where the filter's choice includes NPCs, also where that part of the result has nothing in it, and never where the player alone is chosen.</summary>
    [Theory]
    [InlineData(null, true)] [InlineData(AccessKinds.NpcCheckId, true)] [InlineData(AccessKinds.PlayerCheckId, false)]
    public void The_limits_of_the_NPC_results_follow_whom_the_filter_asks_for(string? check, bool npcs)
    {
        SkyWright.Engine.Tests.Access.Findings.ResultBuilder New(AccessCheckKind kind) => new(kind, AccessSaved.Config());
        AccessView View(bool claims)
        {
            var npc = New(AccessCheckKind.NpcAccess).Accessible(SkyWright.Engine.Tests.Access.Findings.ResultBuilder.Npc("000A01")).Build(); var player = New(AccessCheckKind.PlayerAccess).Accessible(SkyWright.Engine.Tests.Access.Findings.ResultBuilder.Player("000A02")).Build();
            if (claims) npc = npc with { PaceClaim = AccessSentences.NpcPace };
            return AccessRows.Of(AccessJoinFile.Read(AccessJoinFile.Write(AccessJoinStep.Make(AccessSaved.File(AccessCheckKind.NpcAccess, npc), AccessSaved.File(AccessCheckKind.PlayerAccess, player), []))).Saved!);
        }
        List<string> Lines(string? cell, bool claims = true) => [.. AccessLines.Of(View(claims), new HashSet<string>(), null, new(cell, check)).Select(l => l.Text)];
        string[] limits = npcs ? [AccessSentences.NpcPace] : [];
        string count = AccessTally.Filter(View(true), null, check).CountWords!, clear = "The approach was measured clear for 1 NPC interaction and 1 player interaction."; Assert.Equal((1, 1), (View(true).Source!.Totals.NpcAccessible, View(true).Source!.Totals.PlayerAccessible));
        // the whole list: what it is without the limits, and they after the last count
        var plain = Lines(null, claims: false); Assert.Equal(check is null ? clear : count, plain[^1]); Assert.Equal([.. plain, .. limits], Lines(null));
        // a room with nothing of the result in it: the choice decides, not the count
        Assert.Equal([.. Lines("0AAAAA:Skyrim.esm", claims: false), .. limits], Lines("0AAAAA:Skyrim.esm"));
    }

    /// <summary>A use stopped for the room's own NPC, whose owners are not all known: the app says so once, as a note under that interaction.</summary>
    [Fact]
    public void What_keeps_the_owners_from_being_known_is_one_note_under_the_stopped_interaction()
    {
        string gap = AccessSentences.OwnersNotAllKnown($"SweepIdleMarker ({Alone})", "the faction Guild (000F01:Skyrim.esm)", "SkyWright couldn't identify every eligible member of the faction Guild (000F01:Skyrim.esm)");
        List<AccessLine> Said(params string[] notes)
        {
            var r = SkyWright.Engine.Tests.Access.Findings.ResultBuilder.Npcs().Lost(Use(Alone), new SkyWright.Engine.Tests.Access.Findings.ResultBuilder.Rep([SkyWright.Engine.Tests.Access.Findings.ResultBuilder.Ref("000B01", "Wall.esp")])).Build();
            r = r with { Uses = [.. r.Uses.Select(u => u with { Cell = Inn, Notes = notes })] };
            return [.. AccessLines.Of(AccessRows.Of(AccessJoinFile.Read(AccessJoinFile.Write(Saved(r))).Saved!) with { Names = Names }, new HashSet<string>(), null, AccessFilter.None)];
        }
        var (with, without) = (Said(gap), Said()); int at = with.FindIndex(l => l.Text.Contains("belongs to the faction Guild", StringComparison.Ordinal));
        Assert.Equal("SweepIdleMarker belongs to the faction Guild, and SkyWright couldn't identify every eligible member of the faction Guild.", with[at].Text); Assert.Equal(AccessLineKind.Detail, with[at].Kind);
        Assert.Equal(AccessLineKind.Interaction, with.Take(at).Last(l => l.Kind != AccessLineKind.Detail).Kind);
        with.RemoveAt(at); Assert.Equal(without.Select(l => (l.Kind, l.Text)), with.Select(l => (l.Kind, l.Text)));
    }
}
