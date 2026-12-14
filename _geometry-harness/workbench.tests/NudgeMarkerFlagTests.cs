using HarnessShared;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using SkyWright.Engine;
using Workbench;
using Xunit;
using SkCell = Mutagen.Bethesda.Skyrim.Cell;

namespace WorkbenchTests;

/// <summary>M4 (maintainability finding 4): a base record's Is-Marker flag decides whether a nudge calls it a marker when the
/// base was read; the name ("marker" in its EditorID) decides only when it was not. One master, an interior cell, three
/// statics near one another and a reference whose base no plugin holds.</summary>
public sealed class MarkerFlagWorld : IDisposable
{
    internal static readonly SkyrimRelease Rel = SkyrimRelease.SkyrimSE;
    internal static readonly ModKey Master = new("HcWbMarkerFlag", ModType.Master);
    static FormKey K(uint id) => new(Master, id);

    internal static readonly FormKey NamedRock = K(0x801), FlaggedRock = K(0x802), HeadingLike = K(0x803), Cell = K(0x804);
    internal static readonly FormKey Missing = K(0x8FF);                // no record holds it: the base is never read
    internal static readonly FormKey NamedRockRef = K(0x810);           // (i)   TestMarkerRock, flag clear, an ordinary mesh (written)
    internal static readonly FormKey FlaggedRockRef = K(0x811);         // (ii)  TestRock, flag set
    internal static readonly FormKey HeadingLikeRef = K(0x812);         // (iii) TestXMarkerHeading, flag clear, MarkerXHeading.nif
    internal static readonly FormKey UnreadRef = K(0x813);              // its base is not in the load order

    public string Root { get; }
    public string Instance => Path.Combine(Root, "instance");
    public string DataDir => Path.Combine(Root, "game", "Data");
    string MasterPath => Path.Combine(Instance, "mods", "MfMaster", Master.FileName.String);

    static PlacedObject Ref(FormKey key, FormKey baseKey, float x)
    {
        var r = new PlacedObject(key, Rel) { EditorID = $"HcWbMf{key.ID:X}", Placement = new Placement { Position = new P3Float(x, 0, 0), Rotation = new P3Float(0, 0, 0) } };
        r.Base.SetTo(baseKey);
        return r;
    }

    public MarkerFlagWorld()
    {
        Root = Path.Combine(Path.GetTempPath(), "hc-wb-markerflag-" + Guid.NewGuid().ToString("N"));
        var profile = Path.Combine(Instance, "profiles", "Default");
        Directory.CreateDirectory(profile); Directory.CreateDirectory(DataDir); Directory.CreateDirectory(Path.GetDirectoryName(MasterPath)!);
        // (i)'s ordinary mesh, written where the record names it: one drawn shape that is not an editor marker (M4c)
        MarkerModelWorld.WriteMesh(Path.GetDirectoryName(MasterPath)!, @"Landscape\Rocks\TestRock01.nif", MarkerModelWorld.OneShape("TestRock01:0"));

        var m = new SkyrimMod(Master, Rel);
        m.Statics.Add(new Static(NamedRock, Rel) { EditorID = "TestMarkerRock", Model = new Model { File = "Landscape\\Rocks\\TestRock01.nif" } });
        m.Statics.Add(new Static(FlaggedRock, Rel) { EditorID = "TestRock", Model = new Model { File = "Landscape\\Rocks\\TestRock02.nif" }, MajorRecordFlagsRaw = 0x00800000 });
        m.Statics.Add(new Static(HeadingLike, Rel) { EditorID = "TestXMarkerHeading", Model = new Model { File = "Marker\\MarkerXHeading.nif" } });
        var cell = new SkCell(Cell, Rel) { EditorID = "HcWbMfCell", Flags = SkCell.Flag.IsInteriorCell };
        cell.Temporary.Add(Ref(NamedRockRef, NamedRock, 40));
        cell.Temporary.Add(Ref(FlaggedRockRef, FlaggedRock, -40));
        cell.Temporary.Add(Ref(HeadingLikeRef, HeadingLike, 80));
        cell.Temporary.Add(Ref(UnreadRef, Missing, -80));
        var block = new CellBlock { BlockNumber = 4, GroupType = GroupTypeEnum.InteriorCellBlock };
        var sub = new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock };
        sub.Cells.Add(cell); block.SubBlocks.Add(sub); m.Cells.Records.Add(block);
        m.BeginWrite.ToPath(MasterPath).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).Write();

        File.WriteAllText(Path.Combine(profile, "loadorder.txt"), "# header\r\n" + Master.FileName + "\r\n");
        File.WriteAllText(Path.Combine(profile, "plugins.txt"), "*" + Master.FileName + "\r\n");
        File.WriteAllText(Path.Combine(profile, "modlist.txt"), "# header\r\n+MfMaster\r\n");
    }

    public void Dispose() { try { Directory.Delete(Root, true); } catch { /* best effort */ } }
}

/// <summary>The real path: the facts are read through <see cref="ServerContextSource"/> (the in-process server over the
/// fixture instance) and judged by <see cref="NudgeRule.Refusal"/> with the shipped data/nudge-refusals.json. Only the
/// "unread base, marker by name" case stands the facts in by hand, because no read gives a name without the flag.</summary>
[Trait("tier", "integration")]
public sealed class NudgeMarkerFlagTests : IClassFixture<MarkerFlagWorld>
{
    readonly MarkerFlagWorld _w;
    public NudgeMarkerFlagTests(MarkerFlagWorld w) => _w = w;

    static string KindsPath => Path.Combine(Path.GetDirectoryName(TestBuild.Layout.PathOf(CheckoutLayout.Piece.Registry))!, NudgeKinds.FileName);
    const string MarkerSentenceTail = ", which the game, its actors or its scripts use where it stands, so a nudge does not move it; try moving the other object of the conflict, or move this one by hand.";

    async Task<DisableFacts> Read(FormKey key)
    {
        var id = Guid.NewGuid().ToString("N");
        var output = Path.Combine(_w.Root, "out-" + id); Directory.CreateDirectory(output);
        await using var w = PatchWriter.OpenInProcess(new WriteTarget(_w.Instance, "Default", _w.DataDir, output),
            Path.Combine(_w.Root, "hcdata-" + id), TestCorpus.Path, _ => { });
        return await DisableRule.ReadAsync(new ServerContextSource(Task.FromResult(w), _ => null), key);
    }

    [Fact]
    public async Task A_static_named_marker_whose_flag_is_clear_can_be_nudged()
    {
        var f = await Read(MarkerFlagWorld.NamedRockRef);
        var (refusal, note) = NudgeRule.Refusal(f, NudgeKinds.Load(KindsPath));
        string old = $"{MarkerFlagWorld.NamedRockRef} is a marker (TestMarkerRock)" + MarkerSentenceTail;
        Assert.True(refusal is null && note is null, $"TestMarkerRock (flag clear, an ordinary mesh) was refused: {refusal ?? note}");
        Assert.NotEqual(old, refusal);
    }

    [Fact]
    public async Task A_static_whose_flag_is_set_is_refused_as_a_marker()
    {
        var f = await Read(MarkerFlagWorld.FlaggedRockRef);
        var (refusal, _) = NudgeRule.Refusal(f, NudgeKinds.Load(KindsPath));
        Assert.Equal($"{MarkerFlagWorld.FlaggedRockRef} is a marker (TestRock)" + MarkerSentenceTail, refusal);
    }

    [Fact]
    public async Task A_base_that_was_not_read_is_not_called_a_marker_by_flag()
    {
        var f = await Read(MarkerFlagWorld.UnreadRef);
        Assert.True(f.BaseEditorId is null, $"the fixture's unread base gave an EditorID: {f.BaseEditorId}");
        object? flag = f.BaseMarkerFlag;
        Assert.True(flag is null, $"a base no plugin holds was reported with its marker flag {flag} instead of unread");
        var (refusal, _) = NudgeRule.Refusal(f, NudgeKinds.Load(KindsPath));
        Assert.Null(refusal);
    }

    /// <summary>Control (green before and after in behaviour; written after the fix because it needs the nullable flag): the
    /// shared rule's fallback, the name, still decides when the flag was not read. The facts stand in for a read.</summary>
    [Fact]
    public void A_base_whose_flag_was_not_read_is_still_called_a_marker_by_its_name()
    {
        var f = new DisableFacts("000813:HcWbMarkerFlag.esm", "PlacedObject", 0, false, null, null, false, null, Array.Empty<(string, string)>(), 0)
            { BaseType = "Static", BaseEditorId = "XMarkerHeading", BaseMarkerFlag = null };
        var (refusal, _) = NudgeRule.Refusal(f, NudgeKinds.Load(KindsPath));
        Assert.Equal("000813:HcWbMarkerFlag.esm is a marker (XMarkerHeading)" + MarkerSentenceTail, refusal);
    }
}
