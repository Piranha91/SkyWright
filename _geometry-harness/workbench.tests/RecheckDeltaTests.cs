using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using SkyWright.Engine;
using Workbench;
using Xunit;
using SkCell = Mutagen.Bethesda.Skyrim.Cell;

namespace WorkbenchTests;

/// <summary>Proposal 03 R0: a proof's delta is the patch read back from its bytes against the winners of the load order the probes
/// measured, never the request. Built with Mutagen in a temp folder: a master with five references (one overridden by a later
/// plugin, so the winner is not the master's), and a patch per case.</summary>
[Trait("tier", "unit")]
public sealed class RecheckDeltaTests : IDisposable
{
    static readonly SkyrimRelease Rel = SkyrimRelease.SkyrimSE;
    internal static readonly ModKey Master = new("HcWbDeltaMaster", ModType.Master), Later = new("HcWbDeltaLater", ModType.Plugin);
    static FormKey K(uint id) => new(Master, id);
    internal static readonly FormKey Stat = K(0x801), Cell = K(0x802), A = K(0x810), B = K(0x811), C = K(0x812), D = K(0x813), E = K(0x814);
    static readonly P3Float LaterAt = new(130, -20, 5);

    readonly string _root = Path.Combine(Path.GetTempPath(), "hc-wb-delta-" + Guid.NewGuid().ToString("N"));
    string MasterPath => Path.Combine(_root, Master.FileName.String);
    string LaterPath => Path.Combine(_root, Later.FileName.String);
    IReadOnlyList<string> Order => new[] { MasterPath, LaterPath };
    SkyrimMod _master = null!, _later = null!;

    static PlacedObject Ref(FormKey key, float x)
    {
        var r = new PlacedObject(key, Rel) { EditorID = $"HcWbDelta{key.ID:X}", Placement = new Placement { Position = new P3Float(x, 0, 0), Rotation = new P3Float(0, 0, 0) } };
        r.Base.SetTo(Stat);
        return r;
    }

    static void File(SkyrimMod m, SkCell cell)
    {
        var block = new CellBlock { BlockNumber = 2, GroupType = GroupTypeEnum.InteriorCellBlock };
        var sub = new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock };
        sub.Cells.Add(cell); block.SubBlocks.Add(sub); m.Cells.Records.Add(block);
    }

    readonly Xunit.Abstractions.ITestOutputHelper _out;

    public RecheckDeltaTests(Xunit.Abstractions.ITestOutputHelper output)
    {
        _out = output;
        Directory.CreateDirectory(_root);
        _master = new SkyrimMod(Master, Rel);
        _master.Statics.Add(new Static(Stat, Rel) { EditorID = "HcWbDeltaStatic" });
        var cell = new SkCell(Cell, Rel) { EditorID = "HcWbDeltaCell", Flags = SkCell.Flag.IsInteriorCell };
        foreach (var (k, x) in new[] { (A, 0f), (B, 100f), (C, 200f), (D, 300f), (E, 400f) }) cell.Temporary.Add(Ref(k, x));
        File(_master, cell);
        _master.BeginWrite.ToPath(MasterPath).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).Write();
        // the later plugin moves B, so B's winner (and the place a move of B starts from) is the later plugin's
        _later = new SkyrimMod(Later, Rel);
        var lc = new SkCell(Cell, Rel) { EditorID = "HcWbDeltaCell", Flags = SkCell.Flag.IsInteriorCell };
        var b = Ref(B, 0); b.Placement!.Position = LaterAt; lc.Temporary.Add(b);
        File(_later, lc);
        _later.BeginWrite.ToPath(LaterPath).WithLoadOrder(new ISkyrimModGetter[] { _master }).Write();
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    /// <summary>A patch overriding the given references: each starts as its winner's copy and is then changed.</summary>
    string Patch(string name, params (FormKey Key, Action<PlacedObject> Change)[] refs) => Patch(name, null, refs);

    string Patch(string name, Action<SkyrimMod>? more, params (FormKey Key, Action<PlacedObject> Change)[] refs)
    {
        var p = new SkyrimMod(ModKey.FromNameAndExtension(name + ".esp"), Rel);
        var cell = new SkCell(Cell, Rel) { EditorID = "HcWbDeltaCell", Flags = SkCell.Flag.IsInteriorCell };
        foreach (var (key, change) in refs)
        {
            var r = key == B ? Ref(B, 0) : Ref(key, key == A ? 0 : key == C ? 200 : key == D ? 300 : 400);
            if (key == B) r.Placement!.Position = LaterAt;
            change(r);
            cell.Temporary.Add(r);
        }
        File(p, cell);
        more?.Invoke(p);
        var path = Path.Combine(_root, name + ".esp");
        p.BeginWrite.ToPath(path).WithLoadOrder(new ISkyrimModGetter[] { _master, _later }).Write();
        return path;
    }

    static Action<PlacedObject> MoveTo(float x, float y = 0) => r => r.Placement!.Position = new P3Float(x, y, 0);
    static readonly Action<PlacedObject> Disable = r => r.MajorRecordFlagsRaw |= 0x800;
    static readonly Action<PlacedObject> Same = _ => { };
    static RequestedEdit Move(FormKey k, Vec3 home, float x, float y = 0) => new(k.ToString(), home, new Vec3(x, y, 0), new Vec3(0, 0, 0), false);
    static RequestedEdit Off(FormKey k) => new(k.ToString(), default, default, default, true);

    [Fact]
    public void A_move_is_read_back_as_a_move_from_its_winner_in_the_later_plugin()
    {
        var d = RecheckDelta.Read(Patch("PMove", (B, MoveTo(500, 50))), Order);
        var b = Assert.Single(d.Refs);
        Assert.Equal(PatchChange.Moved, b.Kind);
        Assert.Equal(Later.FileName.String, b.WinnerPlugin);
        Assert.Equal(new Vec3(130, -20, 5), b.WinnerPosition);
        Assert.Equal(new Vec3(500, 50, 0), b.Position);
        Assert.Equal(PatchClass.Moves, d.Class);
        Assert.Equal(RecheckDelta.Sha256Of(Path.Combine(_root, "PMove.esp")), d.Sha256);
        Assert.Contains(d.Containers, c => c.StartsWith(Cell.ToString()));
        Assert.True(RecheckDelta.Against(d, new[] { Move(B, new Vec3(130, -20, 5), 500, 50) }).Exact);
    }

    [Fact]
    public void A_disable_is_read_back_as_exactly_the_0x800_bit_added()
    {
        var d = RecheckDelta.Read(Patch("POff", (C, Disable)), Order);
        Assert.Equal(PatchChange.Disabled, Assert.Single(d.Refs).Kind);
        Assert.Equal(PatchClass.Disables, d.Class);
        Assert.True(RecheckDelta.Against(d, new[] { Off(C) }).Exact);
    }

    [Fact]
    public void An_unchanged_carried_copy_is_not_a_change()
    {
        var d = RecheckDelta.Read(Patch("PCarry", (A, MoveTo(40)), (D, Same)), Order);
        Assert.Equal(PatchChange.Unchanged, d.Refs.Single(r => r.Key == D.ToString()).Kind);
        Assert.True(RecheckDelta.Against(d, new[] { Move(A, new Vec3(0, 0, 0), 40) }).Exact);
    }

    /// <summary>The request is not the delta: an edit staged earlier and carried into the trial patch is read back and named.</summary>
    [Fact]
    public void A_moved_reference_nobody_asked_for_makes_the_patch_not_the_staged_change()
    {
        var d = RecheckDelta.Read(Patch("PExtra", (A, MoveTo(40)), (E, MoveTo(900))), Order);
        var c = RecheckDelta.Against(d, new[] { Move(A, new Vec3(0, 0, 0), 40) });
        Assert.False(c.Exact);
        Assert.Equal(new[] { $"{E} (moved)" }, c.Extra);
        Assert.Contains("also changes", c.Sentence);
        Assert.Contains("not called resolved", c.Sentence);
        Assert.DoesNotContain('\n', c.Sentence!);
    }

    [Fact]
    public void A_move_written_at_another_place_is_displaced()
    {
        var d = RecheckDelta.Read(Patch("PWrong", (A, MoveTo(41))), Order);
        var c = RecheckDelta.Against(d, new[] { Move(A, new Vec3(0, 0, 0), 40) });
        Assert.Single(c.Displaced);
        Assert.Contains("written at 41", c.Sentence);
    }

    [Fact]
    public void A_move_started_from_a_place_that_is_not_the_winners_is_displaced()
    {
        // B's winner is the later plugin's (130,-20,5); a move recorded as starting from the master's place is not this load order's
        var d = RecheckDelta.Read(Patch("PHome", (B, MoveTo(500))), Order);
        var c = RecheckDelta.Against(d, new[] { Move(B, new Vec3(100, 0, 0), 500) });
        Assert.Contains("load-order place", Assert.Single(c.Displaced));
    }

    [Fact]
    public void A_staged_move_the_patch_does_not_write_is_missing()
    {
        var d = RecheckDelta.Read(Patch("PMiss", (A, MoveTo(40)), (D, Same)), Order);
        var c = RecheckDelta.Against(d, new[] { Move(A, new Vec3(0, 0, 0), 40), Move(D, new Vec3(300, 0, 0), 333), Move(C, new Vec3(200, 0, 0), 222) });
        Assert.Equal(new[] { $"{D} (staged as a move, written unchanged)", $"{C} (not in the patch)" }, c.Missing);
    }

    [Fact]
    public void Another_field_or_another_record_puts_the_patch_outside_the_first_class()
    {
        var scaled = RecheckDelta.Read(Patch("PScale", (A, r => { r.Placement!.Position = new P3Float(40, 0, 0); r.Scale = 2f; })), Order);
        var a = Assert.Single(scaled.Refs);
        Assert.Equal(PatchChange.OtherFields, a.Kind);
        Assert.Contains(nameof(PlacedObject.Scale), a.Fields);
        Assert.Equal(PatchClass.Outside, scaled.Class);

        var withStatic = RecheckDelta.Read(Patch("PStat", p => p.Statics.Add(new Static(new FormKey(p.ModKey, 0x900), Rel) { EditorID = "HcWbDeltaNew" }), (A, MoveTo(40))), Order);
        Assert.Equal(PatchClass.Outside, withStatic.Class);
        var c = RecheckDelta.Against(withStatic, new[] { Move(A, new Vec3(0, 0, 0), 40) });
        Assert.Contains(c.Extra, x => x.Contains("Static"));
    }

    /// <summary>R2: the arms read by object judge every reference the patch moves; an edit staged earlier that rides in the patch is
    /// added with the read-back's two places, the caller's places are kept, and a carried or disabled reference is not added.</summary>
    [Fact]
    public void The_arms_judge_every_moved_reference_of_the_patch_at_its_two_read_back_places()
    {
        var d = RecheckDelta.Read(Patch("PGrow", (A, MoveTo(40)), (E, MoveTo(900)), (D, Same), (C, Disable)), Order);
        var callers = (A.ToString(), new Vec3(1, 2, 3), new Vec3(4, 5, 6));
        var g = RecheckDelta.Enlarge(new[] { A.ToString() }, new[] { callers }, d);
        Assert.Equal(new[] { A.ToString(), E.ToString() }, g.Moved);
        Assert.Equal(new[] { E.ToString() }, g.Added);
        Assert.Equal(callers, Assert.Single(g.At, x => x.Key == A.ToString()));
        Assert.Equal((E.ToString(), new Vec3(400, 0, 0), new Vec3(900, 0, 0)), Assert.Single(g.At, x => x.Key == E.ToString()));
        // with no places from the caller, both come from the read-back
        var none = RecheckDelta.Enlarge(new[] { A.ToString() }, null, d);
        Assert.Equal((A.ToString(), new Vec3(0, 0, 0), new Vec3(40, 0, 0)), Assert.Single(none.At, x => x.Key == A.ToString()));
    }

    /// <summary>R0, R2: a nudge's proof of a patch outside the first class is never called resolved, in the Edits line or the banner.</summary>
    [Fact]
    public void A_nudge_proof_of_a_patch_that_changes_more_than_places_is_not_called_resolved()
    {
        var scaled = RecheckDelta.Read(Patch("PScale2", (A, r => { r.Placement!.Position = new P3Float(40, 0, 0); r.Scale = 2f; })), Order);
        var moved = RecheckDelta.Read(Patch("PMove2", (A, MoveTo(40))), Order);
        var ok = new RecheckResult(new RowVerdict("open", "resolved", "repaired", "resolved."), Array.Empty<RowVerdict>(), "verdict : DIFFERENTIAL-VERIFIED",
                                   Array.Empty<string>(), "one build", 1, Nudged: A.ToString(), ContactNew: Array.Empty<RowVerdict>(),
                                   Route: new RouteArmResult("held", "no walking route cut", Array.Empty<string>()));
        Assert.Equal("resolved", Recheck.NudgeOutcome(ok with { Delta = moved }));
        var outside = ok with { Delta = scaled };
        Assert.StartsWith("not called resolved: the patch changes more than places", Recheck.NudgeOutcome(outside));
        var banner = Recheck.NudgeBanner(3, outside, k => k);
        Assert.Contains("not called resolved", banner);
        Assert.Contains($"{A} changes Scale", banner);
    }

    static PendingEdit Net(FormKey k, Vec3 home, Vec3 at) => new(k, new ViewProbe.RefPlacementEdit.Pose(home, new Vec3(0, 0, 0), 1f), new ViewProbe.RefPlacementEdit.Pose(at, new Vec3(0, 0, 0), 1f));

    /// <summary>R4: after a write, the written patch is read back against the net edits the write was asked for.</summary>
    [Fact]
    public void A_written_patch_is_read_back_against_the_net_edits_it_was_written_from()
    {
        var file = Patch("PWritten", (A, MoveTo(40)), (C, Disable));
        var net = new[] { Net(A, new Vec3(0, 0, 0), new Vec3(40, 0, 0)), new PendingEdit(C, default, default, Disable: true) };
        var (ok, said) = Recheck.WrittenReadBack(file, Order, net);
        Assert.Null(ok);
        Assert.Contains("every one written as staged and nothing else changed", said);
        var (off, _) = Recheck.WrittenReadBack(file, Order, new[] { Net(A, new Vec3(0, 0, 0), new Vec3(41, 0, 0)), net[1] });
        Assert.Contains("written at 40", off);
        Assert.EndsWith("remove the patch (Undo takes the write back) and write again.", off);
        var (extra, _) = Recheck.WrittenReadBack(file, Order, new[] { net[0] });
        Assert.Contains($"also changes {C} (disabled)", extra);
    }

    /// <summary>The real-data pilot (proposal 03): the 83-object patch the follow-ups lane committed on the lab, read back against
    /// the load order its proof measured and the edits it was written from. Runs only when RP_PILOT_PATCH, RP_PILOT_EMIT and
    /// RP_PILOT_STATE name them (read only); otherwise it checks nothing and says so.</summary>
    [Fact]
    public void Pilot_a_lab_batch_patch_reads_back_as_its_staged_edits()
    {
        string? patch = Environment.GetEnvironmentVariable("RP_PILOT_PATCH"), emit = Environment.GetEnvironmentVariable("RP_PILOT_EMIT"), state = Environment.GetEnvironmentVariable("RP_PILOT_STATE");
        if (patch is null || emit is null || state is null) { _out.WriteLine("pilot not run: RP_PILOT_PATCH, RP_PILOT_EMIT and RP_PILOT_STATE are not set"); return; }
        var order = RecheckSnapshot.OrderPaths(RecheckSnapshot.Emit(emit));
        if (state == "worst")
        {
            // the worst case: a reference of the first plugin that no later plugin overrides, so the read enumerates every placed
            // reference of every plugin that has it as a master; the patch is written into RP_PILOT_OUT, never into the lab
            var outDir = Environment.GetEnvironmentVariable("RP_PILOT_OUT")!;
            Directory.CreateDirectory(outDir);
            var overridden = new HashSet<FormKey>();
            foreach (var p in order.Skip(1))
                using (var m = SkyrimMod.CreateFromBinaryOverlay(p, Rel)) foreach (var r in m.EnumerateMajorRecords<IPlacedObjectGetter>()) overridden.Add(r.FormKey);
            using var first = SkyrimMod.CreateFromBinaryOverlay(order[0], Rel);
            var (cellRec, refRec) = first.EnumerateMajorRecords<ICellGetter>().Where(c => c.Flags.HasFlag(SkCell.Flag.IsInteriorCell))
                .SelectMany(c => c.Temporary.OfType<IPlacedObjectGetter>().Select(r => (c, r))).First(x => !overridden.Contains(x.r.FormKey) && x.r.Placement is not null);
            var worst = new SkyrimMod(ModKey.FromNameAndExtension("WbWorst.esp"), Rel);
            var wc = (SkCell)cellRec.DeepCopy(); wc.Temporary.Clear(); wc.Persistent.Clear(); wc.NavigationMeshes.Clear(); wc.Landscape = null;
            var moved = (PlacedObject)refRec.DeepCopy(); moved.Placement!.Position = new P3Float(moved.Placement.Position.X + 10, moved.Placement.Position.Y, moved.Placement.Position.Z);
            wc.Temporary.Add(moved);
            File(worst, wc);
            var wpath = Path.Combine(outDir, "WbWorst.esp");
            worst.BeginWrite.ToPath(wpath).WithLoadOrder(new ISkyrimModGetter[] { first }).Write();
            var c = System.Diagnostics.Stopwatch.StartNew();
            var got = RecheckDelta.Read(wpath, order);
            _out.WriteLine(FormattableString.Invariant($"PILOT worst case: {refRec.FormKey} of {Path.GetFileName(order[0])} moved 10 units, read back against {order.Count} plugins in {c.Elapsed.TotalSeconds:0.00} s: {got.Class}; {string.Join(", ", got.Refs.Select(r => $"{r.Key} {r.Kind} from {r.WinnerPlugin}"))}; other: {string.Join(", ", got.Other)}"));
            Assert.Equal(PatchChange.Moved, Assert.Single(got.Refs).Kind);
            return;
        }
        if (state == "none")
        {
            // the read alone, for its cost (a trial patch whose staged edits were not saved)
            var c = System.Diagnostics.Stopwatch.StartNew();
            var only = RecheckDelta.Read(patch, order);
            _out.WriteLine(FormattableString.Invariant($"PILOT read {only.Plugin} against {order.Count} plugins in {c.Elapsed.TotalSeconds:0.00} s: {only.Class}; {only.Refs.Count} references ({string.Join(", ", only.Refs.GroupBy(r => r.Kind).Select(g => $"{g.Count()} {g.Key}"))}); winners from {string.Join(", ", only.Refs.GroupBy(r => r.WinnerPlugin).Select(g => $"{g.Key} {g.Count()}"))}"));
            Assert.Equal(PatchClass.Moves, only.Class);
            return;
        }
        static Vec3 V(System.Text.Json.JsonElement a) => new(a[0].GetSingle(), a[1].GetSingle(), a[2].GetSingle());
        static Vec3 R(System.Text.Json.JsonElement a) => new(a[0].GetSingle() * MathF.PI / 180, a[1].GetSingle() * MathF.PI / 180, a[2].GetSingle() * MathF.PI / 180);
        using var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(state));
        var net = doc.RootElement.GetProperty("pending").EnumerateArray().Select(e => new PendingEdit(FormKey.Factory(e.GetProperty("ref").GetString()!),
            new ViewProbe.RefPlacementEdit.Pose(V(e.GetProperty("before").GetProperty("position")), R(e.GetProperty("before").GetProperty("rotationDegrees")), 1f),
            new ViewProbe.RefPlacementEdit.Pose(V(e.GetProperty("after").GetProperty("position")), R(e.GetProperty("after").GetProperty("rotationDegrees")), 1f),
            e.GetProperty("disable").GetBoolean())).ToList();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var d = RecheckDelta.Read(patch, order);
        var readSeconds = clock.Elapsed.TotalSeconds;
        var check = RecheckDelta.Against(d, net.Select(Recheck.Asked).ToList());
        _out.WriteLine(FormattableString.Invariant($"PILOT read {d.Plugin} against {order.Count} plugins in {readSeconds:0.00} s: {d.Class}; {d.Refs.Count} references ({string.Join(", ", d.Refs.GroupBy(r => r.Kind).Select(g => $"{g.Count()} {g.Key}"))}), {d.Containers.Count} parent records, {d.Other.Count} other; winners from {string.Join(", ", d.Refs.GroupBy(r => r.WinnerPlugin).Select(g => $"{g.Key} {g.Count()}"))}; against {net.Count} staged edits: {check.Sentence ?? "exact"}"));
        Assert.Equal(PatchClass.Moves, d.Class);
        Assert.True(check.Exact, check.Sentence);
    }

    /// <summary>R5: a patch carrying a navmesh (NAVM in its cell, NAVI at the top) is outside the placement class; the nudge words say
    /// navigation is not judged, and an overlap re-check's banner states that it does not judge navigation.</summary>
    [Fact]
    public void A_patch_that_changes_a_navmesh_is_never_proved_sound_for_navigation_by_a_placement_proof()
    {
        var d = RecheckDelta.Read(Patch("PNav", p =>
        {
            var data = new NavigationMeshData { NavmeshVersion = 12, Parent = new CellNavmeshParent { Parent = new FormLink<ICellGetter>(Cell) } };
            data.Vertices.Add(new P3Float(0, 0, 0)); data.Vertices.Add(new P3Float(100, 0, 0)); data.Vertices.Add(new P3Float(0, 100, 0));
            data.Min = new P3Float(0, 0, 0); data.Max = new P3Float(100, 100, 0);
            data.Triangles.Add(new NavmeshTriangle { Vertices = new P3Int16(0, 1, 2), EdgeLink_0_1 = -1, EdgeLink_1_2 = -1, EdgeLink_2_0 = -1 });
            var cell = p.Cells.Records[0].SubBlocks[0].Cells[0];
            cell.NavigationMeshes.Add(new NavigationMesh(new FormKey(p.ModKey, 0x901), Rel) { Data = data });
            p.NavigationMeshInfoMaps.Add(new NavigationMeshInfoMap(new FormKey(p.ModKey, 0x902), Rel) { NavMeshVersion = 12 });
        }, (A, MoveTo(40))), Order);
        Assert.Equal(PatchClass.Outside, d.Class);
        Assert.Equal(2, d.Navmesh.Count);
        var what = Recheck.OutsideWhat(d);
        Assert.Contains("it changes 2 navmesh record(s), and navigation is not judged by this proof", what);
        Assert.DoesNotContain("is another record", what);
        var plain = new RecheckResult(new RowVerdict("open", "resolved", "repaired", "resolved."), Array.Empty<RowVerdict>(), "verdict", Array.Empty<string>(), "b", 1) { Delta = d };
        Assert.Contains("navigation is not shown sound by it", Recheck.Banner(1, plain));
        var moved = RecheckDelta.Read(Patch("PNoNav", (A, MoveTo(40))), Order);
        Assert.Empty(moved.Navmesh);
        Assert.DoesNotContain("navmesh", Recheck.Banner(1, plain with { Delta = moved }));
    }

    [Fact]
    public void A_reference_with_no_winner_is_a_new_record()
    {
        var d = RecheckDelta.Read(Patch("PNew", (A, MoveTo(40))), new[] { LaterPath });   // the master left out: A has no winner
        Assert.Equal(PatchChange.Created, Assert.Single(d.Refs).Kind);
        Assert.Equal(PatchClass.Outside, d.Class);
    }
}
