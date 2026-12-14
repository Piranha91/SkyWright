using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using NiflySharp;
using NiflySharp.Blocks;
using NiflySharp.Structs;
using Noggog;
using Workbench;
using Xunit;
using SkCell = Mutagen.Bethesda.Skyrim.Cell;

namespace WorkbenchTests;

/// <summary>M4c (review RM4-6): statics whose Is-Marker flag is clear, each mesh written loose in its mod folder: one whose
/// mesh draws only one shape named EditorMarker (as vanilla CritterMarkerSmall on CritterLandingMarker_Small.nif), one not
/// named "marker" on an ordinary one-shape mesh at Marker\MarkerXHeading.nif, and two whose mesh file is not a NIF (one named
/// "marker", one not).</summary>
public sealed class MarkerModelWorld : IDisposable
{
    static readonly SkyrimRelease Rel = SkyrimRelease.SkyrimSE;
    internal static readonly ModKey Master = new("HcWbMarkerModel", ModType.Master);
    static FormKey K(uint id) => new(Master, id);
    internal static readonly FormKey LandingBase = K(0x801), Cell = K(0x802), HeadingPost = K(0x803), BrokenMarker = K(0x804), BrokenPost = K(0x805);
    internal static readonly FormKey LandingRef = K(0x810), HeadingPostRef = K(0x811), BrokenMarkerRef = K(0x812), BrokenPostRef = K(0x813);

    public string Root { get; }
    public string Instance => Path.Combine(Root, "instance");
    public string DataDir => Path.Combine(Root, "game", "Data");
    string ModDir => Path.Combine(Instance, "mods", "MmMaster");

    /// <summary>A NIF holding one visible four-triangle BSTriShape named <paramref name="shape"/>, written by NiflySharp.</summary>
    internal static byte[] OneShape(string shape)
    {
        var f = new NifFile();
        var version = new NiVersion { FileVersion = NiVersion.ToFile("20.2.0.7"), UserVersion = 12, StreamVersion = 100 };
        f.Create(version, withRootNode: true);
        var root = f.GetRootNodes().First();
        var v = new List<Vector3> { new(0, 0, 0), new(10, 0, 0), new(0, 10, 0), new(0, 0, 10) };
        var t = new List<Triangle> { new(0, 1, 2), new(0, 1, 3), new(0, 2, 3), new(1, 2, 3) };
        var s = new BSTriShape { Name = new(shape), Flags_ui = 0xEu, Scale = 1f };
        s.Create(version, v, t, new(), new());
        s.IsSkinned = false;
        root.Children.AddBlockRef(f.AddBlock(s));
        using var ms = new MemoryStream();
        if (f.Save(ms) != 0) throw new InvalidOperationException($"the test mesh {shape} failed to save");
        return ms.ToArray();
    }

    /// <summary>Writes <paramref name="bytes"/> at meshes\<paramref name="model"/> under <paramref name="modDir"/>.</summary>
    internal static void WriteMesh(string modDir, string model, byte[] bytes)
    {
        var path = Path.Combine(modDir, "meshes", model);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }

    static PlacedObject Ref(FormKey key, FormKey baseKey, float x)
    {
        var r = new PlacedObject(key, Rel) { EditorID = $"HcWbMm{key.ID:X}", Placement = new Placement { Position = new P3Float(x, 0, 0), Rotation = new P3Float(0, 0, 0) } };
        r.Base.SetTo(baseKey);
        return r;
    }

    public MarkerModelWorld()
    {
        Root = Path.Combine(Path.GetTempPath(), "hc-wb-markermodel-" + Guid.NewGuid().ToString("N"));
        var profile = Path.Combine(Instance, "profiles", "Default");
        Directory.CreateDirectory(profile); Directory.CreateDirectory(DataDir); Directory.CreateDirectory(ModDir);
        WriteMesh(ModDir, @"Marker\TestLandingMarker.nif", OneShape("EditorMarker"));
        WriteMesh(ModDir, @"Marker\MarkerXHeading.nif", OneShape("MarkerXHeading:0"));
        var notANif = System.Text.Encoding.ASCII.GetBytes("this file is not a NIF");
        WriteMesh(ModDir, @"Clutter\TestBroken01.nif", notANif);
        WriteMesh(ModDir, @"Clutter\TestBroken02.nif", notANif);

        var m = new SkyrimMod(Master, Rel);
        m.Statics.Add(new Static(LandingBase, Rel) { EditorID = "TestLandingMarkerSmall", Model = new Model { File = @"Marker\TestLandingMarker.nif" } });
        m.Statics.Add(new Static(HeadingPost, Rel) { EditorID = "TestHeadingPost", Model = new Model { File = @"Marker\MarkerXHeading.nif" } });
        m.Statics.Add(new Static(BrokenMarker, Rel) { EditorID = "TestBrokenMarkerPost", Model = new Model { File = @"Clutter\TestBroken01.nif" } });
        m.Statics.Add(new Static(BrokenPost, Rel) { EditorID = "TestBrokenPost", Model = new Model { File = @"Clutter\TestBroken02.nif" } });
        var cell = new SkCell(Cell, Rel) { EditorID = "HcWbMmCell", Flags = SkCell.Flag.IsInteriorCell };
        cell.Temporary.Add(Ref(LandingRef, LandingBase, 0));
        cell.Temporary.Add(Ref(HeadingPostRef, HeadingPost, 40));
        cell.Temporary.Add(Ref(BrokenMarkerRef, BrokenMarker, -40));
        cell.Temporary.Add(Ref(BrokenPostRef, BrokenPost, 80));
        var block = new CellBlock { BlockNumber = 2, GroupType = GroupTypeEnum.InteriorCellBlock };
        var sub = new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock };
        sub.Cells.Add(cell); block.SubBlocks.Add(sub); m.Cells.Records.Add(block);
        m.BeginWrite.ToPath(Path.Combine(ModDir, Master.FileName.String)).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).Write();

        File.WriteAllText(Path.Combine(profile, "loadorder.txt"), "# header\r\n" + Master.FileName + "\r\n");
        File.WriteAllText(Path.Combine(profile, "plugins.txt"), "*" + Master.FileName + "\r\n");
        File.WriteAllText(Path.Combine(profile, "modlist.txt"), "# header\r\n+MmMaster\r\n");
    }

    public void Dispose() { try { Directory.Delete(Root, true); } catch { /* best effort */ } }
}

/// <summary>The real path, as NudgeMarkerFlagTests: facts read by <see cref="DisableRule.ReadAsync"/> over
/// <see cref="ServerContextSource"/> over the in-process server and the fixture instance's own files, judged by
/// <see cref="NudgeRule.Refusal"/> with the shipped nudge-refusals.json. Every base's flag is read and clear.</summary>
[Trait("tier", "integration")]
public sealed class NudgeMarkerModelTests : IClassFixture<MarkerModelWorld>
{
    readonly MarkerModelWorld _w;
    public NudgeMarkerModelTests(MarkerModelWorld w) => _w = w;

    static string KindsPath => Path.Combine(Path.GetDirectoryName(TestBuild.Layout.PathOf(CheckoutLayout.Piece.Registry))!, NudgeKinds.FileName);
    const string MarkerSentenceTail = ", which the game, its actors or its scripts use where it stands, so a nudge does not move it; try moving the other object of the conflict, or move this one by hand.";

    async Task<(string? Refusal, string? Note)> Judge(FormKey key)
    {
        var id = Guid.NewGuid().ToString("N");
        var output = Path.Combine(_w.Root, "out-" + id); Directory.CreateDirectory(output);
        await using var w = PatchWriter.OpenInProcess(new WriteTarget(_w.Instance, "Default", _w.DataDir, output),
            Path.Combine(_w.Root, "hcdata-" + id), TestCorpus.Path, _ => { });
        var f = await DisableRule.ReadAsync(new ServerContextSource(Task.FromResult(w), _ => null), key);
        object? flag = f.BaseMarkerFlag;
        Assert.True(flag is false, $"the fixture's base flag for {key} read {flag ?? "unread"}, not clear");
        return NudgeRule.Refusal(f, NudgeKinds.Load(KindsPath));
    }

    [Fact]
    public async Task A_flag_clear_static_whose_mesh_is_only_an_editor_marker_is_refused_as_a_marker()
    {
        var (refusal, _) = await Judge(MarkerModelWorld.LandingRef);
        Assert.Equal($"{MarkerModelWorld.LandingRef} is a marker (TestLandingMarkerSmall)" + MarkerSentenceTail, refusal);
    }

    [Fact]
    public async Task A_flag_clear_static_on_a_MarkerX_mesh_is_refused_as_a_marker()
    {
        var (refusal, _) = await Judge(MarkerModelWorld.HeadingPostRef);
        Assert.Equal($"{MarkerModelWorld.HeadingPostRef} is a marker (TestHeadingPost)" + MarkerSentenceTail, refusal);
    }

    [Fact]
    public async Task A_flag_clear_static_named_marker_whose_mesh_cannot_be_read_is_refused_by_its_name()
    {
        var (refusal, _) = await Judge(MarkerModelWorld.BrokenMarkerRef);
        Assert.Equal($"{MarkerModelWorld.BrokenMarkerRef} is a marker (TestBrokenMarkerPost)" + MarkerSentenceTail, refusal);
    }

    /// <summary>Control (green before and after): with the mesh unreadable and the flag clear, an ordinary name lets it be nudged.</summary>
    [Fact]
    public async Task A_flag_clear_static_with_an_ordinary_name_whose_mesh_cannot_be_read_can_be_nudged()
    {
        var (refusal, note) = await Judge(MarkerModelWorld.BrokenPostRef);
        Assert.True(refusal is null && note is null, $"TestBrokenPost was refused: {refusal ?? note}");
    }
}
