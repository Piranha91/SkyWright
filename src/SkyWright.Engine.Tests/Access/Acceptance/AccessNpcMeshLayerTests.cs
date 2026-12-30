using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

public class AccessNpcMeshLayerTests
{
    // The layer numbers are the Skyrim mesh format's. Record keys, names and order are arbitrary.
    // Supply both directions, so a changed contact rule is the only change to the winning setup.
    static void Layers(FixturePlugin mod, FixturePlugin master, bool contact, bool reverse = false, bool supports = true)
    {
        if (mod == master) mod.Mod.CollisionLayers.Clear();
        var controller = new FormKey(master.Key, 0x1900);
        var wall = new FormKey(master.Key, 0x1901);
        var other = new FormKey(master.Key, 0x1902);
        void Layer(FormKey key, string name, uint index, params FormKey[] hits)
        {
            var layer = new CollisionLayer(key, AccessFixture.Rel) { EditorID = name, Name = name, Index = index, CollidesWith = new() };
            foreach (var hit in hits) layer.CollidesWith.Add(new FormLink<ICollisionLayerGetter>(hit));
            mod.Mod.CollisionLayers.Add(layer);
        }
        // Both records carry real links even when neither names the other.
        Layer(other, "Detail", 15, contact ? [other, controller] : [other]);
        FormKey[] contacts = contact != reverse ? [wall, other] : [wall];
        Layer(controller, "Walker", 30, supports ? contacts : [controller]);
        Layer(wall, "Panel", 1, supports ? controller : wall);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void A_top_cannot_borrow_support_from_an_unmeasured_body(bool split, bool measured)
    {
        using var s = new Scene("Support" + (split ? "S" : "T") + (measured ? "M" : "U"));
        var m = s.F.Master;
        var room = s.F.Room("Floor");
        Layers(m, m, true);
        m.Navmesh(room, NavShape.Grid(0, 0, 512, 384, 0, 64));
        // Both can touch. The top alone hangs out of step range. With the lower panel
        // the combined shape starts 12 units above the ground and tops out at 63.
        var top = new FixtureBox(new(-12, -12, 58), new(12, 12, 63), AccessFixture.Static);
        var panel = new FixtureBox(new(-12, -12, 12), new(12, 12, 58), measured ? AccessFixture.Static : AccessFixture.NonCollidable);
        var at = new Vector3(256, 192, 0);
        void Put(string id, params FixtureBox[] boxes) => m.Place(room, s.F.StaticOf(id, new FixtureMesh(boxes, [])), at);
        if (split) { Put("Top", top); Put("Panel", panel); }
        else Put("Whole", panel, top);
        var g = RealShapes.Ground(s, room, Scene.Calibration(Cal.Shipped));
        Assert.Equal(!measured, g.StoppersAt(at, AccessPass.Strict).Any());
        Assert.Empty(g.StoppersAt(at, AccessPass.Generous));
    }

    [Theory]
    [InlineData(true, true, true, true, true)]
    [InlineData(true, true, false, true, false)]
    [InlineData(true, true, true, false, false)]
    [InlineData(true, false, true, true, false)]
    [InlineData(false, true, true, true, false)]
    [InlineData(false, false, true, true, false)]
    public void A_measured_mesh_stop_also_needs_the_applicable_records(bool wall, bool walker, bool toWall, bool toWalker, bool measured)
    {
        using var s = new Scene("BodyOpen");
        var m = s.F.Master;
        var room = s.F.Room("Floor");
        m.Navmesh(room, NavShape.Grid(0, 0, 512, 384, 0, 64));
        m.Solid(room, new Vector3(256, 192, 0), new Vector3(16, 384, 180));
        m.Mod.CollisionLayers.Clear();
        var controller = new CollisionLayer(new FormKey(m.Key, 0x1900), AccessFixture.Rel) { Index = 30, EditorID = "Moving", Name = "Moving", CollidesWith = new() };
        var panel = new CollisionLayer(new FormKey(m.Key, 0x1901), AccessFixture.Rel) { Index = 1, EditorID = "Still", Name = "Still", CollidesWith = new() };
        controller.CollidesWith.Add(new FormLink<ICollisionLayerGetter>(toWall ? panel.FormKey : controller.FormKey));
        panel.CollidesWith.Add(new FormLink<ICollisionLayerGetter>(toWalker ? controller.FormKey : panel.FormKey));
        if (wall) m.Mod.CollisionLayers.Add(panel);
        if (walker) m.Mod.CollisionLayers.Add(controller);
        var g = RealShapes.Ground(s, room, Scene.Calibration(Cal.Test));
        var a = new Vector3(192, 192, 0);
        var b = new Vector3(320, 192, 0);
        Assert.NotEmpty(g.StoppersOn(a, b, AccessPass.Strict));
        Assert.Equal(measured, g.StoppersOn(a, b, AccessPass.Generous).Any());
    }

    [Fact]
    public void Swapping_two_layers_on_one_reference_moves_the_measured_stop()
    {
        using var s = new Scene("BodySwap");
        var m = s.F.Master;
        var room = s.F.Room("Floor");
        m.Navmesh(room, NavShape.Grid(0, 0, 512, 384, 0, 64));
        // Both layers can make contact. Only the static layer has an NPC stop measurement.
        Layers(m, m, true);
        var left = new Vector3(144, 192, 0);
        var right = new Vector3(368, 192, 0);
        FixtureBox Panel(Vector3 p, string layer) => new(p + new Vector3(-16, -32, 0), p + new Vector3(16, 32, 192), layer);
        var first = s.F.StaticOf("First", new FixtureMesh([Panel(left, AccessFixture.Static), Panel(right, AccessFixture.NonCollidable)], []));
        var other = s.F.StaticOf("Other", new FixtureMesh([Panel(left, AccessFixture.NonCollidable), Panel(right, AccessFixture.Static)], []));
        var pair = s.L(m.Place(room, first, Vector3.Zero), "pair");
        var swap = s.F.Plugin("Swap");
        swap.Rebase(pair, other);
        AccessNpcGround Ground(params FixturePlugin[] order)
        {
            var scene = new FixtureSceneSource(s, order, []).Build(AccessArms.Combined, []).View!.Scene(room.Cell.ToString())!;
            return new AccessNpcGround(scene, Scene.Calibration(Cal.Test));
        }
        var a = Ground(m);
        var b = Ground(m, swap);
        foreach (var (g, solid, open) in new[] { (a, left, right), (b, right, left) })
        {
            var offset = new Vector3(56, 0, 0);
            Assert.NotEmpty(g.StoppersOn(solid - offset, solid + offset, AccessPass.Generous));
            Assert.NotEmpty(g.StoppersOn(open - offset, open + offset, AccessPass.Strict));
            Assert.Empty(g.StoppersOn(open - offset, open + offset, AccessPass.Generous));
        }
        var diff = AccessInputShare.Between("first", a, "other", b, room.Cell.ToString());
        Assert.Equal(0, diff.Surface);
        Assert.InRange(diff.Layer, 1, diff.Samples - 1);
        Assert.Equal(diff.Layer, diff.Differ);
    }

    [Fact]
    public void A_layer_change_alone_invalidates_the_saved_approach()
    {
        using var store = new AccessSavedRunTests.StoreDir();
        void Scan(bool contact, bool reused)
        {
            using var s = new Scene("BodySave");
            var m = s.F.Master;
            var room = s.L(s.F.Room("Floor"));
            m.Floor(room, 0, 0, 512, 384);
            m.Navmesh(room, NavShape.Grid(0, 0, 512, 384, 0, 64));
            var chair = s.L(m.Place(room, s.F.Chair(), new Vector3(296, 200, 0), MathF.PI), "chair");
            s.Focus(chair);
            s.L(m.Actor(room, s.F.Npc("Guest", chair).Npc, new Vector3(72, 72, 0)), "guest");
            s.L(m.Solid(room, new Vector3(168, 192, 0), new Vector3(16, 384, 180), layer: AccessFixture.NonCollidable), "panel");
            Layers(m, m, false);
            var rules = s.F.Plugin("LayerChange");
            Layers(rules, m, contact);
            FixturePlugin[] order = [m, rules];
            var run = AccessSavedRunTests.Go(s, s.Input(Cal.Shipped, order), order, store,
                _ => new("engine", "reader", "calibration", "markers", "options"), _ => null);
            var saved = run.Of(room.Cell.ToString());
            Assert.Equal(reused, saved.Reused);
            if (contact && !reused) Assert.Contains($"inputs>{AccessArms.Combined}>{room.Cell}", saved.Changed);
            Assert.Equal(run.Fresh, AccessSavedRun.Answers(run.Result));
            var uses = run.Result.Uses.Where(u => s.InFocus(u.Use.Target)).ToList();
            Assert.Equal(2, uses.Count);
            Assert.All(uses, u =>
            {
                Assert.Equal(contact ? AccessOutcomeKind.NotAssessed : AccessOutcomeKind.Accessible, u.Outcome.Kind);
                if (!contact) Assert.Equal(AccessStep.SweepIntoSeat, u.Outcome.Step);
                else Assert.NotNull(u.Outcome.Reason);
            });
        }
        Scan(false, false);
        Scan(true, false);
        Scan(true, true);
        Scan(false, true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_one_sided_record_does_not_clear_a_route(bool towardController)
    {
        using var s = new Scene("BodyPart");
        var m = s.F.Master;
        var room = s.F.Room("Floor");
        Layers(m, m, towardController, reverse: true);
        m.Navmesh(room, NavShape.Grid(0, 0, 512, 384, 0, 64));
        var panel = s.L(m.Solid(room, new Vector3(256, 192, 0), new Vector3(16, 384, 180), layer: AccessFixture.NonCollidable), "panel");
        var g = RealShapes.Ground(s, room, Scene.Calibration(Cal.Shipped));
        var at = new Vector3(256, 192, 0);
        Assert.Contains(g.Scene.Refs.Single(r => r.Key == panel.Key).Index, g.StoppersAt(at, AccessPass.Strict));
        Assert.Empty(g.StoppersAt(at, AccessPass.Generous));
    }

    [Fact]
    public void A_layer_without_NPC_contact_cannot_bear_their_weight()
    {
        using var s = new Scene("BodyFloor");
        var m = s.F.Master;
        var room = s.F.Room("Floor");
        Layers(m, m, false, supports: false);
        m.Floor(room, 0, 0, 512, 384);
        m.Navmesh(room, NavShape.Grid(0, 0, 512, 384, 0, 64));
        var g = RealShapes.Ground(s, room, Scene.Calibration(Cal.Shipped));
        Assert.NotEmpty(g.Scene.Floors.SurfacesAt(80, 96));
        Assert.Empty(g.Scene.NpcFloors.SurfacesAt(80, 96));
    }

    [Theory]
    [InlineData(false, false, 0)]
    [InlineData(false, true, 0.76f)]
    [InlineData(true, false, 1.5707964f)]
    [InlineData(true, true, 0.76f)]
    public void A_second_body_cannot_lend_its_contact_to_the_first(bool split, bool reversed, float turn)
    {
        using var s = new Scene("Body" + (split ? "S" : "T") + (reversed ? "B" : "A"));
        var m = s.F.Master;
        var room = s.F.Room("Floor");
        m.Navmesh(room, NavShape.Grid(-256, -256, 256, 256, 0, 64));
        Layers(m, m, false);
        var a = new FixtureBox(new(-112, -8, 0), new(-80, 8, 192), AccessFixture.NonCollidable);
        var b = new FixtureBox(new(80, -8, 0), new(112, 8, 192), AccessFixture.Static);
        var shift = new Vector3(13, -17, 0);
        Vector3 P(float x, float y) => Vector3.Transform(new Vector3(x, y, 0), Matrix4x4.CreateRotationZ(-turn)) + shift;
        void Put(string id, params FixtureBox[] boxes) => s.L(m.Place(room, s.F.StaticOf(id, new FixtureMesh(boxes, [])), shift, turn), id);
        if (split) { Put("First", reversed ? b : a); Put("Second", reversed ? a : b); }
        else Put("Whole", reversed ? [b, a] : [a, b]);
        var g = RealShapes.Ground(s, room, Scene.Calibration(Cal.Shipped));
        // All geometry is still available for other questions. Only NPC motion is filtered.
        Assert.Equal(24, g.Scene.Collision.Count);
        Assert.NotEmpty(g.StoppersAt(P(96, 0), AccessPass.Strict));
        Assert.NotEmpty(g.StoppersOn(P(96, -80), P(96, 80), AccessPass.Strict));
        Assert.Empty(g.StoppersAt(P(-96, 0), AccessPass.Strict));
        Assert.Empty(g.StoppersOn(P(-96, -80), P(-96, 80), AccessPass.Strict));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void The_winning_records_control_contact_even_on_the_same_mesh(bool contact, bool overrideMaster)
    {
        using var s = new Scene("BodyWin" + (contact ? "On" : "Off") + (overrideMaster ? "P" : "M"));
        var m = s.F.Master;
        var room = s.F.Room("Floor");
        m.Navmesh(room, NavShape.Grid(0, 0, 512, 384, 0, 64));
        Layers(m, m, contact != overrideMaster);
        var panel = s.L(m.Solid(room, new Vector3(256, 192, 0), new Vector3(16, 384, 180), layer: AccessFixture.NonCollidable), "panel");
        var mods = new List<FixturePlugin> { m };
        if (overrideMaster)
        {
            var mod = s.F.Plugin("LayerChange");
            Layers(mod, m, contact);
            mods.Add(mod);
        }
        var scene = new FixtureSceneSource(s, mods, []).Build(AccessArms.Combined, []).View!.Scene(room.Cell.ToString())!;
        var g = new AccessNpcGround(scene, Scene.Calibration(Cal.Shipped));
        var here = Assert.Single(scene.Refs, r => r.Key == panel.Key);
        Assert.Equal(contact, g.StoppersAt(new Vector3(256, 192, 0), AccessPass.Strict).Contains(here.Index));
        Assert.Equal(contact, g.TrianglesOf(here.Index).Count != 0);
        Assert.Equal(contact, g.Bounds(here.Index) is not null);
        Assert.Equal(contact, g.FootprintOf(here.Index) is not null);
    }
}
