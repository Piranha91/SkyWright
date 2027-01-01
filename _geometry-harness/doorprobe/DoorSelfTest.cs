using HarnessShared;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using SkyWright.Engine;
using SkCell = Mutagen.Bethesda.Skyrim.Cell;
using SkDoor = Mutagen.Bethesda.Skyrim.Door;

// doorprobe --self-test: the return link's known answers (KD) on a synthetic order written with Mutagen (no game data). The
// forwarding chains and the arrival points are in DoorSelfTest.Chains.cs, the prepared reads in DoorSelfTest.Prepared.cs.
//
// Plugins: SdMaster.esm (a door base, a marker, per case n an interior hall SdHall{n} and room SdRoom{n}); SdA.esp [SdMaster]
// places the doors; SdB.esp [SdMaster] is the other mod; SdC.esp [SdMaster, SdA] is a patch. The order is SdMaster, SdA, SdB,
// SdC, SdD.
static partial class DoorSelfTest
{
    const SkyrimRelease Rel = SkyrimRelease.SkyrimSE;
    static readonly ModKey M = new("SdMaster", ModType.Master), A = new("SdA", ModType.Plugin), B = new("SdB", ModType.Plugin), C = new("SdC", ModType.Plugin), Dm = new("SdD", ModType.Plugin);
    static readonly ModKey GS = new("Skyrim", ModType.Master), GD = new("Dawnguard", ModType.Master);
    static FormKey K(ModKey m, uint id) => new(m, id);
    static readonly FormKey DoorBase = K(M, 0x800), MarkerBase = K(M, 0x801), World = K(M, 0x802);
    static FormKey HallKey(ModKey m, int n) => K(m, 0x900u + 2u * (uint)n);
    static FormKey RoomKey(ModKey m, int n) => K(m, 0x901u + 2u * (uint)n);
    static FormKey ExtKey(int gx, int gy) => K(M, 0xE00u + (uint)(gx * 16 + gy));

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

    sealed record Expect(string Id, string What, FormKey Door, DoorState State, string? Reason = null, Func<DoorRow, string?>? Extra = null);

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
        void Rooms(int n) { Hall(m, n); Room(m, n); }
        var ex = new List<Expect>();
        static Func<DoorRow, string?> Says(string want, Func<DoorRow, string> got) => r => got(r) == want ? null : $"got '{got(r)}', expected '{want}'";
        Func<DoorRow, string?> All(params Func<DoorRow, string?>[] fs) => r => fs.Select(f => f(r)).FirstOrDefault(x => x is not null);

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
            shop.Temporary.Add(Door(da, 0, -400, 0, vd1, (0, 0, 0)));
            Hall(a, n).Temporary.Add(Door(vd1, 0, -400, 0, da, (0, 0, 0)));
            return (da, vd1, vd2);
        }
        var k17 = Relink(19); Hall(b, 19).Temporary.Add(Door(k17.Vd1, 0, -400, 0, k17.Vd2, (0, 0, 0)));
        ex.Add(new("KD17", "SdB overrides the master's door again with its old link: reported for SdA's door, SdB named, leads to VD2", k17.Da, DoorState.Reported,
                   Extra: All(Says($"leads to {k17.Vd2}", r => r.PairWinState), Says("2", r => r.PairB?.ToString() ?? "none"), Says("1", r => r.LinkBy.ToString()))));
        ex.Add(new("KD17b", "the master's door itself (SdB's version, leading to VD2 and back): no row", k17.Vd1, DoorState.NoRow, LoadDoorRule.LeadsBack));
        var k18 = Relink(20); Hall(b, 20).Temporary.Add(Door(k18.Vd1, 0, -400, 0, null, null));
        ex.Add(new("KD18", "SdB overrides the far door without a teleport: reported, leads nowhere", k18.Da, DoorState.Reported, Extra: Says("leads nowhere", r => r.PairWinState)));
        var k19 = Relink(21); var del = Door(k19.Vd1, 0, -400, 0, k19.Vd2, (0, 0, 0)); del.IsDeleted = true; Hall(b, 21).Temporary.Add(del);
        ex.Add(new("KD19", "SdB deletes the far door: reported, was removed", k19.Da, DoorState.Reported, Extra: Says("was removed", r => r.PairWinState)));
        var k20 = Relink(22); Hall(c, 22).Temporary.Add(Door(k20.Vd1, 0, -400, 0, k20.Vd2, (0, 0, 0)));
        ex.Add(new("KD20", "KD17 made by SdC, which masters SdA: no row, the author had it", k20.Da, DoorState.NoRow, LoadDoorRule.AuthorHadIt));
        Rooms(23); var k21a = a.New(); var k21b = a.New(); var k21x = a.New();
        Hall(a, 23).Temporary.Add(Door(k21a, 0, -400, 0, k21b, (0, 0, 0)));
        Room(a, 23).Temporary.Add(Door(k21b, 0, -400, 0, k21x, (0, 0, 0)));
        Room(a, 23).Temporary.Add(Door(k21x, 300, -400, 0, k21b, (0, 0, 0)));
        ex.Add(new("KD21", "the far door already leads elsewhere with SdA's own records: no row, counted", k21a, DoorState.NoRow, LoadDoorRule.OneWayAlone));

        // KD26: an arrival point SdA set for where the far door stood, and SdB stands that door elsewhere; and the same the other way (the worded fixture)
        Rooms(26); var k26 = K(M, 0x2034); var k26f = K(M, 0x2035);
        Hall(m, 26).Temporary.Add(Door(k26, 0, 0, 0, k26f, (0, -340, 0))); Room(m, 26).Temporary.Add(Door(k26f, 0, -400, 0, k26, (0, 60, 0)));
        Hall(a, 26).Temporary.Add(Door(k26, 200, 0, 0, k26f, (0, -350, 0)));
        Room(b, 26).Temporary.Add(Door(k26f, 300, -400, 100, k26, (0, 50, 0)));
        ex.Add(new("KD26", "the door with the left-behind arrival point still has its return link", k26, DoorState.NoRow, LoadDoorRule.LeadsBack,
                   Extra: r => r.ArrivalPoint.State == DoorState.Reported ? null : r.ArrivalPoint.ToString()));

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
        DoorResult Scan(IReadOnlyList<string> paths) => DoorScan.Run(new DoorInput(paths, null, Prepared: false));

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
                var v = row.Pair;
                problem = v.State != e.State ? $"got {v.State}: {v.Reason}"
                    : e.Reason is { } why && v.Reason != why ? $"got {v.State}: {v.Reason}, expected '{why}'"
                    : e.Extra?.Invoke(row);
            }
            Line(e.Id, e.What, problem);
        }
        Line("KD16", "a far door no plugin places: set aside, counted (the dangling-references check's)",
             rows.ContainsKey(k16) ? "the door was judged" : res.SetAside.GetValueOrDefault(LoadDoorRule.FarNotPlaced) >= 1 ? null : "not counted under its reason");
        Line("KD16b", "a teleport naming no far door: set aside, counted",
             rows.ContainsKey(kNd) ? "the door was judged" : res.SetAside.GetValueOrDefault(LoadDoorRule.NamesNoDoor) >= 1 ? null : "not counted under its reason");
        var fullFile = DoorEmit.File(res, null, null, "self-test", null);
        Line("KDM", "every listed row names two different plugins", fullFile.Conflicts.Count > 0
            && fullFile.Conflicts.All(c => !string.IsNullOrWhiteSpace(c.B) && c.A != c.B) ? null : "a row names one plugin");
        ScopedReads(dir, full, res, fullFile, Line);
        Chains(Path.Combine(dir, "chains"), Line);
        Line("KDC", "both comparisons judge every door read, and the return link is the first line",
             fullFile.Coverage is [var links, var points] && links.Population == "load doors: the far door leads back"
             && links.Judged == res.Population && points.Judged == res.Population ? null : string.Join("; ", fullFile.Coverage!));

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
            Console.WriteLine($"   wrote KD22's emits (baseline, arm, reverse) and the wording fixture kd-full.json -> {emitsOut}; the subject is {k17.Da}");
        }
        var noB = Scan(new[] { M, A, C, Dm }.Select(k => written[k]).ToList());
        Predicate? Pair17(DoorResult view) => DoorEmit.Predicates(fullFile, view)
            .SingleOrDefault(x => x.Kind == DoorEmit.PairKind && x.FormKey == k17.Da.ToString());
        Line("KD24", "a restored link, a broken one and an absent pair give three distinct answers",
            Pair17(noB)?.Physical == PhysicalState.Gone && Pair17(res)?.Physical == PhysicalState.Holds
            && Pair17(without)?.Physical == PhysicalState.Unmeasured ? null : $"{Pair17(noB)} {Pair17(res)} {Pair17(without)}");
        Predicate ReadPair(FormKey door, FormKey destination) => DoorEmit.Predicates(fullFile with { Conflicts = [
            new Conflict(DoorEmit.PairKind, "SdA.esp", "SdB.esp", "old pair",
                [new ConflictRecord(door.ToString(), "door", null, PhysicalState.Holds)],
                [new ConflictRecord(destination.ToString(), "far door", null)])] }, res).Single();
        Line("KD25", "a changed destination or a one-way door as authored cannot prove a return",
            ReadPair(k17.Da, k17.Vd2).Physical == PhysicalState.Unmeasured
            && ReadPair(k21a, k21b) is { Physical: PhysicalState.Unmeasured, Detail: LoadDoorRule.OneWayAlone }
            ? null : $"{ReadPair(k17.Da, k17.Vd2)} {ReadPair(k21a, k21b)}");
        Line("KD25b", "the same door re-targeted to a far door that leads back is no longer the broken pair",
            ReadPair(k17.Vd1, k17.Da) is { Physical: PhysicalState.Gone, Detail: DoorEmit.ElsewhereAndBack }
            ? null : $"{ReadPair(k17.Vd1, k17.Da)}");
        // KD14: the game's own files (by name), in an order of their own
        var gs = new Build(GS); var gd = new Build(GD);
        var gDoor = K(GS, 0x800);
        gs.Mod.Doors.Add(new SkDoor(gDoor, Rel) { EditorID = "SdGameDoor" });
        FormKey GH(int n) => K(GS, 0x900u + 2u * (uint)n); FormKey GR(int n) => K(GS, 0x901u + 2u * (uint)n);
        (FormKey, FormKey) GPair(int n)
        {
            gs.Interior(GH(n), $"SdGameHall{n}");
            gs.Interior(GR(n), $"SdGameRoom{n}");
            var d1 = gd.New(); var d2 = gd.New();
            var x1 = Door(d1, 0, -400, 0, d2, (0, 0, 0)); x1.Base.SetTo(gDoor); gd.Interior(GH(n), $"SdGameHall{n}").Temporary.Add(x1);
            var x2 = Door(d2, 0, -400, 0, d1, (0, 0, 0)); x2.Base.SetTo(gDoor); gd.Interior(GR(n), $"SdGameRoom{n}").Temporary.Add(x2);
            return (d1, d2);
        }
        var (g14, _) = GPair(3);
        foreach (var r in gd.Interior(GH(3), "SdGameHall3").Temporary.OfType<PlacedObject>().Where(r => r.FormKey == g14))
        { r.EnableParent = new EnableParent { Flags = EnableParent.Flag.SetEnableStateToOppositeOfParent }; r.EnableParent.Reference.SetTo(K(GS, 0x14)); }
        Save(gs); Save(gd, GS);
        var game = Scan(new[] { GS, GD }.Select(k => written[k]).ToList());
        var grows = game.Rows.ToDictionary(r => r.Door);
        Line("KD14", "a door switched off for good (enable parent the player, opposite): set aside, counted",
             grows.ContainsKey(g14) ? "the door was judged" : game.SetAside.GetValueOrDefault(LoadDoorRule.SwitchedOff) >= 1 ? null : "not counted under its reason");

        Console.WriteLine($"   {res.Population} load doors judged in the synthetic order; set aside: {string.Join("; ", res.SetAside.Select(kv => $"{kv.Key} {kv.Value}"))}");
        Console.WriteLine($"doorprobe --self-test: {pass} passed, {fail} failed");
        return fail == 0 ? 0 : 1;
    }
}
