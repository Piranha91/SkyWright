using System.Drawing;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using SkyWright.Core;
using SkyWright.Engine;
using ViewProbe;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>The write step's gate and hand-over of the record view's choices, on an MO2 instance holding the worked example
/// (Skyrim.esm; Lux.esp the lighting; CityMod.esp loading after it; WaterMod.esp the water height): while a carried parent
/// has a value open the gate refuses in one sentence naming it and the way into the view; a choice made in the view
/// (<see cref="ParentTakesSeam"/>) settles it, and the app's commit writes it into the patch.</summary>
[Trait("tier", "integration")]
public sealed class ParentGateTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "sw-gate-" + Guid.NewGuid().ToString("N"));
    string Instance => Path.Combine(_root, "instance");
    string Mods => Path.Combine(Instance, "mods");
    string Profile => Path.Combine(Instance, "profiles", "Default");
    string Data => Path.Combine(_root, "game", "Data");
    string Output => Path.Combine(_root, "output");
    readonly FormKey _cell, _child;
    readonly Cell _vanilla;
    readonly string _patch = "GatePatch" + Guid.NewGuid().ToString("N")[..8];   // the seam is per patch name: one per test
    static readonly ModKey Master = ModKey.FromNameAndExtension("Skyrim.esm");
    static readonly Color VanillaAmbient = Color.FromArgb(0, 46, 40, 34), LuxAmbient = Color.FromArgb(0, 92, 78, 64), CityAmbient = Color.FromArgb(0, 120, 96, 72);
    static readonly RefPlacementEdit.Pose Before = new(new Vec3(10, 20, 30), new Vec3(0, 0, 0), 1);

    public ParentGateTests()
    {
        Directory.CreateDirectory(Data); Directory.CreateDirectory(Profile); Directory.CreateDirectory(Output);
        var master = new SkyrimMod(Master, SkyrimRelease.SkyrimSE);
        var obj = master.Statics.AddNew(); obj.EditorID = "GateObject";
        var cell = new Cell(master.GetNextFormKey(), SkyrimRelease.SkyrimSE)
        {
            EditorID = "GateCell", Flags = Cell.Flag.IsInteriorCell, WaterHeight = 0,
            Lighting = new Mutagen.Bethesda.Skyrim.CellLighting { AmbientColor = VanillaAmbient, FogNear = 64 },
        };
        var child = new PlacedObject(master.GetNextFormKey(), SkyrimRelease.SkyrimSE)
            { EditorID = "GateChild", Placement = new Placement { Position = new P3Float(10, 20, 30), Rotation = new P3Float(0, 0, 0) } };
        child.Base.SetTo(obj); cell.Temporary.Add(child); PutCell(master, cell);
        _cell = cell.FormKey; _child = child.FormKey;
        _vanilla = cell.DeepCopy(); _vanilla.Temporary.Clear();
        Save(master);
        Save(Variant("Lux", c => c.Lighting!.AmbientColor = LuxAmbient), Master);
        Save(Variant("CityMod", c => c.Lighting!.AmbientColor = CityAmbient), Master);   // its own lighting: a conflict with Lux
        Save(Variant("WaterMod", c => c.WaterHeight = 96), Master);
        File.WriteAllText(Path.Combine(Instance, "ModOrganizer.ini"),
            "[General]\ngameName=Skyrim Special Edition\nselected_profile=@ByteArray(Default)\ngamePath=@ByteArray("
            + Path.Combine(_root, "game").Replace(@"\", @"\\") + ")\n");
        var names = new[] { "Skyrim.esm", "Lux.esp", "CityMod.esp", "WaterMod.esp" };
        File.WriteAllLines(Path.Combine(Profile, "loadorder.txt"), names);
        File.WriteAllLines(Path.Combine(Profile, "plugins.txt"), names.Select(n => "*" + n));
        File.WriteAllLines(Path.Combine(Profile, "modlist.txt"), names.Reverse().Select(n => "+" + Path.GetFileNameWithoutExtension(n)));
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

    WriteTarget Target => new(Instance, "Default", Data, Output);
    string Plugin => _patch + ".esp";
    string NewPatch => Path.Combine(Output, "(new patch)", Plugin);

    [Fact]
    public void AnOpenConflictStopsTheWriteInOneSentenceWithTheWayIn()
    {
        var checks = ParentGate.Check(Target, new[] { _cell }, NewPatch);
        Assert.Equal(1, Assert.Single(checks).Open);
        var said = ParentGate.Refusal(checks);
        Assert.NotNull(said);
        Assert.Contains("Ambient Color", said);
        Assert.Contains(FormIdToken.Of(_cell), said);
        Assert.Contains("Parent records", said);
        Assert.Contains("not written", said);
        Assert.DoesNotContain("\n", said);
    }

    [Fact]
    public async Task TheViewsChoiceSettlesTheGateAndTheCommitWritesIt()
    {
        ParentTakesSeam.Offer(Plugin, _cell, new[] { new ParentTake(_cell, "Lighting.AmbientColor", "CityMod.esp") });
        try
        {
            var checks = ParentGate.Check(Target, new[] { _cell }, NewPatch);
            Assert.Null(ParentGate.Refusal(checks));
            await using var writer = PatchWriter.OpenInProcess(Target, Path.Combine(_root, "writer"), TestCorpus.Path, _ => { });
            var answer = await writer.CommitAsync(new[] { new PendingEdit(_child, Before, Before with { Position = new Vec3(40, 50, 60) }) }, _patch, false);
            var file = Directory.GetFiles(Output, Plugin, SearchOption.AllDirectories).Single();
            using var written = SkyrimMod.CreateFromBinaryOverlay(file, SkyrimRelease.SkyrimSE);
            var cell = written.EnumerateMajorRecords<ICellGetter>().Single();
            Assert.Equal(CityAmbient.ToArgb(), cell.Lighting!.AmbientColor.ToArgb());
            Assert.Equal(96, cell.WaterHeight);   // WaterMod's change still carried
            Assert.Contains("Lux.esp", written.ModHeader.MasterReferences.Select(m => m.Master.FileName.String));   // the overruled change's plugin
        }
        finally { ParentTakesSeam.Clear(Plugin); }
    }

    [Fact]
    public async Task WithoutAChoiceTheCommitItselfRefusesAndWritesNothing()
    {
        await using var writer = PatchWriter.OpenInProcess(Target, Path.Combine(_root, "writer"), TestCorpus.Path, _ => { });
        var refused = await Assert.ThrowsAnyAsync<Exception>(() =>
            writer.CommitAsync(new[] { new PendingEdit(_child, Before, Before with { Position = new Vec3(40, 50, 60) }) }, _patch, false));
        Assert.Contains("Lighting.AmbientColor", refused.Message);
        Assert.Empty(Directory.GetFiles(Output, Plugin, SearchOption.AllDirectories));
    }

    [Fact]
    public void TheSeamHoldsChoicesPerPatchAndClearsThem()
    {
        ParentTakesSeam.Offer(Plugin, _cell, new[] { new ParentTake(_cell, "WaterHeight", "Skyrim.esm") });
        Assert.Single(ParentTakesSeam.For(Plugin));
        Assert.Empty(ParentTakesSeam.For("Other" + Plugin));
        var wire = Assert.Single(ParentTakesSeam.Wire(ParentTakesSeam.For(Plugin)));
        Assert.Equal((_cell.ToString(), "WaterHeight", "Skyrim.esm"), ((string)wire["formid"]!, (string)wire["property"]!, (string)wire["plugin"]!));
        ParentTakesSeam.Clear(Plugin);
        Assert.Empty(ParentTakesSeam.For(Plugin));
    }

    // ---- the repair desk's write (review MF2): the same choices, asked of the core in a dry run before it writes ----

    List<Dictionary<string, object?>> MoveOps() =>
        new() { new() { ["formid"] = _child.ToString(), ["field_path"] = "Placement.Position", ["value"] = "40,50,60" } };

    [Fact]
    public void TheRepairsCallCarriesTheChoicesForItsPatchOnly()
    {
        var bare = RepairParentGate.Args(MoveOps(), Plugin, Output);
        Assert.False(bare.ContainsKey("parent_takes"));
        Assert.Equal(_patch, bare["patch"]);
        ParentTakesSeam.Offer(Plugin, _cell, new[] { new ParentTake(_cell, "Lighting.AmbientColor", "Lux.esp") });
        try
        {
            var args = RepairParentGate.Args(MoveOps(), Plugin, Output);
            var row = Assert.Single((List<Dictionary<string, object?>>)args["parent_takes"]!);
            Assert.Equal(("Lighting.AmbientColor", "Lux.esp"), ((string)row["property"]!, (string)row["plugin"]!));
            Assert.False(RepairParentGate.Args(MoveOps(), "Other.esp", Output).ContainsKey("parent_takes"));
        }
        finally { ParentTakesSeam.Clear(Plugin); }
    }

    [Fact]
    public async Task TheRepairIsRefusedWhileAParentValueIsOpenAndGoesOnOnceChosen()
    {
        await using var writer = PatchWriter.OpenInProcess(Target, Path.Combine(_root, "writer"), TestCorpus.Path, _ => { });
        var open = await RepairParentGate.CheckAsync(writer, RepairParentGate.Args(MoveOps(), Plugin, Output));
        var o = Assert.Single(open);
        Assert.Equal((_cell, "Lighting.AmbientColor"), (o.Record, o.Property));
        var said = new RepairParentsOpen(open, Plugin).Message;
        Assert.Contains("Ambient Color", said); Assert.Contains("Parent records", said); Assert.Contains("not written", said);
        Assert.Empty(Directory.GetFiles(Output, Plugin, SearchOption.AllDirectories));   // the dry run wrote nothing
        ParentTakesSeam.Offer(Plugin, _cell, new[] { new ParentTake(_cell, "Lighting.AmbientColor", "Lux.esp") });
        try { Assert.Empty(await RepairParentGate.CheckAsync(writer, RepairParentGate.Args(MoveOps(), Plugin, Output))); }
        finally { ParentTakesSeam.Clear(Plugin); }
    }

    [Fact]
    public void AnAnswerWithoutJsonListsNothingOpen()
    {
        Assert.Empty(RepairParentGate.OpenIn("error: the write was refused for another reason."));
        var open = RepairParentGate.OpenIn("{\"error\":\"x\",\"parent_undecided\":[{\"formid\":\"000800:Skyrim.esm\",\"record_type\":\"cell\",\"property\":\"Name\",\"change\":{}}]}");
        Assert.Equal("Name", Assert.Single(open).Property);
        // the navedit route cannot carry choices yet: its refusal says so instead of sending the modder to choose
        var navedit = new RepairParentsOpen(open, "WbNavRepair.esp", viaNavedit: true).Message;
        Assert.Contains("navedit", navedit); Assert.Contains("cannot take those choices yet", navedit);
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* fixture cleanup */ } }
}
