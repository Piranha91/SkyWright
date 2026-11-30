using HarnessShared;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Noggog;

/// <summary>A giant whose real body supports a remote dependent, beyond its absent OBND and the seed's cell ring.
/// Moving it away exposes another mod's previously harmless moved support. Both relationships must be rejudged.</summary>
static class ContactScopeFixture
{
    internal static int Write(string root, bool restoreSupport = false, bool baseOnly = false)
    {
        const SkyrimRelease release = SkyrimRelease.SkyrimSE;
        var baseKey = new ModKey("ClosureBase", ModType.Master);
        FormKey K(uint id) => new(baseKey, id);
        var world = K(0x800); var near = K(0x810); var far = K(0x811);
        var giant = K(0x820); var host = K(0x821); var small = K(0x822);
        var g = K(0x830); var h = K(0x831);
        float dependentX = baseOnly ? 30000 : 19000;
        int farGrid = baseOnly ? 7 : 4;
        string mods = Path.Combine(root, "instance", "mods");
        PlacedObject Ref(FormKey key, FormKey body, float x, float z)
        {
            var r = new PlacedObject(key, release) { Placement = new() { Position = new(x, 0, z), Rotation = new(0, 0, 0) } };
            r.Base.SetTo(body); return r;
        }
        Cell Cell(FormKey key, int x, params PlacedObject[] refs)
        {
            var c = new Cell(key, release) { Grid = new() { Point = new P2Int(x, 0) } };
            foreach (var r in refs) c.Temporary.Add(r); return c;
        }
        void Cells(SkyrimMod m, params Cell[] cells)
        {
            var w = new Worldspace(world, release) { EditorID = "ClosureWorld" };
            var b = new WorldspaceBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellBlock };
            var s = new WorldspaceSubBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellSubBlock };
            foreach (var c in cells) s.Items.Add(c); b.Items.Add(s); w.SubCells.Add(b); m.Worldspaces.Add(w);
        }
        string Save(SkyrimMod m, params ISkyrimModGetter[] masters)
        {
            var dir = Path.Combine(mods, m.ModKey.Name); Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, m.ModKey.FileName.String); m.BeginWrite.ToPath(path).WithLoadOrder(masters).Write(); return path;
        }
        var master = new SkyrimMod(baseKey, release);
        foreach (var (key, model) in new[] { (giant, "giant"), (host, "host"), (small, "small"), (K(0x823), "wide") })
            master.Statics.Add(new Static(key, release) { EditorID = model, Model = new() { File = "closure\\" + model + ".nif" } });
        Cells(master, Cell(near, 0, Ref(g, giant, 0, restoreSupport ? -2000 : 0)), Cell(far, farGrid, Ref(h, host, dependentX, 19900)));
        var masterPath = Save(master);
        using var read = SkyrimMod.CreateFromBinaryOverlay(masterPath, release);
        var dep = new SkyrimMod(new ModKey("ClosureDependent", ModType.Plugin), release);
        var depKey = new FormKey(dep.ModKey, 0x800);
        Cells(dep, Cell(far, farGrid, Ref(depKey, small, dependentX, 20020))); var depPath = Save(dep, read);
        if (baseOnly)
        {
            using var depRead = SkyrimMod.CreateFromBinaryOverlay(depPath, release);
            var shape = new SkyrimMod(new ModKey("ClosureShape", ModType.Plugin), release);
            Cells(shape, Cell(far, farGrid, Ref(depKey, K(0x823), dependentX, 20020))); Save(shape, read, depRead);
        }
        var move = new SkyrimMod(new ModKey("ClosureMover", ModType.Plugin), release);
        Cells(move, Cell(far, farGrid, Ref(h, host, dependentX, 18900))); Save(move, read);
        var patch = new SkyrimMod(new ModKey("ClosurePatch", ModType.Plugin), release);
        Cells(patch, Cell(near, 0, Ref(g, giant, 0, restoreSupport ? 0 : -2000))); Save(patch, read);
        string meshes = Path.Combine(mods, baseKey.Name, "meshes", "closure"); Directory.CreateDirectory(meshes);
        foreach (var (name, half) in new[] { ("giant", 20000f), ("host", 100f), ("small", 20f) })
            File.WriteAllBytes(Path.Combine(meshes, name + ".nif"), PopulationFixture.Mesh(half, true));
        File.WriteAllBytes(Path.Combine(meshes, "wide.nif"), PopulationFixture.Mesh(new System.Numerics.Vector3(12000, 20, 20), true));
        Console.WriteLine("wrote contact closure fixture at " + root);
        return 0;
    }
}
