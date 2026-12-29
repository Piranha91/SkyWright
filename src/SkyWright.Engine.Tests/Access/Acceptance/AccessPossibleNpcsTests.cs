using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>An NPC a levelled list picks when the room loads: every NPC the list can give is asked about, through the lists it names and the lists their bodies come from. The way is settled only where all of
/// their bodies settle it alike; one that was not measured leaves it open and is named with how many of how many it is, and one that was not read leaves the whole set unknown. Animals and monsters are not
/// judged. Nothing says which one the game picks.</summary>
public class AccessPossibleNpcsTests
{
    /// <summary>The hall with one chair and a beam of a selected plugin across the whole hall (the head-room row holds for the man of NordRace: walked under from 136), and one actor in it whose NPC takes its body
    /// from a levelled list.</summary>
    internal sealed class Hall : IDisposable
    {
        public readonly Scene S; public readonly FixtureRoom Room; public readonly FixtureRef Chair; public readonly LeveledNpc List; public readonly FixturePlugin Bar;
        readonly FormKey _people; readonly Dictionary<string, FormKey> _races = new(StringComparer.Ordinal);
        public FixturePlugin M => S.F.Master;

        public Hall(string prefix, float beam = 150, params string[] npcs)
        {
            S = new Scene(prefix, masterName: "Skyrim");
            Room = S.BuildHall(); Chair = S.Chairs(Room, 1, 960, 960, 440)[0]; S.Focus(Chair);
            _people = M.NewKey(); M.Mod.Keywords.Add(new Keyword(_people, AccessFixture.Rel) { EditorID = "ActorTypeNPC" });
            List = NewList("Bandits"); foreach (var n in npcs) Add(List, Person(n));
            var (npc, _) = S.F.Npc("Guard"); From(npc, List); M.Actor(Room, npc, new Vector3(200, 256, 0));
            Bar = S.F.Plugin("Bar"); if (float.IsNaN(beam)) Bar.Solid(Room, new Vector3(40, 40, 0), new Vector3(16, 16, 16)); else Bar.Solid(Room, new Vector3(600, 256, beam + 8), new Vector3(16, 512, 8));
        }

        public Npc Record(FormKey k) => M.Mod.Npcs.Single(n => n.FormKey == k);
        public LeveledNpc NewList(string name) { var l = new LeveledNpc(M.NewKey(), AccessFixture.Rel) { EditorID = name, Entries = [] }; M.Mod.LeveledNpcs.Add(l); return l; }
        public static void Add(LeveledNpc list, FormKey? what)
        {
            var d = new LeveledNpcEntryData { Level = 1, Count = 1 }; if (what is { } k) d.Reference.SetTo(k);
            list.Entries!.Add(new LeveledNpcEntry { Data = d });
        }
        /// <summary>An NPC whose race and height come from a list.</summary>
        public FormKey From(FormKey npc, LeveledNpc list) { var r = Record(npc); r.Template = new FormLinkNullable<INpcSpawnGetter>(list.FormKey); r.Configuration.TemplateFlags = NpcConfiguration.TemplateFlag.Traits; return npc; }

        FormKey RaceOf(string name)
        {
            if (_races.TryGetValue(name, out var k)) return k;
            var r = new Race(name == "NordRace" ? FormKey.Factory("013746:Skyrim.esm") : M.NewKey(), AccessFixture.Rel) { EditorID = name, Height = new Mutagen.Bethesda.Plugins.Records.GenderedItem<float>(name == "NordRace" ? 1.03f : 1.08f, 1f) };
            if (name != "WolfRace") r.Keywords = [new FormLink<IKeywordGetter>(_people)];
            M.Mod.Races.Add(r); return _races[name] = r.FormKey;
        }

        /// <summary>An NPC by its race and a letter ("NordRace a").</summary>
        public FormKey Person(string name) { var (k, _) = S.F.Npc(name.Replace(" ", "")); Record(k).Race.SetTo(RaceOf(name.Split(' ')[0])); Record(k).Height = 1f; return k; }

        /// <summary>The uses of the chair, whom each speaks for taken from the order read, and read back from their saved form.</summary>
        public IReadOnlyList<AccessUseResult> Uses(Func<AccessCandidateUse, AccessCandidateUse>? also = null)
        {
            AskAll(also);
            var r = AccessJson.Read<AccessCheckResult>(AccessJson.Write(NpcAccessCheck.Run(S.Input(Cal.Test, [M, Bar]) with { Calibration = HeadRoom.Given(scoped: true) })));
            return [.. r.Uses.Where(x => S.InFocus(x.Use.Target))];
        }
        public void AskAll(Func<AccessCandidateUse, AccessCandidateUse>? also = null)
        {
            S.UseHook = u => { var v = AccessActors.IsToken(u.Use.ActorOrClass) && u.SpeaksFor is { } whom ? u with { Actors = [.. whom.Actors.Where(Asked).Select(a => a.ForCheck())] } : u; return also?.Invoke(v) ?? v; };
            static bool Asked(AccessSpokenFor a) => a.Kind is not (AccessSpokenForKind.Creature or AccessSpokenForKind.Mannequin or AccessSpokenForKind.StartsDead);
        }
        public AccessUseResult Use() => Uses().Single(x => AccessActors.IsToken(x.Use.ActorOrClass));

        public string Name(FormKey k) => $"{Record(k).EditorID} ({k})";
        public string Words(LeveledNpc? l = null) => $"{(l ?? List).EditorID} ({(l ?? List).FormKey})";
        public void Dispose() => S.Dispose();
    }

    static string Said(AccessUseResult u) => $"{u.Outcome.Kind} {u.Outcome.Reason?.Code}".TrimEnd();
    static void Unread(Hall h, string why)
    {
        var u = h.Use(); Assert.Equal("NotAssessed NpcListUnread", Said(u)); Assert.Equal(why, u.Outcome.Reason!.Parts["why"]);
        Assert.Contains($"who {u.Outcome.Reason.Parts["actor"]} is comes from a levelled list. {why}.", u.Outcome.Reason.Sentence, StringComparison.Ordinal);
    }

    [Fact]
    public void A_way_every_possible_body_walks_is_settled_and_the_result_says_how_many_npcs_there_can_be()
    {
        using var h = new Hall("Pn1", 150, "NordRace a", "NordRace b"); var u = h.Use();
        Assert.Equal("Accessible", Said(u));
        Assert.Contains($"The records name {h.Words()} for {h.S.Name(h.Chair)}. It lists 2 possible NPCs, and the one body they share was compared with the bodies the lab measured. "
                        + $"Which of them is there when the cell loads, and whether that one walks to {h.S.Name(h.Chair)}, is not established.", u.Covers);
        Assert.Equal("0 known NPCs and 1 that a levelled list may place", u.SpeaksForText);
    }

    [Fact]
    public void One_possible_body_that_was_not_measured_leaves_the_way_open_and_is_counted_and_named()
    {
        using var h = new Hall("Pn2", 150, "NordRace a", "NordRace b", "ElfRace c"); var u = h.Use();
        Assert.Equal("NotAssessed NpcHeadRoomUnmeasured", Said(u));
        Assert.Equal($"1 of the 3 possible NPCs that {h.Words()} can place (ElfRace male)", u.Outcome.Reason!.Parts["actor"]);
        // the same way with nothing over it is settled for all three
        using var clear = new Hall("Pn3", float.NaN, "NordRace a", "NordRace b", "ElfRace c");
        Assert.Equal("Accessible", Said(clear.Use()));
    }

    [Fact]
    public void Animals_and_monsters_of_a_list_are_named_and_not_judged_and_a_use_of_nothing_else_is_not_judged()
    {
        using var some = new Hall("Pn4", 150, "NordRace a", "WolfRace b"); var u = some.Use();
        Assert.Equal("Accessible", Said(u)); Assert.Equal(0, u.CreaturesNotJudged);
        string wolf = some.Name(some.List.Entries![1].Data!.Reference.FormKey);
        Assert.Contains(u.Covers, x => x.Contains("It lists 2 possible NPCs", StringComparison.Ordinal) && x.Contains($"1 of them is an animal or monster, which this check does not judge: {wolf}.", StringComparison.Ordinal));
        using var all = new Hall("Pn5", 150, "WolfRace a", "WolfRace b"); u = all.Use();
        Assert.Equal("NotAssessed NpcOnlyCreatures", Said(u)); Assert.Equal(1, u.CreaturesNotJudged);
        Assert.Equal($"{all.S.Name(all.Chair)} was not judged: the living actors this check starts from (those in the room when it loads, and any owner or actor a package or quest names for it) are all animals or monsters, and this check judges people only. Whether a person comes to use it, and can get to it, was not established.", u.Outcome.Reason!.Sentence);
        Assert.Null(u.Outcome.TiedToNobody);
    }

    /// <summary>Only wolves are there, and whom the records send to the chair decides what is said: a person, nobody named, or users not all read.</summary>
    [Theory]
    [InlineData(AccessUsersKind.People, true)] [InlineData(AccessUsersKind.NotNamed, false)] [InlineData(AccessUsersKind.NotRead, false)]
    public void A_person_the_records_send_to_it_is_said_though_only_animals_are_there(AccessUsersKind kind, bool said)
    {
        using var h = new Hall("Pnic3", 150, "WolfRace a", "WolfRace b");
        var u = Assert.Single(h.Uses(c => c with { Users = new(kind, []) }), x => AccessActors.IsToken(x.Use.ActorOrClass)); Assert.Equal("NotAssessed NpcOnlyCreatures", Said(u));
        const string From = "the living actors this check starts from (those in the room when it loads, and any owner or actor a package or quest names for it) are all animals or monsters";
        Assert.Equal($"{h.S.Name(h.Chair)} was not judged: " + (said ? $"the records identify a person as a user, but {From}. No person's way to it was checked."
            : $"{From}, and this check judges people only. Whether a person comes to use it, and can get to it, was not established."), u.Outcome.Reason!.Sentence);
    }

    /// <summary>People of a list stand in the room, and the chair is an animal's: they are asked about no walk, so the row counts none of them.</summary>
    [Fact]
    public void People_a_list_may_place_are_not_counted_for_a_chair_only_animals_are_sent_to()
    {
        using var h = new Hall("Pnic2", 150, "NordRace a", "NordRace b"); var before = h.Use(); Assert.Equal(1, before.SpeaksForPossible);
        var u = Assert.Single(h.Uses(c => c.Use.Target == h.Chair.Key.ToString() ? c with { Users = new(AccessUsersKind.CreaturesOnly, [new("000F01:Us.esm", "Skeever", AccessUserTie.Package, AccessUserWay.Object)]) } : c), x => x.Use.Target == h.Chair.Key.ToString());
        Assert.Equal((AccessOutcomeKind.OnlyCreatures, null, null, null, null), (u.Outcome.Kind, u.SpeaksFor, u.SpeaksForNotRead, u.SpeaksForPossible, u.SpeaksForText));
    }

    /// <summary>A mannequin beside the wolves, on the same list, standing in the room, or as another body of the one NPC: the reason names mannequins too, and each saved and fresh room says it alike.</summary>
    [Theory]
    [InlineData("on the list")] [InlineData("in the room")] [InlineData("one npc's other body")]
    public void A_use_tied_only_to_animals_and_mannequins_does_not_say_only_animals_or_monsters(string where)
    {
        using var h = where switch { "on the list" => new Hall("Pnia", 150, "WolfRace a", "ManakinRace b"), "in the room" => new Hall("Pnib", 150, "WolfRace a"), _ => new Hall("Pnic") };
        if (where == "in the room") h.M.Actor(h.Room, h.Person("ManakinRace z"), new Vector3(300, 320, 0));
        if (where == "one npc's other body") { var heads = h.NewList("Heads"); Hall.Add(heads, h.Person("WolfRace a")); Hall.Add(heads, h.Person("ManakinRace b")); Hall.Add(h.List, h.From(h.Person("NordRace o"), heads)); }
        using var store = new AccessSavedRunTests.StoreDir(); h.AskAll();
        foreach (bool saved in new[] { false, true })
        {
            var run = AccessS2ReuseTests.Run(h.S, [h.M, h.Bar], store); Assert.Equal(saved, run.Of(h.Room.Cell.ToString()).Reused);
            var u = Assert.Single(run.Result.Uses, x => h.S.InFocus(x.Use.Target) && AccessActors.IsToken(x.Use.ActorOrClass));
            Assert.Equal("NotAssessed NpcOnlyCreatures", Said(u));
            Assert.Equal($"{h.S.Name(h.Chair)} was not judged: the living actors this check starts from (those in the room when it loads, and any owner or actor a package or quest names for it) are all animals, monsters or mannequins, and this check judges people only. Whether a person comes to use it, and can get to it, was not established.", u.Outcome.Reason!.Sentence);
        }
    }

    static string Listed(Hall h, string rest) => $"The records name {h.Words()} for {h.S.Name(h.Chair)}. It lists {rest}";
    static string OneOfThem(Hall h) => $"Which of them is there when the cell loads, and whether that one walks to {h.S.Name(h.Chair)}, is not established.";
    static string OneBody(Hall h) => $"The game picks one from a levelled list, so which body it has when the cell loads, and whether it then walks to {h.S.Name(h.Chair)}, is not established.";
    const string Compared = "compared with the bodies the lab measured.";

    /// <summary>A mannequin of a list is said to be one, apart from the animals and monsters.</summary>
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void A_mannequin_of_a_list_is_called_a_mannequin_and_no_animal_or_monster(bool wolf)
    {
        using var h = new Hall("Pnf" + (wolf ? "b" : "a"), 150, wolf ? ["NordRace a", "ManakinRace b", "WolfRace c"] : ["NordRace a", "ManakinRace b"]); var u = h.Use();
        string Of(int i) => h.Name(h.List.Entries![i].Data!.Reference.FormKey);
        string animal = wolf ? $"1 of them is an animal or monster, which this check does not judge: {Of(2)}. " : "";
        Assert.Equal(Listed(h, $"{(wolf ? 3 : 2)} possible NPCs, and the one person's body they can have was {Compared} {animal}1 of them is a mannequin, which this check does not judge: {Of(1)}. {OneOfThem(h)}"),
                     Assert.Single(u.Covers, x => x.StartsWith("The records name", StringComparison.Ordinal)));
        Assert.Equal("Accessible", Said(u));
    }

    /// <summary>One NPC that takes its body from a list of its own: the bodies are alternatives for that one NPC, so none of them is counted as an NPC, and the ones compared are said apart from the kinds left
    /// out. The room judged and the room read back from its saved result say the same.</summary>
    [Theory]
    [InlineData("a person or a wolf")] [InlineData("a person, a wolf or a mannequin")] [InlineData("two persons")] [InlineData("a wolf or a mannequin, beside a person")]
    public void The_bodies_one_npc_can_have_are_alternatives_and_the_saved_room_says_the_same(string what)
    {
        using var h = new Hall("Png" + "abcdefg"[what.Length % 7], float.NaN); var heads = h.NewList("Heads"); var one = h.From(h.Person("NordRace o"), heads); Hall.Add(h.List, one); string name = h.Name(one), said;
        foreach (var race in what switch { "a person or a wolf" => new[] { "NordRace a", "WolfRace b" }, "a person, a wolf or a mannequin" => ["NordRace a", "WolfRace b", "ManakinRace c"], "two persons" => ["NordRace a", "ElfRace b"], _ => ["WolfRace b", "ManakinRace c"] })
            Hall.Add(heads, h.Person(race));
        const string animal = "have the body of an animal or monster, which this check does not judge: ", dummy = "have the body of a mannequin, which this check does not judge: ";
        switch (what)
        {
            case "a person or a wolf": said = $"1 possible NPC, and the one person's body it can have was {Compared} It can also {animal}{name}. {OneBody(h)}"; break;
            case "a person, a wolf or a mannequin": said = $"1 possible NPC, and the one person's body it can have was {Compared} It can also {animal}{name}. It can also {dummy}{name}. {OneBody(h)}"; break;
            case "two persons": said = $"1 possible NPC, and each of the 2 different bodies it can have was {Compared} {OneBody(h)}"; break;
            default: Hall.Add(h.List, h.Person("NordRace p")); said = $"2 possible NPCs, and the one person's body they can have was {Compared} 1 of them can {animal}{name}. 1 of them can {dummy}{name}. {OneOfThem(h)}"; break;
        }
        using var store = new AccessSavedRunTests.StoreDir(); h.AskAll();
        foreach (bool saved in new[] { false, true })
        {
            var run = AccessS2ReuseTests.Run(h.S, [h.M, h.Bar], store); Assert.Equal(saved, run.Of(h.Room.Cell.ToString()).Reused);
            var u = Assert.Single(run.Result.Uses, x => h.S.InFocus(x.Use.Target) && AccessActors.IsToken(x.Use.ActorOrClass));
            Assert.Equal(Listed(h, said), Assert.Single(u.Covers, x => x.StartsWith("The records name", StringComparison.Ordinal)));
        }
    }

    /// <summary>The same NPCs under the same names, one of them a mannequin where it was a wolf: the words change, so the room is one to judge again.</summary>
    [Fact]
    public void A_wolf_that_becomes_a_mannequin_changes_the_rooms_inputs()
    {
        static (AccessOrderRead Read, FormKey Room, Hall H) Read(bool mannequin)
        {
            var h = new Hall("Pnh", 150, "NordRace a", "WolfRace b"); var other = h.Record(h.Person("ManakinRace z")).Race.FormKey;
            if (mannequin) h.Record(h.List.Entries![1].Data!.Reference.FormKey).Race.SetTo(other);
            return (AccessRoomsReadingTests.Open(h.S, [h.M, h.Bar], null).Item2, h.Room.Cell, h);
        }
        var wolf = Read(false); var same = Read(false); var dummy = Read(true); using var a = wolf.H; using var b = same.H; using var c = dummy.H;
        Assert.Empty(wolf.Read.RoomsWhereBodiesDiffer(same.Read)); Assert.Equal([wolf.Room], wolf.Read.RoomsWhereBodiesDiffer(dummy.Read));
    }

    /// <summary>Four placed actors, each from a list of its own, and nobody measured: two lists are named, and the others are counted as lists, with how many of their NPCs stay open. NPCs with a body of their own are
    /// counted apart from them.</summary>
    [Theory]
    [InlineData(4, 0)] [InlineData(4, 2)] [InlineData(1, 4)] [InlineData(3, 0)]
    public void Lists_that_are_not_named_are_counted_as_lists_and_not_as_npcs(int lists, int people)
    {
        using var h = new Hall("Pnj" + lists + people, 150, "ElfRace a0"); var all = new List<LeveledNpc> { h.List };
        for (int i = 1; i < lists; i++)
        {
            var l = h.NewList("List" + i); all.Add(l); for (int k = 0; k <= i; k++) Hall.Add(l, h.Person($"{(i == 3 && k == 0 ? "NordRace" : "ElfRace")} b{i}{k}"));
            h.M.Actor(h.Room, h.From(h.S.F.Npc("Guard" + i).Npc, l), new Vector3(200 + 40 * i, 200, 0));
        }
        for (int i = 0; i < people; i++) h.M.Actor(h.Room, h.Person("ElfRace p" + i), new Vector3(200 + 40 * i, 320, 0));
        string One(int i) => $"{i + (i == 3 ? 0 : 1)} of the {i + 1} possible NPCs that {h.Words(all[i])} can place (ElfRace male)";
        var u = h.Use(); Assert.Equal("NotAssessed NpcHeadRoomUnmeasured", Said(u)); string who = u.Outcome.Reason!.Parts["actor"];
        if (lists == 3) { Assert.Equal($"{One(0)}, {One(1)} or {One(2)}", who); return; }
        string rest = (lists, people) switch
        {
            (4, 0) => "one from 2 other levelled lists (3 of 3 candidates in one, 3 of 4 in the other)",
            (4, 2) => "one of 2 other NPCs or one from 2 other levelled lists (3 of 3 candidates in one, 3 of 4 in the other)",
            _ => "one of 3 other NPCs",
        };
        Assert.EndsWith(" or " + rest, who, StringComparison.Ordinal);
        Assert.StartsWith(One(0) + ", ", who, StringComparison.Ordinal);
    }

    /// <summary>Four lists hold one and the same NPC, and one of them is placed twice, the second time at another scale. Each list is told with its own count, no total of people is given, and the list with two placements is
    /// one list.</summary>
    [Fact]
    public void An_npc_on_several_lists_and_a_list_placed_twice_are_not_added_up()
    {
        using var h = new Hall("Pnl", 150); var shared = h.Person("ElfRace x"); Hall.Add(h.List, shared); var lists = new List<LeveledNpc> { h.List };
        for (int i = 1; i < 4; i++)
        {
            var l = h.NewList("List" + i); lists.Add(l); Hall.Add(l, shared); for (int k = 1; k < i; k++) Hall.Add(l, h.Person($"ElfRace o{i}{k}"));
            h.M.Actor(h.Room, h.From(h.S.F.Npc("Guard" + i).Npc, l), new Vector3(200 + 40 * i, 200, 0));
        }
        h.M.Actor(h.Room, h.From(h.S.F.Npc("Again").Npc, lists[3]), new Vector3(200, 320, 0), scale: 1.2f);
        var u = h.Use(); Assert.Equal("NotAssessed NpcHeadRoomUnmeasured", Said(u)); string who = u.Outcome.Reason!.Parts["actor"];
        Assert.EndsWith(" or one from 2 other levelled lists (2 of 2 candidates in one, 3 of 3 in the other)", who, StringComparison.Ordinal);
        Assert.Equal("0 known NPCs and 5 that a levelled list may place", u.SpeaksForText); Assert.Equal(2, u.Covers.Count(x => x.StartsWith($"The records name {h.Words(lists[3])} for ", StringComparison.Ordinal)));
    }

    /// <summary>One list placed twice, at two scales: the man of NordRace is measured at the first and not at the second, so he stays open too, and the reason names the list once with all of its NPCs that are open.</summary>
    [Fact]
    public void An_npc_open_at_one_of_two_placements_of_its_list_is_open()
    {
        using var h = new Hall("Pnm", 150, "NordRace a", "ElfRace b"); h.M.Actor(h.Room, h.From(h.S.F.Npc("Second").Npc, h.List), new Vector3(240, 200, 0), scale: 1.2f);
        var u = h.Use(); Assert.Equal("NotAssessed NpcHeadRoomUnmeasured", Said(u));
        Assert.StartsWith($"2 of the 2 possible NPCs that {h.Words()} can place (", u.Outcome.Reason!.Parts["actor"], StringComparison.Ordinal);
    }

    /// <summary>Two placed actors who take their NPC from one list (LCharBanditMelee1H in 037CC6, where all 27 uses said its sentence twice): both are kept, with their references and where they start, and the list is
    /// described once. At two scales the bodies are other bodies, and each keeps its own sentence. The report's table names the list. It is one use, and a saved room says the same.</summary>
    [Theory]
    [InlineData(1f, 1)] [InlineData(1.2f, 2)]
    public void Two_actors_of_one_list_are_both_named_and_the_list_is_described_once_for_each_scale(float scale, int times)
    {
        using var h = new Hall("Pnk" + times, 150, "NordRace a", "NordRace b"); using var store = new AccessSavedRunTests.StoreDir(); var npc = h.From(h.S.F.Npc("Second").Npc, h.List);
        var two = h.M.Actor(h.Room, npc, new Vector3(240, 200, 0), scale: scale); var one = h.M.Cell(h.Room).Temporary.Concat(h.M.Cell(h.Room).Persistent).OfType<PlacedNpc>().Single(a => a.FormKey != two.Key);
        AccessSpeaksFor? whom = null; h.Uses(u => { if (AccessActors.IsToken(u.Use.ActorOrClass) && u.Use.Target == h.Chair.Key.ToString()) whom ??= u.SpeaksFor; return u; });
        string first = $"{h.Name(one.Base.FormKey)} placed as {one.FormKey}", second = $"{h.Name(npc)} placed as {two.Key}", room = $"{h.Room.EditorId} ({h.Room.Cell})";
        IReadOnlyList<string>? fresh = null;
        foreach (bool saved in new[] { false, true })
        {
            var run = AccessS2ReuseTests.Run(h.S, [h.M, h.Bar], store); Assert.Equal(saved, run.Of(h.Room.Cell.ToString()).Reused);
            var u = Assert.Single(run.Result.Uses, x => h.S.InFocus(x.Use.Target)); Assert.Equal("0 known NPCs and 2 that a levelled list may place", u.SpeaksForText);
            var said = u.Covers.Where(x => x.StartsWith($"The records name {h.Words()} for ", StringComparison.Ordinal)).ToList();
            Assert.Equal(times, said.Count); Assert.Equal(times, said.Distinct(StringComparer.Ordinal).Count());
            if (times == 1) Assert.EndsWith($" This is said of 2 placed actors: {first} and {second}. They start in {room}.", said[0], StringComparison.Ordinal);
            else { Assert.Contains(said, x => x.EndsWith($" This is said of {first} at scale 1, who starts in {room}.", StringComparison.Ordinal)); Assert.Contains(said, x => x.EndsWith($" This is said of {second} at scale 1.2, who starts in {room}.", StringComparison.Ordinal)); }
            Assert.Equal(fresh ?? u.Covers, u.Covers); fresh = u.Covers;
        }
        Assert.Equal($"{h.Words()}, 2 possible NPCs, for {first} and {second}", whom!.ListsText);
    }

    /// <summary>A list in the list, and an NPC whose own body comes from a third list. The third list is reached by two NPCs: that is no circle.</summary>
    [Fact]
    public void A_list_is_followed_through_the_lists_it_names_and_the_lists_its_npcs_take_their_bodies_from()
    {
        using var h = new Hall("Pn6", 150, "NordRace a");
        var inner = h.NewList("Inner"); var heads = h.NewList("Heads"); var empty = h.NewList("Empty");
        Hall.Add(h.List, inner.FormKey); Hall.Add(h.List, empty.FormKey); Hall.Add(inner, h.Person("NordRace b"));
        Hall.Add(heads, h.Person("ElfRace c")); Hall.Add(heads, h.Person("NordRace d"));
        Hall.Add(inner, h.From(h.Person("NordRace e"), heads)); Hall.Add(h.List, h.From(h.Person("NordRace f"), heads));
        var u = h.Use();
        Assert.Equal("NotAssessed NpcHeadRoomUnmeasured", Said(u));
        Assert.Equal($"2 of the 4 possible NPCs that {h.Words()} can place (ElfRace male)", u.Outcome.Reason!.Parts["actor"]);
    }

    /// <summary>Two lists that name one list between them: it is looked through once and is no circle.</summary>
    [Fact]
    public void A_list_two_lists_name_is_no_circle()
    {
        using var h = new Hall("Pna", 150, "NordRace a");
        var left = h.NewList("Left"); var right = h.NewList("Right"); var shared = h.NewList("Shared");
        Hall.Add(shared, h.Person("NordRace b")); foreach (var l in new[] { left, right }) { Hall.Add(l, shared.FormKey); Hall.Add(h.List, l.FormKey); }
        var u = h.Use(); Assert.Equal("Accessible", Said(u)); Assert.Contains(u.Covers, x => x.Contains("It lists 2 possible NPCs", StringComparison.Ordinal));
    }

    /// <summary>One branch that could not be followed beside one that is read and walks the way: nothing is settled from the one that was read.</summary>
    [Theory]
    [InlineData("circle of lists")] [InlineData("circle of bodies")] [InlineData("missing")] [InlineData("names nothing")] [InlineData("deleted")] [InlineData("no body")]
    public void A_branch_that_was_not_read_leaves_the_use_open_beside_one_that_was(string what)
    {
        using var h = new Hall("Pn7" + "abcdefgh"[what.Length % 8], 150, "NordRace a"); var inner = h.NewList("Inner"); string why;
        string Circle(LeveledNpc l) => $"The levelled list {h.Words()} leads through {h.Words(l)} back to {h.Words(l)} in a circle, so what it can place there is not known";
        switch (what)
        {
            case "circle of lists": Hall.Add(h.List, inner.FormKey); Hall.Add(inner, inner.FormKey); why = Circle(inner); break;
            case "circle of bodies": var self = h.From(h.Person("NordRace s"), inner); Hall.Add(inner, self); Hall.Add(h.List, self); why = Circle(inner); break;
            case "missing": var gone = new FormKey(h.M.Key, 0x7777); Hall.Add(h.List, gone); why = $"The levelled list {h.Words()} can place {gone}, which no plugin of this load order defines"; break;
            case "names nothing": Hall.Add(h.List, null); why = $"The levelled list {h.Words()} has an entry that names no NPC, so what the game takes from it is not known"; break;
            case "deleted": Hall.Add(h.List, inner.FormKey); inner.IsDeleted = true; why = $"The levelled list {inner.FormKey} is deleted by Skyrim.esm, so what the game takes from it is not known"; break;
            default: var none = h.From(h.Person("NordRace n"), inner); Hall.Add(h.List, none); why = $"The NPC {h.Name(none)} takes its race and height from the levelled list {h.Words(inner)}, which names no NPC"; break;
        }
        Unread(h, why);
    }

    [Theory]
    [InlineData(500, true)] [InlineData(501, false)]
    public void Five_hundred_npcs_are_asked_about_and_one_more_is_said_to_be_too_many(int npcs, bool read)
    {
        using var h = new Hall("Pnb" + npcs, 150, "NordRace a"); var race = h.Record(h.List.Entries![0].Data!.Reference.FormKey).Race.FormKey;
        for (int i = 1; i < npcs; i++) { var n = new Npc(h.M.NewKey(), AccessFixture.Rel) { EditorID = "N" + i, Height = 1 }; n.Race.SetTo(race); h.M.Mod.Npcs.Add(n); Hall.Add(h.List, n.FormKey); }
        if (!read) { Unread(h, $"The levelled list {h.Words()} can place more than 500 NPCs, more than this check looks through"); return; }
        var u = h.Use(); Assert.Equal("Accessible", Said(u)); Assert.Contains(u.Covers, x => x.Contains("It lists 500 possible NPCs", StringComparison.Ordinal));
    }

    /// <summary>One NPC reached through many lists: each list is two records (the list and its entry), the NPC itself one more, and the NPC named directly one more.</summary>
    [Theory]
    [InlineData(2499, true, true)] [InlineData(2500, false, false)]
    public void Five_thousand_records_are_followed_and_one_more_is_said_to_be_too_many_records_and_not_too_many_npcs(int lists, bool direct, bool read)
    {
        using var h = new Hall("Pnc" + lists, 150); var one = h.Person("NordRace a"); if (direct) Hall.Add(h.List, one);
        for (int i = 0; i < lists; i++) { var l = h.NewList("L" + i); Hall.Add(l, one); Hall.Add(h.List, l.FormKey); }
        if (!read) { Unread(h, $"The NPCs the levelled list {h.Words()} can place are reached through more than 5,000 records, more than this check looks through"); return; }
        Assert.Equal("Accessible", Said(h.Use()));
    }

    /// <summary>The chair's owner starts in a closed room and has a body that was not measured; the guard in the hall has the measured one. Under a beam the use is asked about the owner's room too and stays open, as it does for such a body in the
    /// hall. With no beam it is settled. Either way the owner is not traced, the use says whose walk was not followed, and moving the owner alone from one closed room to another changes nothing of the answer.</summary>
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void An_owner_who_starts_in_another_room_is_asked_about_for_head_room_alone_and_is_said_to_be_untraced(bool beam)
    {
        string At(string place)
        {
            string tag = "Pn8" + place[0] + (beam ? "b" : "n"); using var h = new Hall(tag, beam ? 150 : float.NaN, "NordRace a");
            foreach (var other in new[] { "Attic", "Cellar" }) if (other != place) RealShapes.Plain(h.S, other);
            var owner = h.Person("ElfRace o"); h.M.Actor(RealShapes.Plain(h.S, place), owner, new Vector3(152, 136, 0)); Own(h, owner);
            var u = h.Use(); Assert.Equal(beam ? "NotAssessed NpcHeadRoomUnmeasured" : "Accessible", Said(u)); Assert.Single(u.NotTraced);
            Assert.Contains(u.Covers, x => x.StartsWith($"{h.Name(owner)} owns {h.S.Name(h.Chair)} and starts in ", StringComparison.Ordinal) && x.Contains(place, StringComparison.Ordinal)
                                           && x.EndsWith((beam ? $"The walk of {h.Name(owner)} from there was not followed, so this result says nothing about that walk." : $"No package or quest alias read in this scan sends {h.Name(owner)} there for this action. The way from there is not assessed: {u.NamedElsewhere.Single().Why?.Sentence}"), StringComparison.Ordinal));
            // the owner is whom the room is not known for, by name, under the beam's lowest part; the way is not the owner's
            if (beam) Assert.Equal((h.Name(owner), "158"), (u.Outcome.Reason!.Parts["holder"], u.Outcome.Reason.Parts["height"]));
            return System.Text.RegularExpressions.Regex.Replace(u.Outcome.Reason?.Sentence ?? "", @" \([0-9A-Fa-f]{6}:[^)]+\)", "").Replace(tag, "", StringComparison.Ordinal);
        }
        string cellar = At("Cellar"); Assert.Equal(beam, cellar.Length > 0); Assert.Equal(cellar, At("Attic")); if (beam) Assert.Contains(" above the navmesh on the way to Chair. Chair belongs to ElfRaceo. Whether ElfRaceo can get under ", cellar, StringComparison.Ordinal);
    }

    internal static void Own(Hall h, FormKey owner) => h.M.Cell(h.Room).Temporary.Concat(h.M.Cell(h.Room).Persistent).OfType<PlacedObject>().Single(o => o.FormKey == h.Chair.Key).Owner.SetTo(owner);

    /// <summary>A sitter who starts in a closed cellar and whose own task is the chair has a row of its own, and the room's use says so with why it is not assessed there. A row for another action on the same
    /// chair is no row of this one.</summary>
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void A_named_npc_has_its_own_row_only_where_the_action_is_the_same(bool other)
    {
        using var h = new Hall("Pn9" + (other ? "b" : "a"), 150, "NordRace a"); var cellar = RealShapes.Plain(h.S, "Cellar");
        var (npc, _) = h.S.F.Npc("Sitter", h.Chair); h.Record(npc).Race.SetTo(FormKey.Factory("013746:Skyrim.esm")); h.Record(npc).Height = 1; h.M.Actor(cellar, npc, new Vector3(152, 136, 0));
        var all = h.Uses(u => other && !AccessActors.IsToken(u.Use.ActorOrClass) ? u with { Use = u.Use with { Action = "reach" } } : u);
        var u = all.Single(x => AccessActors.IsToken(x.Use.ActorOrClass)); var named = all.Single(x => !AccessActors.IsToken(x.Use.ActorOrClass));
        Assert.Equal(AccessOutcomeKind.NotAssessed, named.Outcome.Kind);
        string end = other ? $"The way from there is not assessed: {u.NamedElsewhere.SingleOrDefault()?.Why?.Sentence}" : $"{h.Name(npc)} has a row of its own; it is not assessed there: {named.Outcome.Reason!.Sentence}";
        Assert.Contains(u.Covers, x => x.StartsWith($"{h.Name(npc)} is named for {h.S.Name(h.Chair)} by ", StringComparison.Ordinal) && x.EndsWith(end, StringComparison.Ordinal));
    }

    /// <summary>Two packages of one NPC who starts elsewhere, one row assessed and the other not: both are reported.</summary>
    [Fact]
    public void Every_row_of_a_named_npc_is_reported_where_two_packages_have_two_answers()
    {
        var why = NotAssessedReason.Of(NotAssessedCode.NpcNoStart, ("target", "Chair"), ("place", "Hall"));
        var many = (IReadOnlyList<(string?, AccessOutcome)>)[("Eat", new(AccessOutcomeKind.Lost, AccessStep.OnTheWay)), ("Sleep", new(AccessOutcomeKind.NotAssessed, AccessStep.OnTheWay, why))];
        Assert.Equal($"Ann is named for Chair by Eat and starts in Yard. Ann has 2 rows of its own. Through Eat it is assessed there. Through Sleep it is not assessed there: {why.Sentence}", AccessSentences.DoesNotCover("Ann", "Chair", "Yard", false, "Eat", many, atLoad: AccessAtLoad.On).Text);
        Assert.Equal("Ann owns Chair; no placement of Ann was read. This result says nothing about Ann.", AccessSentences.DoesNotCover("Ann", "Chair", null, true, null, []).Text);
    }

    /// <summary>A row of a named NPC that was not measured, because the mods change when the target is there, is not called assessed: it gives the reason the walk of an NPC without a row gives, whatever its other rows say.
    /// The rows are made by hand: a scan leaves such a target out before it has a use (<see cref="AccessOrderReadTests"/>), and only a saved result can hold one.</summary>
    [Theory]
    [InlineData("StateChanged", "a row of its own; it {changed}")]
    [InlineData("StateChanged, StateChanged", "2 rows of its own. Through P0 it {changed} Through P1 it {changed}")]
    [InlineData("Accessible, StateChanged", "2 rows of its own. Through P0 it is assessed there. Through P1 it {changed}")]
    [InlineData("NotAssessed, StateChanged", "2 rows of its own. Through P0 it is not assessed there: {why} Through P1 it {changed}")]
    [InlineData("NotAssessed", "a row of its own; it is not assessed there: {why}")] [InlineData("Lost", "a row of its own; it is assessed there.")]
    public void A_row_that_was_not_measured_because_the_target_changes_is_not_called_assessed(string rows, string said)
    {
        var why = NotAssessedReason.Of(NotAssessedCode.NpcNoStart, ("target", "Chair"), ("place", "Hall"));
        const string changed = "was not measured, because these mods change when Chair is there: they switch it off or tie it to another object. Whether Ann gets there depends on whether Chair is there at that time.";
        (string?, AccessOutcome)[] own = [.. rows.Split(", ").Select(Enum.Parse<AccessOutcomeKind>).Select((k, i) => ((string?)$"P{i}", new AccessOutcome(k, AccessStep.OnTheWay, k == AccessOutcomeKind.NotAssessed ? why : null)))];
        Assert.Equal("Ann is named for Chair by Eat and starts in Yard. Ann has " + said.Replace("{changed}", changed).Replace("{why}", why.Sentence), AccessSentences.DoesNotCover("Ann", "Chair", "Yard", false, "Eat", own, atLoad: AccessAtLoad.On).Text);
        // no answer about the switch is never worded as on
        Assert.StartsWith("Ann is named for Chair by Eat and is placed in Yard. ", AccessSentences.DoesNotCover("Ann", "Chair", "Yard", false, "Eat", own).Text, StringComparison.Ordinal);
    }

    /// <summary>A list known to hold no NPC: alone, there is nobody to judge the use for; beside a local NPC, that one is judged and the result says both.</summary>
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void A_list_known_to_be_empty_settles_nothing_and_is_said(bool local)
    {
        using var h = new Hall("Pne" + (local ? "b" : "a"), 150); if (local) h.M.Actor(h.Room, h.Person("NordRace a"), new Vector3(300, 320, 0));
        var u = h.Use(); string both = $"The records name {h.Words()} for {h.S.Name(h.Chair)}; the list holds no NPC";
        Assert.Equal(local ? "Accessible" : "NotAssessed NpcListEmpty", Said(u));
        Assert.Contains(u.Covers, x => x.StartsWith(both, StringComparison.Ordinal)); Assert.Equal((int?)(local ? 1 : 0), u.SpeaksFor);
        if (!local) Assert.StartsWith(both, u.Outcome.Reason!.Sentence, StringComparison.Ordinal);
    }

    /// <summary>What a saved run is told apart by for the room: a member more, an entry that names nothing, and a list deleted against one that is empty are four different inputs, and each makes the room one to
    /// judge again.</summary>
    [Fact]
    public void A_list_that_gains_a_member_or_loses_an_entry_or_is_deleted_changes_the_rooms_inputs()
    {
        static (IReadOnlyList<string> Lines, AccessOrderRead Read, FormKey Room, Hall H) Read(string how)
        {
            var h = new Hall("Pnd", 150, how is "empty" or "deleted" ? [] : ["NordRace a"]); var elf = h.Person("ElfRace z");
            if (how == "member") Hall.Add(h.List, elf); if (how == "nothing") Hall.Add(h.List, null); if (how == "deleted") h.List.IsDeleted = true;
            var (view, read) = AccessRoomsReadingTests.Open(h.S, [h.M, h.Bar], null);
            return (AccessRoomsReading.Digest(view, h.Room.Cell.ToString()), read, h.Room.Cell, h);
        }
        var all = new[] { "one", "member", "nothing", "empty", "deleted" }.Select(Read).ToList(); var same = Read("one");
        try
        {
            Assert.Empty(AccessRoomsReading.Differences(all[0].Lines, same.Lines)); Assert.Empty(all[0].Read.RoomsWhereBodiesDiffer(same.Read));
            for (int i = 0; i < all.Count; i++)
                for (int j = i + 1; j < all.Count; j++)
                {
                    Assert.NotEmpty(AccessRoomsReading.Differences(all[i].Lines, all[j].Lines));
                    Assert.Equal([all[i].Room], all[i].Read.RoomsWhereBodiesDiffer(all[j].Read));
                }
        }
        finally { foreach (var x in all.Append(same)) x.H.Dispose(); }
    }
}
