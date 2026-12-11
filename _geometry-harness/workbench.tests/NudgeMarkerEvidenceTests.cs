using System.Diagnostics;
using System.Globalization;
using HarnessShared;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using Workbench;
using Xunit;
using Xunit.Abstractions;
using SkCell = Mutagen.Bethesda.Skyrim.Cell;

namespace WorkbenchTests;

/// <summary>CB1-3: one flag-clear static with an ordinary name (TestCrate) on Clutter\TestCrate01.nif, written loose in its
/// mod folder MfMaster, and a mod folder MfMarkerMeshes that holds no plugin, only an EditorMarker-only mesh at the same
/// path, which the mod list does not enable. Each test gets its own copy, because each changes a mesh or the mod list.</summary>
public sealed class FreshMeshWorld : IDisposable
{
    static readonly SkyrimRelease Rel = SkyrimRelease.SkyrimSE;
    internal static readonly ModKey Master = new("HcWbMeshFresh", ModType.Master);
    static FormKey K(uint id) => new(Master, id);
    internal static readonly FormKey Crate = K(0x801), Cell = K(0x803), CrateRef = K(0x810);
    internal const string Model = @"Clutter\TestCrate01.nif";

    public string Root { get; }
    public string Instance => Path.Combine(Root, "instance");
    public string DataDir => Path.Combine(Root, "game", "Data");
    string Profile => Path.Combine(Instance, "profiles", "Default");
    internal string ModDir => Path.Combine(Instance, "mods", "MfMaster");
    internal string MarkerMeshesDir => Path.Combine(Instance, "mods", "MfMarkerMeshes");

    internal static byte[] Ordinary => MarkerModelWorld.OneShape("TestCrate01:0");
    internal static byte[] EditorMarkerOnly => MarkerModelWorld.OneShape("EditorMarker");
    internal static byte[] NotANif => System.Text.Encoding.ASCII.GetBytes("this file is not a NIF");

    public FreshMeshWorld()
    {
        Root = Path.Combine(Path.GetTempPath(), "hc-wb-meshfresh-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Profile); Directory.CreateDirectory(DataDir); Directory.CreateDirectory(ModDir);
        MarkerModelWorld.WriteMesh(ModDir, Model, Ordinary);
        MarkerModelWorld.WriteMesh(MarkerMeshesDir, Model, EditorMarkerOnly);

        var m = new SkyrimMod(Master, Rel);
        m.Statics.Add(new Static(Crate, Rel) { EditorID = "TestCrate", Model = new Model { File = Model } });
        var cell = new SkCell(Cell, Rel) { EditorID = "HcWbMfCell", Flags = SkCell.Flag.IsInteriorCell };
        var r = new PlacedObject(CrateRef, Rel) { EditorID = "HcWbMf810", Placement = new Placement { Position = new P3Float(0, 0, 0), Rotation = new P3Float(0, 0, 0) } };
        r.Base.SetTo(Crate);
        cell.Temporary.Add(r);
        var block = new CellBlock { BlockNumber = 3, GroupType = GroupTypeEnum.InteriorCellBlock };
        var sub = new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock };
        sub.Cells.Add(cell); block.SubBlocks.Add(sub); m.Cells.Records.Add(block);
        m.BeginWrite.ToPath(Path.Combine(ModDir, Master.FileName.String)).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).Write();

        File.WriteAllText(Path.Combine(Profile, "loadorder.txt"), "# header\r\n" + Master.FileName + "\r\n");
        File.WriteAllText(Path.Combine(Profile, "plugins.txt"), "*" + Master.FileName + "\r\n");
        ModList("+MfMaster");
    }

    /// <summary>Rewrites the profile's modlist.txt (MO2 lists the highest priority first).</summary>
    internal void ModList(params string[] lines) =>
        File.WriteAllText(Path.Combine(Profile, "modlist.txt"), "# header\r\n" + string.Join("\r\n", lines) + "\r\n");

    /// <summary>Overwrites the mesh at the same path in MfMaster; no plugin changes.</summary>
    internal void Mesh(byte[] bytes) => MarkerModelWorld.WriteMesh(ModDir, Model, bytes);

    public void Dispose() { try { Directory.Delete(Root, true); } catch { /* best effort */ } }
}

/// <summary>CB1-3: the nudge's marker evidence follows the mesh as it is now. Each case keeps ONE writer and ONE
/// <see cref="ServerContextSource"/> for its whole life and changes no plugin; between two asks only a mesh file or the mod
/// list changes. Asked as the production nudge callers ask (WorkbenchHost's single and batch nudge): <see cref="NudgeRule.ReadAsync"/>,
/// then <see cref="NudgeRule.Refusal"/> with the shipped nudge-refusals.json. The real path runs from the MO2 fixture through
/// the in-process server and the source's asset view; what stands in: the instance is a temp folder, the meshes are small
/// NIFs NiflySharp writes, and WorkbenchHost itself (its Gate and its window) is not exercised.</summary>
[Trait("tier", "integration")]
public sealed class NudgeMarkerEvidenceTests : IDisposable
{
    readonly FreshMeshWorld _w = new();
    readonly ITestOutputHelper _out;
    public NudgeMarkerEvidenceTests(ITestOutputHelper output) => _out = output;

    static string KindsPath => Path.Combine(Path.GetDirectoryName(TestBuild.Layout.PathOf(CheckoutLayout.Piece.Registry))!, NudgeKinds.FileName);
    const string MarkerSentenceTail = ", which the game, its actors or its scripts use where it stands, so a nudge does not move it; try moving the other object of the conflict, or move this one by hand.";
    static string MarkerSentence => $"{FreshMeshWorld.CrateRef} is a marker (TestCrate)" + MarkerSentenceTail;

    PatchWriter Writer()
    {
        var id = Guid.NewGuid().ToString("N");
        var output = Path.Combine(_w.Root, "out-" + id); Directory.CreateDirectory(output);
        return PatchWriter.OpenInProcess(new WriteTarget(_w.Instance, "Default", _w.DataDir, output), Path.Combine(_w.Root, "hcdata-" + id), TestCorpus.Path, _ => { });
    }

    /// <summary>One nudge press's refusal, as the production callers read and judge it.</summary>
    static async Task<(string? Refusal, string? Note)> Press(ServerContextSource src)
    {
        var f = await NudgeRule.ReadAsync(src, FreshMeshWorld.CrateRef);
        object? flag = f.BaseMarkerFlag;
        Assert.True(flag is false, $"the fixture's base flag read {flag ?? "unread"}, not clear");
        return NudgeRule.Refusal(f, NudgeKinds.Load(KindsPath));
    }

    static void CanBeNudged((string? Refusal, string? Note) r, string when) =>
        Assert.True(r.Refusal is null && r.Note is null, $"{when}: TestCrate was refused: {r.Refusal ?? r.Note}");

    [Fact]
    public async Task A_an_ordinary_mesh_replaced_by_an_editor_marker_at_the_same_path_refuses_the_next_nudge()
    {
        await using var w = Writer();
        var src = new ServerContextSource(Task.FromResult(w), _ => null);
        CanBeNudged(await Press(src), "ordinary mesh");
        _w.Mesh(FreshMeshWorld.EditorMarkerOnly);
        var sw = Stopwatch.StartNew();
        var after = await Press(src);
        _out.WriteLine(string.Format(CultureInfo.InvariantCulture, "CB1-3-COST one nudge press's facts (NudgeRule.ReadAsync, the mesh read included) on this fixture: {0:F1} ms", sw.Elapsed.TotalMilliseconds));
        Assert.Equal(MarkerSentence, after.Refusal);
        Assert.Equal(2, src.MarkerModelReads);
    }

    [Fact]
    public async Task B_an_editor_marker_mesh_replaced_by_an_ordinary_one_lets_the_next_nudge_through()
    {
        _w.Mesh(FreshMeshWorld.EditorMarkerOnly);
        await using var w = Writer();
        var src = new ServerContextSource(Task.FromResult(w), _ => null);
        Assert.Equal(MarkerSentence, (await Press(src)).Refusal);
        _w.Mesh(FreshMeshWorld.Ordinary);
        CanBeNudged(await Press(src), "ordinary mesh after the marker");
    }

    [Fact]
    public async Task C_an_unreadable_mesh_that_becomes_a_readable_editor_marker_refuses_the_next_nudge()
    {
        _w.Mesh(FreshMeshWorld.NotANif);
        await using var w = Writer();
        var src = new ServerContextSource(Task.FromResult(w), _ => null);
        CanBeNudged(await Press(src), "unreadable mesh, ordinary name");   // unknown: the name decides
        _w.Mesh(FreshMeshWorld.EditorMarkerOnly);
        Assert.Equal(MarkerSentence, (await Press(src)).Refusal);
    }

    [Fact]
    public async Task D_an_asset_only_mod_switched_on_over_the_mesh_refuses_the_next_nudge()
    {
        await using var w = Writer();
        var src = new ServerContextSource(Task.FromResult(w), _ => null);
        CanBeNudged(await Press(src), "MfMarkerMeshes off");
        _w.ModList("+MfMarkerMeshes", "+MfMaster");   // the asset-only mod above MfMaster: its mesh wins; no plugin changes
        Assert.Equal(MarkerSentence, (await Press(src)).Refusal);
    }

    public void Dispose() => _w.Dispose();
}
