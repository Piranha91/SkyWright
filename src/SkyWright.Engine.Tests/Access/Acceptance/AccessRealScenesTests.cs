using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;
using SkyWright.Engine.Tests.Access.Contracts;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Stage S3 part a: the real scene source (HarnessShared.AccessRealScenes) reads a fixture's plugins from disk the way
// npcaccessprobe --check reads a load order: the arms from an arm-orders record, (i) and (ii) synthesised by AccessArmSynthesis,
// each arm opened whole and walked by AccessOrderRead, with load-door arrivals indexed once. The NPC check must give the same
// result through it as through the fixtures' own source (FixtureSceneSource), which builds each arm from the fixture's plugin
// lists directly.

public class AccessRealScenesTests
{
    /// <summary>Opens an arm's plugins from the fixture's folder on disk; each model is read by the fixture's mesh reader for
    /// the arm's plugins.</summary>
    sealed class FixtureOpener(Scene s, bool shapesThrow = false) : IAccessArmOpener
    {
        public readonly List<string> Opened = new();
        public AccessOpenedArm Open(string label, IReadOnlyList<string> plugins, IReadOnlyList<string> mods, string? candidatePath)
        {
            Opened.Add(label);
            var byName = s.Order.Paths.ToDictionary(p => p.Key.FileName.String, p => p.Value, StringComparer.OrdinalIgnoreCase);
            var paths = plugins.Select(p => byName[p]).ToList();
            var opened = paths.Select(p => (ISkyrimModGetter)SkyrimMod.CreateFromBinaryOverlay(p, AccessFixture.Rel)).ToList();
            var read = AccessOrderRead.Walk(opened, plugins.ToList());
            var reader = s.ReaderFor(plugins.ToHashSet(StringComparer.OrdinalIgnoreCase));
            AccessShapeRead Shape(string path) => shapesThrow ? throw new IOException("the archive holding the model is damaged")
                : reader(path) is { } f
                ? new AccessShapeRead(path, f.Provider, AccessSceneBuilder.FactsSha256(f), f, null)
                : new AccessShapeRead(path, null, null, null, "no file of this path is in the load order");
            return new AccessOpenedArm(read, opened, paths, Shape, p => p, new Closer(opened));
        }
    }

    sealed class Closer(IEnumerable<ISkyrimModGetter> mods) : IDisposable
    {
        public void Dispose() { foreach (var m in mods) (m as IDisposable)?.Dispose(); }
    }

    static (AccessCheckInput Fixture, AccessCheckInput Real, AccessRealScenes Source, FixtureOpener Opener) Inputs(Scene s, IReadOnlyList<FixturePlugin> order,
                                                                                                                  IReadOnlySet<string>? judge = null, bool shapesThrow = false)
    {
        var fixture = s.Input(Cal.Test, order);
        var selected = s.Selected(order);
        var orders = new AccessArmOrders(AccessArmOrders.CurrentSchema, AccessArmOrders.InPlace, new AccessArmRef(AccessArms.WithoutSelection, "previous.json"),
                                         new AccessArmRef(AccessArms.Combined, "candidate.json"),
                                         selected.Select(p => new AccessArmSelectionMod(p.FileName, [p.FileName], [])).ToList());
        var opener = new FixtureOpener(s, shapesThrow);
        var (table, _) = PrimitiveSolidity.ReadFile(Path.Combine(AccessTestCalibrationGuardTests.BuildData(), "primitive-solidity.json"));
        var source = new AccessRealScenes(orders, order.Where(p => !selected.Contains(p)).Select(p => p.FileName).ToList(), [],
                                          order.Select(p => p.FileName).ToList(), [], opener, table, judge);
        s.Opened.Add(source);
        return (fixture, fixture with { Scenes = source, Arms = source.Selection }, source, opener);
    }

    [Fact]
    public void A_stranded_hall_gives_the_same_npc_result_through_the_real_source()
    {
        var (s, _, _, strip) = StrandedHall.Build();
        using var _s = s;
        var (fixture, real, _, _) = Inputs(s, [s.F.Master, strip]);
        var want = AccessJson.Write(NpcAccessCheck.Run(fixture));
        Assert.Equal(want, AccessJson.Write(NpcAccessCheck.Run(real)));
        Assert.Contains("\"Lost\"", want);
    }

    [Fact]
    public void A_moved_chair_and_a_named_sitter_give_the_same_npc_result_through_the_real_source()
    {
        // Strip also moves chair01, so its previous state is (i) Strip; an NPC placed in the hall is named to sit in chair02
        var (s, hall, chairs, strip) = StrandedHall.Build();
        using var _s = s;
        strip.Move(chairs[0], new Vector3(1100, 890, 0));
        var (npc, _) = s.F.Npc("Sitter", chairs[1]);
        s.F.Master.Actor(hall, npc, new Vector3(200, 256, 0));
        var (fixture, real, source, opener) = Inputs(s, [s.F.Master, strip]);
        var want = AccessJson.Write(NpcAccessCheck.Run(fixture));
        Assert.Equal(want, AccessJson.Write(NpcAccessCheck.Run(real)));
        Assert.Contains(source.Log, l => l.Arm.StartsWith("i:", StringComparison.Ordinal) && l.How.StartsWith("opened", StringComparison.Ordinal));
        Assert.Equal(opener.Opened.Distinct().Count(), opener.Opened.Count);
    }

    [Fact]
    public void Judging_one_room_lists_only_its_uses_and_still_reads_the_others()
    {
        var (s, hall, _, strip) = StrandedHall.Build();
        using var _s = s;
        var (_, real, source, _) = Inputs(s, [s.F.Master, strip], new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "NoSuchRoom" });
        var r = NpcAccessCheck.Run(real);
        Assert.Empty(r.Uses);
        var view = source.Build(AccessArms.Combined, []).View!;
        Assert.NotNull(view.Scene(hall.Cell.ToString()));
        Assert.Empty(view.Uses(hall.Cell.ToString()));
    }

    [Fact]
    public void A_room_whose_geometry_cannot_be_built_stays_a_cell_with_no_scene_and_says_why()
    {
        // plan 13.32 (2): records read, geometry not: the room stays in the arm's cells with a null scene
        var (s, hall, _, strip) = StrandedHall.Build();
        using var _s = s;
        var (_, _, source, _) = Inputs(s, [s.F.Master, strip], shapesThrow: true);
        var view = (AccessReadArmView)source.Build(AccessArms.Combined, []).View!;
        string cell = hall.Cell.ToString();
        Assert.Contains(cell, view.Cells);
        Assert.Null(view.Scene(cell));
        Assert.Contains("the archive holding the model is damaged", view.SceneFailures[cell]);
    }

    [Fact]
    public void An_undo_set_and_an_unknown_setup_are_answered_as_not_built_with_the_reason()
    {
        var (s, _, _, strip) = StrandedHall.Build();
        using var _s = s;
        var (_, _, source, _) = Inputs(s, [s.F.Master, strip]);
        var unit = RepairUnit.MeshFile(strip.FileName, "clutter\\chair.nif");
        var undone = source.Build(AccessArms.Combined, [unit]);
        Assert.False(undone.Built);
        Assert.Contains("cannot yet rebuild a setup with", undone.Failure);
        var unknown = source.Build("ii:nosuchmod.esp", []);
        Assert.False(unknown.Built);
        Assert.Contains("selected no mod named", unknown.Failure);
        Assert.Null(unknown.View);
    }
}
