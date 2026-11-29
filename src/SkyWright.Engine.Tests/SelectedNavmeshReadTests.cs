using System.Text.Json;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using Xunit;

namespace SkyWright.Engine.Tests;

public sealed class SelectedNavmeshReadTests
{
    static readonly ModKey Mod = new("SelectedNav", ModType.Plugin);
    static FormKey K(uint id) => new(Mod, id);
    static NavigationMesh Nav(uint id, FormKey cell, float x)
    {
        var data = new NavigationMeshData
        {
            NavmeshVersion = 12, Parent = new CellNavmeshParent { Parent = new FormLink<ICellGetter>(cell) },
            Min = new P3Float(-9, -8, -7), Max = new P3Float(1, 2, 3)
        };
        data.Vertices.Add(new P3Float(x, 0, 0)); data.Vertices.Add(new P3Float(x + 100, 0, 0)); data.Vertices.Add(new P3Float(x, 100, 0));
        data.Triangles.Add(new NavmeshTriangle { Vertices = new P3Int16(0, 1, 2), EdgeLink_0_1 = -1, EdgeLink_1_2 = -1, EdgeLink_2_0 = -1 });
        data.EdgeLinks.Add(new EdgeLink { Mesh = new FormLink<INavigationMeshGetter>(K(0x990)), TriangleIndex = 4, Unknown = 2 });
        data.DoorTriangles.Add(new DoorTriangle { Door = new FormLink<IPlacedObjectGetter>(K(0x991)), TriangleBeforeDoor = 0 });
        return new NavigationMesh(K(id), WrPlugins.Rel) { Data = data };
    }

    [Fact]
    public void Selected_read_matches_full_reader_for_interior_persistent_exterior_and_duplicate_records()
    {
        var mod = new SkyrimMod(Mod, WrPlugins.Rel);
        var room = WrPlugins.Int(K(0x800)); var top = WrPlugins.Ext(K(0x801), 0, 0); var far = WrPlugins.Ext(K(0x802), -1000, 999);
        WrPlugins.FileInterior(mod, room);
        mod.Worldspaces.Add(WrPlugins.World(K(0x803), top, far));
        room.NavigationMeshes.Add(Nav(0x900, room.FormKey, 0));
        top.NavigationMeshes.Add(Nav(0x901, top.FormKey, 400));
        far.NavigationMeshes.Add(Nav(0x902, far.FormKey, -4_096_000));
        // Full traversal skips an undecodable occurrence, but its first decoded occurrence wins even if deleted.
        room.NavigationMeshes.Add(new NavigationMesh(K(0x903), WrPlugins.Rel));
        top.NavigationMeshes.Add(Nav(0x903, top.FormKey, 600));
        far.NavigationMeshes.Add(Nav(0x900, far.FormKey, 700));
        var deleted = Nav(0x904, room.FormKey, 800); deleted.IsDeleted = true; room.NavigationMeshes.Add(deleted);
        far.NavigationMeshes.Add(Nav(0x904, far.FormKey, 900));
        var all = PlacementExtract.FromMod(mod).SelectMany(c => c.Navmeshes).ToList();
        foreach (var id in new uint[] { 0x900, 0x901, 0x902, 0x903, 0x904, 0x999 })
            Assert.Equal(JsonSerializer.Serialize(all.FirstOrDefault(n => n.FormKey == K(id))),
                JsonSerializer.Serialize(PlacementExtract.ReadNavmesh(mod, K(id))));
        foreach (var (id, x) in new (uint, float)[] { (0x900, 0), (0x901, 400), (0x902, -4_096_000), (0x903, 600), (0x904, 800) })
        {
            var selected = PlacementExtract.ReadNavmesh(mod, K(id));
            Assert.NotNull(selected); Assert.Equal(x, selected.Vertices[0].X);
            Assert.Single(selected.EdgeLinks!); Assert.Single(selected.DoorTriangles!);
        }
        Assert.True(PlacementExtract.ReadNavmesh(mod, K(0x904))!.Deleted);
        Assert.Equal(0, PlacementExtract.ReadNavmesh(mod, K(0x900))!.Vertices[0].X);
    }
}
