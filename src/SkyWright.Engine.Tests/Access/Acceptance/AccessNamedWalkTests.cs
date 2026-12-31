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
