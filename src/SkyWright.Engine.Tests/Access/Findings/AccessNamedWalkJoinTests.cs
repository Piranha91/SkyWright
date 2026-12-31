using System.Text.Json.Nodes;
using SkyWright.Engine;
using Xunit;
using static SkyWright.Engine.Tests.Access.Findings.AccessNamedWalkCase;
using static SkyWright.Engine.Tests.Access.Findings.ResultBuilder;

namespace SkyWright.Engine.Tests.Access.Findings;

/// <summary>An interaction that is clear for the NPCs of its room is no full clearance while the walk of an owner or another named NPC is open or blocked: the joined file counts each of the two apart and says whose walk it is.</summary>
public class AccessNamedWalkJoinTests
{
    /// <summary>Each as the file holds it: how many named walks are open, how many are blocked, how many of those were open in the load order they were compared with, and the sentence.</summary>
    static List<string> Listed(AccessJoinSaved saved) =>
        [.. (JsonNode.Parse(AccessJoinFile.Write(saved))!["join"]!["clearInRoom"]?.AsArray() ?? []).Select(x => $"{x!["use"]!["target"]} {x["open"]!.AsArray().Count}/{x["blocked"]!.AsArray().Count}/{x["openBefore"]!.AsArray().Count}: {x["words"]}")];

    [Fact]
    public void The_count_line_keeps_an_open_and_a_blocked_named_walk_apart_from_a_full_clearance()
    {
        var j = Saved().Join;
        Assert.Equal(CountLine, j.Words!.KeepAccess);
        // each counted once: six clear in all, and the one that is not settled is her own interaction
        Assert.Equal((6, 6), (j.Totals.NpcAccessible, j.KeepsAccess.Count));
        Assert.Equal("1 NPC interaction could not be settled, for 1 reason listed with it.", j.Words.NotSettled);
        Assert.Equal([AccessIdentity.Use(HerOwn)], j.NotSettledGroups.SelectMany(g => g.Uses));
    }

    [Fact]
    public void Each_of_them_is_listed_once_with_whose_walk_it_is_and_why()
    {
        Assert.Equal([$"{Own} 1/0/0: {JulienneOpen}", $"{Alone} 1/0/0: {JulienneOpen}", $"{Blocked} 0/1/1: {FaidaBlocked}", $"{Before} 0/1/0: {FaidaBefore}", $"{Both} 1/1/1: {OpenAndBlocked}"], Listed(Saved()));
    }

    /// <summary>An object is called by the scan's name, else by the one the check saved with it, else by its plugin; an NPC the scan has no name of keeps the editor id the check saved.</summary>
    [Theory]
    [InlineData(Alone, "SweepIdleMarker", "SweepIdleMarker in Four Shields Tavern (reference 00054A15 in Skyrim.esm): ")]
    [InlineData(Both, "BrowseIdleMarker", "BrowseIdleMarker in Four Shields Tavern (reference 00054A22 in Skyrim.esm): ")]
    [InlineData(Both, null, "an object from Skyrim.esm in Four Shields Tavern (reference 00054A22): ")]
    public void An_object_the_scan_has_no_name_of_is_called_as_the_check_saved_it(string target, string? saved, string said)
    {
        var maro = new AccessNamedElsewhere("044051:Skyrim.esm", "GaiusMaro (044050:Skyrim.esm)", "idle", target, null, true, null, null, null);
        var j = AccessJoinFile.Read(AccessJoinFile.Write(Saved(Of(InRoom(target, maro) with { TargetName = saved })))).Saved!.Join; string line = AccessObjects.InRoomOnly(Assert.Single(j.ClearInRoom!), Names);
        Assert.StartsWith(said + "The approach is clear for 1 NPC who starts in this room. GaiusMaro owns ", line, StringComparison.Ordinal);
    }

    /// <summary>With none clear for everybody there is no "clear for 0" before them, and the check that is not in the view is still named, also once its receipt says how it ended.</summary>
    [Fact]
    public void With_no_full_clearance_the_line_opens_with_the_interaction_that_is_clear_inside_its_room()
    {
        const string Open = "1 NPC interaction was measured clear inside its room, while the walk of an NPC who owns the object or is named for it could not be judged; it is listed with that NPC and the reason.",
                     Shut = "NPC interaction was measured clear inside its room, while the walk of an NPC who owns the object or is named for it is blocked", Before = " (that walk was open in the load order it was compared with)", Its = "; it is listed with that NPC.";
        var one = Saved(Of(InRoom(Alone, Julienne(Alone))));
        Assert.Equal($"{Open} The player check did not run.", one.Join.Words!.KeepAccess);
        Assert.Equal($"{Open} The player check had not started when the scan ended.", AccessJoin.WithEnd(one, AccessCheckKind.PlayerAccess, AccessProgramState.NotStarted, "why").Join.Words!.KeepAccess);
        Assert.Equal($"1 {Shut}{Before}{Its} The player check did not run.", Saved(Of(InRoom(Blocked, Faida(Blocked)))).Join.Words!.KeepAccess);
        Assert.Equal($"1 {Shut}{Its} The player check did not run.", Saved(Of(InRoom(Blocked, Faida(Blocked, AccessOutcomeKind.AlreadyOutOfReachBefore)))).Join.Words!.KeepAccess);
        Assert.Equal($"{Open} 1 other {Shut}{Before}{Its} The player check did not run.", Saved(Of(InRoom(Alone, Julienne(Alone)), InRoom(Blocked, Faida(Blocked)))).Join.Words!.KeepAccess);
        Assert.Contains("is blocked (for all of them that walk was open in the load order it was compared with); each is", Saved(Of(InRoom(Alone, Faida(Alone)), InRoom(Blocked, Faida(Blocked)))).Join.Words!.KeepAccess, StringComparison.Ordinal);
        // an open walk and a blocked one on one object: counted once, and the block is said in the line
        string Mixed(AccessOutcomeKind faida) => Saved(Of(InRoom(Both, Julienne(Both), Faida(Both, faida)))).Join.Words!.KeepAccess;
        const string Another = "could not be judged (the walk of another such NPC is blocked";
        Assert.Equal(Open.Replace("could not be judged", $"{Another} and was open in the load order it was compared with)") + " The player check did not run.", Mixed(AccessOutcomeKind.Lost));
        Assert.Equal(Open.Replace("could not be judged", $"{Another})") + " The player check did not run.", Mixed(AccessOutcomeKind.AlreadyOutOfReachBefore));
        Assert.Contains("could not be judged (for all of them the walk of another such NPC is blocked, and for 1 of those it was open in the load order it was compared with); each is",
            Saved(Of(InRoom(Both, Julienne(Both), Faida(Both)), InRoom(Alone, Julienne(Alone), Faida(Alone, AccessOutcomeKind.AlreadyOutOfReachBefore)))).Join.Words!.KeepAccess, StringComparison.Ordinal);
        // the player's own clear interactions keep the sentence they have
        var both = AccessJoin.Join(Receipt(Of(InRoom(Alone, Julienne(Alone)))), Receipt(Players().Accessible(Player("000A01")).Build()), []);
        Assert.Equal($"The approach was measured clear for 1 player interaction. {Open}", both.Words!.KeepAccess);
    }

    /// <summary>Gaius Maro owns idle markers and stands switched off in a room the scan did not read. The row keeps its clearance for the room and says so in the names the scan has, his and the room's.</summary>
    [Fact]
    public void An_owner_who_is_switched_off_at_load_is_said_so_by_the_names_the_scan_has()
    {
        const string start = "DragonBridgePenitusOculatusOutpost"; var names = new AccessNames(new Dictionary<string, AccessNamed> { [Inn] = new("Four Shields Tavern", null), [Alone] = new(null, "SweepIdleMarker"), ["044051:Skyrim.esm"] = new("Gaius Maro", "GaiusMaro"), ["013A7B:Skyrim.esm"] = new("Penitus Oculatus Outpost", start) });
        var maro = new AccessNamedElsewhere("044051:Skyrim.esm", "GaiusMaro (044050:Skyrim.esm)", "idle", Alone, start + " (013A7B:Skyrim.esm)", true, null, AccessOutcomeKind.NotAssessed,
            NotAssessedReason.Of(NotAssessedCode.NpcPresenceUnread, ("target", $"SweepIdleMarker ({Alone})"), ("why", $"whether GaiusMaro (044050:Skyrim.esm) is in {start} could not be read")));
        Assert.Equal([$"{Alone} 1/0/0: {InThisRoom}Gaius Maro owns SweepIdleMarker. The walk of Gaius Maro from Penitus Oculatus Outpost is not assessed: Gaius Maro is placed in Penitus Oculatus Outpost and is switched off there when the room loads, so there is no walk to SweepIdleMarker to measure yet. "
            + "Whether Gaius Maro gets to SweepIdleMarker depends on what switches Gaius Maro on later, such as a quest or a script, and where Gaius Maro stands then."], Listed(AccessJoinStep.Make(File(Of(InRoom(Alone, maro))), NoPlayer, [], names)));
    }

    [Fact]
    public void An_owner_without_a_name_or_an_editor_id_is_an_NPC_there()
    {
        var owner = new AccessNamedElsewhere("000B02:People.esp", "000B01:People.esp (000B01:People.esp)", "idle", Alone, null, true, null, null, null);
        Assert.Equal([$"{Alone} 1/0/0: {InThisRoom}An NPC from People.esp owns SweepIdleMarker. The walk of an NPC from People.esp was not checked, because no plugin of this load order places an NPC from People.esp, so there is no start to walk from."],
                     Listed(Saved(Of(InRoom(Alone, owner)))));
    }

    /// <summary>The player, by either record of the game's own plugin, is no NPC: an object only the player owns is clear for everybody, in the counts, in the list and when an earlier warning is checked again. The same number in another plugin is an NPC.</summary>
    [Theory]
    [InlineData("000007:Skyrim.esm", true)] [InlineData("000014:Skyrim.esm", true)] [InlineData("000007:Other.esp", false)] [InlineData("000014:Other.esp", false)]
    public void An_object_only_the_player_owns_is_a_full_clearance_on_reading_and_on_a_recheck(string owner, bool player)
    {
        var use = InRoom(Alone, ThePlayer(Alone) with { Actor = owner }); Assert.Equal(!player, AccessStanding.IsOpen(use));
        var whole = Saved(Of(InRoom(Alone))); var saved = AccessJoinFile.Read(AccessJoinFile.Write(Saved(Of(use)))).Saved!;
        Assert.Equal(player ? [] : [$"{Alone} 1/0/0: {InThisRoom}Player owns SweepIdleMarker. The walk of Player was not checked, because no plugin of this load order places Player, so there is no start to walk from."], Listed(saved));
        Assert.Equal(player, whole.Join.Words!.KeepAccess == saved.Join.Words!.KeepAccess);
        var before = AccessJoinFile.Write(Saved(There(ResultBuilder.Npcs().Lost(Use(Alone), new Rep([Ref("000B01", "Wall.esp")], Restores: [Blocks(Ref("000B01", "Wall.esp"))])))));
        AccessRecheckResult Again(AccessUseResult now) => AccessJoinStep.Recheck(before, File(Of(now)), NoPlayer, names: Names).Saved!.Recheck;
        var (plain, his) = (Again(InRoom(Alone)), Again(use));
        Assert.Equal("NPCs can walk to SweepIdleMarker in Four Shields Tavern again.", Assert.Single(plain.Members).Words);
        Assert.Equal(player, plain.Members[0].Words == Assert.Single(his.Members).Words); Assert.Equal(player, Assert.Single(plain.Warnings).Words == Assert.Single(his.Warnings).Words);
    }

    /// <summary>What the builder makes, in this room.</summary>
    static AccessCheckResult There(ResultBuilder b, params AccessRow[] answers) => b.Build(answers) is var r ? r with { Uses = [.. r.Uses.Select(u => u with { Cell = Inn })] } : null!;

    /// <summary>However an answer comes to say that a way works again, or that it was measured open, the walk of the named NPC stands with it and the warning keeps the limit. A cause that was never confirmed stays so, and nothing is called cleared for it.</summary>
    [Theory]
    [InlineData("proved", true)] [InlineData("proved, as the scan's own answer", true)] [InlineData("proved together", true)] [InlineData("likely", false)] [InlineData("likely, and may be there", null)] [InlineData("proved, and may be there", null)]
    public void Every_answer_that_a_way_is_open_again_keeps_the_limit(string how, bool? cleared)
    {
        RepairUnit a = Ref("000B01", "Wall.esp"), b = Ref("000B02", "Wall.esp"); bool likely = how.StartsWith("likely", StringComparison.Ordinal), there = how.EndsWith("may be there", StringComparison.Ordinal);
        var before = Saved(There(how == "proved together" ? ResultBuilder.Npcs().Lost(Use(Alone), new Rep([a, b]), new Rep([a], Likely: true)) : ResultBuilder.Npcs().Lost(Use(Alone), new Rep([a], Likely: likely))));
        var given = how.EndsWith("own answer", StringComparison.Ordinal) ? before.Join.Rows.Select(r => r with { Status = new(CauseStatus.Cleared, UseStatus.WorksAgain) }).ToArray() : [];
        var now = There(ResultBuilder.Npcs().Use(InRoom(Alone, Julienne(Alone))), given) with { SwitchesNotRead = there ? [new(a.FormKey, "Wall", "a quest")] : [] };
        var r = AccessJoinStep.Recheck(AccessJoinFile.Write(before), File(now), NoPlayer, names: Names).Saved!.Recheck; Assert.Equal(given.Length > 0 ? 0 : before.Join.Rows.Count, r.Unanswered);
        Assert.All(r.Members, m => Assert.EndsWith(" " + JulienneOpen, m.Words, StringComparison.Ordinal)); Assert.All(r.Members, m => Assert.Equal(there ? AccessMemberState.NotMeasured : AccessMemberState.ClearAgain, m.State));
        var w = Assert.Single(r.Warnings); Assert.Equal((cleared ?? false, there ? 0 : 1), (w.Cleared, w.UsesWorkAgain));
        Assert.Equal(!there, w.Words.EndsWith(" It is clear inside its room only: the walk of an NPC who owns the object or is named for it could not be judged or is blocked, as said with the interaction.", StringComparison.Ordinal));
        if (likely) Assert.All(r.Rows.Values, s => Assert.Equal(CauseStatus.NotMeasured, s.Cause));
    }

    /// <summary>A repair proved for the room's NPCs keeps its words, with the named walk that is open or blocked right after them; a clearance of that kind that was never a warning answers nothing.</summary>
    [Fact]
    public void A_repair_for_the_rooms_NPCs_is_said_with_the_named_walk_beside_it_and_an_open_walk_is_no_repair()
    {
        var wall = Ref("000B01", "Wall.esp"); var now = Of(InRoom(Alone, Julienne(Alone)), InRoom(Blocked, Faida(Blocked)));
        var before = Saved(There(ResultBuilder.Npcs().Lost(Use(Alone), new Rep([wall], Restores: [Blocks(wall)]))));
        AccessRecheckResult Answer(AccessJoinSaved earlier) => AccessJoinStep.Recheck(AccessJoinFile.Write(earlier), File(now), NoPlayer, names: Names).Saved!.Recheck;
        var put = Assert.Single(Answer(before).Members);
        Assert.Equal((AccessMemberState.ClearAgain, $"NPCs can walk to SweepIdleMarker in Four Shields Tavern again. {JulienneOpen}"), (put.State, put.Words));
        Assert.EndsWith(" It is clear inside its room only: the walk of an NPC who owns the object or is named for it could not be judged or is blocked, as said with the interaction.", Assert.Single(Answer(before).Warnings).Words, StringComparison.Ordinal);
        var two = Saved(There(ResultBuilder.Npcs().Lost(Use(Alone), new Rep([wall], Restores: [Blocks(wall)])).Lost(Use(Clear), new Rep([wall], Restores: [Blocks(wall)])))); now = now with { Uses = [.. now.Uses, InRoom(Clear)] };
        Assert.EndsWith(" 1 of them is clear inside its room only: the walk of an NPC who owns the object or is named for it could not be judged or is blocked, as said with the interaction.", Assert.Single(Answer(two).Warnings).Words, StringComparison.Ordinal);
        Assert.Equal("NPCs can walk to SweepIdleMarker in Four Shields Tavern again.", Answer(two).Members.Single(m => m.Identity.Contains(Clear, StringComparison.Ordinal)).Words);
        var none = Answer(Saved(now)); Assert.Empty(none.Members); Assert.Empty(none.Warnings); Assert.NotNull(AccessObjects.NothingToCompare(none));
        Assert.Equal([$"{Alone} 1/0/0: {JulienneOpen}", $"{Blocked} 0/1/1: {FaidaBlocked}"], Listed(Saved(now)));
    }

    /// <summary>It is clear for the NPCs whose own start got there, and from the doors, apart: never for as many as the room holds. In the list, in the file opened again, and in the answer to an earlier warning.</summary>
    [Theory]
    [InlineData("10E3BD", 0, 0, 1, 7, 8, "from a door of this room. It was not shown to be clear for any of the 7 NPCs who start in it or from any of the 8 starting points in it that a levelled list may fill")]
    [InlineData("000BC2", 0, 0, 1, 1, 0, "from a door of this room. It was not shown to be clear for the NPC who starts in it")] [InlineData("002F38", 0, 0, 3, 0, 0, "from 3 doors of this room. No NPC starts in it")]
    [InlineData("0CC86E", 1, 0, 4, 10, 2, "for 1 NPC who starts in this room, and from 4 doors of this room. It was not shown to be clear for any of the 10 other NPCs who start in it or from any of the 2 starting points in it that a levelled list may fill")]
    [InlineData("0CC86F", 1, 0, 4, 10, 2, "for 1 NPC who starts in this room, and from 4 doors of this room. It was not shown to be clear for any of the 10 other NPCs who start in it or from any of the 2 starting points in it that a levelled list may fill")]
    [InlineData("0CC862", 8, 0, 4, 0, 0, "for 8 NPCs who start in this room, and from 4 doors of this room")] [InlineData("02E93D", 3, 0, 0, 0, 0, "for 3 NPCs who start in this room")]
    [InlineData("0C6CF4", 0, 4, 0, 0, 0, "from 4 starting points in this room that a levelled list may fill")] [InlineData("0AAAAA", 2, 1, 1, 1, 0, "for 2 NPCs who start in this room, from 1 starting point in this room that a levelled list may fill, and from a door of this room. It was not shown to be clear for the other NPC who starts in it")]
    public void It_is_clear_for_the_starts_that_got_there_and_not_for_the_rooms_NPCs(string marker, int npcs, int filled, int doors, int npcsNot, int filledNot, string from)
    {
        string key = marker + ":Skyrim.esm", said = $"The approach is clear {from}. {JulienneOpen[InThisRoom.Length..]}"; var use = From(key, npcs, filled, doors, npcsNot, filledNot); var saved = Saved(Of(use));
        string Line(AccessJoinSaved s) => Assert.Single(s.Join.ClearInRoom!).Words; Assert.Equal(said, Line(saved)); Assert.Equal(said, Line(AccessJoinFile.Read(AccessJoinFile.Write(saved)).Saved!));
        var wall = Ref("000B01", "Wall.esp"); var before = Saved(There(ResultBuilder.Npcs().Lost(Use(key), new Rep([wall], Restores: [Blocks(wall)]))));
        Assert.EndsWith($" in Four Shields Tavern again. {said}", Assert.Single(AccessJoinStep.Recheck(AccessJoinFile.Write(before), File(Of(use)), NoPlayer, names: Names).Saved!.Recheck.Members).Words, StringComparison.Ordinal);
    }

    // the dead, and the animals and monsters, are no starts, but the room does hold them; and an NPC the check speaks for whose start is on neither list is no empty room
    [Theory]
    [InlineData(0, 1, 0, " No living NPC other than animals or monsters starts in it.")] [InlineData(0, 0, 2, " No living NPC other than animals or monsters starts in it.")] [InlineData(0, 0, 0, " No NPC starts in it.")] [InlineData(1, 0, 0, "")]
    public void That_nobody_starts_in_the_room_is_said_only_where_nobody_does(int known, int dead, int creatures, string then) =>
        Assert.Equal($"The approach is clear from a door of this room.{then}", AccessStanding.Said(From("0AAAAB", 0, 0, 1, 0, 0) with { SpeaksFor = known, DeadNotJudged = dead, CreaturesNotJudged = creatures })[0].Text);

    static AccessUseResult ForUsersNotJudged(string target, AccessUsersKind kind = AccessUsersKind.People)
    {
        var users = new AccessObjectUsers(kind, []) { People = kind == AccessUsersKind.People ? [new("0558FA:Skyrim.esm", "Guard (0558F9:Skyrim.esm)", AccessUserTie.Package, AccessUserWay.Link)] : [] }; var its = InRoom(target);
        return its with { SpeaksFor = 0, ReachedFrom = [new(AccessStartKind.DoorArrival, "013DD2:Skyrim.esm")], Users = users, Outcome = its.Outcome with { UsersNotJudged = AccessSentences.WhomTheRecordsSend(users, $"SweepIdleMarker ({target})") } };
    }

    /// <summary>A way that is open again for whoever comes in by a door keeps the limit that a person the records send there was not checked, with the interaction and with the warning, which says of no named NPC's walk what is not so.</summary>
    [Fact]
    public void A_way_open_again_keeps_the_limit_of_users_that_were_not_judged()
    {
        const string Limit = "a person the records identify as a user was not checked or whom they send there was not read in full, as said with", Walk = "the walk of an NPC who owns the object or is named for it could not be judged or is blocked";
        var wall = Ref("000B01", "Wall.esp"); ResultBuilder.Rep By() => new([wall], Restores: [Blocks(wall)]);
        AccessRecheckResult Answer(ResultBuilder was, params AccessUseResult[] now) => AccessJoinStep.Recheck(AccessJoinFile.Write(Saved(There(was))), File(Of(now)), NoPlayer, names: Names).Saved!.Recheck;
        var one = Answer(ResultBuilder.Npcs().Lost(Use(Alone), By()), ForUsersNotJudged(Alone));
        Assert.Equal("NPCs can walk to SweepIdleMarker in Four Shields Tavern again. The approach is clear from a door of this room. No NPC starts in it. The records identify a person as a user of SweepIdleMarker, and no way to it was checked for that person.", Assert.Single(one.Members).Words);
        Assert.EndsWith($" It is clear inside its room only: {Limit} the interaction.", Assert.Single(one.Warnings).Words, StringComparison.Ordinal);
        var both = Answer(ResultBuilder.Npcs().Lost(Use(Alone), By()).Lost(Use(Clear), By()), ForUsersNotJudged(Alone), InRoom(Clear, Julienne(Clear)));
        Assert.EndsWith($" 2 of them are clear inside their room only: {Walk}, or {Limit} each.", Assert.Single(both.Warnings).Words, StringComparison.Ordinal);
        var likely = Answer(ResultBuilder.Npcs().Lost(Use(Alone), new Rep([wall], Likely: true)), ForUsersNotJudged(Alone));
        Assert.EndsWith($" It is clear inside its room only: {Limit} the interaction.", Assert.Single(likely.Warnings).Words, StringComparison.Ordinal);
    }

    /// <summary>A door that is open again is not the way of a user who starts in the room and did not get there: the interaction and the warning say so, and a file that names no such user where it says there is one is refused.</summary>
    [Fact]
    public void A_way_open_again_from_a_door_is_not_said_to_be_that_of_a_user_who_starts_in_the_room()
    {
        const string Limit = "no way was confirmed for a user who starts in the room, as said with", Not = "a person the records identify as a user was not checked or whom they send there was not read in full, or ";
        var wall = Ref("000B01", "Wall.esp"); ResultBuilder.Rep By() => new([wall], Restores: [Blocks(wall)]); var now = Short(Alone, AccessStartGap.NoWayFound, 1);
        AccessRecheckResult Answer(ResultBuilder was, params AccessUseResult[] its) => AccessJoinStep.Recheck(AccessJoinFile.Write(Saved(There(was))), File(Of(its)), NoPlayer, names: Names).Saved!.Recheck;
        var one = Answer(ResultBuilder.Npcs().Lost(Use(Alone), By()), now);
        Assert.Equal("NPCs can walk to SweepIdleMarker in Four Shields Tavern again. The approach is clear from a door of this room. It was not shown to be clear from the starting point in it that a levelled list may fill. "
            + "The records send whoever a levelled list may place at reference 0000F001 in Skyrim.esm in this room to SweepIdleMarker, and no way to SweepIdleMarker was found from there.", Assert.Single(one.Members).Words);
        Assert.EndsWith($" It is clear inside its room only: {Limit} the interaction.", Assert.Single(one.Warnings).Words, StringComparison.Ordinal);
        Assert.EndsWith($" 2 of them are clear inside their room only: {Not}{Limit} each.", Assert.Single(Answer(ResultBuilder.Npcs().Lost(Use(Alone), By()).Lost(Use(Clear), By()), now, ForUsersNotJudged(Clear)).Warnings).Words, StringComparison.Ordinal);
        Assert.EndsWith($" It is clear inside its room only: {Limit} the interaction.", Assert.Single(Answer(ResultBuilder.Npcs().Lost(Use(Alone), new Rep([wall], Likely: true)), now).Warnings).Words, StringComparison.Ordinal);
        var saved = Saved(Of(now)); Assert.Null(AccessJoinFile.TotalsDisagreement(saved, Names));
        saved = saved with { Join = saved.Join with { ClearInRoom = [Assert.Single(saved.Join.ClearInRoom!) with { NotReaching = [] }] } };
        Assert.Equal("The saved result lists SweepIdleMarker in Four Shields Tavern (reference 00054A15 in Skyrim.esm) as clear inside its room only, but does not say which of its users did not get there. It was changed or is damaged; scan the same mods again.", AccessJoinFile.TotalsDisagreement(saved, Names));
    }

    /// <summary>A use with a user who was not judged or did not get there is answered in part wherever it is counted: the check's own line, its page and the joined count agree, also where a named NPC's walk is blocked besides.</summary>
    [Fact]
    public void A_use_with_a_limit_on_its_users_is_counted_as_settled_nowhere()
    {
        var both = Short(Both, AccessStartGap.NoWayFound, 1) with { NamedElsewhere = [Faida(Both)] }; var r = Of(InRoom(Clear), Short(Alone, AccessStartGap.NoWayFound, 1), ForUsersNotJudged(Own), both, InRoom(Blocked, Faida(Blocked)));
        var line = AccessStanding.Coverage(r.Uses); Assert.Equal((2, 3), (line.Judged, line.SetAside.GetValueOrDefault(AccessStanding.Limited))); Assert.Equal([AccessStanding.Limited], line.SetAside.Keys);
        Assert.Equal($"NPC uses tried 5, settled 2 ({AccessStanding.Blocked} 1), {AccessStanding.Limited} 3, not settled 0", AccessCoverage.Tried("NPC uses", AccessStanding.Outcomes(r.Uses)));
        var j = Saved(r).Join; Assert.Equal(3, j.ClearInRoom!.Count(c => c.Users is not null || c.NotReaching is not null));
        Assert.StartsWith("The approach was measured clear for 1 NPC interaction; ", j.Words!.KeepAccess, StringComparison.Ordinal); Assert.Contains(" 3 other NPC interactions were measured clear from the starts in their room, while ", j.Words.KeepAccess, StringComparison.Ordinal);
        Assert.Contains(" 1 other NPC interaction was measured clear inside its room, while the walk of an NPC who owns the object or is named for it is blocked", j.Words.KeepAccess, StringComparison.Ordinal);
        string page = AccessStanding.Page(r.Uses); int at = page.IndexOf("## Uses that work for the room's NPCs, while a person the records identify", StringComparison.Ordinal); Assert.True(at > 0); Assert.Contains($" {Both} ", page[at..], StringComparison.Ordinal); Assert.DoesNotContain($" {Both} ", page[..at], StringComparison.Ordinal);
    }

    /// <summary>A check's own result whose starts say one thing and another of one use gives no words: it is refused in one sentence, by the join, by a recheck and as an earlier result, and nothing it holds is counted clear.</summary>
    [Theory]
    [InlineData("no list of what stands at the starts", "does not say of every start for SweepIdleMarker who stands there and whether that start gets there")]
    [InlineData("no list of the starts that did not get there", "does not say of every start for SweepIdleMarker who stands there and whether that start gets there")]
    [InlineData("no number of the NPCs", "does not say of every start for SweepIdleMarker who stands there and whether that start gets there")]
    [InlineData("a start that is not known to be there", "does not say of every start for SweepIdleMarker who stands there and whether that start gets there")]
    [InlineData("what stands at one twice", "lists the same start for SweepIdleMarker twice")] [InlineData("one that got there twice", "lists the same start for SweepIdleMarker twice")] [InlineData("one that did not twice", "lists the same start for SweepIdleMarker twice")]
    [InlineData("one on both lists", "says of one start that it gets to SweepIdleMarker, and also that it does not")]
    [InlineData("a user twice", "does not name exactly the users of SweepIdleMarker who start in its room and did not get there")] [InlineData("no list of users", "does not name exactly the users of SweepIdleMarker who start in its room and did not get there")] [InlineData("another start than the user's", "does not name exactly the users of SweepIdleMarker who start in its room and did not get there")]
    [InlineData("an empty place among those that did not", "does not say of every start for SweepIdleMarker who stands there and whether that start gets there")] [InlineData("an empty place among the users", "lacks a part of an interaction")]
    [InlineData("a user on neither", "does not name exactly the users of SweepIdleMarker who start in its room and did not get there")] [InlineData("a user with another reason", "does not name exactly the users of SweepIdleMarker who start in its room and did not get there")] [InlineData("no user", "does not name exactly the users of SweepIdleMarker who start in its room and did not get there")]
    [InlineData("a result that is not clear", "lists starts that did not get to SweepIdleMarker beside a result that is no clear way for the NPCs of its room")]
    public void A_result_whose_starts_contradict_each_other_is_refused_before_anything_is_said(string how, string wrong)
    {
        var four = From(Alone, 0, 4, 0, 0, 0) with { NamedElsewhere = [] }; var short1 = Short(Alone, AccessStartGap.NoWayFound, 1); var not = short1.NotReachedFrom!; var user = short1.UsersNotReaching!;
        var two = Short(Alone, AccessStartGap.NoWayFound, 2); two = two with { Users = two.Users! with { People = [two.Users!.People[0]] }, UsersNotReaching = [two.UsersNotReaching![0]] };
        var u = how switch
        {
            "no list of what stands at the starts" => four with { StartsNotOneNpc = null },
            "no list of the starts that did not get there" => Short(Alone, AccessStartGap.NoWayFound, 0, "Ildene") with { NotReachedFrom = null },
            "no number of the NPCs" => From(Alone, 2, 0, 0, 0, 0) with { SpeaksFor = null, SpeaksForNotRead = null },
            "a start that is not known to be there" => four with { StartsNotOneNpc = [.. four.StartsNotOneNpc!, new("00C001:Skyrim.esm", AccessStartFill.Nobody)] },
            "what stands at one twice" => four with { StartsNotOneNpc = [.. four.StartsNotOneNpc!, four.StartsNotOneNpc![0]] },
            "one that got there twice" => four with { ReachedFrom = [.. four.ReachedFrom, four.ReachedFrom[0]] },
            "one that did not twice" => short1 with { NotReachedFrom = [.. not, not[0] with { Gap = AccessStartGap.NoPlace }] },
            "a user twice" => short1 with { UsersNotReaching = [.. user, user[0]] },
            "one on both lists" => short1 with { ReachedFrom = [.. short1.ReachedFrom, new(AccessStartKind.PlacedActor, not[0].Subject)] },
            "a user on neither" => short1 with { UsersNotReaching = [user[0] with { Actor = "00C001:Skyrim.esm" }] },
            "a user with another reason" => short1 with { UsersNotReaching = [user[0] with { Gap = AccessStartGap.NoPlace }] },
            "no list of users" => short1 with { UsersNotReaching = null },
            "another start than the user's" => two with { UsersNotReaching = [two.UsersNotReaching![0] with { Actor = two.NotReachedFrom![1].Subject }] },
            "an empty place among those that did not" => short1 with { NotReachedFrom = [.. not, null!] },
            "an empty place among the users" => short1 with { Users = short1.Users! with { People = [null!] } },
            "no user" => short1 with { UsersNotReaching = [] },
            _ => short1 with { Outcome = new(AccessOutcomeKind.NotAssessed, AccessStep.Start, NotAssessedReason.Of(NotAssessedCode.NpcNoStart, ("target", "SweepIdleMarker"), ("place", "Four Shields Tavern"))) },
        };
        Assert.Null(AccessStanding.Contradiction(Of(four, Short(Clear, AccessStartGap.NoWayFound, 1), two with { Use = Use(Both) }))); var saved = Saved(Of(u)); var npc = saved.Receipts.Single(r => r.Kind == AccessCheckKind.NpcAccess);
        Assert.Equal(AccessProgramState.Failed, npc.State); Assert.EndsWith($" {wrong}. It was changed or is damaged, so its uses are not in this view; scan the same mods again.", npc.Why, StringComparison.Ordinal);
        Assert.Empty(saved.Join.ClearInRoom ?? []); Assert.Empty(saved.Join.KeepsAccess); Assert.EndsWith($"its result file {wrong}.", AccessEarlierResult.Of(AccessJson.Write(Of(u))).Why, StringComparison.Ordinal);
        var wall = Ref("000B01", "Wall.esp"); var again = AccessJoinStep.Recheck(AccessJoinFile.Write(Saved(There(ResultBuilder.Npcs().Lost(Use(Alone), new ResultBuilder.Rep([wall], Restores: [Blocks(wall)]))))), File(Of(u)), NoPlayer, names: Names).Saved?.Recheck;
        Assert.DoesNotContain(again?.Members ?? [], m => m.State is AccessMemberState.ClearAgain); Assert.DoesNotContain(again?.Warnings ?? [], w => w.Cleared);
    }

    /// <summary>A result that says nobody is tied to an object, and beside it whom the records send there, is taken into no joined file; nor is a file accepted that lists a clear way for users of a kind that has no such limit, or an interaction with both.</summary>
    [Theory] [InlineData(AccessUsersKind.People, false)] [InlineData(AccessUsersKind.NotRead, false)] [InlineData(AccessUsersKind.NotNamed, true)]
    public void Nobody_is_said_only_where_the_users_were_read_and_are_none(AccessUsersKind kind, bool taken)
    {
        var u = ForUsersNotJudged(Alone, kind); u = u with { Outcome = u.Outcome with { UsersNotJudged = null, TiedToNobody = "No NPC is tied to it." } };
        var npc = Saved(Of(u)).Receipts.Single(r => r.Kind == AccessCheckKind.NpcAccess); Assert.Equal(taken ? AccessProgramState.Ran : AccessProgramState.Failed, npc.State);
        if (!taken) Assert.Contains("says that no NPC is tied to SweepIdleMarker, and also whom the records send to it", npc.Why);
        var open = u with { Outcome = new(AccessOutcomeKind.NotAssessed, AccessStep.Start, NotAssessedReason.Of(NotAssessedCode.NpcNoStart, ("target", "SweepIdleMarker"), ("place", "Four Shields Tavern"))) }; var s = Saved(Of(open));
        s = s with { Join = s.Join with { NotSettled = [.. s.Join.NotSettled.Select(x => x with { Outcome = x.Outcome with { TiedToNobody = "No NPC is tied to it." } })] } };
        Assert.Equal(taken ? null : "The saved result lists SweepIdleMarker in Four Shields Tavern (reference 00054A15 in Skyrim.esm) as tied to nobody, and also whom the records send to it. It was changed or is damaged; scan the same mods again.", AccessJoinFile.TotalsDisagreement(s, Names));
        var clear = Saved(Of(ForUsersNotJudged(Alone))); clear = clear with { Join = clear.Join with { ClearInRoom = [Assert.Single(clear.Join.ClearInRoom!) with { Users = kind }] } };
        Assert.Equal(!taken ? null : "The saved result lists SweepIdleMarker in Four Shields Tavern (reference 00054A15 in Skyrim.esm) as clear inside its room only, but does not say what of its users was not judged. It was changed or is damaged; scan the same mods again.", AccessJoinFile.TotalsDisagreement(clear, Names));
    }

    /// <summary>A file of another version has no such list: its data still matches, and what is shown is made again from the check's own result. One this version wrote that lacks it was changed.</summary>
    [Theory]
    [InlineData(AccessWriter.Another, null)] [InlineData(AccessWriter.Unknown, null)] [InlineData(AccessWriter.Same, "the joined file, join lacks the property clearInRoom")]
    public void A_file_without_the_list_is_accepted_from_another_version_only(AccessWriter writer, string? said)
    {
        var npc = File(AccessNamedWalkCase.Npcs()); var saved = Saved(); var node = JsonNode.Parse(AccessJoinFile.Write(saved))!; node["join"]!.AsObject().Remove("clearInRoom");
        Assert.Equal(said, AccessJoinCheck.Disagreement(node.ToJsonString(), saved, new Dictionary<AccessCheckKind, string?> { [npc.Kind] = npc.ResultText }, Names, writer));
    }

    /// <summary>A current file whose list cannot be true is refused, by itself and as the earlier scan of a comparison, where nothing of its source is there to compare it with.</summary>
    [Theory]
    [InlineData("0FFFFF", "026F13:Skyrim.esm", "", "", "an object from Skyrim.esm in Four Shields Tavern (reference 000FFFFF) as clear inside its room only, but not among the interactions measured clear")]
    [InlineData("054A15", "", "", "", "SweepIdleMarker in Four Shields Tavern (reference 00054A15 in Skyrim.esm) as clear inside its room only, but names no NPC whose walk is open or blocked")]
    [InlineData("054A15", "026F13:Skyrim.esm", "", "026F13:Skyrim.esm", "SweepIdleMarker in Four Shields Tavern (reference 00054A15 in Skyrim.esm) as clear inside its room only, but calls a walk open before that it does not list as blocked")]
    [InlineData("054A15", "026F13:Skyrim.esm", "026F13:skyrim.esm", "", "SweepIdleMarker in Four Shields Tavern (reference 00054A15 in Skyrim.esm) as clear inside its room only, but lists the walk of Julienne Lylvieve more than once")]
    [InlineData("054A15", "026F13:Skyrim.esm", "026f13:skyrim.esm", "", "SweepIdleMarker in Four Shields Tavern (reference 00054A15 in Skyrim.esm) as clear inside its room only, but does not say whose walk is open or blocked")]
    [InlineData("054A15", "026F13:Skyrim.esm,026F13:Skyrim.esm", "", "", "SweepIdleMarker in Four Shields Tavern (reference 00054A15 in Skyrim.esm) as clear inside its room only, but lists the walk of Julienne Lylvieve more than once")]
    [InlineData("054A15", "026F13:Skyrim.esm, ", "", "", "SweepIdleMarker in Four Shields Tavern (reference 00054A15 in Skyrim.esm) as clear inside its room only, but does not say whose walk is open or blocked")]
    public void A_list_that_cannot_be_true_contradicts_the_file_and_is_compared_with_nothing(string target, string open, string blocked, string before, string said)
    {
        static JsonArray Who(string s) => [.. s.Length == 0 ? [] : s.Split(',').Select(x => (JsonNode?)x.Trim())];
        var node = JsonNode.Parse(AccessJoinFile.Write(Saved()))!; string key = target + ":Skyrim.esm";
        node["join"]!["clearInRoom"] = new JsonArray(new JsonObject { ["use"] = JsonNode.Parse(AccessJson.Write(Use(key))), ["cell"] = Inn, ["open"] = Who(open), ["blocked"] = Who(blocked), ["openBefore"] = Who(before), ["words"] = "x" });
        Assert.Equal($"The saved result lists {said}. It was changed or is damaged; scan the same mods again.", AccessJoinFile.TotalsDisagreement(AccessJoinFile.Read(node.ToJsonString()).Saved!, Names));
        var compared = AccessJoinStep.Recheck(node.ToJsonString(), File(AccessNamedWalkCase.Npcs()), NoPlayer, names: Names); Assert.Null(compared.Saved); Assert.Equal(AccessJoinFile.EarlierContradicts, compared.Refusal);
    }

    [Fact]
    public void A_damaged_list_is_not_read_as_none()
    {
        var node = JsonNode.Parse(AccessJoinFile.Write(Saved()))!; node["join"]!["clearInRoom"] = new JsonArray((JsonNode?)null);
        Assert.Equal(AccessJoinFile.Damaged, AccessJoinFile.Read(node.ToJsonString()).Refusal);
    }

    /// <summary>An interaction or a row listed twice is told by its object and room, with no key of the file.</summary>
    [Fact]
    public void What_the_file_lists_twice_is_named_as_a_modder_knows_it()
    {
        const string marker = "SweepIdleMarker in Four Shields Tavern (reference 00054A15 in Skyrim.esm)", again = " 2 times. It was changed or is damaged; scan the same mods again.";
        var s = Saved(); string key = AccessIdentity.Use(Use(Alone));
        Assert.Equal($"The saved result lists {marker} as clear inside its room only{again}", AccessJoinFile.TotalsDisagreement(s with { Join = s.Join with { ClearInRoom = [.. s.Join.ClearInRoom!, s.Join.ClearInRoom!.Single(c => c.Use == Use(Alone))] } }, Names));
        Assert.Equal($"The saved result lists SweepIdleMarker (reference 00054A15 in Skyrim.esm) among the interactions measured clear{again}", AccessJoinFile.TotalsDisagreement(s with { Join = s.Join with { KeepsAccess = [.. s.Join.KeepsAccess, key] } }, Names));
        var lost = Saved(There(ResultBuilder.Npcs().Lost(Use(Alone), new Rep([Ref("000B01", "Wall.esp")]))));
        Assert.Equal($"The saved result lists {marker} as blocked by one change{again}", AccessJoinFile.TotalsDisagreement(lost with { Join = lost.Join with { Rows = [.. lost.Join.Rows, lost.Join.Rows[0]] } }, Names));
    }

    const string FarmHouse = "Lylvieve Family's House", TheFarm = "013A7E:Skyrim.esm";
    static AccessNames WithTheFarm(bool named) => new(new Dictionary<string, AccessNamed> { [Inn] = new("Four Shields Tavern", null), ["026F13:Skyrim.esm"] = new("Julienne Lylvieve", null), [Alone] = new(null, "SweepIdleMarker"), ["013DD2:Skyrim.esm"] = new("Wooden Door", null),
        [TheFarm] = new(named ? FarmHouse : null, "DragonBridgeFarm") });
    static NotAssessedReason Outdoors(string place) => NotAssessedReason.Of(NotAssessedCode.NpcLinksUnread, ("target", $"SweepIdleMarker ({Alone})"), ("why", $"where the door of {place} leads could not be read"));
    static readonly NotAssessedReason SwitchedOff = NotAssessedReason.Of(NotAssessedCode.NpcPresenceUnread, ("target", $"SweepIdleMarker ({Alone})"), ("why", "whether JulienneLylvieve (026F13:Skyrim.esm) is in DragonBridgeFarm could not be read"));
    static AccessCheckResult OneWalk(string startsIn, NotAssessedReason why) => Of(InRoom(Alone, Julienne(Alone) with { StartsIn = startsIn, Why = why }));

    /// <summary>The room a named NPC starts in has one name in the sentences about its walk: the scan's, where the reason speaks of the very room the start was saved with. Another room, a start saved without its room and a room without a name keep the editor id.</summary>
    [Theory]
    [InlineData("the start", true, Farm, FarmHouse, FarmHouse)] [InlineData("the start, switched off", true, Farm, FarmHouse, FarmHouse)] [InlineData("a room whose id begins alike", true, Farm, FarmHouse, "DragonBridgeFarmCellar")]
    [InlineData("the start", false, Farm, "DragonBridgeFarm", "DragonBridgeFarm")] [InlineData("the start", true, "DragonBridgeFarm", "DragonBridgeFarm", "DragonBridgeFarm")]
    public void The_room_a_named_walk_starts_in_has_one_name(string what, bool named, string startsIn, string from, string place)
    {
        var why = what == "the start, switched off" ? SwitchedOff : Outdoors(what == "the start" ? "DragonBridgeFarm" : "DragonBridgeFarmCellar");
        string said = what == "the start, switched off" ? $"Julienne Lylvieve is placed in {place} and is switched off there when the room loads, so there is no walk to SweepIdleMarker to measure yet. Whether Julienne Lylvieve gets to SweepIdleMarker depends on what switches Julienne Lylvieve on later, such as a quest or a script, and where Julienne Lylvieve stands then."
            : $"The way from {place} to SweepIdleMarker continues outdoors through Wooden Door. Whether SweepIdleMarker can be reached that way depends on the walk outdoors to another door.";
        Assert.Equal([$"{Alone} 1/0/0: {InThisRoom}Julienne Lylvieve owns SweepIdleMarker. The walk of Julienne Lylvieve from {from} is not assessed: {said}"], Listed(AccessJoinStep.Make(File(OneWalk(startsIn, why)), NoPlayer, [], WithTheFarm(named))));
    }

    /// <summary>A file of another version that calls that room by two names still matches, and is shown with this version's sentence; one this version wrote does not say that.</summary>
    [Theory]
    [InlineData(AccessWriter.Another, null)] [InlineData(AccessWriter.Unknown, null)] [InlineData(AccessWriter.Same, "a sentence in it is not the one this version writes for the same results")]
    public void A_sentence_with_two_names_for_one_room_is_accepted_from_another_version_only(AccessWriter writer, string? said)
    {
        var npc = File(OneWalk(Farm, Outdoors("DragonBridgeFarm"))); var saved = AccessJoinStep.Make(npc, NoPlayer, [], WithTheFarm(true)); var node = JsonNode.Parse(AccessJoinFile.Write(saved))!;
        node["join"]!["clearInRoom"]!.AsArray().Single()!["words"] = InThisRoom + "Julienne Lylvieve owns SweepIdleMarker. The walk of Julienne Lylvieve from Lylvieve Family's House is not assessed: The way from DragonBridgeFarm to SweepIdleMarker continues outdoors through Wooden Door. Whether SweepIdleMarker can be reached that way depends on the walk outdoors to another door.";
        Assert.Equal(said, AccessJoinCheck.Disagreement(node.ToJsonString(), saved, new Dictionary<AccessCheckKind, string?> { [npc.Kind] = npc.ResultText }, WithTheFarm(true), writer));
    }
}
