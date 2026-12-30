using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using SkyWright.TestKit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>Actors the records send to an object from wherever they stand.</summary>
static class LinkedActors
{
    /// <summary>An actor in <paramref name="room"/> whose placed reference is linked to <paramref name="to"/>, and whose package takes from its template that it goes where the link leads: a skeever, or a person. Every other race of
    /// the master is a playable one with a person's body.</summary>
    internal static (Npc Npc, PlacedNpc Placed, Package Act, Package Template) Linked(this Scene s, FixtureRoom room, FormKey to, bool person = false)
    {
        var m = s.F.Master; static void Body(Race r, string name)
        {
            ModelBehavior g = new() { File = $@"Actors\{name}.hkx" }; SimpleModel b = new() { File = $@"Actors\{name}.nif" };
            r.BehaviorGraph = new GenderedItem<ModelBehavior?>(g, g.DeepCopy()); r.SkeletalModel = new GenderedItem<SimpleModel?>(b, b.DeepCopy());
        }
        var (npc, _) = s.F.Npc(person ? "Farmer" : "Skeever"); foreach (var r in m.Mod.Races.Where(r => r.EditorID != "SkeeverRace")) { r.Flags |= Race.Flag.Playable; Body(r, "person"); }
        var template = new Package(m.NewKey(), AccessFixture.Rel) { EditorID = "ActTemplate", ScheduleHour = -1 }; template.Data[0] = new PackageDataTarget { Name = "T", Target = new PackageTargetLinkedReference() }; m.Mod.Packages.Add(template);
        var act = new Package(m.NewKey(), AccessFixture.Rel) { EditorID = "Act", ScheduleHour = -1 }; act.PackageTemplate.SetTo(template.FormKey); m.Mod.Packages.Add(act);
        var its = (Npc)m.Mod.Npcs.Single(n => n.FormKey == npc); its.Packages.Add(new FormLink<IPackageGetter>(act.FormKey));
        if (!person)
        {
            var animal = new Keyword(m.NewKey(), AccessFixture.Rel) { EditorID = "ActorTypeAnimal" }; m.Mod.Keywords.Add(animal);
            var race = new Race(m.NewKey(), AccessFixture.Rel) { EditorID = "SkeeverRace", Height = new GenderedItem<float>(1f, 1f), Keywords = [new FormLink<IKeywordGetter>(animal.FormKey)] }; Body(race, "skeever"); m.Mod.Races.Add(race); its.Race.SetTo(race.FormKey);
        }
        var put = m.Actor(room, npc, new(300, 300, 0)); var placed = m.Cell(room).Persistent.Concat(m.Cell(room).Temporary).OfType<PlacedNpc>().Single(x => x.FormKey == put.Key);
        var link = new LinkedReferences(); link.Reference.SetTo(to); placed.LinkedReferences.Add(link);
        return (its, placed, act, template);
    }
}
