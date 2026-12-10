using Xunit;
using Xunit.Abstractions;

namespace SkyWright.Engine.Tests;

/// <summary>V1-1, RN0-3: the property the probes' route gate rests on when it dismisses an object near a navcut as "never
/// enters". On <see cref="RouteScenes"/>' made-up scenes, whenever <see cref="RouteConnectivity.FloorsTouched"/> on the
/// whole navmesh says the object stands in the actor column over no floor, the measurement itself, given the same
/// arguments, touches no cell on the cut ground, on the kept ground or on the whole navmesh. The three grounds are random
/// subsets of the whole navmesh's triangles, which is all the argument needs. The counts make sure the scenes reach the
/// cases that matter, so the property is not true for want of trying.</summary>
[Trait("tier", "unit")]
public sealed class RouteFloorsTouchedTests(ITestOutputHelper output)
{
    static RouteConnectivity.FloorTouch Asked(RouteScenes.Scene s) =>
        RouteConnectivity.FloorsTouched(s.Whole, s.Object, s.Box, RouteScenes.Margin, RouteScenes.Step, RouteScenes.Clearance, s.Top, floorAt: s.Floor);

    [Fact]
    public void NothingTouchedOnTheWholeNavmeshMeansNoMeasurementTouchesACell()
    {
        var broken = new List<string>();
        int dismissed = 0, dismissedOverGround = 0, touchedSomewhere = 0, onlyCutOrKeptTouch = 0, stacked = 0, withFloor = 0, coarse = 0;
        for (int seed = 0; seed < RouteMeasureUnchangedTests.Scenes; seed++)
        {
            var s = RouteScenes.Make(seed);
            var asked = Asked(s);
            var (whole, cut, kept) = (RouteScenes.Measure(s, s.Whole), RouteScenes.Measure(s, s.Cut), RouteScenes.Measure(s, s.Kept));
            bool any = whole.Touched > 0 || cut.Touched > 0 || kept.Touched > 0;
            if (asked.Touched == 0)
            {
                dismissed++;
                if (asked.Floors > 0) dismissedOverGround++;
                if (any) broken.Add($"seed {seed}: asked {asked}, but touched {whole.Touched} whole, {cut.Touched} as cut, {kept.Touched} kept");
            }
            if (any) touchedSomewhere++;
            // the shape of the fault (V1-1): the whole navmesh's measurement touches nothing, the cut's or the kept's does
            if (whole.Touched == 0 && (cut.Touched > 0 || kept.Touched > 0)) onlyCutOrKeptTouch++;
            if (asked.Floors > asked.Cells) stacked++;
            if (s.Floor is not null && any) withFloor++;
            if (s.Large && any) coarse++;
        }
        string said = $"scenes {RouteMeasureUnchangedTests.Scenes}: nothing touched on the whole navmesh {dismissed} ({dismissedOverGround} of them over ground), "
                      + $"a measurement touches {touchedSomewhere}, only the cut's or the kept's touches {onlyCutOrKeptTouch}, two floors under one cell {stacked}, "
                      + $"touched with a floor read {withFloor}, touched on a coarser raster {coarse}; broken {broken.Count}";
        output.WriteLine(said);
        Assert.True(broken.Count == 0, said + "\n" + string.Join("\n", broken.Take(8)));
        // the scenes reach both sides of the rule and the shapes it must survive
        Assert.True(dismissedOverGround >= 30 && touchedSomewhere >= 200 && onlyCutOrKeptTouch >= 5 && stacked >= 100 && withFloor >= 100 && coarse >= 10, said);
    }

    /// <summary>What the count means: an object over one cell with two floors under it is asked of both.</summary>
    [Fact]
    public void EveryFloorUnderACellIsAsked()
    {
        // a floor at 0 and a balcony at 70 over the same 600 u square, and ground at 100 on a small square (170..250 each way) away from the crate;
        // a crate 12 x 12, z 0..65, at x 314..326, y 414..426 (off the quads' diagonal, where a cell's centre reads a height twice)
        NavmeshGeometry Quad(uint id, float x0, float x1, float z) => new(new Mutagen.Bethesda.Plugins.FormKey(Mutagen.Bethesda.Plugins.ModKey.FromNameAndExtension("Scene.esp"), id),
            new[] { new Vec3(x0, x0, z), new Vec3(x1, x0, z), new Vec3(x1, x1, z), new Vec3(x0, x1, z) },
            new[] { new NavTri(0, 1, 2, 0, -1, -1, 1), new NavTri(0, 2, 3, 0, 0, -1, -1) },
            new Vec3(x0, x0, z), new Vec3(x1, x1, z), Array.Empty<NavEdgeLink>(), Array.Empty<NavDoorTriangle>());
        var navs = NavmeshIndex.Build(new[] { Quad(0x801, 0, 600, 0), Quad(0x802, 0, 600, 70), Quad(0x803, 170, 250, 100) }, out _);
        var v = new System.Numerics.Vector3[8];
        for (int i = 0; i < 8; i++) v[i] = new((i & 1) == 0 ? 314 : 326, (i & 2) == 0 ? 414 : 426, (i & 4) == 0 ? 0 : 65);
        var crate = MeshColumnIndex.Build(v, new[] { 0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5 });
        var box = new Aabb(new Vec3(314, 414, 0), new Vec3(326, 426, 65), false);
        // the window starts at 314 - 256 = 58 and 58 + 16 x 16 = 314, so the one raster cell at x 314..330 (y 414..430) holds the
        // crate, and the cells before it each way meet only its face (1 to 4 cells, as the column test counts a face on an
        // edge). Over the floor at 0 a cell's column is 58.4..112, which the crate's sides and top (65) enter; over the
        // balcony at 70 it is 128.4..182, above the crate. Every cell asked has both floors under it (the cells asked are
        // those sharing an index bucket with the crate, more than the ones it stands in)
        var asked = RouteConnectivity.FloorsTouched(navs, crate, box, RouteScenes.Margin, RouteScenes.Step, RouteScenes.Clearance, 112f);
        Assert.True(asked.Touched is >= 1 and <= 4 && asked.Cells >= asked.Touched && asked.Floors == 2 * asked.Cells, $"{asked}");
        // the measurement gives each cell the height nearest the storey's middle (0..100: 50): the balcony at 70, so it
        // touches nothing, though the crate stands on the floor
        var measured = RouteConnectivity.Measure(navs, crate, box, RouteScenes.Margin, RouteScenes.Step, RouteScenes.Clearance, 112f, RouteScenes.Ladder);
        Assert.True(measured is { Judged: true, Storeys: 1, Touched: 0 } && measured.StoreyZ == 50f, $"{measured.Judged} {measured.Storeys} {measured.StoreyZ} {measured.Touched}");
    }
}
