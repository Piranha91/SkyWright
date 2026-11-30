using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using Xunit;

namespace SkyWright.Engine.Tests;

/// <summary>Real plugin controls for a geometry shortlist: filed cells and authored bounds are deliberately wrong.</summary>
public sealed class WorldReadNavBoundsTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "sw-nav-bounds-" + Guid.NewGuid().ToString("N"));
    static readonly ModKey M = new("NavBounds", ModType.Plugin);
    static FormKey K(uint id) => new(M, id);
    static readonly FormKey W = K(0x800), Giant = K(0x901), Duplicate = K(0x908), SameCell = K(0x909);
    readonly string _path;
    readonly WorldRead _read;

    static NavigationMesh Nav(FormKey key, FormKey cell, params P3Float[] points)
    {
        var data = new NavigationMeshData { NavmeshVersion = 12, CrcHash = 0xA5E9A03C,
            Parent = new CellNavmeshParent { Parent = new FormLink<ICellGetter>(cell) },
            Min = new P3Float(0, 0, 0), Max = new P3Float(1, 1, 1) };
        foreach (var p in points) data.Vertices.Add(p);
        data.Triangles.Add(new NavmeshTriangle { Vertices = new P3Int16(0, 1, 2), EdgeLink_0_1 = -1, EdgeLink_1_2 = -1, EdgeLink_2_0 = -1 });
        return new NavigationMesh(key, WrPlugins.Rel) { Data = data };
    }

    public WorldReadNavBoundsTests()
    {
        Directory.CreateDirectory(_dir);
        var mod = new SkyrimMod(M, WrPlugins.Rel);
        var giant = WrPlugins.Ext(K(0x801), 50, 50);
        giant.NavigationMeshes.Add(Nav(Giant, giant.FormKey, new(-4096, -0.1f, 0), new(8192, 4096, 0), new(0, 0, 0)));
        var empty = WrPlugins.Ext(K(0x802), 2, 2);
        var unread = WrPlugins.Ext(K(0x803), 3, 3);
        unread.NavigationMeshes.Add(new NavigationMesh(K(0x903), WrPlugins.Rel));
        var nonfinite = WrPlugins.Ext(K(0x804), 4, 4);
        nonfinite.NavigationMeshes.Add(Nav(K(0x904), nonfinite.FormKey, new(float.NaN, 0, 0), new(100, 0, 0), new(0, 100, 0)));
        var deleted = WrPlugins.Ext(K(0x805), 5, 5);
        var dn = Nav(K(0x905), deleted.FormKey, new(50000, 0, 0), new(50100, 0, 0), new(50000, 100, 0));
        deleted.NavigationMeshes.Add(dn);
        deleted.NavigationMeshes.Add(new NavigationMesh(K(0x906), WrPlugins.Rel) { IsDeleted = true });
        var a = WrPlugins.Ext(K(0x806), 6, 6);
        a.NavigationMeshes.Add(Nav(Duplicate, a.FormKey, new(0, 0, 0), new(100, 0, 0), new(0, 100, 0)));
        a.NavigationMeshes.Add(new NavigationMesh(SameCell, WrPlugins.Rel));
        a.NavigationMeshes.Add(new NavigationMesh(SameCell, WrPlugins.Rel) { IsDeleted = true });
        a.NavigationMeshes.Add(new NavigationMesh(SameCell, WrPlugins.Rel));
        var b = WrPlugins.Ext(K(0x807), 7, 7);
        b.NavigationMeshes.Add(new NavigationMesh(Duplicate, WrPlugins.Rel) { IsDeleted = true });
        mod.Worldspaces.Add(WrPlugins.World(W, null, giant, empty, unread, nonfinite, deleted, a, b));
        _path = Path.Combine(_dir, M.FileName.String);
        mod.BeginWrite.ToPath(_path).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).NoFormIDUniquenessCheck().Write();
        // Mutagen omits data when writing a deleted NAVM. Reuse the existing raw-fixture helper so this
        // control really contains both the geometry and its deletion flag, as a real plugin can.
        File.WriteAllBytes(_path, HarnessShared.MovedRefFixture.SetRecordFlag(File.ReadAllBytes(_path), "NAVM", 0x905, 0x20));
        _read = WorldRead.Open(new[] { _path }, Path.Combine(_dir, "cache"));
    }

    WorldPluginCell Cell(uint id) => _read.PluginCells(0).Single(c => c.Cell == K(id));
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Bounds_follow_actual_vertices_including_giant_negative_and_boundary_coordinates()
    {
        Assert.Equal((50, 50), Cell(0x801).Grid);
        Assert.True(Cell(0x801).NavmeshBoundsComplete);
        Assert.Equal((-1, -1, 2, 1), Cell(0x801).NavmeshSquares);
    }

    [Fact]
    public void Missing_geometry_and_nonfinite_vertices_cannot_supply_an_exclusion_bound()
    {
        Assert.False(Cell(0x803).NavmeshBoundsComplete);
        Assert.False(Cell(0x804).NavmeshBoundsComplete);
        Assert.Null(Cell(0x803).NavmeshSquares);
    }

    [Fact]
    public void Empty_and_deleted_geometry_are_known_empty()
    {
        Assert.Contains(_read.PluginCell(0, K(0x805))!.Navmeshes, n => n.FormKey == K(0x905) && n.Deleted && n.Vertices.Count == 3);
        Assert.True(Cell(0x802).NavmeshBoundsComplete);
        Assert.True(Cell(0x805).NavmeshBoundsComplete);
        Assert.Null(Cell(0x802).NavmeshSquares);
        Assert.Null(Cell(0x805).NavmeshSquares);
    }

    [Fact]
    public void Duplicate_navmesh_records_are_visible_across_cells_and_deletion_headers()
    {
        Assert.True(_read.NavmeshHolders(Duplicate).Single().Duplicate);
        Assert.True(_read.NavmeshHolders(Duplicate).Single().Deleted);
        Assert.True(_read.NavmeshHolders(SameCell).Single().Duplicate);
        Assert.False(_read.NavmeshHolders(Giant).Single().Duplicate);
    }

    [Fact]
    public void Reopened_prepared_files_retain_the_same_bounds_completeness_and_duplicate_flags()
    {
        var again = WorldRead.Open(new[] { _path }, Path.Combine(_dir, "cache"));
        Assert.Equal(0, again.Prepared); Assert.Equal(1, again.Reused);
        Assert.Equal(_read.PluginCells(0), again.PluginCells(0));
        Assert.Equal(_read.NavmeshHolders(Duplicate), again.NavmeshHolders(Duplicate));
    }
}
