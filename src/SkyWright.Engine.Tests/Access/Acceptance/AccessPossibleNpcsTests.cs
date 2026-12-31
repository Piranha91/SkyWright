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
            var r = AccessJson.Read<AccessCheckResult>(AccessJson.Write(NpcAccessCheck.Run(S.Input(Cal.Test, [M, Bar]))));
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

    static string Listed(Hall h, string rest) => $"The records name {h.Words()} for {h.S.Name(h.Chair)}. It lists {rest}";
    static string OneOfThem(Hall h) => $"Which of them is there when the cell loads, and whether that one walks to {h.S.Name(h.Chair)}, is not established.";
    static string OneBody(Hall h) => $"The game picks one from a levelled list, so which body it has when the cell loads, and whether it then walks to {h.S.Name(h.Chair)}, is not established.";
    const string Compared = "compared with the bodies the lab measured.";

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

    internal static void Own(Hall h, FormKey owner) => h.M.Cell(h.Room).Temporary.Concat(h.M.Cell(h.Room).Persistent).OfType<PlacedObject>().Single(o => o.FormKey == h.Chair.Key).Owner.SetTo(owner);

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
