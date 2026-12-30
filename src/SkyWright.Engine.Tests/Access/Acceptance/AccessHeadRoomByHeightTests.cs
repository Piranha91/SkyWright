using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>A use is judged for the taller of the tallest playable adult's default height and its tallest NPC; what a measured body showed is carried to others by height, and said to be inferred.</summary>
public class AccessHeadRoomByHeightTests
{
    static readonly AccessCalibration Shipped = AccessCalibration.ReadFile(Contracts.AccessCalibrationTests.ShippedPath);
    static readonly FormKey HighElf = FormKey.Factory("013743:Skyrim.esm"), Other = FormKey.Factory("000901:Races.esp");
    static AccessPlayableHeights Heights(float least = 0.95f, float greatest = 1.08f) => new(new(Other, "SmallRace", AccessNpcSex.Female, least, "Races.esp"), new(HighElf, "HighElfRace", AccessNpcSex.Male, greatest, "Skyrim.esm"), null);
    static AccessUseActor Actor(string name, float race, float own = 1, float placed = 1, AccessNpcBodyKind body = AccessNpcBodyKind.Adult) =>
        new(FormKey.Factory("000801:A.esp"), name, race, own, placed, AccessActorTie.Named) { Race = Other, RaceName = "SmallRace", Sex = AccessNpcSex.Male, Body = body };
    static AccessUseActor Nord => new(FormKey.Factory("000802:A.esp"), "Nord", 1.03f, 1, 1, AccessActorTie.Named) { Race = AccessNpcBody.Standard.Race, RaceName = "NordRace", Sex = AccessNpcSex.Male };
    static AccessHeadRoomScope Judge(AccessPlayableHeights heights, params AccessUseActor[] actors) => AccessNpcBody.HeadRoomSpeaksFor(Shipped, actors, heights);
    static (float?, float?, NotAssessedCode?) Ends(AccessHeadRoomScope s) => (s.Band.Band.Strict, s.Band.Band.Generous, s.Code);
    static string Open(AccessHeadRoomScope s) => string.Join(", ", s.OpenFor.Select(o => o.Name));

    [Fact]
    public void The_taller_of_the_default_adult_and_the_uses_own_NPC_decides()
    {
        const string adult = "an NPC as tall as the tallest playable adult (HighElfRace from Skyrim.esm)";
        // nobody tied: the default adult, measured on that very body; it stops no one
        var nobody = Judge(Heights()); Assert.Equal((136f, null, null), Ends(nobody)); Assert.Equal((adult, 1.08f, 136f, true), (nobody.Basis!.Body, nobody.Basis.Scale, nobody.Basis.WalksUnderFrom, nobody.Basis.BodyMeasured));
        // a shorter NPC changes nothing, though 131 u is enough for this one; a taller one is judged itself, by inference, and is stopped at no height
        Assert.Equal((136f, 128f, null), Ends(Judge(Heights(), Nord))); Assert.Equal((131f, 128f, null), Ends(Judge(Heights(greatest: 1.03f) with { Greatest = new(AccessNpcBody.Standard.Race!.Value, "NordRace", AccessNpcSex.Male, 1.03f, "Skyrim.esm") }, Nord)));
        var tall = Judge(Heights(), Actor("Big", 1f, own: 1.2f)); Assert.Equal((136f, null, null), Ends(tall)); Assert.Equal(("Big", false), (tall.Basis!.Body, tall.Basis.BodyMeasured)); Assert.Contains("1.3", tall.Basis.InferredFrom, StringComparison.Ordinal);
        // a child is no taller than it is
        Assert.Equal((136f, null, null), Ends(Judge(Heights(), Actor("Child", 0.8f, body: AccessNpcBodyKind.Child))));
        // taller than any measured body
        var over = Judge(Heights(), Actor("Giant", 1f, own: 1.4f), Nord); Assert.Equal((null, null, NotAssessedCode.NpcHeadRoomUnmeasured), Ends(over)); Assert.Equal("Giant", Open(over));
        // a tallest adult no trial speaks for leaves the pass open and not what stopped the use's own NPC
        Assert.Equal((null, null, NotAssessedCode.NpcHeadRoomUnmeasured), Ends(Judge(Heights(greatest: 1.5f)))); Assert.Equal((null, 128f, null), Ends(Judge(Heights(greatest: 1.5f), Nord)));
    }

    [Fact]
    public void A_shorter_NPC_never_asks_for_more_room_than_a_taller_one()
    {
        var nords = Heights(greatest: 1.03f) with { Greatest = new(AccessNpcBody.Standard.Race!.Value, "NordRace", AccessNpcSex.Male, 1.03f, "Skyrim.esm") };
        // measured itself at 0.927 with a pass at 136 u only: 131 u, which a taller body walked under, is enough; what stopped it still does
        var small = Nord with { OwnHeight = 0.9f };
        Assert.Contains(Shipped.Entry(AccessBehaviours.NpcHeadRoom).AppliesTo!.Actors, m => m.Matches(small.Walking!));
        Assert.Equal((131f, 128f, null), Ends(Judge(nords, small)));
        float? last = 0;
        foreach (float scale in new[] { 0.5f, 0.9f, 0.927f, 1f, 1.03f, 1.0304f, 1.08f, 1.2f, 1.339f }) { var now = Ends(Judge(Heights(greatest: 0.95f), Actor("One", scale))).Item1; Assert.True(now >= last, $"{scale}: {now} after {last}"); last = now; }
    }

    [Fact]
    public void A_height_that_was_not_read_is_neither_no_NPC_nor_a_short_one()
    {
        var unread = Actor("Visitor", 1f) with { RaceHeight = null, OwnHeight = null, NotReadWhy = "The list was not read." };
        var s = Judge(Heights(), Nord, unread); Assert.Equal((null, null, NotAssessedCode.NpcHeightUnread), Ends(s)); Assert.Equal("Visitor", Open(s));
        // no default height: a reason of its own, and what stopped the use's own NPC still does
        var none = AccessPlayableHeights.Of([]);
        Assert.Equal((null, null, NotAssessedCode.NpcDefaultHeightMissing), Ends(Judge(none))); Assert.Equal((null, 128f, null), Ends(Judge(none, Nord)));
        // a view that reads no races is judged as before, by the measured bodies alone
        Assert.Equal((131f, 128f, null), Ends(AccessNpcBody.HeadRoomSpeaksFor(Shipped, [Nord])));
    }

    [Fact]
    public void A_scale_is_an_end_of_a_range_only_within_float_error()
    {
        var by = Shipped.HeadRoomByHeight!; float From(float scale) => Shipped.WalksUnderFrom(scale, AccessPace.Walk)!.Value.Underside;
        Assert.True(by.InStopRange(1.03f * 0.9f)); Assert.False(by.InStopRange(1.03f * 0.8997f)); Assert.True(by.InStopRange(1.03f * 1.3f)); Assert.False(by.InStopRange(1.34f));
        Assert.Equal((131f, 136f, 136f), (From(1.03f), From(1.03f * 1.0004f), From(1.03f * 1.3f))); Assert.Null(Shipped.WalksUnderFrom(1.34f, AccessPace.Walk));
        // the matcher takes a race height of 1.030005 for the measured 1.03: it is taller than the body that walked under 131 u, by more than float error
        var nords = Heights(greatest: 1f); var near = Nord with { RaceHeight = 1.030005f };
        Assert.Contains(Shipped.Entry(AccessBehaviours.NpcHeadRoom).AppliesTo!.Actors, m => m.Matches(near.Walking!));
        Assert.Equal((131f, 128f, null), Ends(Judge(nords, Nord))); Assert.Equal((136f, null, null), Ends(Judge(nords, near)));
        // and 0.899995 of the height for the measured 0.9: shorter than the body that was stopped under 128 u
        var small = Nord with { OwnHeight = 0.899995f }; Assert.Contains(Shipped.Entry(AccessBehaviours.NpcHeadRoom).AppliesTo!.Actors, m => m.Matches(small.Walking!));
        Assert.Equal((131f, null, null), Ends(Judge(nords, small))); Assert.Equal((131f, 128f, null), Ends(Judge(nords, Nord with { OwnHeight = 0.9f })));
        // the measured row is as it was
        Assert.Equal((128f, 136f), (Shipped.Entry(AccessBehaviours.NpcHeadRoom).Band.Generous, Shipped.Entry(AccessBehaviours.NpcHeadRoom).Band.Strict));
    }

    /// <summary>Without them the check would judge by the measured bodies alone and not say so.</summary>
    [Fact]
    public void A_shipped_file_that_states_no_inferences_is_refused()
    {
        var doc = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Contracts.AccessCalibrationTests.ShippedPath))!.AsObject(); Assert.True(doc.Remove("inferences"));
        var refused = Assert.Throws<AccessCalibrationException>(() => AccessCalibration.Parse(System.Text.Encoding.UTF8.GetBytes(doc.ToJsonString()), "copy.json"));
        Assert.Contains("it does not list what is inferred by height", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_default_heights_are_those_of_the_winning_playable_adult_races()
    {
        static (FormKey, string?, string, bool, bool, bool, float, float) R(string id, bool playable, bool child, float male, float female, bool deleted = false) => (FormKey.Factory($"0009{id}:R.esp"), "Race" + id, "R.esp", playable, child, deleted, male, female);
        var h = AccessPlayableHeights.Of([R("01", true, false, 1f, 1.1f), R("02", true, true, 1.5f, 0.5f), R("03", false, false, 3f, 3f), R("04", true, false, 0.9f, 1f), R("05", true, false, 2f, 2f, deleted: true)])!;
        Assert.Equal(("Race04", 0.9f, "Race01", AccessNpcSex.Female, 1.1f), (h.Least!.RaceName, h.Least.Height, h.Greatest!.RaceName, h.Greatest.Sex, h.Greatest.Height));
        foreach (float bad in new[] { 0f, float.NaN, -1f }) Assert.Equal((null, "the default height of the playable race Race02 from R.esp could not be read"), (AccessPlayableHeights.Of([R("01", true, false, 1f, 1f), R("02", true, false, bad, 1f)])!.Greatest, AccessPlayableHeights.Of([R("01", true, false, 1f, 1f), R("02", true, false, bad, 1f)])!.Unread));
        Assert.Equal((null, "the load order has no playable adult race"), (AccessPlayableHeights.Of([R("03", false, false, 1f, 1f)]).Greatest, AccessPlayableHeights.Of([R("03", false, false, 1f, 1f)]).Unread));
    }

    /// <summary>Going up under a beam, the room over the higher end counts too, and its height is said from there.</summary>
    [Theory]
    [InlineData(140f, 8f, true)] [InlineData(145f, 8f, false)] [InlineData(140f, 0f, false)] [InlineData(140f, 3f, false)]
    public void A_way_up_needs_its_room_from_the_higher_end(float beam, float rise, bool stopped)
    {
        using var s = new Scene("Hup"); var hall = s.BuildHall(); var bar = s.F.Plugin("Bar"); s.L(bar.Solid(hall, new Vector3(600, 256, beam), new Vector3(4, 512, 16)), "beam");
        var view = s.Input(Cal.Test, [s.F.Master, bar]).Scenes!.Build(AccessArms.Combined, []).View!;
        var g = new AccessNpcGround(view.Scene(hall.Cell.ToString())!, Shipped, new AccessNpcWalker(new AccessBand(null, false, 136f, true)));
        foreach (var (a, b) in new[] { (new Vector3(592, 256, 0), new Vector3(608, 256, rise)), (new Vector3(608, 256, rise), new Vector3(592, 256, 0)) })
        {
            Assert.Equal(stopped, g.RunsAlong(a, b, AccessPass.Strict).Any(r => r.Stops));
            Assert.Equal(stopped ? [beam - rise] : [], g.HeadRoomOn(a, b, null).Select(o => o.Height).Distinct());
        }
    }

    /// <summary>A room no NPC is tied to, with a beam 137 u up, scanned, scanned again, and scanned with one race changed in the plugin it already came from, or won by another plugin already there: the same plugins and the
    /// same selection throughout, so nothing but the race can have the room checked again. It is used again only where no default height, and no plugin one comes from, changed. A walk under the beam to this
    /// entry on the navmesh establishes clearance through the sweep. The saved use still says from what height it was judged.</summary>
    [Theory]
    [InlineData("a race no adult NPC is judged by", 3f, 3f, false, true, "SweepIntoSeat 136")]
    [InlineData("the plugin of the same heights", 1.08f, 0.95f, true, false, "SweepIntoSeat 136")]
    [InlineData("the greatest", 1.5f, 0.95f, true, false, "NpcHeadRoomUnmeasured none")]
    [InlineData("the guest's own height", 1.08f, 0.95f, true, false, "NpcHeadRoomUnmeasured none")]
    [InlineData("the guest's height, a little too much", 1.08f, 0.95f, true, false, "NpcHeadRoomUnmeasured none")]
    [InlineData("the least alone", 1.08f, 0.8f, true, false, "SweepIntoSeat 136")]
    [InlineData("a height that is none", 0f, 0.95f, true, false, "NpcDefaultHeightMissing none")]
    [InlineData("the tallest no longer playable", 1.08f, 0.95f, false, false, "SweepIntoSeat 131")]
    [InlineData("the only race no longer playable", 1.08f, 0.95f, false, false, "NpcDefaultHeightMissing none")]
    public void A_saved_room_is_used_again_only_where_no_default_height_changed(string what, float male, float female, bool playable, bool reused, string then)
    {
        using var s = new Scene("Hbh" + what.Length); using var store = new AccessSavedRunTests.StoreDir();
        var hall = s.BuildHall(); var chair = s.Chairs(hall, 1, 960, 960, 440)[0]; s.Focus(chair);
        static Race Made(FormKey k, float male, float female, bool playable) => new(k, AccessFixture.Rel)
            { EditorID = "Race" + k.ID, Height = new Mutagen.Bethesda.Plugins.Records.GenderedItem<float>(male, female), Flags = playable ? Race.Flag.Playable : 0 };
        FormKey tall = s.F.Master.NewKey(), nord = s.F.Master.NewKey(), creature = s.F.Master.NewKey(); var races = s.F.Master.Mod.Races;
        races.Add(Made(tall, 1.08f, 0.95f, true)); races.Add(Made(nord, 1.03f, 1.03f, what != "the only race no longer playable")); races.Add(Made(creature, 2f, 2f, false));
        var bar = s.F.Plugin("Bar"); s.L(bar.Solid(hall, new Vector3(600, 256, 137), new Vector3(32, 512, 16)), "beam");
        FixturePlugin edit = s.F.Plugin("Edit"), later = s.F.Plugin("Later"); s.NotSelected.Add(edit); s.NotSelected.Add(later);
        edit.Mod.Races.Add(Made(tall, 1.08f, 0.95f, true)); edit.Mod.Races.Add(Made(creature, 2f, 2f, false));
        FixturePlugin[] order = [s.F.Master, bar, edit, later];
        bool guest = what.StartsWith("the guest", StringComparison.Ordinal), little = what.EndsWith("too much", StringComparison.Ordinal); var npc = s.F.Npc("Guest").Npc; string who = $"an NPC as tall as the tallest playable adult (Race{tall.ID} from {edit.FileName})", scale = "1.5";
        if (guest)
        {
            AccessHeadRoomSeriesTests.Dress(s.F.Master, npc, AccessHeadRoomSeriesTests.Body("Nord man")); s.L(s.F.Master.Actor(hall, npc, new Vector3(200, 256, 0)), "guest");
            who = "Guest"; scale = little ? "1.3394" : "1.442";   // 1.03 by race, 1.3004 or 1.4 of its own
        }
        (AccessRoomReuse Room, string Said) Scan()
        {
            var run = AccessSavedRunTests.Go(s, s.Input(Cal.Test, order) with { Calibration = Shipped }, order, store, i => AccessRunParts.Of(i, Contracts.AccessCalibrationTests.ShippedPath, "engine-1", "reader-1"), _ => null);
            var u = Assert.Single(run.Result.Uses, x => s.InFocus(x.Use.Target) && AccessActors.IsToken(x.Use.ActorOrClass));
            if (u.Outcome.Kind == AccessOutcomeKind.Accessible)
            {
                Assert.Equal(AccessStep.SweepIntoSeat, u.Outcome.Step);
                Assert.Null(u.Outcome.Reason);
                Assert.NotEmpty(u.ReachedFrom);
                return (run.Of(hall.Cell.ToString()), $"{u.Outcome.Step} {u.HeadRoom?.WalksUnderFrom.ToString("0", System.Globalization.CultureInfo.InvariantCulture) ?? "none"}");
            }
            Assert.Equal(AccessOutcomeKind.NotAssessed, u.Outcome.Kind);
            var r = Assert.IsType<NotAssessedReason>(u.Outcome.Reason);
            string why = male > 0 ? "the load order has no playable adult race" : $"the default height of the playable race Race{tall.ID} from {edit.FileName} could not be read";
            if (r.Code == NotAssessedCode.NpcDefaultHeightMissing) Assert.EndsWith($"How tall an adult NPC may be is not known, because {why}. Whether NPCs walk under {r.Parts["object"]} depends on that height.", r.Sentence, StringComparison.Ordinal);
            // whose height it is, that height and the tallest one measured are said, and stay said when the answer is saved
            if (r.Code == NotAssessedCode.NpcHeadRoomUnmeasured)
            {
                string said = $" The head room that {r.Parts["actor"]} would need is not known, because no walk was measured in the game for a body that tall: the tallest measured was 1.339 times the usual height, and this one is {scale} times. So whether such an NPC walks under {r.Parts["object"]} is open.";
                Assert.EndsWith($" on the way to {r.Parts["target"]}." + said, r.Sentence, StringComparison.Ordinal);
                Assert.Equal(r.Sentence, Assert.Single(AccessJson.Read<AccessCheckResult>(AccessJson.Write(run.Result)).Uses, x => x.Use == u.Use).Outcome.Reason!.Sentence);
                Assert.Contains(who, r.Parts["actor"], StringComparison.Ordinal);
                // the same through the saved join, where the names stand in place of the keys
                var made = AccessJoinStep.Make(new(AccessCheckKind.NpcAccess, AccessProgramState.Ran, AccessArms.Combined, "inputs-1") { ResultText = AccessJson.Write(run.Result) },
                                               new(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, "", "") { Why = "It was not planned in this run." }, [], AccessNames.None);
                string Told(AccessJoinSaved j) => Assert.Single(j.Join.NotSettledGroups, g => g.Uses.Contains(AccessIdentity.Use(u.Use))).Words.Text;
                string told = Told(AccessJoinFile.Read(AccessJoinFile.Write(made)).Saved!); Assert.Equal(Told(made), told);
                Assert.Contains($" would need is not known, because no walk was measured in the game for a body that tall: the tallest measured was 1.339 times the usual height, and this one is {scale} times. So whether such an NPC walks under ", told, StringComparison.Ordinal);
                Assert.DoesNotMatch("[0-9A-F]{6}:|NpcHeadRoom|npc\\.", told);
            }
            return (run.Of(hall.Cell.ToString()), $"{r.Code} {u.HeadRoom?.WalksUnderFrom.ToString("0", System.Globalization.CultureInfo.InvariantCulture) ?? "none"}");
        }
        Scan(); var again = Scan(); Assert.True(again.Room.Reused, "nothing changed: the saved room is used");
        var into = what == "the plugin of the same heights" ? later : edit; var key = reused ? creature : tall;
        if (guest) { s.F.Master.Mod.Npcs.Single(n => n.FormKey == npc).Height = little ? 1.3004f : 1.4f; s.Order.Rewrite(s.F.Master); }
        else { into.Mod.Races.Remove(key); into.Mod.Races.Add(Made(key, male, female, playable)); s.Order.Rewrite(into); }
        var after = Scan(); Assert.True(after.Room.Reused == reused, $"{what} changed: the saved room was {(after.Room.Reused ? "" : "not ")}used: {after.Room.Why}");
        Assert.Equal(("SweepIntoSeat 136", then), (again.Said, after.Said));
    }

    /// <summary>Head room is judged for a person: an interaction only creatures make carries no body it was judged by, in the result or in what is saved of it, and one of the same room that people make does.</summary>
    [Fact]
    public void An_interaction_only_creatures_make_carries_no_head_room()
    {
        using var s = new Scene("Hbc");
        var hall = s.BuildHall(); var people = s.Chairs(hall, 1, 960, 960, 440)[0]; var wolfs = s.Chairs(hall, 1, 800, 800, 440)[0];
        s.PlayableHeights = Heights();
        s.UseHook = u => u.Use.Target == wolfs.Key.ToString() && AccessActors.IsToken(u.Use.ActorOrClass) ? u with { Actors = [], CreaturesNotJudged = 1 } : u;
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master]) with { Calibration = Shipped });
        AccessUseResult Of(FixtureRef chair) => Assert.Single(r.Uses, x => x.Use.Target == chair.Key.ToString() && AccessActors.IsToken(x.Use.ActorOrClass));
        Assert.Equal(1.08f, Of(people).HeadRoom?.Scale); Assert.Contains("\"headRoom\"", AccessJson.Write(Of(people)), StringComparison.Ordinal);
        Assert.Equal(NotAssessedCode.NpcOnlyCreatures, Of(wolfs).Outcome.Reason?.Code);
        Assert.Null(Of(wolfs).HeadRoom); Assert.DoesNotContain("\"headRoom\"", AccessJson.Write(Of(wolfs)), StringComparison.Ordinal);
    }
}
