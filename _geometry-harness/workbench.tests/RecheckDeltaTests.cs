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

    public RecheckDeltaTests()
    {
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
        Assert.Equal(callers, g.At.Single(x => x.Key == A.ToString()));
        Assert.Equal((E.ToString(), new Vec3(400, 0, 0), new Vec3(900, 0, 0)), g.At.Single(x => x.Key == E.ToString()));
        // with no places from the caller, both come from the read-back
        var none = RecheckDelta.Enlarge(new[] { A.ToString() }, null, d);
        Assert.Equal((A.ToString(), new Vec3(0, 0, 0), new Vec3(40, 0, 0)), none.At.Single(x => x.Key == A.ToString()));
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

    [Fact]
    public void A_reference_with_no_winner_is_a_new_record()
    {
        var d = RecheckDelta.Read(Patch("PNew", (A, MoveTo(40))), new[] { LaterPath });   // the master left out: A has no winner
        Assert.Equal(PatchChange.Created, Assert.Single(d.Refs).Kind);
        Assert.Equal(PatchClass.Outside, d.Class);
    }
}
