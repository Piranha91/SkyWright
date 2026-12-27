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
            var run = AccessS2ReuseTests.Run(s, [s.F.Master, bar], store, i => i with { Calibration = shipped });
            var room = run.Of(hall.Cell.ToString());
            // a loss is judged again on every scan, because its causes rest on other rooms as well; every other answer is read again
            Assert.Equal(saved && want != "Lost", room.Reused);
            if (saved && want == "Lost") Assert.Contains("it holds lost uses, whose causes rest on other rooms as well", room.Why, StringComparison.Ordinal);
            Assert.Equal(answers ??= AccessSavedRun.Answers(run.Result), AccessSavedRun.Answers(run.Result));
            var u = Assert.Single(run.Result.Uses, x => s.InFocus(x.Use.Target) && AccessActors.IsToken(x.Use.ActorOrClass));
            Assert.Equal((int?)who.Length, u.SpeaksFor); Assert.Equal(want == "Lost", u.Search is not null);
            string line = AccessHeadRoomTests.Line(s, u);
            Assert.True(want == "head room" ? u.Outcome.Reason?.Code == NotAssessedCode.NpcHeadRoomUnmeasured && u.Outcome.Reason.Parts["height"] == underside.ToString("R", System.Globalization.CultureInfo.InvariantCulture)
                                            : u.Outcome.Kind.ToString() == want, $"{(saved ? "read again" : "fresh")}: wanted {want}, got {line}");
        }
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
