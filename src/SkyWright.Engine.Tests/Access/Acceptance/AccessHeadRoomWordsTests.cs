using System.Numerics;
using System.Text.RegularExpressions;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>What a height that is not settled says of where it was measured: on a way shown to lead to the target, on one approach that something else also holds open, where the walk ended, or
/// where an NPC starts from which no way is shown.</summary>
public class AccessHeadRoomWordsTests
{
    const string Sides = "the record and the model of that furniture name no side an NPC approaches from";

    /// <summary>The sentence without the keys its names carry.</summary>
    static string Plain(NotAssessedReason r, string? text = null) => Regex.Replace(text ?? r.Sentence, @" \([0-9A-Fa-f]{6}:[^)]+\)", "");

    static NotAssessedReason Of(NotAssessedCode code, params (string, string)[] parts) =>
        NotAssessedReason.Of(code, [("object", "Beam (000801:B.esp)"), ("mod", "B.esp"), ("height", "129.6"), ("target", "Chair (000802:A.esp)"),
                                      .. parts.Any(p => p.Item1 == "chosen") ? [] : new[] { ("chosen", "OnlyHeadRoom") }, .. parts]);

    [Theory]
    [InlineData("approach", "one possible approach", "on one possible approach to Chair. Something besides head room on that approach is not settled either, so an NPC that gets under Beam may still not get to Chair.")]
    [InlineData("edge", "at the edge of the area this check's walk reached", "at the edge of the area this check's walk reached. This check could not trace a way from there to Chair.")]
    [InlineData("starter", "Guest (000803:A.esp)", "where Guest is placed. This check could not show that the way from there leads to Chair, because " + Sides + ".")]
    [InlineData("starter", "000803:A.esp", "where an NPC from A.esp is placed. This check could not show that the way from there leads to Chair, because " + Sides + ".")]
    [InlineData("door", "Door (000804:A.esp)", "where Door brings an NPC in. This check could not show that the way from there leads to Chair, because " + Sides + ".")]
    public void A_height_says_where_it_was_measured_and_what_is_not_known_of_the_way_on(string part, string value, string where)
    {
        (string, string)[] parts = [("actor", "Guest (000803:A.esp)"), (part, value), .. part switch
        { "approach" => new[] { ("chosen", "LeadsOn") }, "edge" => [("chosen", "NoRouteShown")], _ => [("chosen", "AtStart"), ("link", Sides)] }];
        var r = Of(NotAssessedCode.NpcHeadRoomUnmeasured, parts);
        Assert.Equal("The lowest part of Beam from B.esp over an NPC's width is 130 units above the navmesh " + where
                     + " Whether Guest, walking there, can get under Beam depends on how much head room the game's NPCs need; nothing is said here for an NPC that runs there.", Plain(r));
        Assert.Equal(value, r.Parts[part]);   // a start with no name of its own keeps its key, by which it can be named elsewhere
    }

    [Fact]
    public void A_faction_is_said_to_own_the_target_and_is_given_no_height()
    {
        const string who = "Chair belongs to the faction Guild, and this check does not list its members.";
        var alone = Of(NotAssessedCode.NpcHeightUnread, ("actor", "the faction Guild (000805:A.esp)"), ("members", "this check does not list its members"));
        Assert.Equal("The lowest part of Beam from B.esp over an NPC's width is 130 units above the navmesh on the way to Chair. " + who
                     + " Whether an NPC who comes to use Chair can get under Beam depends on which NPC that is and how much head room it needs; nothing is said here for an NPC that runs there.", Plain(alone));
        var beside = Of(NotAssessedCode.NpcHeightUnread, ("actor", "Guest (000803:A.esp)"), ("faction", "the faction Guild (000805:A.esp)"), ("members", "this check does not list its members"));
        Assert.Contains("The height of Guest could not be read from the load order. " + who, Plain(beside), StringComparison.Ordinal);
        // an NPC whose own height was not read keeps the words it had
        Assert.Contains("on Guest's way to Chair, and the height of Guest could not be read", Plain(Of(NotAssessedCode.NpcHeightUnread, ("actor", "Guest (000803:A.esp)"))), StringComparison.Ordinal);
    }

    /// <summary>One object, two and many of one faction: the sentence that says whose they are begins with a capital and agrees with their number. Where nobody is tied to them it reads the same for any number.</summary>
    [Theory]
    [InlineData("Chair", "Chair belongs")]
    [InlineData("these 2 objects", "These 2 objects belong")]
    [InlineData("these 17 objects", "These 17 objects belong")]
    public void What_several_objects_share_is_said_in_their_number(string target, string belong)
    {
        const string Guild = "the faction Guild (000805:A.esp)", low = "The lowest part of Beam from B.esp over an NPC's width is 130 units above the navmesh on the way to ";
        NotAssessedReason Made(NotAssessedCode code, params (string, string)[] parts) =>
            NotAssessedReason.Of(code, [("object", "Beam (000801:B.esp)"), ("mod", "B.esp"), ("height", "129.6"), ("target", target), ("chosen", "OnlyHeadRoom"), .. parts]);
        string who = belong + " to the faction Guild, and SkyWright didn't read any of its members.", comes = $" can get under Beam depends on which NPC that is and how much head room it needs; nothing is said here for an NPC that runs there.";
        Assert.Equal($"{low}{target}. {who} Whether an NPC who comes to use {target}{comes}", Plain(Made(NotAssessedCode.NpcHeightUnread, ("actor", Guild), NotAssessedReason.MembersNotListed)));
        Assert.Contains($". {who} Whether ", Plain(Made(NotAssessedCode.NpcHeightUnread, ("actor", "Guest (000803:A.esp)"), ("faction", Guild), NotAssessedReason.MembersNotListed)), StringComparison.Ordinal);
        Assert.Contains($", and this check starts from no NPC for {target}.", Plain(Made(NotAssessedCode.NpcNoneTiedToUse)), StringComparison.Ordinal);
        // the one NPC who owns them and starts elsewhere, alone and beside an NPC of the use, with a height not read and with a need not measured
        (string, string) holder = (NotAssessedReason.HolderPart, "Orla (000810:A.esp)"), guest = ("actor", "Guest (000803:A.esp)"), unread = ("members", "SkyWright couldn't read the height of Orla (000810:A.esp): No plugin of this load order defines the race 000900:A.esp");
        foreach (var parts in new[] { new[] { holder }, [guest, holder] })
        {
            Assert.Contains($". {belong} to Orla, and SkyWright couldn't read the height of Orla: No plugin of this load order defines the race ", Plain(Made(NotAssessedCode.NpcHeightUnread, [.. parts, unread])), StringComparison.Ordinal);
            Assert.Contains($". {belong} to Orla. Whether ", Plain(Made(NotAssessedCode.NpcHeadRoomUnmeasured, parts)), StringComparison.Ordinal);
            // the names the scan has stand in for every editor id, and nothing of the program's own is left
            var names = new AccessNames(new Dictionary<string, AccessNamed> { ["000810:A.esp"] = new("Orla the Tall", "Orla"), ["000803:A.esp"] = new("A Guest", "Guest"), ["000801:B.esp"] = new("Oak Beam", "Beam") });
            string read = names.Plain(Made(NotAssessedCode.NpcHeadRoomUnmeasured, parts)); Assert.Contains($"{belong} to Orla the Tall. Whether ", read, StringComparison.Ordinal); Assert.Contains(" can get under Oak Beam ", read, StringComparison.Ordinal);
            Assert.DoesNotMatch(@"[0-9A-Fa-f]{6}:|--[a-z]|\[|\{", read);
        }
    }

    static IEnumerable<NotAssessedReason> Reasons(AccessUseResult u) => u.Outcome.AlsoWithheldBy.Select(w => w.Reason).Prepend(u.Outcome.Reason!);

    /// <summary>The hall with one seat by its east wall and, where asked, the guest by its west door; a beam at 130 u across the only way.</summary>
    static NotAssessedReason Hall(string name, NotAssessedCode code, bool guest, bool owned, bool sides)
    {
        using var s = new Scene(name);
        var hall = s.BuildHall(); var chair = s.Chairs(hall, 1, 960, 960, 440, sides ? null : s.F.Chair("Seat", []))[0]; s.Focus(chair);
        if (guest)
        {
            var npc = s.F.Npc("Guest").Npc; s.L(s.F.Master.Actor(hall, npc, new Vector3(200, 256, 0)), "guest");
            // no race: the height is not to be read
            if (code == NotAssessedCode.NpcHeightUnread) s.F.Master.Mod.Npcs[npc].Race.Clear();
        }
        if (owned)
        {
            var guild = new Faction(s.F.Master.NewKey(), AccessFixture.Rel) { EditorID = "Guild" }; s.F.Master.Mod.Factions.Add(guild);
            // who is in it is not all known: a quest gives it to somebody when it runs
            var joins = new QuestAlias { ID = 1, Name = "Member" }; joins.Factions.Add(new FormLink<IFactionGetter>(guild.FormKey));
            var quest = new Quest(s.F.Master.NewKey(), AccessFixture.Rel) { EditorID = "GuildQuest" }; quest.Aliases.Add(joins); s.F.Master.Mod.Quests.Add(quest);
            var cell = s.F.Master.Cell(hall); cell.Temporary.Concat(cell.Persistent).OfType<PlacedObject>().Single(o => o.FormKey == chair.Key).Owner.SetTo(guild.FormKey);
        }
        var bar = s.F.Plugin("Bar"); s.L(bar.Solid(hall, new Vector3(600, 256, 130), new Vector3(32, 512, 16)), "beam");
        using var store = new AccessSavedRunTests.StoreDir();
        var u = Assert.Single(AccessS2ReuseTests.Run(s, [s.F.Master, bar], store, i => i with { Calibration = HeadRoom.Given(scoped: true) }).Result.Uses, x => s.InFocus(x.Use.Target) && AccessActors.IsToken(x.Use.ActorOrClass));
        var all = Reasons(u).ToList(); Assert.True(all.Any(r => r.Code == code), string.Join(" | ", all));
        return all.First(r => r.Code == code);
    }

    [Fact]
    public void A_seat_owned_by_a_faction_does_not_give_the_faction_a_height()
    {
        var r = Hall("Hwa", NotAssessedCode.NpcHeightUnread, guest: false, owned: true, sides: true);
        Assert.StartsWith("the faction Guild (", r.Parts["actor"], StringComparison.Ordinal);
        Assert.Contains(" belongs to the faction Guild, and SkyWright couldn't identify every eligible member of the faction Guild because the quest alias Member of GuildQuest gives it to an NPC the plugins do not name.", Plain(r), StringComparison.Ordinal);
        Assert.DoesNotContain("height of the faction", r.Sentence, StringComparison.Ordinal);
        Assert.Matches(@"^the faction Guild \([0-9A-F]{6}:[^)]+\)$", Owner(r));
    }

    /// <summary>A box closes the way to a chair of a faction nobody is in. The NPC it may stop is "an NPC": the faction is not one, and nobody of it walks there.</summary>
    [Fact]
    public void A_faction_nobody_is_in_is_never_called_the_NPC_on_the_way()
    {
        using var s = new Scene("Hwf"); var hall = s.BuildHall(); var chair = s.Chairs(hall, 1, 960, 960, 440)[0]; s.Focus(chair);
        var guild = new Faction(s.F.Master.NewKey(), AccessFixture.Rel) { EditorID = "Guild" }; s.F.Master.Mod.Factions.Add(guild);
        var cell = s.F.Master.Cell(hall); cell.Temporary.Concat(cell.Persistent).OfType<PlacedObject>().Single(o => o.FormKey == chair.Key).Owner.SetTo(guild.FormKey);
        var bar = s.F.Plugin("Bar"); s.L(bar.Solid(hall, new Vector3(600, 256, 0), new Vector3(32, 512, 128)), "box");
        using var store = new AccessSavedRunTests.StoreDir();
        var u = Assert.Single(AccessS2ReuseTests.Run(s, [s.F.Master, bar], store, i => i with { Calibration = AccessCalibration.ReadFile(Contracts.AccessCalibrationTests.ShippedPath) }).Result.Uses, x => s.InFocus(x.Use.Target) && AccessActors.IsToken(x.Use.ActorOrClass));
        var said = Assert.IsType<NotAssessedReason>(u.Outcome.Reason) is var first ? new[] { first }.Where(r => r.Parts.ContainsKey("actor")).ToList() : []; Assert.NotEmpty(said);
        Assert.All(said, r => Assert.Equal("an NPC", r.Parts["actor"]));
    }

    /// <summary>A plugin's beam at the height that stopped this body in the lab stops the room's own NPC on the way to a chair, with every other question settled (<see cref="AccessHeadRoomSeriesTests"/>). A faction that owns the chair, not all of whose members are known, changes nothing of that: the same loss,
    /// step, cause, search, evidence and repairs as in the same plugins where nobody owns it, and one use. Three things differ: one of those the use speaks for was not read; what room the use needs is not stated,
    /// because the owners' part of it is not known; and the result names the faction and what keeps its members from being known.</summary>
    [Fact]
    public void A_stop_measured_for_the_rooms_own_NPC_stays_where_the_owners_are_not_all_known()
    {
        AccessUseResult Judged(bool owned)
        {
            using var s = new Scene("Hwg"); var hall = s.BuildHall(); var chair = s.Chairs(hall, 1, 960, 960, 440)[0]; s.Focus(chair);
            var npc = s.F.Npc("Guest").Npc; AccessHeadRoomSeriesTests.Dress(s.F.Master, npc, AccessHeadRoomSeriesTests.Body("Nord woman")); s.L(s.F.Master.Actor(hall, npc, new Vector3(200, 256, 0)), "guest");
            // the same records in both, so that every key is the same
            var guild = new Faction(s.F.Master.NewKey(), AccessFixture.Rel) { EditorID = "Guild" }; s.F.Master.Mod.Factions.Add(guild);
            var joins = new QuestAlias { ID = 1, Name = "Member" }; joins.Factions.Add(new FormLink<IFactionGetter>(guild.FormKey));
            var quest = new Quest(s.F.Master.NewKey(), AccessFixture.Rel) { EditorID = "GuildQuest" }; quest.Aliases.Add(joins); s.F.Master.Mod.Quests.Add(quest);
            var cell = s.F.Master.Cell(hall); if (owned) cell.Temporary.Concat(cell.Persistent).OfType<PlacedObject>().Single(o => o.FormKey == chair.Key).Owner.SetTo(guild.FormKey);
            var bar = s.F.Plugin("Bar"); s.L(bar.Solid(hall, new Vector3(600, 256, 128), new Vector3(32, 512, 16)), "beam");
            using var store = new AccessSavedRunTests.StoreDir();
            return Assert.Single(AccessS2ReuseTests.Run(s, [s.F.Master, bar], store, i => i with { Calibration = AccessHeadRoomSeriesTests.WithShippedHeadRoom() }).Result.Uses, x => s.InFocus(x.Use.Target) && AccessActors.IsToken(x.Use.ActorOrClass));
        }
        // the control: a measured stop, with its cause, where nobody owns the chair
        var alone = Judged(false); Assert.True(alone.Outcome.Kind == AccessOutcomeKind.Lost && alone.Search is not null, $"control: {alone.Outcome.Kind} {alone.Outcome.Reason}");
        var owned = Judged(true); Assert.True(owned.Outcome.Kind == AccessOutcomeKind.Lost, $"with the owner: {owned.Outcome.Kind} {owned.Outcome.Reason}");
        Assert.Equal((alone.Outcome.Step, alone.Assessment), (owned.Outcome.Step, owned.Assessment)); Assert.NotEmpty(alone.Comparisons);
        Assert.Equal((0, 1), (alone.SpeaksForNotRead, owned.SpeaksForNotRead));
        // from what height the use walks under: 131 units for the guest and the default adult alone, and no figure where a member may need more
        Assert.Equal(131f, alone.HeadRoom?.WalksUnderFrom); Assert.Null(owned.HeadRoom);
        // in the joined result the gap stands once, beside the interaction it belongs to, and makes no second warning
        AccessJoinResult Joined(AccessUseResult u) => AccessJoinFile.Read(AccessJoinFile.Write(Findings.AccessNamedWalkCase.Saved(Findings.AccessNamedWalkCase.Of(u)))).Saved!.Join;
        IReadOnlyList<string> Beside(AccessJoinResult j) => [.. j.Warnings.SelectMany(w => w.Impacts).Select(i => i.Words!).Concat(j.Rows.Where(r => r.FindingId is null).Select(r => r.Words!)).SelectMany(w => w.Notes)];
        var (joined, plain) = (Joined(owned), Joined(alone)); Assert.Equal((plain.Warnings.Count, plain.Rows.Count), (joined.Warnings.Count, joined.Rows.Count)); Assert.True(joined.Rows.Count > 0);
        Assert.Single(Beside(joined), n => n.Contains("belongs to the faction ", StringComparison.Ordinal)); Assert.Equal(Beside(plain).Count + 1, Beside(joined).Count); Assert.DoesNotContain(joined.Warnings, w => w.Words!.Notes.Any(n => n.Contains("belongs to the faction", StringComparison.Ordinal)));
        // saved, and said again when the result is reopened
        const string gap = " belongs to the faction Guild, and SkyWright couldn't identify every eligible member of the faction Guild because the quest alias Member of GuildQuest gives it to an NPC the plugins do not name.";
        var reopened = AccessJson.Read<AccessUseResult>(AccessJson.Write(owned))!; string said = Assert.Single(reopened.Notes); Assert.Empty(alone.Notes); Assert.DoesNotContain("belongs to", AccessJson.Write(alone), StringComparison.Ordinal);
        Assert.Equal(2, AccessJson.Write(owned).Split("belongs to the faction Guild").Length);
        Assert.EndsWith(gap, System.Text.RegularExpressions.Regex.Replace(said, @" \([0-9A-F]{6}:[^)]+\)", ""), StringComparison.Ordinal);
        // whom the records send to it: nobody, and with the owner a faction, whose members are not read as users
        Assert.Equal((AccessUsersKind.NotNamed, AccessUsersKind.NotRead), (alone.Users!.Kind, owned.Users!.Kind)); Assert.Equal([AccessUsersGap.FactionOwner], owned.Users.NotRead);
        // everything else, field by field
        Assert.Equal(AccessJson.Write(alone), AccessJson.Write(owned with { SpeaksForNotRead = alone.SpeaksForNotRead, Users = alone.Users, HeadRoom = alone.HeadRoom, Notes = alone.Notes }));
    }

    /// <summary>One line of the whole result says whose bodies an answer for a faction's object was checked for, and only where there is such an answer.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_result_says_once_which_members_were_checked_and_only_where_a_faction_owns_something(bool owned)
    {
        using var s = new Scene("Hwl"); var hall = s.BuildHall(); var chair = s.Chairs(hall, 1, 960, 960, 440)[0]; s.Focus(chair);
        var guild = new Faction(s.F.Master.NewKey(), AccessFixture.Rel) { EditorID = "Guild" }; s.F.Master.Mod.Factions.Add(guild);
        var cell = s.F.Master.Cell(hall); if (owned) cell.Temporary.Concat(cell.Persistent).OfType<PlacedObject>().Single(o => o.TeleportDestination is not null).Owner.SetTo(guild.FormKey);
        // the default adult an object is checked for: a playable race of the usual height
        var people = new Keyword(s.F.Master.NewKey(), AccessFixture.Rel) { EditorID = "ActorTypeNPC" }; s.F.Master.Mod.Keywords.Add(people);
        s.F.Master.Mod.Races.Add(new Race(s.F.Master.NewKey(), AccessFixture.Rel) { EditorID = "PeopleRace", Height = new Mutagen.Bethesda.Plugins.Records.GenderedItem<float>(1, 1), Flags = Race.Flag.Playable, Keywords = [new FormLink<IKeywordGetter>(people.FormKey)] });
        var bar = s.F.Plugin("Bar"); s.L(bar.Solid(hall, new Vector3(600, 256, 200), new Vector3(32, 512, 32)), "box");
        using var store = new AccessSavedRunTests.StoreDir();
        var r = AccessS2ReuseTests.Run(s, [s.F.Master, bar], store, i => i with { Calibration = AccessCalibration.ReadFile(Contracts.AccessCalibrationTests.ShippedPath) }).Result;
        Assert.Contains(r.Uses, x => x.Use.Action == "open" && x.Outcome.Kind == AccessOutcomeKind.Accessible && x.FactionMembersRead == (owned ? true : null));
        Assert.Equal(owned ? "For an object a faction owns, head room was checked against the faction members the plugins name, including any NPC a quest can add; a script or a distribution file (such as SPID's) can add others, which SkyWright does not read." : null, r.FactionClaim);
        // saved with the result, once, and said again when the result is reopened
        string saved = AccessJson.Write(r); Assert.Equal(owned ? 2 : 1, saved.Split("\"factionClaim\"").Length); Assert.Equal(r.FactionClaim, AccessJson.Read<AccessCheckResult>(saved)!.FactionClaim);
    }

    /// <summary>Beside those two gaps, a third sentence for a reader that lists no members at all.</summary>
    [Fact]
    public void Members_never_read_are_said_so() => Assert.Contains(" belongs to the faction Guild, and SkyWright didn't read any of its members.",
        Plain(Of(NotAssessedCode.NpcHeightUnread, ("actor", "the faction Guild (000805:A.esp)"), NotAssessedReason.MembersNotListed)), StringComparison.Ordinal);

    /// <summary>The faction the target belongs to, as a reader of a saved file finds it: by the part's name, never in a sentence.</summary>
    static string Owner(NotAssessedReason r) => AccessJson.Read<NotAssessedReason>(AccessJson.Write(r)).Parts.GetValueOrDefault("owner") ?? "<no owner saved>";

    [Fact]
    public void A_faction_beside_an_NPC_whose_height_was_not_read_is_said_and_saved_as_the_owner()
    {
        var r = Hall("Hwd", NotAssessedCode.NpcHeightUnread, guest: true, owned: true, sides: true);
        Assert.Matches(@"^the faction Guild \([0-9A-F]{6}:[^)]+\)$", Owner(r));
        Assert.Equal(Owner(r), r.Parts["faction"]);
        Assert.DoesNotContain("Guild", r.Parts["actor"], StringComparison.Ordinal);
        Assert.Contains("The height of " + Plain(r, r.Parts["actor"]) + " could not be read from the load order. ", Plain(r), StringComparison.Ordinal);
        Assert.Contains(" belongs to the faction Guild, and SkyWright couldn't identify every eligible member of the faction Guild because the quest alias Member of GuildQuest gives it to an NPC the plugins do not name.", Plain(r), StringComparison.Ordinal);
    }

    [Fact]
    public void An_unread_height_with_no_faction_saves_no_owner() =>
        Assert.Equal("<no owner saved>", Owner(Hall("Hwe", NotAssessedCode.NpcHeightUnread, guest: true, owned: false, sides: true)));

    /// <summary>The way to the chair goes past a box that leaves 46 u. With a beam at 130 u before the box, the beam hangs on that one approach; without it, the only low thing is a slab over a
    /// dead end, and no way to the chair is claimed for it.</summary>
    [Theory]
    [InlineData(true, "on one possible approach to HwbChair. Something besides head room on that approach is not settled either, so an NPC that gets under HwbBeam may still not get to HwbChair.")]
    [InlineData(false, "at the edge of the area this check's walk reached. This check could not trace a way from there to HwbChair.")]
    public void A_low_object_is_said_to_hang_on_an_approach_only_where_its_place_leads_on(bool beam, string where)
    {
        var (s, hall, bar, way) = AccessHeadRoomSeriesTests.TwoWays("Hwb" + beam, beam: beam); using var _s = s;
        var slab = s.L(bar.Solid(hall, new Vector3(264, 408, 129), new Vector3(64, 64, 16)), "slab");
        var u = AccessHeadRoomSeriesTests.Judged(s, bar, AccessCalibration.ReadFile(Contracts.AccessCalibrationTests.ShippedPath), "Nord woman");
        var r = Reasons(u).FirstOrDefault(x => x.Code == NotAssessedCode.NpcHeadRoomUnmeasured); Assert.True(r is not null, string.Join(" | ", Reasons(u)));
        Assert.Contains((beam ? way! : slab).Key.ToString(), r.Parts["object"], StringComparison.Ordinal);
        string Name(string part) => Plain(r, r.Parts[part]);
        Assert.Contains("units above the navmesh " + where.Replace("HwbChair", Name("target")).Replace("HwbBeam", Name("object")), Plain(r), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Another_stop_on_the_same_sweep_cannot_be_called_head_room(bool panel)
    {
        using var s = new Scene("Passage");
        var hall = s.BuildHall();
        var entry = new FixtureEntry(new(0, -20, 34), 0, "Sit", "Front");
        var model = s.F.ChairWithRecordMarkers("Seat", [entry], [new(true, Furniture.AnimationType.Sit, Furniture.Entry.Front)]);
        s.Focus(s.Chairs(hall, 1, 816, 816, 360, model)[0]);
        var (npc, _) = s.F.Npc("Visitor");
        AccessHeadRoomSeriesTests.Dress(s.F.Master, npc, AccessHeadRoomSeriesTests.Body("Nord woman"));
        s.L(s.F.Master.Actor(hall, npc, new Vector3(144, 240, 0)), "visitor");
        var mod = s.F.Plugin("Shelf");
        s.L(mod.Solid(hall, new Vector3(816, 394, 130), new Vector3(48, 8, 16)), "shelf");
        if (panel) s.L(mod.Solid(hall, new Vector3(816, 378, 0), new Vector3(48, 8, 110)), "divider");
        var u = AccessHeadRoomSeriesTests.Judged(s, mod, Scene.Calibration(Cal.Shipped), "Nord woman");
        Assert.Equal(AccessOutcomeKind.NotAssessed, u.Outcome.Kind);
        Assert.Equal(AccessStep.SweepIntoSeat, u.Outcome.Step);
        var heights = Reasons(u).Where(x => NotAssessedReason.HeadRoomCodes.Contains(x.Code));
        if (panel) Assert.Empty(heights);
        else Assert.Equal("LastStretch", Assert.Single(heights).Parts["chosen"]);
    }

    /// <summary>A seat entered from the front, its marker 36 u behind its front edge. One object of two slabs hangs at 130 u over the last of the way into the seat, clear of every place the walk ends at,
    /// and at 129 u over a spot beside the way: the ground at the seat is walked to, and what is saved is the height over the seat.</summary>
    [Fact]
    public void A_height_over_the_last_stretch_into_the_seat_is_saved_as_that_and_reads_the_same()
    {
        using var s = new Scene("Hwl"); var hall = s.BuildHall();
        var marker = new FixtureEntry(new Vector3(0, -20, 34), 0, "Sit", "Front");
        var deep = s.F.ChairWithRecordMarkers("Deep", [marker], [new(true, Furniture.AnimationType.Sit, Furniture.Entry.Front)]);
        var chair = s.Chairs(hall, 1, 960, 960, 440, deep)[0]; s.Focus(chair);
        var (npc, _) = s.F.Npc("Guest"); AccessHeadRoomSeriesTests.Dress(s.F.Master, npc, AccessHeadRoomSeriesTests.Body("Nord woman"));
        s.L(s.F.Master.Actor(hall, npc, new Vector3(200, 256, 0)), "guest");
        var bar = s.F.Plugin("Bar");
        var two = s.F.StaticOf("TwoSlabs", new FixtureMesh([new FixtureBox(new(-24, 470, 130), new(24, 478, 146), AccessFixture.Static), new FixtureBox(new(-584, 232, 129), new(-536, 280, 146), AccessFixture.Static)], []));
        var both = s.L(bar.Place(hall, two, new Vector3(960, 0, 0)), "two slabs");
        var r = Assert.Single(Reasons(AccessHeadRoomSeriesTests.Judged(s, bar, AccessCalibration.ReadFile(Contracts.AccessCalibrationTests.ShippedPath), "Nord woman")), x => NotAssessedReason.HeadRoomCodes.Contains(x.Code));
        var saved = AccessJson.Read<NotAssessedReason>(AccessJson.Write(r));
        // the room's own use, for whoever comes: its one NPC has a body the trials measured (Judged asks for it), so no NPC is named as one they leave open
        foreach (var x in new[] { r, saved })
        {
            Assert.Equal((NotAssessedCode.NpcHeadRoomUnmeasured, "LastStretch", "130"), (x.Code, x.Parts["chosen"], x.Parts["height"]));
            Assert.Contains(both.Key.ToString(), x.Parts["object"], StringComparison.Ordinal); Assert.Contains(chair.Key.ToString(), x.Parts["target"], StringComparison.Ordinal); Assert.Equal("an NPC", x.Parts["actor"]);
            string Name(string part) => Plain(x, x.Parts[part]);
            Assert.Equal($"The lowest part of {Name("object")} from {x.Parts["mod"]} over an NPC's width is 130 units above the navmesh on {Name("actor")}'s way to {Name("target")}.", Plain(x, x.Established));
            Assert.Equal("Whether an NPC walking there gets under it depends on how much head room the game's NPCs need; nothing is said here for an NPC that runs there.", x.StillOpen);
        }
        Assert.Equal(r, saved); Assert.Equal(r.GetHashCode(), saved.GetHashCode()); Assert.Equal(r.Sentence, saved.Sentence);
    }

    /// <summary>The marker the guest goes to stands on bare floor, 84 u past the last navmesh of the room. The navmesh nearest to it is walked to, and that is no way to the marker.</summary>
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void A_height_over_a_start_shows_no_way_to_a_place_off_the_navmesh(bool off)
    {
        using var s = new Scene("Hwo" + off); var room = s.L(s.F.Room("Room"));
        var (floor, walls, ceiling) = RealShapes.RoomTriangles(); RealShapes.Piece(s, room, "room piece", [.. floor, .. walls, .. ceiling]);
        s.F.Master.Navmesh(room, NavShape.Grid(0, 0, off ? 256 : RealShapes.RoomX, RealShapes.RoomY, 0));
        var idle = s.L(s.F.Master.Place(room, s.F.IdleMarker("Idle"), new Vector3(340, 200, 0)), "idle01"); s.Focus(idle);
        s.L(s.F.Master.Actor(room, s.F.Npc("Guest", idle).Npc, new Vector3(96, 72, 0)), "guest");
        var rug = s.F.Plugin("Rug"); s.L(rug.Solid(room, new Vector3(40, 40, 0), new Vector3(16, 16, 16)), "crate");
        var u = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, rug])).Uses.Single(x => s.InFocus(x.Use.Target) && x.Use.OriginOrPackage is not null);
        var r = Reasons(u).FirstOrDefault(x => x.Code == NotAssessedCode.NpcHeadRoomUnmeasured); Assert.True(r is not null, string.Join(" | ", Reasons(u)));
        Assert.Equal(off, Reasons(u).Any(x => x.Code == NotAssessedCode.NpcUsePointOffWalkingGround));
        Assert.Equal(off ? "AtStart" : "StartOnWay", r.Parts["chosen"]);
        if (off) Assert.Matches(@"288 units above the navmesh where .+? is placed\. This check could not show that the way from there leads to .+?, because no navmesh was found where that object stands\.", Plain(r));
        else Assert.Matches(@"288 units above the navmesh on .+?'s way to ", Plain(r));
    }

    /// <summary>The guest stands under a ceiling at 288 u whose head room is not measured, the seat's sides known or not.</summary>
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void A_height_over_a_start_says_why_the_way_on_is_not_shown_only_where_it_is_not(bool sides)
    {
        using var s = new Scene("Hwc" + sides);
        var (room, _) = RealShapes.Room(s, oneMesh: true);
        var chair = s.L(s.F.Master.Place(room, sides ? s.F.Chair() : s.F.Chair("Seat", []), new Vector3(296, 200, 0), MathF.PI), "chair01"); s.Focus(chair);
        s.L(s.F.Master.Actor(room, s.F.Npc("Guest", chair).Npc, new Vector3(96, 72, 0)), "guest");
        var rug = s.F.Plugin("Rug"); s.L(rug.Solid(room, new Vector3(40, 40, 0), new Vector3(16, 16, 16)), "crate");
        var u = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, rug])).Uses.Single(x => s.InFocus(x.Use.Target) && x.Use.OriginOrPackage is not null);
        var r = Reasons(u).FirstOrDefault(x => x.Code == NotAssessedCode.NpcHeadRoomUnmeasured); Assert.True(r is not null, string.Join(" | ", Reasons(u)));
        if (sides) Assert.Matches(@"288 units above the navmesh on .+?'s way to ", Plain(r));
        else Assert.Matches(@"288 units above the navmesh where .+? is placed\. This check could not show that the way from there leads to .+?, because " + Sides + @"\.", Plain(r));
    }
}
