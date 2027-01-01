using HarnessShared;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using F = HarnessShared.WaterFixture;
using O = HarnessShared.BoundaryOrder;

// waterprobe --self-test: _shared/CellBoundaryFixture.cs WaterFixture written (PD_FIXTURE_KEEP keeps it for a probe run),
// then the probe's own decisions over it (WaterFindings.cs), each against an answer worked out by hand from the fixture's
// table (proofprobe checks the per-cell verdicts the answers rest on). Arm 1 is the nine-plugin order; arm 2 adds the patch
// WfFix.esp, which puts C20's water back. eps 0.5 u, visible floor 5%.
static class WaterSelfTest
{
    const float Eps = 0.5f, MinVisible = 0.05f;

    public static int Run() => ProbeSelfTest.Run("waterprobe", "WaterFixture through the water decisions (WaterFindings)", t =>
    {
        var w = WaterFixture.Write(t.Root);
        t.Check("PD2-F0 the fixture writes the nine-plugin order and the patch WfFix.esp",
                w.Order.Count == 9 && w.Order.Append(w.Fix).All(File.Exists), string.Join(", ", w.Order.Append(w.Fix).Select(Path.GetFileName)));

        var (idx1, ext1, byKey1) = Judge(w.Order.ToList());
        string Water(string? k) => k ?? "default";
        var missing = WaterFindings.Missing(ext1).Select(r => Name(r.Cell.Key)).OrderBy(x => x, StringComparer.Ordinal).ToList();
        t.Check("PD2-W5 missing water is exactly C20 (HasWater cleared over a visible sea); C60's nulled link is not",
                missing.SequenceEqual(new[] { "C20" }), string.Join(", ", missing));

        var pass = WaterFindings.Seams(ext1, idx1, byKey1, Eps); var seams = pass.Rows;
        var rows = WaterFindings.SeamRows(seams).ToList();
        string Pair(SeamRow s) => $"{Name(s.A.Cell.Key)}|{Name(s.B.Cell.Key)}";
        var got = rows.Select(Pair).OrderBy(x => x, StringComparer.Ordinal).ToList();
        // C10|C20 is not one: C20 has no water, so nothing meets there (its loss is the missing-water row).
        t.Check("PD2-W2 the seam rows are exactly C00|C01, C00|C10, C60|C70 (Inherited and Joined pairs are not rows)",
                got.SequenceEqual(new[] { "C00|C01", "C00|C10", "C60|C70" }), string.Join(", ", got)
                + "; all pairs: " + string.Join(", ", seams.Select(s => $"{Pair(s)} {s.Verdict}")));
        t.Check("PD2-W4 every seam row is still apart under the winner: Physical Holds",
                rows.Count > 0 && rows.All(s => s.Physical == PhysicalState.Holds), string.Join(", ", rows.Select(s => $"{Pair(s)} {s.Physical}")));
        string Who(string pair) => rows.FirstOrDefault(s => Pair(s) == pair) is { } s ? $"{Name(WaterFindings.Attribute(s).Attributed.Cell.Key)} by {idx1.PluginName(s.By)}" : "absent";
        t.Check("PD2-W1 C00|C10: Port put old water back in C10, so the row names C10 and Port", Who("C00|C10") == "C10 by Port.esp", Who("C00|C10"));
        t.Check("PD2-W1 C60|C70: Port changed both, so the row names side A, C60", Who("C60|C70") == "C60 by Port.esp", Who("C60|C70"));
        t.Check("PD2-W1 C00|C01: WaterMod changed C01 and Later only copied it, so the row names C01 and WaterMod", Who("C00|C01") == "C01 by WaterMod.esp", Who("C00|C01"));

        // Arm 2 re-measures arm 1's rows, shaped as the emit writes them.
        var baseRows = new List<Conflict>();
        foreach (var r in WaterFindings.Missing(ext1))
            baseRows.Add(new Conflict("WATER-MISSING", "truth", "winner", Name(r.Cell.Key), new List<ConflictRecord> { new(r.Cell.Key.ToString(), "cell", null) }));
        foreach (var s in rows)
        {
            var (a, o) = WaterFindings.Attribute(s);
            baseRows.Add(new Conflict("WATER-SEAM", "other", "attributed", Pair(s),
                new List<ConflictRecord> { new(a.Cell.Key.ToString(), "cell", null) }, new List<ConflictRecord> { new(o.Cell.Key.ToString(), "cell", null) }));
        }
        var (_, _, byKey2) = Judge(w.Order.Append(w.Fix).ToList());
        var preds = WaterFindings.Predicates(baseRows, byKey2, Eps, Water);
        PhysicalState? P(string kind, FormKey k) => preds.FirstOrDefault(x => x.Kind == kind && x.FormKey == k.ToString())?.Physical;
        t.Check("PD2-W3 under WfFix: C20 forwards Update's water again, visible, so its WATER-MISSING row reads Gone",
                P("WATER-MISSING", F.C(2)) == PhysicalState.Gone, $"{P("WATER-MISSING", F.C(2))}");
        t.Check("PD2-W3 under WfFix: the seam rows naming C10 still read Holds (C10 still reverted)",
                preds.Where(x => x.Kind == "WATER-SEAM").All(x => x.Physical == PhysicalState.Holds) && preds.Count(x => x.Kind == "WATER-SEAM") == rows.Count,
                string.Join(", ", preds.Where(x => x.Kind == "WATER-SEAM").Select(x => $"{x.FormKey} {x.Physical}")));

        HeightlessWinner(t);
        GridlessCell(t);
        PartialWorldspace(t);
        PartialCell(t);
        WhoTookTheWater(t);
        Gaps(t);
        UnreadIsNotRepaired(t);
    });

    static readonly string[] M0 = { "Skyrim.esm" }, MP = { "Skyrim.esm", "Port.esp" };
    static SkyrimMod Mod(string name, string[] masters, params Cell[] cells) => O.Plugin(name, masters, O.Sea, cells);
    static readonly Func<int, Landscape> Bed = O.Ground(-15000), Shore = O.Ground(0);
    /// <summary>Three neighbouring cells of river at -14000 over a bed at -15000, or over ground at 0 that hides it.</summary>
    static SkyrimMod Sky(Func<int, Landscape>? ground = null) => Mod("Skyrim.esm", Array.Empty<string>(), Enumerable.Range(0, 3).Select(x => O.Cell(x, ground: ground ?? Bed)).ToArray());
    static SkyrimMod Port(string name = "Port.esp", string[]? masters = null) => Mod(name, masters ?? M0, O.Cell(1, water: false));

    static string Rows(CellBoundaryIndex idx, List<Row> ext, Dictionary<FormKey, Row> byKey, List<string>? said = null)
    {
        var l = new List<string>();
        foreach (var r in WaterFindings.Missing(ext)) { l.Add($"{r.Cell.EditorId} gone: {idx.PluginName(r.J.Loss!.Owner)} x {idx.PluginName(r.J.Loss.By)}"); said?.Add(WaterFindings.MissingSentence(r, c => c.EditorId!, idx.PluginName)); }
        foreach (var s in WaterFindings.SeamRows(WaterFindings.Seams(ext, idx, byKey, Eps).Rows))
        { l.Add($"{s.A.Cell.EditorId}|{s.B.Cell.EditorId} seam: {idx.PluginName(idx.WaterOwner(WaterFindings.Attribute(s).Other.Cell))} x {idx.PluginName(s.By)}"); said?.Add(WaterFindings.SeamSentence(s, c => c.EditorId!, idx.PluginName, k => k ?? "default", Eps)); }
        return string.Join("; ", l);
    }

    /// <summary>One order per case: which rows there are, and the two plugins each names (whose water, and who took it).</summary>
    static void WhoTookTheWater(ProbeSelfTest t)
    {
        int n = 0;
        void Case(string what, string want, string? words, params SkyrimMod[] mods)
        {
            var (idx, ext, byKey) = Judge(O.Write(t.Root, $"who{n++}", mods));
            var said = new List<string>(); string got = Rows(idx, ext, byKey, said);
            t.Check(what, got == want && (words is null || said.Any(s => s.Contains(words))), (got == "" ? "no row" : got) + " | " + string.Join(" ", said));
        }
        const string Gone = "C1 gone: Skyrim.esm x Port.esp";
        Case("W1 control: Port turns C1's water off", Gone, "Port.esp turns off the cell's water.", Sky(), Port());
        Case("W1 a later plugin that copies the change is not blamed", Gone, null, Sky(), Port(), Port("Fwd.esp", MP));
        Case("W2 Occlusion.esp copying the loss does not hide it: Port is named", Gone, null, Sky(), Port(), Port("Occlusion.esp", MP));
        Case("W2 Occlusion.esp making the loss itself is named", "C1 gone: Skyrim.esm x Occlusion.esp", null, Sky(), Port("Occlusion.esp"));
        var wm = Port(); wm.Waters.Add(new Water(O.SeaWater, SkyrimRelease.SkyrimSE) { EditorID = "Sea" });
        Case("W3 a mod that also edits a water type gets no pass", Gone, null, Sky(), wm);
        var many = Mod("Skyrim.esm", Array.Empty<string>(), Enumerable.Range(0, 12).Select(x => O.Cell(x, ground: Bed)).ToArray());
        var own = new FormKey(ModKey.FromNameAndExtension("Port.esp"), 0x801);
        var big = Mod("Port.esp", M0, Enumerable.Range(0, 12).Select(x => O.Cell(x, water: x != 1, type: own)).ToArray()); big.Waters.Add(new Water(own, SkyrimRelease.SkyrimSE));
        Case("W3 nor does one with its own water on more than ten cells", Gone, null, many, big);
        SkyrimMod Retype() => Mod("WaterMod.esp", M0, Enumerable.Range(0, 3).Select(x => O.Cell(x, type: O.SeaWater)).ToArray());
        Case("W4 a plugin that puts Skyrim's water back in the middle of a water mod's is named on both borders",
             "C0|C1 seam: WaterMod.esp x Old.esp; C1|C2 seam: WaterMod.esp x Old.esp", "different water types", Sky(), Retype(), Mod("Old.esp", M0, O.Cell(1)));
        {
            var (idx, _, byKey) = Judge(O.Write(t.Root, "putback", Sky(), Retype(), Mod("Old.esp", M0, O.Cell(1))));
            t.Check("W4 and its cell reads as reverted, not as unchanged", byKey[O.C(1)].Verdict == WaterVerdict.Reverted, $"{byKey[O.C(1)].Verdict} by {idx.PluginName(byKey[O.C(1)].Changer)}");
        }
        Case("W5 water turned off on both sides is two losses and no border seam", "C0 gone: Skyrim.esm x Port.esp; C1 gone: Skyrim.esm x Port.esp", null,
             Sky(), Mod("Port.esp", M0, O.Cell(0, water: false), O.Cell(1, water: false)));
        Case("W6 a different water type 14,000 u under the ground is no seam", "", null, Sky(Shore), Mod("ModA.esp", M0, O.Cell(1, type: O.SeaWater)));
        Case("W6 control: the same change where the water shows is one on each side", "C0|C1 seam: Skyrim.esm x ModA.esp; C1|C2 seam: Skyrim.esm x ModA.esp", null, Sky(), Mod("ModA.esp", M0, O.Cell(1, type: O.SeaWater)));
        Case("W9 ground raised over unchanged water", "C1 gone: Skyrim.esm x ModA.esp", "raises the ground above the water", Sky(), Mod("ModA.esp", M0, O.Cell(1, ground: Shore)));
        Case("W9 ground raised, still under the water: no row", "", null, Sky(), Mod("ModA.esp", M0, O.Cell(1, ground: O.Ground(-14100))));
        SkyrimMod Defer() => Mod("Skyrim.esm", Array.Empty<string>(), O.Cell(0, ground: Bed), O.Cell(1, height: float.MaxValue, ground: Bed));
        Case("W10 a mod that raises the worldspace's default height is named, not Skyrim on both sides", "C0|C1 seam: Skyrim.esm x ModA.esp", "-14000 on one side and -13500",
             Defer(), O.Plugin("ModA.esp", M0, -13500f));
        Case("W10 a mod that lowers it under the ground", "C1 gone: Skyrim.esm x ModA.esp; C0|C1 seam: Skyrim.esm x ModA.esp", "worldspace's default water height from -14000 to -16000", Defer(), O.Plugin("ModA.esp", M0, -16000f));
        Case("XCLW -2,147,483,648 with the water flag on is missing water", "C1 gone: Skyrim.esm x ModA.esp", "reads as no water", Sky(), Mod("ModA.esp", M0, O.Cell(1, height: O.NoSurface)));
        // Codex: the ground at -15,000 and the water at -14,000. At -14,500 it still shows (a seam); at -16,000 it is gone.
        foreach (var name in new[] { "ModA.esp", "CC Harbour Fix.esp" })
        {
            Case($"CC {name} lowering C1's water to -16,000", $"C1 gone: Skyrim.esm x {name}; C0|C1 seam: Skyrim.esm x {name}; C1|C2 seam: Skyrim.esm x {name}", null, Sky(), Mod(name, M0, O.Cell(1, height: -16000f)));
            Case($"CC {name} lowering it to -14,500", $"C0|C1 seam: Skyrim.esm x {name}; C1|C2 seam: Skyrim.esm x {name}", null, Sky(), Mod(name, M0, O.Cell(1, height: -14500f)));
        }
        Case("CC a published Creation Club plugin is the base game: no row", "", null, Sky(), Mod("ccBGSSSE001-Fish.esm", M0, O.Cell(1, height: -16000f)));
    }

    /// <summary>W7: cells and borders that cannot be measured are counted by reason and never called missing or clear.</summary>
    static void Gaps(ProbeSelfTest t)
    {
        string Count(string name, params SkyrimMod[] mods)
        {
            var (idx, ext, byKey) = Judge(O.Write(t.Root, name, mods)); var pass = WaterFindings.Seams(ext, idx, byKey, Eps);
            return $"rows {Rows(idx, ext, byKey)}; borders {pass.Judged}, not judged {string.Join(" ", pass.Unjudged.Select(u => $"{u.Key} {u.Value}"))}; cells {string.Join(" ", ext.Where(r => r.Cell.HasGrid).Select(r => r.Physical))}";
        }
        string got = Count("gap-height", O.Plugin("Skyrim.esm", Array.Empty<string>(), null, O.Cell(0, ground: Bed), O.Cell(1, height: float.MaxValue, ground: Bed)));
        t.Check("W7 a cell whose default height no record states: not missing, and its border is counted as not judged",
                got == "rows ; borders 0, not judged NoWaterHeight 1; cells Gone Unmeasured", got);
        got = Count("gap-ground", Sky(), Mod("ModA.esp", M0, O.Cell(1, type: O.SeaWater, ground: O.Unreadable)));
        // C1's own ground cannot be read, but the water shows over C0's and C2's, so both borders are still judged.
        t.Check("W7 unreadable ground on one side of a border that shows on the other is still a seam; the cell is unmeasured",
                got == "rows C0|C1 seam: Skyrim.esm x ModA.esp; C1|C2 seam: Skyrim.esm x ModA.esp; borders 2, not judged ; cells Gone Unmeasured Gone", got);
        got = Count("gap-both", Sky(Shore), Mod("ModA.esp", M0, O.Cell(1, type: O.SeaWater, ground: O.Unreadable)));
        t.Check("W7 with the other side under the ground, both borders are counted as not judged",
                got == "rows ; borders 0, not judged NoReadableGround 2; cells Gone Unmeasured Gone", got);
        var twin = O.Cell(3, ground: Bed); twin.Grid!.Point = new P2Int(1, 0);
        got = Count("gap-twin", Mod("Skyrim.esm", Array.Empty<string>(), O.Cell(0, ground: Bed), O.Cell(1, ground: Bed), O.Cell(2, ground: Bed), twin));
        t.Check("W7 two records on one grid square: its two borders are each counted once", got.Contains("borders 0, not judged DuplicateCell 2"), got);
    }

    /// <summary>W8: water that cannot be measured under the changed order credits nothing as repaired.</summary>
    static void UnreadIsNotRepaired(ProbeSelfTest t)
    {
        List<Conflict> Emit((CellBoundaryIndex Idx, List<Row> Ext, Dictionary<FormKey, Row> ByKey) w)
        {
            var l = WaterFindings.Missing(w.Ext).Select(r => new Conflict("WATER-MISSING", "a", "b", "", new List<ConflictRecord> { new(r.Cell.Key.ToString(), "cell", null, r.Physical) })).ToList();
            foreach (var s in WaterFindings.SeamRows(WaterFindings.Seams(w.Ext, w.Idx, w.ByKey, Eps).Rows))
            {
                var (a, o) = WaterFindings.Attribute(s);
                l.Add(new Conflict("WATER-SEAM", "a", "b", "", new List<ConflictRecord> { new(a.Cell.Key.ToString(), "cell", null, s.Physical) }, new List<ConflictRecord> { new(o.Cell.Key.ToString(), "cell", null) }));
            }
            return l;
        }
        int n = 0;
        void Case(string what, string want, SkyrimMod[] before, params SkyrimMod[] later) => Swap(what, want, before, before.Concat(later).ToArray());
        void Swap(string what, string want, SkyrimMod[] before, SkyrimMod[] after)
        {
            var file = new ConflictFile("waterprobe", "test", "now", Emit(Judge(O.Write(t.Root, $"credit{n}-base", before))));
            var w = Judge(O.Write(t.Root, $"credit{n++}-changed", after));
            var credit = DifferentialRows.Credit(file, file with { Conflicts = Emit(w), Predicates = WaterFindings.Predicates(file.Conflicts, w.ByKey, Eps, k => k ?? "default") });
            string got = string.Join(" ", credit.Before.Keys.Select(k => credit.Outcome[k]).Distinct());
            t.Check(what, got == want, got + ": " + string.Join(" ", credit.Predicates.Values.Select(p => p.Detail)));
        }
        var lost = new[] { Sky(), Port() };
        Case("W8 control: a patch that puts the water back is credited as a repair", "Repaired", lost, Mod("Fix.esp", MP, O.Cell(1)));
        Case("W8 the patch under a winner whose landscape cannot be read: unmeasured", "Unmeasured", lost, Mod("Fix.esp", MP, O.Cell(1, ground: O.Unreadable)));
        Case("W8 the patch under a winner that declares no ground: unmeasured", "Unmeasured", lost, Mod("Fix.esp", MP, O.Cell(1, ground: O.Land)));
        Case("W8 Occlusion.esp copying the loss: the row still stands", "Unchanged", lost, Port("Occlusion.esp", MP));
        var buried = new[] { Mod("Skyrim.esm", Array.Empty<string>(), O.Cell(0, ground: Bed), O.Cell(1, ground: Bed)), Mod("ModA.esp", M0, O.Cell(1, type: O.SeaWater)) };
        Case("W8 a seam whose ground can no longer be read on either side: unmeasured", "Unmeasured", buried,
             Mod("Broken.esp", new[] { "Skyrim.esm", "ModA.esp" }, O.Cell(0, ground: O.Unreadable), O.Cell(1, type: O.SeaWater, ground: O.Unreadable)));

        // Codex: Skyrim's water has no landscape under it, Bed.esp adds ground at -15,000 and Port.esp turns the water off.
        var bare = Mod("Skyrim.esm", Array.Empty<string>(), O.Cell(1)); var bed = Mod("Bed.esp", M0, O.Cell(1, ground: Bed)); var broken = Mod("Broken.esp", M0, O.Cell(1, ground: O.Unreadable));
        var off = new[] { bare, bed, Port() };
        var (idx, ext, byKey) = Judge(O.Write(t.Root, "bare-off", off)); string rows = Rows(idx, ext, byKey);
        t.Check("W8 water over Bed's ground, turned off by Port: one loss", rows == "C1 gone: Skyrim.esm x Port.esp", rows);
        Swap("W8 without Bed and Port there is no ground to measure: unmeasured", "Unmeasured", off, new[] { bare });
        Swap("W8 a landscape that cannot be read in their place: unmeasured", "Unmeasured", off, new[] { bare, broken });
        Swap("W8 control: with Bed alone the water shows again: a repair", "Repaired", off, new[] { bare, bed });
        foreach (var (what, want, order) in new[] { ("Skyrim's water with no landscape is clean in a scan", PhysicalState.Gone, new[] { bare }),
                                                    ("the same cell under a landscape that cannot be read is not assessed", PhysicalState.Unmeasured, new[] { bare, broken }) })
        {
            var w = Judge(O.Write(t.Root, $"bare-{want}", order)); var r = w.ByKey[O.C(1)];
            t.Check("W8 " + what, r.Physical == want && Rows(w.Idx, w.Ext, w.ByKey) == "", $"{r.Physical}: {r.MissingWhy}");
        }
    }

    /// <summary>A CELL override flagged partial form (0x4000) by a plugin that does not define the cell does not win, and
    /// its water is not read: the winner is the latest unflagged copy. Measured on SkyrimSE 1.7.104 (2026-11-30,
    /// `C:/hc-runs/2026-11-30-partial-form-ingame/RESULT.md`) for an ordinary exterior, non-persistent cell whose
    /// flagged override sets its water height to -13,600 over a cell that defers to the worldspace's -14,000: the water
    /// stayed; the same bytes unflagged moved it. The fixture is that shape. Interior and persistent cells, and the
    /// cell's other fields, follow by extension (not measured).</summary>
    static void PartialCell(ProbeSelfTest t)
    {
        var dir = Path.Combine(t.Root, "pd2-partial-cell"); Directory.CreateDirectory(dir);
        var rel = SkyrimRelease.SkyrimSE;
        var sky = new ModKey("Skyrim", ModType.Master);
        FormKey W = new(sky, 0x800), Top = new(sky, 0x801), C = new(sky, 0x900), Wtr = new(sky, 0x802);
        SkyrimMod Mod(ModKey k, float cellHeight, int cellFlags)
        {
            var m = new SkyrimMod(k, rel);
            if (k == sky) m.Waters.Add(new Water(Wtr, rel) { EditorID = "DefaultWater" });
            // every copy carries the whole worldspace, as the measured plugins did (USSEP's winning copy)
            var ws = new Worldspace(W, rel) { EditorID = "CellWorld" };
            ws.Water = new FormLinkNullable<IWaterGetter>(Wtr);
            ws.LandDefaults = new WorldspaceLandDefaults { DefaultLandHeight = -27000f, DefaultWaterHeight = -14000f };
            ws.TopCell = new Cell(Top, rel) { Flags = default };
            var cell = new Cell(C, rel) { EditorID = "Q00", Flags = Cell.Flag.HasWater, Grid = new CellGrid { Point = new P2Int(0, 0) }, WaterHeight = cellHeight };
            cell.MajorRecordFlagsRaw = cellFlags;
            var blk = new WorldspaceBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellBlock };
            var sub = new WorldspaceSubBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellSubBlock };
            sub.Items.Add(cell); blk.Items.Add(sub); ws.SubCells.Add(blk); m.Worldspaces.Add(ws);
            return m;
        }
        var skyPath = Path.Combine(dir, "Skyrim.esm");
        Mod(sky, float.MaxValue, 0).BeginWrite.ToPath(skyPath).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).Write();
        string Over(string name, float height, int flags)
        {
            var path = Path.Combine(dir, name + ".esp");
            using var skyOv = SkyrimMod.CreateFromBinaryOverlay(skyPath, rel);
            Mod(new ModKey(name, ModType.Plugin), height, flags).BeginWrite.ToPath(path).WithLoadOrder(new[] { skyOv }).Write();
            return path;
        }
        var flagged = Over("FlaggedCell", -13600f, 0x4000);
        var full = Over("FullCell", -13600f, 0);
        var earlier = Over("EarlierCell", -13500f, 0);
        string Read(params string[] overs)
        {
            var (idx, _, byKey) = Judge(new[] { skyPath }.Concat(overs).ToList());
            var c = idx.Cells[C];
            var row = byKey.TryGetValue(C, out var r) ? r : null;
            var stated = string.Join(" ", c.Water.Select(s => idx.PluginName(s.Plugin)));
            return $"winner {idx.PluginName(c.Winner)}, water stated by {stated}; z {row?.J.RWin.Z?.ToString() ?? "?"}";
        }
        var gotOnly = Read(flagged);
        t.Check("PD2-C1 a flagged cell override that is the only override (water height -13600) does not win: Skyrim.esm wins and the cell defers to -14000 (measured 2026-11-30)",
                gotOnly == "winner Skyrim.esm, water stated by Skyrim.esm; z -14000", gotOnly);
        var gotOver = Read(earlier, flagged);
        t.Check("PD2-C2 a flagged cell override above an unflagged one: the unflagged copy wins with its -13500, the flagged -13600 is not read",
                gotOver == "winner EarlierCell.esp, water stated by Skyrim.esm EarlierCell.esp; z -13500", gotOver);
        var gotFull = Read(full);
        t.Check("PD2-C3 control: the same override without the flag wins and moves the water to -13600 (measured 2026-11-30)",
                gotFull == "winner FullCell.esp, water stated by Skyrim.esm FullCell.esp; z -13600", gotFull);
    }

    /// <summary>A worldspace override flagged partial form (record flag 0x4000) by a plugin that does not define the
    /// record states none of its data: the effective worldspace is the latest unflagged copy's. Measured on SkyrimSE
    /// 1.7.104 (2026-11-30, `C:/hc-runs/2026-11-30-partial-form-ingame/RESULT.md`): a flagged Tamriel override that sets
    /// the default water and LOD water heights to -13,800 leaves the sea at -14,000, and the same bytes without the flag
    /// move it to -13,800 (PD2-P3b, PD2-P3c). The EDID-only flagged override of 2026-11-21 (SR Exterior Cities' Tamriel,
    /// `C:/hc-runs/2026-11-21-sw-overnight/ingame/PLAN.md`) still leaves the sea (PD2-P3). An unflagged EDID-only override
    /// gave a default water height of 0 and a sea the body swims in (PD2-P4).</summary>
    static void PartialWorldspace(ProbeSelfTest t)
    {
        var dir = Path.Combine(t.Root, "pd2-partial"); Directory.CreateDirectory(dir);
        var rel = SkyrimRelease.SkyrimSE;
        var sky = new ModKey("Skyrim", ModType.Master);
        FormKey W = new(sky, 0x800), Top = new(sky, 0x801), C = new(sky, 0x900), Wtr = new(sky, 0x802);
        Worldspace World(FormKey k) => new(k, rel) { EditorID = "PartWorld" };
        var skyPath = Path.Combine(dir, "Skyrim.esm");
        {
            var m = new SkyrimMod(sky, rel);
            m.Waters.Add(new Water(Wtr, rel) { EditorID = "DefaultWater" });
            var ws = World(W);
            ws.Water = new FormLinkNullable<IWaterGetter>(Wtr);
            ws.LodWater = new FormLinkNullable<IWaterGetter>(Wtr);
            ws.LodWaterHeight = -14000f;
            ws.LandDefaults = new WorldspaceLandDefaults { DefaultLandHeight = -27000f, DefaultWaterHeight = -14000f };
            ws.TopCell = new Cell(Top, rel) { Flags = default };
            // a sea cell that defers to the worldspace default (no height of its own)
            var cell = new Cell(C, rel) { EditorID = "P00", Flags = Cell.Flag.HasWater, Grid = new CellGrid { Point = new P2Int(0, 0) } };
            var blk = new WorldspaceBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellBlock };
            var sub = new WorldspaceSubBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellSubBlock };
            sub.Items.Add(cell); blk.Items.Add(sub); ws.SubCells.Add(blk); m.Worldspaces.Add(ws);
            m.BeginWrite.ToPath(skyPath).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).Write();
        }
        string Over(string name, int flags, float? carried = null, bool parent = false)
        {
            var path = Path.Combine(dir, name + ".esp");
            var m = new SkyrimMod(new ModKey(name, ModType.Plugin), rel);
            var ws = World(W);
            ws.MajorRecordFlagsRaw = flags;
            if (parent) ws.Parent = new WorldspaceParent { Worldspace = new FormLink<IWorldspaceGetter>(new FormKey(sky, 0x7FF)) };
            if (carried is { } h)
            {
                // the measured plugins' shape: the whole water state carried, the default and LOD water heights changed
                ws.Water = new FormLinkNullable<IWaterGetter>(Wtr);
                ws.LodWater = new FormLinkNullable<IWaterGetter>(Wtr);
                ws.LodWaterHeight = h;
                ws.LandDefaults = new WorldspaceLandDefaults { DefaultLandHeight = -27000f, DefaultWaterHeight = h };
            }
            m.Worldspaces.Add(ws);
            using var skyOv = SkyrimMod.CreateFromBinaryOverlay(skyPath, rel);
            m.BeginWrite.ToPath(path).WithLoadOrder(new[] { skyOv }).Write();
            return path;
        }
        var partial = Over("Partial", 0x4000);
        var full = Over("Full", 0);
        var partialCarried = Over("PartialCarried", 0x4000, -13800f);
        var fullCarried = Over("FullCarried", 0, -13800f);
        var fullChild = Over("FullChild", 0, parent: true);
        string Read(string over)
        {
            var (idx, _, byKey) = Judge(new List<string> { skyPath, over });
            var w = idx.WorldWinner(W);
            var r = byKey.TryGetValue(C, out var row) ? CellBoundaryIndex.Resolve(row.J.Winner, w) : default;
            return $"water {w?.Water ?? "none"}, default {w?.DefaultWaterHeight?.ToString() ?? "unset"}, lod {w?.LodWaterHeight?.ToString() ?? "unset"}; cell P00 z {r.Z?.ToString() ?? "?"}";
        }
        var gotPartial = Read(partial);
        t.Check("PD2-P3 a partial-form worldspace override (EDID only, flag 0x4000; measured 2026-11-21) keeps the earlier water: DefaultWater at -14000, and a deferring cell's surface at -14000",
                gotPartial == $"water {Wtr}, default -14000, lod -14000; cell P00 z -14000", gotPartial);
        var gotPartialCarried = Read(partialCarried);
        t.Check("PD2-P3b a partial-form worldspace override carrying default and LOD water heights -13800 states none of them (measured 2026-11-30): the water stays at -14000",
                gotPartialCarried == $"water {Wtr}, default -14000, lod -14000; cell P00 z -14000", gotPartialCarried);
        var gotFullCarried = Read(fullCarried);
        t.Check("PD2-P3c control: the same override without the flag moves the water to -13800 (measured 2026-11-30)",
                gotFullCarried == $"water {Wtr}, default -13800, lod -13800; cell P00 z -13800", gotFullCarried);
        var gotFull = Read(full);
        t.Check("PD2-P4 a whole-record worldspace override (no flag) with no water fields gives the engine's default water height 0, and a deferring cell's sea at 0 (measured 2026-11-30); its water type is not named (not measured)",
                gotFull == "water none, default 0, lod unset; cell P00 z 0", gotFull);
        var gotChild = Read(fullChild);
        t.Check("PD2-P4b the same override of a worldspace with a parent keeps no default height of its own (a parent's water is not modelled; not measured)",
                gotChild == "water none, default unset, lod unset; cell P00 z ?", gotChild);
    }

    /// <summary>The held-out UME x SR Exterior Cities baseline: waterprobe died (exit 0xE0434352, OverflowException in Rank)
    /// when a worldspace's persistent cell, whose grid is the int.MinValue sentinel, reached the ranked lists. A gridless
    /// cell ranks after every cell with a grid, by either order, and never by its sentinel.</summary>
    static void GridlessCell(ProbeSelfTest t)
    {
        var ws = new FormKey(ModKey.FromNameAndExtension("Skyrim.esm"), 0x3C);
        CellInfo Cell(uint id, int x, int y) => new() { Key = new FormKey(ModKey.FromNameAndExtension("Skyrim.esm"), id), Worldspace = ws, GX = x, GY = y };
        var persistent = Cell(0xD74, int.MinValue, int.MinValue);
        var far = Cell(0x900, -60, 40);
        string Rank(CellInfo c, (int, int)? near)
        {
            try { return WaterFindings.Rank(c, near, false, true).ToString("0"); }
            catch (Exception ex) { return ex.GetType().Name; }
        }
        t.Check("PD2-P1 a persistent cell (no grid) is not a grid position: HasGrid false; a placed cell's true",
                !persistent.HasGrid && far.HasGrid, "");
        t.Check("PD2-P2 a persistent cell ranks after every cell with a grid, by distance from the origin and from --near",
                Rank(persistent, null) == "1000000000" && Rank(persistent, (5, -2)) == "1000000000"
                && double.Parse(Rank(far, null)) < 1e9 && double.Parse(Rank(far, (5, -2))) < 1e9,
                $"persistent {Rank(persistent, null)} / near {Rank(persistent, (5, -2))}; (-60,40) {Rank(far, null)} / near {Rank(far, (5, -2))}");
    }

    /// <summary>SS-2 (water side): Skyrim.esm with one watered cell (0,0) at height 100 over flat land at 0, and Hole.esp
    /// overriding that cell's LAND with one that declares no heights (no VHGT, DATA flag clear). The winner's ground is
    /// not Skyrim's: its visible share is not measured from Skyrim's heights.</summary>
    static void HeightlessWinner(ProbeSelfTest t)
    {
        var dir = Path.Combine(t.Root, "ss2-hole"); Directory.CreateDirectory(dir);
        var rel = SkyrimRelease.SkyrimSE;
        var sky = new ModKey("Skyrim", ModType.Master); var hole = new ModKey("Hole", ModType.Plugin);
        FormKey W = new(sky, 0x800), Top = new(sky, 0x801), C = new(sky, 0x900), L = new(sky, 0xA00);
        SkyrimMod Mod(ModKey k, Landscape land)
        {
            var m = new SkyrimMod(k, rel);
            var ws = new Worldspace(W, rel) { EditorID = "HoleWorld" };
            ws.TopCell = new Cell(Top, rel) { Flags = default };
            var cell = new Cell(C, rel) { EditorID = "H00", Flags = Cell.Flag.HasWater, Grid = new CellGrid { Point = new P2Int(0, 0) }, WaterHeight = 100f, Landscape = land };
            var blk = new WorldspaceBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellBlock };
            var sub = new WorldspaceSubBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellSubBlock };
            sub.Items.Add(cell); blk.Items.Add(sub); ws.SubCells.Add(blk); m.Worldspaces.Add(ws);
            return m;
        }
        var skyPath = Path.Combine(dir, "Skyrim.esm");
        Mod(sky, new Landscape(L, rel) { VertexHeightMap = new LandscapeVertexHeightMap { Offset = 0f, HeightMap = new Array2d<sbyte>(new sbyte[33, 33]) } })
            .BeginWrite.ToPath(skyPath).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).Write();
        var holePath = Path.Combine(dir, "Hole.esp");
        using (var skyOv = SkyrimMod.CreateFromBinaryOverlay(skyPath, rel))
            Mod(hole, new Landscape(L, rel)).BeginWrite.ToPath(holePath).WithLoadOrder(new[] { skyOv }).Write();
        var (idx, _, byKey) = Judge(new List<string> { skyPath, holePath });
        var row = byKey.TryGetValue(C, out var r) ? r : null;
        var cell = idx.Cells[C];
        var winnerNone = cell.GetType().GetProperty("LandWinnerDeclaresNone")?.GetValue(cell) as bool?;
        t.Check("SS-2 water: Hole.esp's heightless LAND wins: the winner's visible share is not measured from Skyrim's heights",
                row is not null && row.J.VisWin is null && row.J.VisTruth is not null && winnerNone == true,
                row is null ? "no row" : $"visWin {row.J.VisWin?.ToString() ?? "null"}, visTruth {row.J.VisTruth?.ToString() ?? "null"}, "
                + $"LandWinnerDeclaresNone {winnerNone?.ToString() ?? "no member"}");
    }

    static string Name(FormKey k)
    {
        for (int x = 0; x < 8; x++) if (F.C(x) == k) return $"C{x}0";
        if (k == F.C01) return "C01";
        if (k == F.C11) return "C11";
        if (k == F.C50) return "C50";
        if (k == F.C30b) return "C30b";
        return k.ToString();
    }

    /// <summary>The order read and judged as waterprobe's pass 1 and its per-cell pass do it.</summary>
    static (CellBoundaryIndex Idx, List<Row> Ext, Dictionary<FormKey, Row> ByKey) Judge(List<string> paths)
    {
        var idx = new CellBoundaryIndex();
        for (int p = 0; p < paths.Count; p++)
        {
            using var mod = SkyrimMod.CreateFromBinaryOverlay(paths[p], SkyrimRelease.SkyrimSE);
            idx.Ingest(p, mod, true);
        }
        PluginKind Kind(int p) => idx.KindOf(p);
        var dupGrid = new HashSet<(FormKey, int, int)>(idx.DuplicateGridPoints().Select(d => d.Grid));
        var rows = new List<Row>();
        foreach (var c in idx.Cells.Values)
            if (idx.JudgeWater(c, Kind, MinVisible, dupGrid) is { } j)
                rows.Add(new Row(j, c.Water.Select(s => s.Plugin).ToArray()));
        return (idx, rows.Where(r => !r.Cell.Interior).ToList(), rows.ToDictionary(r => r.Cell.Key));
    }
}
