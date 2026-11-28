using HarnessShared;
using HousecarlCore;
using SkyWright.Engine;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Noggog;

namespace ViewProbe;

// --winning-refs-selftest, the F cases: what the world read feed (WorldReadFeed.cs) must carry beyond the cells a view
// wants. Each is a sighting in a cell no view of E00 admits or tracks anything from (E90 at grid 9,0 and E95 at 9,5 are
// beyond the large-reference grid; W2 is another worldspace), which still decides what E00's walk holds. Under
// SKYWRIGHT_WORLD_READ off the walk passes every cell and the cases are the reference; under on (the default) they fail
// when the feed drops its closure. The walk is the render's: WinningRefWalk, NavmeshSelection and EnableTables, fed per
// plugin in load order.
internal static partial class WinningRefsSelfTest
{
    // --world-read: with SKYWRIGHT_WORLD_READ on (the default) each walk of this self-test is fed by the world read's feed
    // for its target, as the render's walk is; off walks every cell of every plugin.
    static WorldReadFeed? FeedFor(IReadOnlyList<string> order, FormKey cell, bool interior, FormKey ws, (int, int)? grid,
                                  IEnumerable<FormKey>? navCells = null)
    {
        if (!WorldReadChoice.On()) return null;
        var feed = WorldReadFeed.Open(order);
        feed.Plan(cell, interior, ws, grid, null, navCells ?? Array.Empty<FormKey>(), Array.Empty<FormKey>());
        return feed;
    }

    static IEnumerable<CellPlacements> CellsFor(WorldReadFeed? feed, int plugin, ISkyrimModGetter mod) =>
        feed is null ? PlacementExtract.FromMod(mod, includeDeletions: true) : feed.Cells(plugin);

    static void FeedCases(string root)
    {
        var mk = new ModKey("WfMaster", ModType.Master); var lk = new ModKey("WfLater", ModType.Plugin);
        FormKey M(uint id) => new(mk, id);
        FormKey stat = M(0x801), w = M(0x830), top = M(0x831), e00 = M(0x840), e90 = M(0x841), e95 = M(0x842), e99 = M(0x843), e91 = M(0x844), w2 = M(0x860), w2top = M(0x861);
        FormKey a = M(0x901), c = M(0x902), x = M(0x903), y = M(0x904), q = M(0x905), z = M(0x906), nav = M(0x960);
        const float Far = 9 * 4096;

        static PlacedObject Ref(FormKey key, FormKey baseKey, float px, float py)
        {
            var r = new PlacedObject(key, Rel) { Placement = new Placement { Position = new P3Float(px, py, 0), Rotation = new P3Float(0, 0, 0) } };
            r.Base.SetTo(baseKey);
            return r;
        }
        static Cell Ext(FormKey key, int gx, int gy) => new(key, Rel) { Flags = default, Grid = new CellGrid { Point = new P2Int(gx, gy) } };
        static Worldspace World(FormKey wk, Cell? topCell, params Cell[] exteriors)
        {
            var ws = new Worldspace(wk, Rel);
            if (topCell is not null) ws.TopCell = topCell;
            if (exteriors.Length > 0)
            {
                var blk = new WorldspaceBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellBlock };
                var sub = new WorldspaceSubBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellSubBlock };
                foreach (var cl in exteriors) sub.Items.Add(cl);
                blk.Items.Add(sub); ws.SubCells.Add(blk);
            }
            return ws;
        }
        NavigationMesh Nav(float px, float py, short gx, short gy)
        {
            var d = new NavigationMeshData
            {
                NavmeshVersion = 12, CrcHash = 0xA5E9A03C,
                Parent = new WorldspaceNavmeshParent { Parent = new FormLink<IWorldspaceGetter>(w), Coordinates = new P2Int16(gx, gy) },
                Min = new P3Float(px, py, 0), Max = new P3Float(px + 100, py + 100, 0),
            };
            d.Vertices.Add(new P3Float(px, py, 0)); d.Vertices.Add(new P3Float(px + 100, py, 0)); d.Vertices.Add(new P3Float(px, py + 100, 0));
            d.Triangles.Add(new NavmeshTriangle { Vertices = new P3Int16(0, 1, 2), EdgeLink_0_1 = -1, EdgeLink_1_2 = -1, EdgeLink_2_0 = -1 });
            return new NavigationMesh(nav, Rel) { Data = d };
        }
        string Write(SkyrimMod mod, params ISkyrimModGetter[] masters)
        {
            var path = Path.Combine(root, mod.ModKey.FileName.String);
            mod.BeginWrite.ToPath(path).WithLoadOrder(masters).Write();
            return path;
        }

        // THE MASTER: E00 holds A, C (enable parent X) and the navmesh N; E90 holds X (enable parent Y); E95 holds Y; W2's
        // persistent cell holds the persistent Q.
        var master = new SkyrimMod(mk, Rel);
        master.Statics.Add(new Static(stat, Rel) { EditorID = "WfStatic", Model = new Model { File = "Meshes\\wf\\static.nif" } });
        var mE00 = Ext(e00, 0, 0);
        mE00.Temporary.Add(Ref(a, stat, 100, 100));
        var cRef = Ref(c, stat, 200, 200); cRef.EnableParent = new EnableParent(); cRef.EnableParent.Reference.SetTo(x); mE00.Temporary.Add(cRef);
        mE00.NavigationMeshes.Add(Nav(300, 300, 0, 0));
        var mE90 = Ext(e90, 9, 0);
        var xRef = Ref(x, stat, Far + 100, 100); xRef.EnableParent = new EnableParent(); xRef.EnableParent.Reference.SetTo(y); mE90.Temporary.Add(xRef);
        var mE95 = Ext(e95, 9, 5);
        mE95.Temporary.Add(Ref(y, stat, Far + 100, 5 * 4096 + 100));
        var mE99 = Ext(e99, 20, 20);   // nothing here bears on E00: a fed walk does not read it
        mE99.Temporary.Add(Ref(z, stat, 20 * 4096 + 100, 20 * 4096 + 100));
        master.Worldspaces.Add(World(w, Ext(top, 0, 0), mE00, mE90, mE95, mE99));
        var w2Top = Ext(w2top, 0, 0);
        w2Top.Persistent.Add(Ref(q, stat, 500, 500));
        master.Worldspaces.Add(World(w2, w2Top));
        var mPath = Write(master);
        using var mOv = SkyrimMod.CreateFromBinaryOverlay(mPath, Rel);

        // THE LATER PLUGIN: A moved to E90, N to E91 (a cell only N's move reaches); Y overridden in E95, initially disabled.
        var later = new SkyrimMod(lk, Rel);
        var lE90 = Ext(e90, 9, 0);
        lE90.Temporary.Add(Ref(a, stat, Far + 50, 50));
        var lE91 = Ext(e91, 9, 1);
        lE91.NavigationMeshes.Add(Nav(Far + 300, 4096 + 300, 9, 1));
        var lE95 = Ext(e95, 9, 5);
        var yOff = Ref(y, stat, Far + 100, 5 * 4096 + 100); yOff.MajorRecordFlagsRaw |= (int)SkyrimMajorRecord.SkyrimMajorRecordFlag.InitiallyDisabled; lE95.Temporary.Add(yOff);
        later.Worldspaces.Add(World(w, null, lE90, lE91, lE95));
        var lPath = Write(later, mOv);
        string[] order = { mPath, lPath };

        // the walk, as Program.cs's: per plugin in load order, each cell to the winning state, the navmesh selection and
        // the enable tables
        var winRef = new Dictionary<FormKey, PlacedRef>(); var persistent = new Dictionary<FormKey, (FormKey Ws, PlacedRef Ref)>();
        var cellOf = new Dictionary<FormKey, FormKey>();
        var walk = new WinningRefWalk(winRef, persistent, cellOf);
        walk.TrackEdge(w, (0, 0), true);
        var sel = new NavmeshSelection(e00, Array.Empty<string>(), Array.Empty<string>());
        var winNav = new Dictionary<FormKey, NavmeshGeometry>();
        var versions = new Dictionary<string, Dictionary<FormKey, NavmeshGeometry>>(StringComparer.OrdinalIgnoreCase);
        var disabled = new HashSet<FormKey>(); var parents = new Dictionary<FormKey, (FormKey Parent, bool Opposite)>();
        var feed = FeedFor(order, e00, false, w, (0, 0));
        for (int p = 0; p < order.Length; p++)
        {
            using var mod = SkyrimMod.CreateFromBinaryOverlay(order[p], Rel);
            foreach (var cp in CellsFor(feed, p, mod))
            {
                sel.Observe(cp, Path.GetFileName(order[p]), new HashSet<string>(), winNav, versions);
                foreach (var r in cp.Refs) EnableTables.Observe(r, disabled, parents);
                var (isTarget, inRing) = WinningRefWalk.Classify(cp, e00, false, true, w, (0, 0));
                walk.Observe(cp, isTarget, inRing);
            }
        }
        walk.MergePersistent(w, (0, 0), true);
        Console.WriteLine($"   feed cases: {(feed is null ? "every cell of every plugin (world read off)" : feed.Describe().Trim())}");
        var taken = walk.TakenOutKeys();
        Check("F1  moved by a later plugin to a cell beyond every tracked cell: not drawn, taken out (the feed follows its holders)",
              !winRef.ContainsKey(a) && taken.Contains(a),
              (winRef.TryGetValue(a, out var ra) ? $"drawn at {ra.Position.X:0},{ra.Position.Y:0}" : "not drawn") + (taken.Contains(a) ? ", taken out" : ", not taken out"));
        Check("F2  a navmesh a later plugin moves to such a cell: not a winner of the target (the feed follows its holders)",
              !winNav.ContainsKey(nav), winNav.ContainsKey(nav) ? $"winner in {sel.Provenance[winNav[nav]].Cell}" : "not a winner");
        var res = EnableState.Resolve(c, k => EnableTables.FactsOf(k, disabled, parents));
        Check("F3  enable parent in a far cell, ITS parent disabled by a later plugin in another far cell: the child is disabled (parents followed)",
              !res.Enabled && parents.TryGetValue(x, out var px0) && px0.Parent == y && disabled.Contains(y),
              $"child {(res.Enabled ? "enabled" : "disabled")}; X's parent {(parents.TryGetValue(x, out var px1) ? px1.Parent.ToString() : "unknown")}; Y {(disabled.Contains(y) ? "disabled" : "not seen disabled")}");
        Check("F4  a persistent reference of another worldspace: a merge candidate in its persistent cell (persistent cells are fed)",
              persistent.TryGetValue(q, out var pq) && pq.Ws == w2 && cellOf.TryGetValue(q, out var cq) && cq == w2top,
              persistent.ContainsKey(q) ? $"candidate in {cellOf.GetValueOrDefault(q)}" : "no candidate");
        Check("F5  control: C itself is drawn from E00 and A's master record was there", winRef.ContainsKey(c) && cellOf.GetValueOrDefault(c) == e00,
              winRef.ContainsKey(c) ? $"C in {cellOf.GetValueOrDefault(c)}" : "C absent");
        if (feed is not null)
            Check("F6  the feed is selective: a far cell nothing in E00 bears on (E99, grid 20,20) is not read",
                  !feed.Fed(0, e99) && feed.Fed(0, e90) && feed.Fed(1, e95), $"{feed.FedCells} of {feed.AllCells} plugin cells fed; E99 {(feed.Fed(0, e99) ? "fed" : "not fed")}");
    }
}
