using System.Numerics;
using HarnessShared;
using SkyWright.Engine;
using ViewProbe;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Item 45: the test path is drawn as wide as the check's own walker, and only what stands in that walker's body
/// (beside the path within half its width, between the step it steps over and the top it walks under) is tinted.</summary>
[Trait("tier", "unit")]
public sealed class RouteBandTests
{
    static readonly IReadOnlyList<Vector3> Path = [new(0, 0, 100), new(400, 0, 100), new(400, 400, 100)];   // east, then north

    static Vector3 Sky(float[] f, int i) => new(f[6 * i], -f[6 * i + 2], f[6 * i + 1]);

    [Fact]
    public void TheBandIsTheChecksWalkerWideAndLiesOnThePath()
    {
        Assert.Equal(2 * RouteConnectivity.DefaultCapsuleRadius, RouteBand.Width);
        var f = RouteBand.Band(Path).ToArray();
        Assert.Equal(4, f.Length / 18);                                    // two pieces, two triangles each
        var pts = Enumerable.Range(0, f.Length / 6).Select(i => Sky(f, i)).ToList();
        Assert.All(pts, p => Assert.Equal(100 + RouteBand.Lift, p.Z, 3));
        Assert.All(Enumerable.Range(0, f.Length / 6), i => Assert.True(f[6 * i + 4] > 0.99f));   // facing up
        // across the first piece, at its start, the band runs from y = -22 to y = +22
        var atStart = pts.Where(p => MathF.Abs(p.X) < 0.01f).Select(p => p.Y).ToList();
        Assert.Equal(-RouteBand.Width / 2, atStart.Min(), 3);
        Assert.Equal(RouteBand.Width / 2, atStart.Max(), 3);
        // the bend is mitred: its outer corner sits half a width out on both axes, so the pieces meet without a gap
        Assert.Contains(pts, p => MathF.Abs(p.X - (400 + RouteBand.Width / 2)) < 0.01f && MathF.Abs(p.Y + RouteBand.Width / 2) < 0.01f);
    }

    [Fact]
    public void OnlyWhatStandsInTheWalkersBodyIsInTheWay()
    {
        var across = Boxes.Box(0xB01, new Vec3(200, 0, 100 + 70), new Vector3(10, 60, 40));          // a post across the path, 70 to 150 above its floor
        var beside = Boxes.Box(0xB02, new Vec3(200, 80, 100 + 70), new Vector3(10, 10, 40));         // as high, 70 units off the path
        var overhead = Boxes.Box(0xB03, new Vec3(200, 0, 100 + 300), new Vector3(10, 60, 10));      // a beam 300 above, far over the head
        var kerb = Boxes.Box(0xB04, new Vec3(300, 0, 100), new Vector3(10, 60, 10));                 // a kerb 20 high, which it steps over
        var (tris, by) = RouteBand.InTheWay(Path, new[] { across, beside, overhead, kerb }.SelectMany(b => b.Shapes).Append(Boxes.Terrain(100)));
        Assert.Equal([across.Ref.RefKey], by);
        Assert.True(tris.Count >= 18);
        // on the second piece, after the bend, too
        var corner = Boxes.Box(0xB05, new Vec3(400, 200, 100 + 70), new Vector3(10, 10, 40));
        Assert.Equal([corner.Ref.RefKey], RouteBand.InTheWay(Path, corner.Shapes).By);
    }

    [Fact]
    public void TheBodyIsTheChecksOwn()
    {
        Assert.Equal(DetectorModel.PhysicalStep, RouteBand.BodyBottom);
        Assert.Equal(DetectorModel.PhysicalControllerTop(DetectorModel.ScaleOneHeight), RouteBand.BodyTop);
    }
}
