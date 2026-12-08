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
        Assert.Equal($"{Name} passes through another {Name} here. Move it clear, then drop.", d.Refusal);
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
}
