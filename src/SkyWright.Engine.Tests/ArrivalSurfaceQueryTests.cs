using System.Numerics;
using HousecarlCore;
using Mutagen.Bethesda.Plugins;
using Xunit;

namespace SkyWright.Engine.Tests;

[Trait("tier", "unit")]
public sealed class ArrivalSurfaceQueryTests
{
    static FormKey Key(uint id) => new(ModKey.FromNameAndExtension("Arrival.esp"), id);
    static NavmeshGeometry Nav(uint id, float z, float size = 100, int flags = 0) => new(Key(id),
        new[] { new Vec3(-size, -size, z), new Vec3(size, -size, z), new Vec3(-size, size, z) },
        new[] { new NavTri(0, 1, 2, flags) }, new(-size, -size, z), new(size, size, z),
        Array.Empty<NavEdgeLink>(), Array.Empty<NavDoorTriangle>());

    [Fact]
    public void AllNavigationStoreysAndCoincidentOwnersSurviveTheColumnQuery()
    {
        var navs = new[] { Nav(0x800, -500), Nav(0x801, 0), Nav(0x802, 4000), Nav(0x803, 4000), Nav(0x804, 50, flags: 8) };
        var index = NavmeshIndex.Build(navs, out int malformed); var (nodes, _) = NavGraph.Build(index);
        Assert.Equal(0, malformed);
        var actual = NavGraph.TrianglesAt(index, nodes, -10, -10).OrderBy(t => t.Z).ThenBy(t => t.Tri.Mesh.ID).ToArray();
        Assert.Equal(new[] { -500f, 0, 4000, 4000 }, actual.Select(t => t.Z));
        Assert.Equal(new[] { Key(0x800), Key(0x801), Key(0x802), Key(0x803) }, actual.Select(t => t.Tri.Mesh));
        Assert.Equal(0, NavGraph.TriangleAt(nodes, -10, -10, 20)!.Value.Z);
        Assert.Empty(NavGraph.TrianglesAt(index, nodes, 90, 90)); // inside the AABB, outside every triangle
        Assert.Equal(4, NavGraph.TrianglesAt(index, nodes, 0, 0).Count()); // the shared edge
    }

    [Fact]
    public void OversizedNavigationTrianglesRemainIndexedAndCounted()
    {
        var index = NavmeshIndex.Build(new[] { Nav(0x800, 720, 100000) }, out int malformed);
        var (nodes, _) = NavGraph.Build(index);
        Assert.Equal(0, malformed); Assert.Equal(1, index.TriangleCount);
        Assert.Equal(-100000, index.Bounds.Min.X); Assert.Equal(720, index.Bounds.Max.Z);
        var hit = Assert.Single(NavGraph.TrianglesAt(index, nodes, -50000, -50000));
        Assert.Equal(Key(0x800), hit.Tri.Mesh);
        // The shared single-precision barycentric calculation can round this large triangle by one float step.
        Assert.InRange(MathF.Abs(hit.Z - 720), 0, MathF.BitIncrement(720) - 720);
        Assert.Equal(NavGraph.TriangleAt(nodes, -50000, -50000, 720)!.Value.Z, hit.Z);
        Assert.Empty(NavGraph.TrianglesAt(index, nodes, 90000, 90000));
    }

    [Fact]
    public void IndexedColumnsMatchUnprunedContainmentAcrossSlopedAndDistantTriangles()
    {
        var navs = new List<NavmeshGeometry>();
        for (int i = 0; i < 12; i++)
        {
            float x = i * 20000 - 120000, y = i * 7000 - 50000, z = i * 123;
            var vertices = new[] { new Vec3(x - 12345, y - 8765, z - 133), new Vec3(x + 23456, y - 12345, z + 271), new Vec3(x + 3456, y + 23456, z + 117) };
            navs.Add(new(Key((uint)(0x900 + i)), vertices, new[] { new NavTri(0, 1, 2, 0) }, default, default,
                Array.Empty<NavEdgeLink>(), Array.Empty<NavDoorTriangle>()));
        }
        var index = NavmeshIndex.Build(navs, out _); var (nodes, _) = NavGraph.Build(index);
        foreach (var triangle in nodes.Values)
        for (int i = 0; i <= 8; i++)
        for (int j = 0; j <= 8; j++)
        {
            var at = triangle.A + (triangle.B - triangle.A) * (i / 8f) + (triangle.C - triangle.A) * (j / 8f);
            var expected = nodes.Select(pair => NavGraph.TriangleAt(new Dictionary<NavGraph.TriRef, NavGraph.Node> { [pair.Key] = pair.Value }, at.X, at.Y, at.Z))
                .Where(hit => hit.HasValue).Select(hit => hit!.Value).OrderBy(hit => hit.Tri.Mesh.ID).ToArray();
            Assert.Equal(expected, NavGraph.TrianglesAt(index, nodes, at.X, at.Y).OrderBy(hit => hit.Tri.Mesh.ID).ToArray());
        }
    }

    [Fact]
    public void WeakMembershipDoesNotInventAReverseRoute()
    {
        var a = new NavGraph.TriRef(Key(0x800), 0); var b = new NavGraph.TriRef(Key(0x801), 0); var c = new NavGraph.TriRef(Key(0x802), 0);
        var nodes = new Dictionary<NavGraph.TriRef, NavGraph.Node> { [b] = new(), [c] = new(), [a] = new() };
        nodes[a].Links.Add((b, Vector3.Zero, Vector3.UnitX));
        var membership = NavGraph.WeakComponents(nodes);
        Assert.Equal(membership[a], membership[b]); Assert.NotEqual(membership[a], membership[c]);
        Assert.NotNull(NavGraph.FindChannel(nodes, a, b)); Assert.Null(NavGraph.FindChannel(nodes, b, a));
    }

    static void Plate(FloorField field, FormKey owner, float z, bool up, Action built)
    {
        var vertices = new[] { new Vector3(-100, -100, z), new Vector3(100, -100, z), new Vector3(-100, 100, z) };
        field.Add(owner, new(new(-100, -100, z), new(100, 100, z), false), () =>
        { built(); return MeshColumnIndex.Build(vertices, up ? new[] { 0, 1, 2 } : new[] { 0, 2, 1 }); });
    }

    [Fact]
    public void AllPhysicalStoreysKeepOrientationAndSupplierWithoutAHeightWindow()
    {
        var field = new FloorField(maxDepth: 10, upReach: 10); int built = 0;
        Plate(field, Key(0x810), -500, true, () => built++);
        Plate(field, Key(0x811), 0, true, () => built++);
        Plate(field, Key(0x812), 4000, true, () => built++);
        Plate(field, Key(0x813), 4100, false, () => built++);
        Assert.Equal(0, built);
        var surfaces = field.SurfacesAt(-10, -10);
        Assert.Equal(new[] { -500f, 0, 4000, 4100 }, surfaces.Select(s => s.Z));
        Assert.Equal(new[] { true, true, true, false }, surfaces.Select(s => s.Up));
        Assert.Equal(new FormKey?[] { Key(0x810), Key(0x811), Key(0x812), Key(0x813) }, surfaces.Select(s => s.Reference));
        Assert.All(surfaces, s => { Assert.Null(s.TerrainGrid); Assert.Equal(0, s.Error); });
        Assert.Equal(4, built);
        Assert.Equal(surfaces, field.SurfacesAt(-10, -10)); Assert.Equal(4, built);
        Assert.Equal(3, field.SurfacesAt(-10, -10, Key(0x811)).Count);
        Assert.Empty(field.SurfacesAt(90, 90));
        Assert.Equal(0, field.Read(-10, -10, 2).FloorZ); // the existing nav-relative choice is unchanged
    }

    [Fact]
    public void TerrainCarriesItsOwnGridAndInterpolationError()
    {
        var field = new FloorField(); var heights = new float[33, 33]; heights[1, 1] = 40;
        field.AddLand((-1, -2), heights);
        var surface = Assert.Single(field.SurfacesAt(-4096 + 64, -8192 + 64));
        Assert.Null(surface.Reference); Assert.Equal((-1, -2), surface.TerrainGrid);
        Assert.True(surface.Up); Assert.Equal(10, surface.Z); Assert.Equal(10, surface.Error);
        Assert.Empty(field.SurfacesAt(64, 64));
    }
}
