using HousecarlCore;
using SkyWright.Engine;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Noggog;

namespace ViewProbe;

// --winning-refs-selftest: known answers for WinningRefWalk (WinningRefs.cs), the code the render's load-order walk
// runs. No game data. Mutagen writes a small master and override plugins into a temp folder; they are read back through
// PlacementExtract.FromMod in load order, exactly as the render reads a real order, classified with the render's own
// Classify, fed to Observe, and merged with MergePersistent. Each case asserts which references the winning state
// admits, at which position, and in which cell.
//
// The world: worldspace W with a persistent cell T and exterior cells E00 (0,0), E10 (1,0), E50 (5,0), E55 (5,5);
// interior cells I1 and I2; a second worldspace W2 with a persistent cell and a cell at the same grid (0,0), so the
// same XY lies in two worlds. One modelled static base. Every position is the fixture's own.
//
// Exit 0 when every case passes (KNOWN-GAP rows do not fail the run); 1 otherwise. VP_WINREF_CANARY=1 plants one
// deliberately wrong expectation (in C1), which must fail: a sweep whose canary passes is a broken sweep.
internal static partial class WinningRefsSelfTest
{
    const SkyrimRelease Rel = SkyrimRelease.SkyrimSE;
    static int _pass, _fail, _gap;

    static void Check(string name, bool ok, string detail)
    {
        if (ok) _pass++; else _fail++;
        Console.WriteLine($"   {(ok ? "PASS" : "FAIL"),-9} {name,-78} {detail}");
    }

    /// <summary>A case the tool is known not to handle yet: reported, never counted as a pass.</summary>
    static void KnownGap(string name, bool closed, string detail)
    {
        if (closed) { _fail++; Console.WriteLine($"   {"FAIL",-9} {name,-78} the known gap now passes: update the case and the README. {detail}"); return; }
        _gap++;
        Console.WriteLine($"   {"KNOWN-GAP",-9} {name,-78} {detail}");
    }

    public static int Run()
    {
        _pass = _fail = _gap = 0;
        // VP_WINREF_KEEP=<dir>: write the fixture plugins there and keep them, so an independent reader can be checked
        // against the same files and the same answers. The folder must be empty or absent.
        string? keep = Environment.GetEnvironmentVariable("VP_WINREF_KEEP") is { Length: > 0 } k ? Path.GetFullPath(k) : null;
        if (keep is not null && Directory.Exists(keep) && Directory.EnumerateFileSystemEntries(keep).Any())
        {
            Console.WriteLine($"winning-refs-selftest: VP_WINREF_KEEP folder '{keep}' is not empty; refusing to write into it");
            return 2;
        }
        var root = keep ?? Path.Combine(Path.GetTempPath(), "vp-winref-" + Environment.ProcessId);
        Directory.CreateDirectory(root);
        // --world-read (WorldReadFeed.cs): SKYWRIGHT_WORLD_READ on (the default) feeds every walk below through the world
        // read's feed for its target, off walks every cell; the prepared files go in the fixture's own folder.
        WorldReadChoice.CacheOption = Path.Combine(root, "world-read");
        Console.WriteLine(WorldReadChoice.On() ? $"winning-refs-selftest: world read on (schema {WorldRead.Schema}): each walk is fed by the world read's feed"
                                               : "winning-refs-selftest: world read off: each walk passes every cell of every plugin");
        try { Body(root); }
        catch (Exception ex) { Check("fixture", false, $"threw {ex.GetType().Name}: {ex.Message}"); }
        try { var feedRoot = Path.Combine(root, "feed"); Directory.CreateDirectory(feedRoot); FeedCases(feedRoot); }
        catch (Exception ex) { Check("feed fixture", false, $"threw {ex.GetType().Name}: {ex.Message}"); }
        finally { if (keep is null) { try { Directory.Delete(root, true); } catch { } } else Console.WriteLine($"   fixture kept in {keep}"); }
        Console.WriteLine($"winning-refs-selftest: {_pass} passed, {_fail} failed, {_gap} known gap(s)");
        return _fail == 0 ? 0 : 1;
    }

    sealed record Walked(Dictionary<FormKey, PlacedRef> WinRef, Dictionary<FormKey, (FormKey Ws, PlacedRef Ref)> Persistent,
                         Dictionary<FormKey, FormKey> CellOf)
    {
        public HashSet<FormKey>? TakenOut { get; set; }
        public int? EdgeAdded { get; set; }
    }

    static void Body(string root)
    {
        var mKey = new ModKey("WrMaster", ModType.Master);
        FormKey M(uint id) => new(mKey, id);
        var stat = M(0x801);
        var wKey = M(0x830); var topK = M(0x831);
        var e00 = M(0x840); var e10 = M(0x841); var e50 = M(0x842); var e55 = M(0x843);
        var i1 = M(0x850); var i2 = M(0x851);
        var w2Key = M(0x860); var w2Top = M(0x861); var w2e00 = M(0x862);   // a second worldspace: the same XY, another world
        FormKey R(int n) => M((uint)(0x900 + n));

        static PlacedObject Ref(FormKey key, FormKey baseKey, float x, float y)
        {
            var r = new PlacedObject(key, Rel) { Placement = new Placement { Position = new P3Float(x, y, 0), Rotation = new P3Float(0, 0, 0) } };
            r.Base.SetTo(baseKey);
            return r;
        }
        static PlacedObject DeletedRef(FormKey key) => new(key, Rel) { IsDeleted = true };
        static Cell Ext(FormKey key, int x, int y) => new(key, Rel) { Flags = default, Grid = new CellGrid { Point = new P2Int(x, y) } };
        static Cell Int(FormKey key) => new(key, Rel) { Flags = Cell.Flag.IsInteriorCell };
        static void FileInterior(SkyrimMod mod, Cell cell)
        {
            uint id = cell.FormKey.ID;
            int blockN = (int)(id % 10), subN = (int)((id / 10) % 10);
            var block = mod.Cells.Records.FirstOrDefault(b => b.BlockNumber == blockN);
            if (block is null) { block = new CellBlock { BlockNumber = blockN, GroupType = GroupTypeEnum.InteriorCellBlock }; mod.Cells.Records.Add(block); }
            var sub = block.SubBlocks.FirstOrDefault(s => s.BlockNumber == subN);
            if (sub is null) { sub = new CellSubBlock { BlockNumber = subN, GroupType = GroupTypeEnum.InteriorCellSubBlock }; block.SubBlocks.Add(sub); }
            sub.Cells.Add(cell);
        }
        static Worldspace World(FormKey wk, Cell? top, params Cell[] exteriors)
        {
            var ws = new Worldspace(wk, Rel);
            if (top is not null) ws.TopCell = top;
            if (exteriors.Length > 0)
            {
                var blk = new WorldspaceBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellBlock };
                var sub = new WorldspaceSubBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellSubBlock };
                foreach (var c in exteriors) sub.Items.Add(c);
                blk.Items.Add(sub); ws.SubCells.Add(blk);
            }
            return ws;
        }
        string Write(SkyrimMod mod, params ISkyrimModGetter[] masters)
        {
            var path = Path.Combine(root, mod.ModKey.FileName.String);
            mod.BeginWrite.ToPath(path).WithLoadOrder(masters).Write();
            return path;
        }

        // ---- THE MASTER -----------------------------------------------------------------------------------------
        //   E00: R1 R5 R6 R7 R12 R13        E10: R2 R8        E55: R9        T (persistent): R3 R10 R11        I1: R4
        var master = new SkyrimMod(mKey, Rel);
        static ObjectBounds Obnd(short x0, short y0, short z0, short x1, short y1, short z1) =>
            new() { First = new P3Int16(x0, y0, z0), Second = new P3Int16(x1, y1, z1) };
        master.Statics.Add(new Static(stat, Rel) { EditorID = "WrStatic", Model = new Model { File = "Meshes\\wr\\static.nif" } });
        // The ring edge (E cases): four more modelled bases, their OBNDs the only thing that differs. WrStatic keeps no
        // OBND, so the earlier cases' references (R23 and R25 stand on the 3x3's high edges) are never edge candidates.
        var statBig = M(0x802); var statHuge = M(0x803); var statPole = M(0x804); var statSmall = M(0x805);
        master.Statics.Add(new Static(statSmall, Rel) { EditorID = "WrSmall", Model = new Model { File = "Meshes\\wr\\small.nif" },
                                                        ObjectBounds = Obnd(-10, -10, 0, 10, 10, 20) });
        master.Statics.Add(new Static(statBig, Rel) { EditorID = "WrBig", Model = new Model { File = "Meshes\\wr\\big.nif" },
                                                      ObjectBounds = Obnd(-3000, -100, 0, 3000, 100, 500) });
        master.Statics.Add(new Static(statHuge, Rel) { EditorID = "WrHuge", Model = new Model { File = "Meshes\\wr\\huge.nif" },
                                                       ObjectBounds = Obnd(-6000, -100, 0, 6000, 100, 500) });
        master.Statics.Add(new Static(statPole, Rel) { EditorID = "WrPole", Model = new Model { File = "Meshes\\wr\\pole.nif" },
                                                       ObjectBounds = Obnd(-100, -100, 0, 100, 100, 6000) });
        var mTop = new Cell(topK, Rel) { Flags = default };
        mTop.Persistent.Add(Ref(R(3), stat, 200, 200));                     // inside (0,0)
        mTop.Persistent.Add(Ref(R(10), stat, 300, 300));                    // inside (0,0)
        mTop.Persistent.Add(Ref(R(15), stat, 400, 400));                    // inside (0,0); A moves it to W2
        mTop.Persistent.Add(Ref(R(11), stat, 5 * 4096 + 100, 100));         // inside (5,0): outside the 3x3 of (0,0)
        // The merge box's edges, target E00 (0,0): ring on spans [-4096, 8192) on each axis, ring off [0, 4096).
        mTop.Persistent.Add(Ref(R(22), stat, -4096, 100));                  // ring on: on the low X edge, inside
        mTop.Persistent.Add(Ref(R(23), stat, 8192, 100));                   // ring on: on the high X edge, outside
        mTop.Persistent.Add(Ref(R(24), stat, 100, -4096));                  // ring on: on the low Y edge, inside
        mTop.Persistent.Add(Ref(R(25), stat, 100, 8192));                   // ring on: on the high Y edge, outside
        mTop.Persistent.Add(Ref(R(26), stat, 0, 50));                       // ring off: on the low X edge, inside
        mTop.Persistent.Add(Ref(R(27), stat, 4096, 50));                    // ring off: on the high X edge, outside
        var mE00 = Ext(e00, 0, 0);
        foreach (var (n, px0) in new[] { (1, 100f), (5, 110f), (6, 120f), (7, 130f), (12, 140f), (13, 150f), (14, 160f), (16, 170f), (17, 180f), (30, 190f) }) mE00.Temporary.Add(Ref(R(n), stat, px0, 100));
        var mE10 = Ext(e10, 1, 0); mE10.Temporary.Add(Ref(R(2), stat, 4200, 100)); mE10.Temporary.Add(Ref(R(8), stat, 4210, 100));
        mE10.Persistent.Add(Ref(R(20), stat, 4250, 120));                   // persistent under an ORDINARY exterior cell (ring)
        mE10.Temporary.Add(Ref(R(29), stat, 4220, 110));                    // X deletes it in a copy of E10 holding nothing else
        var mE55 = Ext(e55, 5, 5); mE55.Temporary.Add(Ref(R(9), stat, 5 * 4096 + 100, 5 * 4096 + 100));
        var mE50 = Ext(e50, 5, 0);
        // ---- THE RING EDGE (target E00 (0,0): the 3x3 spans [-4096, 8192) on each axis) ------------------------------
        //   E20 (2,0), two cells out: R40 big, enters; R41 small, does not; R43 pole tipped toward the ring (rot Y +90),
        //   enters; R44 tipped away (rot Y -90), does not; R45 upright, does not; R47 big, A moves it to E50; R49 big, A
        //   deletes it; R50 big at scale 2, enters only because of the scale.   E30 (3,0): R42 huge, enters from 3 out.
        //   T: R46 persistent big at a position two cells out, enters.   E50: R48 big, A moves it into E20.
        var e20 = M(0x845); var e30 = M(0x846);
        static PlacedObject Rot(PlacedObject r, float rx, float ry, float rz) { r.Placement!.Rotation = new P3Float(rx, ry, rz); return r; }
        static PlacedObject Scaled(PlacedObject r, float s) { r.Scale = s; return r; }
        var mE20 = Ext(e20, 2, 0);
        mE20.Temporary.Add(Ref(R(40), statBig, 9192, 100));
        mE20.Temporary.Add(Ref(R(41), statSmall, 9192, 200));
        mE20.Temporary.Add(Rot(Ref(R(43), statPole, 9500, 300), 0, MathF.PI / 2, 0));
        mE20.Temporary.Add(Rot(Ref(R(44), statPole, 9500, 400), 0, -MathF.PI / 2, 0));
        mE20.Temporary.Add(Ref(R(45), statPole, 9500, 500));
        mE20.Temporary.Add(Ref(R(47), statBig, 9192, 700));
        mE20.Temporary.Add(Ref(R(49), statBig, 9192, 900));
        mE20.Temporary.Add(Scaled(Ref(R(50), statBig, 11692, 1000), 2f));
        var mE30 = Ext(e30, 3, 0); mE30.Temporary.Add(Ref(R(42), statHuge, 12800, 100));
        mTop.Persistent.Add(Ref(R(46), statBig, 9192, 600));
        mE50.Temporary.Add(Ref(R(48), statBig, 5 * 4096 + 100, 800));
        // A second CELL record at the target's own grid (0,0) in the same worldspace.
        var mE00b = Ext(M(0x844), 0, 0); mE00b.Temporary.Add(Ref(R(28), stat, 200, 300));
        master.Worldspaces.Add(World(wKey, mTop, mE00, mE10, mE50, mE55, mE00b, mE20, mE30));
        var mI1 = Int(i1); mI1.Temporary.Add(Ref(R(4), stat, 400, 0)); FileInterior(master, mI1);
        var mI2 = Int(i2); FileInterior(master, mI2);
        var mPath = Write(master);
        using var mOv = SkyrimMod.CreateFromBinaryOverlay(mPath, Rel);

        SkyrimMod Plugin(string s) => new(new ModKey(s, ModType.Plugin), Rel);

        // ---- A: the moves ---------------------------------------------------------------------------------------
        //   R1  E00 -> E50 (outside the 3x3 of E00)                      K1, K1b
        //   R2  E10 temporary -> T persistent, still inside the 3x3      K2
        //   R3  T persistent -> E55 temporary                            K3
        //   R4  I1 -> I2                                                 K4
        //   R5  E00 -> E50 (B moves it back)                             K5
        //   R6  E00 -> E00, new position                                 C1
        //   R7  E00 -> E10 (ring)                                        C2
        //   R8  E10 -> E00                                               C3
        //   R9  E55 -> E00                                               C4
        //   R12 deleted in E00, no placement data                        K6 (known gap)
        var a = Plugin("WrA");
        {
            var top = new Cell(topK, Rel) { Flags = default }; top.Persistent.Add(Ref(R(2), stat, 4300, 150));
            var c00 = Ext(e00, 0, 0);
            c00.Temporary.Add(Ref(R(6), stat, 1120, 1100)); c00.Temporary.Add(Ref(R(8), stat, 1080, 1000));
            c00.Temporary.Add(Ref(R(9), stat, 1090, 1000)); c00.Temporary.Add(DeletedRef(R(12)));
            c00.Temporary.Add(DeletedRef(R(30)));                           // R30: deleted here, placed again far away by B
            var c10 = Ext(e10, 1, 0); c10.Temporary.Add(Ref(R(7), stat, 4400, 200)); c10.Temporary.Add(Ref(R(17), stat, 4500, 200));
            var c50 = Ext(e50, 5, 0); c50.Temporary.Add(Ref(R(1), stat, 5 * 4096 + 200, 300)); c50.Temporary.Add(Ref(R(5), stat, 5 * 4096 + 210, 300));
            c50.Temporary.Add(Ref(R(47), statBig, 5 * 4096 + 300, 700));    // E5a: out of the edge to five cells out
            var c20 = Ext(e20, 2, 0);
            c20.Temporary.Add(Ref(R(48), statBig, 9192, 800));               // E5b: from five cells out into the edge
            c20.Temporary.Add(DeletedRef(R(49)));                            // E7: deleted, no placement data
            var c55 = Ext(e55, 5, 5); c55.Temporary.Add(Ref(R(3), stat, 5 * 4096 + 300, 5 * 4096 + 300));
            a.Worldspaces.Add(World(wKey, top, c00, c10, c50, c55, c20));
            var w2t = new Cell(w2Top, Rel) { Flags = default };
            w2t.Persistent.Add(Ref(R(15), stat, 400, 400)); w2t.Persistent.Add(Ref(R(16), stat, 170, 100));
            var w2c = Ext(w2e00, 0, 0); w2c.Temporary.Add(Ref(R(14), stat, 160, 100));
            var w2c20 = Ext(M(0x864), 2, 0); w2c20.Temporary.Add(Ref(R(51), statBig, 9192, 100));   // E8: another world
            a.Worldspaces.Add(World(w2Key, w2t, w2c, w2c20));
            var ci2 = Int(i2); ci2.Temporary.Add(Ref(R(4), stat, 450, 50)); FileInterior(a, ci2);
        }
        // ---- B: R5 moves back into E00, at a third position ---------------------------------------------------------
        var b = Plugin("WrB");
        {
            var c00 = Ext(e00, 0, 0); c00.Temporary.Add(Ref(R(5), stat, 1500, 1500));
            var c55 = Ext(e55, 5, 5); c55.Temporary.Add(Ref(R(30), stat, 5 * 4096 + 500, 5 * 4096 + 500));   // K6c
            b.Worldspaces.Add(World(wKey, null, c00, c55));
        }
        // ---- X and Y: the order-permutation pair for R13 (X files it in E50, Y moves it within E00) ------------------
        var x = Plugin("WrX");
        {
            var c50 = Ext(e50, 5, 0); c50.Temporary.Add(Ref(R(13), stat, 5 * 4096 + 400, 400));
            var c10 = Ext(e10, 1, 0); c10.Temporary.Add(DeletedRef(R(29)));   // a cell copy whose ONLY content is a deletion
            x.Worldspaces.Add(World(wKey, null, c50, c10));
        }
        var y = Plugin("WrY");
        { var c00 = Ext(e00, 0, 0); c00.Temporary.Add(Ref(R(13), stat, 1800, 1800)); y.Worldspaces.Add(World(wKey, null, c00)); }

        var pa = Write(a, mOv); var pb = Write(b, mOv); var px = Write(x, mOv); var py = Write(y, mOv);

        // The ring-edge admission (lane V, 2026-10-10). Read by name, so this file compiles against the walk before it,
        // where every E case then fails as "no edge merge in this build". The interface the fix must provide:
        //   void TrackEdge(FormKey targetWorldspace, (int X, int Y) targetGrid, bool ringRefs)   -- before the walk
        //   int  MergeEdge(Func<PlacedRef, (Vec3 Min, Vec3 Max)?> localBounds)                    -- after MergePersistent
        // localBounds is the reference's box in its own frame (the base's OBND here, as Program.cs's baseObnd); MergeEdge
        // places it (scale, SpatialOverlap.RefrRotation, position) and admits it when it enters the 3x3.
        var edgeBounds = new Dictionary<FormKey, (Vec3 Min, Vec3 Max)>();
        foreach (var s in mOv.Statics)
            if (s.ObjectBounds is { } ob)
                edgeBounds[s.FormKey] = (new Vec3(ob.First.X, ob.First.Y, ob.First.Z), new Vec3(ob.Second.X, ob.Second.Y, ob.Second.Z));
        Func<PlacedRef, (Vec3 Min, Vec3 Max)?> localBounds = r => r.Base is { } bk && edgeBounds.TryGetValue(bk, out var bb) ? bb : null;
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
        var trackEdge = typeof(WinningRefWalk).GetMethod("TrackEdge", flags);
        var mergeEdge = typeof(WinningRefWalk).GetMethod("MergeEdge", flags);
        bool edgeBuilt = trackEdge is not null && mergeEdge is not null;

        Walked Walk(FormKey cell, bool interior, (int, int)? grid, params string[] order) => WalkR(cell, interior, grid, true, order);
        Walked WalkR(FormKey cell, bool interior, (int, int)? grid, bool ringRefs, params string[] order)
        {
            var w = new Walked(new(), new(), new());
            var walk = new WinningRefWalk(w.WinRef, w.Persistent, w.CellOf);
            if (edgeBuilt && !interior && grid is { } tg0) trackEdge!.Invoke(walk, new object[] { wKey, tg0, ringRefs });
            var feed = FeedFor(order, cell, interior, interior ? FormKey.Null : wKey, grid);
            for (int pi = 0; pi < order.Length; pi++)
            {
                using var mod = SkyrimMod.CreateFromBinaryOverlay(order[pi], Rel);
                foreach (var cp in CellsFor(feed, pi, mod))   // as the render's walk asks
                {
                    var (isTarget, inRing) = WinningRefWalk.Classify(cp, cell, interior, ringRefs, interior ? FormKey.Null : wKey, grid);
                    walk.Observe(cp, isTarget, inRing);
                }
            }
            if (!interior && grid is { } g) walk.MergePersistent(wKey, g, ringRefs);
            if (edgeBuilt && !interior && grid is not null) w.EdgeAdded = (int)mergeEdge!.Invoke(walk, new object[] { localBounds })!;
            // Read by name: the count and its keys belong to the fix, and this file must compile against the walk
            // before it (where the case then fails as "no taken-out keys").
            w.TakenOut = walk.GetType().GetMethod("TakenOutKeys", System.Reflection.BindingFlags.Instance
                | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)?.Invoke(walk, null) as HashSet<FormKey>;
            return w;
        }
        static string Pos(PlacedRef? r) => r is null ? "absent" : $"at {r.Position.X:0},{r.Position.Y:0}";
        static bool At(Walked w, FormKey k, float x, float y, FormKey cell) =>
            w.WinRef.TryGetValue(k, out var r) && MathF.Abs(r.Position.X - x) < 0.01f && MathF.Abs(r.Position.Y - y) < 0.01f
            && w.CellOf.TryGetValue(k, out var c) && c == cell;
        static string Where(Walked w, FormKey k) =>
            Pos(w.WinRef.GetValueOrDefault(k)) + (w.CellOf.TryGetValue(k, out var c) ? $" cell {c}" : " no cell")
            + (w.Persistent.TryGetValue(k, out var p) ? $"; persistent candidate {Pos(p.Ref)}" : "");

        bool canary = Environment.GetEnvironmentVariable("VP_WINREF_CANARY") == "1";
        Console.WriteLine("winning-refs-selftest: Mutagen-written plugins, read through PlacementExtract, walked by WinningRefWalk");

        var main = Walk(e00, false, (0, 0), mPath, pa, pb, px, py);
        Check("K1  moved by a later plugin to a cell outside the 3x3: not drawn in the old cell (R1)",
              !main.WinRef.ContainsKey(R(1)), Where(main, R(1)));
        var far = Walk(e50, false, (5, 0), mPath, pa, pb, px, py);
        Check("K1b the same ref, its new cell loaded: once, at the winner's position and cell",
              At(far, R(1), 5 * 4096 + 200, 300, e50), Where(far, R(1)));
        Check("K2  ring temporary made persistent (inside the 3x3) by a later plugin: at the winner's position (R2)",
              At(main, R(2), 4300, 150, topK), Where(main, R(2)));
        Check("K3  persistent made temporary in a far cell by a later plugin: not drawn (R3)",
              !main.WinRef.ContainsKey(R(3)) && !main.Persistent.ContainsKey(R(3)), Where(main, R(3)));
        var inner = Walk(i1, true, null, mPath, pa);
        Check("K4  interior ref moved to another interior: not drawn in the old one (R4)",
              !inner.WinRef.ContainsKey(R(4)), Where(inner, R(4)));
        Check("K5  moved out, then moved back by a third plugin: once, at the last plugin's position (R5)",
              At(main, R(5), 1500, 1500, e00), Where(main, R(5)));
        var perm = Walk(e00, false, (0, 0), mPath, pa, pb, py, px);
        Check("K7a order M,X,Y: Y wins, inside the loaded cell, at Y's position (R13)",
              At(main, R(13), 1800, 1800, e00), Where(main, R(13)));
        Check("K7b order M,Y,X: X wins, outside the 3x3, so not drawn (R13)",
              !perm.WinRef.ContainsKey(R(13)), Where(perm, R(13)));
        Check("C1  overridden in place: the later position wins (R6)",
              canary ? At(main, R(6), 120, 100, e00) : At(main, R(6), 1120, 1100, e00), Where(main, R(6)) + (canary ? " [CANARY: expectation planted wrong]" : ""));
        Check("C2  moved from the target into the ring: at the ring position (R7)", At(main, R(7), 4400, 200, e10), Where(main, R(7)));
        Check("C3  moved from the ring into the target: at the target position (R8)", At(main, R(8), 1080, 1000, e00), Where(main, R(8)));
        Check("C4  moved from a far cell into the target: at the target position (R9)", At(main, R(9), 1090, 1000, e00), Where(main, R(9)));
        Check("C5  a persistent ref inside the 3x3 merges once; one outside does not (R10, R11)",
              At(main, R(10), 300, 300, topK) && !main.WinRef.ContainsKey(R(11)), Where(main, R(10)) + " | " + Where(main, R(11)));
        Check("K8  temporary ref moved to ANOTHER worldspace's cell at the same XY: not drawn (R14)",
              !main.WinRef.ContainsKey(R(14)), Where(main, R(14)));
        Check("K9  persistent ref moved to another worldspace's persistent cell, same XY: not drawn (R15)",
              !main.WinRef.ContainsKey(R(15)), Where(main, R(15)));
        Check("K9b temporary ref made persistent in another worldspace, same XY: not drawn (R16)",
              !main.WinRef.ContainsKey(R(16)), Where(main, R(16)));
        var noRing = WalkR(e00, false, (0, 0), false, mPath, pa, pb, px, py);
        Check("K10 ringRefs off: moved from the target into a neighbour cell, not drawn (R17)",
              !noRing.WinRef.ContainsKey(R(17)), Where(noRing, R(17)));
        Check("C6  ringRefs off: target overrides still admitted, at the later position (R6, R8 control)",
              At(noRing, R(6), 1120, 1100, e00) && At(noRing, R(8), 1080, 1000, e00),
              Where(noRing, R(6)) + " | " + Where(noRing, R(8)));
        // R30: placed in E00 by the master, deleted by A, placed again outside the 3x3 by B -- its last sighting is a
        // move out of the loaded cells, so it counts (K6c); a deletion in between does not hide the move.
        var expectOut = new HashSet<FormKey> { R(1), R(14), R(16), R(30) };
        Check("K11 the taken-out count names exactly the refs moved out of the loaded cells (R1, R14, R16, R30)",
              main.TakenOut is { } to && to.SetEquals(expectOut),
              main.TakenOut is null ? "no taken-out keys" : "[" + string.Join(", ", main.TakenOut.Select(k => k.ToString()).OrderBy(x => x)) + "]");
        // The merge box's edge convention: low edge inside, high edge outside, on both axes, ring on and off.
        Check("C7  merge box, ring on: the low X and Y edges are inside, the high edges outside (R22-R27)",
              At(main, R(22), -4096, 100, topK) && !main.WinRef.ContainsKey(R(23)) && At(main, R(24), 100, -4096, topK)
              && !main.WinRef.ContainsKey(R(25)) && At(main, R(26), 0, 50, topK) && At(main, R(27), 4096, 50, topK),
              string.Join(" | ", new[] { 22, 23, 24, 25, 26, 27 }.Select(n => $"R{n} " + Where(main, R(n)))));
        Check("C7b merge box, ring off: [0,4096) (R22, R24, R26, R27)",
              !noRing.WinRef.ContainsKey(R(22)) && !noRing.WinRef.ContainsKey(R(24))
              && At(noRing, R(26), 0, 50, topK) && !noRing.WinRef.ContainsKey(R(27)),
              string.Join(" | ", new[] { 22, 24, 26, 27 }.Select(n => $"R{n} " + Where(noRing, R(n)))));
        // A persistent ref under an ordinary exterior cell is not a ring admission; it merges by position.
        Check("C8  persistent ref under an ordinary ring cell: merged by position, in its own cell (R20)",
              At(main, R(20), 4250, 120, e10) && !noRing.WinRef.ContainsKey(R(20)),
              Where(main, R(20)) + " | ring off: " + Where(noRing, R(20)));
        // Pins current behaviour, not a verified engine rule: the ring is chosen by grid, so another CELL record at the
        // target's own grid is loaded as a ring cell.
        Check("C9  a second CELL at the target's grid is loaded like a ring cell (R28; pins current behaviour)",
              At(main, R(28), 200, 300, M(0x844)) && !noRing.WinRef.ContainsKey(R(28)),
              Where(main, R(28)) + " | ring off: " + Where(noRing, R(28)));
        // K6: a later plugin deletes R12 with a record that carries no placement data. The game does not load a deleted
        // reference, so the earlier version must not be drawn, in any walk; and a deletion is not a move, so it is not in
        // the taken-out set either.
        Check("K6b deleted in a cell copy whose only content is the deletion: not drawn (R29, ring cell E10)",
              !main.WinRef.ContainsKey(R(29)) && !perm.WinRef.ContainsKey(R(29)) && !main.CellOf.ContainsKey(R(29))
              && (main.TakenOut is null || !main.TakenOut.Contains(R(29))),
              Where(main, R(29)));
        Check("K6  deleted by a later plugin with no placement data: not drawn, not a merge candidate, not 'moved' (R12)",
              !main.WinRef.ContainsKey(R(12)) && !main.Persistent.ContainsKey(R(12)) && !main.CellOf.ContainsKey(R(12))
              && !noRing.WinRef.ContainsKey(R(12)) && !perm.WinRef.ContainsKey(R(12))
              && (main.TakenOut is null || !main.TakenOut.Contains(R(12))),
              Where(main, R(12)) + (main.TakenOut?.Contains(R(12)) == true ? "; IN the taken-out set" : ""));

        // ---- THE RING EDGE (lane V): a reference the game loads two cells out whose bounds enter the 3x3 is drawn ----
        // The admissions (E1 E3a E4 E5b E9 E10) need the edge merge and fail without it; the exclusions (E1b E2 E3b E5a
        // E6 E7 E8) hold on a build without it and guard the merge against admitting too much.
        string Edge(string d) => edgeBuilt ? d : "no edge merge in this build (TrackEdge/MergeEdge absent); " + d;
        Check("E1  two cells out, bounds enter the 3x3: admitted at its position, in its cell (R40)",
              edgeBuilt && At(main, R(40), 9192, 100, e20), Edge(Where(main, R(40))));
        Check("E1b two cells out, bounds do not enter: not admitted (R41)",
              !main.WinRef.ContainsKey(R(41)), Edge(Where(main, R(41))));
        Check("E2  three cells out, bounds enter: not admitted, beyond the loaded grid (R42)",
              !main.WinRef.ContainsKey(R(42)), Edge(Where(main, R(42))));
        Check("E3a rotated about Y toward the ring (+90 deg): enters by the engine's rotation, admitted (R43)",
              edgeBuilt && At(main, R(43), 9500, 300, e20), Edge(Where(main, R(43))));
        Check("E3b the same pole rotated away (-90 deg), and upright: not admitted (R44, R45)",
              !main.WinRef.ContainsKey(R(44)) && !main.WinRef.ContainsKey(R(45)),
              Edge(Where(main, R(44)) + " | " + Where(main, R(45))));
        Check("E4  persistent, positioned two cells out, bounds enter: admitted in the persistent cell (R46)",
              edgeBuilt && At(main, R(46), 9192, 600, topK), Edge(Where(main, R(46))));
        Check("E5a moved by a later plugin from the edge to five cells out: not admitted (R47)",
              !main.WinRef.ContainsKey(R(47)), Edge(Where(main, R(47))));
        Check("E5b moved by a later plugin into the edge: admitted at the later position and cell (R48)",
              edgeBuilt && At(main, R(48), 9192, 800, e20), Edge(Where(main, R(48))));
        Check("E6  ringRefs off: nothing admitted from the edge (R40)",
              !noRing.WinRef.ContainsKey(R(40)), Edge(Where(noRing, R(40))));
        Check("E7  deleted by a later plugin with no placement data: not admitted (R49)",
              !main.WinRef.ContainsKey(R(49)) && !main.CellOf.ContainsKey(R(49)), Edge(Where(main, R(49))));
        Check("E8  same grid two cells out in another worldspace: not admitted (R51)",
              !main.WinRef.ContainsKey(R(51)), Edge(Where(main, R(51))));
        Check("E9  scale counts: enters only at its scale of 2, admitted (R50)",
              edgeBuilt && At(main, R(50), 11692, 1000, e20), Edge(Where(main, R(50))));
        Check("E10 the merge's count names exactly the admitted edge references (R40 R43 R46 R48 R50 = 5)",
              edgeBuilt && main.EdgeAdded == 5, Edge($"count {main.EdgeAdded?.ToString() ?? "none"}"));

        LargeCases(root, Write);
    }

    // ---- LARGE REFERENCES (lane H1, 2026-10-11): rings 3-5 by the worldspace's large-reference lists ------------------
    // The game 3D-loads large references out to (uLargeRefLODGridSize - 1) / 2 = 5 cells (lane G, in game). A reference
    // anchored 3-5 cells out joins the scene when its worldspace's selected list names it and its placed box enters the
    // 3x3. The list is the union of every plugin's RNAM list for a root worldspace; a child worldspace (one with a
    // Parent) takes its own lists' union or none, by a switch. Own fixture and own worldspaces, so every E case and its
    // count are untouched. Read by name, so this file compiles against the walk before the fix, where every admission
    // fails as "no large merge in this build". The interface the fix must provide:
    //   const int LargeRadius                                                        -- 5
    //   void ObserveLarge(ISkyrimModGetter mod)                -- per plugin, in load order, after TrackEdge, before its cells
    //   int  MergeLarge(Func<PlacedRef, (Vec3 Min, Vec3 Max)?> localBounds, bool childUnion)   -- after MergeEdge
    //   IReadOnlyList<FormKey> LargeAdmittedKeys
    //   object LargeSnapshot() / void RestoreLarge(object snapshot)                 -- the retained walk
    // localBounds is the render's EdgeLocalBounds shape: an XPRM primitive's box is +-Bounds/2, else the base's OBND.
    sealed record LargeRaw(Dictionary<FormKey, PlacedRef> WinRef, Dictionary<FormKey, (FormKey Ws, PlacedRef Ref)> Persistent,
                           Dictionary<FormKey, FormKey> CellOf, object? Edge, object? Large);

    static void LargeCases(string root, Func<SkyrimMod, ISkyrimModGetter[], string> write)
    {
        var lKey = new ModKey("WrLMaster", ModType.Master);
        FormKey L(uint id) => new(lKey, id);
        FormKey Q(int n) => L((uint)(0xA00 + n));
        var huge = L(0x801); var giant = L(0x802); var colossal = L(0x803); var small = L(0x804); var planeBase = L(0x805);
        var wl = L(0x830); var wlTop = L(0x831); var wc = L(0x870); var wcTop = L(0x871); var wl2 = L(0x880);
        var l00 = L(0x840); var l30 = L(0x841); var l40 = L(0x842); var l50 = L(0x843); var l60 = L(0x844); var l70 = L(0x845);
        var c00 = L(0x872); var c30 = L(0x873); var w2c30 = L(0x881);
        static ObjectBounds Ob(short hx) => new() { First = new P3Int16((short)-hx, -100, 0), Second = new P3Int16(hx, 100, 500) };
        static Cell Ext(FormKey key, int x, int y) => new(key, Rel) { Flags = default, Grid = new CellGrid { Point = new P2Int(x, y) } };
        static PlacedObject Ref(FormKey key, FormKey baseKey, float x, float y)
        {
            var r = new PlacedObject(key, Rel) { Placement = new Placement { Position = new P3Float(x, y, 0), Rotation = new P3Float(0, 0, 0) } };
            r.Base.SetTo(baseKey);
            return r;
        }
        static Worldspace World(FormKey wk, Cell? top, params Cell[] exteriors)
        {
            var ws = new Worldspace(wk, Rel);
            if (top is not null) ws.TopCell = top;
            if (exteriors.Length > 0)
            {
                var blk = new WorldspaceBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellBlock };
                var sub = new WorldspaceSubBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellSubBlock };
                foreach (var c in exteriors) sub.Items.Add(c);
                blk.Items.Add(sub); ws.SubCells.Add(blk);
            }
            return ws;
        }
        // One RNAM row per reference, filed at the reference's own grid (the engine's own layout: the census found the
        // entry cell equal to the holding cell for all but 5-6 of 34,464 vanilla entries).
        static void List(Worldspace ws, params (FormKey Ref, short X, short Y)[] entries)
        {
            foreach (var (rk, x, y) in entries)
            {
                var row = new WorldspaceGridReference { GridPosition = new P2Int16(x, y) };
                var e = new WorldspaceReference { Position = new P2Int16(x, y) };
                e.Reference.SetTo(rk);
                row.References.Add(e);
                ws.LargeReferences.Add(row);
            }
        }
        const float C3 = 3 * 4096 + 100, C4 = 4 * 4096 + 100, C5 = 5 * 4096 + 100, C6 = 6 * 4096 + 100, C7 = 7 * 4096 + 100;

        // ---- THE LARGE MASTER: worldspace WL (root), its child WC (Parent WL), and WL2 (another root) ----------------
        //   WL target L00 (0,0); the 3x3 spans [-4096, 8192). Boxes: huge +-6000, giant +-14000, colossal +-20000, small +-10.
        //   L30 (3,0): Q1 huge listed; Q4 huge unlisted; Q6 huge listed only by A; Q7 huge listed, A moves it to L70;
        //              Q8 huge listed, A deletes it; Q9 huge listed only in WL2's list; Q12 an XPRM box +-6000 listed.
        //   L40 (4,0): Q5 small listed.   L50 (5,0): Q2 giant listed.   L60 (6,0): Q3 colossal listed.
        //   WL persistent cell: Q13 giant positioned at (4,0), listed.
        //   WC C30 (3,0): Q10 huge listed by WC; Q11 huge listed only by WL.
        var lm = new SkyrimMod(lKey, Rel);
        lm.Statics.Add(new Static(huge, Rel) { EditorID = "WrLHuge", Model = new Model { File = "Meshes\\wr\\lhuge.nif" }, ObjectBounds = Ob(6000) });
        lm.Statics.Add(new Static(giant, Rel) { EditorID = "WrLGiant", Model = new Model { File = "Meshes\\wr\\lgiant.nif" }, ObjectBounds = Ob(14000) });
        lm.Statics.Add(new Static(colossal, Rel) { EditorID = "WrLColossal", Model = new Model { File = "Meshes\\wr\\lcolossal.nif" }, ObjectBounds = Ob(20000) });
        lm.Statics.Add(new Static(small, Rel) { EditorID = "WrLSmall", Model = new Model { File = "Meshes\\wr\\lsmall.nif" },
                                                ObjectBounds = new() { First = new P3Int16(-10, -10, 0), Second = new P3Int16(10, 10, 20) } });
        lm.Statics.Add(new Static(planeBase, Rel) { EditorID = "WrLPlaneBase" });
        var mTopL = new Cell(wlTop, Rel) { Flags = default };
        mTopL.Persistent.Add(Ref(Q(13), giant, C4, 1100));
        var m00 = Ext(l00, 0, 0); m00.Temporary.Add(Ref(Q(20), huge, 100, 100));
        var m30 = Ext(l30, 3, 0);
        foreach (var (n, y) in new[] { (1, 100f), (4, 400f), (6, 600f), (7, 700f), (8, 800f), (9, 900f) }) m30.Temporary.Add(Ref(Q(n), huge, C3, y));
        var prim = Ref(Q(12), planeBase, C3, 1000);
        prim.Primitive = new PlacedPrimitive { Bounds = new P3Float(12000, 200, 1000), Type = PlacedPrimitive.TypeEnum.Box };
        m30.Temporary.Add(prim);
        var m40 = Ext(l40, 4, 0); m40.Temporary.Add(Ref(Q(5), small, C4, 500));
        var m50 = Ext(l50, 5, 0); m50.Temporary.Add(Ref(Q(2), giant, C5, 200));
        var m60 = Ext(l60, 6, 0); m60.Temporary.Add(Ref(Q(3), colossal, C6, 300));
        var m70 = Ext(l70, 7, 0);
        var wlM = World(wl, mTopL, m00, m30, m40, m50, m60, m70);
        List(wlM, (Q(1), 3, 0), (Q(2), 5, 0), (Q(3), 6, 0), (Q(5), 4, 0), (Q(7), 3, 0), (Q(8), 3, 0), (Q(12), 3, 0), (Q(13), 4, 0),
             (Q(11), 3, 0));
        lm.Worldspaces.Add(wlM);
        var mc00 = Ext(c00, 0, 0); mc00.Temporary.Add(Ref(Q(21), huge, 100, 100));
        var mc30 = Ext(c30, 3, 0); mc30.Temporary.Add(Ref(Q(10), huge, C3, 100)); mc30.Temporary.Add(Ref(Q(11), huge, C3, 200));
        var wcM = World(wc, new Cell(wcTop, Rel) { Flags = default }, mc00, mc30);
        wcM.Parent = new WorldspaceParent { Flags = WorldspaceParent.Flag.UseLodData };
        wcM.Parent.Worldspace.SetTo(wl);
        List(wcM, (Q(10), 3, 0));
        lm.Worldspaces.Add(wcM);
        var w2M = World(wl2, null, Ext(w2c30, 3, 0));
        List(w2M, (Q(9), 3, 0));
        lm.Worldspaces.Add(w2M);
        var lmPath = write(lm, Array.Empty<ISkyrimModGetter>());
        using var lmOv = SkyrimMod.CreateFromBinaryOverlay(lmPath, Rel);

        // ---- LA: Q6 listed by A's override of WL (and the master's entries repeated, as the CK writes a whole list);
        //      Q7 moved to L70; Q8 deleted.   LB: an override of WL that carries no list (the winning record lists nothing).
        var la = new SkyrimMod(new ModKey("WrLA", ModType.Plugin), Rel);
        {
            var c30a = Ext(l30, 3, 0); c30a.Temporary.Add(new PlacedObject(Q(8), Rel) { IsDeleted = true });
            var c70a = Ext(l70, 7, 0); c70a.Temporary.Add(Ref(Q(7), huge, C7, 700));
            var wa = World(wl, null, c30a, c70a);
            List(wa, (Q(1), 3, 0), (Q(6), 3, 0));
            la.Worldspaces.Add(wa);
        }
        var lb = new SkyrimMod(new ModKey("WrLB", ModType.Plugin), Rel);
        lb.Worldspaces.Add(World(wl, null));
        var laPath = write(la, new ISkyrimModGetter[] { lmOv });
        var lbPath = write(lb, new ISkyrimModGetter[] { lmOv });

        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
        var t = typeof(WinningRefWalk);
        var trackEdge = t.GetMethod("TrackEdge", flags);
        var mergeEdge = t.GetMethod("MergeEdge", flags);
        var observeLarge = t.GetMethod("ObserveLarge", flags);
        var mergeLarge = t.GetMethod("MergeLarge", flags);
        var largeKeys = t.GetProperty("LargeAdmittedKeys", flags);
        var largeSnap = t.GetMethod("LargeSnapshot", flags);
        var largeRestore = t.GetMethod("RestoreLarge", flags);
        var edgeSnap = t.GetMethod("EdgeSnapshot", flags);
        var edgeRestore = t.GetMethod("RestoreEdge", flags);
        var radiusField = t.GetField("LargeRadius", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
        bool built = trackEdge is not null && mergeEdge is not null && observeLarge is not null && mergeLarge is not null && largeKeys is not null;
        string B(string d) => built ? d : "no large merge in this build (ObserveLarge/MergeLarge absent); " + d;

        var boxes = new Dictionary<FormKey, (Vec3 Min, Vec3 Max)>();
        foreach (var s in lmOv.Statics)
            if (s.ObjectBounds is { } ob)
                boxes[s.FormKey] = (new Vec3(ob.First.X, ob.First.Y, ob.First.Z), new Vec3(ob.Second.X, ob.Second.Y, ob.Second.Z));
        Func<PlacedRef, (Vec3 Min, Vec3 Max)?> localBounds = r =>
            r.Primitive is { } pr ? (new Vec3(-pr.Bounds.X / 2f, -pr.Bounds.Y / 2f, -pr.Bounds.Z / 2f), new Vec3(pr.Bounds.X / 2f, pr.Bounds.Y / 2f, pr.Bounds.Z / 2f))
            : r.Base is { } bk && boxes.TryGetValue(bk, out var bb) ? bb : null;

        // One walk as the render runs it. snapshot: also return the raw state and both snapshots for a retained replay.
        (Walked W, int? Added, HashSet<FormKey> Keys, LargeRaw? Snap) WalkL(FormKey ws, FormKey cell, (int, int) grid, bool childUnion,
                                                                          params string[] order)
        {
            var w = new Walked(new(), new(), new());
            var walk = new WinningRefWalk(w.WinRef, w.Persistent, w.CellOf);
            if (built) trackEdge!.Invoke(walk, new object[] { ws, grid, true });
            var feed = FeedFor(order, cell, false, ws, grid);
            for (int pi = 0; pi < order.Length; pi++)
            {
                using var mod = SkyrimMod.CreateFromBinaryOverlay(order[pi], Rel);
                if (built) observeLarge!.Invoke(walk, new object[] { mod });
                foreach (var cp in CellsFor(feed, pi, mod))
                {
                    var (isTarget, inRing) = WinningRefWalk.Classify(cp, cell, false, true, ws, grid);
                    walk.Observe(cp, isTarget, inRing);
                }
            }
            if (!built) return (w, null, new(), null);
            var raw = new LargeRaw(new(w.WinRef), new(w.Persistent), new(w.CellOf), edgeSnap?.Invoke(walk, null), largeSnap?.Invoke(walk, null));
            walk.MergePersistent(ws, grid, true);
            mergeEdge!.Invoke(walk, new object[] { localBounds });
            int added = (int)mergeLarge!.Invoke(walk, new object[] { localBounds, childUnion })!;
            var keys = ((IEnumerable<FormKey>)largeKeys!.GetValue(walk)!).ToHashSet();
            return (w, added, keys, raw);
        }
        static string Pos(PlacedRef? r) => r is null ? "absent" : $"at {r.Position.X:0},{r.Position.Y:0}";
        static bool In(Walked w, FormKey k, float x, float y, FormKey cell) =>
            w.WinRef.TryGetValue(k, out var r) && MathF.Abs(r.Position.X - x) < 0.01f && MathF.Abs(r.Position.Y - y) < 0.01f
            && w.CellOf.TryGetValue(k, out var c) && c == cell;
        static string At(Walked w, FormKey k) => Pos(w.WinRef.GetValueOrDefault(k)) + (w.CellOf.TryGetValue(k, out var c) ? $" cell {c}" : " no cell");

        Console.WriteLine("winning-refs-selftest: large references (rings 3-5, by the worldspace's large-reference lists)");
        var main = WalkL(wl, l00, (0, 0), true, lmPath, laPath, lbPath);
        var mw = main.W;
        Check("L1  listed, three cells out, box enters the 3x3: admitted at its position, in its cell (Q1)",
              built && In(mw, Q(1), C3, 100, l30), B(At(mw, Q(1))));
        Check("L1b listed, persistent, positioned four cells out, box enters: admitted in the persistent cell (Q13)",
              built && In(mw, Q(13), C4, 1100, wlTop), B(At(mw, Q(13))));
        Check("L2  listed, five cells out, box enters: admitted (Q2)", built && In(mw, Q(2), C5, 200, l50), B(At(mw, Q(2))));
        Check("L3  listed, six cells out, box enters: not admitted, beyond the large-reference grid (Q3)",
              !mw.WinRef.ContainsKey(Q(3)), B(At(mw, Q(3))));
        Check("L4  NOT listed, three cells out, box enters: not admitted (Q4)", !mw.WinRef.ContainsKey(Q(4)), B(At(mw, Q(4))));
        Check("L5  listed, four cells out, box does not enter: not admitted (Q5)", !mw.WinRef.ContainsKey(Q(5)), B(At(mw, Q(5))));
        Check("L6  listed only by a LATER plugin's list (union), placed by the master: admitted (Q6)",
              built && In(mw, Q(6), C3, 600, l30), B(At(mw, Q(6))));
        Check("L7a listed, a later plugin moves it seven cells out: not admitted (Q7)", !mw.WinRef.ContainsKey(Q(7)), B(At(mw, Q(7))));
        Check("L7b listed, a later plugin deletes it with no placement data: not admitted (Q8)",
              !mw.WinRef.ContainsKey(Q(8)) && !mw.CellOf.ContainsKey(Q(8)), B(At(mw, Q(8))));
        Check("L8  listed only in ANOTHER worldspace's list: not admitted (Q9)", !mw.WinRef.ContainsKey(Q(9)), B(At(mw, Q(9))));
        Check("L11 a listed XPRM primitive three cells out, its box +-Bounds/2 enters: admitted (Q12)",
              built && In(mw, Q(12), C3, 1000, l30), B(At(mw, Q(12))));
        var want = new HashSet<FormKey> { Q(1), Q(2), Q(6), Q(12), Q(13) };
        Check("L12 the large merge names exactly the admitted references (Q1 Q2 Q6 Q12 Q13 = 5); LargeRadius is 5",
              built && main.Added == 5 && main.Keys.SetEquals(want) && radiusField?.GetRawConstantValue() is int rr && rr == 5,
              B($"count {main.Added?.ToString() ?? "none"}; keys [{string.Join(", ", main.Keys.Select(k => k.ToString()).OrderBy(x => x))}]; "
                + $"LargeRadius {radiusField?.GetRawConstantValue()?.ToString() ?? "absent"}"));
        // L9: the retained walk (CellWalkFacts) replays a chunk's later shots from the raw walk and the snapshots.
        bool replayOk = false; string replay = "no snapshot";
        if (built && main.Snap is { Edge: { } es, Large: { } ls } snap && largeRestore is not null && edgeRestore is not null)
        {
            var w2 = new Walked(new(snap.WinRef), new(snap.Persistent), new(snap.CellOf));
            var walk2 = new WinningRefWalk(w2.WinRef, w2.Persistent, w2.CellOf);
            trackEdge!.Invoke(walk2, new object[] { wl, (0, 0), true });
            edgeRestore.Invoke(walk2, new[] { es });
            largeRestore.Invoke(walk2, new[] { ls });
            walk2.MergePersistent(wl, (0, 0), true);
            mergeEdge!.Invoke(walk2, new object[] { localBounds });
            int n2 = (int)mergeLarge!.Invoke(walk2, new object[] { localBounds, true })!;
            var k2 = ((IEnumerable<FormKey>)largeKeys!.GetValue(walk2)!).ToHashSet();
            replayOk = n2 == main.Added && k2.SetEquals(main.Keys) && k2.Count > 0;
            replay = $"replayed {n2} [{string.Join(", ", k2.Select(k => k.ToString()).OrderBy(x => x))}]";
        }
        Check("L9  a retained second shot (raw walk + snapshots) admits the same large set as the first", built && replayOk, B(replay));
        var child = WalkL(wc, c00, (0, 0), true, lmPath, laPath, lbPath);
        var childNone = WalkL(wc, c00, (0, 0), false, lmPath, laPath, lbPath);
        Check("L10a child worldspace, switch union: its own listed reference is admitted (Q10)",
              built && In(child.W, Q(10), C3, 100, c30), B(At(child.W, Q(10))));
        Check("L10b child worldspace, switch none: nothing large is admitted (Q10)",
              !childNone.W.WinRef.ContainsKey(Q(10)) && (!built || childNone.Added == 0), B(At(childNone.W, Q(10)) + $"; count {childNone.Added?.ToString() ?? "none"}"));
        Check("L10c child worldspace: a reference listed only by the PARENT's list is not admitted (Q11)",
              !child.W.WinRef.ContainsKey(Q(11)), B(At(child.W, Q(11))));
    }
}
