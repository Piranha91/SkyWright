using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>The head-room series in a room: a beam across the only way, on the shipped file's ends, for one NPC or two of different
/// bodies, measured fresh and read again from the saved results.</summary>
public class AccessHeadRoomSeriesTests
{
    static (float Race, uint Form, string Kin, AccessNpcSex Sex) Body(string who) => who switch
    {
        "Nord man" => (1.03f, 0x013746, "NordRace", AccessNpcSex.Male), "Nord woman" => (1.03f, 0x013746, "NordRace", AccessNpcSex.Female),
        "Breton woman" => (0.95f, 0x013741, "BretonRace", AccessNpcSex.Female), "Wood Elf man" => (0.98f, 0x013749, "WoodElfRace", AccessNpcSex.Male),
        "Orc man" => (1.045f, 0x013747, "OrcRace", AccessNpcSex.Male), _ => throw new ArgumentException(who),
    };

    /// <summary>The test file's rows, all settled, beside the shipped file's own head-room row, each file read under its own rules: nothing but the
    /// head room can hold the use open. A test file may not state a shipped row (the lab's rule binds shipped rows alone), so the two are joined after reading.</summary>
    static AccessCalibration WithShippedHeadRoom()
    {
        var shipped = AccessCalibration.ReadFile(Contracts.AccessCalibrationTests.ShippedPath);
        var test = AccessCalibration.ReadFile(Contracts.AccessCalibrationTests.TestPath(), allowTest: true);
        var rows = new Dictionary<string, AccessCalibrationEntry>(test.Entries, StringComparer.Ordinal) { [AccessBehaviours.NpcHeadRoom] = shipped.Entry(AccessBehaviours.NpcHeadRoom) };
        var make = typeof(AccessCalibration).GetConstructors(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Single(c => c.GetParameters().Length == 3);
        return (AccessCalibration)make.Invoke([test.Sha256 + shipped.Sha256, "test", rows]);
    }

    /// <summary>Writes the race record, and the NPC's race, sex and own height, as the plugins hold them: the check reads the body from there.</summary>
    static void Dress(FixturePlugin plugin, FormKey npc, (float Height, uint Form, string Kin, AccessNpcSex Sex) body)
    {
        var mod = plugin.Mod; var people = mod.Keywords.FirstOrDefault(k => k.EditorID == "ActorTypeNPC");
        if (people is null) mod.Keywords.Add(people = new Keyword(plugin.NewKey(), AccessFixture.Rel) { EditorID = "ActorTypeNPC" });
        var key = FormKey.Factory($"{body.Form:X6}:Skyrim.esm");
        mod.Races.Add(new Race(key, AccessFixture.Rel) { EditorID = body.Kin, Height = new Mutagen.Bethesda.Plugins.Records.GenderedItem<float>(body.Height, body.Height), Keywords = [new FormLink<IKeywordGetter>(people)] });
        var r = mod.Npcs.Single(n => n.FormKey == npc); r.Race.SetTo(key); r.Height = 1f;
        if (body.Sex == AccessNpcSex.Female) r.Configuration.Flags |= NpcConfiguration.Flag.Female;
    }

    [Theory]
    [InlineData(128, "Lost", "Nord woman")] [InlineData(130, "head room", "Nord woman")] [InlineData(131, "Accessible", "Nord woman")]
    [InlineData(130, "head room", "Nord man")] [InlineData(131, "Accessible", "Nord man")]
    [InlineData(128, "Lost", "Wood Elf man")] [InlineData(131, "head room", "Wood Elf man")] [InlineData(135, "head room", "Wood Elf man")] [InlineData(136, "Accessible", "Wood Elf man")]
    [InlineData(100, "head room", "Breton woman")] [InlineData(135, "head room", "Breton woman")] [InlineData(136, "Accessible", "Breton woman")]
    [InlineData(128, "head room", "Nord woman", "Breton woman")] [InlineData(128, "head room", "Breton woman", "Nord woman")]
    [InlineData(131, "head room", "Nord woman", "Breton woman")] [InlineData(131, "head room", "Breton woman", "Nord woman")]
    [InlineData(136, "Accessible", "Nord woman", "Breton woman")] [InlineData(136, "Accessible", "Breton woman", "Nord woman")]
    [InlineData(131, "head room", "Nord man", "Wood Elf man")] [InlineData(131, "head room", "Wood Elf man", "Nord man")]
    [InlineData(200, "head room", "Orc man")] [InlineData(200, "head room", "Nord woman", "Orc man")]
    public void A_beam_is_judged_by_the_ends_that_hold_for_every_NPC_of_the_use(float underside, string want, string first, string? second = null)
    {
        using var s = new Scene("Hs" + underside + first[..1] + first[^5] + second?[..1]);
        var hall = s.BuildHall(); var chair = s.Chairs(hall, 1, 960, 960, 440)[0]; s.Focus(chair);
        string[] who = second is null ? [first] : [first, second];
        for (int i = 0; i < who.Length; i++)
        {
            var (npc, _) = s.F.Npc("Guest" + i); Dress(s.F.Master, npc, Body(who[i]));
            s.L(s.F.Master.Actor(hall, npc, new Vector3(200, 150 + 200 * i, 0)), "guest" + i);
        }
        var bar = s.F.Plugin("Bar"); s.L(bar.Solid(hall, new Vector3(600, 256, underside), new Vector3(32, 512, 16)), "beam");
        var shipped = WithShippedHeadRoom();
        using var store = new AccessSavedRunTests.StoreDir();
        string? answers = null;
        foreach (bool saved in new[] { false, true })
        {
            int read = 0; var run = AccessS2ReuseTests.Run(s, [s.F.Master, bar], store, i => i with { Calibration = shipped }, judged: i => { JudgedAs(s, i, who); read++; });
            var room = run.Of(hall.Cell.ToString());
            // a loss is judged again on every scan, because its causes rest on other rooms as well; every other answer is read again
            Assert.Equal(saved && want != "Lost", room.Reused);
            if (saved && want == "Lost") Assert.Contains("it holds lost uses, whose causes rest on other rooms as well", room.Why, StringComparison.Ordinal);
            Assert.Equal(answers ??= AccessSavedRun.Answers(run.Result), AccessSavedRun.Answers(run.Result));
            var u = Assert.Single(run.Result.Uses, x => s.InFocus(x.Use.Target) && AccessActors.IsToken(x.Use.ActorOrClass));
            Assert.Equal((int?)who.Length, u.SpeaksFor); Assert.Equal(want == "Lost", u.Search is not null);
            Assert.Equal(2, read); string line = AccessHeadRoomTests.Line(s, u);
            Assert.True(want == "head room" ? u.Outcome.Reason?.Code == NotAssessedCode.NpcHeadRoomUnmeasured && u.Outcome.Reason.Parts["height"] == underside.ToString("R", System.Globalization.CultureInfo.InvariantCulture)
                                            : u.Outcome.Kind.ToString() == want, $"{(saved ? "read again" : "fresh")}: wanted {want}, got {line}");
        }
    }

    /// <summary>The bodies the check itself reads for the room's use for any NPC are the ones the case names, in the saved scan and in the fresh one it is
    /// compared with: a stand-in would answer for someone else.</summary>
    static void JudgedAs(Scene s, AccessCheckInput judged, params string[] who)
    {
        var view = judged.Scenes!.Build(AccessArms.Combined, []).View!;
        var actors = view.Cells.SelectMany(view.Uses).Single(c => c.Use.Kind == AccessCheckKind.NpcAccess && s.InFocus(c.Use.Target) && AccessActors.IsToken(c.Use.ActorOrClass)).Actors!;
        Assert.Equal(who.Select(w => Body(w)).Select(b => ((uint?)b.Form, (AccessNpcSex?)b.Sex, (float?)b.Race, (float?)1f, (float?)1f)).Order(),
                     actors.Select(a => (a.Walking?.Race?.ID, a.Walking?.Sex, a.Walking?.RaceHeight, a.Walking?.OwnHeight, a.Walking?.PlacedScale)).Order());
    }

    /// <summary>The room's use for any NPC, judged through the reader that takes the NPC's body from its records: an input made without it judges a
    /// standard Nord man in every NPC's place.</summary>
    static AccessUseResult Judged(Scene s, FixturePlugin bar, AccessCalibration cal, string who)
    {
        using var store = new AccessSavedRunTests.StoreDir(); int read = 0;
        var u = Assert.Single(AccessS2ReuseTests.Run(s, [s.F.Master, bar], store, i => i with { Calibration = cal }, judged: i => { JudgedAs(s, i, who); read++; }).Result.Uses, x => s.InFocus(x.Use.Target) && AccessActors.IsToken(x.Use.ActorOrClass));
        Assert.Equal((int?)1, u.SpeaksFor); Assert.Equal(2, read);
        return u;
    }

    [Theory]
    [InlineData("Orc man", 100, true)] [InlineData("Orc man", 200, true)]
    [InlineData("Breton woman", 100, true)] [InlineData("Breton woman", 135, true)] [InlineData("Wood Elf man", 131, true)] [InlineData("Nord woman", 130, true)]
    [InlineData("Breton woman", 136, false)] [InlineData("Nord woman", 131, false)]
    public void A_height_that_stays_open_hides_no_other_thing_in_the_way(string who, float underside, bool open)
    {
        // the shipped file does not settle how near this chair the walking ground must come, so the chair holds the use open by itself
        var alone = Codes(null); var both = Codes(underside);
        Assert.True(alone.Count > 0 && !alone.Contains(NotAssessedCode.NpcHeadRoomUnmeasured), "without the beam: " + string.Join(", ", alone));
        Assert.True(alone.All(both.Contains), $"without the beam {string.Join(", ", alone)}; with it {string.Join(", ", both)}");
        Assert.True(open == both.Contains(NotAssessedCode.NpcHeadRoomUnmeasured), $"the beam at {underside}: {string.Join(", ", both)}");

        List<NotAssessedCode> Codes(float? beam)
        {
            using var s = new Scene("Hsb" + beam + who[..1] + who[^5]);
            var hall = s.BuildHall(); var chair = s.Chairs(hall, 1, 960, 960, 440)[0]; s.Focus(chair);
            var (npc, _) = s.F.Npc("Guest"); Dress(s.F.Master, npc, Body(who));
            s.L(s.F.Master.Actor(hall, npc, new Vector3(200, 256, 0)), "guest");
            var bar = s.F.Plugin("Bar"); bar.Solid(hall, new Vector3(40, 40, 0), new Vector3(16, 16, 16));
            if (beam is { } u) s.L(bar.Solid(hall, new Vector3(500, 256, u), new Vector3(32, 512, 16)), "beam");
            var o = Judged(s, bar, AccessCalibration.ReadFile(Contracts.AccessCalibrationTests.ShippedPath), who).Outcome;
            return [.. (o.Reason is { } first ? new[] { first.Code } : []).Concat(o.AlsoWithheldBy.Select(w => w.Reason.Code))];
        }
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void With_the_open_height_left_aside_a_beam_the_NPC_is_known_not_to_pass_still_stops_it(bool lowBeam)
    {
        // one way holds a beam at 100 u, which stops a Nord by measurement; the other a beam at 130 u, not settled for her, and past it a box that leaves 46 u:
        // the way under the low beam is no way, so the narrow opening is on the only one left
        using var s = new Scene("Hsk" + lowBeam);
        var hall = s.BuildHall(); var chair = s.Chairs(hall, 1, 960, 960, 440)[0]; s.Focus(chair);
        var (npc, _) = s.F.Npc("Guest"); Dress(s.F.Master, npc, Body("Nord woman"));
        s.L(s.F.Master.Actor(hall, npc, new Vector3(200, 256, 0)), "guest");
        var bar = s.F.Plugin("Bar"); s.L(bar.Solid(hall, new Vector3(560, 256, 0), new Vector3(320, 32, 200)), "divider");
        s.L(bar.Solid(hall, new Vector3(480, 392, 130), new Vector3(32, 240, 16)), "open beam");
        s.L(bar.Solid(hall, new Vector3(620, 369, 0), new Vector3(32, 194, 96)), "box");
        if (lowBeam) s.L(bar.Solid(hall, new Vector3(560, 120, 100), new Vector3(32, 240, 16)), "low beam");
        var o = Judged(s, bar, AccessCalibration.ReadFile(Contracts.AccessCalibrationTests.ShippedPath), "Nord woman").Outcome;
        var codes = o.AlsoWithheldBy.Select(w => w.Reason.Code).Append(o.Reason!.Code).ToList();
        Assert.True(lowBeam == codes.Contains(NotAssessedCode.NpcWallUnmeasured), string.Join(", ", codes));
        if (lowBeam) Assert.Contains(NotAssessedCode.NpcHeadRoomUnmeasured, codes);
    }

    [Theory]
    [InlineData(100, "one way", "Accessible")] [InlineData(200, "one way", "Accessible")]
    [InlineData(100, "none", "Accessible")] [InlineData(200, "none", "Accessible")]
    [InlineData(0, "one beam", "head room")] [InlineData(100, "one beam", "head room")] [InlineData(200, "one beam", "head room")]
    [InlineData(100, "two beams", "head room")] [InlineData(200, "two beams", "head room")]
    public void A_low_beam_matters_only_when_it_hangs_over_every_way(int divider, string beams, string want)
    {
        // a wall down the middle makes two ways to the chair: 116.9 u beams hang over neither, over one, or over both, as one beam or as two that touch a wall higher than they are
        using var s = new Scene("Hsw" + divider + beams.Replace(" ", ""));
        var hall = s.BuildHall(); var chair = s.Chairs(hall, 1, 960, 960, 440)[0]; s.Focus(chair);
        var (npc, _) = s.F.Npc("Guest"); Dress(s.F.Master, npc, Body("Breton woman"));
        s.L(s.F.Master.Actor(hall, npc, new Vector3(200, 256, 0)), "guest");
        var bar = s.F.Plugin("Bar"); bar.Solid(hall, new Vector3(40, 40, 0), new Vector3(16, 16, 16));
        if (divider > 0) s.L(bar.Solid(hall, new Vector3(560, 256, 0), new Vector3(320, 32, divider)), "divider");
        if (beams == "one beam") s.L(bar.Solid(hall, new Vector3(560, 256, 116.9f), new Vector3(32, 512, 16)), "beam");
        if (beams is "one way" or "two beams") s.L(bar.Solid(hall, new Vector3(560, 120, 116.9f), new Vector3(32, 240, 16)), "beam 1");
        if (beams == "two beams") s.L(bar.Solid(hall, new Vector3(560, 392, 116.9f), new Vector3(32, 240, 16)), "beam 2");
        var u = Judged(s, bar, WithShippedHeadRoom(), "Breton woman");
        Assert.True((u.Outcome.Reason?.Code == NotAssessedCode.NpcHeadRoomUnmeasured ? "head room" : u.Outcome.Kind.ToString()) == want, $"{divider} {beams}: {AccessHeadRoomTests.Line(s, u)}");
    }

    [Fact]
    public void Answers_saved_before_a_body_was_measured_at_a_height_are_judged_again_on_the_new_file()
    {
        // the shipped file, and the same file without the Nord woman's own 131 u, both read from disk as a scan reads them
        using var files = new AccessSavedRunTests.StoreDir(); using var store = new AccessSavedRunTests.StoreDir();
        string now = Contracts.AccessCalibrationTests.ShippedPath, before = Path.Combine(files, "before.json");
        var doc = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(now))!;
        var bodies = doc["behaviours"]!.AsArray().Single(b => (string?)b!["id"] == AccessBehaviours.NpcHeadRoom)!["appliesTo"]!["actor"]!.AsArray();
        var her = bodies.Single(b => (string?)b!["sex"] == "female" && (string?)b["raceName"] == "NordRace")!.AsObject();
        Assert.True(her.Remove("strict") && her.Remove("strictInclusive"));
        Directory.CreateDirectory(files); File.WriteAllText(before, doc.ToJsonString());

        using var s = new Scene("Hsk");
        var hall = s.BuildHall(); var chair = s.Chairs(hall, 1, 960, 960, 440)[0]; s.Focus(chair);
        var (npc, _) = s.F.Npc("Guest"); Dress(s.F.Master, npc, Body("Nord woman"));
        s.L(s.F.Master.Actor(hall, npc, new Vector3(200, 256, 0)), "guest");
        var bar = s.F.Plugin("Bar"); s.L(bar.Solid(hall, new Vector3(600, 256, 131), new Vector3(32, 512, 16)), "beam");
        FixturePlugin[] order = [s.F.Master, bar];
        (AccessRoomReuse Room, NotAssessedCode? Reason) Scan(string file)
        {
            var run = AccessSavedRunTests.Go(s, s.Input(Cal.Test, order) with { Calibration = AccessCalibration.ReadFile(file) }, order, store,
                i => AccessRunParts.Of(i, file, "engine-1", "reader-1"), _ => (null, judged => judged));
            Assert.Equal(run.Fresh, AccessSavedRun.Answers(run.Result));
            return (run.Of(hall.Cell.ToString()), Assert.Single(run.Result.Uses, x => s.InFocus(x.Use.Target) && AccessActors.IsToken(x.Use.ActorOrClass)).Outcome.Reason?.Code);
        }
        var first = Scan(before);
        Assert.Equal((false, (NotAssessedCode?)NotAssessedCode.NpcHeadRoomUnmeasured), (first.Room.Reused, first.Reason));
        Assert.True(Scan(before).Room.Reused, "the same file: the saved answer is used");
        var then = Scan(now);
        Assert.False(then.Room.Reused, "another file: the saved answer is not used");
        Assert.Contains("calibration", then.Room.Why, StringComparison.Ordinal);
        Assert.NotEqual(NotAssessedCode.NpcHeadRoomUnmeasured, then.Reason);
    }
}
