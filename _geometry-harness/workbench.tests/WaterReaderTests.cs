using HarnessShared;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using ViewProbe;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Real plugin overlays through the renderer's production water reader and the map reader.
/// Defining-flagged and all-partial cases are resolver compatibility controls, not game measurements.</summary>
public sealed class WaterReaderTests : IDisposable
{
    const SkyrimRelease Rel = SkyrimRelease.SkyrimSE;
    static readonly ModKey Base = new("WaterBase", ModType.Master);
    static readonly FormKey W = new(Base, 0x800), C = new(Base, 0x801), Water = new(Base, 0x802);
    readonly string _root = Path.Combine(Path.GetTempPath(), "sw-water-readers-" + Guid.NewGuid().ToString("N"));
    readonly List<string> _paths = new();
    public WaterReaderTests() => Directory.CreateDirectory(_root);
    public void Dispose() => Directory.Delete(_root, true);

    void Add(string name, bool flagged, float? height, bool empty = false, bool parent = false, bool? cellFlagged = null, bool land = false)
    {
        var key = ModKey.FromFileName(name);
        var mod = new SkyrimMod(key, Rel);
        if (!empty)
        {
            var world = new Worldspace(W, Rel) { EditorID = name, MajorRecordFlagsRaw = flagged ? 0x4000 : 0 };
            if (height is { } h)
            {
                world.LandDefaults = new WorldspaceLandDefaults { DefaultWaterHeight = h };
                world.Water.SetTo(Water);
            }
            if (parent) world.Parent = new WorldspaceParent { Worldspace = new FormLink<IWorldspaceGetter>(new FormKey(Base, 0x900)) };
            var cell = new Cell(C, Rel) { EditorID = name, MajorRecordFlagsRaw = (cellFlagged ?? flagged) ? 0x4000 : 0,
                Flags = Cell.Flag.HasWater, Grid = new CellGrid { Point = new P2Int(0, 0) }, WaterHeight = height };
            if (land) cell.Landscape = new Landscape(new FormKey(Base, 0x803), Rel);
            var block = new WorldspaceBlock { GroupType = GroupTypeEnum.ExteriorCellBlock };
            var sub = new WorldspaceSubBlock { GroupType = GroupTypeEnum.ExteriorCellSubBlock };
            sub.Items.Add(cell); block.Items.Add(sub); world.SubCells.Add(block); mod.Worldspaces.Add(world);
        }
        var path = Path.Combine(_root, name);
        var parents = _paths.Select(p => SkyrimMod.CreateFromBinaryOverlay(p, Rel)).ToArray();
        try { mod.BeginWrite.ToPath(path).WithLoadOrder(parents).Write(); }
        finally { foreach (var p in parents) p.Dispose(); }
        _paths.Add(path);
    }

    (WaterRecordWalk.WorldFields World, float CellHeight, int TakenWorlds, int TakenCells) Read(IEnumerable<string>? paths = null)
    {
        var reader = new WaterRecordWalk();
        WaterRecordWalk.WorldFields world = default;
        float cell = float.NaN; int worlds = 0, cells = 0;
        foreach (var path in paths ?? _paths)
        {
            using var mod = SkyrimMod.CreateFromBinaryOverlay(path, Rel);
            foreach (var ws in mod.Worldspaces)
            {
                if (reader.World(ws, mod.ModKey, out var w)) { world = w; worlds++; }
                // Child records are read even when their WRLD's body is ignored, exactly as the render walk does.
                foreach (var c in ws.SubCells.SelectMany(b => b.Items).SelectMany(s => s.Items))
                    if (reader.Cell(c, mod.ModKey, out var f)) { cell = f.Height; cells++; }
            }
        }
        return (world, cell, worlds, cells);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Renderer_ignores_later_partial_water_including_over_a_flagged_definer(bool flaggedDefiner)
    {
        Add(Base.FileName, flaggedDefiner, -14000);
        Add("Partial.esp", true, -13800);
        var got = Read();
        Assert.Equal(-14000, got.World.DefaultHeight);
        Assert.Equal(-14000, got.CellHeight);
        Assert.Equal((1, 1), (got.TakenWorlds, got.TakenCells));
    }

    [Fact]
    public void Renderer_uses_latest_partial_when_every_available_copy_is_partial()
    {
        Add(Base.FileName, false, null, empty: true);
        Add("First.esp", true, -14000);
        Add("Second.esp", true, -13800);
        var got = Read();
        Assert.Equal(-13800, got.World.DefaultHeight);
        Assert.Equal(-13800, got.CellHeight);
        Assert.Equal((2, 2), (got.TakenWorlds, got.TakenCells));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Renderer_ignores_partial_CELL_water_independently_of_WRLD_selection(bool flaggedDefiner)
    {
        Add(Base.FileName, flaggedDefiner, -14000);
        Add("Partial.esp", true, -13800);
        Assert.Equal(-14000, Read().CellHeight);
    }

    [Fact]
    public void Renderer_reads_full_child_under_partial_world_and_keeps_truth_separate()
    {
        Add(Base.FileName, false, -14000);
        Add("PartialWorld.esp", true, -13800, cellFlagged: false);
        var winner = Read();
        var truth = Read(_paths.Take(1));
        Assert.Equal(-14000, winner.World.DefaultHeight);
        Assert.Equal(-13800, winner.CellHeight);
        Assert.Equal((1, 2), (winner.TakenWorlds, winner.TakenCells));
        Assert.Equal(-14000, truth.CellHeight);
    }

    [Fact]
    public void Renderer_full_copy_replaces_water_as_a_whole_and_gets_zero_without_DNAM_or_parent()
    {
        Add(Base.FileName, false, -14000);
        Add("Full.esp", false, null);
        var got = Read();
        Assert.Equal(0, got.World.DefaultHeight);
        Assert.Equal(0f, got.World.RawDefault);
        Assert.Null(got.World.Water);
        Assert.Equal(float.MaxValue, got.CellHeight);
    }

    [Fact]
    public void Renderer_does_not_carry_the_previous_height_into_a_full_copy_with_parent()
    {
        Add(Base.FileName, false, -14000);
        Add("Child.esp", false, null, parent: true);
        var got = Read();
        Assert.Equal(float.MaxValue, got.World.DefaultHeight);
        Assert.Null(got.World.RawDefault);
        Assert.NotNull(got.World.Parent);
    }

    [Fact]
    public async Task Map_uses_zero_for_no_DNAM_without_a_parent()
    {
        Add(Base.FileName, false, null);
        using var index = await WorldIndex.BuildAsync(_paths.ToArray(), null, CancellationToken.None, TestCorpus.Path);
        var map = await index.TerrainOfAsync(W.ToString(), CancellationToken.None);
        Assert.Equal(0f, map.WaterHeight);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Boundary_index_agrees_on_defining_flagged_and_all_partial_fallbacks(bool allPartial)
    {
        Add(Base.FileName, true, -14000, empty: allPartial);
        if (allPartial) Add("First.esp", true, -13900);
        Add("Last.esp", true, -13800);
        var index = new CellBoundaryIndex();
        for (int i = 0; i < _paths.Count; i++)
        {
            using var mod = SkyrimMod.CreateFromBinaryOverlay(_paths[i], Rel);
            index.Ingest(i, mod);
        }
        var expected = allPartial ? -13800f : -14000f;
        Assert.Equal(expected, index.WorldWinner(W)!.Value.DefaultWaterHeight);
        Assert.Equal(expected, index.Cells[C].Water[^1].Tuple.Height);
        Assert.Equal(allPartial ? 2 : 0, index.Cells[C].Winner);
    }

    [Fact]
    public void Boundary_index_still_reads_LAND_beneath_partial_CELL()
    {
        Add(Base.FileName, false, -14000);
        Add("Partial.esp", true, -13800, land: true);
        var index = new CellBoundaryIndex();
        for (int i = 0; i < _paths.Count; i++)
        {
            using var mod = SkyrimMod.CreateFromBinaryOverlay(_paths[i], Rel);
            index.Ingest(i, mod);
        }
        Assert.Equal(0, index.Cells[C].Winner);
        Assert.Equal(1, index.Cells[C].LandDeclaresNone);
    }
}
