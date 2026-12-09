using System.Numerics;
using SkyWright.Engine;
using ViewProbe;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Item 51, on synthetic shapes: Drop calls a tilted plank "already inside" only when its surface really crosses
/// another (the contact read's own crossing), lands only on what the view draws, and names each object once.</summary>
[Trait("tier", "unit")]
public sealed class DropRuleTests
{
    const string Name = "WRScafGuardTowerBase01Test";

    /// <summary>A plank 400 long and 5 thick at <paramref name="at"/>, tilted 5 degrees about the north axis (its west end low).</summary>
    static RefOcclusion Plank(uint id, Vec3 at)
    {
        var p = Boxes.Box(id, at, new Vector3(200, 30, 2.5f), name: Name);
        var c = new Vector3(at.X, at.Y, at.Z);
        var turn = Matrix4x4.CreateRotationY(-5f * MathF.PI / 180f);   // +X end up
        foreach (var s in p.Shapes)
        {
            s.Verts = s.Verts.Select(y => new Vector3(y.X, -y.Z, y.Y)).Select(v => Vector3.Transform(v - c, turn) + c).Select(TexturedScene.YUp).ToArray();
            s.ComputeBounds();
        }
        var all = p.Shapes.SelectMany(s => s.Verts).Select(y => new Vector3(y.X, -y.Z, y.Y)).ToList();
        p.Min = all.Aggregate(Vector3.Min); p.Max = all.Aggregate(Vector3.Max);
        return p;
    }

    [Fact]
    public void ATiltedPlankWithAPieceAboveItsLowEndButNotTouchingIsDropped()
    {
        var plank = Plank(0xA00, new Vec3(0, 0, 300));
        // another piece of the same scaffold over the plank's low (west) end, 11 units clear of it
        var above = Boxes.Box(0xA01, new Vec3(-195, 0, 300), new Vector3(10, 40, 5), name: Name);
        var g = CaptureViews.FromPickShapes(plank.Shapes.Concat(above.Shapes).Append(Boxes.Terrain(0)));
        var d = CaptureViews.Drop(g, plank.Ref.RefKey.ToString());
        Assert.True(d.Refusal is null, "a free-floating tilted plank was refused: " + d.Refusal);
        Assert.Equal(CaptureViews.TerrainKey, d.Onto);
    }

    [Fact]
    public void APlankThatReallyPassesThroughAnotherPieceIsRefusedNamingItOnce()
    {
        var plank = Plank(0xA10, new Vec3(0, 0, 300));
        var through = Boxes.Box(0xA11, new Vec3(0, 0, 250), new Vector3(20, 20, 60), name: Name);   // a post the plank's middle passes through
        var g = CaptureViews.FromPickShapes(plank.Shapes.Concat(through.Shapes).Append(Boxes.Terrain(0)));
        var d = CaptureViews.Drop(g, plank.Ref.RefKey.ToString());
        Assert.Null(d.Distance);
        Assert.Equal($"{Name} already passes through another {Name}. Move it clear, then drop.", d.Refusal);
        Assert.Equal(through.Ref.RefKey.ToString(), d.Blocker);
        Assert.Contains(through.Ref.RefKey.ToString(), d.Detail);
    }

    [Fact]
    public void DropLandsOnlyOnWhatTheViewDraws()
    {
        var plank = Plank(0xA20, new Vec3(0, 0, 300));
        var under = Boxes.Box(0xA21, new Vec3(0, 0, 100), new Vector3(250, 40, 20), name: Name);    // a piece straight under the whole plank
        var all = new[] { plank, under };
        var s = new EditSession(all);
        var v = new ViewState(s, () => all);
        var terrain = Boxes.Terrain(0);
        var shapes = plank.Shapes.Concat(under.Shapes).Append(terrain).ToList();
        string Onto() => CaptureViews.Drop(WorkbenchHost.DropScene(shapes, plank.Shapes), plank.Ref.RefKey.ToString()).Onto!;
        Assert.Equal(under.Ref.RefKey.ToString(), Onto());                 // drawn: it lands on it
        v.Isolate(plank.Ref.RefKey, null);                                 // Isolate hid the piece under it
        Assert.Equal(CaptureViews.TerrainKey, Onto());
        v.Restore();
        v.SetEye(under.Ref.RefKey, shown: false);                          // so does an eye switched off in the key
        Assert.Equal(CaptureViews.TerrainKey, Onto());
        v.Restore();
        v.SetLayerHidden(under.Meshes, true);                              // and a layer switched off
        Assert.Equal(CaptureViews.TerrainKey, Onto());
    }

    /// <summary>C1: the plank lowers until its first touch anywhere, not from its lowest 16 units. Its high (east) end is over
    /// a post whose top (310) is under the plank's underside at the post's west edge (x 165: 300 + 165.63 sin 5 = 314.44), so it
    /// stops on the post 4.44 down; its low end, 17 units lower, is over nothing but the terrain.</summary>
    [Fact]
    public void C1_a_tilted_plank_stops_on_the_first_thing_any_part_of_it_touches()
    {
        var plank = Plank(0xA30, new Vec3(0, 0, 300));
        var post = Boxes.Box(0xA31, new Vec3(180, 0, 0), new Vector3(15, 15, 155), name: "TestPost");   // x 165..195, top 310
        var g = CaptureViews.FromPickShapes(plank.Shapes.Concat(post.Shapes).Append(Boxes.Terrain(0)));
        var d = CaptureViews.Drop(g, plank.Ref.RefKey.ToString());
        Assert.True(d.Refusal is null, "refused: " + d.Refusal);
        Assert.Equal(post.Ref.RefKey.ToString(), d.Onto);
        Assert.Equal(4.44f, d.Distance!.Value, 2);
    }

    /// <summary>C1: a plank laid across a rod meets it edge to edge: no corner of either lies over the other (the plank is 60
    /// wide, the rod 10 wide and 200 long), so only the crossing of their edges finds the touch, 4 units down.</summary>
    [Fact]
    public void C1_a_plank_across_a_rod_stops_where_their_edges_cross()
    {
        var plank = Boxes.Box(0xA32, new Vec3(0, 0, 300), new Vector3(200, 30, 2.5f), name: Name);
        var rod = Boxes.Box(0xA33, new Vec3(0, 0, 0), new Vector3(5, 100, 148), name: "TestRod");     // top 296
        var d = CaptureViews.Drop(CaptureViews.FromPickShapes(plank.Shapes.Concat(rod.Shapes).Append(Boxes.Terrain(0))), plank.Ref.RefKey.ToString());
        Assert.True(d.Refusal is null, "refused: " + d.Refusal);
        Assert.Equal(rod.Ref.RefKey.ToString(), d.Onto);
        Assert.Equal(4f, d.Distance!.Value, 2);
    }

    static (EditSession S, ViewState V, RefOcclusion Box, RefOcclusion Barrel, List<PickShape> Shapes) Hiding()
    {
        var box = Boxes.Box(0xA50, new Vec3(0, 0, 100), new Vector3(20, 20, 20));
        var barrel = Boxes.Box(0xA51, new Vec3(0, 0, 30), new Vector3(10, 10, 20), name: "TestBarrel");   // z 30..70, under the box
        var all = new[] { box, barrel };
        var s = new EditSession(all);
        return (s, new ViewState(s, () => all), box, barrel, box.Shapes.Concat(barrel.Shapes).Append(Boxes.Terrain(0)).ToList());
    }

    /// <summary>C2: Drop lands only on what is drawn, and says what the view hides that it passes through.</summary>
    [Fact]
    public void C2_a_drop_says_what_the_view_hides_that_it_passes_through()
    {
        var (s, v, box, barrel, shapes) = Hiding();
        var (_, drawn, _) = WorkbenchHost.DropOn(s, shapes, box.Ref.RefKey, v, terrainOn: true);
        Assert.Equal("Lowered TestBox 30 units onto TestBarrel.", drawn);         // control: the barrel drawn, it lands on it
        s.Undo();
        v.SetEye(barrel.Ref.RefKey, shown: false);
        var (a, said, tip) = WorkbenchHost.DropOn(s, shapes, box.Ref.RefKey, v, terrainOn: true);
        Assert.Equal("Lowered TestBox 100 units onto the terrain. It passes through TestBarrel, hidden in this view.", said);
        Assert.Equal(new[] { barrel.Ref.RefKey.ToString() }, a.HiddenKeys);
        Assert.Contains(barrel.Ref.RefKey.ToString(), tip);
    }

    /// <summary>C2: with the terrain switched off, nothing drawn lies below, and the sentence says the terrain does.</summary>
    [Fact]
    public void C2_nothing_drawn_below_names_the_hidden_terrain()
    {
        var (s, v, box, _, _) = Hiding();
        var shapes = box.Shapes.Append(Boxes.Terrain(0)).ToList();
        var (a, said, _) = WorkbenchHost.DropOn(s, shapes, box.Ref.RefKey, v, terrainOn: false);
        Assert.Null(a.Distance);
        Assert.Equal("Nothing drawn lies within 512 units below TestBox; the terrain lies below it, hidden in this view. Drop lowers only, onto a drawn surface.", said);
        Assert.Empty(s.Pending);
    }

    /// <summary>C3: a box buried under the terrain is refused, never lowered onto what lies below the ground.</summary>
    [Fact]
    public void C3_an_object_under_the_ground_is_refused()
    {
        var buried = Boxes.Box(0xA60, new Vec3(0, 0, -100), new Vector3(20, 20, 20));                  // z -100..-60, terrain at 0
        var d = CaptureViews.Drop(CaptureViews.FromPickShapes(buried.Shapes.Append(Boxes.Terrain(0)).Append(Boxes.Terrain(-500))), buried.Ref.RefKey.ToString());
        Assert.Null(d.Distance);
        Assert.Equal("TestBox is under the ground here. Move it up, then drop.", d.Refusal);
        Assert.Equal(CaptureViews.TerrainKey, d.Blocker);
    }

    /// <summary>C4: through DropOn, the app's own path: Show original is switched off first (the drop is measured from the
    /// edited place, 137 up, not the load order's 37); the staged move is straight down only; Undo puts it back.</summary>
    [Fact]
    public void C4_drop_stages_a_move_straight_down_from_the_edited_place_and_undo_restores_it()
    {
        var box = Boxes.Box(0xA70, new Vec3(0, 0, 37), new Vector3(30, 30, 40));
        var all = new[] { box };
        var s = new EditSession(all);
        var v = new ViewState(s, () => all);
        var k = box.Ref.RefKey;
        s.StageDelta(k, new Vector3(0, 0, 100), Vector3.UnitZ, 0f);
        v.ShowOriginal(true);
        var before = s.Current(k);
        var (a, said, _) = WorkbenchHost.DropOn(s, box.Shapes.Append(Boxes.Terrain(0)).ToList(), k, v, terrainOn: true);
        Assert.False(v.ShowingOriginal);
        Assert.Equal("Lowered TestBox 137 units onto the terrain.", said);
        var after = s.Current(k);
        Assert.Equal(before.Position.X, after.Position.X);
        Assert.Equal(before.Position.Y, after.Position.Y);
        Assert.Equal(before.Position.Z - 137f, after.Position.Z, 2);
        Assert.Equal(before.Rotation, after.Rotation);
        s.Undo();
        Assert.Equal(before, s.Current(k));
    }
}
