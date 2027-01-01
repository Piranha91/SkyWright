using HarnessShared;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using SkyWright.Engine;

/// <summary>What counts as evidence that an object is held up, or is gone (2026-12-31, batch 1B): a loose tankard, a bounds box standing in
/// for an unread mesh, an editor id, the outdoor ground, and a switch that cannot be followed. Two plugins: a master that stands a candle
/// on table n at x = 1000 n, and a mover that slides every table 400 u away and then changes one thing per case.</summary>
static class SupportEvidenceProof
{
    public static void Run(Action<string, bool, string> Check)
    {
        Console.WriteLine("\nPROOF - what counts as support and as absence (SupportEvidenceProof.cs)\n");
        var root = Path.Combine(Path.GetTempPath(), "proofprobe-se-" + Environment.ProcessId);
        Directory.CreateDirectory(root);
        try { Order(Check, root); }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    const SkyrimRelease Rel = SkyrimRelease.SkyrimSE;
    static ObjectBounds Ob(int x, int y, int z) => new() { First = new P3Int16((short)-x, (short)-y, 0), Second = new P3Int16((short)x, (short)y, (short)z) };
    static Static Stat(FormKey k, string edid, int x, int y, int z, bool marker = false) => new(k, Rel)
        { EditorID = edid, Model = new Model { File = $"meshes\\ce\\{edid}.nif" }, ObjectBounds = Ob(x, y, z), MajorRecordFlagsRaw = marker ? (int)EnableState.IsMarkerFlag : 0 };
    static PlacedObject Ref(FormKey key, FormKey b, float x, float y, float z, FormKey? parent = null, bool disabled = false)
    {
        var r = new PlacedObject(key, Rel) { Placement = new Placement { Position = new P3Float(x, y, z), Rotation = new P3Float(0, 0, 0) } };
        r.Base.SetTo(b);
        if (disabled) r.SkyrimMajorRecordFlags |= SkyrimMajorRecord.SkyrimMajorRecordFlag.InitiallyDisabled;
        if (parent is { } p) { r.EnableParent = new EnableParent(); r.EnableParent.Reference.SetTo(p); }
        return r;
    }

    static void Order(Action<string, bool, string> Check, string root)
    {
        var mKey = new ModKey("CeMaster", ModType.Master); var aKey = new ModKey("CeMover", ModType.Plugin);
        FormKey M(int id) => new(mKey, (uint)id); FormKey A(int id) => new(aKey, (uint)id);
        FormKey T(int n) => M(0x900 + n); FormKey C(int n) => M(0xA00 + n); FormKey N(int n) => A(0x900 + n);
        var table = M(0x801); var candle = M(0x802); var tankard = M(0x803); var broken = M(0x804); var unknown = M(0x805);
        var plain2 = M(0x806); var fxTable = M(0x807); var trigTable = M(0x808); var markTable = M(0x809); var floor = M(0x80A);
        var cellK = M(0x810); var wK = M(0x830); var topK = M(0x831); var gridK = M(0x832);
        int[] inside = { 1, 2, 3, 4, 5, 6, 7, 8, 9, 20, 21, 22, 23 }, outside = { 10, 11, 12 };
        const float Top = 32f;

        string Write(SkyrimMod mod, params ISkyrimModGetter[] masters)
        {
            var path = Path.Combine(root, mod.ModKey.FileName.String);
            mod.BeginWrite.ToPath(path).WithLoadOrder(masters).Write();
            return path;
        }
        void Place(SkyrimMod mod, IEnumerable<PlacedObject> ins, IEnumerable<PlacedObject> outs)
        {
            var c = new Cell(cellK, Rel) { Flags = Cell.Flag.IsInteriorCell };
            foreach (var r in ins) c.Temporary.Add(r);
            var block = new CellBlock { BlockNumber = (int)(cellK.ID % 10), GroupType = GroupTypeEnum.InteriorCellBlock };
            var sub = new CellSubBlock { BlockNumber = (int)(cellK.ID / 10 % 10), GroupType = GroupTypeEnum.InteriorCellSubBlock };
            sub.Cells.Add(c); block.SubBlocks.Add(sub); mod.Cells.Records.Add(block);
            var ws = new Worldspace(wK, Rel) { EditorID = "CeWorld", TopCell = new Cell(topK, Rel) };
            var g = new Cell(gridK, Rel) { Grid = new CellGrid { Point = new P2Int(0, 0) } };
            foreach (var r in outs) g.Temporary.Add(r);
            var wb = new WorldspaceBlock { GroupType = GroupTypeEnum.ExteriorCellBlock }; var ws2 = new WorldspaceSubBlock { GroupType = GroupTypeEnum.ExteriorCellSubBlock };
            ws2.Items.Add(g); wb.Items.Add(ws2); ws.SubCells.Add(wb); mod.Worldspaces.Add(ws);
        }
        float X(int n) => n >= 10 && n < 20 ? 1000f * (n - 9) : 1000f * n;
        FormKey Item(int n) => n is 8 or 9 ? tankard : n == 23 ? unknown : candle;

        var m = new SkyrimMod(mKey, Rel);
        m.Statics.Add(Stat(table, "CeTable", 100, 100, 64)); m.Statics.Add(Stat(candle, "CeCandle", 12, 12, 10)); m.Statics.Add(Stat(broken, "CeUnread", 12, 12, 10));
        m.Statics.Add(Stat(plain2, "Plain2", 100, 100, 64)); m.Statics.Add(Stat(fxTable, "FXTable", 100, 100, 64)); m.Statics.Add(Stat(trigTable, "SwitchTriggerBase", 100, 100, 64));
        m.Statics.Add(Stat(markTable, "CeFlagged", 100, 100, 64, marker: true)); m.Statics.Add(Stat(floor, "CeFloor", 128, 128, 20));
        m.MiscItems.Add(new MiscItem(tankard, Rel) { EditorID = "CeTankard", Model = new Model { File = "meshes\\ce\\tankard.nif" }, ObjectBounds = Ob(12, 12, 10) });
        m.MoveableStatics.Add(new MoveableStatic(unknown, Rel) { EditorID = "CeUnknown", Model = new Model { File = "meshes\\ce\\unknown.nif" }, ObjectBounds = Ob(12, 12, 10) });
        IEnumerable<PlacedObject> Set(int[] ns) => ns.SelectMany(n => new[] { Ref(T(n), table, X(n), 500, 0), Ref(C(n), Item(n), X(n), 500, Top + 5) });
        Place(m, Set(inside).Append(Ref(M(0xB09), floor, X(9), 500, -60)), Set(outside));
        var mPath = Write(m); using var mOv = SkyrimMod.CreateFromBinaryOverlay(mPath, Rel);

        var a = new SkyrimMod(aKey, Rel);
        var changed = inside.Select(n => Ref(T(n), table, X(n) + 400, 500, 0)).ToList();
        changed.Add(Ref(N(2), tankard, X(2), 500, Top - 5));                               // only a loose tankard, right under the candle
        changed.Add(Ref(C(3), broken, X(3), 500, Top + 5)); changed.Add(Ref(N(3), table, X(3), 500, 0));   // the candle's mesh is now unread, over a real table
        foreach (var (n, b) in new[] { (4, plain2), (5, fxTable), (6, trigTable), (7, markTable) }) changed.Add(Ref(N(n), b, X(n), 500, 0));
        changed.Add(Ref(C(20), candle, X(20), 500, Top + 5, parent: M(0xFFF)));             // a switch no plugin places
        changed.Add(Ref(C(21), candle, X(21), 500, Top + 5, disabled: true));
        changed.Add(Ref(C(22), broken, X(22), 500, Top + 5));
        Place(a, changed, outside.Select(n => Ref(T(n), table, X(n), 1500, 0)));
        var aPath = Write(a, mOv);

        ContactIndex? ci = null;
        ci = new ContactIndex(k => ci!.Index.ObndBox(k) is { IsEmpty: false } bx
            ? new RefGeometry(bx, ContactIndex.BoxSoup(bx), ContactIndex.BoxSoup(bx), 'c', 'c', HostUsable: k != broken, Array.Empty<(string, string)>(), false) { StandIn = k == broken } : null)
        {
            Ground = (_, body) => SpatialOverlap.SoupBounds(body).Min.X switch { < 1500 => new(-15f), < 2500 => new(float.NaN, "the ground could not be read"), _ => new(50f) },
        };
        int i = 0;
        foreach (var p in new[] { mPath, aPath }) { using var mod = SkyrimMod.CreateFromBinaryOverlay(p, Rel); ci.Index.Ingest(i++, mod); }
        var closure = DetectorModel.MasterClosure(new[] { new HashSet<int>(), new HashSet<int> { 0 } });
        var skips = new ContactSkips();
        var hosts = ci.MovedHosts(skips, closure); var dep = ci.DependentSnaps(skips); var win = ci.PhysicalWinners(null, skips);
        var rows = hosts.SelectMany(h => ci.Judge(h, dep, win, closure, skips)).ToList();
        ContactRow? Row(int n) => rows.FirstOrDefault(r => r.Host.Key == T(n) && r.Dependent == C(n));
        (PhysicalState State, string Detail) P(int n, bool quest = false) => ContactCredit.Predicate(ci, win, C(n), 4f, k => k.ToString(), _ => quest);
        string S(int n) => $"{Row(n)?.Verdict} / {Row(n)?.Reason}: {Row(n)?.Why} | {P(n)}";

        Check("SE-1 control: the table slid away and nothing replaced it -> Stranded, still floating", Row(1) is { Verdict: ContactVerdict.Stranded } && P(1).State == PhysicalState.Holds, S(1));
        Check("SE-2 only a loose tankard was put under the candle -> Stranded, still floating", Row(2) is { Verdict: ContactVerdict.Stranded } && P(2).State == PhysicalState.Holds, S(2));
        Check("SE-3 the candle's mesh cannot be read, with a real table under it -> not judged, never repaired",
              Row(3) is { Verdict: ContactVerdict.Unjudgeable } && P(3).State == PhysicalState.Unmeasured, S(3));
        Check("SE-4 the same solid table named Plain2, FXTable or SwitchTriggerBase holds the candle up alike",
              new[] { 4, 5, 6 }.All(n => Row(n) is { Verdict: ContactVerdict.ReSupported } && P(n).State == PhysicalState.Gone), $"{S(4)} || {S(5)} || {S(6)}");
        Check("SE-5 the same table with the marker flag holds nothing", Row(7) is { Verdict: ContactVerdict.Stranded } && P(7).State == PhysicalState.Holds, S(7));
        var l8 = ci.LookRound(C(8), win); var l9 = ci.LookRound(C(9), win);
        Check("SE-6 a loose item over empty space is listed, and still floats on recheck",
              Row(8) is { Verdict: ContactVerdict.Stranded, Motion: DependentMotion.Movable } && !l8.Beneath && P(8).State == PhysicalState.Holds, $"{l8} {S(8)}");
        Check("SE-7 a loose item with a floor beneath it within reach is not listed, unless a quest names it",
              Row(9) is { Verdict: ContactVerdict.Stranded } && l9.Beneath && P(9).State == PhysicalState.Gone && P(9, quest: true).State == PhysicalState.Holds, $"{l9} {S(9)}");
        Check("SE-8 outdoors, a body partly in the ground is held by it", Row(10) is { Verdict: ContactVerdict.ReSupported } && P(10).State == PhysicalState.Gone, S(10));
        Check("SE-9 outdoors, ground that cannot be read -> not judged", Row(11) is { Verdict: ContactVerdict.Unjudgeable } && P(11).State == PhysicalState.Unmeasured, S(11));
        Check("SE-10 outdoors, 50 u above the ground -> Stranded, and the ground is the nearest thing",
              Row(12) is { Verdict: ContactVerdict.Stranded } && P(12).State == PhysicalState.Holds && ci.LookRound(C(12), win).Nearest == 50f, S(12));

        // the sunk rows' recheck, against the table the item was listed in
        (PhysicalState State, string Detail) Inside(int n, FormKey? host) => ContactCredit.SunkPredicate(ci, win, C(n), host, 4f, k => k.ToString());
        Check("SE-14 sunk recheck: measured clear is gone, an unread item or host is not judged, a deleted-by-flag item is gone",
              Inside(1, T(1)).State == PhysicalState.Gone && Inside(3, T(3)).State == PhysicalState.Unmeasured && Inside(1, C(22)).State == PhysicalState.Unmeasured
              && Inside(21, T(21)).State == PhysicalState.Gone, $"{Inside(1, T(1))} | {Inside(3, T(3))} | {Inside(1, C(22))} | {Inside(21, T(21))}");

        var es = new EmptySpaceSearch(ci, closure, p => p == 0 ? mKey.FileName.String : aKey.FileName.String, (_, _) => true, f => f == mKey.FileName.String, p => p == 0);
        var j20 = es.Judge(C(20), 1); var j21 = es.Judge(C(21), 1);
        Check("SE-11 empty space: a switch that cannot be followed is not judged, and never gone",
              es.Predicate(C(20), 1).State == PhysicalState.Unmeasured && j20.Verdict == EmptySpaceVerdict.Refused && DetectorModel.EmptySpaceRefusalKey(j20.Why) == "PlacementUnread", $"{es.Predicate(C(20), 1)} {j20.Verdict} {j20.Why}");
        Check("SE-12 empty space control: switched off by its own flag is gone", es.Predicate(C(21), 1).State == PhysicalState.Gone && j21.Verdict == EmptySpaceVerdict.Absent, $"{es.Predicate(C(21), 1)} {j21.Verdict}");
        Check("SE-13 empty space: an unread mesh, and physics that cannot be worked out, are not judged",
              es.Predicate(C(22), 1).State == PhysicalState.Unmeasured && es.Predicate(C(23), 1).State == PhysicalState.Unmeasured
              && DetectorModel.EmptySpaceRefusalKey(es.Judge(C(22), 1).Why) == "MeshUnread" && DetectorModel.EmptySpaceRefusalKey(es.Judge(C(23), 1).Why) == "MotionUnknown",
              $"{es.Predicate(C(22), 1)} {es.Judge(C(22), 1).Why} | {es.Predicate(C(23), 1)} {es.Judge(C(23), 1).Why}");
    }
}
