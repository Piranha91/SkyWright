using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using SkyWright.Engine;
using Workbench;
using Xunit;
using SkCell = Mutagen.Bethesda.Skyrim.Cell;

namespace WorkbenchTests;

/// <summary>The app prepares the world read's per-plugin files in the background when a load order is read
/// (WorldReadPrepare.cs), so the first view does not prepare them inside the press. The race with a view that arrives
/// during the preparation is the Engine's rule 29 (WorldReadTests).</summary>
public sealed class WorldReadPrepareTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "sw-wr-prepare-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

    static readonly SkyrimRelease Rel = SkyrimRelease.SkyrimSE;

    /// <summary>A master holding one interior cell with one placed reference at x.</summary>
    static string Plugin(string dir, string name, float x)
    {
        var mk = new ModKey(name, ModType.Master);
        var m = new SkyrimMod(mk, Rel);
        var cell = new SkCell(new FormKey(mk, 0x850), Rel) { Flags = SkCell.Flag.IsInteriorCell };
        cell.Temporary.Add(new PlacedObject(new FormKey(mk, 0x901), Rel) { Placement = new Placement { Position = new P3Float(x, 0, 0) } });
        var block = new CellBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock };
        var sub = new CellSubBlock { BlockNumber = 5, GroupType = GroupTypeEnum.InteriorCellSubBlock };
        sub.Cells.Add(cell); block.SubBlocks.Add(sub); m.Cells.Records.Add(block);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, mk.FileName.String);
        m.BeginWrite.ToPath(path).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).Write();
        return path;
    }

    static WorldReadPrepare.Outcome Done(Task<WorldReadPrepare.Outcome> t, string rule)
    {
        Assert.True(t.Wait(TimeSpan.FromSeconds(60)), $"[{rule}] the background preparation must finish within 60 s");
        return t.Result;
    }

    [Fact]
    public void BP1_background_preparation_leaves_files_a_later_view_reuses()
    {
        string plugins = Path.Combine(_dir, "plugins"), cache = Path.Combine(_dir, "cache");
        var paths = new[] { Plugin(plugins, "BpA", 100), Plugin(plugins, "BpB", 200) };
        var bg = Done(WorldReadPrepare.Start(paths, cache, "the test's load order"), "BP-1");
        Assert.True(bg.Prepared == 2, $"[BP-1] the background preparation must prepare both plugins' files; prepared {bg.Prepared}");
        var view = WorldRead.Open(paths, cache);
        Assert.True(view.Prepared == 0 && view.Reused == 2,
            $"[BP-1] a view after the background preparation must prepare nothing inside the press: prepared {view.Prepared}, reused {view.Reused} (0, 2 expected)");
    }

    [Fact]
    public void BP2_a_plugin_changed_after_preparation_is_prepared_again()
    {
        string plugins = Path.Combine(_dir, "plugins"), cache = Path.Combine(_dir, "cache");
        var paths = new[] { Plugin(plugins, "BpA", 100), Plugin(plugins, "BpB", 200) };
        var first = Done(WorldReadPrepare.Start(paths, cache, "the test's load order"), "BP-2");
        Assert.True(first.Prepared == 2, $"[BP-2] precondition: the first preparation prepares both plugins; prepared {first.Prepared}");
        Plugin(plugins, "BpB", 900);   // the modder changes one plugin after the preparation
        var again = Done(WorldReadPrepare.Start(paths, cache, "the test's load order"), "BP-2");
        Assert.True(again.Prepared == 1 && again.Reused == 1,
            $"[BP-2] the load order read again after a plugin changed must prepare that plugin again: prepared {again.Prepared}, reused {again.Reused} (1, 1 expected)");
        var view = WorldRead.Open(paths, cache);
        var x = view.Lookup(new FormKey(new ModKey("BpB", ModType.Master), 0x901))?.Ref?.Position.X;
        Assert.True(view.Prepared == 0 && x == 900f,
            $"[BP-2] the view after it must prepare nothing and read the new content: prepared {view.Prepared}, x {x?.ToString() ?? "nothing"} (0, 900 expected)");
    }
}
