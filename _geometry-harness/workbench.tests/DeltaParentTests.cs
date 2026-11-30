using System.Drawing;
using System.Text.Json;
using SkyWright.Core;
using SkyWright.Patch;
using SkyWright.Engine;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using ViewProbe;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>The owner's ruling of 2026-11-30 (decisions 154, 155), at the boundaries the app writes through: a parent
/// record the patch carries is built property by property from each plugin's own changes against the version it was
/// made from, and two plugins that changed one property differently are a conflict the write never settles itself.
/// The worked example: Skyrim (here DeltaMaster.esm), Lux.esp (the cell's lighting), CityMod.esp (an unaware copy with
/// the master's lighting, loading after Lux), WaterMod.esp (the cell's water height), the patch last.
/// No production instance is read.</summary>
[Trait("tier", "integration")]
public sealed class DeltaParentTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "sw-delta-" + Guid.NewGuid().ToString("N"));
    string Instance => Path.Combine(_root, "instance");
    string Mods => Path.Combine(Instance, "mods");
    string Profile => Path.Combine(Instance, "profiles", "Default");
    string Data => Path.Combine(_root, "game", "Data");
    string Output => Path.Combine(_root, "output");
    readonly FormKey _cell;
    readonly FormKey _child;
    readonly Cell _vanilla;
    static readonly ModKey Master = ModKey.FromNameAndExtension("DeltaMaster.esm");
    static readonly Color VanillaAmbient = Color.FromArgb(0, 10, 20, 30);
    static readonly Color LuxAmbient = Color.FromArgb(0, 200, 150, 100);
    static readonly Color CityAmbient = Color.FromArgb(0, 1, 2, 3);
    const float VanillaWater = 1, ModWater = 123;
    static readonly RefPlacementEdit.Pose Before = new(new Vec3(10, 20, 30), new Vec3(0, 0, 0), 1);

    public DeltaParentTests()
    {
        Directory.CreateDirectory(Data); Directory.CreateDirectory(Profile); Directory.CreateDirectory(Output);
        var master = new SkyrimMod(Master, SkyrimRelease.SkyrimSE);
        var obj = master.Statics.AddNew(); obj.EditorID = "DeltaObject";
        var cell = new Cell(master.GetNextFormKey(), SkyrimRelease.SkyrimSE)
        {
            EditorID = "DeltaCell", Flags = Cell.Flag.IsInteriorCell, WaterHeight = VanillaWater,
            Lighting = new Mutagen.Bethesda.Skyrim.CellLighting {AmbientColor = VanillaAmbient, FogNear = 5 },
        };
        var child = new PlacedObject(master.GetNextFormKey(), SkyrimRelease.SkyrimSE)
            { EditorID = "DeltaChild", Placement = new Placement { Position = new P3Float(10, 20, 30), Rotation = new P3Float(0, 0, 0) } };
        child.Base.SetTo(obj); cell.Temporary.Add(child); PutCell(master, cell);
        _cell = cell.FormKey; _child = child.FormKey;
        _vanilla = cell.DeepCopy(); _vanilla.Temporary.Clear();
        Save(master);
        Save(Variant("Lux", c => c.Lighting!.AmbientColor = LuxAmbient), Master);
        Save(Variant("CityMod", _ => { }), Master);
        Save(Variant("WaterMod", c => c.WaterHeight = ModWater), Master);
        File.WriteAllText(Path.Combine(Instance, "ModOrganizer.ini"),
            "[General]\ngameName=Skyrim Special Edition\nselected_profile=@ByteArray(Default)\ngamePath=@ByteArray("
            + Path.Combine(_root, "game").Replace(@"\", @"\\") + ")\n");
        Order("DeltaMaster.esm", "Lux.esp", "CityMod.esp", "WaterMod.esp");
    }

    SkyrimMod Variant(string name, Action<Cell> change)
    {
        var mod = new SkyrimMod(new ModKey(name, ModType.Plugin), SkyrimRelease.SkyrimSE);
        var copy = _vanilla.DeepCopy(); change(copy); PutCell(mod, copy);
        return mod;
    }

    void Save(SkyrimMod mod, params ModKey[] masters)
    {
        var dir = Path.Combine(Mods, mod.ModKey.Name); Directory.CreateDirectory(dir);
        mod.BeginWrite.ToPath(Path.Combine(dir, mod.ModKey.FileName)).WithLoadOrder(masters)
            .WithKnownMasters(masters.Select(k => new KeyedMasterStyle(k, MasterStyle.Full)).ToArray())
            .WithExtraIncludedMasters(masters).Write();
    }

    static void PutCell(SkyrimMod mod, Cell cell)
    {
        var block = new CellBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock };
        var sub = new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock };
        sub.Cells.Add(cell); block.SubBlocks.Add(sub); mod.Cells.Records.Add(block);
    }

    void Order(params string[] names)
    {
        File.WriteAllLines(Path.Combine(Profile, "loadorder.txt"), names);
        File.WriteAllLines(Path.Combine(Profile, "plugins.txt"), names.Select(n => "*" + n));
        File.WriteAllLines(Path.Combine(Profile, "modlist.txt"), names.Reverse().Select(n => "+" + Path.GetFileNameWithoutExtension(n)));
    }

    string PatchPath => Path.Combine(Output, "houseCARL - DeltaPatch", "DeltaPatch.esp");

    string BinderApply(bool dryRun = false)
    {
        using var svc = HousecarlCalls.Open(Data, Mods, Profile, Path.Combine(_root, "binder-" + Guid.NewGuid().ToString("N")), TestCorpus.Path);
        return HousecarlCalls.Invoke(svc, "housecarl_apply", new Dictionary<string, object?>
        {
            ["patch"] = "DeltaPatch", ["out_path"] = Output, ["dry_run"] = dryRun,
            ["ops"] = new[] { new Dictionary<string, object?> { ["formid"] = _child.ToString(), ["field_path"] = "Placement.Position", ["value"] = "40,50,60" } },
        }, default);
    }

    async Task<string> Commit()
    {
        await using var writer = PatchWriter.OpenInProcess(new WriteTarget(Instance, "Default", Data, Output),
            Path.Combine(_root, "writer-" + Guid.NewGuid().ToString("N")), TestCorpus.Path, _ => { });
        return await writer.CommitAsync(new[] { new PendingEdit(_child, Before, Before with { Position = new Vec3(40, 50, 60) }) }, "DeltaPatch", false);
    }

    /// <summary>The written patch's cell: Lux's lighting, WaterMod's water height, the moved child, and Lux and WaterMod
    /// as masters; CityMod, which changed nothing, contributes nothing and is not needed.</summary>
    void AssertWorkedExample(string answer)
    {
        Assert.True(File.Exists(PatchPath), answer);
        using var written = SkyrimMod.CreateFromBinaryOverlay(PatchPath, SkyrimRelease.SkyrimSE);
        var cell = written.EnumerateMajorRecords<ICellGetter>().Single();
        Assert.Equal(LuxAmbient.ToArgb(), cell.Lighting!.AmbientColor.ToArgb());
        Assert.Equal(5, cell.Lighting.FogNear);
        Assert.Equal(ModWater, cell.WaterHeight);
        Assert.Equal(Cell.Flag.IsInteriorCell, cell.Flags);
        Assert.Equal(new P3Float(40, 50, 60), written.EnumerateMajorRecords<IPlacedObjectGetter>().Single().Placement!.Position);
        var masters = written.ModHeader.MasterReferences.Select(m => m.Master.FileName.String).ToList();
        Assert.Contains("Lux.esp", masters);
        Assert.Contains("WaterMod.esp", masters);
        Assert.DoesNotContain("CityMod.esp", masters);
    }

    [Fact]
    public void TheBinderCarriesEachPluginsOwnChangeToTheCell() => AssertWorkedExample(BinderApply());

    [Fact]
    public async Task TheAppsCommitCarriesEachPluginsOwnChangeToTheCell() => AssertWorkedExample(await Commit());

    /// <summary>CityMod with its own lighting is a real second change: nothing is picked, nothing is written, and the
    /// answer names the cell, the property and both plugins.</summary>
    void MakeCityModLighting() => Save(Variant("CityMod", c => c.Lighting!.AmbientColor = CityAmbient), Master);

    void AssertConflictSentence(string text)
    {
        Assert.Contains("Lighting", text);
        Assert.Contains("Lux.esp", text);
        Assert.Contains("CityMod.esp", text);
        Assert.Contains(_cell.ID.ToString("X6"), text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("choose", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("nothing was written", text);
        Assert.DoesNotContain("WaterHeight", text);
    }

    [Fact]
    public void TwoPluginsChangingTheLightingAreAConflictTheBinderDoesNotPick()
    {
        MakeCityModLighting();
        var answer = BinderApply();
        Assert.StartsWith("error:", answer);
        AssertConflictSentence(answer);
        Assert.Empty(Directory.GetFileSystemEntries(Output));
    }

    [Fact]
    public void TheDryRunReportsTheSameConflict()
    {
        MakeCityModLighting();
        var answer = BinderApply(dryRun: true);
        Assert.StartsWith("error:", answer);
        AssertConflictSentence(answer);
        Assert.Empty(Directory.GetFileSystemEntries(Output));
    }

    [Fact]
    public async Task TheAppsCommitShowsTheConflictAsOneSentence()
    {
        MakeCityModLighting();
        var refused = await Assert.ThrowsAnyAsync<Exception>(Commit);
        AssertConflictSentence(refused.Message);
        Assert.False(File.Exists(PatchPath));
    }

    /// <summary>A patch made from Lux.esp (Lux is its master) that sets the lighting back to vanilla changed it against
    /// what it was made from: it is intentional, it supersedes Lux (it knew), and no conflict is raised.</summary>
    [Fact]
    public void APatchMadeFromLuxThatRestoresVanillaLightingIsKept()
    {
        var lux = ModKey.FromNameAndExtension("Lux.esp");
        Save(Variant("LuxUndo", _ => { }), Master, lux);
        Order("DeltaMaster.esm", "Lux.esp", "LuxUndo.esp", "CityMod.esp", "WaterMod.esp");
        var answer = BinderApply();
        Assert.True(File.Exists(PatchPath), answer);
        using var written = SkyrimMod.CreateFromBinaryOverlay(PatchPath, SkyrimRelease.SkyrimSE);
        var cell = written.EnumerateMajorRecords<ICellGetter>().Single();
        Assert.Equal(VanillaAmbient.ToArgb(), cell.Lighting!.AmbientColor.ToArgb());
        Assert.Equal(ModWater, cell.WaterHeight);
        Assert.Contains(written.ModHeader.MasterReferences, m => m.Master.FileName.String == "LuxUndo.esp");
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* fixture cleanup */ } }
}
