using HarnessShared;
using Xunit;

namespace SkyWright.Engine.Tests.Access;

// A room's saved result is reused only when every part of its key matches and it is complete (plan 13.70 (2), HANDBACK-4 (5)):
// each changed part misses and is named; undoing it hits again; a stopped room or one with an exception is never reused; a
// truncated file, a flipped byte and a file of another key are refused with one sentence; a change in a room the check read for
// it misses the room that read it.
public class AccessSavedResultsTests
{
    const string Room = "013A78:Skyrim.esm", Place = "FalkreathDengeirsHall", Dep = "013A79:Skyrim.esm";

    static Dictionary<string, string> Parts() => new(StringComparer.Ordinal)
    {
        ["inputs>combined>" + Room] = AccessSavedKey.Of("room 013A78 ... chair at (10, 20, 0)"),
        ["inputs>arm:previous>" + Room] = AccessSavedKey.Of("room 013A78 ... chair at (10, 20, 0) previous"),
        ["inputs>combined>" + Dep] = AccessSavedKey.Of("room 013A79 ... door"),
        ["model>>meshes\\furniture\\chair.nif"] = AccessSavedKey.Of([1, 2, 3]),
        ["build engine"] = AccessSavedKey.Of([9, 9]),
        ["build probe"] = AccessSavedKey.Of([8, 8]),
        ["calibration"] = AccessSavedKey.Of("calibration v1"),
        ["markers"] = AccessSavedKey.Of("markers v1"),
        ["option selection"] = AccessSavedKey.Of("Snazzy; COTN"),
    };

    static AccessSavedRoom Saved(Dictionary<string, string> parts, bool complete = true) =>
        new(Room, Place, parts, complete, "{\"uses\":[{\"outcome\":\"NotAssessed\"}]}", [Dep]);

    /// <summary>A reason for a scan's page holds no name that only the key uses: a setup's, a part's.</summary>
    internal static void Plain(string? why) => Assert.DoesNotMatch(@"(^|[\s(,])(ii?:|mod:\d|arm:)|\b(combined|without-selection|inputs|build|another rooms)\b|rooms this scan reads", why ?? "");

    const string Alone = "ii:sup cities of the north - falkreath", Own = "i:mod:35:sup cities of the north - falkreath;", Other = "i:mod:43:sup unofficial skyrim special edition patch;";
    const string Third = "013A7A:Skyrim.esm";
    /// <summary>Two rooms of the load order the check is measured on, by the names its keys and pages give them.</summary>
    const string Lodge = "056BFC:Snazzy Location Resources.esp", Manor = "05758F:Snazzy Location Resources.esp";
    const string LodgeSaid = $"BlackBriarLodgePlayerHome ({Lodge})", ManorSaid = $"0GMRiftwealdManorPH ({Manor})";

    static string PlaceOf(string room) => room switch { Dep => "FalkreathDengeirsCellar", Third => "FalkreathCave", Lodge => "BlackBriarLodgePlayerHome", Manor => "0GMRiftwealdManorPH", Room => Place, _ => room };

    static string In(string setup, string room) => new AccessKeyPart(AccessKeyPart.Inputs, setup, room).Name;
    static string Doors(string room) => new AccessKeyPart(AccessKeyPart.Doors, null, room).Name;
    static string Model(string path, string? setup = null) => new AccessKeyPart(AccessKeyPart.Model, setup, path).Name;
    static string Every(string? setup = null) => new AccessKeyPart(AccessKeyPart.EveryRoom, setup).Name;

    /// <summary>Each kind of change through the lookup, in the words of the page: the parts of the saved key, those of the key looked up
    /// and what the sentence says. A part that both hold has changed. The names of the parts are kept apart from the sentence.</summary>
    public static TheoryData<string, string, string[], string[], string> Kinds
    {
        get
        {
            var data = new TheoryData<string, string, string[], string[], string>();
            void Of(string what, string[] saved, string[] now, string said, string room = Room) => data.Add(what, room, saved, now, said);
            void Same(string what, string[] parts, string said, string room = Room) => Of(what, parts, parts, said, room);
            const string pass = "its NPCs may pass through", scan = "the rooms included in the scan or their contents changed", falkreath = "sup cities of the north - falkreath", patch = "sup unofficial skyrim special edition patch";
            Same("engine", ["build engine"], "the version of the check changed");
            Same("engine and reader, and what they write", ["build engine", "build reader", "options", In(AccessArms.Combined, Room)], "the version of the check changed");
            Same("calibration", ["calibration"], "the check's measured limits changed");
            Same("markers", ["markers"], "the check's list of markers changed");
            Same("options", ["options"], "the check's settings changed");
            Same("the room", [In(Own, Room)], "what the mods place in this room changed");
            Of("a mod added", [], [In(Own, Room), Model(@"meshes\a.nif")], $"{falkreath} was added to the mods selected for the check");
            Of("a mod removed", [In(Own, Room), Model(@"meshes\a.nif")], [], $"{falkreath} was removed from the mods selected for the check");
            Of("one mod for another", [In(Other, Room)], [In(Own, Room)], $"{falkreath} was added to the mods selected for the check, and {patch} was removed from the mods selected for the check");
            Same("one other room, two setups", [In(Alone, Dep), In(AccessArms.Combined, Dep)], $"what the mods place changed in FalkreathDengeirsCellar ({Dep}), a room {pass}");
            Same("two other rooms", [In(AccessArms.Combined, Third), In(AccessArms.Combined, Dep)], $"what the mods place changed in FalkreathDengeirsCellar ({Dep}) and FalkreathCave ({Third}), rooms {pass}");
            Same("four other rooms", [In(AccessArms.Combined, Third), In(AccessArms.Combined, Dep), In(AccessArms.Combined, Lodge), In(AccessArms.Combined, Manor)], $"what the mods place changed in 4 rooms {pass}");
            Same("doors of a room", [Doors(Dep)], $"the doors changed in FalkreathDengeirsCellar ({Dep}), a room {pass}");
            Same("doors of two rooms", [Doors(Dep), Doors(Third)], $"the doors changed in FalkreathDengeirsCellar ({Dep}) and FalkreathCave ({Third}), rooms {pass}");
            Of("a room left out, with its model files", [In(AccessArms.Combined, Dep), In(Own, Dep), Model(@"meshes\a.nif"), Model(@"meshes\b.nif")], [Doors(Dep)], $"this scan leaves out FalkreathDengeirsCellar ({Dep}), a room {pass}");
            Of("a room left out, and one behind it", [In(AccessArms.Combined, Dep), In(AccessArms.Combined, Third)], [Doors(Dep)], $"this scan leaves out FalkreathDengeirsCellar ({Dep}), a room {pass}");
            Of("two rooms now in the scan", [Doors(Dep), Doors(Third)], [In(AccessArms.Combined, Dep), In(AccessArms.Combined, Third), Model(@"meshes\a.nif")], $"this scan includes FalkreathDengeirsCellar ({Dep}) and FalkreathCave ({Third}), rooms {pass}, which the earlier scan left out");
            Of("a new way", [], [In(AccessArms.Combined, Dep), Model(@"meshes\a.nif")], $"a way now leads to FalkreathDengeirsCellar ({Dep}), a room {pass}");
            Of("a way that is gone", [In(AccessArms.Combined, Dep), Model(@"meshes\a.nif")], [], $"no way leads any more to FalkreathDengeirsCellar ({Dep}), a room its NPCs could pass through");
            Same("a model in two setups", [Model(@"meshes\a b\c.nif"), Model(@"meshes\a b\c.nif", Alone)], @"the contents of the model file meshes\a b\c.nif changed");
            Same("two models", [Model(@"meshes\a.nif"), Model(@"meshes\b.nif")], @"the contents of the model files meshes\a.nif and meshes\b.nif changed");
            Same("four models", [.. "abcd".Select(c => Model($@"meshes\{c}.nif"))], "the contents of 4 model files changed");
            Of("model files that came and went", [Model(@"meshes\a.nif")], [Model(@"meshes\b.nif"), Model(@"meshes\c.nif")], "the list of model files it uses changed");
            Same("the scan's rooms", [Every()], $"one of its NPCs may travel outdoors, and {scan}");
            Same("the scan's rooms, two setups", [Every(), Every(Alone)], $"one of its NPCs may travel outdoors, and {scan}");
            Same("the scan's rooms in one setup alone", [Every(Alone)], scan);
            Same("the settings and the scan's rooms", ["options", Every()], $"the check's settings changed, and {scan}");
            Same("the room, which is one of the scan's", [Every(), In(AccessArms.Combined, Room)], "what the mods place in this room changed");
            Same("three kinds", ["options", "calibration", Model(@"meshes\a.nif")], @"the check's measured limits changed, the check's settings changed, and the contents of the model file meshes\a.nif changed");
            Same("a part of a later kind", [$"later {Alone}"], "something else that the check rests on changed");
            // real rooms of a plugin whose name has spaces: each its own room, named in full
            string[] setups = [AccessArms.Combined, AccessArms.WithoutSelection, Own, Other];
            Same("a real room itself", [.. setups.Select(a => In(a, Lodge))], "what the mods place in this room changed", Lodge);
            Same("two real rooms", [.. setups.SelectMany(a => new[] { In(a, Lodge), In(a, Manor) })], $"what the mods place changed in {LodgeSaid} and {ManorSaid}, rooms {pass}");
            Same("a real room and one beside it", [In(Own, Manor), In(Own, Lodge)], $"what the mods place in this room changed, and what the mods place changed in {LodgeSaid}, a room {pass}", Manor);
            Of("a real room left out", [In(Own, Manor)], [Doors(Manor)], $"this scan leaves out {ManorSaid}, a room {pass}", Lodge);
            return data;
        }
    }

    /// <summary>Every name a key can hold reads back as it was written, whatever stands in its fields: a mod's label and a record's model path
    /// may hold any text. No two parts have one name, and a list of names on one line of a table comes apart again.</summary>
    [Fact]
    public void A_name_of_a_key_part_reads_back_as_it_was_written()
    {
        string[] texts = ["", " ", "%", "%%", ">", ">>", "%003E", "%3E", "a>b", "a%b", "%>", " | ", "a\r\nb\tc", "\0", "é ß 雪 \U0001F409", "\uD83D", "Town > interiors", Lodge, Manor, Own, Alone,
                          "00ABCD:A B  it's [x] {y} (z) #1 %20 & + = ; , ~ @ ! $ ^ ` _ -.esp", @"Meshes\odd>name%3E|.nif"];
        string?[] fields = [null, .. texts];
        var parts = new[] { AccessKeyPart.Inputs, AccessKeyPart.Doors, AccessKeyPart.Model, AccessKeyPart.EveryRoom, "options" }
            .SelectMany(k => fields.SelectMany(a => fields.Select(b => new AccessKeyPart(k, a, b)))).ToList();
        Assert.Equal(5 * 24 * 24, parts.Count);
        Assert.Equal(parts, parts.Select(p => AccessKeyPart.Read(p.Name)));
        Assert.Equal(parts.Count, parts.Select(p => p.Name).Distinct(StringComparer.Ordinal).Count());
        Assert.All(parts, p => Assert.DoesNotContain(p.Name, c => char.IsControl(c) || char.IsSurrogate(c)));
        Assert.Equal(parts, string.Join(" | ", parts.Select(p => p.Name)).Split(" | ").Select(AccessKeyPart.Read));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void What_changed_since_a_saved_result_is_told_in_one_plain_sentence(string what, string room, string[] saved, string[] now, string said)
    {
        string dir = Directory.CreateTempSubdirectory("sw-saved-why-").FullName;
        try
        {
            // what every key holds and these two share
            Dictionary<string, string> Key(string[] parts, string value) => parts.ToDictionary(p => p, _ => value, StringComparer.Ordinal).Append(new("shared", "1")).ToDictionary(StringComparer.Ordinal);
            var (was, looked) = (Key(saved, "1"), Key(now, "2"));
            AccessSavedResults.Save(dir, Saved(was) with { Room = room, Place = PlaceOf(room) });
            var miss = AccessSavedResults.Find(dir, room, PlaceOf(room), new AccessSavedKey(looked), PlaceOf);
            Assert.Null(miss.Hit);
            Assert.True($"SkyWright checked {PlaceOf(room)} ({room}) again because {said}." == miss.Why, $"{what}: {miss.Why}");
            Plain(miss.Why);
            Assert.Equal(was.Keys.Union(looked.Keys).Where(k => k != "shared").Order(StringComparer.Ordinal), miss.Changed!.Split(" | "));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    /// <summary>A real pair of keys: Bthalft saved by a scan of twelve rooms and looked up by a scan of that room alone. 523 parts are gone, 518
    /// of them the model files of the one room that is left out, one is new and two differ, and no file's contents changed: the sentence names
    /// that room and no model file.</summary>
    [Fact]
    public void A_room_left_out_of_a_real_scan_is_the_one_cause_told()
    {
        const string bthalft = "005734:Dawnguard.esm", left = "00140A:Dawnguard.esm";
        var lines = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "fixtures", "saved-keys", "bthalft-alone.tsv")).Select(l => l.Split('\t')).ToList();
        Dictionary<string, string> Key(int column) => lines.Where(l => l[column] != "").ToDictionary(l => l[0], l => l[column], StringComparer.Ordinal);
        var (saved, now) = (Key(1), Key(2));
        Assert.Equal((523, 1, 2), (saved.Keys.Except(now.Keys).Count(), now.Keys.Except(saved.Keys).Count(), saved.Count(p => now.TryGetValue(p.Key, out var v) && v != p.Value)));
        Assert.Equal(518, saved.Keys.Except(now.Keys).Count(k => AccessKeyPart.Read(k).Kind == AccessKeyPart.Model));
        string dir = Directory.CreateTempSubdirectory("sw-saved-real-").FullName;
        try
        {
            AccessSavedResults.Save(dir, Saved(saved) with { Room = bthalft, Place = "DLC1Bthalft01" });
            var miss = AccessSavedResults.Find(dir, bthalft, "DLC1Bthalft01", new AccessSavedKey(now), r => r == left ? "DLC1Arkngthamz01" : r);
            Assert.Equal($"SkyWright checked DLC1Bthalft01 ({bthalft}) again because this scan leaves out DLC1Arkngthamz01 ({left}), a room its NPCs may pass through.", miss.Why);
            Assert.Equal(526, miss.Changed!.Split(" | ").Length);
            // the same pair the other way round: the room is in this scan
            string other = Directory.CreateDirectory(Path.Combine(dir, "other")).FullName;
            AccessSavedResults.Save(other, Saved(now) with { Room = bthalft, Place = "DLC1Bthalft01" });
            Assert.Equal($"SkyWright checked DLC1Bthalft01 ({bthalft}) again because this scan includes DLC1Arkngthamz01 ({left}), a room its NPCs may pass through, which the earlier scan left out.",
                         AccessSavedResults.Find(other, bthalft, "DLC1Bthalft01", new AccessSavedKey(saved), r => r == left ? "DLC1Arkngthamz01" : r).Why);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    /// <summary>A model file's value names each setup with the contents there: a setup that only one of the values names is no other content.</summary>
    [Theory]
    [InlineData("combined=1; without-selection=1", "combined=1", "the list of model files it uses changed")]
    [InlineData("combined=1", "combined=1; without-selection=2", "the list of model files it uses changed")]
    [InlineData("combined=1; without-selection=1", "combined=2", "the contents of the model file a.nif changed")]
    [InlineData("combined=1; i:mod:3:a=b;=1", "combined=1; i:mod:3:a=b;=2", "the contents of the model file a.nif changed")]
    public void A_model_file_has_changed_only_where_one_setup_gives_it_other_contents(string saved, string now, string said)
    {
        string dir = Directory.CreateTempSubdirectory("sw-saved-model-").FullName;
        try
        {
            AccessSavedResults.Save(dir, Saved(new() { [Model("a.nif")] = saved }));
            Assert.Equal($"SkyWright checked {Place} ({Room}) again because {said}.", AccessSavedResults.Find(dir, Room, Place, new AccessSavedKey(new Dictionary<string, string> { [Model("a.nif")] = now })).Why);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Fact]
    public void A_saved_result_is_reused_only_when_every_key_part_matches_and_it_is_complete()
    {
        string dir = Path.Combine(Path.GetTempPath(), "sw-saved-" + Guid.NewGuid().ToString("N"));
        try
        {
            var parts = Parts();
            var key = new AccessSavedKey(parts);
            // nothing saved yet: no hit and nothing to say
            Assert.Equal(new AccessSavedLookup(null, null), AccessSavedResults.Find(dir, Room, Place, key));
            string path = AccessSavedResults.Save(dir, Saved(parts));
            var hit = AccessSavedResults.Find(dir, Room, Place, key);
            Assert.NotNull(hit.Hit); Assert.Null(hit.Why);
            Assert.Equal(Saved(parts).Result, hit.Hit!.Result);
            Assert.Equal([Dep], hit.Hit.Dependencies);

            // each changed part misses and names the part; undoing it hits again
            foreach (var (part, said) in new[]
            {
                ("inputs>combined>" + Room, "what the mods place in this room changed"), ("model>>meshes\\furniture\\chair.nif", "the contents of the model file meshes\\furniture\\chair.nif changed"), ("build engine", "the version of the check changed"),
                ("calibration", "the check's measured limits changed"), ("option selection", "something else that the check rests on changed"),
                ("inputs>combined>" + Dep, $"what the mods place changed in {Dep}, a room its NPCs may pass through"),
            })
            {
                var changed = new Dictionary<string, string>(parts) { [part] = AccessSavedKey.Of("changed " + part) };
                var miss = AccessSavedResults.Find(dir, Room, Place, new AccessSavedKey(changed));
                Assert.Null(miss.Hit);
                Assert.Equal(($"SkyWright checked {Place} ({Room}) again because {said}.", part), (miss.Why, miss.Changed));
                Assert.NotNull(AccessSavedResults.Find(dir, Room, Place, new AccessSavedKey(parts)).Hit);
            }

            // a stopped room (or one whose check threw) is never reused as complete
            var stoppedParts = new Dictionary<string, string>(parts) { ["option budget"] = AccessSavedKey.Of("600 s") };
            AccessSavedResults.Save(dir, Saved(stoppedParts, complete: false));
            var stopped = AccessSavedResults.Find(dir, Room, Place, new AccessSavedKey(stoppedParts));
            Assert.Null(stopped.Hit);
            Assert.Equal($"The saved result of {Place} ({Room}) could not be used (its check, or that of a room joined to it, did not finish every use); the room is judged afresh.", stopped.Why);

            // a truncated file, a flipped byte and a file of another key are refused with the sentence
            byte[] good = File.ReadAllBytes(path);
            File.WriteAllBytes(path, good[..(good.Length / 2)]);
            Assert.Equal($"The saved result of {Place} ({Room}) could not be used (its file is cut short or not a saved result); the room is judged afresh.",
                         AccessSavedResults.Find(dir, Room, Place, key).Why);
            Assert.Null(AccessSavedResults.Find(dir, Room, Place, key).Hit);
            var flipped = (byte[])good.Clone();
            int at = Array.LastIndexOf(flipped, (byte)'N');                     // a letter inside the saved result's text
            flipped[at] = (byte)'M';
            File.WriteAllBytes(path, flipped);
            Assert.Equal($"The saved result of {Place} ({Room}) could not be used (its file does not match its own checksum); the room is judged afresh.",
                         AccessSavedResults.Find(dir, Room, Place, key).Why);
            File.WriteAllBytes(path, good);
            Assert.NotNull(AccessSavedResults.Find(dir, Room, Place, key).Hit);
            var other = new Dictionary<string, string>(parts) { ["calibration"] = AccessSavedKey.Of("calibration v2") };
            string otherPath = Path.Combine(AccessSavedResults.FolderOf(dir, Room), new AccessSavedKey(other).Digest + ".json");
            File.Copy(path, otherPath);
            Assert.Equal($"The saved result of {Place} ({Room}) could not be used (its file belongs to another key); the room is judged afresh.",
                         AccessSavedResults.Find(dir, Room, Place, new AccessSavedKey(other)).Why);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}
