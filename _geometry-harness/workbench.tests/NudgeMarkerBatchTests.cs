using HarnessShared;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using Workbench;
using Xunit;
using SkCell = Mutagen.Bethesda.Skyrim.Cell;

namespace WorkbenchTests;

/// <summary>T2-2: flag-clear statics written loose in one mod folder, MbMaster: TestCrate on an ordinary mesh
/// (Clutter\TestCrate01.nif), TestBarrel on an EditorMarker-only mesh (Clutter\TestBarrel01.nif), and TestMarkerCrate, whose
/// name says marker, on an ordinary mesh (Clutter\TestPost01.nif). Six references: five alternate crate and barrel, the
/// sixth is the marker-named crate.</summary>
public sealed class MeshBatchWorld : IDisposable
{
    static readonly SkyrimRelease Rel = SkyrimRelease.SkyrimSE;
    internal static readonly ModKey Master = new("HcWbMeshBatch", ModType.Master);
    static FormKey K(uint id) => new(Master, id);
    internal static readonly FormKey Crate = K(0x801), Barrel = K(0x802), MarkerCrate = K(0x804), Cell = K(0x803);
    /// <summary>R1, R3, R5 are crates; R2, R4 barrels; R6 the marker-named crate.</summary>
    internal static readonly FormKey R1 = K(0x810), R2 = K(0x811), R3 = K(0x812), R4 = K(0x813), R5 = K(0x814), R6 = K(0x815);

    public string Root { get; }
    public string Instance => Path.Combine(Root, "instance");
    public string DataDir => Path.Combine(Root, "game", "Data");
    string ModDir => Path.Combine(Instance, "mods", "MbMaster");

    static PlacedObject Ref(FormKey key, FormKey baseKey, float x)
    {
        var r = new PlacedObject(key, Rel) { EditorID = $"HcWbMb{key.ID:X}", Placement = new Placement { Position = new P3Float(x, 0, 0), Rotation = new P3Float(0, 0, 0) } };
        r.Base.SetTo(baseKey);
        return r;
    }

    public MeshBatchWorld()
    {
        Root = Path.Combine(Path.GetTempPath(), "hc-wb-meshbatch-" + Guid.NewGuid().ToString("N"));
        var profile = Path.Combine(Instance, "profiles", "Default");
        Directory.CreateDirectory(profile); Directory.CreateDirectory(DataDir); Directory.CreateDirectory(ModDir);
        MarkerModelWorld.WriteMesh(ModDir, @"Clutter\TestCrate01.nif", MarkerModelWorld.OneShape("TestCrate01:0"));
        MarkerModelWorld.WriteMesh(ModDir, @"Clutter\TestBarrel01.nif", MarkerModelWorld.OneShape("EditorMarker"));
        MarkerModelWorld.WriteMesh(ModDir, @"Clutter\TestPost01.nif", MarkerModelWorld.OneShape("TestPost01:0"));

        var m = new SkyrimMod(Master, Rel);
        m.Statics.Add(new Static(Crate, Rel) { EditorID = "TestCrate", Model = new Model { File = @"Clutter\TestCrate01.nif" } });
        m.Statics.Add(new Static(Barrel, Rel) { EditorID = "TestBarrel", Model = new Model { File = @"Clutter\TestBarrel01.nif" } });
        m.Statics.Add(new Static(MarkerCrate, Rel) { EditorID = "TestMarkerCrate", Model = new Model { File = @"Clutter\TestPost01.nif" } });
        var cell = new SkCell(Cell, Rel) { EditorID = "HcWbMbCell", Flags = SkCell.Flag.IsInteriorCell };
        cell.Temporary.Add(Ref(R1, Crate, 0)); cell.Temporary.Add(Ref(R2, Barrel, 40)); cell.Temporary.Add(Ref(R3, Crate, 80));
        cell.Temporary.Add(Ref(R4, Barrel, 120)); cell.Temporary.Add(Ref(R5, Crate, 160)); cell.Temporary.Add(Ref(R6, MarkerCrate, 200));
        var block = new CellBlock { BlockNumber = 3, GroupType = GroupTypeEnum.InteriorCellBlock };
        var sub = new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock };
        sub.Cells.Add(cell); block.SubBlocks.Add(sub); m.Cells.Records.Add(block);
        m.BeginWrite.ToPath(Path.Combine(ModDir, Master.FileName.String)).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).Write();

        File.WriteAllText(Path.Combine(profile, "loadorder.txt"), "# header\r\n" + Master.FileName + "\r\n");
        File.WriteAllText(Path.Combine(profile, "plugins.txt"), "*" + Master.FileName + "\r\n");
        File.WriteAllText(Path.Combine(profile, "modlist.txt"), "# header\r\n+MbMaster\r\n");
    }

    public void Dispose() { try { Directory.Delete(Root, true); } catch { /* best effort */ } }
}

/// <summary>T2-2 (RCB1-1 = CB2-1): a batch nudge builds the asset view once for the whole batch and reads each object's mesh
/// through it. Each case asks through <see cref="NudgeRule.BatchRefusalsAsync"/>, the loop WorkbenchHost's batch nudge
/// runs (its one-fix rule stands in as "none"), over one writer and one <see cref="ServerContextSource"/> on the MO2 fixture
/// and the in-process server. The builds are counted through the seam the source already has,
/// <see cref="ServerContextSource.AssetView"/>, wrapped around the production <see cref="BuildingMeshes.For(WriteTarget)"/>
/// (or, in the last case, a build that throws). WorkbenchHost itself (its scopes, lane and window) is not exercised.</summary>
[Trait("tier", "integration")]
public sealed class NudgeMarkerBatchTests : IClassFixture<MeshBatchWorld>
{
    readonly MeshBatchWorld _w;
    public NudgeMarkerBatchTests(MeshBatchWorld w) => _w = w;

    static string KindsPath => Path.Combine(Path.GetDirectoryName(TestBuild.Layout.PathOf(CheckoutLayout.Piece.Registry))!, NudgeKinds.FileName);
    const string MarkerSentenceTail = ", which the game, its actors or its scripts use where it stands, so a nudge does not move it; try moving the other object of the conflict, or move this one by hand.";

    PatchWriter Writer()
    {
        var id = Guid.NewGuid().ToString("N");
        var output = Path.Combine(_w.Root, "out-" + id); Directory.CreateDirectory(output);
        return PatchWriter.OpenInProcess(new WriteTarget(_w.Instance, "Default", _w.DataDir, output), Path.Combine(_w.Root, "hcdata-" + id), TestCorpus.Path, _ => { });
    }

    sealed class Counted { internal int Builds; }

    static ServerContextSource Source(PatchWriter w, Counted c, Func<WriteTarget, BuildingMeshes>? build = null) =>
        new(Task.FromResult(w), _ => null)
        {
            AssetView = t => { Interlocked.Increment(ref c.Builds); return (build ?? BuildingMeshes.For)(t); },
        };

    static Task<(Dictionary<FormKey, string?> Refused, string? Unread)> Batch(ServerContextSource src, params FormKey[] keys) =>
        NudgeRule.BatchRefusalsAsync(src, keys, NudgeKinds.Load(KindsPath), _ => null);

    /// <summary>T2-2 test 4 (red before: 5 builds, one per object): a batch of five distinct objects builds the asset view once.</summary>
    [Fact]
    public async Task T2_4_a_batch_of_five_objects_builds_the_asset_view_once()
    {
        await using var w = Writer();
        var c = new Counted();
        var (refused, unread) = await Batch(Source(w, c), MeshBatchWorld.R1, MeshBatchWorld.R2, MeshBatchWorld.R3, MeshBatchWorld.R4, MeshBatchWorld.R5);
        Assert.Equal(5, refused.Count);
        Assert.Null(unread);
        Assert.Equal(1, c.Builds);
    }

    /// <summary>T2-2 test 6: within one batch, a barrel (EditorMarker-only mesh) asked first and a crate (ordinary mesh) asked
    /// second each get their own mesh's answer: the barrel is refused as a marker, the crate is not.</summary>
    [Fact]
    public async Task T2_6_two_models_in_one_batch_each_get_their_own_mesh_read()
    {
        await using var w = Writer();
        var c = new Counted();
        var (refused, _) = await Batch(Source(w, c), MeshBatchWorld.R2, MeshBatchWorld.R1);
        Assert.Equal($"{MeshBatchWorld.R2} is a marker (TestBarrel)" + MarkerSentenceTail, refused[MeshBatchWorld.R2]);
        Assert.Null(refused[MeshBatchWorld.R1]);
    }

    /// <summary>T2-2 test 7 (red before: no sentence, and a build tried per object): the asset view cannot be built. Every
    /// object's model is unknown, so its name decides (the barrel and the crate can be nudged, the marker-named crate is
    /// refused), the build is tried once, and one sentence says what went wrong and what to try; nothing is thrown.</summary>
    [Fact]
    public async Task T2_7_a_failed_view_build_leaves_every_object_unknown_and_says_one_sentence()
    {
        await using var w = Writer();
        var c = new Counted();
        var src = Source(w, c, _ => throw new IOException("stand-in: the profile's archives could not be listed"));
        var (refused, unread) = await Batch(src, MeshBatchWorld.R2, MeshBatchWorld.R1, MeshBatchWorld.R6);
        Assert.Equal("the marker check could not read the load order's meshes and archives (stand-in: the profile's archives could not be listed), so whether each object's model is a marker is unknown and its name decides; nudge again to read them again.", unread);
        Assert.Equal(1, c.Builds);
        Assert.Null(refused[MeshBatchWorld.R2]);
        Assert.Null(refused[MeshBatchWorld.R1]);
        Assert.Equal($"{MeshBatchWorld.R6} is a marker (TestMarkerCrate)" + MarkerSentenceTail, refused[MeshBatchWorld.R6]);
    }
}
