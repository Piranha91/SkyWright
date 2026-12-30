using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;
using SkyWright.Engine.Tests.Access.Findings;
using SkyWright.Engine.Tests.Access.Contracts;
using SkyWright.TestKit;
using Xunit;
using Hall = SkyWright.Engine.Tests.Access.Acceptance.AccessPossibleNpcsTests.Hall;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>An owner or another NPC a record names for a target who starts in another room. The result of the room's NPCs stays as it is, and is no full clearance while that walk is open: the NPC has one
/// answer beside it, for this action on this target, taken from the NPC's own row where there is one. Each is asked of the headline, the counts, the report's page and the saved room alike.</summary>
public class AccessNamedWalkTests
{
    const string OpenCount = "accessible for the room's NPCs while the walk of an owner or another named NPC is open";

    static AccessUseResult RoomsOwn(Hall h, AccessCheckResult r) => Assert.Single(r.Uses, x => h.S.InFocus(x.Use.Target) && AccessActors.IsToken(x.Use.ActorOrClass));

    /// <summary>The run and the same run read back from its saved room: one answer.</summary>
    static AccessCheckResult Twice(Hall h)
    {
        using var store = new AccessSavedRunTests.StoreDir(); AccessCheckResult? first = null;
        foreach (bool saved in new[] { false, true })
        {
            var run = AccessS2ReuseTests.Run(h.S, [h.M, h.Bar], store); Assert.Equal(saved, run.Of(h.Room.Cell.ToString()).Reused);
            if (first is null) { first = run.Result; continue; }
            Assert.Equal(AccessJson.Write(RoomsOwn(h, first).NamedElsewhere), AccessJson.Write(RoomsOwn(h, run.Result).NamedElsewhere)); Assert.Equal(RoomsOwn(h, first).Headline, RoomsOwn(h, run.Result).Headline);
            Assert.Equal(AccessStanding.Page(first.Uses), AccessStanding.Page(run.Result.Uses)); Assert.Equal(first.Coverage.Single().Judged, run.Result.Coverage.Single().Judged);
        }
        return first!;
    }

    static void Empty(Hall h) { var c = h.M.Cell(h.Room); foreach (var l in new[] { c.Persistent, c.Temporary }) for (int i = l.Count - 1; i >= 0; i--) if (l[i] is PlacedNpc) l.RemoveAt(i); }

    /// <summary>One NPC in the hall or none, and the chair's owner in a scanned cellar with no way out. No package sends the owner to the chair: the walk is measured all the same, and its own reason is the one said.</summary>
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void An_owner_who_starts_elsewhere_keeps_the_result_from_being_a_full_clearance(bool guard)
    {
        using var h = new Hall("Nwa" + (guard ? "a" : "b"), float.NaN, "NordRace a"); Empty(h); if (guard) h.M.Actor(h.Room, h.Person("NordRace g"), new Vector3(200, 256, 0));
        var cellar = RealShapes.Plain(h.S, "Cellar"); var npc = h.Person("NordRace o"); var owner = h.M.Actor(cellar, npc, new Vector3(152, 136, 0)); AccessPossibleNpcsTests.Own(h, npc);
        var r = Twice(h); var u = RoomsOwn(h, r); string name = h.Name(npc), place = $"{cellar.EditorId} ({cellar.Cell})";
        Assert.Equal(AccessOutcomeKind.Accessible, u.Outcome.Kind); Assert.Single(r.Uses, x => h.S.InFocus(x.Use.Target));
        var one = Assert.Single(u.NamedElsewhere);
        Assert.Equal((owner.Key.ToString(), u.Use.Action, u.Use.Target, place, true), (one.Actor, one.Action, one.Target, one.StartsIn, one.Owner)); Assert.Equal(NotAssessedCode.NpcRouteNotFound, one.Why?.Code);
        string head = guard ? "The approach is clear for 1 NPC who starts in this room, and from a door of this room." : "The approach is clear from a door of this room. No NPC starts in it.";
        Assert.Equal($"{head} {name} owns {h.S.Name(h.Chair)}. The walk of {name} from {place} is not assessed: {one.Why!.Sentence}", u.Headline);
        Assert.Contains(OpenCount + " 1,", AccessCoverage.Tried("NPC uses", AccessStanding.Outcomes([u]))); Assert.StartsWith("NPC uses tried 1, settled 0, ", AccessCoverage.Tried("NPC uses", AccessStanding.Outcomes([u])));
        Assert.Contains(u.Headline!, AccessStanding.Page(r.Uses)); Assert.Equal(r.Uses.Count(x => AccessStanding.Settled(x)), r.Coverage.Single().Judged); Assert.False(AccessStanding.Settled(u));
    }

    /// <summary>The owner's cellar has no way out, and in it a door whose open position is not settled. The hall's own use is clear; that no way was found for the owner holds for the position the door was judged in, and that is said
    /// wherever the walk is: beside the use, in what the result does not cover, in the saved result opened again and at a recheck, the same with a row of the owner's own (<paramref name="row"/>).</summary>
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void What_was_found_of_a_named_walk_in_one_position_of_a_door_is_said_with_that_position(bool row)
    {
        const string position = " The door may stand differently after loading, which could change the route.";
        using var h = new Hall("Nwl" + (row ? "a" : "b"), float.NaN); Empty(h); h.M.Actor(h.Room, h.Person("NordRace g"), new Vector3(200, 256, 0));
        var cellar = Cellar(h, door: false); var npc = h.Person("NordRace o"); var owner = h.M.Actor(cellar, npc, new Vector3(152, 136, 0)); AccessPossibleNpcsTests.Own(h, npc);
        if (row) h.Record(npc).Packages.Add(new FormLink<IPackageGetter>(h.S.F.Npc("Carrier", h.Chair).Packages[0]));
        h.M.DoorOf(cellar, h.S.F.DoorWith("Leaf", AccessDoorPoseTests.Door((new(-4, -4, 600), new(4, 4, 700)), (new(-4, -4, 600), new(4, 4, 700)), (new(-4, -4, 800), new(4, 4, 900)))), new(280, 250, 0), 0, true);
        h.AskAll(); var r = NpcAccessCheck.Run(h.S.Input(Cal.Test, [h.M, h.Bar])); var u = RoomsOwn(h, r); var one = Assert.Single(u.NamedElsewhere);
        Assert.Equal((AccessOutcomeKind.Accessible, AccessOutcomeKind.NotAssessed, row, "judged open"), (u.Outcome.Kind, one.Outcome, one.OwnRow, one.FoundIn?.Parts["stands"]));
        Assert.Contains(position, u.Headline, StringComparison.Ordinal);
        Assert.Contains(position, Assert.Single(u.Covers, c => c.Contains(" owns ", StringComparison.Ordinal)), StringComparison.Ordinal);
        if (row) Assert.Equal(one.FoundIn, AccessDoorPoseWords.FoundIn(r.Uses.Single(x => x.Use.ActorOrClass == owner.Key.ToString()).Outcome));
        var read = AccessJoinFile.Read(AccessJoinFile.Write(AccessNamedWalkCase.Saved(AccessNamedWalkCase.Of(u)))); Assert.Null(read.Refusal);
        Assert.Contains(position, Assert.Single(read.Saved!.Join.ClearInRoom!).Words, StringComparison.Ordinal);
        Assert.Contains(position, AccessJson.Read<AccessUseResult>(AccessJson.Write(u)).Headline, StringComparison.Ordinal);
        // an earlier scan that lost the use: a loss lists no starts of a clear way, and its counted line is that of its one use
        AccessUseResult[] lost = [u with { Outcome = new(AccessOutcomeKind.Lost, AccessStep.OnTheWay), NamedElsewhere = [], Covers = [], ReachedFrom = [], NotReachedFrom = null, StartsNotOneNpc = null, UsersNotReaching = null }];
        var before = AccessNamedWalkCase.Saved(r with { BaseAnswers = [], Uses = lost, Coverage = [AccessStanding.Coverage(lost)] }).Join;
        var again = Assert.Single(AccessRecheck.Of(before, r, null).Members); Assert.True(again.Words.Contains(position, StringComparison.Ordinal), again.Words);
    }

    /// <summary>The owner's cellar has a door to the hall, and no package sends the owner anywhere. Scanned, the way is clear and the clearance is full, with no word that the owner takes it. Left out of the scan,
    /// the cellar is not read, and that is the reason given.</summary>
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void The_way_of_an_owner_no_package_sends_is_measured_within_the_scan(bool scanned)
    {
        using var h = new Hall("Nwg" + (scanned ? "a" : "b"), float.NaN); Empty(h); h.M.Actor(h.Room, h.Person("NordRace g"), new Vector3(200, 256, 0));
        var npc = h.Person("NordRace o"); AccessPossibleNpcsTests.Own(h, npc); h.M.Actor(Cellar(h, door: true), npc, new Vector3(152, 136, 0)); h.AskAll();
        var input = h.S.Input(Cal.Test, [h.M, h.Bar]); if (!scanned) input = input with { Cells = new HashSet<string>(StringComparer.Ordinal) { h.Room.Cell.ToString() } };
        var u = RoomsOwn(h, NpcAccessCheck.Run(input)); Assert.Equal(AccessOutcomeKind.Accessible, u.Outcome.Kind); var one = Assert.Single(u.NamedElsewhere);
        if (scanned)
        {
            Assert.Equal(AccessOutcomeKind.Accessible, one.Outcome); Assert.Null(u.Headline); Assert.True(AccessStanding.Settled(u));
            Assert.Contains(u.Covers, x => x.EndsWith($"No package or quest alias read in this scan sends {h.Name(npc)} there for this action. The way from there is clear for {h.Name(npc)}; that {h.Name(npc)} takes it is not said.", StringComparison.Ordinal));
        }
        else { Assert.Equal(NotAssessedCode.RoomNotScanned, one.Why?.Code); Assert.EndsWith(one.Why!.Sentence, u.Headline, StringComparison.Ordinal); Assert.False(AccessStanding.Settled(u)); }
    }

    /// <summary>GaiusMaro (044051, idle markers 0CC862 to 0CC86F) stands switched off in a room the scan did not ask for. The records alone say that there is no walk of his to measure when the game loads; for an NPC who is there the room
    /// that was not scanned stays the reason, and for one whose switch cannot be read to its end, that it could not be read. The same is said of an NPC a package sends, who has a row of its own.</summary>
    [Theory]
    [InlineData("its own flag", false)] [InlineData("a parent that is off", false)] [InlineData("on", false)] [InlineData("a parent nobody places", false)]
    [InlineData("its own flag", true)] [InlineData("a parent that is off", true)] [InlineData("on", true)]
    public void A_named_NPC_who_is_switched_off_in_a_room_not_scanned_is_not_there_when_it_loads(string how, bool sent)
    {
        using var h = new Hall("Nwo" + how.Length + (sent ? "s" : "o"), float.NaN); Empty(h); h.M.Actor(h.Room, h.Person("NordRace g"), new Vector3(200, 256, 0));
        var npc = h.Person("NordRace o"); AccessPossibleNpcsTests.Own(h, npc); if (sent) h.Record(npc).Packages.Add(new FormLink<IPackageGetter>(h.S.F.Npc("Carrier", h.Chair).Packages[0]));
        var cellar = Cellar(h, door: true); var at = h.M.Actor(cellar, npc, new Vector3(152, 136, 0), switchedOff: how == "its own flag");
        if (how == "a parent that is off") AccessRealScenesTests.Hang(h.M, at, h.M.Actor(cellar, h.Person("NordRace p"), new Vector3(200, 136, 0), switchedOff: true).Key);
        if (how == "a parent nobody places") AccessRealScenesTests.Hang(h.M, at, h.M.NewKey());
        h.AskAll(); var r = NpcAccessCheck.Run(h.S.Input(Cal.Test, [h.M, h.Bar]) with { Cells = new HashSet<string>(StringComparer.Ordinal) { h.Room.Cell.ToString() } });
        var why = sent ? r.Uses.Single(x => x.Use.ActorOrClass == at.Key.ToString()).Outcome.Reason : Assert.Single(RoomsOwn(h, r).NamedElsewhere).Why;
        Assert.Equal(how switch { "on" => NotAssessedCode.RoomNotScanned, "a parent nobody places" => NotAssessedCode.ObjectPresenceUnread, _ => NotAssessedCode.NpcNotThereAtLoad }, why?.Code);
        Assert.Equal(cellar.EditorId, why!.Parts[why.Code == NotAssessedCode.NpcNotThereAtLoad ? "start" : "place"]); Assert.Empty(r.SearchWork.RoomsReadBeyond);
        if (why.Code == NotAssessedCode.NpcNotThereAtLoad) Assert.Contains("is switched off there when the room loads", why.Sentence, StringComparison.Ordinal);
        // only an owner the records show there when the room loads starts there; one switched off, or whose switch could not be read, is placed there
        string beside = Assert.Single(RoomsOwn(h, r).Covers, c => c.Contains(" owns ", StringComparison.Ordinal)); bool on = how == "on";
        Assert.Equal((!on, on), (beside.Contains($" and is placed in {cellar.EditorId}", StringComparison.Ordinal), beside.Contains($" and starts in {cellar.EditorId}", StringComparison.Ordinal)));
    }

    /// <summary>The same owner beside an interaction that is not clear for the room's NPCs (0CC873 and 0CC874 of the Falkreath scan): no walk of the owner is measured, the room's own reason stands, and the line still says placed.</summary>
    [Theory]
    [InlineData("on", "starts")] [InlineData("off", "is placed")] [InlineData("not decided", "is placed")]
    public void An_owner_beside_an_open_interaction_has_no_walk_and_starts_there_only_where_the_records_show_it(string how, string says)
    {
        using var h = new Hall("Nwp" + how.Length, 130); Empty(h); h.M.Actor(h.Room, h.Person("NordRace g"), new Vector3(200, 256, 0));
        var npc = h.Person("NordRace o"); AccessPossibleNpcsTests.Own(h, npc); var cellar = Cellar(h, door: true); var at = h.M.Actor(cellar, npc, new Vector3(152, 136, 0), switchedOff: how == "off"); if (how == "not decided") AccessRealScenesTests.Hang(h.M, at, h.M.NewKey()); h.AskAll();
        var u = RoomsOwn(h, NpcAccessCheck.Run(h.S.Input(Cal.Shipped, [h.M, h.Bar]) with { Cells = new HashSet<string>(StringComparer.Ordinal) { h.Room.Cell.ToString() } }));
        Assert.Equal((AccessOutcomeKind.NotAssessed, false), (u.Outcome.Kind, u.Outcome.Reason?.Code == NotAssessedCode.NpcNotThereAtLoad));
        var named = Assert.Single(u.NamedElsewhere); Assert.Null(named.Outcome); Assert.Null(named.Why);
        Assert.Contains($" and {says} in {cellar.EditorId}", Assert.Single(u.Covers, c => c.Contains(" owns ", StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    /// <summary>An NPC the plugins place outdoors, like Ralof (02BF9E, XMarkerHeading 102083 of the Falkreath scan): no switch answer is read there, so neither sentence says the NPC starts there, and both say the same. What was not assessed is the way from there into the room.
    /// An owner no package sends has a walk beside a clear interaction and none beside an open one; an NPC a package sends has a row, for an owner and for one who owns nothing.</summary>
    [Theory]
    [InlineData("owner", false)] [InlineData("owner", true)] [InlineData("sent", false)] [InlineData("sent owner", false)]
    public void An_NPC_placed_outdoors_is_said_to_be_placed_there_in_both_sentences(string who, bool open)
    {
        using var h = new Hall("Nwu" + who.Length + (open ? "o" : "c"), open ? 130 : float.NaN); Empty(h); h.M.Actor(h.Room, h.Person("NordRace g"), new Vector3(200, 256, 0));
        var npc = h.Person("NordRace o"); if (who.Contains("owner")) AccessPossibleNpcsTests.Own(h, npc); if (who.StartsWith("sent")) h.Record(npc).Packages.Add(new FormLink<IPackageGetter>(h.S.F.Npc("Carrier", h.Chair).Packages[0]));
        var at = h.M.Actor(Cellar(h, door: true), npc, new Vector3(152, 136, 0)); h.Bar.MoveActorOutside(at, new Vector3(-700, 256, 0)); h.AskAll();
        var r = NpcAccessCheck.Run(h.S.Input(open ? Cal.Shipped : Cal.Test, [h.M, h.Bar]) with { Cells = new HashSet<string>(StringComparer.Ordinal) { h.Room.Cell.ToString() } });
        var u = RoomsOwn(h, r); var named = Assert.Single(u.NamedElsewhere); string chair = h.S.Name(h.Chair);
        string beside = Assert.Single(u.Covers, c => c.Contains(h.Name(npc), StringComparison.Ordinal)); Assert.Contains(" and is placed outdoors. ", beside, StringComparison.Ordinal); Assert.DoesNotContain(" starts ", beside, StringComparison.Ordinal);
        Assert.DoesNotContain("in the outdoors", beside, StringComparison.Ordinal); if (open) { Assert.Null(named.Why); return; }
        var why = named.Why!; Assert.Equal(NotAssessedCode.OriginNotFollowed, why.Code); string actor = why.Parts["actor"];
        string cell = Assert.Single(System.Text.RegularExpressions.Regex.Matches(why.Parts["start"], @"^outdoors \(([0-9A-F]{6}:.+)\)$")).Groups[1].Value; Assert.NotEqual(h.Room.Cell.ToString(), cell);
        Assert.Equal($"{actor} is placed outdoors ({cell}), and the way from there to {chair} was not followed, because this check does not read outdoor ground. Whether {actor} gets to {chair} depends on that way.", why.Sentence);
        // read with the scan's names, by the reason alone and beside the interaction it belongs to: outdoors is said with the place's name and without one
        foreach (var (place, says) in new (AccessNamed?, string)[] { (null, "outdoors"), (new("Whiterun Plains", "WhiterunExt"), "outdoors, in Whiterun Plains"), (new(null, "WhiterunExt"), "outdoors, in WhiterunExt") })
        {
            var known = new Dictionary<string, AccessNamed> { [at.Key.ToString()] = new("Ralof", null), [npc.ToString()] = new("Ralof", null), [h.Chair.Key.ToString()] = new("Oak Chair", null) }; if (place is not null) known[cell] = place;
            string want = $"Ralof is placed {says}, and the way from there to Oak Chair was not followed, because this check does not read outdoor ground. Whether Ralof gets to Oak Chair depends on that way.";
            var names = new AccessNames(known); Assert.Equal(want, names.Plain(why)); Assert.EndsWith(want, names.PlainAbout(beside, named), StringComparison.Ordinal); Assert.Contains(" and is placed outdoors. ", names.PlainAbout(beside, named), StringComparison.Ordinal);
        }
        Assert.EndsWith(why.Sentence, beside, StringComparison.Ordinal); Assert.Equal(who.StartsWith("sent"), r.Uses.Any(x => x.Use.ActorOrClass == at.Key.ToString() && x.Outcome.Reason?.Sentence == why.Sentence));
    }

    /// <summary>The owner's walk is part of what the use costs and is done before the use is told as finished; and a stop in the middle of it leaves the use unfinished, with what was established for the room's NPCs, and is
    /// not used again at the next scan.</summary>
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void The_owners_walk_belongs_to_the_use_it_is_measured_for(bool stopped)
    {
        (AccessUseResult Use, List<AccessCheckProgress> Told, AccessRoomReuse Again) Of(bool owned)
        {
            using var h = new Hall("Nwh" + (owned ? "a" : "b") + (stopped ? "s" : ""), float.NaN); Empty(h); h.M.Actor(h.Room, h.Person("NordRace g"), new Vector3(200, 256, 0));
            var npc = h.Person("NordRace o"); if (owned) AccessPossibleNpcsTests.Own(h, npc); var cellar = Cellar(h, door: false); h.M.Actor(cellar, npc, new Vector3(152, 136, 0)); h.AskAll();
            using var store = new AccessSavedRunTests.StoreDir(); IReadOnlyList<FixturePlugin> order = [h.M, h.Bar]; var told = new List<AccessCheckProgress>(); bool stop = false;
            AccessSavedRunTests.Ran Go(NpcAccessOptions? o) => AccessSavedRunTests.Go(h.S, h.S.Input(Cal.Test, order), order, store, i => AccessRunParts.Of(i, AccessCalibrationTests.TestPath("test-measured.json"), "engine-1", "reader-1"),
                _ => new Dictionary<string, IReadOnlySet<string>>(), options: o);
            // the cellar holds no use of its own, so its ground is built for the owner's walk alone
            var r = Go(new NpcAccessOptions { Progress = told.Add, Stop = () => stop, GroundBuilt = g => stop |= stopped && g.Scene.Refs.All(x => x.Key != h.Chair.Key) });
            var u = RoomsOwn(h, r.Result);
            return (u, [.. told.Where(p => p.Use == u.Use.ToString())], Go(null).Of(h.Room.Cell.ToString()));
        }
        var with = Of(true); Assert.Equal(AccessOutcomeKind.Accessible, with.Use.Outcome.Kind); var one = Assert.Single(with.Use.NamedElsewhere); Assert.Equal(2, with.Told.Count);
        if (stopped)
        {
            Assert.Equal(NotAssessedCode.RunBudgetReached, one.Why?.Code); Assert.DoesNotContain(with.Told, p => p.Judged); Assert.False(AccessStanding.Settled(with.Use));
            Assert.EndsWith(one.Why!.Sentence, with.Use.Headline, StringComparison.Ordinal); Assert.False(with.Again.Reused); return;
        }
        var without = Of(false); Assert.Empty(without.Use.NamedElsewhere); var (a, b) = (with.Told.Single(p => p.Judged).Cost!, without.Told.Single(p => p.Judged).Cost!);
        Assert.True(a.ReachesAsked > b.ReachesAsked && a.Samples > b.Samples && a.Moves > b.Moves && a.GroundsBuilt > b.GroundsBuilt, $"{a} against {b}"); Assert.True(with.Again.Reused);
    }

    /// <summary>Only the hall changed between two scans: the cellar's answers are used again, and the owner's walk from it is measured as in a scan of both.</summary>
    [Fact]
    public void An_owner_starts_in_a_room_whose_own_answers_are_used_again()
    {
        using var store = new AccessSavedRunTests.StoreDir();
        foreach (int crates in new[] { 1, 2 })
        {
            using var h = new Hall("Nwi", float.NaN); Empty(h); h.M.Actor(h.Room, h.Person("NordRace g"), new Vector3(200, 256, 0)); var npc = h.Person("NordRace o"); AccessPossibleNpcsTests.Own(h, npc);
            var cellar = Cellar(h, door: false); h.M.Actor(cellar, npc, new Vector3(152, 136, 0)); if (crates == 2) h.Bar.Solid(h.Room, new Vector3(80, 40, 0), new Vector3(16, 16, 16)); h.AskAll();
            var run = AccessS2ReuseTests.Run(h.S, [h.M, h.Bar], store); Assert.False(run.Of(h.Room.Cell.ToString()).Reused); Assert.Equal(crates == 2, run.Of(cellar.Cell.ToString()).Reused);
            Assert.Equal(NotAssessedCode.NpcRouteNotFound, Assert.Single(RoomsOwn(h, run.Result).NamedElsewhere).Why?.Code);
        }
    }

    const string BlockedCount = "accessible for the room's NPCs while the walk of an owner or another named NPC is blocked";

    /// <summary>The owner starts in the scanned cellar, comes into the hall by its door, and a wall stands between that door and the chair, so the walk is measured and blocked: a known answer. The use stays settled, and is told apart from one that works for everybody and
    /// from one whose owner's walk is not assessed. Where the owner has a row of its own, that row is the one that reports the blocked walk.</summary>
    [Theory]
    [InlineData("a mod's wall")] [InlineData("the first plugin's wall")] [InlineData("own row")]
    public void An_owner_whose_measured_walk_is_blocked_is_told_apart_from_one_that_is_open(string how)
    {
        using var h = new Hall($"Nwj{how.Length}", float.NaN); Empty(h); h.M.Actor(h.Room, h.Person("NordRace g"), new Vector3(850, 256, 0)); bool row = how == "own row", first = how.StartsWith("the first", StringComparison.Ordinal);
        FormKey npc; if (row) { npc = h.S.F.Npc("Owner", h.Chair).Npc; h.Record(npc).Race.SetTo(FormKey.Factory("013746:Skyrim.esm")); h.Record(npc).Height = 1; } else npc = h.Person("NordRace o");
        AccessPossibleNpcsTests.Own(h, npc); var cellar = Cellar(h, door: true); h.M.Actor(cellar, npc, new Vector3(272, 136, 0)); (first ? h.M : h.Bar).Wall(h.Room, new Vector2(700, 0), new Vector2(700, 512));
        // the wall is one mod's own work, which only a row's cause search tells; a room with a lost use is always judged afresh, so only the walk that has no row is asked for again from its saved room
        using var store = new AccessSavedRunTests.StoreDir(); var r = row ? AccessS2ReuseTests.Run(h.S, [h.M, h.Bar], store).Result : Twice(h); var u = RoomsOwn(h, r); var one = Assert.Single(u.NamedElsewhere); string name = h.Name(npc), place = $"{cellar.EditorId} ({cellar.Cell})";
        Assert.Equal($"Accessible, {(first ? AccessOutcomeKind.AlreadyOutOfReachBefore : row ? AccessOutcomeKind.OutOfReachWithItsMastersAlone : AccessOutcomeKind.Lost)}", $"{u.Outcome.Kind}, {one.Outcome}{one.Why?.Sentence}"); Assert.True(AccessStanding.Settled(u));
        Assert.Equal(row ? 1 : 0, r.Uses.Count(x => h.S.InFocus(x.Use.Target) && x.Outcome.Kind == one.Outcome));
        // the counts: settled, and in no group of its neighbours
        Assert.Equal($"NPC uses tried 1, settled 1 ({BlockedCount} 1), not settled 0", AccessCoverage.Tried("NPC uses", AccessStanding.Outcomes([u]))); Assert.Equal(BlockedCount, Assert.Single(AccessStanding.Outcomes([u])).Key);
        Assert.Equal($"The approach is clear for 1 NPC who starts in this room. {name} owns {h.S.Name(h.Chair)}. The walk of {name} from {place} was measured and is blocked"
            + (row ? "; the result of its own says where." : first ? ", and was already blocked before these mods." : " with these mods; it was open in the load order it was compared with. SkyWright did not look for what blocks it."), u.Headline);
        // the report: a part of its own, never under the open walks, and none where the owner's own row reports it
        string page = AccessStanding.Page(r.Uses); Assert.DoesNotContain("not assessed", page, StringComparison.Ordinal);
        if (row) Assert.Equal("", page); else { Assert.StartsWith("## Uses that work for the room's NPCs, while the walk of an owner or another named NPC was measured and is blocked", page, StringComparison.Ordinal); Assert.Contains(u.Headline!, page); }
        if (!row) Assert.Contains(u.Covers, x => x.EndsWith($"The way from there was measured and is blocked for {name}.", StringComparison.Ordinal));
        // with a second owner whose walk is open the use is open, and both are said
        var both = u with { NamedElsewhere = [one, one with { Name = "Second", Outcome = null }] }; Assert.False(AccessStanding.Settled(both)); Assert.Equal(OpenCount, Assert.Single(AccessStanding.Outcomes([both])).Key);
        Assert.Contains("is blocked", both.Headline); Assert.Contains("The walk of Second", both.Headline); Assert.Single(AccessStanding.Page([both]).Split('\n'), l => l.StartsWith("## ", StringComparison.Ordinal));
    }

    /// <summary>Two outcomes are no blocked walk: one whose target's state a mod changed was not measured, and one that lost an option still has a way. No NPC result has either today; if one does, it is not told as blocked.</summary>
    [Theory]
    [InlineData(AccessOutcomeKind.StateChanged, false)] [InlineData(AccessOutcomeKind.PreservedWithLostOption, true)]
    public void A_named_walk_that_was_not_measured_or_still_has_a_way_is_never_called_blocked(AccessOutcomeKind kind, bool usable)
    {
        using var h = new Hall("Nwk" + (usable ? "a" : "b"), float.NaN); Empty(h); h.M.Actor(h.Room, h.Person("NordRace g"), new Vector3(200, 256, 0)); var npc = h.Person("NordRace o"); AccessPossibleNpcsTests.Own(h, npc);
        var u = h.Use(); u = u with { NamedElsewhere = [Assert.Single(u.NamedElsewhere) with { Outcome = kind, Why = null, StartsIn = "Cellar" }] }; Assert.Equal(AccessOutcomeKind.Accessible, u.Outcome.Kind);
        Assert.DoesNotContain("blocked", $"{u.Headline} {AccessStanding.Page([u])} {string.Join(" ", AccessStanding.Outcomes([u]).Keys)}", StringComparison.Ordinal); Assert.Equal(usable, AccessStanding.Settled(u));
        // the reason is the one known: the target is not there in the state it was, so there was no walk to measure
        string name = h.Name(npc), chair = h.S.Name(h.Chair), why = $"was not measured, because these mods change when {chair} is there: they switch it off or tie it to another object. Whether {name} gets there depends on whether {chair} is there at that time.";
        string cover = AccessSentences.DoesNotCover(name, chair, "Cellar", true, null, [], u.NamedElsewhere[0]).Text;
        if (usable) { Assert.Null(u.Headline); Assert.Contains($"The way from there is clear for {name}", cover, StringComparison.Ordinal); }
        else
        {
            Assert.EndsWith($"The walk of {name} from Cellar {why}", u.Headline, StringComparison.Ordinal); Assert.EndsWith($"The way from there {why}", cover, StringComparison.Ordinal);
            Assert.Contains(why, AccessStanding.Page([u]), StringComparison.Ordinal); Assert.DoesNotContain("has no answer", u.Headline + cover, StringComparison.Ordinal);
        }
        // of two rows of one NPC the one with no answer is the one said, then a measured block, then a way
        Assert.Equal(usable ? AccessOutcomeKind.Lost : kind, AccessStanding.Of([new AccessOutcome(AccessOutcomeKind.Lost, AccessStep.OnTheWay), new AccessOutcome(kind, AccessStep.OnTheWay)]).Outcome);
    }

    /// <summary>A mod's wall stands in the owner's own room, close enough to the owner that the wider body is stopped and the narrower one starts past it. The reason is one a modder can read, with the room the
    /// owner gets to, and never a step this version lacks.</summary>
    [Fact]
    public void An_owner_stopped_in_its_own_room_is_given_a_reason_a_modder_can_read()
    {
        using var h = new Hall("Nwl", float.NaN); Empty(h); h.M.Actor(h.Room, h.Person("NordRace g"), new Vector3(850, 256, 0)); var npc = h.Person("NordRace o"); AccessPossibleNpcsTests.Own(h, npc);
        var cellar = Cellar(h, door: true); h.M.Actor(cellar, npc, new Vector3(152, 136, 0)); h.Bar.Wall(cellar, new Vector2(100, 0), new Vector2(100, 272));
        var u = RoomsOwn(h, Twice(h)); var one = Assert.Single(u.NamedElsewhere); Assert.Equal((AccessOutcomeKind?)AccessOutcomeKind.NotAssessed, one.Outcome);
        Assert.DoesNotContain("NotImplemented", AccessJson.Write(u), StringComparison.Ordinal); Assert.DoesNotContain("This version of SkyWright", u.Headline + string.Join(" ", u.Covers) + AccessStanding.Page([u]), StringComparison.Ordinal); Assert.True(NotAssessedReason.IsVisible(one.Why!.Code));
        Assert.Contains(cellar.EditorId, one.Why.Sentence, StringComparison.Ordinal); Assert.False(AccessStanding.Settled(u));
    }

    /// <summary>One store and scans in which only the rooms asked for change: the hall alone, or with the owner's closed cellar. A room left out of a scan stays the reason of that scan: an answer from a wider scan is not borrowed by a
    /// narrower one, nor the other way round. An answer saved for the same rooms is used again, also after a scan of other rooms.</summary>
    [Theory]
    [InlineData("alone, both, both, alone", "alone: RoomNotScanned | both: NpcRouteNotFound | both: NpcRouteNotFound, used again | alone: RoomNotScanned, used again")]
    [InlineData("both, alone, both", "both: NpcRouteNotFound | alone: RoomNotScanned | both: NpcRouteNotFound, used again")]
    public void An_answer_for_an_owners_walk_belongs_to_the_rooms_the_scan_was_asked_for(string scans, string expected)
    {
        using var h = new Hall("Nwm" + scans.Length, float.NaN); Empty(h); h.M.Actor(h.Room, h.Person("NordRace g"), new Vector3(200, 256, 0)); var npc = h.Person("NordRace o"); AccessPossibleNpcsTests.Own(h, npc);
        var cellar = Cellar(h, door: false); h.M.Actor(cellar, npc, new Vector3(152, 136, 0)); h.AskAll(); string hall = h.Room.Cell.ToString(); IReadOnlyList<FixturePlugin> order = [h.M, h.Bar];
        using var store = new AccessSavedRunTests.StoreDir(); var said = new List<string>(); var answers = new Dictionary<bool, string>();
        foreach (bool both in scans.Split(", ").Select(x => x == "both"))
        {
            var asked = new HashSet<string>(StringComparer.Ordinal) { hall }; if (both) asked.Add(cellar.Cell.ToString());
            var run = AccessSavedRunTests.Go(h.S, h.S.Input(Cal.Test, order), order, store, i => AccessRunParts.Of(i, AccessCalibrationTests.TestPath("test-measured.json"), "engine-1", "reader-1"),
                _ => new Dictionary<string, IReadOnlySet<string>>(), judged: asked, readable: asked);
            said.Add($"{(both ? "both" : "alone")}: {Assert.Single(RoomsOwn(h, run.Result).NamedElsewhere).Why?.Code}{(run.Of(hall).Reused ? ", used again" : "")}");
            // the whole answer, not only the reason, is that of the earlier scan of the same rooms
            string answer = AccessSavedRun.Answers(run.Result); if (answers.TryGetValue(both, out var earlier)) Assert.Equal(earlier, answer); else answers[both] = answer;
        }
        Assert.Equal(expected, string.Join(" | ", said)); Assert.NotEqual(answers[false], answers[true]);
    }

    /// <summary>Where these mods change the target's state no walk was measured, and each place that speaks of the walk gives that reason.</summary>
    [Theory]
    [InlineData("headline")] [InlineData("cover sentence")] [InlineData("report")]
    public void A_target_whose_state_changed_is_the_reason_given_in_each_place(string place)
    {
        using var h = new Hall("Nwn" + place[0], float.NaN); Empty(h); h.M.Actor(h.Room, h.Person("NordRace g"), new Vector3(200, 256, 0)); var npc = h.Person("NordRace o"); AccessPossibleNpcsTests.Own(h, npc);
        var u = h.Use(); u = u with { NamedElsewhere = [Assert.Single(u.NamedElsewhere) with { Outcome = AccessOutcomeKind.StateChanged, Why = null, StartsIn = "Cellar" }] }; string chair = h.S.Name(h.Chair);
        string said = place switch { "headline" => u.Headline ?? "", "report" => AccessStanding.Page([u]), _ => AccessSentences.DoesNotCover(h.Name(npc), chair, "Cellar", true, null, [], u.NamedElsewhere[0]).Text };
        Assert.Contains($" was not measured, because these mods change when {chair} is there: they switch it off or tie it to another object.", said, StringComparison.Ordinal);
    }

    static FixtureRoom Cellar(Hall h, bool door)
    {
        var cellar = h.S.L(h.S.F.Room("Cellar")); h.S.L(h.M.Floor(cellar, 0, 0, 304, 272), "cellar floor"); var nav = NavShape.Grid(0, 0, 304, 272, 0);
        if (door) { var (there, _) = h.M.LoadDoors(cellar, new(16, 136, 0), 0, new(64, 136, 0), h.Room, new(500, 40, 0), 0, new(500, 100, 0)); nav = nav.DoorAt(new Vector2(32, 136), there.Key); }
        h.M.Navmesh(cellar, nav); return cellar;
    }

    /// <summary>The owner stands in the hall: one of its NPCs, and nothing is open.</summary>
    [Fact]
    public void An_owner_in_the_room_is_one_of_its_npcs_and_the_clearance_is_full()
    {
        using var h = new Hall("Nwc", float.NaN); Empty(h); var npc = h.Person("NordRace o"); h.M.Actor(h.Room, npc, new Vector3(200, 256, 0)); AccessPossibleNpcsTests.Own(h, npc);
        var r = Twice(h); var u = RoomsOwn(h, r);
        Assert.Equal((AccessOutcomeKind.Accessible, (int?)1), (u.Outcome.Kind, u.SpeaksFor)); Assert.Null(u.Headline); Assert.Empty(u.NamedElsewhere); Assert.True(AccessStanding.Settled(u));
        Assert.Equal("NPC uses tried 1, settled 1, not settled 0", AccessCoverage.Tried("NPC uses", AccessStanding.Outcomes([u])));
    }

    /// <summary>The owner's own task is the chair too. From a closed cellar that row is not assessed, and its reason is the one given; through a door the walk is clear, and so is the whole. A row for another
    /// action does not fill the gap: the walk is measured for this one. In no case is a row added, and the owner has one answer.</summary>
    [Theory]
    [InlineData("closed")] [InlineData("door")] [InlineData("other action")]
    public void The_owners_own_row_gives_the_answer_once_and_only_for_the_same_action(string how)
    {
        using var h = new Hall("Nwd" + "abc"[how.Length % 3], float.NaN); Empty(h); h.M.Actor(h.Room, h.Person("NordRace g"), new Vector3(200, 256, 0));
        var (npc, _) = h.S.F.Npc("Owner", h.Chair); h.Record(npc).Race.SetTo(FormKey.Factory("013746:Skyrim.esm")); h.Record(npc).Height = 1; AccessPossibleNpcsTests.Own(h, npc);
        h.M.Actor(Cellar(h, how == "door"), npc, new Vector3(152, 136, 0));
        // the row of another action is made by the scene's hook, which a run over saved results does not ask
        var all = how == "other action" ? h.Uses(u => AccessActors.IsToken(u.Use.ActorOrClass) ? u : u with { Use = u.Use with { Action = "reach" } }) : [.. Twice(h).Uses.Where(x => h.S.InFocus(x.Use.Target))];
        Assert.Equal(2, all.Count); var u = all.Single(x => AccessActors.IsToken(x.Use.ActorOrClass)); var own = all.Single(x => !AccessActors.IsToken(x.Use.ActorOrClass));
        Assert.Equal(AccessOutcomeKind.Accessible, u.Outcome.Kind); var one = Assert.Single(u.NamedElsewhere);
        switch (how)
        {
            case "door": Assert.Equal(AccessOutcomeKind.Accessible, own.Outcome.Kind); Assert.Equal(AccessOutcomeKind.Accessible, one.Outcome); Assert.Null(one.Why); Assert.Empty(one.Rooms); Assert.Null(u.Headline); Assert.True(AccessStanding.Settled(u)); break;
            case "closed":
                Assert.Equal(NotAssessedCode.NpcRouteNotFound, own.Outcome.Reason?.Code); Assert.Equal(AccessOutcomeKind.NotAssessed, one.Outcome); Assert.Equal(own.Outcome.Reason!.Sentence, one.Why?.Sentence);
                Assert.EndsWith($"{own.Outcome.Reason.Sentence}", u.Headline, StringComparison.Ordinal); Assert.False(AccessStanding.Settled(u)); break;
            default: Assert.Equal(NotAssessedCode.NpcRouteNotFound, one.Why?.Code); Assert.NotEmpty(one.Rooms); Assert.False(AccessStanding.Settled(u)); break;
        }
    }

    /// <summary>The owner is moved to another room between two scans: the saved answer is not used again, and the new start is the one said.</summary>
    [Fact]
    public void An_owner_who_starts_in_another_room_after_a_rescan_is_judged_again()
    {
        using var store = new AccessSavedRunTests.StoreDir();
        foreach (var (room, reused) in new[] { ("Cellar", false), ("Cellar", true), ("Attic", false) })
        {
            using var h = new Hall("Nwe", float.NaN, "NordRace a"); var rooms = new[] { "Cellar", "Attic" }.ToDictionary(n => n, n => RealShapes.Plain(h.S, n));
            var npc = h.Person("NordRace o"); h.M.Actor(rooms[room], npc, new Vector3(152, 136, 0)); AccessPossibleNpcsTests.Own(h, npc); h.AskAll();
            var run = AccessS2ReuseTests.Run(h.S, [h.M, h.Bar], store); Assert.Equal(reused, run.Of(h.Room.Cell.ToString()).Reused);
            Assert.StartsWith($"{rooms[room].EditorId} (", Assert.Single(RoomsOwn(h, run.Result).NamedElsewhere).StartsIn, StringComparison.Ordinal);
        }
    }

    /// <summary>The owner is placed nowhere: there is no start, and that is what is said.</summary>
    [Fact]
    public void An_owner_no_plugin_places_is_said_to_have_no_start()
    {
        using var h = new Hall("Nwf", float.NaN, "NordRace a"); Empty(h); h.M.Actor(h.Room, h.Person("NordRace g"), new Vector3(200, 256, 0)); var npc = h.Person("NordRace o"); AccessPossibleNpcsTests.Own(h, npc);
        var u = RoomsOwn(h, Twice(h)); var one = Assert.Single(u.NamedElsewhere);
        Assert.Equal((npc.ToString(), true), (one.Actor, one.Owner)); Assert.Null(one.StartsIn); Assert.Null(one.Outcome); Assert.False(AccessStanding.Settled(u)); Assert.Equal((int?)1, u.SpeaksFor);
        Assert.Equal($"The approach is clear for 1 NPC who starts in this room, and from a door of this room. {h.Name(npc)} owns {h.S.Name(h.Chair)}. The walk of {h.Name(npc)} was not checked, because no plugin of this load order places {h.Name(npc)}, so there is no start to walk from.", u.Headline);
    }
}
