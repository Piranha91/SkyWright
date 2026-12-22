using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Plan 13.18 (1): a use's origin slot holds the package's form key (the contract of AccessUse), and the package's readable name
// travels beside it. Identity is carried whole through the order reader, the arm hash of a use's inputs, the check, its result
// and a save and load of that result.

public class AccessS2IdentityTests
{
    /// <summary>A package of <paramref name="plugin"/> (new, or overriding <paramref name="key"/>) whose one target is
    /// <paramref name="target"/>.</summary>
    static Package Package(FixturePlugin plugin, FormKey key, string editorId, FixtureRef target)
    {
        var pk = new Package(key, AccessFixture.Rel) { EditorID = editorId, ScheduleHour = -1 };
        var ts = new PackageTargetSpecificReference(); ts.Reference.SetTo(target.Key);
        pk.Data[0] = new PackageDataTarget { Name = "Target", Target = ts };
        plugin.Mod.Packages.Add(pk);
        return pk;
    }

    /// <summary><paramref name="plugin"/>'s version of the NPC base <paramref name="npc"/> with exactly these packages.</summary>
    static void Packages(Scene s, FixturePlugin plugin, FormKey npc, params FormKey[] packages)
    {
        var o = new Npc(npc, AccessFixture.Rel) { EditorID = s.F.Master.Mod.Npcs.Single(n => n.FormKey == npc).EditorID };
        foreach (var p in packages) o.Packages.Add(new FormLink<IPackageGetter>(p));
        plugin.Mod.Npcs.Add(o);
    }

    /// <summary>The use's identity with labels, or what stands in its origin slot when that is not an identity's form key.</summary>
    static string Id(Scene s, AccessUse u)
    {
        try { return s.Sub(AccessIdentity.Use(u)); }
        catch (ArgumentException) { return $"no identity: origin '{u.OriginOrPackage}'"; }
    }

    static AccessOrderRead Walk(Scene s, IReadOnlyList<FixturePlugin> plugins)
    {
        var mods = plugins.Select(p => (ISkyrimModGetter)SkyrimMod.CreateFromBinaryOverlay(s.Order.Paths[p.Key], AccessFixture.Rel)).ToList();
        foreach (var m in mods) if (m is IDisposable d) s.Opened.Add(d);
        return AccessOrderRead.Walk(mods, plugins.Select(p => p.FileName).ToList());
    }

    /// <summary>The named NPC uses of <paramref name="chair"/> a set of the walk's plugins reads: identity (labels substituted)
    /// and readable origin, one line each, sorted.</summary>
    static string Named(Scene s, AccessOrderRead read, AccessOrderRead.PluginSet set, FixtureRoom room, FixtureRef chair) =>
        string.Concat(read.Population(read.ViewOf(room.Cell, set), read.NamedTargets(set)).Uses
                          .Where(u => u.Use.Kind == AccessCheckKind.NpcAccess && u.Use.OriginOrPackage is not null && u.Use.Target == chair.Key.ToString())
                          .Select(u => $"  {Id(s, u.Use)} named {s.Sub(u.OriginName ?? "nothing")}\n").Order(StringComparer.Ordinal));

    static string Inputs(Scene s, AccessOrderRead read, AccessOrderRead.PluginSet set, FixtureRoom room, FixtureRef chair) =>
        s.Sub(AccessArmCompare.UseInputs(read, read.NamedTargets(set), set)(read.ViewOf(room.Cell, set).Of(chair.Key)!) ?? "none");

    [Fact]
    public void Two_packages_with_one_name_on_one_chair_are_two_identities_through_the_reader_the_check_and_a_save_and_load()
    {
        // The master's cook has a package naming chair01; Guests gives the cook a second package with the same editor id,
        // naming the same chair.
        var s = new Scene("S2i1");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var (cook, packs) = s.F.Npc("Cook", chair);
        s.L(s.F.Master.Actor(hall, cook, new Vector3(256, 256, 0)), "cook");
        s.L(packs[0], "first task");
        var guests = s.F.Plugin("Guests");
        var second = Package(guests, guests.NewKey(), s.F.Master.Mod.Packages.Single(p => p.FormKey == packs[0]).EditorID!, chair);
        s.L(second.FormKey, "second task");
        Packages(s, guests, cook, packs[0], second.FormKey);
        var read = Walk(s, [s.F.Master, guests]);
        var reader = Named(s, read, read.Combined, hall, chair);
        var run = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, guests]));
        var mine = run.Uses.Where(u => u.Use.OriginOrPackage is not null).ToList();
        string check = string.Concat(mine.Select(u => $"  {Id(s, u.Use)} named {s.Sub(u.OriginName ?? "nothing")}\n").Order(StringComparer.Ordinal));
        var back = AccessJson.Read<List<AccessUseResult>>(AccessJson.Write(mine));
        string loaded = string.Concat(back.Select(u => $"  {Id(s, u.Use)} named {s.Sub(u.OriginName ?? "nothing")}\n").Order(StringComparer.Ordinal));
        const string both = "  NPC-ACCESS|sit|chair01|cook|first task named S2i1CookUse0\n  NPC-ACCESS|sit|chair01|cook|second task named S2i1CookUse0\n";
        Assert.Equal("reader\n" + both + "check\n" + both + "saved and loaded\n" + both, "reader\n" + reader + "check\n" + check + "saved and loaded\n" + loaded);
    }

    [Fact]
    public void Switching_the_package_without_changing_its_name_changes_the_identity_and_a_rename_changes_only_the_text()
    {
        // The master's cook has a package naming chair01. Swap gives the cook another package with the same editor id and the
        // same target instead; Rename (a second scene) renames the master's package.
        string Arms(bool swap)
        {
            var s = new Scene(swap ? "S2i2" : "S2i3");
            using var _s = s;
            var hall = s.BuildHall();
            var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
            var (cook, packs) = s.F.Npc("Cook", chair);
            s.L(s.F.Master.Actor(hall, cook, new Vector3(256, 256, 0)), "cook");
            s.L(packs[0], "first task");
            string name = s.F.Master.Mod.Packages.Single(p => p.FormKey == packs[0]).EditorID!;
            var edit = s.F.Plugin(swap ? "Swap" : "Rename");
            if (swap) { var other = Package(edit, edit.NewKey(), name, chair); s.L(other.FormKey, "other task"); Packages(s, edit, cook, other.FormKey); }
            else Package(edit, packs[0], name + "Renamed", chair);
            var read = Walk(s, [s.F.Master, edit]);
            var before = new AccessOrderRead.PluginSet("without", new HashSet<int> { 0 });
            bool sameInputs = Inputs(s, read, before, hall, chair) == Inputs(s, read, read.Combined, hall, chair);
            return $"{(swap ? "Swap" : "Rename")}\n before\n{Named(s, read, before, hall, chair)} after\n{Named(s, read, read.Combined, hall, chair)} same inputs {sameInputs}\n";
        }
        Assert.Equal("Swap\n before\n  NPC-ACCESS|sit|chair01|cook|first task named S2i2CookUse0\n after\n  NPC-ACCESS|sit|chair01|cook|other task named S2i2CookUse0\n same inputs False\n" +
                     "Rename\n before\n  NPC-ACCESS|sit|chair01|cook|first task named S2i3CookUse0\n after\n  NPC-ACCESS|sit|chair01|cook|first task named S2i3CookUse0Renamed\n same inputs True\n",
                     Arms(true) + Arms(false));
    }
}
