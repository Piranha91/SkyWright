using HarnessShared;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using SkyWright.Engine;
using SkCell = Mutagen.Bethesda.Skyrim.Cell;
using SkDoor = Mutagen.Bethesda.Skyrim.Door;

// doorprobe --self-test: the known answers KD01-KD27 of Gate A §6 that need no floor and no objects (the body and ground
// cases KD06, KD06b, KD24 and KD26 belong to the body and ground unit), with the review's additions (KD10b, KD11b, KDP), on a
// synthetic order written with Mutagen (no game data). Every expectation is written by hand below, before the rule; the
// thresholds are read from LoadDoorRule (named placeholders until the game sets them, Gate A review ruling 13), so the cases
// stay exact when the numbers change.
//
// Plugins: SdMaster.esm (a door base, a marker; per case n an interior hall SdHall{n} and room SdRoom{n}, each with a flat
// 1024 x 1024 u navmesh at z 0 centred on the origin; a worldspace SdWorld whose exterior cells (gx, gy) carry a flat
// navmesh over the whole 4096 u cell at z 0); SdA.esp [SdMaster] places the doors; SdB.esp [SdMaster] is the other mod;
// SdC.esp [SdMaster, SdA] is a patch. Unless a case says otherwise SdA places DA1 in SdHall{n} at (0, -400, 0) leading to
// DA2 with its arrival at (0, 0, 0) in SdRoom{n}, and DA2 in SdRoom{n} at (0, -400, 0) leading back to DA1, its arrival at
// (0, 0, 0) in SdHall{n}. The order is SdMaster, SdA, SdB, SdC.
static class DoorSelfTest
{
    const SkyrimRelease Rel = SkyrimRelease.SkyrimSE;
    static readonly ModKey M = new("SdMaster", ModType.Master), A = new("SdA", ModType.Plugin), B = new("SdB", ModType.Plugin), C = new("SdC", ModType.Plugin), Dm = new("SdD", ModType.Plugin);
    static readonly ModKey GS = new("Skyrim", ModType.Master), GD = new("Dawnguard", ModType.Master), GB = new("Dragonborn", ModType.Master), G3 = new("SdB3", ModType.Plugin);
    static FormKey K(ModKey m, uint id) => new(m, id);
    static readonly FormKey DoorBase = K(M, 0x800), MarkerBase = K(M, 0x801), World = K(M, 0x802);
    static FormKey HallKey(ModKey m, int n) => K(m, 0x900u + 2u * (uint)n);
    static FormKey RoomKey(ModKey m, int n) => K(m, 0x901u + 2u * (uint)n);
    static FormKey NavKey(FormKey cell) => new(cell.ModKey, 0x4000u + cell.ID);
    static FormKey ExtKey(int gx, int gy) => K(M, 0xE00u + (uint)(gx * 16 + gy));

    const double Size = 4096;
    static double H => LoadDoorRule.ProvisionalAcross;
    static double Up => LoadDoorRule.ProvisionalAbove;
    static double Dn => LoadDoorRule.ProvisionalBelow;
    static double T => LoadDoorRule.ProvisionalBand;

    sealed class Build
    {
        public readonly SkyrimMod Mod;
        public readonly Dictionary<FormKey, SkCell> Cells = new();
        public readonly Dictionary<(int, int), SkCell> Ext = new();
        uint _next = 0xA00;
        public Build(ModKey k) => Mod = new SkyrimMod(k, Rel);
        public FormKey New() => new(Mod.ModKey, _next++);
        public SkCell Interior(FormKey key, string edid) => Cells.TryGetValue(key, out var c) ? c : Cells[key] = new SkCell(key, Rel) { EditorID = edid, Flags = SkCell.Flag.IsInteriorCell };
        public SkCell Exterior(int gx, int gy) => Ext.TryGetValue((gx, gy), out var c) ? c
            : Ext[(gx, gy)] = new SkCell(ExtKey(gx, gy), Rel) { EditorID = $"SdOut{gx}{gy}", Grid = new CellGrid { Point = new P2Int(gx, gy) } };
        public void File()
        {
            foreach (var c in Cells.Values)
            {
                uint id = c.FormKey.ID; int blockN = (int)(id % 10), subN = (int)((id / 10) % 10);
                var block = Mod.Cells.Records.FirstOrDefault(b => b.BlockNumber == blockN);
                if (block is null) { block = new CellBlock { BlockNumber = blockN, GroupType = GroupTypeEnum.InteriorCellBlock }; Mod.Cells.Records.Add(block); }
                var sub = block.SubBlocks.FirstOrDefault(s => s.BlockNumber == subN);
                if (sub is null) { sub = new CellSubBlock { BlockNumber = subN, GroupType = GroupTypeEnum.InteriorCellSubBlock }; block.SubBlocks.Add(sub); }
                sub.Cells.Add(c);
            }
            if (Ext.Count > 0)
            {
                var ws = new Worldspace(World, Rel) { EditorID = "SdWorld" };
                var blk = new WorldspaceBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellBlock };
                var sbk = new WorldspaceSubBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellSubBlock };
                foreach (var c in Ext.Values) sbk.Items.Add(c);
                blk.Items.Add(sbk); ws.SubCells.Add(blk); Mod.Worldspaces.Add(ws);
            }
        }
    }

    /// <summary>A flat navmesh square: <paramref name="size"/> u on a side centred on (cx, cy), at z, 8 x 8 squares of two
    /// triangles; triangles whose centroid <paramref name="deleted"/> picks are flagged Deleted.</summary>
    static NavigationMesh Floor(FormKey key, FormKey cell, double cx, double cy, double size, double z, Func<float, float, bool>? deleted = null)
    {
        float h = (float)(size / 2), x0 = (float)cx - h, y0 = (float)cy - h, step = (float)(size / 8);
        var d = new NavigationMeshData
        {
            NavmeshVersion = 12, CrcHash = 0xA5E9A03C, Parent = new CellNavmeshParent { Parent = new FormLink<ICellGetter>(cell) },
            Min = new P3Float(x0, y0, (float)z), Max = new P3Float(x0 + (float)size, y0 + (float)size, (float)z),
        };
        for (int j = 0; j <= 8; j++) for (int i = 0; i <= 8; i++) d.Vertices.Add(new P3Float(x0 + step * i, y0 + step * j, (float)z));
        for (int j = 0; j < 8; j++)
            for (int i = 0; i < 8; i++)
            {
                short v0 = (short)(j * 9 + i), v1 = (short)(v0 + 1), v2 = (short)(v0 + 9), v3 = (short)(v0 + 10);
                foreach (var (a, b, c) in new[] { (v0, v1, v3), (v0, v3, v2) })
                {
                    var t = new NavmeshTriangle { Vertices = new P3Int16(a, b, c), EdgeLink_0_1 = -1, EdgeLink_1_2 = -1, EdgeLink_2_0 = -1 };
                    float ccx = (d.Vertices[a].X + d.Vertices[b].X + d.Vertices[c].X) / 3, ccy = (d.Vertices[a].Y + d.Vertices[b].Y + d.Vertices[c].Y) / 3;
                    if (deleted is not null && deleted(ccx, ccy)) t.Flags |= NavmeshTriangle.Flag.Deleted;
                    d.Triangles.Add(t);
                }
            }
        return new NavigationMesh(key, Rel) { Data = d };
    }

    static PlacedObject Door(FormKey key, double x, double y, double z, FormKey? to, (double X, double Y, double Z)? arrival)
    {
        var r = new PlacedObject(key, Rel) { Placement = new Placement { Position = new P3Float((float)x, (float)y, (float)z), Rotation = new P3Float(0, 0, 0) } };
        r.Base.SetTo(DoorBase);
        if (arrival is { } at)
        {
            var td = new TeleportDestination { Position = new P3Float((float)at.X, (float)at.Y, (float)at.Z), Rotation = new P3Float(0, 0, 0) };
            if (to is { } t) td.Door.SetTo(t);
            r.TeleportDestination = td;
        }
        return r;
    }

    sealed record Expect(string Id, string What, FormKey Door, string Claim, DoorState State, string? ReasonHas = null, Func<DoorRow, string?>? Extra = null);

    /// <summary><paramref name="emitsOut"/>: also write KD22's three emits (baseline.json: the order without SdA; arm.json: the full
    /// order with --base the baseline; reverse.json: the order without SdA with --base the arm) and the wording fixture
    /// (kd-full.json: the full order's emit) there, for runcontrol's self-test and the workbench's DoorWords test.</summary>
    public static int Run(string? emitsOut = null)
    {
        string dir = Path.Combine(Path.GetTempPath(), "doorprobe-selftest-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try { return RunIn(dir, emitsOut); }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    static ConfigurationIdentity Identity(IReadOnlyList<string> paths) => ConfigurationIdentity.Compute("synthetic:doorprobe-selftest",
        paths.Select(p => new ConfigPlugin(Path.GetFileName(p), p, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(p))).ToLowerInvariant(),
                                           new FileInfo(p).Length, "data", p.EndsWith(".esm", StringComparison.OrdinalIgnoreCase), false, Array.Empty<string>())).ToList(),
        new[] { new ConfigProvider("Data", "data") }, Array.Empty<ConfigOverlay>(), "load-time", "baseline");

    static int RunIn(string dir, string? emitsOut)
    {
        var m = new Build(M); var a = new Build(A); var b = new Build(B); var c = new Build(C); var dd = new Build(Dm);
        m.Mod.Doors.Add(new SkDoor(DoorBase, Rel) { EditorID = "SdDoor" });
        m.Mod.Statics.Add(new Static(MarkerBase, Rel) { EditorID = "SdEnableMarker" });
        // SdC is a patch of SdA: it places one of SdA's statics, so SdA stays among its masters (Mutagen keeps only the masters
        // a plugin's records name)
        var aThing = K(A, 0x900); a.Mod.Statics.Add(new Static(aThing, Rel) { EditorID = "SdAThing" });
        var cHold = c.Interior(K(C, 0x9FF), "SdCStore"); var cRef = new PlacedObject(c.New(), Rel) { Placement = new Placement { Position = new P3Float(0, 0, 0), Rotation = new P3Float(0, 0, 0) } };
        cRef.Base.SetTo(aThing); cHold.Temporary.Add(cRef);

        SkCell Hall(Build pb, int n) => pb.Interior(HallKey(M, n), $"SdHall{n:00}");
        SkCell Room(Build pb, int n) => pb.Interior(RoomKey(M, n), $"SdRoom{n:00}");
        // a case's two rooms in the master, each with its floor
        void Rooms(int n)
        {
            Hall(m, n).NavigationMeshes.Add(Floor(NavKey(HallKey(M, n)), HallKey(M, n), 0, 0, 1024, 0));
            Room(m, n).NavigationMeshes.Add(Floor(NavKey(RoomKey(M, n)), RoomKey(M, n), 0, 0, 1024, 0));
        }
        // SdA's door pair in case n; DA1's arrival given (default the room's origin)
        (FormKey D1, FormKey D2) Pair(int n, double ax = 0, double ay = 0, double az = 0)
        {
            Rooms(n);
            var d1 = a.New(); var d2 = a.New();
            Hall(a, n).Temporary.Add(Door(d1, 0, -400, 0, d2, (ax, ay, az)));
            Room(a, n).Temporary.Add(Door(d2, 0, -400, 0, d1, (0, 0, 0)));
            return (d1, d2);
        }
        // the room's navmesh as another plugin leaves it
        void RoomFloor(Build pb, int n, double cx, double cy, double z, Func<float, float, bool>? del = null) =>
            Room(pb, n).NavigationMeshes.Add(Floor(NavKey(RoomKey(M, n)), RoomKey(M, n), cx, cy, 1024, z, del));
        // the shift that puts the floor's near edge d u across from the room's origin
        double Across(double d) => d + 512;

        var ex = new List<Expect>();
        Func<DoorRow, string?> Says(string want, Func<DoorRow, string> got) => r => got(r) == want ? null : $"got '{got(r)}', expected '{want}'";
        Func<DoorRow, string?> All(params Func<DoorRow, string?>[] fs) => r => fs.Select(f => f(r)).FirstOrDefault(x => x is not null);

        // KD01-KD05: the far side's floor moved by SdB
        var k01 = Pair(1); RoomFloor(b, 1, Across(H + T + 20), 0, 0);
        ex.Add(new("KD01", "SdB moves the floor H + T + 20 u across from the arrival: reported, characters, across, SdB named", k01.D1, "char", DoorState.Reported,
                   Extra: All(Says("across", r => r.Characters.Failed ?? ""), Says("2", r => r.CharB?.ToString() ?? "none"),
                              r => r.Win.Reading.Across is { } h && Math.Abs(h - (H + T + 20)) < 1e-3 && r.Own.Reading.Across == 0 ? null : $"across {r.Win.Reading.Across} / own {r.Own.Reading.Across}")));
        var k02 = Pair(2); RoomFloor(b, 2, Across(H + T / 2), 0, 0);
        ex.Add(new("KD02", "H + T/2 across: within the band, not judged", k02.D1, "char", DoorState.NotJudged, "within"));
        var k03a = Pair(3); RoomFloor(b, 3, Across(H + T), 0, 0);
        ex.Add(new("KD03a", "exactly H + T across: not judged", k03a.D1, "char", DoorState.NotJudged, "within"));
        var k03b = Pair(4); RoomFloor(b, 4, Across(H + T + 0.1), 0, 0);
        ex.Add(new("KD03b", "H + T + 0.1 across: reported", k03b.D1, "char", DoorState.Reported));
        var k03c = Pair(5, ax: 512 + (H - T)); RoomFloor(b, 5, -1488, 0, 0);
        ex.Add(new("KD03c", "own view exactly H - T across: not judged", k03c.D1, "char", DoorState.NotJudged, "within"));
        var k03d = Pair(6, ax: 512 + (H - T - 0.1)); RoomFloor(b, 6, -1488, 0, 0);
        ex.Add(new("KD03d", "own view H - T - 0.1 across: reported", k03d.D1, "char", DoorState.Reported));
        var k04 = Pair(7); RoomFloor(b, 7, 0, 0, -(Up + T + 30));
        ex.Add(new("KD04", "SdB lowers the floor by Zup + T + 30: reported, above", k04.D1, "char", DoorState.Reported, Extra: Says("above", r => r.Characters.Failed ?? "")));
        var k05 = Pair(8); RoomFloor(b, 8, 0, 0, Dn + T + 30);
        ex.Add(new("KD05", "SdB raises the floor by Zdown + T + 30: reported, below", k05.D1, "char", DoorState.Reported, Extra: Says("below", r => r.Characters.Failed ?? "")));
        var k07 = Pair(9);
        ex.Add(new("KD07", "no plugin changes the far side: no row, the same records", k07.D1, "char", DoorState.NoRow, LoadDoorRule.SameRecords));
        var k08 = Pair(10); RoomFloor(c, 10, Across(H + T + 20), 0, 0);
        ex.Add(new("KD08", "KD01's change made by SdC, which masters SdA: no row, the author had it", k08.D1, "char", DoorState.NoRow, LoadDoorRule.AuthorHadIt));
        var k10 = Pair(11, ax: 512 + H + T + 50); RoomFloor(b, 11, -1488, 0, 0);
        ex.Add(new("KD10", "already off the floor with SdA's own records: no row, counted", k10.D1, "char", DoorState.NoRow, LoadDoorRule.UnusableAlone));
        var k11 = Pair(12); Room(b, 12).NavigationMeshes.Add(new NavigationMesh(NavKey(RoomKey(M, 12)), Rel) { IsDeleted = true });
        ex.Add(new("KD11", "SdB deletes the far side's navmesh: not judged, could not be measured", k11.D1, "char", DoorState.NotJudged, "could not be measured"));
        var k15 = Pair(13); RoomFloor(b, 13, Across(H + T + 20), 0, 0);
        var mk = a.New(); var mrk = new PlacedObject(mk, Rel) { Placement = new Placement { Position = new P3Float(0, 0, 500), Rotation = new P3Float(0, 0, 0) } };
        mrk.Base.SetTo(MarkerBase); mrk.SkyrimMajorRecordFlags |= SkyrimMajorRecord.SkyrimMajorRecordFlag.InitiallyDisabled; Hall(a, 13).Temporary.Add(mrk);
        foreach (var r in Hall(a, 13).Temporary.OfType<PlacedObject>().Where(r => r.FormKey == k15.D1)) { r.EnableParent = new EnableParent(); r.EnableParent.Reference.SetTo(mk); }
        ex.Add(new("KD15", "KD01 with the door switched off at load behind an enable parent: still judged, reported", k15.D1, "char", DoorState.Reported));
        var k25 = Pair(14); RoomFloor(b, 14, 0, 0, 0, (x, y) => x < 128);
        ex.Add(new("KD25", "SdB flags Deleted the triangles short of x 128: reported, 128 u across", k25.D1, "char", DoorState.Reported,
                   Extra: r => r.Win.Reading.Across is { } h && Math.Abs(h - 128) < 1e-3 ? null : $"across {r.Win.Reading.Across}"));
        var k25g = Pair(15); RoomFloor(b, 15, 0, 0, 0);
        ex.Add(new("KD25g", "guard: the same floor not flagged: no row, characters walk on", k25g.D1, "char", DoorState.NoRow, LoadDoorRule.Usable));
        var k27 = Pair(16); RoomFloor(b, 16, Across(H + T + 20), 0, 0);
        Room(b, 16).NavigationMeshes.Add(Floor(K(B, 0xC16), RoomKey(M, 16), 0, 0, 1024, 400));
        ex.Add(new("KD27", "a gallery 400 u overhead, the floor H + T + 20 u across: reported, across (the closest pair, not the gallery)", k27.D1, "char", DoorState.Reported,
                   Extra: All(Says("across", r => r.Characters.Failed ?? ""), r => r.Win.Reading.Across is { } h && Math.Abs(h - (H + T + 20)) < 1e-3 ? null : $"across {r.Win.Reading.Across}")));

        // KD28 (review R1): two navmeshes in the far cell: SdC (a patch of SdA) moves the one at the arrival H + T + 20 u away, SdB
        // changes another 3000 u off. The failing reading is SdC's, which had the door in the editor: no row, not a row against SdC
        var k28 = Pair(28);
        Room(m, 28).NavigationMeshes.Add(Floor(K(M, 0x5028), RoomKey(M, 28), 3000, 0, 1024, 0));
        RoomFloor(c, 28, Across(H + T + 20), 0, 0);
        Room(b, 28).NavigationMeshes.Add(Floor(K(M, 0x5028), RoomKey(M, 28), 3000, 0, 1024, 50));
        ex.Add(new("KD28", "a patch of the door's plugin moves the arrival's navmesh, another mod one far off: no row, the author had it", k28.D1, "char", DoorState.NoRow, LoadDoorRule.AuthorHadIt));

        // KD29 (review R2): the far door stands in a cell filed with the interior cells but not flagged interior, so no worldspace
        // is known for it: refused by name, never a silent "more than N units"
        Rooms(29); var k29a = K(M, 0x2929); var k29b = K(M, 0x292A); var oddKey = K(M, 0x3929);
        var odd = m.Interior(oddKey, "SdOddCell"); odd.Flags = 0;
        Hall(m, 29).Temporary.Add(Door(k29a, 0, -400, 0, k29b, (0, 0, 0)));
        odd.Temporary.Add(Door(k29b, 0, -400, 0, k29a, (0, 0, 0)));
        Hall(a, 29).Temporary.Add(Door(k29a, 0, -400, 0, k29b, (0, 0, 0)));
        var oddB = b.Interior(oddKey, "SdOddCell"); oddB.Flags = 0; oddB.Temporary.Add(Door(k29b, 0, -400, 0, k29a, (0, 0, 0)));
        ex.Add(new("KD29", "a far door whose worldspace cannot be read (SdB overrides it, so the far side differs): not judged, says so", k29a, "char", DoorState.NotJudged, LoadDoorRule.WorldUnread));
        // KD30 (review R2): outdoors nothing within the search with the load order: SdB deleted the navmesh the arrival stood on,
        // SdD (later) changed another in a neighbouring cell; the row names SdB, whose deletion took the own view's floor away
        var k30 = OutDoor(30, 1, 9, Size + 2048, 9 * Size + 2048);
        b.Exterior(1, 9).NavigationMeshes.Add(new NavigationMesh(NavKey(ExtKey(1, 9)), Rel) { IsDeleted = true });
        m.Exterior(2, 9); dd.Exterior(2, 9).NavigationMeshes.Add(Floor(K(Dm, 0xC29), ExtKey(2, 9), 3 * Size + 3000, 9 * Size + 2048, 512, 0));
        ex.Add(new("KD30", "outdoors, the arrival's navmesh deleted by SdB and another changed by SdD: reported, SdB named, chosen by the own view's navmesh", k30, "char", DoorState.Reported,
                   Extra: All(Says("2", r => r.CharB?.ToString() ?? "none"), Says("removed or replaced the navmesh its own view stands on", r => r.CharBWhy ?? "none"))));

        // KD16 and a teleport naming no door: set aside, counted
        Rooms(17); var k16 = a.New(); Hall(a, 17).Temporary.Add(Door(k16, 0, -400, 0, K(A, 0xABCDE), (0, 0, 0)));
        Rooms(18); var kNd = a.New(); Hall(a, 18).Temporary.Add(Door(kNd, 0, -400, 0, null, (0, 0, 0)));

        // KD17-KD20: pairing. A mod can override only a door its masters have, so the clash is on a master's door: SdA re-links
        // the master's VD1 (SdHall{n}) to its own new door DA (in SdAShop{n}) and back; another plugin overrides VD1 again.
        (FormKey Da, FormKey Vd1, FormKey Vd2) Relink(int n)
        {
            Rooms(n);
            var vd1 = K(M, 0x2000u + 2u * (uint)n); var vd2 = K(M, 0x2001u + 2u * (uint)n);
            Hall(m, n).Temporary.Add(Door(vd1, 0, -400, 0, vd2, (0, 0, 0)));
            Room(m, n).Temporary.Add(Door(vd2, 0, -400, 0, vd1, (0, 0, 0)));
            var da = a.New(); var shop = a.Interior(K(A, 0x3000u + (uint)n), $"SdAShop{n:00}");
            shop.NavigationMeshes.Add(Floor(K(A, 0x3100u + (uint)n), shop.FormKey, 0, 0, 1024, 0));
            shop.Temporary.Add(Door(da, 0, -400, 0, vd1, (0, 0, 0)));
            Hall(a, n).Temporary.Add(Door(vd1, 0, -400, 0, da, (0, 0, 0)));
            return (da, vd1, vd2);
        }
        var k17 = Relink(19); Hall(b, 19).Temporary.Add(Door(k17.Vd1, 0, -400, 0, k17.Vd2, (0, 0, 0)));
        ex.Add(new("KD17", "SdB overrides the master's door again with its old link: reported for SdA's door, SdB named, leads to VD2", k17.Da, "pair", DoorState.Reported,
                   Extra: All(Says($"leads to {k17.Vd2}", r => r.PairWinState), Says("2", r => r.PairB?.ToString() ?? "none"))));
        ex.Add(new("KD17b", "the master's door itself (SdB's version, leading to VD2 and back): no row", k17.Vd1, "pair", DoorState.NoRow, LoadDoorRule.LeadsBack));
        var k18 = Relink(20); Hall(b, 20).Temporary.Add(Door(k18.Vd1, 0, -400, 0, null, null));
        ex.Add(new("KD18", "SdB overrides the far door without a teleport: reported, leads nowhere", k18.Da, "pair", DoorState.Reported, Extra: Says("leads nowhere", r => r.PairWinState)));
        var k19 = Relink(21); var del = Door(k19.Vd1, 0, -400, 0, k19.Vd2, (0, 0, 0)); del.IsDeleted = true; Hall(b, 21).Temporary.Add(del);
        ex.Add(new("KD19", "SdB deletes the far door: reported, was removed", k19.Da, "pair", DoorState.Reported, Extra: Says("was removed", r => r.PairWinState)));
        ex.Add(new("KD19c", "the same door's characters claim: no row, the pairing row says the far door is gone (one row for one door)", k19.Da, "char", DoorState.NoRow, LoadDoorRule.FarRemoved));
        var k20 = Relink(22); Hall(c, 22).Temporary.Add(Door(k20.Vd1, 0, -400, 0, k20.Vd2, (0, 0, 0)));
        ex.Add(new("KD20", "KD17 made by SdC, which masters SdA: no row, the author had it", k20.Da, "pair", DoorState.NoRow, LoadDoorRule.AuthorHadIt));
        Rooms(23); var k21a = a.New(); var k21b = a.New(); var k21x = a.New();
        Hall(a, 23).Temporary.Add(Door(k21a, 0, -400, 0, k21b, (0, 0, 0)));
        Room(a, 23).Temporary.Add(Door(k21b, 0, -400, 0, k21x, (0, 0, 0)));
        Room(a, 23).Temporary.Add(Door(k21x, 300, -400, 0, k21b, (0, 0, 0)));
        ex.Add(new("KD21", "the far door already leads elsewhere with SdA's own records: no row, counted", k21a, "pair", DoorState.NoRow, LoadDoorRule.OneWayAlone));

        // KD12, KD13, KD10b, KD11b: outdoors (exterior cells of SdWorld; the area is the arrival's cell and its eight neighbours)
        void ExtFloor(Build pb, int gx, int gy, double z, FormKey? key = null) =>
            pb.Exterior(gx, gy).NavigationMeshes.Add(Floor(key ?? NavKey(ExtKey(gx, gy)), ExtKey(gx, gy), gx * Size + Size / 2, gy * Size + Size / 2, Size, z));
        FormKey OutDoor(int n, int gx, int gy, double ax, double ay)
        {
            Rooms(n); ExtFloor(m, gx, gy, 0);
            var d1 = a.New(); var d2 = a.New();
            Hall(a, n).Temporary.Add(Door(d1, 0, -400, 0, d2, (ax, ay, 0)));
            a.Exterior(gx, gy).Temporary.Add(Door(d2, ax, ay - 100, 0, d1, (0, 0, 0)));
            return d1;
        }
        var k12 = OutDoor(24, 1, 1, Size + 2048, Size + 2048);
        b.Exterior(1, 1).NavigationMeshes.Add(new NavigationMesh(NavKey(ExtKey(1, 1)), Rel) { IsDeleted = true });
        ex.Add(new("KD12", "outdoors, SdB deletes the only navmesh within the search: reported 'more than 6144 u' when the characters clause is set, else no row",
                   k12, "char", LoadDoorRule.CharacterClauseSet ? DoorState.Reported : DoorState.NoRow,
                   Extra: LoadDoorRule.CharacterClauseSet ? r => r.Win.Reading is { Status: "beyond", AtLeast: 6144 } ? null : $"reading {r.Win.Reading}" : null));
        var k13 = OutDoor(25, 1, 5, Size + 2048, 5 * Size + 2048); ExtFloor(b, 1, 5, -(Up + T + 30));
        ex.Add(new("KD13", "outdoors, SdB lowers the navmesh by Zup + T + 30: reported, above", k13, "char", DoorState.Reported, Extra: Says("above", r => r.Characters.Failed ?? "")));
        var k10b = OutDoor(26, 5, 1, 6 * Size - 10, Size + 2048);
        b.Exterior(5, 1).NavigationMeshes.Add(new NavigationMesh(NavKey(ExtKey(5, 1)), Rel) { IsDeleted = true });
        m.Exterior(6, 1); ExtFloor(b, 6, 1, 0, K(B, 0xC61));
        ex.Add(new("KD10b", "outdoors, SdB moves the navmesh into the next cell, 10 u across: no row (the neighbours are searched)", k10b, "char", DoorState.NoRow, LoadDoorRule.Usable));
        var k11b = OutDoor(27, 5, 5, 5 * Size + 2048, 5 * Size + 2048); ExtFloor(m, 7, 7, 0); ExtFloor(b, 7, 7, 300);
        ex.Add(new("KD11b", "outdoors, SdB changes a navmesh two cells away only: no row, the same records (the area is bounded)", k11b, "char", DoorState.NoRow, LoadDoorRule.SameRecords));

        // write the order
        var written = new Dictionary<ModKey, string>();
        string Save(Build pb, params ModKey[] masters)
        {
            pb.File();
            var path = Path.Combine(dir, pb.Mod.ModKey.FileName.String);
            var ovs = masters.Select(mk2 => SkyrimMod.CreateFromBinaryOverlay(written[mk2], Rel)).ToList();
            try { pb.Mod.BeginWrite.ToPath(path).WithLoadOrder(ovs.Cast<ISkyrimModGetter>().ToArray()).Write(); }
            finally { foreach (var o in ovs) o.Dispose(); }
            return written[pb.Mod.ModKey] = path;
        }
        Save(m); Save(a, M); Save(b, M); Save(c, M, A); Save(dd, M);
        var full = new[] { M, A, B, C, Dm }.Select(k => written[k]).ToList();
        DoorResult Scan(IReadOnlyList<string> paths) => DoorScan.Run(new DoorInput(paths, null));

        int pass = 0, fail = 0;
        void Line(string id, string what, string? problem)
        {
            if (problem is null) pass++; else fail++;
            Console.WriteLine($"   {(problem is null ? "PASS" : "FAIL")}  {id,-6} {what}{(problem is null ? "" : "  -- " + problem)}");
        }
        var res = Scan(full);
        var rows = res.Rows.ToDictionary(r => r.Door);
        foreach (var e in ex)
        {
            string? problem;
            if (!rows.TryGetValue(e.Door, out var row)) problem = "the door was not judged";
            else
            {
                var v = e.Claim == "char" ? row.Characters : row.Pair;
                problem = v.State != e.State ? $"got {v.State}: {v.Reason}"
                    : e.ReasonHas is { } rh && !v.Reason.Contains(rh, StringComparison.Ordinal) ? $"got {v.State}: {v.Reason}, the reason does not say '{rh}'"
                    : e.Extra?.Invoke(row);
            }
            Line(e.Id, e.What, problem);
        }
        Line("KD16", "a far door no plugin places: set aside, counted (the dangling-references check's)",
             rows.ContainsKey(k16) ? "the door was judged" : res.SetAside.GetValueOrDefault(LoadDoorRule.FarNotPlaced) >= 1 ? null : "not counted under its reason");
        Line("KD16b", "a teleport naming no far door: set aside, counted",
             rows.ContainsKey(kNd) ? "the door was judged" : res.SetAside.GetValueOrDefault(LoadDoorRule.NamesNoDoor) >= 1 ? null : "not counted under its reason");
        var fullFile = DoorEmit.File(res, null, null, "self-test", null);
        var player = fullFile.Coverage!.FirstOrDefault(cl => cl.Population.Contains("the player", StringComparison.Ordinal));
        Line("KDP", "the player's clause is not built: every judged door is counted not judged under its own line, never a pass",
             LoadDoorRule.PlayerClauseBuilt ? "the clause is marked built"
             : player is null ? "no coverage line for the player"
             : player.Judged != 0 || player.Unjudgeable?.GetValueOrDefault(LoadDoorRule.PlayerNotBuilt) != res.Population ? $"judged {player.Judged}, not judged {player.UnjudgeableTotal} of {res.Population}" : null);

        // KD22: the scan's two setups. Without SdA the door is absent; re-asked there with the full order's emit as --base, its row
        // reads Gone, so the differential credits it new with the ticked mod.
        var withoutPaths = new[] { M, B, Dm }.Select(k => written[k]).ToList();
        var without = Scan(withoutPaths);
        if (emitsOut is not null)
        {
            Directory.CreateDirectory(emitsOut);
            var baseFile = DoorEmit.File(without, null, null, "self-test", Identity(withoutPaths));
            var armFile = DoorEmit.File(res, baseFile, "baseline.json", "self-test", Identity(full));
            ConflictIo.Write(Path.Combine(emitsOut, "baseline.json"), baseFile);
            ConflictIo.Write(Path.Combine(emitsOut, "arm.json"), armFile);
            ConflictIo.Write(Path.Combine(emitsOut, "reverse.json"), DoorEmit.File(without, armFile, "arm.json", "self-test", Identity(withoutPaths)));
            ConflictIo.Write(Path.Combine(emitsOut, "kd-full.json"), fullFile);
            Console.WriteLine($"   wrote KD22's emits (baseline, arm, reverse) and the wording fixture kd-full.json -> {emitsOut}; the subject is {k01.D1}");
        }
        var pred22 = DoorEmit.Predicates(fullFile, without).FirstOrDefault(x => x.FormKey == k01.D1.ToString() && x.Kind == DoorEmit.ArrivalKind);
        Line("KD22", "absent from the setup without SdA: reported with it, its row Gone without it",
             !rows.TryGetValue(k01.D1, out var r22) || r22.Characters.State != DoorState.Reported ? "not reported in the full order"
             : pred22 is null ? "no predicate for its row" : pred22.Physical != PhysicalState.Gone ? $"predicate {pred22.Physical}" : null);
        // KD23: --base re-asks the full order's rows: under the order without SdB KD01's row is Gone, under the full order it Holds
        var noB = Scan(new[] { M, A, C, Dm }.Select(k => written[k]).ToList());
        var p23g = DoorEmit.Predicates(fullFile, noB).FirstOrDefault(x => x.FormKey == k01.D1.ToString() && x.Kind == DoorEmit.ArrivalKind);
        var p23h = DoorEmit.Predicates(fullFile, res).FirstOrDefault(x => x.FormKey == k01.D1.ToString() && x.Kind == DoorEmit.ArrivalKind);
        Line("KD23", "--base: KD01's row Gone without SdB, Holds with it",
             p23g?.Physical == PhysicalState.Gone && p23h?.Physical == PhysicalState.Holds ? null : $"without SdB {p23g?.Physical}, with it {p23h?.Physical}");
        // the summary shapes the app reads (DoorWords): KD01's arrival row and KD17's pairing row as the emit words them
        var s01 = fullFile.Conflicts.FirstOrDefault(cf => cf.Kind == DoorEmit.ArrivalKind && cf.Necessary[0].FormKey == k01.D1.ToString())?.Summary ?? "";
        Line("KDW", "KD01's summary names the door, both plugins, the reading in both views and the side",
             s01.Contains("from SdA.esp in SdHall01; to ", StringComparison.Ordinal) && s01.Contains($"; characters: {H + T + 20:0.0} u across and 0.0 u up from SdB.esp's navmesh; own: 0.0 u across and 0.0 u up; across", StringComparison.Ordinal)
                 ? null : $"summary '{s01}'");

        // KD09 and KD14: the game's own files (by name), in an order of their own
        var gs = new Build(GS); var gd = new Build(GD); var gb = new Build(GB); var g3 = new Build(G3);
        var gDoor = K(GS, 0x800);
        gs.Mod.Doors.Add(new SkDoor(gDoor, Rel) { EditorID = "SdGameDoor" });
        FormKey GH(int n) => K(GS, 0x900u + 2u * (uint)n); FormKey GR(int n) => K(GS, 0x901u + 2u * (uint)n);
        (FormKey, FormKey) GPair(int n)
        {
            gs.Interior(GH(n), $"SdGameHall{n}").NavigationMeshes.Add(Floor(NavKey(GH(n)), GH(n), 0, 0, 1024, 0));
            gs.Interior(GR(n), $"SdGameRoom{n}").NavigationMeshes.Add(Floor(NavKey(GR(n)), GR(n), 0, 0, 1024, 0));
            var d1 = gd.New(); var d2 = gd.New();
            var x1 = Door(d1, 0, -400, 0, d2, (0, 0, 0)); x1.Base.SetTo(gDoor); gd.Interior(GH(n), $"SdGameHall{n}").Temporary.Add(x1);
            var x2 = Door(d2, 0, -400, 0, d1, (0, 0, 0)); x2.Base.SetTo(gDoor); gd.Interior(GR(n), $"SdGameRoom{n}").Temporary.Add(x2);
            return (d1, d2);
        }
        var (g09, _) = GPair(1); gb.Interior(GR(1), "SdGameRoom1").NavigationMeshes.Add(Floor(NavKey(GR(1)), GR(1), Across(H + T + 20), 0, 1024, 0));
        var (g09g, _) = GPair(2); g3.Interior(GR(2), "SdGameRoom2").NavigationMeshes.Add(Floor(NavKey(GR(2)), GR(2), Across(H + T + 20), 0, 1024, 0));
        var (g14, _) = GPair(3);
        foreach (var r in gd.Interior(GH(3), "SdGameHall3").Temporary.OfType<PlacedObject>().Where(r => r.FormKey == g14))
        { r.EnableParent = new EnableParent { Flags = EnableParent.Flag.SetEnableStateToOppositeOfParent }; r.EnableParent.Reference.SetTo(K(GS, 0x14)); }
        Save(gs); Save(gd, GS); Save(gb, GS); Save(g3, GS);
        var game = Scan(new[] { GS, GD, GB, G3 }.Select(k => written[k]).ToList());
        var grows = game.Rows.ToDictionary(r => r.Door);
        string GotC(FormKey k) => grows.TryGetValue(k, out var gr) ? $"{gr.Characters.State}: {gr.Characters.Reason}" : "not judged";
        Line("KD09", "a Dawnguard.esm door whose far side Dragonborn.esm moves (neither masters the other): no row, shipped together",
             grows.TryGetValue(g09, out var r09) && r09.Characters.State == DoorState.NoRow && r09.Characters.Reason == LoadDoorRule.ShippedTogether ? null : $"got {GotC(g09)}");
        Line("KD09g", "guard: the same door whose far side SdB3.esp moves: reported",
             grows.TryGetValue(g09g, out var r09g) && r09g.Characters.State == DoorState.Reported ? null : $"got {GotC(g09g)}");
        Line("KD14", "a door switched off for good (enable parent the player, opposite): set aside, counted",
             grows.ContainsKey(g14) ? "the door was judged" : game.SetAside.GetValueOrDefault(LoadDoorRule.SwitchedOff) >= 1 ? null : "not counted under its reason");

        Console.WriteLine($"   {res.Population} load doors judged in the synthetic order; set aside: {string.Join("; ", res.SetAside.Select(kv => $"{kv.Key} {kv.Value}"))}");
        Console.WriteLine($"doorprobe --self-test: {pass} passed, {fail} failed");
        return fail == 0 ? 0 : 1;
    }
}
