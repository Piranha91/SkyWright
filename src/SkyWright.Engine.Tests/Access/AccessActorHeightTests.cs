using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access;

// Each placed actor's height as the order reader gives it (plan 13.55 (3)): the race's height for the NPC's sex times the NPC
// record's own height, from the winning records of the view's plugins, each part named by plugin and record; the placed
// reference's scale kept apart; a template followed only where the record's traits flag says so; a levelled actor, a template
// that cannot be followed and a race no plugin defines are "not read" with one sentence, never 1.0.
public class AccessActorHeightTests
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

    static FormKey Race(FixturePlugin p, string edid, float male, float female)
    {
        var r = new Race(p.NewKey(), AccessFixture.Rel) { EditorID = edid, Height = new GenderedItem<float>(male, female) };
        p.Mod.Races.Add(r);
        return r.FormKey;
    }

    static FormKey Person(AccessFixture f, string name, FormKey race, float height, bool female = false)
    {
        var (k, _) = f.Npc(name);
        var n = NpcOf(f.Master, k);
        n.Race.SetTo(race); n.Height = height;
        if (female) n.Configuration.Flags |= NpcConfiguration.Flag.Female;
        return k;
    }

    [Fact]
    public void Each_actor_reads_its_race_height_for_its_sex_times_its_own_height_with_sources_and_scale_apart()
    {
        var f = new AccessFixture("Ah");
        var room = f.Room("Hall"); var m = f.Master;
        m.Navmesh(room, NavShape.Grid(0, 0, 512, 512, 0));
        var nord = Race(m, "AhNordRace", 1.03f, 0.97f);
        var tall = Person(f, "TallMan", nord, 1.3f);
        var small = Person(f, "SmallWoman", nord, 0.9f, female: true);
        var otherRace = Race(m, "AhOtherRace", 1.2f, 1.2f);
        // a template that supplies traits: race, sex and height come from the template, not from the record's own fields
        var heir = Person(f, "Heir", otherRace, 2.0f);
        var hn = NpcOf(m, heir); hn.Template = new FormLinkNullable<INpcSpawnGetter>(small); hn.Configuration.TemplateFlags = NpcConfiguration.TemplateFlag.Traits;
        // a template without the traits flag: the record's own race and height stand
        var own = Person(f, "OwnTraits", otherRace, 1.1f);
        NpcOf(m, own).Template = new FormLinkNullable<INpcSpawnGetter>(small);
        // a levelled actor: the traits come from a levelled list the game picks from when it loads
        var list = new LeveledNpc(m.NewKey(), AccessFixture.Rel) { EditorID = "AhBandits" };
        m.Mod.LeveledNpcs.Add(list);
        var levelled = Person(f, "Bandit", nord, 1.0f);
        var ln = NpcOf(m, levelled); ln.Template = new FormLinkNullable<INpcSpawnGetter>(list.FormKey); ln.Configuration.TemplateFlags = NpcConfiguration.TemplateFlag.Traits;
        // a race no plugin defines
        var lost = Person(f, "Lost", new FormKey(m.Key, 0x7777), 1.0f);

        var aTall = m.Actor(room, tall, new Vector3(100, 100, 0));
        var aScaled = m.Actor(room, tall, new Vector3(200, 100, 0));
        m.Cell(room).Persistent.OfType<PlacedNpc>().Single(x => x.FormKey == aScaled.Key).Scale = 1.3f;
        var aSmall = m.Actor(room, small, new Vector3(300, 100, 0));
        var aHeir = m.Actor(room, heir, new Vector3(100, 200, 0));
        var aOwn = m.Actor(room, own, new Vector3(200, 200, 0));
        var aLevelled = m.Actor(room, levelled, new Vector3(300, 200, 0));
        var aLost = m.Actor(room, lost, new Vector3(100, 300, 0));
        // a later plugin overrides the tall man's own height: the combined order reads the later record, the master alone its own
        var later = f.Plugin("Later");
        later.Mod.Npcs.Add(new Npc(tall, AccessFixture.Rel) { EditorID = "AhTallMan", Race = new FormLink<IRaceGetter>(nord), Height = 1.1f });

        using var o = new Opened(f, m, later);
        var v = o.Read.ViewOf(room.Cell, o.Read.Combined);
        var inputs = o.Read.SceneInputs(v).ToDictionary(i => i.Ref.FormKey);
        AccessActorHeight H(FixtureRef a) => Assert.IsType<AccessActorHeight>(inputs[a.Key].ActorHeight);

        // male race height times the winning record's own height; each source names its record and plugin
        var t = H(aTall);
        Assert.Null(t.NotReadWhy);
        Assert.Equal(1.03f, t.RaceHeight!.Value, 4); Assert.Equal(1.1f, t.OwnHeight!.Value, 4);
        Assert.Equal("AhNordRace (" + nord + ") from AhMaster.esm, male height", t.RaceSource);
        Assert.Equal("AhTallMan (" + tall + ") from AhLater.esp", t.OwnSource);
        Assert.Equal(1f, t.PlacedScale);
        Assert.Equal(1.03f * 1.1f, inputs[aTall.Key].ActorHeightFactor!.Value, 4);
        // the placed scale stays in its own field and is never multiplied into the factor
        var sc = H(aScaled);
        Assert.Equal(1.3f, sc.PlacedScale, 4);
        Assert.Equal(1.03f * 1.1f, sc.Factor!.Value, 4);
        Assert.Equal(1.03f * 1.1f, inputs[aScaled.Key].ActorHeightFactor!.Value, 4);
        // female race height, own height 0.9
        var s = H(aSmall);
        Assert.Equal(0.97f, s.RaceHeight!.Value, 4); Assert.Equal(0.9f, s.OwnHeight!.Value, 4);
        Assert.Equal("AhNordRace (" + nord + ") from AhMaster.esm, female height", s.RaceSource);
        // the race's record and the sex the heights were read for: a woman has other records' body than a man of the same height
        Assert.Equal((nord, "AhNordRace", AccessNpcSex.Male), (t.Race!.Value, t.RaceName!, t.Sex!.Value));
        Assert.Equal((nord, "AhNordRace", AccessNpcSex.Female), (s.Race!.Value, s.RaceName!, s.Sex!.Value));
        // traits from the template: the template's race, sex and height, named by the template's record
        var h = H(aHeir);
        Assert.Equal(0.97f, h.RaceHeight!.Value, 4); Assert.Equal(0.9f, h.OwnHeight!.Value, 4);
        Assert.Equal("AhSmallWoman (" + small + ") from AhMaster.esm", h.OwnSource);
        // a template without the traits flag leaves the record's own race and height
        var ow = H(aOwn);
        Assert.Equal(1.2f, ow.RaceHeight!.Value, 4); Assert.Equal(1.1f, ow.OwnHeight!.Value, 4);
        // a levelled actor and a missing race: not read, with one sentence, never 1.0
        foreach (var (a, words) in new[] { (aLevelled, "levelled list AhBandits"), (aLost, "race " + new FormKey(m.Key, 0x7777)) })
        {
            var n = H(a);
            Assert.NotNull(n.NotReadWhy); Assert.Contains(words, n.NotReadWhy);
            Assert.EndsWith("so its height is not read.", n.NotReadWhy);
            Assert.Null(n.RaceHeight); Assert.Null(n.OwnHeight); Assert.Null(n.Factor); Assert.Null(n.Race); Assert.Null(n.Sex);
            Assert.Null(inputs[a.Key].ActorHeightFactor);
        }
        // a reference that is not an actor carries no height
        Assert.All(inputs.Values.Where(i => i.Ref.RecordType != "PlacedNpc"), i => Assert.Null(i.ActorHeight));

        // the master alone reads the master's own record of the tall man
        var mv = o.Read.ViewOf(room.Cell, o.Read.BaselineOf(0));
        var mt = o.Read.SceneInputs(mv).Single(i => i.Ref.FormKey == aTall.Key).ActorHeight!;
        Assert.Equal(1.3f, mt.OwnHeight!.Value, 4);
        Assert.Equal("AhTallMan (" + tall + ") from AhMaster.esm", mt.OwnSource);
    }
}
