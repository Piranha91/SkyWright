using HarnessShared;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using F = HarnessShared.SeamFixture;
using O = HarnessShared.BoundaryOrder;

// seamprobe --self-test: _shared/CellBoundaryFixture.cs SeamFixture written (PD_FIXTURE_KEEP keeps it for a probe run),
// then the probe's own decisions over it (SeamFindings.cs), each against an answer worked out by hand. Exit 0 when every
// case passes. Arm 1 is Skyrim, SeamA, SeamB; arm 2 adds the patch SeamC (masters Skyrim and SeamA). eps 8 u.
static class SeamSelfTest
{
    const float Eps = 8f;

    public static int Run() => ProbeSelfTest.Run("seamprobe", "SeamFixture through the seam decisions (SeamFindings)", t =>
    {
        var w = SeamFixture.Write(t.Root);
        t.Check("PD2-F0 the fixture writes Skyrim.esm, SeamA.esp, SeamB.esp and the patch SeamC.esp",
                w.Order.Count == 3 && w.Order.Append(w.Fix).All(File.Exists), string.Join(", ", w.Order.Append(w.Fix).Select(Path.GetFileName)));

        var pairs1 = Measure(w.Order.ToList());
        string Key(Pair p) => $"{Name(p.A.Key)}|{Name(p.B.Key)}";
        var cls = SeamFindings.Class(pairs1);
        var got = cls.Select(Key).OrderBy(x => x, StringComparer.Ordinal).ToList();
        var want = new[] { "S00|S10", "S01|S11", "S60|S70" };
        t.Check("PD2-E1 the class is exactly S00|S10 (Blind), S01|S11 (Seen), S60|S70 (Seen)",
                got.SequenceEqual(want), string.Join(", ", got));
        var floor = pairs1.Where(p => p.BothBethesda && p.Verdict == LandSeamVerdict.Seam).Select(Key).ToList();
        t.Check("PD2-E1 the vanilla seam S20|S21 is the Bethesda floor: measured, withheld", floor.SequenceEqual(new[] { "S20|S21" }), string.Join(", ", floor));
        var blind = cls.FirstOrDefault(p => Key(p) == "S00|S10");
        t.Check("PD2-E1 S00|S10 is Introduced+Blind, later SeamB, 16 u",
                blind is { Origin: SeamOrigin.Introduced, Sight: SeamSight.Blind } && blind.MaxDelta == 16f && blind.Later == 2,
                blind is null ? "absent" : $"{blind.Origin}/{blind.Sight} {blind.MaxDelta} later {blind.Later}");
        t.Check("PD2-E2 a mod's seam against a vanilla neighbour is not the floor (S01|S11 and S60|S70 in the class)",
                got.Contains("S01|S11") && got.Contains("S60|S70"), string.Join(", ", got));
        var atEps = pairs1.FirstOrDefault(p => Key(p) == "S40|S50");
        t.Check("PD2-E5 S40|S50 at exactly eps (8 u) is measured and not a seam",
                atEps is { Verdict: LandSeamVerdict.None } && atEps.MaxDelta == 8f, atEps is null ? "absent" : $"{atEps.Verdict} {atEps.MaxDelta}");

        // SS-2: SeamA's S80 is a LAND override that declares no heights (no VHGT, DATA flag clear). The engine draws no
        // ground there (LandHeight.LandKind.DeclaresNone), so Skyrim's heights are not the winner's: the index counts the
        // statement, the cell's winner declares none, and its two edges (S70|S80, S80|S90) are counted as not measurable,
        // not measured against Skyrim's heights. New members are read by name so this file compiles before they exist.
        var (idxA, closureA, landCellsA) = Index(w.Order.ToList());
        var s80 = idxA.Cells[F.C(8, 0)];
        int? Member(object o, string name) => o.GetType().GetProperty(name)?.GetValue(o) is { } v ? Convert.ToInt32(v) : null;
        var declared = Member(s80, "LandDeclaresNone");
        var winnerNone = s80.GetType().GetProperty("LandWinnerDeclaresNone")?.GetValue(s80) as bool?;
        var indexTotal = Member(idxA, "LandDeclaresNoneProvisions");
        t.Check("SS-2 S80: SeamA's heightless LAND is counted (1 provision), the cell's winner declares no heights, index total 1",
                declared == 1 && winnerNone == true && indexTotal == 1,
                $"LandDeclaresNone {declared?.ToString() ?? "no member"}, LandWinnerDeclaresNone {winnerNone?.ToString() ?? "no member"}, "
                + $"index {indexTotal?.ToString() ?? "no member"}; unreadable {s80.LandUnreadable}, statements {s80.Land.Count}");
        var touching = pairs1.Where(p => Key(p) is "S70|S80" or "S80|S90").Select(p => $"{Key(p)} {p.Verdict} {p.MaxDelta}").ToList();
        t.Check("SS-2 S70|S80 and S80|S90 are not measured against Skyrim's heights (no pair row)",
                touching.Count == 0, string.Join(", ", touching));
        object measured = SeamFindings.MeasurePairs(idxA, landCellsA, closureA, Eps, p => idxA.KindOf(p));
        int? heightless = measured.GetType().GetField("Item3")?.GetValue(measured) is { } hv ? Convert.ToInt32(hv) : null;
        t.Check("SS-2 the pass counts those two edges as not measurable: heightless 2",
                heightless == 2, heightless?.ToString() ?? "no third element");
        var s40 = idxA.Cells[F.C(4, 0)];
        t.Check("SS-2 control: S40 (heights restated by SeamA) declares none 0, its winner has heights",
                Member(s40, "LandDeclaresNone") == 0 && s40.GetType().GetProperty("LandWinnerDeclaresNone")?.GetValue(s40) as bool? == false,
                $"{Member(s40, "LandDeclaresNone")?.ToString() ?? "no member"}");

        // Arm 2 re-measures arm 1's rows, shaped as the emit writes them (necessary = the later cell, alternative = the other).
        var baseRows = cls.Select(p => new Conflict("LAND-SEAM", "other", "later", Key(p),
            new List<ConflictRecord> { new(p.LaterCell.Key.ToString(), "cell", null) },
            new List<ConflictRecord> { new(p.OtherCell.Key.ToString(), "cell", null) })).ToList();
        if (blind is not null)
            baseRows.Add(new Conflict("WATER-SEAM", "other", "later", "a row of another kind over a measured pair",
                new List<ConflictRecord> { new(blind.LaterCell.Key.ToString(), "cell", null) },
                new List<ConflictRecord> { new(blind.OtherCell.Key.ToString(), "cell", null) }));
        var pairs2 = Measure(w.Order.Append(w.Fix).ToList());
        var preds = SeamFindings.Predicates(baseRows, pairs2, Eps);
        PhysicalState? P(string kind, Pair p) => preds.FirstOrDefault(x => x.Kind == kind && x.FormKey == p.LaterCell.Key.ToString())?.Physical;
        var seen = cls.FirstOrDefault(p => Key(p) == "S01|S11");
        var edge = cls.FirstOrDefault(p => Key(p) == "S60|S70");
        t.Check("PD2-E3 under SeamC: S00|S10 Holds (SeamC leaves it); S01|S11 Gone (joined, 0 u)",
                blind is not null && seen is not null && P("LAND-SEAM", blind) == PhysicalState.Holds && P("LAND-SEAM", seen) == PhysicalState.Gone,
                $"{(blind is null ? "-" : P("LAND-SEAM", blind))} {(seen is null ? "-" : P("LAND-SEAM", seen))}");
        t.Check("PD2-E3 under SeamC: S60|S70 re-cut to exactly eps (8 u) reads Gone (Holds only past eps)",
                edge is not null && P("LAND-SEAM", edge) == PhysicalState.Gone, edge is null ? "absent" : $"{P("LAND-SEAM", edge)}");
        t.Check("PD2-E4 a row of another kind over a measured pair: Unmeasured",
                blind is not null && P("WATER-SEAM", blind) == PhysicalState.Unmeasured, blind is null ? "absent" : $"{P("WATER-SEAM", blind)}");
        t.Check("PD2-E3 every arm-1 row and the foreign row get one predicate", preds.Count == cls.Count + 1, $"{preds.Count}");

        // SS-3: a restatement that repeats a plugin outside the restater's closure (LandRepeatFixture). RepC (3) masters
        // Skyrim and RepA, not RepB (2), and restates RepB's (0,0) byte for byte. RepC's own record is the ground it
        // authored: its view of (0,0) is its own statement (flat, texB), not RepA's raised edge, and it wins the cell.
        var orderR = LandRepeatFixture.Write(Path.Combine(t.Root, "repeat")).ToList();
        var (idxR, closureR, landCellsR) = Index(orderR);
        var r00 = idxR.Cells[LandRepeatFixture.C(0)];
        var viewC = CellBoundaryIndex.LandAsSeenBy(r00.Land, 3, closureR);
        string texB = LandRepeatFixture.TexB.ToString();
        t.Check("SS-3 R00 as RepC sees it is RepC's own statement: flat east edge (0 u), texB",
                viewC is not null && viewC.Plugin == 3 && viewC.Heights[32, 5] == 0f && viewC.QuadBase.All(q => q == texB),
                viewC is null ? "null" : $"{idxR.PluginName(viewC.Plugin)}, east edge {viewC.Heights[32, 5]} u, base {viewC.QuadBase[0]}");
        var beforeC = CellBoundaryIndex.LandBefore(r00.Land, 3, closureR);
        t.Check("SS-3 R00 before RepC's edit is RepA's: east edge 16 u",
                beforeC is not null && beforeC.Plugin == 1 && beforeC.Heights[32, 5] == 16f,
                beforeC is null ? "null" : $"{idxR.PluginName(beforeC.Plugin)}, east edge {beforeC.Heights[32, 5]} u");
        t.Check("SS-3 R00's winning statement is RepC's", r00.Land[^1].Plugin == 3,
                $"statements {string.Join(", ", r00.Land.Select(l => idxR.PluginName(l.Plugin)))}");
        var pairsR = SeamFindings.MeasurePairs(idxR, landCellsR, closureR, Eps, p => idxR.KindOf(p)).Pairs;
        var rep = pairsR.FirstOrDefault(p => p.A.Key == LandRepeatFixture.C(0) && p.B.Key == LandRepeatFixture.C(1));
        // RepB flattened the ground RepA raised; RepC's copy of it changes nothing in this order, so the step is RepB's.
        t.Check("SS-3 R00|R10 is Introduced+Blind by RepB, 16 u (RepC only repeats RepB's ground)",
                rep is { Origin: SeamOrigin.Introduced, Sight: SeamSight.Blind } && rep.MaxDelta == 16f && rep.Later == 2,
                rep is null ? "absent" : $"{rep.Origin}/{rep.Sight} {rep.MaxDelta} later {idxR.PluginName(rep.Later)}");
        var r30 = idxR.Cells[LandRepeatFixture.C(3)];
        t.Check("SS-3 control: RepD's exact forward of its master RepB's R30 adds no statement (Skyrim, RepB)",
                r30.Land.Count == 2 && r30.Land[^1].Plugin == 2,
                $"statements {string.Join(", ", r30.Land.Select(l => idxR.PluginName(l.Plugin)))}");
        WhoMadeTheStep(t);
        UnreadableIsNotRepaired(t);
    });

    static readonly string[] M0 = { "Skyrim.esm" }, MA = { "Skyrim.esm", "ModA.esp" };

    /// <summary>One order per case: which steps are rows, whom each names, and what it says.</summary>
    static void WhoMadeTheStep(ProbeSelfTest t)
    {
        int n = 0;
        SkyrimMod Mod(string name, string[] masters, params Cell[] cells) => O.Plugin(name, masters, O.Sea, cells);
        SkyrimMod Sky(sbyte crack = 0) => Mod("Skyrim.esm", Array.Empty<string>(), O.Cell(0, ground: O.Ground(0, east: crack)), O.Cell(1, ground: O.Ground(0)));
        void Case(string what, string want, params SkyrimMod[] mods)
        {
            var (idx, closure, land) = Index(O.Write(t.Root, $"step{n++}", mods));
            var cls = SeamFindings.Class(SeamFindings.MeasurePairs(idx, land, closure, Eps, idx.KindOf).Pairs);
            string got = string.Join("; ", cls.Select(p => $"{idx.PluginName(p.Later)} vs {idx.PluginName(p.OtherPlugin)}, {p.StepDelta:0} u at {p.StepPoints}, {p.Origin}, before {p.PrevDelta?.ToString("0") ?? "none"}"));
            t.Check(what, got == want, got == "" ? "no row" : got);
            foreach (var p in cls)
            {
                string said = SeamFindings.Sentence(p, c => c.EditorId!, idx.PluginName);
                t.Check($"    its sentence is plain words", !said.Contains('Δ') && !said.Contains("Introduced") && !said.Contains("Blind") && !said.Contains("vert"), said);
            }
        }
        var raise = O.Cell(1, ground: O.Ground(0, west: 2));
        Case("S1 ModA breaks the edge, a later repaint of the other cell is not blamed", "ModA.esp vs Skyrim.esm, 16 u at 31, Introduced, before 0",
             Sky(), Mod("ModA.esp", M0, raise), Mod("Paint.esp", M0, O.Cell(0, ground: O.Ground(0, O.TexB))));
        Case("S1 a later repaint of the raised cell itself, carrying its heights, is not blamed", "ModA.esp vs Skyrim.esm, 16 u at 31, Introduced, before 0",
             Sky(), Mod("ModA.esp", M0, raise), Mod("Paint.esp", MA, O.Cell(1, ground: O.Ground(0, O.TexB, west: 2))));
        Case("S2 a mod that only repaints beside Skyrim's own 40 u crack: no row", "",
             Sky(5), Mod("Paint.esp", M0, O.Cell(1, ground: O.Ground(0, O.TexB))));
        Case("S2 the unofficial patch repainting beside it: no row", "",
             Sky(5), Mod(PluginKinds.Ussep, M0, O.Cell(1, ground: O.Ground(0, O.TexB))));
        Case("S2 a mod that narrows Skyrim's crack to 24 u: no row", "", Sky(5), Mod("ModA.esp", M0, O.Cell(1, ground: O.Ground(0, west: 2))));
        Case("S2 a mod that widens it to 56 u is a row, and says it was there", "ModA.esp vs Skyrim.esm, 56 u at 31, Worsened, before 40",
             Sky(5), Mod("ModA.esp", M0, O.Cell(1, ground: O.Ground(0, west: -2))));
        Case("S2 a mod's new step at other points of an edge Skyrim cracked is a row of its own size", "ModA.esp vs Skyrim.esm, 16 u at 21, Introduced, before 0",
             Mod("Skyrim.esm", Array.Empty<string>(), O.Cell(0, ground: O.Ground(0, east: 5, rows: 10)), O.Cell(1, ground: O.Ground(0))),
             Mod("ModA.esp", M0, O.Cell(0, ground: x => { var l = O.Ground(0, east: 2)(x); for (int y = 1; y <= 10; y++) l.VertexHeightMap!.HeightMap[32, y] = 5; return l; })));
        Case("S6 one mod writing 568 and 592 over an edge level at 512 makes a new 24 u step, not an older one", "ModA.esp vs ModA.esp, 24 u at 33, Introduced, before 0",
             Mod("Skyrim.esm", Array.Empty<string>(), O.Cell(0, ground: O.Ground(512)), O.Cell(1, ground: O.Ground(512))),
             Mod("ModA.esp", M0, O.Cell(0, ground: O.Ground(568)), O.Cell(1, ground: O.Ground(592))));
        Case("CC a mod named CC Harbour Fix.esp is a mod: its step is a row", "CC Harbour Fix.esp vs Skyrim.esm, 16 u at 31, Introduced, before 0", Sky(), Mod("CC Harbour Fix.esp", M0, raise));
        Case("CC a published Creation Club plugin is the base game: no row", "", Sky(), Mod("ccBGSSSE001-Fish.esm", M0, raise));
    }

    /// <summary>S3: ground that cannot be read under the changed order credits nothing as repaired.</summary>
    static void UnreadableIsNotRepaired(ProbeSelfTest t)
    {
        SkyrimMod Mod(string name, string[] masters, params Cell[] cells) => O.Plugin(name, masters, O.Sea, cells);
        var before = new[] { Mod("Skyrim.esm", Array.Empty<string>(), O.Cell(0, ground: O.Ground(0)), O.Cell(1, ground: O.Ground(0))), Mod("ModA.esp", M0, O.Cell(1, ground: O.Ground(0, west: 2))) };
        var fix = Mod("Fix.esp", MA, O.Cell(1, ground: O.Ground(0)));
        var rows = SeamFindings.Class(Measure(O.Write(t.Root, "credit-base", before))).Select(p => new Conflict("LAND-SEAM", "Skyrim.esm", "ModA.esp", "row",
            new List<ConflictRecord> { new(p.LaterCell.Key.ToString(), "cell", null, PhysicalState.Holds) }, new List<ConflictRecord> { new(p.OtherCell.Key.ToString(), "cell", null) })).ToList();
        var baseFile = new ConflictFile("seamprobe", "test", "now", rows);
        void Case(string what, CreditOutcome want, int unreadable, params SkyrimMod[] later)
        {
            var (idx, closure, land) = Index(O.Write(t.Root, "credit-" + later.Length + later[^1].ModKey.Name, before.Concat(later).ToArray()));
            var pass = SeamFindings.MeasurePairs(idx, land, closure, Eps, idx.KindOf);
            var credit = DifferentialRows.Credit(baseFile, baseFile with { Conflicts = new List<Conflict>(), Predicates = SeamFindings.Predicates(rows, pass.Pairs, Eps) }).Outcome.Values.ToList();
            t.Check(what, credit.SequenceEqual(new[] { want }) && pass.Unreadable == unreadable, $"{string.Join(", ", credit)}; unreadable borders {pass.Unreadable}");
        }
        Case("S3 control: a patch that levels the edge is credited as a repair", CreditOutcome.Repaired, 0, fix);
        Case("S3 the patch under a winner whose landscape cannot be read: unmeasured, not repaired", CreditOutcome.Unmeasured, 1, fix, Mod("Broken.esp", MA, O.Cell(1, ground: O.Unreadable)));
        Case("S3 a winner that declares no ground: unmeasured, not repaired", CreditOutcome.Unmeasured, 0, fix, Mod("Hole.esp", MA, O.Cell(1, ground: O.Land)));
    }

    static string Name(FormKey k)
    {
        for (int x = 0; x < 10; x++) for (int y = 0; y < 2; y++) if (F.C(x, y) == k) return $"S{x}{y}";
        return k.ToString();
    }

    /// <summary>The order read as seamprobe's pass 1 reads it, then its pass 2 (SeamFindings.MeasurePairs).</summary>
    static List<Pair> Measure(List<string> paths)
    {
        var (idx, closure, landCells) = Index(paths);
        return SeamFindings.MeasurePairs(idx, landCells, closure, Eps, p => idx.KindOf(p)).Pairs;
    }

    /// <summary>The order read as seamprobe's pass 1 reads it: the index, the master closure, the LAND cells.</summary>
    static (CellBoundaryIndex Idx, IReadOnlyList<HashSet<int>> Closure, List<CellInfo> LandCells) Index(List<string> paths)
    {
        var idx = new CellBoundaryIndex();
        var keys = new ModKey[paths.Count];
        var masterIdx = new HashSet<int>[paths.Count];
        for (int p = 0; p < paths.Count; p++)
        {
            using var mod = SkyrimMod.CreateFromBinaryOverlay(paths[p], SkyrimRelease.SkyrimSE);
            keys[p] = mod.ModKey;
            var names = mod.ModHeader.MasterReferences.Select(m => m.Master).ToHashSet();
            masterIdx[p] = Enumerable.Range(0, p).Where(q => names.Contains(keys[q])).ToHashSet();
            idx.Ingest(p, mod, land: true);
        }
        var closure = DetectorModel.MasterClosure(masterIdx);
        return (idx, closure, SeamFindings.LandCells(idx));
    }
}
