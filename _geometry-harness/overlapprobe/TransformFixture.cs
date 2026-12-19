using HarnessShared;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;

// Synthetic order for test_transform_reporting.py. All distances are in game units.
static class TransformFixture
{
    public static int Write(string root, bool olderMaster)
    {
        const SkyrimRelease release = SkyrimRelease.SkyrimSE;
        var mods = Path.Combine(root, "instance", "mods");
        var master = new SkyrimMod(new ModKey("Skyrim", ModType.Master), release);
        FormKey K(uint id) => new(master.ModKey, id);
        var box = K(0x810); var beam = K(0x811); var small = K(0x812);
        var meshes = Path.Combine(mods, "Skyrim", "meshes", "test");
        Directory.CreateDirectory(meshes);
        void Body(FormKey key, string name, float x, float y, float z)
        {
            master.Statics.Add(new Static(key, release) { EditorID = name, Model = new() { File = "test\\" + name + ".nif" } });
            File.WriteAllBytes(Path.Combine(meshes, name + ".nif"), PopulationFixture.Mesh(new System.Numerics.Vector3(x, y, z), true));
        }
        Body(box, "Box", 100, 100, 100);
        Body(beam, "Beam", 140, 30, 30);
        Body(small, "Small", 20, 20, 20);
        PlacedObject Ref(FormKey key, FormKey body, float x, float y = 0, float z = 0, float scale = 1, float angle = 0)
        {
            var r = new PlacedObject(key, release) { Placement = new() { Position = new(x,y,z), Rotation = new(0,0,angle) }, Scale = scale };
            r.Base.SetTo(body); return r;
        }
        string Save(SkyrimMod m, PlacedObject[] refs, params ISkyrimModGetter[] masters)
        {
            var cell = new Cell(K(0x801), release) { EditorID = "Inn", Flags = Cell.Flag.IsInteriorCell };
            foreach (var r in refs) cell.Temporary.Add(r);
            MovedRefFixture.FileInterior(m, cell);
            var dir = Path.Combine(mods, m.ModKey.Name); Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, m.ModKey.FileName.String);
            m.BeginWrite.ToPath(path).WithLoadOrder(masters).Write(); return path;
        }
        var path = Save(master, [Ref(K(0x820), box, 0), Ref(K(0x821), box, 1000), Ref(K(0x822), beam, 2000),
            Ref(K(0x823), box, 3000), Ref(K(0x824), box, 4000), Ref(K(0x825), beam, 5000)]);
        using var sk = SkyrimMod.CreateFromBinaryOverlay(path, release);
        var inn = new SkyrimMod(new ModKey("Inn", ModType.Plugin), release);
        FormKey I(uint id) => new(inn.ModKey, id);
        var changed = Ref(K(0x820), beam, 0, z: 400, scale: .9f);
        Save(inn, [changed, Ref(K(0x823), box, 3000, z: 400),
            Ref(I(0x830), box, 140, 20, 25), Ref(I(0x831), box, -140, 20, 25),
            Ref(I(0x832), box, 1230, 10, 20), Ref(I(0x833), box, 2010, 180, 10),
            Ref(I(0x834), box, 3300, 0, 25), Ref(I(0x835), small, 4000, 0, 120),
            Ref(I(0x836), small, 5100, 0, 50)], sk);
        var later = new SkyrimMod(new ModKey("Later", ModType.Plugin), release);
        ISkyrimModGetter[] supplies = [sk];
        if (olderMaster)
        {
            // Force a real dependency by overriding Near's static. Later's 820 matches Skyrim
            // despite Near supplying a different height. Inn still has only Skyrim as master.
            var near = new SkyrimMod(new ModKey("Near", ModType.Master), release);
            var marker = new FormKey(near.ModKey, 0x880);
            near.Statics.Add(new Static(marker, release) { EditorID = "NearMarker" });
            Save(near, [Ref(K(0x820), box, 0, z: 200)], sk);
            later.Statics.Add(new Static(marker, release) { EditorID = "LaterMarker" });
            supplies = [sk, near];
        }
        Save(later,
            [Ref(K(0x820), box, 0), Ref(K(0x821), box, 1000, scale: 1.6f), Ref(K(0x822), beam, 2000, angle: 1.5707963f),
             Ref(K(0x823), box, 3000), Ref(K(0x824), box, 4000, scale: .5f), Ref(K(0x825), beam, 5000, angle: 1.5707963f)], supplies);
        return 0;
    }
}
