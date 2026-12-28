using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access;

public class AccessOnceTableTests
{
    [Fact]
    public void A_second_entry_of_a_key_is_refused_and_named()
    {
        var once = new AccessOnceTable<NotAssessedCode, string> { [NotAssessedCode.ShapeUnread] = "one", [NotAssessedCode.NpcNoStart] = "two" };
        Assert.Equal(("one", "two"), (once[NotAssessedCode.ShapeUnread], once[NotAssessedCode.NpcNoStart]));
        var e = Assert.Throws<InvalidOperationException>(() => new AccessOnceTable<NotAssessedCode, string> { [NotAssessedCode.ShapeUnread] = "one", [NotAssessedCode.ShapeUnread] = "two" });
        Assert.Equal("The table has two entries for ShapeUnread; join them into one.", e.Message);
    }

    /// <summary>Every table of reasons is one that refuses a second entry, and head room keeps both kinds of its further forms.</summary>
    [Fact]
    public void The_tables_of_reasons_refuse_a_second_entry()
    {
        Assert.IsType<AccessOnceTable<NotAssessedCode, (string, string)[]>>(NotAssessedReason.OtherForms);
        Assert.IsType<AccessOnceTable<NotAssessedCode, string>>(NotAssessedReason.MeasuredStillOpen);
        Assert.IsType<AccessOnceTable<NotAssessedCode, string[]>>(NotAssessedReason.MeasuredValues);
        Assert.IsType<AccessOnceTable<NotAssessedCode, (string, string)>>(NotAssessedReason.Templates);
        var forms = NotAssessedReason.OtherForms[NotAssessedCode.NpcHeadRoomUnmeasured];
        Assert.Contains(forms, f => f.Established.Contains("{edge}")); Assert.Contains(forms, f => f.StillOpen.Contains("{nearest}"));
    }

    /// <summary>The head-room reasons of the saved result at Dengeir's house do not say how their object was chosen: they read as what that scan measured and claim no way, with their codes, outcomes and counts as
    /// saved. The same reasons with that part read as this check's own. A check cannot make one without it.</summary>
    [Fact]
    public void A_saved_height_that_does_not_say_how_its_object_was_chosen_claims_no_way()
    {
        var at = new DirectoryInfo(AppContext.BaseDirectory);
        const string file = "_geometry-harness/runcontrol/known-answers/access-join/npc-access.dengeir.json";
        while (at is not null && !File.Exists(Path.Combine(at.FullName, file))) at = at.Parent;
        string text = File.ReadAllText(Path.Combine(at!.FullName, file));
        var raw = System.Text.Json.Nodes.JsonNode.Parse(text)!;
        var saved = raw["uses"]!.AsArray().Select(u => (Kind: u!["outcome"]!["kind"]!.GetValue<string>(), Code: Now(u["outcome"]!["reason"]?["code"]!.GetValue<string>()))).ToList();
        // the file's other seventeen reasons, of steps not built then, are read as an earlier scan's without values
        static string? Now(string? code) => code == nameof(NotAssessedCode.NotImplemented) ? nameof(NotAssessedCode.EarlierScanWithoutValues) : code;
        AccessCheckResult Read(string json)
        {
            var r = AccessJson.Read<AccessCheckResult>(json);
            Assert.Equal(saved, r.Uses.Select(u => (u.Outcome.Kind.ToString(), u.Outcome.Reason?.Code.ToString()))!);
            Assert.Equal(raw["coverage"]![0]!["judged"]!.GetValue<int>(), r.Coverage[0].Judged);
            Assert.Equal(saved.Where(s => s.Code is not null).GroupBy(s => s.Code!).ToDictionary(g => g.Key, g => g.Count()), r.Coverage[0].NotAssessed.ToDictionary(p => p.Key.ToString(), p => p.Value));
            return r;
        }
        static List<NotAssessedReason> Heights(AccessCheckResult r) => r.Uses.Select(u => u.Outcome.Reason).OfType<NotAssessedReason>().Where(x => x.Code == NotAssessedCode.NpcHeightUnread).ToList();
        var old = Heights(Read(text));
        Assert.Equal(9, old.Count);
        Assert.All(old, r => Assert.Equal($"For the walk of {r.Parts["actor"]} to {r.Parts["target"]}, the earlier scan measured 230 units between the navmesh and {r.Parts["object"]} from {r.Parts["mod"]}. It could not read the height of "
                                          + $"{r.Parts["actor"]} from the load order. It did not record whether a route to {r.Parts["target"]} passes under {r.Parts["object"]}.", r.Sentence));
        void Add(System.Text.Json.Nodes.JsonNode? n)
        {
            if (n is System.Text.Json.Nodes.JsonArray a) foreach (var x in a) Add(x);
            if (n is not System.Text.Json.Nodes.JsonObject o) return;
            foreach (var (_, v) in o.ToList()) Add(v);
            if (o["code"]?.ToString() == nameof(NotAssessedCode.NpcHeightUnread) && o["parts"] is System.Text.Json.Nodes.JsonObject parts) parts[NotAssessedReason.ChosenPart] = nameof(AccessNpcGround.HeadRoomChoice.OnlyHeadRoom);
        }
        Add(raw);
        Assert.All(Heights(Read(raw.ToJsonString())), r => Assert.StartsWith($"The lowest part of {r.Parts["object"]} from {r.Parts["mod"]} over an NPC's width is 230 units above the navmesh on {r.Parts["actor"]}'s way to {r.Parts["target"]}, and the height", r.Sentence));
        var first = old[0];
        Assert.Throws<ArgumentException>(() => NotAssessedReason.Of(first.Code, first.Parts.Select(p => (p.Key, p.Value)).ToArray()));
    }

    /// <summary>The sentences for a body the lab did not measure put the object on the way to the target, so they are made only where that way is shown.</summary>
    [Fact]
    public void A_body_not_measured_is_said_on_the_way_only_where_a_way_is_shown()
    {
        var body = new AccessActorScope(AccessNpcBodyKind.Creature, 1, 1, 1, default, AccessGait.Walk);
        var reading = new AccessHeadRoomReading(default, false, null, [], []);
        foreach (var c in Enum.GetValues<AccessNpcGround.HeadRoomChoice>())
        {
            NotAssessedReason? Say() => AccessSentences.HeadRoomBodyUnmeasured("Table (000B01:Walls.esp)", "Walls.esp", "130", "Chair (000A01:Chairs.esp)", "Lydia (000E01:Skyrim.esm)", body, reading, c);
            if (c is AccessNpcGround.HeadRoomChoice.OnlyHeadRoom or AccessNpcGround.HeadRoomChoice.LastStretch or AccessNpcGround.HeadRoomChoice.StartOnWay) Assert.Contains("'s way to ", Say()!.Sentence);
            else Assert.Throws<ArgumentException>(Say);
        }
    }
}
