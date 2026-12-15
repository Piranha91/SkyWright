using HarnessShared;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using SkyWright.Engine;
using ViewProbe;
using Workbench;
using Xunit;
using SkCell = Mutagen.Bethesda.Skyrim.Cell;

namespace WorkbenchTests;

/// <summary>M4d (review RM4c-1): two statics whose Is-Marker flag is clear on one ordinary one-shape mesh written loose in
/// the mod folder, one named "marker" (TestMarkerCrate), one not (TestCrate); nothing names either.</summary>
public sealed class MeshReadWorld : IDisposable
{
    static readonly SkyrimRelease Rel = SkyrimRelease.SkyrimSE;
    internal static readonly ModKey Master = new("HcWbMeshRead", ModType.Master);
    static FormKey K(uint id) => new(Master, id);
    internal static readonly FormKey Crate = K(0x801), MarkerCrate = K(0x802), Cell = K(0x803);
    internal static readonly FormKey CrateRef = K(0x810), MarkerCrateRef = K(0x811);

    public string Root { get; }
    public string Instance => Path.Combine(Root, "instance");
    public string DataDir => Path.Combine(Root, "game", "Data");
    string ModDir => Path.Combine(Instance, "mods", "MrMaster");

    static PlacedObject Ref(FormKey key, FormKey baseKey, float x)
    {
        var r = new PlacedObject(key, Rel) { EditorID = $"HcWbMr{key.ID:X}", Placement = new Placement { Position = new P3Float(x, 0, 0), Rotation = new P3Float(0, 0, 0) } };
        r.Base.SetTo(baseKey);
        return r;
    }

    public MeshReadWorld()
    {
        Root = Path.Combine(Path.GetTempPath(), "hc-wb-meshread-" + Guid.NewGuid().ToString("N"));
        var profile = Path.Combine(Instance, "profiles", "Default");
        Directory.CreateDirectory(profile); Directory.CreateDirectory(DataDir); Directory.CreateDirectory(ModDir);
        MarkerModelWorld.WriteMesh(ModDir, @"Clutter\TestCrate01.nif", MarkerModelWorld.OneShape("TestCrate01:0"));

        var m = new SkyrimMod(Master, Rel);
        m.Statics.Add(new Static(Crate, Rel) { EditorID = "TestCrate", Model = new Model { File = @"Clutter\TestCrate01.nif" } });
        m.Statics.Add(new Static(MarkerCrate, Rel) { EditorID = "TestMarkerCrate", Model = new Model { File = @"Clutter\TestCrate01.nif" } });
        var cell = new SkCell(Cell, Rel) { EditorID = "HcWbMrCell", Flags = SkCell.Flag.IsInteriorCell };
        cell.Temporary.Add(Ref(CrateRef, Crate, 0));
        cell.Temporary.Add(Ref(MarkerCrateRef, MarkerCrate, 40));
        var block = new CellBlock { BlockNumber = 3, GroupType = GroupTypeEnum.InteriorCellBlock };
        var sub = new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock };
        sub.Cells.Add(cell); block.SubBlocks.Add(sub); m.Cells.Records.Add(block);
        m.BeginWrite.ToPath(Path.Combine(ModDir, Master.FileName.String)).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).Write();

        File.WriteAllText(Path.Combine(profile, "loadorder.txt"), "# header\r\n" + Master.FileName + "\r\n");
        File.WriteAllText(Path.Combine(profile, "plugins.txt"), "*" + Master.FileName + "\r\n");
        File.WriteAllText(Path.Combine(profile, "modlist.txt"), "# header\r\n+MrMaster\r\n");
    }

    public void Dispose() { try { Directory.Delete(Root, true); } catch { /* best effort */ } }
}

/// <summary>M4d: the base's mesh is read for the nudge's refusal only. The disable press (<see cref="DisableAction.StageAsync"/>)
/// and the commit's disable gate (<see cref="PatchWriter.CommitAsync"/>, its <c>Rules</c> source) read no mesh and build no
/// asset view; a nudge whose asset view cannot be built gets "unknown", so the name decides, and nothing is thrown. The
/// real path runs from the MO2 fixture through the in-process server and <see cref="ServerContextSource"/>; what stands in:
/// the scene (a minimal one holding the drawn reference and the source) and, in the last two, the asset view's build
/// (<see cref="ServerContextSource.AssetView"/> throws as a failed archive listing would).</summary>
[Trait("tier", "integration")]
public sealed class NudgeMarkerModelReadTests : IClassFixture<MeshReadWorld>
{
    readonly MeshReadWorld _w;
    public NudgeMarkerModelReadTests(MeshReadWorld w) => _w = w;

    static string KindsPath => Path.Combine(Path.GetDirectoryName(TestBuild.Layout.PathOf(CheckoutLayout.Piece.Registry))!, NudgeKinds.FileName);
    const string MarkerSentenceTail = ", which the game, its actors or its scripts use where it stands, so a nudge does not move it; try moving the other object of the conflict, or move this one by hand.";
    static readonly RefPlacementEdit.Pose Home = new(new Vec3(0, 0, 0), new Vec3(0, 0, 0), 1f);

    PatchWriter Writer()
    {
        var id = Guid.NewGuid().ToString("N");
        var output = Path.Combine(_w.Root, "out-" + id); Directory.CreateDirectory(output);
        return PatchWriter.OpenInProcess(new WriteTarget(_w.Instance, "Default", _w.DataDir, output), Path.Combine(_w.Root, "hcdata-" + id), TestCorpus.Path, _ => { });
    }

    /// <summary>The scene the disable press is given: the drawn reference and the context source, nothing else.</summary>
    sealed class Scene : IWorkbenchScene
    {
        internal Scene(EditSession s, IContextSource src) { Session = s; ContextSource = src; }
        public EditSession Session { get; }
        public IContextSource? ContextSource { get; }
        public string? Cell => null;
        public string Status => "";
        public string? CellOf(FormKey key) => null;
        public void Select(FormKey? key) => Session.Select(key);
        public void AfterStage() { }
        public Task<string?> CommitAsync(bool dryRun, string patch) => throw new NotSupportedException("this test scene does not commit");
        public string? CommitRefusal => null;
        public Task<string?> StartRecheck(string patch) => throw new NotSupportedException("this test scene does not re-check");
        public Task? RecheckRunning => null;
        public RecheckResult? LastRecheck => null;
        public string? RecheckRefusal => null;
        public bool Rechecking => false;
    }

    [Fact]
    public async Task Timing_marks_follow_the_reads_without_repeating_or_skipping_the_marker_check()
    {
        await using var w = Writer();
        var src = new ServerContextSource(Task.FromResult(w), _ => null);
        var steps = new List<(string Step, int Reads)>();
        var timed = await NudgeRule.ReadAsync(src, MeshReadWorld.CrateRef, step => steps.Add((step, src.MarkerModelReads)));
        Assert.Equal(new[] { ("ownFacts", 0), ("references", 0), ("markerModel", 1) }, steps);
        var plain = await NudgeRule.ReadAsync(src, MeshReadWorld.CrateRef);
        var kinds = NudgeKinds.Load(KindsPath);
        Assert.Equal(NudgeRule.Refusal(plain, kinds), NudgeRule.Refusal(timed, kinds));
        Assert.Equal(2, src.MarkerModelReads);
    }

    [Fact]
    public async Task A_disable_press_on_an_ordinary_object_reads_no_mesh()
    {
        await using var w = Writer();
        var src = new ServerContextSource(Task.FromResult(w), _ => null);
        var scene = new Scene(new EditSession(new[] { DisableTests.Drawn(MeshReadWorld.CrateRef, Home.Position, Home.Rotation, 1f) }), src);
        var said = await DisableAction.StageAsync(scene, MeshReadWorld.CrateRef);
        Assert.StartsWith($"Staged {MeshReadWorld.CrateRef} as initially disabled — write the edit to apply it.", said);
        Assert.Equal(0, src.MarkerModelReads);
    }

    [Fact]
    public async Task The_commits_disable_gate_reads_no_mesh()
    {
        await using var w = Writer();
        var ex = await Record.ExceptionAsync(() => w.CommitAsync(new[] { new PendingEdit(MeshReadWorld.CrateRef, Home, Home, Disable: true) }, "WbMrDry", dryRun: true));
        Assert.True(ex is null, $"the dry run of a disable was refused: {ex?.Message}");
        Assert.Equal(0, w.Rules.MarkerModelReads);
    }

    /// <summary>The nudge's facts and refusal over a source whose asset view cannot be built, asked as M4c's tests ask them
    /// (<see cref="DisableRule.ReadAsync"/>, then <see cref="NudgeRule.Refusal"/>, which reads the base's model when it asks).</summary>
    async Task<(Exception? Thrown, string? Refusal, string? Note, int Reads)> JudgeWithoutAssetView(FormKey key)
    {
        await using var w = Writer();
        var src = new ServerContextSource(Task.FromResult(w), _ => null)
        {
            AssetView = _ => throw new IOException("stand-in: the profile's archives could not be listed"),
        };
        try
        {
            var f = await DisableRule.ReadAsync(src, key);
            object? flag = f.BaseMarkerFlag;
            Assert.True(flag is false, $"the fixture's base flag for {key} read {flag ?? "unread"}, not clear");
            var (refusal, note) = NudgeRule.Refusal(f, NudgeKinds.Load(KindsPath));
            return (null, refusal, note, src.MarkerModelReads);
        }
        catch (IOException e) { return (e, null, null, src.MarkerModelReads); }
    }

    [Fact]
    public async Task When_the_asset_view_cannot_be_built_a_name_that_says_marker_refuses_the_nudge()
    {
        var (thrown, refusal, _, reads) = await JudgeWithoutAssetView(MeshReadWorld.MarkerCrateRef);
        Assert.True(thrown is null, $"the nudge's read threw: {thrown?.Message}");
        Assert.Equal($"{MeshReadWorld.MarkerCrateRef} is a marker (TestMarkerCrate)" + MarkerSentenceTail, refusal);
        Assert.Equal(1, reads);
    }

    [Fact]
    public async Task When_the_asset_view_cannot_be_built_an_ordinary_name_can_be_nudged()
    {
        var (thrown, refusal, note, reads) = await JudgeWithoutAssetView(MeshReadWorld.CrateRef);
        Assert.True(thrown is null, $"the nudge's read threw: {thrown?.Message}");
        Assert.True(refusal is null && note is null, $"TestCrate was refused: {refusal ?? note}");
        Assert.Equal(1, reads);
    }
}
