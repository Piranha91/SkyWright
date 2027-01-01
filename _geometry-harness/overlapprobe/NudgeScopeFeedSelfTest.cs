using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using SkyWright.Engine;

// overlapprobe --self-test, the nudge's first press (C:/hc-runs/2026-11-28-nudge-first-press/GATE-1.md): the neighbourhood
// written over an index fed from the world read (NudgeScopeFeed) is the one written over the whole-order index, byte for
// byte, on synthetic orders built to break each closure rule. Each case asserts its own premise on the whole-order file
// first, so it cannot pass with both sides empty, then the two files' bytes.
//
// The order NsM.esm (0), NsA.esp (1), NsB.esp (2), NsC.esp (3); world W. Case n stands in grid square (10n, 0), its seed at
// P(n) = (40960 n + 1000, 1000); "far" is grid row y = 20, outside every case's squares.
//   NS-1  K1b filed in grid cell (14,0) but standing at P(1)+200: misfiled, in.
//   NS-2  K2b persistent at P(2)+300, in; K2c persistent at y 40000, out.
//   NS-3  K3b in an exterior cell with no grid, at P(3)+300, in.
//   NS-4  K4b at P(4)+300; C moves it far: out; K4c stays: in.
//   NS-5  K5b far; A moves it to P(5)+300; B repeats A's place: in, responsible A.
//   NS-6  K6b (shapeless base) deleted by C with no placement, filed far: no entry, still a no-geometry row; K6c deleted by B
//         (far), restored by C at its place: in; K6d deleted by C with no placement, filed far: out.
//   NS-7  K7b turned by C only (rotation): in, C's rotation, the master's plugin.
//   NS-8  enable parents in interiors: K8b's parent disabled (out); K8c's two-step chain with an opposite flag (in); K8d's
//         parent deleted by B (unresolved: out); K8e's parents a cycle.
//   NS-9  A's own reference K9a (key sorts first) after the master's K9b: entries in walk order, not key order.
//   NS-10 an interior seed; C moves K10b in from far: in.
//   NS-14 C swaps K14b's base to SBox2; C gives BX no shape (K14c a no-geometry row) and BM the marker flag (K14d out).
//   NS-15 A holds K15b twice, in two cells: the fed read falls back.
//   NS-16 seeds: K16a deleted by C with its placement kept (placed: its squares count) and a key nothing holds.
// Swapper orders (NsBosM.esm with NsBos_SWAP.ini): NS-11 a far reference given an absolute position in S by reference; NS-12
// a base shifted posR(5000,0,0), moving K12b in from two squares west; NS-13 a far enable parent, disabled in its record, re-flagged enabled. NS-17
// (NsAbs.esm): a base given an absolute position falls back.
static class NudgeScopeFeedSelfTest
{
    const SkyrimRelease Rel = SkyrimRelease.SkyrimSE;
    static readonly ModKey M = new("NsM", ModType.Master), A = new("NsA", ModType.Plugin), B = new("NsB", ModType.Plugin), C = new("NsC", ModType.Plugin);
    static FormKey Mk(uint id) => new(M, id);
    static readonly FormKey W = Mk(0x830), Top = Mk(0x831);
    static readonly FormKey SBox = Mk(0x801), SBox2 = Mk(0x802), SNone = Mk(0x803), BX = Mk(0x804), BM = Mk(0x805);
    static float PX(int n) => n * 10 * 4096 + 1000;
    const float PY = 1000;
    static readonly HashSet<string> Obstructing = new(StringComparer.OrdinalIgnoreCase) { "Static" };

    // ---- writing a fixture order ----------------------------------------------------------------------------------
    sealed class Plug
    {
        public required SkyrimMod Mod;
        public readonly Dictionary<(int, int), Cell> Grid = new();
        public readonly Dictionary<FormKey, Cell> GridLess = new(), Interiors = new();
        public Cell? TopCell;
        static FormKey GridKey(ModKey m, int x, int y) => new(m, (uint)(0x10000 + (x + 64) * 512 + (y + 64)));
        public ModKey Master = M;
        public Cell At(int gx, int gy)
        {
            if (Grid.TryGetValue((gx, gy), out var c)) return c;
            return Grid[(gx, gy)] = new Cell(GridKey(Master, gx, gy), Rel) { Flags = default, Grid = new CellGrid { Point = new P2Int(gx, gy) } };
        }
        public Cell Persistent() => TopCell ??= new Cell(new FormKey(Master, 0x831), Rel) { Flags = default };
        public Cell NoGrid(FormKey key) => GridLess.TryGetValue(key, out var c) ? c : GridLess[key] = new Cell(key, Rel) { Flags = default };
        public Cell Inside(FormKey key) => Interiors.TryGetValue(key, out var c) ? c : Interiors[key] = new Cell(key, Rel) { Flags = Cell.Flag.IsInteriorCell };
        public void Temp(Cell c, PlacedObject r) => c.Temporary.Add(r);

        public void Finish()
        {
            if (TopCell is not null || Grid.Count > 0 || GridLess.Count > 0)
            {
                var ws = new Worldspace(new FormKey(Master, 0x830), Rel);
                if (TopCell is not null) ws.TopCell = TopCell;
                var blk = new WorldspaceBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellBlock };
                var sub = new WorldspaceSubBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellSubBlock };
                foreach (var c in Grid.Values.Concat(GridLess.Values)) sub.Items.Add(c);
                blk.Items.Add(sub); ws.SubCells.Add(blk);
                Mod.Worldspaces.Add(ws);
            }
            foreach (var c in Interiors.Values)
            {
                uint id = c.FormKey.ID;
                int blockN = (int)(id % 10), subN = (int)((id / 10) % 10);
                var block = Mod.Cells.Records.FirstOrDefault(b => b.BlockNumber == blockN);
                if (block is null) { block = new CellBlock { BlockNumber = blockN, GroupType = GroupTypeEnum.InteriorCellBlock }; Mod.Cells.Records.Add(block); }
                var s = block.SubBlocks.FirstOrDefault(x => x.BlockNumber == subN);
                if (s is null) { s = new CellSubBlock { BlockNumber = subN, GroupType = GroupTypeEnum.InteriorCellSubBlock }; block.SubBlocks.Add(s); }
                s.Cells.Add(c);
            }
        }
    }

    static PlacedObject R(FormKey key, FormKey baseKey, float x, float y, float rotZ = 0, bool disabled = false, FormKey? parent = null,
                          bool opposite = false, bool deleted = false, bool placement = true)
    {
        var r = new PlacedObject(key, Rel);
        if (placement) r.Placement = new Placement { Position = new P3Float(x, y, 0), Rotation = new P3Float(0, 0, rotZ) };
        if (!deleted || placement) r.Base.SetTo(baseKey);
        if (deleted) r.IsDeleted = true;
        if (disabled) r.SkyrimMajorRecordFlags |= SkyrimMajorRecord.SkyrimMajorRecordFlag.InitiallyDisabled;
        if (parent is { } pk)
        {
            r.EnableParent = new EnableParent { Flags = opposite ? EnableParent.Flag.SetEnableStateToOppositeOfParent : 0 };
            r.EnableParent.Reference.SetTo(pk);
        }
        return r;
    }

    sealed record Fixture(IReadOnlyList<string> Paths, IReadOnlyList<(string Name, string Dir)> Roots, string Cache);

    static Fixture Write(string dir, IReadOnlyList<Plug> plugs, string? ini = null)
    {
        Directory.CreateDirectory(dir);
        var data = Path.Combine(dir, "Data"); Directory.CreateDirectory(data);
        if (ini is not null) File.WriteAllText(Path.Combine(data, "NsBos_SWAP.ini"), ini);
        if (ini is not null) { Directory.CreateDirectory(Path.Combine(data, "SKSE", "Plugins")); File.WriteAllText(Path.Combine(data, BosRuntime.RelativePath), "stub"); }   // the swapper itself: without it no swap applies
        var paths = new List<string>(); var written = new List<ISkyrimModGetter>();
        foreach (var p in plugs)
        {
            p.Finish();
            var path = Path.Combine(data, p.Mod.ModKey.FileName.String);
            p.Mod.BeginWrite.ToPath(path).WithLoadOrder(written.ToArray()).NoFormIDUniquenessCheck().Write();   // NS-15 holds one reference twice
            paths.Add(path); written.Add(p.Mod);
        }
        return new Fixture(paths, new[] { ("fixture", data) }, Path.Combine(dir, "world-read"));
    }

    static Plug New(ModKey k, ModKey master) => new() { Mod = new SkyrimMod(k, Rel), Master = master };

    static Fixture Main(string root)
    {
        var m = New(M, M); var a = New(A, M); var b = New(B, M); var c = New(C, M);
        m.Mod.Statics.Add(new Static(SBox, Rel) { EditorID = "NsBox", Model = new Model { File = "meshes\\ns\\box.nif" } });
        m.Mod.Statics.Add(new Static(SBox2, Rel) { EditorID = "NsBox2", Model = new Model { File = "meshes\\ns\\box2.nif" } });
        m.Mod.Statics.Add(new Static(SNone, Rel) { EditorID = "NsNone", Model = new Model { File = "meshes\\ns\\none.nif" } });
        m.Mod.Statics.Add(new Static(BX, Rel) { EditorID = "NsBX", Model = new Model { File = "meshes\\ns\\bx.nif" } });
        m.Mod.Statics.Add(new Static(BM, Rel) { EditorID = "NsBM", Model = new Model { File = "meshes\\ns\\bm.nif" } });
        c.Mod.Statics.Add(new Static(BX, Rel) { EditorID = "NsBX", Model = new Model { File = "meshes\\ns\\none-bx.nif" } });
        c.Mod.Statics.Add(new Static(BM, Rel) { EditorID = "NsBM", Model = new Model { File = "meshes\\ns\\bm.nif" }, MajorRecordFlagsRaw = (int)EnableState.IsMarkerFlag });
        void Seed(int n, uint id) => m.Temp(m.At(10 * n, 0), R(Mk(id), SBox, PX(n), PY));
        float Far(int n) => 20 * 4096 + 10;

        // NS-1
        Seed(1, 0x910); m.Temp(m.At(14, 0), R(Mk(0x911), SBox, PX(1) + 200, PY));
        // NS-2
        Seed(2, 0x920); m.Persistent().Persistent.Add(R(Mk(0x921), SBox, PX(2) + 300, PY)); m.Persistent().Persistent.Add(R(Mk(0x922), SBox, PX(2), 40000));
        // NS-3
        Seed(3, 0x930); m.Temp(m.NoGrid(Mk(0x8A3)), R(Mk(0x931), SBox, PX(3) + 300, PY));
        // NS-4
        Seed(4, 0x940); m.Temp(m.At(40, 0), R(Mk(0x941), SBox, PX(4) + 300, PY)); c.Temp(c.At(40, 20), R(Mk(0x941), SBox, PX(4) + 300, Far(4)));
        m.Temp(m.At(40, 0), R(Mk(0x942), SBox, PX(4) + 500, PY));                                  // K4c stays
        // NS-5
        Seed(5, 0x950); m.Temp(m.At(50, 20), R(Mk(0x951), SBox, PX(5), Far(5)));
        a.Temp(a.At(50, 0), R(Mk(0x951), SBox, PX(5) + 300, PY)); b.Temp(b.At(50, 0), R(Mk(0x951), SBox, PX(5) + 300, PY));
        // NS-6
        Seed(6, 0x960); m.Temp(m.At(60, 0), R(Mk(0x961), SNone, PX(6) + 300, PY)); c.Temp(c.At(60, 20), R(Mk(0x961), SNone, 0, 0, deleted: true, placement: false));
        m.Temp(m.At(60, 0), R(Mk(0x962), SBox, PX(6) + 400, PY)); b.Temp(b.At(60, 20), R(Mk(0x962), SBox, 0, 0, deleted: true, placement: false));
        c.Temp(c.At(60, 0), R(Mk(0x962), SBox, PX(6) + 400, PY));
        m.Temp(m.At(60, 0), R(Mk(0x963), SBox, PX(6) + 500, PY)); c.Temp(c.At(60, 20), R(Mk(0x963), SBox, 0, 0, deleted: true, placement: false));
        // NS-7
        Seed(7, 0x970); m.Temp(m.At(70, 0), R(Mk(0x971), SBox, PX(7) + 300, PY)); c.Temp(c.At(70, 0), R(Mk(0x971), SBox, PX(7) + 300, PY, rotZ: 1));
        // NS-8
        Seed(8, 0x980);
        FormKey I8 = Mk(0x8B8), I8b = Mk(0x8B9);
        m.Temp(m.Inside(I8), R(Mk(0x985), SBox, 0, 0, disabled: true));                           // E8p
        m.Temp(m.Inside(I8), R(Mk(0x986), SBox, 10, 0, parent: Mk(0x98A), opposite: true));       // E8q -> E8r, opposite
        m.Temp(m.Inside(I8b), R(Mk(0x98A), SBox, 0, 0, disabled: true));                          // E8r
        m.Temp(m.Inside(I8), R(Mk(0x987), SBox, 20, 0));                                          // E8x, deleted by B
        b.Temp(b.Inside(I8), R(Mk(0x987), SBox, 0, 0, deleted: true, placement: false));
        m.Temp(m.Inside(I8), R(Mk(0x988), SBox, 30, 0, parent: Mk(0x989)));                       // E8y -> E8z
        m.Temp(m.Inside(I8b), R(Mk(0x989), SBox, 10, 0, parent: Mk(0x988)));                      // E8z -> E8y
        m.Temp(m.At(80, 0), R(Mk(0x981), SBox, PX(8) + 300, PY, parent: Mk(0x985)));
        m.Temp(m.At(80, 0), R(Mk(0x982), SBox, PX(8) + 400, PY, parent: Mk(0x986)));
        m.Temp(m.At(80, 0), R(Mk(0x983), SBox, PX(8) + 500, PY, parent: Mk(0x987)));
        m.Temp(m.At(80, 0), R(Mk(0x984), SBox, PX(8) + 600, PY, parent: Mk(0x988)));
        // NS-9
        Seed(9, 0x990); m.Temp(m.At(90, 0), R(Mk(0x991), SBox, PX(9) + 200, PY)); a.Temp(a.At(90, 0), R(new FormKey(A, 0x901), SBox, PX(9) + 100, PY));
        // NS-10
        FormKey I10 = Mk(0x8C0);
        m.Temp(m.Inside(I10), R(Mk(0x9A0), SBox, 0, 0)); m.Temp(m.At(100, 20), R(Mk(0x9A1), SBox, PX(10), Far(10)));
        c.Temp(c.Inside(I10), R(Mk(0x9A1), SBox, 50, 0));
        // NS-14
        Seed(14, 0x9E0);
        m.Temp(m.At(140, 0), R(Mk(0x9E1), SBox, PX(14) + 300, PY)); c.Temp(c.At(140, 0), R(Mk(0x9E1), SBox2, PX(14) + 300, PY));
        m.Temp(m.At(140, 0), R(Mk(0x9E2), BX, PX(14) + 400, PY)); m.Temp(m.At(140, 0), R(Mk(0x9E3), BM, PX(14) + 500, PY));
        // NS-15
        Seed(15, 0x9F0);
        a.Temp(a.At(150, 0), R(new FormKey(A, 0x902), SBox, PX(15) + 300, PY)); a.Temp(a.At(151, 0), R(new FormKey(A, 0x902), SBox, PX(15) + 300, PY));
        // NS-16
        Seed(16, 0x9A8); m.Temp(m.At(160, 0), R(Mk(0x9A9), SBox, PX(16) + 300, PY));
        c.Temp(c.At(160, 0), R(Mk(0x9A8), SBox, PX(16), PY, deleted: true));
        return Write(Path.Combine(root, "ns-main"), new[] { m, a, b, c });
    }

    static readonly ModKey BosM = new("NsBosM", ModType.Master), AbsM = new("NsAbs", ModType.Master);

    static Fixture Bos(string root)
    {
        var m = New(BosM, BosM);
        FormKey K(uint id) => new(BosM, id);
        m.Mod.Statics.Add(new Static(K(0x801), Rel) { EditorID = "NsBosBox", Model = new Model { File = "meshes\\ns\\box.nif" } });
        m.Mod.Statics.Add(new Static(K(0x802), Rel) { EditorID = "NsBosShifted", Model = new Model { File = "meshes\\ns\\box.nif" } });
        void Seed(int n, uint id) => m.Temp(m.At(10 * n, 0), R(K(id), K(0x801), PX(n), PY));
        Seed(1, 0x910); m.Temp(m.At(10, 20), R(K(0x911), K(0x801), PX(1), 20 * 4096 + 10));
        Seed(2, 0x920); m.Temp(m.At(18, 0), R(K(0x921), K(0x802), PX(2) - 2 * 4096, PY));
        Seed(3, 0x930); m.Temp(m.Inside(K(0x8B3)), R(K(0x935), K(0x801), 0, 0, disabled: true)); m.Temp(m.At(30, 0), R(K(0x931), K(0x801), PX(3) + 300, PY, parent: K(0x935)));
        m.Temp(m.At(30, 0), R(K(0x932), K(0x801), PX(3) + 500, PY));                               // K13c, no parent
        string ini = "[Transforms]\n"
                   + FormattableString.Invariant($"0x000911~NsBosM.esm|posA({PX(1) + 300:0.00},{PY + 300:0.00},0.00)\n")
                   + "0x000802~NsBosM.esm|posR(5000,0,0)\n"
                   + "0x000935~NsBosM.esm|flagsC(0x800)\n";
        return Write(Path.Combine(root, "ns-bos"), new[] { m }, ini);
    }

    static Fixture Absolute(string root)
    {
        var m = New(AbsM, AbsM);
        FormKey K(uint id) => new(AbsM, id);
        m.Mod.Statics.Add(new Static(K(0x801), Rel) { EditorID = "NsAbsBox", Model = new Model { File = "meshes\\ns\\box.nif" } });
        m.Temp(m.At(10, 0), R(K(0x910), K(0x801), PX(1), PY)); m.Temp(m.At(10, 0), R(K(0x911), K(0x801), PX(1) + 300, PY));
        return Write(Path.Combine(root, "ns-abs"), new[] { m }, "[Transforms]\n0x000801~NsAbs.esm|posA(0.00,0.00,0.00)\n");
    }

    // ---- the two indexes and their scope files --------------------------------------------------------------------
    static TriangleSoup Box(float h)
    {
        var v = new Vector3[8];
        for (int i = 0; i < 8; i++) v[i] = new Vector3((i & 1) == 0 ? -h : h, (i & 2) == 0 ? -h : h, (i & 4) == 0 ? 0 : 2 * h);
        int[] f = { 0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5 };
        return new TriangleSoup(v, f);
    }

    /// <summary>The scope written over <paramref name="idx"/> with the probe's own candidate rules (NudgeJudge) and a fixture
    /// geometry: a model path naming "none" has no shape, "box2" is a 20-unit box, any other a 10-unit box.</summary>
    static byte[] ScopeBytes(OverlapIndex idx, IReadOnlyList<FormKey> seeds, IReadOnlyList<string> paths, string file)
    {
        var soups = new Dictionary<string, TriangleSoup?>(StringComparer.OrdinalIgnoreCase);
        TriangleSoup? SoupOf(FormKey b)
        {
            if (!idx.BaseMesh.TryGetValue(b, out var path)) return null;
            if (!soups.TryGetValue(path, out var s)) soups[path] = s = path.Contains("none", StringComparison.OrdinalIgnoreCase) ? null : Box(path.Contains("box2", StringComparison.OrdinalIgnoreCase) ? 20 : 10);
            return s;
        }
        (TriangleSoup?, char, string?) Geometry(FormKey b) => SoupOf(b) is { } s ? (s, 'm', null) : (null, '-', "fixture: no shape");
        var arms = new EnableArms(idx);
        var pop = EnablePopulation.Of(arms.WinnerRawFacts, EnablePopulation.BaselineStateName);
        var enabledOf = pop.Predicate;
        bool Gates(SurfaceOverlapCandidate c, CandidateSkips s) => NudgeJudge.StateGate(idx, arms, PopulationMode.LoadTime, c, s);
        string Name(int p) => p == paths.Count ? BosApplyReport.PseudoPluginName : Path.GetFileName(paths[p]);
        var scope = NudgeJudge.ScopeOver(seeds, idx, include => NudgeJudge.Candidates(idx, Geometry, Obstructing, enabledOf, _ => false, Gates, include),
                                         _ => false, Name, k => NudgeJudge.NoGeometry(idx, k, enabledOf, Obstructing, _ => false, SoupOf), "fixture order");
        scope.Write(file);
        return File.ReadAllBytes(file);
    }

    sealed record Pair(byte[] Whole, byte[]? Fed, string? FellBack, NudgeScope WholeScope, string FedLine);

    /// <summary>The whole-order index (Ingest, then the swapper as Program.cs applies it) against the fed one (the same calls
    /// in the same order as Program.cs makes them under --nudge-scope with the world read on).</summary>
    static Pair Run(string root, Fixture f, string name, params FormKey[] seeds)
    {
        int n = f.Paths.Count;
        var whole = new OverlapIndex { Bos = new BosFormIndex() };
        var light = new List<(ModKey, bool)>();
        for (int p = 0; p < n; p++)
        {
            using var mod = SkyrimMod.CreateFromBinaryOverlay(f.Paths[p], Rel);
            light.Add((mod.ModKey, BosHook.IsLight(mod)));
            whole.Ingest(p, mod);
        }
        whole.Bos!.SetLoadOrder(light);
        BosHook.Apply(whole, BosHook.Load(f.Roots, whole.Bos), n);
        var wholeFile = Path.Combine(root, name + "-whole.bin");
        var wholeBytes = ScopeBytes(whole, seeds, f.Paths, wholeFile);

        var feed = NudgeScopeFeed.Open(f.Paths, f.Cache);
        var fed = new OverlapIndex { Bos = new BosFormIndex() };
        bool inis = BosHook.Active(f.Roots);
        light.Clear();
        for (int p = 0; p < n; p++)
        {
            using var mod = SkyrimMod.CreateFromBinaryOverlay(f.Paths[p], Rel);
            light.Add((mod.ModKey, BosHook.IsLight(mod)));
            if (inis) feed.FillBos(fed.Bos!, p, mod);
        }
        fed.Bos!.SetLoadOrder(light);
        var layer = BosHook.Load(f.Roots, fed.Bos);
        var fell = feed.Populate(fed, layer, n, seeds);
        if (fell is not null) return new Pair(wholeBytes, null, fell, NudgeScope.Read(wholeFile), feed.Describe());
        BosHook.Apply(fed, layer, n);
        feed.FillBases(fed);
        var fedBytes = ScopeBytes(fed, seeds, f.Paths, Path.Combine(root, name + "-fed.bin"));
        return new Pair(wholeBytes, fedBytes, null, NudgeScope.Read(wholeFile), feed.Describe());
    }

    static bool Same(Pair p) => p.Fed is not null && p.Whole.AsSpan().SequenceEqual(p.Fed);
    static string Said(Pair p) => p.FellBack is { } why ? "fell back: " + why
        : $"whole {p.Whole.Length} bytes, {p.WholeScope.Entries.Count} entries, {p.WholeScope.NoGeometry.Count} shapeless; fed {p.Fed!.Length} bytes" + (Same(p) ? ", equal" : ", DIFFER");

    public static void Run(ProbeSelfTest t)
    {
        string root = Path.Combine(t.Root, "nudge-feed");
        var main = Main(root);
        bool Has(Pair p, FormKey k) => p.WholeScope.Find(k.ToString()) is not null;
        bool Shapeless(Pair p, FormKey k) => p.WholeScope.NoGeometry.Any(x => x.Key == k.ToString());
        void Case(string title, Pair p, bool premise, string premiseSaid)
            => t.Check(title, premise && Same(p), (premise ? "" : "PREMISE FAILS (" + premiseSaid + "); ") + Said(p));

        var p1 = Run(root, main, "ns1", Mk(0x910));
        Case("NS-1 a reference filed in a far grid cell but standing in the seed's squares is in the fed scope (C2)", p1, Has(p1, Mk(0x911)), "K1b not in the whole scope");
        var p2 = Run(root, main, "ns2", Mk(0x920));
        Case("NS-2 a persistent reference standing in the squares is in, one standing elsewhere is not (C2)", p2, Has(p2, Mk(0x921)) && !Has(p2, Mk(0x922)), "K2b in, K2c out");
        var p3 = Run(root, main, "ns3", Mk(0x930));
        Case("NS-3 a reference of an exterior cell with no grid, standing in the squares, is in (C2)", p3, Has(p3, Mk(0x931)), "K3b in");
        var p4 = Run(root, main, "ns4", Mk(0x940));
        Case("NS-4 a reference a later plugin moved out of the squares is not in (C4)", p4, !Has(p4, Mk(0x941)) && Has(p4, Mk(0x942)), "K4b out, K4c in");
        var p5 = Run(root, main, "ns5", Mk(0x950));
        Case("NS-5 a reference moved in by A and repeated by B is in, responsible A (C4)", p5, p5.WholeScope.Find(Mk(0x951).ToString())?.Plugin == 1, "K5b in with plugin 1");
        var p6 = Run(root, main, "ns6", Mk(0x960));
        Case("NS-6 a deletion with no placement filed far takes the entry out but keeps the no-geometry row; a restoration puts it back (C4)", p6,
             !Has(p6, Mk(0x961)) && Shapeless(p6, Mk(0x961)) && Has(p6, Mk(0x962)) && !Has(p6, Mk(0x963)), "K6b no entry but shapeless, K6c in, K6d out");
        var p7 = Run(root, main, "ns7", Mk(0x970));
        Case("NS-7 a later rotation-only override gives the entry its rotation and keeps the earlier plugin (C4)", p7,
             p7.WholeScope.Find(Mk(0x971).ToString()) is { Plugin: 0 } e7 && MathF.Abs(e7.Rot.Z - 1) < 1e-6f, "K7b rot z 1, plugin 0");
        var p8 = Run(root, main, "ns8", Mk(0x980));
        Case("NS-8 enable parents: a disabled parent, a two-step chain with an opposite flag, a deleted parent and a cycle (C5)", p8,
             !Has(p8, Mk(0x981)) && Has(p8, Mk(0x982)) && !Has(p8, Mk(0x983)), "K8b out, K8c in, K8d out");
        var p9 = Run(root, main, "ns9", Mk(0x990));
        var keys9 = p9.WholeScope.Entries.Select(e => e.Key).ToList();
        Case("NS-9 entries come in the load order's walk order, not key order (section 3)", p9,
             keys9.Count >= 3 && !keys9.SequenceEqual(keys9.OrderBy(k => k, StringComparer.Ordinal)), string.Join(", ", keys9));
        var p10 = Run(root, main, "ns10", Mk(0x9A0));
        Case("NS-10 an interior seed: a reference a later plugin moved into the interior is in (C3, C4)", p10, Has(p10, Mk(0x9A1)), "K10b in");
        var p14 = Run(root, main, "ns14", Mk(0x9E0));
        Case("NS-14 base facts: a later base swap, a later model with no shape, a later marker flag", p14,
             p14.WholeScope.Find(Mk(0x9E1).ToString())?.Base == SBox2.ToString() && Shapeless(p14, Mk(0x9E2)) && !Has(p14, Mk(0x9E3)) && !Shapeless(p14, Mk(0x9E3)),
             "K14b base SBox2, K14c shapeless, K14d neither");
        var p15 = Run(root, main, "ns15", Mk(0x9F0));
        t.Check("NS-15 a reference a plugin holds twice makes the fed read fall back, in one sentence naming it (C9)",
                p15.FellBack is { } w15 && w15.Contains(new FormKey(A, 0x902).ToString()), Said(p15));
        var p16 = Run(root, main, "ns16", Mk(0x9A8), Mk(0xFFF0));
        Case("NS-16 a seed deleted with its placement kept still counts as placed; a seed nothing holds does not", p16,
             p16.WholeScope.Seeds.SequenceEqual(new[] { Mk(0x9A8).ToString() }) && Has(p16, Mk(0x9A9)), string.Join(", ", p16.WholeScope.Seeds));

        var bos = Bos(root);
        FormKey Kb(uint id) => new(BosM, id);
        var p11 = Run(root, bos, "ns11", Kb(0x910));
        Case("NS-11 a swapper line by reference with an absolute position brings a far reference in (C6)", p11, Has(p11, Kb(0x911)), "K11b in");
        var p12 = Run(root, bos, "ns12", Kb(0x920));
        Case("NS-12 a swapper line by base shifting 5000 units brings a reference in from two squares west (C7)", p12, Has(p12, Kb(0x921)), "K12b in");
        var p13 = Run(root, bos, "ns13", Kb(0x930));
        Case("NS-13 a swapper line clearing a far enable parent's disabled flag brings its child in (C5 under BosHook.Apply)", p13,
             Has(p13, Kb(0x931)) && Has(p13, Kb(0x932)), "K13b in, K13c in");
        var abs = Absolute(root);
        var p17 = Run(root, abs, "ns17", new FormKey(AbsM, 0x910));
        t.Check("NS-17 a swapper line giving a base an absolute position makes the fed read fall back, in one sentence (C8)",
                p17.FellBack is { } w17 && w17.Contains("absolute", StringComparison.OrdinalIgnoreCase), Said(p17));
    }
}
