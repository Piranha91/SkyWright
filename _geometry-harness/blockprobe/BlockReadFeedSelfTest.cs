using HarnessShared;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using SkyWright.Engine;

static class BlockReadFeedSelfTest
{
    public static void Check(ProbeSelfTest t)
    {
        const SkyrimRelease rel = SkyrimRelease.SkyrimSE;
        string dir = Path.Combine(t.Root, "route-read-parents");
        Directory.CreateDirectory(dir);
        var mod = new SkyrimMod(ModKey.FromFileName("RouteParents.esm"), rel);
        FormKey Key(uint n) => new(mod.ModKey, n);
        var child = Key(0x900); var parent = Key(0x901); var ancestor = Key(0x902); var irrelevant = Key(0x903);
        var unknown = Key(0x904); var missing = Key(0x905);
        PlacedObject Ref(FormKey k, FormKey? p = null)
        {
            var r = new PlacedObject(k, rel) { Placement = new Placement { Position = new P3Float(10, 20, 30) } };
            if (p is { } pk) { r.EnableParent = new EnableParent(); r.EnableParent.Reference.SetTo(pk); }
            return r;
        }
        Cell Room(uint n, params PlacedObject[] refs)
        {
            var c = new Cell(Key(n), rel) { Flags = Cell.Flag.IsInteriorCell };
            foreach (var r in refs) c.Temporary.Add(r);
            MovedRefFixture.FileInterior(mod, c); return c;
        }
        var target = Room(0x800, Ref(child, parent), Ref(unknown, missing));
        var navKey = Key(0x950);
        target.NavigationMeshes.Add(BlockFixture.Grid(navKey, target.FormKey, 1, 1, 64, 0, 0));
        Room(0x801, Ref(parent, ancestor)); Room(0x802, Ref(ancestor)); Room(0x803, Ref(irrelevant));
        string masterPath = Path.Combine(dir, mod.ModKey.FileName.String);
        mod.BeginWrite.ToPath(masterPath).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).Write();
        var patch = new SkyrimMod(ModKey.FromFileName("RouteParentsPatch.esp"), rel);
        var removed = new Cell(Key(0x804), rel) { Flags = Cell.Flag.IsInteriorCell };
        removed.Temporary.Add(new PlacedObject(ancestor, rel) { IsDeleted = true });
        MovedRefFixture.FileInterior(patch, removed);
        var navOnly = new Cell(Key(0x805), rel) { Flags = Cell.Flag.IsInteriorCell };
        navOnly.NavigationMeshes.Add(BlockFixture.Grid(navKey, navOnly.FormKey, 1, 1, 64, 128, 0));
        MovedRefFixture.FileInterior(patch, navOnly);
        string patchPath = Path.Combine(dir, patch.ModKey.FileName.String);
        patch.BeginWrite.ToPath(patchPath).WithLoadOrder(mod).Write();
        bool bounded = false;
        try { BlockReadFeed.Open(new[] { masterPath }, Path.Combine(dir, "world-read"), PlacementExtract.FromMod(mod).Where(c => c.Cell == target.FormKey), planningBudget: 0); }
        catch (WorldReadException ex) { bounded = ex.Message.Contains("planning budget", StringComparison.Ordinal); }
        t.Check("BR0 exhausted planning budget requests full walk, never truncated input", bounded, "zero planning budget");
        foreach (bool deleted in new[] { false, true })
        {
            var paths = deleted ? new[] { masterPath, patchPath } : new[] { masterPath };
            var cp = PlacementExtract.FromMod(mod).Single(c => c.Cell == target.FormKey);
            var feed = BlockReadFeed.Open(paths, Path.Combine(dir, "world-read"), new[] { cp });
            var full = new EnableFactsIndex(); var local = new EnableFactsIndex(); var fed = new HashSet<FormKey>();
            var fullWalk = new BlockWalk(new() { [cp.Cell] = cp });
            var localWalk = new BlockWalk(new() { [cp.Cell] = cp });
            void Observe(EnableFactsIndex index, CellPlacements c)
            { foreach (var d in c.DeletedRefs ?? []) index.NoteDeleted(d.FormKey); foreach (var r in c.Refs) index.Note(r); }
            for (int p = 0; p < paths.Length; p++)
            {
                using var m = SkyrimMod.CreateFromBinaryOverlay(paths[p], rel);
                fullWalk.Plugin(m, Path.GetFileName(paths[p]), _ => { });
                localWalk.Prepared(m, Path.GetFileName(paths[p]), feed.Cells(p), _ => { });
                foreach (var c in LastSighting.Cells(m)) Observe(full, c);
                foreach (var c in feed.Cells(p))
                { Observe(local, c); fed.UnionWith(c.Refs.Select(r => r.FormKey)); }
            }
            string arm = deleted ? "deleted ancestor" : "live ancestor";
            t.Check("BR1 " + arm + ": both remote enable ancestors are read", fed.Contains(parent) && fed.Contains(ancestor), string.Join(", ", fed));
            t.Check("BR2 " + arm + ": unrelated room never enters the index", !fed.Contains(irrelevant), $"{fed.Count} references");
            t.Check("BR3 " + arm + ": retained enable facts exactly match full walk",
                new[] { child, parent, ancestor, unknown, missing }.All(k => Equals(full.Facts(k), local.Facts(k))), arm);
            var fullPop = EnablePopulation.LoadTime(full); var localPop = EnablePopulation.LoadTime(local);
            t.Check("BR4 " + arm + ": known and unresolved child decisions match full walk",
                Equals(fullPop.Resolution(child), localPop.Resolution(child)) && Equals(fullPop.Resolution(unknown), localPop.Resolution(unknown)), arm);
            t.Check("BR5 " + arm + ": navmesh-only remote holder removes its old copy",
                fullWalk.WinNav.ContainsKey(navKey) == !deleted && localWalk.WinNav.ContainsKey(navKey) == !deleted, arm);
        }
    }
}
