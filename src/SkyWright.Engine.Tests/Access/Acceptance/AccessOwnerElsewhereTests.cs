using System.Numerics;
using System.Text.RegularExpressions;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;
using SkyWright.Engine.Tests.Access.Findings;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>An object one NPC owns who starts in another room, or whom no plugin places: head room is checked for that NPC too, by the records of each setup. The owner walks nowhere here, stops nothing and takes nothing away of what was measured.
/// The guest in the hall and the default adult walk under 131 units, a body up to 1.339 times the usual height under 136, and no taller one was measured.</summary>
public class AccessOwnerElsewhereTests
{
    static string Plain(string text) => Regex.Replace(text, @" \([0-9A-Fa-f]{6}:[^)]+\)", "");
    const uint PlayerNpc = 0x7;
    static FormKey Skyrim(uint id) => new(new ModKey("Skyrim", ModType.Master), id);

    /// <summary>The hall with a guest at one end, a chair at the other and a beam across at <paramref name="beam"/>. <paramref name="own"/> gives the chair its owner.</summary>
    static AccessUseResult Judged(string name, float beam, Action<Scene, FixtureRoom, FixtureRef, FixturePlugin>? own = null, bool closed = false, float? before = null)
    {
        using var s = new Scene(name); var hall = s.BuildHall(); var chair = s.Chairs(hall, 1, 960, 960, 440)[0]; s.Focus(chair);
        var npc = s.F.Npc("Guest").Npc; AccessHeadRoomSeriesTests.Dress(s.F.Master, npc, AccessHeadRoomSeriesTests.Body("Nord woman")); s.L(s.F.Master.Actor(hall, npc, new Vector3(200, 256, 0)), "guest");
        if (before is { } low) s.L(s.F.Master.Solid(hall, new Vector3(400, 256, low), new Vector3(32, 512, 16)), "old beam");
        var bar = s.F.Plugin("Bar"); s.L(bar.Solid(hall, new Vector3(600, 256, closed ? 0 : beam), new Vector3(32, 512, closed ? 256 : 16)), "beam");
        own?.Invoke(s, hall, chair, bar);
        using var store = new AccessSavedRunTests.StoreDir();
        var u = Assert.Single(AccessS2ReuseTests.Run(s, [s.F.Master, bar], store, i => i with { Calibration = AccessHeadRoomSeriesTests.WithShippedHeadRoom() }).Result.Uses, x => s.InFocus(x.Use.Target) && AccessActors.IsToken(x.Use.ActorOrClass));
        return AccessJson.Read<AccessUseResult>(AccessJson.Write(u))!;
    }

    static void Owns(Scene s, FixtureRoom hall, FixtureRef chair, FormKey owner)
    { var cell = s.F.Master.Cell(hall); cell.Temporary.Concat(cell.Persistent).OfType<PlacedObject>().Single(o => o.FormKey == chair.Key).Owner.SetTo(owner); }

    /// <summary>Orla, a Nord with this height setting, or of a race nobody defines; in a cellar with no way out unless no plugin places her.</summary>
    static Action<Scene, FixtureRoom, FixtureRef, FixturePlugin> Orla(float height, bool placed = true, bool read = true, bool kin = false, float? now = null) => (s, hall, chair, bar) =>
    {
        var key = s.F.Npc("Orla").Npc; var n = s.F.Master.Mod.Npcs.Single(x => x.FormKey == key); n.Race.SetTo(read ? AccessNpcBody.Standard.Race!.Value : s.F.Master.NewKey()); n.Height = height;
        // a race of the fixture's own, so that a later plugin can hold this record too
        if (kin) { var m = s.F.Master.Mod; var race = new Race(s.F.Master.NewKey(), AccessFixture.Rel) { EditorID = "Kin", Height = new Mutagen.Bethesda.Plugins.Records.GenderedItem<float>(1.03f, 1.03f), Keywords = [new FormLink<IKeywordGetter>(m.Keywords.Single(k => k.EditorID == "ActorTypeNPC"))] }; m.Races.Add(race); n.Race.SetTo(race.FormKey); }
        if (placed) s.L(s.F.Master.Actor(RealShapes.Plain(s, "Cellar"), key, new Vector3(152, 136, 0)), "orla");
        Owns(s, hall, chair, key);
        if (now is { } h) { var later = (Npc)n.DeepCopy(); later.Height = h; bar.Mod.Npcs.Add(later); }
    };

    static IEnumerable<NotAssessedReason> Reasons(AccessUseResult u) => u.Outcome.AlsoWithheldBy.Select(w => w.Reason).Prepend(u.Outcome.Reason).OfType<NotAssessedReason>();
    static NotAssessedReason Over(AccessUseResult u) => Assert.Single(Reasons(u), r => NotAssessedReason.HeadRoomCodes.Contains(r.Code));

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void A_taller_owner_who_starts_elsewhere_decides_what_room_the_way_needs(bool placed)
    {
        string tag = placed ? "a" : "b"; var alone = Judged("Owa" + tag, 133); Assert.Equal((AccessOutcomeKind.Accessible, 131f), (alone.Outcome.Kind, alone.HeadRoom?.WalksUnderFrom));
        var u = Judged("Owb" + tag, 133, Orla(1.2f, placed));
        Assert.Equal((AccessOutcomeKind.NotAssessed, 136f), (u.Outcome.Kind, u.HeadRoom?.WalksUnderFrom)); Assert.Equal(NotAssessedCode.NpcHeadRoomUnmeasured, Over(u).Code);
        Assert.Matches(@"^\w*Orla, who owns \w+$", Plain(u.HeadRoom!.Body)); Assert.DoesNotContain("Not enough", Over(u).Sentence, StringComparison.Ordinal);
        // one that needs no more than the default adult is not named as what decides, and changes nothing
        var small = Judged("Owc" + tag, 133, Orla(1f, placed)); Assert.Equal((alone.Outcome.Kind, alone.HeadRoom?.WalksUnderFrom), (small.Outcome.Kind, small.HeadRoom?.WalksUnderFrom)); Assert.DoesNotContain("who owns", small.HeadRoom!.Body, StringComparison.Ordinal);
    }

    [Fact]
    public void An_owner_taller_than_every_body_measured_leaves_the_height_open_by_name()
    {
        var r = Over(Judged("Owd", 150, Orla(1.5f))); Assert.Equal(NotAssessedCode.NpcHeadRoomUnmeasured, r.Code);
        Assert.Matches(@"The head room that \w*Orla, who owns \w+,? would need is not known, because no walk was measured in the game for a body that tall: the tallest measured was 1\.\d+ times the usual height, and this one is 1\.\d+ times\. So whether such an NPC walks under ", Plain(r.Sentence));
    }

    /// <summary>The clause that the height is enough for the default adult stands only at or over what that adult needs, 131 units; the rest of the words is the faction's own.</summary>
    [Theory]
    [InlineData(131f, true)] [InlineData(130f, false)]
    public void An_owner_whose_height_was_not_read_is_named_with_the_reason(float beam, bool enough)
    {
        var r = Over(Judged("Owe" + (enough ? "a" : "b"), beam, Orla(1f, read: false))); Assert.Equal(NotAssessedCode.NpcHeightUnread, r.Code);
        string who = Plain(r.Parts["holder"]), text = Plain(r.Sentence); Assert.EndsWith("Orla", who, StringComparison.Ordinal);
        Assert.Matches($@" belongs to {who}, and {(enough ? "that is enough room for any playable adult of default height, but " : "")}SkyWright couldn't read the height of {who}: No plugin of this load order defines the race ", text);
        Assert.Matches($@"\. Whether {who} can get under \w+ if {who} comes to use \w+ depends on how tall {who} is; nothing is said here for an NPC that runs there\.$", text);
        Assert.False(r.Parts.ContainsKey("actor")); Assert.False(r.Parts.ContainsKey(NotAssessedReason.OwnerPart));
    }

    [Fact]
    public void One_owner_and_a_faction_are_said_in_the_same_words_where_they_say_the_same()
    {
        (string, string)[] at = [("object", "Beam"), ("mod", "B.esp"), ("height", "133"), ("target", "Chair"), ("chosen", "OnlyHeadRoom"), ("members", NotAssessedReason.EnoughForAdults + "SkyWright couldn't read the height of X: why")];
        var one = NotAssessedReason.Of(NotAssessedCode.NpcHeightUnread, [.. at, ("holder", "Who")]); var faction = NotAssessedReason.Of(NotAssessedCode.NpcHeightUnread, [.. at, ("actor", "Who")]);
        Assert.Equal(faction.Established, one.Established); const string pace = "; nothing is said here for an NPC that runs there."; Assert.EndsWith(pace, one.StillOpen, StringComparison.Ordinal); Assert.EndsWith(pace, faction.StillOpen, StringComparison.Ordinal);
        var both = NotAssessedReason.Of(NotAssessedCode.NpcHeightUnread, [.. at, ("actor", "Guest"), ("holder", "Who")]);
        Assert.Contains("The height of Guest could not be read from the load order. Chair belongs to Who, and that is enough room", both.Sentence, StringComparison.Ordinal);
        Assert.EndsWith("Whether Guest, walking there, can get under Beam depends on how tall Guest is, and the same goes for Who if Who comes to use Chair" + pace, both.Sentence, StringComparison.Ordinal);
    }

    /// <summary>An owner who asks for more room than was shown walks nowhere here: the way is nobody's by name, and what the owner's height leaves open is said with an "if". The NPCs of the use keep the way as theirs.</summary>
    [Fact]
    public void What_an_owner_leaves_open_is_said_apart_from_the_way()
    {
        const string low = "The lowest part of Beam from Bar.esp over an NPC's width is ", pace = "; nothing is said here for an NPC that runs there.", needs = " depends on how much head room the game's NPCs need";
        NotAssessedReason Of(params (string, string)[] who) => NotAssessedReason.Of(NotAssessedCode.NpcHeadRoomUnmeasured, [("object", "Beam"), ("mod", "Bar.esp"), ("height", "133"), ("target", "Chair"), ("chosen", "OnlyHeadRoom"), .. who]);
        const string belongs = low + "133 units above the navmesh on the way to Chair. Chair belongs to Orla. ";
        Assert.Equal(belongs + "Whether Orla can get under Beam if Orla comes to use Chair" + needs + pace, Of(("holder", "Orla")).Sentence);
        Assert.Equal(belongs + "Whether Guest, walking there, can get under Beam" + needs + ", and the same goes for Orla if Orla comes to use Chair" + pace, Of(("actor", "Guest"), ("holder", "Orla")).Sentence);
        // an NPC of the use, or a named one whose walk is judged, keeps the way as its own
        Assert.Equal(low + "133 units above the navmesh on Guest's way to Chair. Whether an NPC walking there gets under it depends on how much head room the game's NPCs need" + pace,
            Of(("actor", "Guest")).Sentence);
        // where the owner's need is known, the row says what it says for any NPC, and the owner is named in the saved basis alone
        Assert.Matches(@"133 units above the navmesh on an NPC's way to \w+\. Whether an NPC walking there gets under it depends", Plain(Over(Judged("Owl", 133, Orla(1.2f))).Sentence));
    }

    /// <summary>The line beside the result denies the owner's walk alone where the owner's height is in the head room asked for, and does not claim that height where it was not read.</summary>
    [Theory]
    [InlineData(true, true, "The walk of Orla from there was not followed, so this result says nothing about that walk; the head room it asks for takes the height of Orla into account.")]
    [InlineData(true, false, "The walk of Orla from there was not followed, so this result says nothing about that walk.")]
    [InlineData(false, true, "This result says nothing about a walk of Orla; the head room it asks for takes the height of Orla into account.")]
    public void The_line_about_the_owner_denies_the_walk_and_not_the_height(bool placed, bool read, string end)
    {
        string tag = "Own" + (placed ? "a" : "b") + (read ? "r" : "u"); var u = Judged(tag, read ? 133 : 131, Orla(read ? 1.2f : 1f, placed, read)); Assert.Equal(AccessOutcomeKind.NotAssessed, u.Outcome.Kind);
        Assert.EndsWith(end, Assert.Single(u.Covers.Select(c => Plain(c).Replace(tag, "", StringComparison.Ordinal)), c => c.StartsWith("Orla owns Chair", StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    /// <summary>A beam that stopped the guest's body in the lab stops the guest, whatever the owner needs.</summary>
    [Fact]
    public void A_stop_measured_for_the_rooms_own_NPC_stands_beside_any_owner()
    {
        var alone = Judged("Owf", 128); Assert.Equal(AccessOutcomeKind.Lost, alone.Outcome.Kind);
        var tall = Judged("Owg", 128, Orla(1.2f)); Assert.Equal((alone.Outcome.Kind, alone.Outcome.Step), (tall.Outcome.Kind, tall.Outcome.Step)); Assert.Empty(tall.Notes);
        var unread = Judged("Owh", 128, Orla(1f, read: false)); Assert.Equal((alone.Outcome.Kind, alone.Outcome.Step), (unread.Outcome.Kind, unread.Outcome.Step)); Assert.Null(unread.HeadRoom);
        Assert.Matches(@"^\w+ belongs to \w*Orla, and SkyWright couldn't read the height of \w*Orla: No plugin of this load order defines the race ", Plain(Assert.Single(unread.Notes)));
    }

    /// <summary>The selected plugin closes the way and makes the owner taller. Before it, the way under the old beam at 133 units was clear for everybody it was asked for then: the taller owner of now is not asked about there.</summary>
    [Fact]
    public void An_owner_the_selected_plugin_makes_taller_does_not_hide_that_the_way_was_clear_before()
    {
        var same = Judged("Owi", 0, Orla(1f, kin: true), closed: true, before: 133); Assert.Equal(AccessOutcomeKind.Lost, same.Outcome.Kind);
        var taller = Judged("Owj", 0, Orla(1f, kin: true, now: 1.2f), closed: true, before: 133); Assert.Equal((same.Outcome.Kind, same.Outcome.Step), (taller.Outcome.Kind, taller.Outcome.Step));
        // the control: an owner who was that tall before too leaves it open
        Assert.NotEqual(AccessOutcomeKind.Lost, Judged("Owk", 0, Orla(1.2f, kin: true), closed: true, before: 133).Outcome.Kind);
    }

    static Action<Scene, FixtureRoom, FixtureRef, FixturePlugin> Player(Func<Scene, FormKey> key, float height) => (s, hall, chair, _) =>
    { s.F.Master.Mod.Npcs.Add(new Npc(key(s), AccessFixture.Rel) { EditorID = "Player", Height = height, Race = new FormLink<IRaceGetter>(AccessNpcBody.Standard.Race!.Value), Configuration = new NpcConfiguration() }); Owns(s, hall, chair, key(s)); };

    /// <summary>The player's record owns the chair. Whatever height it has, the way is asked for the default adult; the ownership is said, no walk is missing, and head room is spoken of only where it held the result open.</summary>
    [Theory]
    [InlineData(1f)] [InlineData(1.3f)]
    public void The_player_owns_a_thing_and_is_given_no_body_and_no_walk(float height)
    {
        string tag = height > 1 ? "b" : "a"; var clear = Judged("Owp" + tag, 133, Player(_ => Skyrim(PlayerNpc), height));
        Assert.Equal((AccessOutcomeKind.Accessible, 131f), (clear.Outcome.Kind, clear.HeadRoom?.WalksUnderFrom)); Assert.DoesNotContain("Player", clear.HeadRoom!.Body, StringComparison.Ordinal);
        Assert.Matches(@"^The player owns \w+\. This check judges NPCs only\.$", Plain(Assert.Single(clear.Covers, c => c.Contains("layer", StringComparison.Ordinal))));
        Assert.Null(clear.Headline); Assert.True(AccessStanding.Settled(clear)); Assert.Equal((Skyrim(PlayerNpc).ToString(), true), (Assert.Single(clear.NamedElsewhere).Actor, clear.NamedElsewhere[0].Owner));
        // as the app reads it, and as an earlier warning about it is checked again: clear, with no limit
        var read = AccessJoinFile.Read(AccessJoinFile.Write(AccessNamedWalkCase.Saved(AccessNamedWalkCase.Of(clear)))).Saved!.Join; Assert.Empty(read.ClearInRoom!); Assert.Equal((1, "The approach was measured clear for 1 NPC interaction; the player check did not run."), (read.KeepsAccess.Count, read.Words!.KeepAccess));
        var lost = ResultBuilder.Npcs().Lost(clear.Use, new ResultBuilder.Rep([ResultBuilder.Ref("000B01", "Wall.esp")])).Build(); lost = lost with { Uses = [.. lost.Uses.Select(x => x with { Cell = clear.Cell })] };
        var again = AccessJoinStep.Recheck(AccessJoinFile.Write(AccessNamedWalkCase.Saved(lost)), AccessNamedWalkCase.File(AccessNamedWalkCase.Of(clear)), AccessNamedWalkCase.NoPlayer, names: AccessNamedWalkCase.Names).Saved!.Recheck;
        Assert.Equal(AccessMemberState.ClearAgain, Assert.Single(again.Members).State); Assert.DoesNotContain("layer", again.Members[0].Words, StringComparison.Ordinal); Assert.DoesNotContain("inside its room only", Assert.Single(again.Warnings).Words, StringComparison.Ordinal);
        var low = Judged("Owq" + tag, 130, Player(_ => Skyrim(PlayerNpc), height)); Assert.Equal(NotAssessedCode.NpcHeadRoomUnmeasured, Over(low).Code);
        Assert.Matches(@"^The player owns \w+\. This check judges NPCs only; head room was checked for the tallest playable adult of default height\.$", Plain(Assert.Single(low.Covers, c => c.Contains("layer", StringComparison.Ordinal))));
    }

    [Fact]
    public void The_same_number_in_another_plugin_is_an_NPC_like_any_other()
    {
        var u = Judged("Owr", 133, Player(s => new FormKey(s.F.Master.Mod.ModKey, PlayerNpc), 1.2f));
        Assert.Equal((AccessOutcomeKind.NotAssessed, 136f), (u.Outcome.Kind, u.HeadRoom?.WalksUnderFrom)); Assert.DoesNotContain(u.Covers, c => c.StartsWith("The player owns", StringComparison.Ordinal));
    }
}
