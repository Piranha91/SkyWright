using System.Text.Json.Nodes;
using SkyWright.Engine;
using Workbench;
using Xunit;
using static SkyWright.Engine.Tests.Access.Findings.AccessNamedWalkCase;

namespace WorkbenchTests;

/// <summary>The list keeps "a named NPC's walk is open" and "is blocked" beside the interactions it calls clear, for a result just made and for one opened again.</summary>
[Collection("Shell")]
public sealed class AccessNamedWalkLinesTests
{
    static List<AccessLine> Lines(bool reopened, AccessFilter filter)
    {
        var saved = Saved(); if (reopened) saved = AccessJoinFile.Read(AccessJoinFile.Write(saved)).Saved!;
        return [.. AccessLines.Of(AccessRows.Of(saved) with { Names = Names }, new HashSet<string>(), null, filter)];
    }
    static List<AccessLine> InRoomOnly(IEnumerable<AccessLine> lines) => lines.Where(l => l.Text.Contains(": The approach is clear ", StringComparison.Ordinal)).ToList();

    [Theory, InlineData(false), InlineData(true)]
    public void The_list_says_for_whom_each_is_clear_and_whose_walk_is_open_or_blocked(bool reopened)
    {
        var lines = Lines(reopened, AccessFilter.None);
        Assert.Equal([CountLine], lines.Select(l => l.Text).Where(t => t.Contains("measured clear", StringComparison.Ordinal)));
        Assert.Equal(Rows, InRoomOnly(lines).Select(l => l.Text));
        // a click on one opens its object, and her own interaction stays the one that is not settled
        Assert.Equal([Own, Alone, Blocked, Before, Both], InRoomOnly(lines).Select(l => l.Target)); Assert.Single(lines, l => l.Text.StartsWith("Object: ", StringComparison.Ordinal));
    }

    /// <summary>What a result says of itself as a whole stands once, right after its counts, in every view of it: the pace it speaks for, and what an answer for an object a faction owns rests on. The second is not said where no answer rests on a faction's members.</summary>
    [Theory]
    [InlineData(true, true)] [InlineData(true, false)] [InlineData(false, false)]
    public void The_limits_of_the_whole_result_are_said_once_beside_the_counts(bool pace, bool faction)
    {
        AccessUseResult Made(string target) => InRoom(target) with { FactionMembersRead = faction ? true : null };
        var saved = AccessJoinFile.Read(AccessJoinFile.Write(Saved(Of(Made(Clear), Made(Alone)) with { PaceClaim = pace ? AccessSentences.NpcPace : null }))).Saved!;
        List<string> Said(AccessFilter f) => [.. AccessLines.Of(AccessRows.Of(saved) with { Names = Names }, new HashSet<string>(), null, f).Select(l => l.Text)];
        string[] claims = [.. new[] { pace ? AccessSentences.NpcPace : null, faction ? AccessSentences.FactionMembers : null }.OfType<string>()];
        foreach (var f in new[] { AccessFilter.None, new AccessFilter(Inn, null) })
            Assert.Equal(claims, Said(f).Where(t => t is AccessSentences.NpcPace or AccessSentences.FactionMembers));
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
            if (claims) npc = npc with { PaceClaim = AccessSentences.NpcPace, Uses = [.. npc.Uses.Select(u => u with { FactionMembersRead = true })] };
            return AccessRows.Of(AccessJoinFile.Read(AccessJoinFile.Write(AccessJoinStep.Make(AccessSaved.File(AccessCheckKind.NpcAccess, npc), AccessSaved.File(AccessCheckKind.PlayerAccess, player), []))).Saved!);
        }
        List<string> Lines(string? cell, bool claims = true) => [.. AccessLines.Of(View(claims), new HashSet<string>(), null, new(cell, check)).Select(l => l.Text)];
        string[] limits = npcs ? [AccessSentences.NpcPace, AccessSentences.FactionMembers] : [];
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
            r = r with { Uses = [.. r.Uses.Select(u => u with { Cell = Inn, Notes = notes, Covers = ["Someone owns it and is placed elsewhere."] })] };
            return [.. AccessLines.Of(AccessRows.Of(AccessJoinFile.Read(AccessJoinFile.Write(Saved(r))).Saved!) with { Names = Names }, new HashSet<string>(), null, AccessFilter.None)];
        }
        var (with, without) = (Said(gap), Said()); int at = with.FindIndex(l => l.Text.Contains("belongs to the faction Guild", StringComparison.Ordinal));
        Assert.Equal("SweepIdleMarker belongs to the faction Guild, and SkyWright couldn't identify every eligible member of the faction Guild.", with[at].Text); Assert.Equal(AccessLineKind.Detail, with[at].Kind);
        Assert.Equal(AccessLineKind.Interaction, with.Take(at).Last(l => l.Kind != AccessLineKind.Detail).Kind);
        with.RemoveAt(at); Assert.Equal(without.Select(l => (l.Kind, l.Text)), with.Select(l => (l.Kind, l.Text)));
    }

    /// <summary>A way that is clear for whoever comes in by a door says nothing of a person the records send there from elsewhere, nor of users that were not read. That limit stands beside the count and with the object, in the whole list,
    /// in its room's and after the file is opened again; an object whose users were read and are none has no such line.</summary>
    [Theory]
    [InlineData(AccessUsersKind.People, false)] [InlineData(AccessUsersKind.People, true)] [InlineData(AccessUsersKind.NotRead, false)] [InlineData(AccessUsersKind.NotRead, true)] [InlineData(AccessUsersKind.NotNamed, true)]
    public void A_clear_way_is_shown_with_the_users_it_was_not_checked_for(AccessUsersKind kind, bool reopened)
    {
        string name = $"SweepIdleMarker ({Alone})"; bool limited = kind != AccessUsersKind.NotNamed;
        AccessPersonUser Guard(string key) => new(key, "Guard (0558F9:Skyrim.esm)", AccessUserTie.Package, AccessUserWay.Link, AccessAtLoad.On, false, "036F9F:Skyrim.esm", AccessAtLoad.On, "016E02:Skyrim.esm");
        var users = new AccessObjectUsers(kind, []) { People = kind == AccessUsersKind.People ? [Guard("0558FA:Skyrim.esm"), Guard("0558FC:Skyrim.esm")] : [], NotRead = kind == AccessUsersKind.NotRead ? [AccessUsersGap.LinkFromObject] : [] };
        string said = AccessSentences.WhomTheRecordsSend(users, name); var clear = InRoom(Alone);
        var u = clear with { SpeaksFor = 0, ReachedFrom = [new(AccessStartKind.DoorArrival, "013DD2:Skyrim.esm")], Users = users, Outcome = limited ? clear.Outcome with { UsersNotJudged = said } : clear.Outcome with { TiedToNobody = said } };
        var saved = Saved(Of(InRoom(Clear), u)); if (reopened) saved = AccessJoinFile.Read(AccessJoinFile.Write(saved)).Saved!;
        List<AccessLine> Shown(AccessFilter f) => [.. AccessLines.Of(AccessRows.Of(saved) with { Names = Names }, new HashSet<string>(), null, f)];
        string row = "SweepIdleMarker in Four Shields Tavern (reference 00054A15 in Skyrim.esm): The approach is clear from a door of this room. No NPC starts in it. " + (kind == AccessUsersKind.People
            ? "The records identify 2 people as users of SweepIdleMarker, and no way to it was checked for any of them." : "Whether a person comes to SweepIdleMarker is not known: for it, or a marker that leads to it, another object is linked to it, and what that link is for was not read.");
        string count = limited ? "The approach was measured clear for 1 NPC interaction; the player check did not run. 1 other NPC interaction was measured clear from the starts in its room, while a person the records identify as a user was not checked or whom they send there was not read in full; it is listed with that limit."
            : "The approach was measured clear for 2 NPC interactions; the player check did not run.";
        Assert.Equal([count], Shown(AccessFilter.None).Select(l => l.Text).Where(t => t.Contains("measured clear", StringComparison.Ordinal)));
        foreach (var f in new[] { AccessFilter.None, new AccessFilter(Inn, null) })
            Assert.Equal(limited ? [(AccessLineKind.NotSettled, row, Alone)] : [], InRoomOnly(Shown(f)).Select(l => (l.Kind, l.Text, l.Target!)));
        Assert.Empty(InRoomOnly(Shown(new("0AAAAA:Skyrim.esm", null))));
    }

    /// <summary>A user who starts in the room and did not get there stands beside the clear way and is counted apart from the full clearances, also of a file opened again; one whom a levelled list places is no certain person.</summary>
    [Theory]
    [InlineData(AccessStartGap.NoWayFound, 1, null, "from the starting point in it that a levelled list may fill. The records send whoever a levelled list may place at reference 0000F001 in Skyrim.esm in this room to SweepIdleMarker, and no way to SweepIdleMarker was found from there.")]
    [InlineData(AccessStartGap.NoWayFound, 2, null, "from any of the 2 starting points in it that a levelled list may fill. The records send whoever a levelled list may place at reference 0000F001 in Skyrim.esm and reference 0000F002 in Skyrim.esm in this room to SweepIdleMarker, and no way to SweepIdleMarker was found from there.")]
    [InlineData(AccessStartGap.NoPlace, 0, "Ildene", "for the NPC who starts in it. The records identify Ildene as a user of SweepIdleMarker. Ildene starts in this room, and no usable starting point was found there, so no way to SweepIdleMarker was measured from it.")]
    [InlineData(AccessStartGap.OnlyWithAllowance, 0, "Ildene,Rhiada", "for any of the 2 NPCs who start in it. The records identify Ildene and Rhiada as users of SweepIdleMarker. They start in this room, and the check found a way to SweepIdleMarker from there only when it treated uncertain passages as open.")]
    [InlineData(AccessStartGap.NotAtTheObject, 0, "A,B,C,D", "for any of the 4 NPCs who start in it. The records identify 4 NPCs who start in this room as users of SweepIdleMarker. For each of them, the way found from there ends near SweepIdleMarker, with the last step not confirmed.")]
    public void A_user_who_starts_in_the_room_and_did_not_get_there_is_shown_beside_the_count(AccessStartGap gap, int filled, string? names, string then)
    {
        foreach (bool reopened in new[] { false, true })
        {
            var saved = Saved(Of(InRoom(Clear), Short(Alone, gap, filled, names?.Split(',') ?? []))); if (reopened) saved = AccessJoinFile.Read(AccessJoinFile.Write(saved)).Saved!;
            var lines = AccessLines.Of(AccessRows.Of(saved) with { Names = Names }, new HashSet<string>(), null, AccessFilter.None);
            Assert.Equal([(AccessLineKind.NotSettled, "SweepIdleMarker in Four Shields Tavern (reference 00054A15 in Skyrim.esm): The approach is clear from a door of this room. It was not shown to be clear " + then)], InRoomOnly(lines).Select(l => (l.Kind, l.Text)));
            Assert.Equal("The approach was measured clear for 1 NPC interaction; the player check did not run. 1 other NPC interaction was measured clear from the starts in its room, while no way was confirmed for a user who starts in the room; it is listed with that limit.", Assert.Single(lines, l => l.Text.Contains("was measured clear for", StringComparison.Ordinal)).Text);
        }
    }

    /// <summary>The app shows from where it is clear by the starts that got there, whatever the room holds, also of a file opened again.</summary>
    [Theory]
    [InlineData("10E3BD", 0, 0, 1, 7, 8, "from a door of this room. It was not shown to be clear for any of the 7 NPCs who start in it or from any of the 8 starting points in it that a levelled list may fill")]
    [InlineData("000BC2", 0, 0, 1, 1, 0, "from a door of this room. It was not shown to be clear for the NPC who starts in it")] [InlineData("002F38", 0, 0, 3, 0, 0, "from 3 doors of this room. No NPC starts in it")]
    [InlineData("0CC86E", 1, 0, 4, 10, 2, "for 1 NPC who starts in this room, and from 4 doors of this room. It was not shown to be clear for any of the 10 other NPCs who start in it or from any of the 2 starting points in it that a levelled list may fill")]
    [InlineData("0CC86F", 1, 0, 4, 10, 2, "for 1 NPC who starts in this room, and from 4 doors of this room. It was not shown to be clear for any of the 10 other NPCs who start in it or from any of the 2 starting points in it that a levelled list may fill")]
    [InlineData("0CC862", 8, 0, 4, 0, 0, "for 8 NPCs who start in this room, and from 4 doors of this room")] [InlineData("02E93D", 3, 0, 0, 0, 0, "for 3 NPCs who start in this room")]
    [InlineData("0C6CF4", 0, 4, 0, 0, 0, "from 4 starting points in this room that a levelled list may fill")] [InlineData("0AAAAA", 2, 1, 1, 1, 0, "for 2 NPCs who start in this room, from 1 starting point in this room that a levelled list may fill, and from a door of this room. It was not shown to be clear for the other NPC who starts in it")]
    public void The_line_says_the_starts_that_got_there_and_not_the_rooms_NPCs(string marker, int npcs, int filled, int doors, int npcsNot, int filledNot, string from)
    {
        var saved = Saved(Of(From(marker + ":Skyrim.esm", npcs, filled, doors, npcsNot, filledNot)));
        foreach (var s in new[] { saved, AccessJoinFile.Read(AccessJoinFile.Write(saved)).Saved! })
            Assert.Contains($": The approach is clear {from}. ", Assert.Single(InRoomOnly([.. AccessLines.Of(AccessRows.Of(s) with { Names = Names }, new HashSet<string>(), null, AccessFilter.None)])).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_room_shows_its_own_and_another_room_none()
    {
        Assert.Equal(Rows, InRoomOnly(Lines(true, new(Inn, null))).Select(l => l.Text));
        Assert.Empty(InRoomOnly(Lines(true, new("0AAAAA:Skyrim.esm", null))));
    }

    /// <summary>A joined file without the list is never shown as if it had none: no count line stands without what belongs beside it.</summary>
    [Fact]
    public void A_joined_file_without_the_list_is_not_shown_as_one_with_none()
    {
        var node = JsonNode.Parse(AccessJoinFile.Write(Saved()))!; node["join"]!.AsObject().Remove("clearInRoom");
        using var f = AccessSaved.Bundle(node.ToJsonString()); var v = AccessSaved.Open(f).In(ReportMode.LoadOrder).Access!;
        Assert.Equal((AccessBanner.Unreadable, "These results do not record whether another NPC's walk is open or blocked beside the interactions they call clear, so SkyWright hid the NPC and player access findings. Scan the same mods again."), (v.Banner, v.Reason));
    }
}
