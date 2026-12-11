using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using SkyWright.Engine;

// overlapprobe --self-test, M4 (maintainability finding 4): where a base record's Is-Marker flag was read, the flag decides
// (DetectorModel.ClassifyHost's own rule); "marker" in the editor ID decides only where it was not. A written plugin, read
// through OverlapIndex.Ingest (the probe's own flag read), one interior cell: the subject S (TestSubjectBox) at the origin and,
// 15 units from it, (i) TestMarkerRock, flag clear, an ordinary mesh; (ii) TestRock, flag set; (iii) TestXMarkerHeading, flag
// clear, mesh MarkerXHeading.nif; and U, whose base no plugin holds (never read). What stands in: the geometry (a 10-unit box
// for every base with a model, or none), the state gates (all pass) and the marker-model test (none).
static class MarkerFlagSelfTest
{
    const SkyrimRelease Rel = SkyrimRelease.SkyrimSE;
    static readonly ModKey Mod = new("MfFixture", ModType.Master);
    static FormKey K(uint id) => new(Mod, id);
    static readonly FormKey SBase = K(0x801), RockNamed = K(0x802), RockFlagged = K(0x803), Heading = K(0x804), MissingBase = K(0x8FF), CellKey = K(0x805);
    static readonly FormKey S = K(0x810), I = K(0x811), II = K(0x812), III = K(0x813), U = K(0x814);
    static readonly HashSet<string> Obstructing = new(StringComparer.OrdinalIgnoreCase) { "Static" };

    static TriangleSoup Box(float h)
    {
        var v = new Vector3[8];
        for (int i = 0; i < 8; i++) v[i] = new Vector3((i & 1) == 0 ? -h : h, (i & 2) == 0 ? -h : h, (i & 4) == 0 ? -h : h);
        int[] f = { 0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5 };
        return new TriangleSoup(v, f);
    }

    static PlacedObject Ref(FormKey key, FormKey baseKey, float x, float y)
    {
        var r = new PlacedObject(key, Rel) { Placement = new Placement { Position = new P3Float(x, y, 0), Rotation = new P3Float(0, 0, 0) } };
        r.Base.SetTo(baseKey);
        return r;
    }

    static string WriteFixture(string root)
    {
        var dir = Path.Combine(root, "m4-marker-flag"); Directory.CreateDirectory(dir);
        var m = new SkyrimMod(Mod, Rel);
        m.Statics.Add(new Static(SBase, Rel) { EditorID = "TestSubjectBox", Model = new Model { File = "meshes\\mf\\box.nif" } });
        m.Statics.Add(new Static(RockNamed, Rel) { EditorID = "TestMarkerRock", Model = new Model { File = "meshes\\mf\\rock01.nif" } });
        m.Statics.Add(new Static(RockFlagged, Rel) { EditorID = "TestRock", Model = new Model { File = "meshes\\mf\\rock02.nif" }, MajorRecordFlagsRaw = (int)EnableState.IsMarkerFlag });
        m.Statics.Add(new Static(Heading, Rel) { EditorID = "TestXMarkerHeading", Model = new Model { File = "meshes\\marker\\MarkerXHeading.nif" } });
        var cell = new Cell(CellKey, Rel) { EditorID = "MfCell", Flags = Cell.Flag.IsInteriorCell };
        cell.Temporary.Add(Ref(S, SBase, 0, 0));
        cell.Temporary.Add(Ref(I, RockNamed, 15, 0));
        cell.Temporary.Add(Ref(II, RockFlagged, -15, 0));
        cell.Temporary.Add(Ref(III, Heading, 0, 15));
        cell.Temporary.Add(Ref(U, MissingBase, 0, -15));
        var block = new CellBlock { BlockNumber = 5, GroupType = GroupTypeEnum.InteriorCellBlock };
        var sub = new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock };
        sub.Cells.Add(cell); block.SubBlocks.Add(sub); m.Cells.Records.Add(block);
        var path = Path.Combine(dir, Mod.FileName.String);
        m.BeginWrite.ToPath(path).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).Write();
        return path;
    }

    public static void Run(ProbeSelfTest t)
    {
        var path = WriteFixture(t.Root);
        var idx = new OverlapIndex();
        using (var mod = SkyrimMod.CreateFromBinaryOverlay(path, Rel)) idx.Ingest(0, mod);
        string Names(IEnumerable<FormKey> keys) => string.Join(", ", keys.Select(k => k == S ? "S" : k == I ? "(i)" : k == II ? "(ii)" : k == III ? "(iii)" : k == U ? "U" : k.ToString()));

        // 1. overlap's real candidate selection (OverlapIndex.SurfaceCandidates)
        (TriangleSoup?, char, string?) Shaped(FormKey b) => idx.BaseMesh.ContainsKey(b) ? (Box(10), 'm', null) : (null, '-', "fixture: no model");
        var cands = idx.SurfaceCandidates(Shaped, Obstructing, _ => false, out var skips).Select(c => c.Key).ToList();
        t.Check("M4-O1 overlap candidates: TestMarkerRock (flag clear, an ordinary mesh) is a candidate; TestRock (flag set) and the MarkerXHeading.nif base are set aside as editor markers (2), the reference whose base was not read as a non-obstructing type (1)",
                cands.Contains(I) && cands.Contains(S) && !cands.Contains(II) && !cands.Contains(III) && !cands.Contains(U)
                && skips.MarkerMesh == 2 && skips.NonObstructingType == 1,
                $"candidates [{Names(cands)}]; editor markers {skips.MarkerMesh}, non-obstructing {skips.NonObstructingType}, no geometry {skips.NoGeometry}");

        // 2. the nudge judge's neighbour selection (NudgeJudge.ScopeOver over NudgeJudge.Candidates and NudgeJudge.NoGeometry),
        // with every base shaped, then with only the subject shaped
        NudgeScope Scope(Func<FormKey, TriangleSoup?> soupOf)
        {
            (TriangleSoup?, char, string?) Geometry(FormKey b) => soupOf(b) is { } s ? (s, 'm', null) : (null, '-', "fixture: no shape");
            return NudgeJudge.ScopeOver(new[] { S }, idx, include => NudgeJudge.Candidates(idx, Geometry, Obstructing, null, _ => false, (_, _) => true, include),
                                        _ => false, _ => Mod.FileName.String, k => NudgeJudge.NoGeometry(idx, k, null, Obstructing, _ => false, soupOf), "M4 fixture");
        }
        var shaped = Scope(b => idx.BaseMesh.ContainsKey(b) ? Box(10) : null);
        var entries = shaped.Entries.Select(e => FormKey.Factory(e.Key)).ToList();
        t.Check("M4-N1 nudge neighbours with shapes: TestMarkerRock is a neighbour; TestRock and the MarkerXHeading.nif base are not",
                entries.Contains(I) && !entries.Contains(II) && !entries.Contains(III),
                $"entries [{Names(entries)}]");
        var bare = Scope(b => b == SBase ? Box(10) : null);
        var none = bare.NoGeometry.Select(n => FormKey.Factory(n.Key)).ToList();
        t.Check("M4-N2 nudge neighbours with no readable shape: TestMarkerRock is counted near the nudge; TestRock and the reference whose base was not read are not",
                none.Contains(I) && !none.Contains(II) && !none.Contains(U),
                $"no-shape neighbours [{Names(none)}]");
    }
}
