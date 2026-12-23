using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access;

// Whom a use by the room's NPCs speaks for (plan 13.70 (3), (4)): the actors the records tie to it, placed in the room and
// there when it loads, the actors of the NPC that owns the target, and the actors a package or alias names for it, wherever
// they stand; creatures and mannequins listed apart as not judged; what the records do not let the reader tell is "not read"
// with one sentence; nobody else is claimed.
public class AccessSpeaksForTests
{
    sealed class Opened : IDisposable
    {
        public readonly FixtureOrder Order; public readonly List<ISkyrimModGetter> Mods = new(); public readonly AccessOrderRead Read;
        public Opened(AccessFixture f, params FixturePlugin[] order)
        {
            Order = f.Write();
            foreach (var p in order) Mods.Add(SkyrimMod.CreateFromBinaryOverlay(Order.Paths[p.Key], AccessFixture.Rel));
            Read = AccessOrderRead.Walk(Mods, order.Select(p => p.FileName).ToList());
        }
        public void Dispose() { foreach (var m in Mods) (m as IDisposable)?.Dispose(); Order.Dispose(); }
    }

    static Npc NpcOf(FixturePlugin p, FormKey k) => p.Mod.Npcs.Single(n => n.FormKey == k);

    [Fact]
    public void A_use_by_the_rooms_npcs_lists_the_actors_the_records_tie_to_it_with_creatures_and_mannequins_apart()
    {
        var f = new AccessFixture("Sf");
        var hall = f.Room("Hall"); var yard = f.Room("Yard"); var m = f.Master;
        m.Navmesh(hall, NavShape.Grid(0, 0, 512, 512, 0));
        m.Navmesh(yard, NavShape.Grid(0, 0, 512, 512, 0));
        var npcType = m.NewKey();
        m.Mod.Keywords.Add(new Keyword(npcType, AccessFixture.Rel) { EditorID = "ActorTypeNPC" });
        FormKey Race(string edid, bool humanoid)
        {
            var r = new Race(m.NewKey(), AccessFixture.Rel) { EditorID = edid, Height = new GenderedItem<float>(1.03f, 1f) };
            if (humanoid) r.Keywords = new ExtendedList<IFormLinkGetter<IKeywordGetter>> { new FormLink<IKeywordGetter>(npcType) };
            m.Mod.Races.Add(r);
            return r.FormKey;
        }
        var nord = Race("SfNordRace", humanoid: true);
        var goatRace = Race("SfGoatRace", humanoid: false);
        var manakin = Race("ManakinRace", humanoid: true);
        FormKey Person(string name, FormKey race, params FixtureRef[] targets)
        {
            var (k, _) = f.Npc(name, targets);
            NpcOf(m, k).Race.SetTo(race); NpcOf(m, k).Height = 1f;
            return k;
        }
        var chairBase = f.Chair();
        var chair = m.Place(hall, chairBase, new Vector3(256, 256, 0));
        var guildChair = m.Place(hall, chairBase, new Vector3(128, 256, 0));
        var ann = m.Actor(hall, Person("Ann", nord), new Vector3(100, 100, 0));
        var goat = m.Actor(hall, Person("Goat", goatRace), new Vector3(150, 100, 0));
        var dummy = m.Actor(hall, Person("Dummy", manakin), new Vector3(200, 100, 0));
        // a levelled actor: the game picks its NPC when it loads, so its kind is not read
        var list = new LeveledNpc(m.NewKey(), AccessFixture.Rel) { EditorID = "SfBandits" };
        m.Mod.LeveledNpcs.Add(list);
        var banditNpc = Person("Bandit", nord);
        var bn = NpcOf(m, banditNpc); bn.Template = new FormLinkNullable<INpcSpawnGetter>(list.FormKey); bn.Configuration.TemplateFlags = NpcConfiguration.TemplateFlag.Traits;
        var bandit = m.Actor(hall, banditNpc, new Vector3(250, 100, 0));
        // an actor not there when the room loads is not spoken for
        var gone = m.Actor(hall, Person("Gone", nord), new Vector3(300, 100, 0));
        m.Cell(hall).Persistent.OfType<PlacedNpc>().Single(x => x.FormKey == gone.Key).SkyrimMajorRecordFlags |= SkyrimMajorRecord.SkyrimMajorRecordFlag.InitiallyDisabled;
        // the chair's owner, placed in another room
        var bobNpc = Person("Bob", nord);
        var bob = m.Actor(yard, bobNpc, new Vector3(100, 100, 0));
        m.Cell(hall).Temporary.OfType<PlacedObject>().Single(x => x.FormKey == chair.Key).Owner.SetTo(bobNpc);
        // an NPC whose package names the chair, placed in another room
        var cat = m.Actor(yard, Person("Cat", nord, chair), new Vector3(200, 100, 0));
        // an actor placed in another room whom no record ties to the chair: not claimed
        var dan = m.Actor(yard, Person("Dan", nord), new Vector3(300, 100, 0));
        // a chair owned by a faction
        var guild = new Faction(m.NewKey(), AccessFixture.Rel) { EditorID = "SfGuild" };
        m.Mod.Factions.Add(guild);
        m.Cell(hall).Temporary.OfType<PlacedObject>().Single(x => x.FormKey == guildChair.Key).Owner.SetTo(guild.FormKey);

        using var o = new Opened(f, m);
        var v = o.Read.ViewOf(hall.Cell, o.Read.Combined);
        var uses = o.Read.Population(v, o.Read.NamedTargets()).Uses;
        AccessSpeaksFor Of(FixtureRef t) => Assert.IsType<AccessSpeaksFor>(uses.Single(u => u.Use.Target == t.Key.ToString() && u.Use.ActorOrClass == AccessActors.NpcsInRoom).SpeaksFor);

        var s = Of(chair);
        AccessSpokenFor A(FixtureRef a) => s.Actors.Single(x => x.Actor == a.Key.ToString());
        Assert.Equal(new[] { ann, goat, dummy, bandit, bob, cat }.Select(a => a.Key.ToString()).Order(StringComparer.Ordinal), s.Actors.Select(a => a.Actor));
        Assert.Equal(AccessSpokenForKind.Npc, A(ann).Kind); Assert.Equal("placed in the room", A(ann).Tie);
        Assert.Equal($"SfAnn ({ann.Base})", A(ann).Name);
        Assert.Equal(1.03f, A(ann).Height!.RaceHeight!.Value, 4);
        Assert.Equal(AccessSpokenForKind.Creature, A(goat).Kind);
        Assert.Equal(AccessSpokenForKind.Mannequin, A(dummy).Kind);
        Assert.Equal(AccessSpokenForKind.NotRead, A(bandit).Kind);
        Assert.Contains("levelled list SfBandits", A(bandit).NotReadWhy);
        Assert.EndsWith("so whether it is an NPC, a creature or a mannequin is not read.", A(bandit).NotReadWhy);
        Assert.Equal(AccessSpokenForKind.Npc, A(bob).Kind); Assert.Equal("owner of the target", A(bob).Tie);
        Assert.Equal(AccessSpokenForKind.Npc, A(cat).Kind); Assert.Equal("SfCatUse0", A(cat).Tie);
        Assert.Equal(3, s.Npcs.Count()); Assert.Equal(2, s.NotJudged.Count()); Assert.Single(s.NotRead);
        Assert.StartsWith("For the 3 NPCs the records tie to it: ", s.Text);
        Assert.Contains("not judged: SfGoat (" + goat.Base + ") (a creature), SfDummy (" + dummy.Base + ") (a mannequin)", s.Text);
        Assert.EndsWith("NPCs who come through a door and whom no record names are not claimed.", s.Text);
        Assert.DoesNotContain(s.Actors, a => a.Actor == gone.Key.ToString() || a.Actor == dan.Key.ToString());

        // a faction owner is not read, with one sentence naming the faction
        var g = Of(guildChair);
        var fo = Assert.Single(g.NotRead, a => a.Actor == "-");
        Assert.Equal("owner of the target", fo.Tie);
        Assert.Equal($"the faction SfGuild ({guild.FormKey})", fo.Name);
        Assert.Equal($"SfChair ({guildChair.Key}) is owned by the faction SfGuild ({guild.FormKey}), whose members the reader does not list, so whom this use speaks for among them is not read.", fo.NotReadWhy);
        Assert.Equal(new[] { ann, goat, dummy, bandit }.Select(a => a.Key.ToString()).Order(StringComparer.Ordinal), g.Actors.Where(a => a.Actor != "-").Select(a => a.Actor));

        // the player's use and the use named for one actor speak for no list
        Assert.All(uses.Where(u => u.Use.ActorOrClass != AccessActors.NpcsInRoom), u => Assert.Null(u.SpeaksFor));
        Assert.Contains(uses, u => u.Use.ActorOrClass == cat.Key.ToString());

        // the room's check inputs carry the list
        Assert.Contains("\"speaksFor\"", AccessJson.Write(uses.Single(u => u.Use.Target == chair.Key.ToString() && u.Use.ActorOrClass == AccessActors.NpcsInRoom)));
    }
}
