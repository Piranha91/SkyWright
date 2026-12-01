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
public sealed partial class DeltaParentTests : IDisposable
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
            Lighting = new Mutagen.Bethesda.Skyrim.CellLighting { AmbientColor = VanillaAmbient, FogNear = 5 },
            Grid = new CellGrid { Point = new P2Int(0, 0), Flags = (CellGrid.Flag)1 },   // the Quad1 bit (Mutagen's Quad1 is 0, an index)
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
        Assert.Contains("also masters 'Lux.esp' for its Lighting.AmbientColor", answer);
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

    // ---- the core write entry: conflicts as data, and takes ----

    static readonly Lazy<CorpusRulebook> Book = new(() => { HousecarlRulebook.Use(TestCorpus.Path); return CorpusRulebook.Load(TestCorpus.Path); });

    string PluginPath(string file) => Path.Combine(Mods, Path.GetFileNameWithoutExtension(file), file);

    WritePatchBuilder.PatchOutcome CoreApply(IReadOnlyList<ParentTake>? takes, bool dryRun = false, params string[] order)
        => CoreWrite(takes, dryRun, extend: false, order);

    WritePatchBuilder.PatchOutcome CoreWrite(IReadOnlyList<ParentTake>? takes, bool dryRun, bool extend, params string[] order)
    {
        if (order.Length == 0) order = new[] { "DeltaMaster.esm", "Lux.esp", "CityMod.esp", "WaterMod.esp" };
        Directory.CreateDirectory(Path.GetDirectoryName(PatchPath)!);
        using var r = LoadOrderResolver.Build(order.Select(PluginPath).ToList());
        return WritePatchBuilder.Apply(r, Book.Value, new[]
        {
            new WritePatchBuilder.PatchEdit { Target = _child, Path = new[] { "Placement", "Position" }, Verb = "Set", Value = extend ? "70,80,90" : "40,50,60" },
        }, PatchPath, extend: extend, dryRun: dryRun, parentTakes: takes);
    }

    /// <summary>Rewrite the written patch's cell (the patch as a user or an older SkyWright left it) and its masters.</summary>
    void EditPatchCell(Action<Cell> change, params string[] masterFiles)
    {
        var mod = SkyrimMod.CreateFromBinary(PatchPath, SkyrimRelease.SkyrimSE);
        change(mod.EnumerateMajorRecords<Cell>().Single());
        var keys = masterFiles.Select(f => ModKey.FromNameAndExtension(f)).ToArray();
        mod.BeginWrite.ToPath(PatchPath).WithLoadOrder(keys)
            .WithKnownMasters(keys.Select(k => new KeyedMasterStyle(k, MasterStyle.Full)).ToArray()).WithExtraIncludedMasters(keys).Write();
    }

    // ---- hand-back 2: a parent the destination already holds, forward on request, the masters sentence, undo ----

    /// <summary>A held cell that equals what the patch was made from changed nothing: a child-only extension brings in
    /// Lux's lighting and WaterMod's water height from below (a stale carried copy no longer masks later edits).</summary>
    [Fact]
    public void AHeldCellThatChangedNothingTakesTheChangesFromBelow()
    {
        Assert.True(CoreApply(null).Success);
        EditPatchCell(c => { c.Lighting!.AmbientColor = VanillaAmbient; c.WaterHeight = VanillaWater; }, "DeltaMaster.esm");
        var o = CoreWrite(null, false, extend: true);
        Assert.True(o.Success, o.Error);
        var cell = WrittenCell(out var masters);
        Assert.Equal(LuxAmbient.ToArgb(), cell.Lighting!.AmbientColor.ToArgb());
        Assert.Equal(ModWater, cell.WaterHeight);
        Assert.Contains("Lux.esp", masters); Assert.Contains("WaterMod.esp", masters);
        Assert.Contains("also masters", o.Warning);
    }

    /// <summary>The destination's own change against what it was made from is kept; with Lux as its master it knew Lux's
    /// lighting and overrules it; without, it is a conflict like any other.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AHeldCellsOwnChangeIsKeptOrConflicts(bool mastersLux)
    {
        Assert.True(CoreApply(null).Success);
        var own = Color.FromArgb(0, 7, 7, 7);
        EditPatchCell(c => c.Lighting!.AmbientColor = own, mastersLux ? new[] { "DeltaMaster.esm", "Lux.esp", "WaterMod.esp" } : new[] { "DeltaMaster.esm", "WaterMod.esp" });
        var o = CoreWrite(null, false, extend: true);
        if (mastersLux)
        {
            Assert.True(o.Success, o.Error);
            Assert.Equal(own.ToArgb(), WrittenCell(out _).Lighting!.AmbientColor.ToArgb());
            return;
        }
        Assert.False(o.Success);
        var conflict = Assert.Single(o.ParentConflicts);
        Assert.Equal("Lighting.AmbientColor", conflict.Property);
        Assert.Contains(conflict.Changes, c => c.Plugin == "DeltaPatch.esp");
        Assert.Contains(conflict.Changes, c => c.Plugin == "Lux.esp");
        // the user's choice settles it, the destination's own value included
        var settled = CoreWrite(new[] { new ParentTake(_cell, "Lighting.AmbientColor", "DeltaPatch.esp") }, false, extend: true);
        Assert.True(settled.Success, settled.Error);
        Assert.Equal(own.ToArgb(), WrittenCell(out var masters).Lighting!.AmbientColor.ToArgb());
        Assert.Contains("Lux.esp", masters);   // the choice overrules Lux's version: the patch loads after it
    }

    /// <summary>A manual take on a held cell is written as the destination's own change: the master's (vanilla) water.</summary>
    [Fact]
    public void AManualTakeOnAHeldCellIsWrittenAsItsOwnChange()
    {
        Assert.True(CoreApply(null).Success);
        var o = CoreWrite(new[] { new ParentTake(_cell, "WaterHeight", "DeltaMaster.esm") }, false, extend: true);
        Assert.True(o.Success, o.Error);
        Assert.Equal(VanillaWater, WrittenCell(out _).WaterHeight);
        // the next child-only write keeps it: against what the patch was made from it is now the patch's own change
        var again = CoreWrite(null, false, extend: true);
        Assert.True(again.Success, again.Error);
        Assert.Equal(VanillaWater, WrittenCell(out _).WaterHeight);
    }

    /// <summary>Forwarding a cell on request carries only what its source changed: WaterMod's water height; the lighting is
    /// Lux's, built from below, not WaterMod's vanilla copy.</summary>
    [Fact]
    public void AForwardedCellCarriesOnlyItsSourcesChanges()
    {
        using var svc = HousecarlCalls.Open(Data, Mods, Profile, Path.Combine(_root, "forward-data"), TestCorpus.Path);
        var answer = ForwardTools.Forward(svc, source: "WaterMod.esp", formids: new[] { _cell.ToString() }, patch: "DeltaForward");
        Assert.True(!answer.Contains("error:"), answer);
        Assert.Contains("forwarded only what 'WaterMod.esp' changed", answer);
        Assert.Contains("WaterHeight", answer);
        var path = Directory.GetFiles(Mods, "DeltaForward.esp", SearchOption.AllDirectories).Single();
        using var written = SkyrimMod.CreateFromBinaryOverlay(path, SkyrimRelease.SkyrimSE);
        var cell = written.EnumerateMajorRecords<ICellGetter>().Single();
        Assert.Equal(ModWater, cell.WaterHeight);
        Assert.Equal(LuxAmbient.ToArgb(), cell.Lighting!.AmbientColor.ToArgb());
        Assert.Contains(written.ModHeader.MasterReferences, m => m.Master.FileName.String == "Lux.esp");
        // forwarding the defining plugin is the documented way back to vanilla: every element is its value
        var vanilla = ForwardTools.Forward(svc, source: "DeltaMaster.esm", formids: new[] { _cell.ToString() }, patch: "DeltaVanilla");
        Assert.True(!vanilla.Contains("error:"), vanilla);
        using var back = SkyrimMod.CreateFromBinaryOverlay(Directory.GetFiles(Mods, "DeltaVanilla.esp", SearchOption.AllDirectories).Single(), SkyrimRelease.SkyrimSE);
        var vc = back.EnumerateMajorRecords<ICellGetter>().Single();
        Assert.Equal(VanillaWater, vc.WaterHeight);
        Assert.Equal(VanillaAmbient.ToArgb(), vc.Lighting!.AmbientColor.ToArgb());
    }

    /// <summary>A compressed parent (the providers' cells stored compressed) is built and read back the same way.</summary>
    [Fact]
    public void CompressedProvidersAreBuiltTheSameWay()
    {
        foreach (var name in new[] { "Lux", "WaterMod", "CityMod" })
        {
            var path = PluginPath(name + ".esp");
            var mod = SkyrimMod.CreateFromBinary(path, SkyrimRelease.SkyrimSE);
            mod.EnumerateMajorRecords<Cell>().Single().IsCompressed = true;
            mod.BeginWrite.ToPath(path).WithLoadOrder(new[] { Master })
                .WithKnownMasters(new[] { new KeyedMasterStyle(Master, MasterStyle.Full) }).Write();
        }
        AssertWorkedExample(BinderApply());
    }

    WritePatchBuilder.RemovalOutcome RemoveChild()
    {
        using var r = LoadOrderResolver.Build(new[] { "DeltaMaster.esm", "Lux.esp", "CityMod.esp", "WaterMod.esp" }.Select(PluginPath).ToList());
        return WritePatchBuilder.RemoveRecords(r, new[] { _child }, PatchPath);
    }

    /// <summary>The owner's undo rule (decisions row 162: "only remove the cell if it's identical to the current conflict
    /// winner"), test (a): the worked example's cell carries Lux's lighting over WaterMod's copy, the winner below; undo of
    /// its only child leaves the cell as it is, with Lux as a master, and says which value it still carries and whose.</summary>
    [Fact]
    public void UndoKeepsTheWorkedExamplesCellWhoseLightingDiffersFromTheWinner()
    {
        Assert.True(CoreApply(null).Success);
        var before = CellRecordBytes(PatchPath);
        var removed = RemoveChild();
        Assert.True(removed.Success, removed.Error);
        Assert.DoesNotContain(removed.Removed, x => x.Target == _cell);
        Assert.Contains($"the cell {FormIdToken.Of(_cell)} stays in the patch: it still carries Lux.esp's Ambient Color (Lighting) RGB 200,150,100, which differs from WaterMod.esp's RGB 10,20,30; remove it too if you no longer want that", removed.Note);
        Assert.Equal(before, CellRecordBytes(PatchPath));
        Assert.Contains("Lux.esp", WrittenCellMasters());
        using var written = SkyrimMod.CreateFromBinaryOverlay(PatchPath, SkyrimRelease.SkyrimSE);
        Assert.Empty(written.EnumerateMajorRecords<IPlacedObjectGetter>());
        Assert.Equal(1, removed.RemainingRecords);
    }

    /// <summary>Test (b): a carried cell identical to its winner below (WaterMod's, the only change) goes with its last child,
    /// and the patch is inert as before.</summary>
    [Fact]
    public void UndoRemovesACarriedCellIdenticalToTheWinner()
    {
        Assert.True(CoreApply(null, false, "DeltaMaster.esm", "WaterMod.esp").Success);
        WritePatchBuilder.RemovalOutcome removed;
        using (var r = LoadOrderResolver.Build(new[] { "DeltaMaster.esm", "WaterMod.esp" }.Select(PluginPath).ToList()))
            removed = WritePatchBuilder.RemoveRecords(r, new[] { _child }, PatchPath);
        Assert.True(removed.Success, removed.Error);
        Assert.Contains(removed.Removed, x => x.Target == _cell);
        Assert.Contains("also removed the carried parent cell", removed.Note);
        Assert.Equal(0, removed.RemainingRecords);
    }

    /// <summary>A built cell that holds a value of the patch's own differs from the winner, so it stays, as it is, and keeps
    /// the masters of what it carries (Lux's lighting, WaterMod's water height): the next write does not mistake them for
    /// the patch's own.</summary>
    [Fact]
    public void UndoKeepsABuiltCellWithItsOwnValueAndTheMastersOfWhatItCarries()
    {
        Assert.True(CoreApply(null).Success);
        EditPatchCell(c => c.Lighting!.FogNear = 77, "DeltaMaster.esm", "Lux.esp", "WaterMod.esp");   // the patch's own value
        var before = CellRecordBytes(PatchPath);
        var removed = RemoveChild();
        Assert.True(removed.Success, removed.Error);
        Assert.DoesNotContain(removed.Removed, x => x.Target == _cell);
        Assert.Contains("stays in the patch: it still carries", removed.Note);
        Assert.Contains("the patch's own Fog Near (Lighting) 77, which differs from WaterMod.esp's 5", removed.Note);
        Assert.Equal(before, CellRecordBytes(PatchPath));
        var masters = WrittenCellMasters();
        Assert.Contains("Lux.esp", masters); Assert.Contains("WaterMod.esp", masters);
        // the next write measures the kept cell against its masters: Lux's and WaterMod's values are theirs, not its own
        var again = CoreWrite(null, false, extend: true);
        Assert.True(again.Success, again.Error);
        var rows = Assert.Single(again.ParentPlans).Rows;
        Assert.Equal("change", rows.Single(x => x.Element == "Lighting.AmbientColor").Why);
        Assert.Equal("own", rows.Single(x => x.Element == "Lighting.FogNear").Why);
    }

    /// <summary>The app's revert sentence (PatchWriter.RevertWrittenAsync) carries the remove answer's note: the worked
    /// example's cell differs from the winner below, with or without a value of the patch's own, so it stays.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheAppsRevertSaysWhatHappenedToTheCarriedCell(bool ownValue)
    {
        await using var writer = PatchWriter.OpenInProcess(new WriteTarget(Instance, "Default", Data, Output),
            Path.Combine(_root, "writer-" + Guid.NewGuid().ToString("N")), TestCorpus.Path, _ => { });
        var answer = await writer.CommitAsync(new[] { new PendingEdit(_child, Before, Before with { Position = new Vec3(40, 50, 60) }) }, "DeltaPatch", false);
        Assert.True(File.Exists(PatchPath), answer);
        if (ownValue) EditPatchCell(c => c.Lighting!.FogNear = 77, "DeltaMaster.esm", "Lux.esp", "WaterMod.esp");
        var said = await writer.RevertWrittenAsync(_child, Path.GetDirectoryName(PatchPath)!);
        Assert.Contains($"the cell {FormIdToken.Of(_cell)} stays in the patch: it still carries Lux.esp's Ambient Color (Lighting)", said);
        Assert.Contains("it keeps the carried cell", said);
        if (ownValue) Assert.Contains("the patch's own Fog Near (Lighting) 77", said);
    }

    List<string> WrittenCellMasters()
    {
        using var written = SkyrimMod.CreateFromBinaryOverlay(PatchPath, SkyrimRelease.SkyrimSE);
        return written.ModHeader.MasterReferences.Select(m => m.Master.FileName.String).ToList();
    }

    ICellGetter WrittenCell(out List<string> masters)
    {
        using var written = SkyrimMod.CreateFromBinaryOverlay(PatchPath, SkyrimRelease.SkyrimSE);
        masters = written.ModHeader.MasterReferences.Select(m => m.Master.FileName.String).ToList();
        return written.EnumerateMajorRecords<ICellGetter>().Single().DeepCopy();
    }

    [Fact]
    public void TheConflictIsReturnedAsDataWithEachPluginsChange()
    {
        MakeCityModLighting();
        var o = CoreApply(null);
        Assert.False(o.Success);
        Assert.False(File.Exists(PatchPath));
        var conflict = Assert.Single(o.ParentConflicts);
        Assert.Equal(_cell, conflict.Record);
        Assert.Equal("Lighting.AmbientColor", conflict.Property);   // one element, as SSEEdit shows it
        Assert.Equal(new[] { "Lux.esp", "CityMod.esp" }, conflict.Changes.Select(c => c.Plugin));
        Assert.All(conflict.Changes, c => Assert.Equal("DeltaMaster.esm", c.MadeFrom));
        Assert.All(conflict.Changes, c => Assert.True(c.Complete && c.Old.Present && c.New.Present));
        Assert.NotEqual(conflict.Changes[0].New.Text, conflict.Changes[1].New.Text);
        var plan = Assert.Single(o.ParentPlans);
        Assert.Contains(plan.Changes, c => c.Property == "WaterHeight" && c.Plugin == "WaterMod.esp");
        Assert.False(plan.Settled);
        // the view's rows: the conflicted element has no result yet; every provider's value is there
        var row = plan.Rows.Single(r => r.Element == "Lighting.AmbientColor");
        Assert.Equal("conflict", row.Why); Assert.Null(row.Result);
        Assert.Equal(new[] { "Lux.esp", "CityMod.esp" }, row.ChangedBy);
        Assert.Equal(4, row.Values.Count);
        Assert.Equal("Lighting", row.Group); Assert.Equal("AmbientColor", row.Label);
        // the dry run returns the same list
        var dry = CoreApply(null, dryRun: true);
        Assert.Equal(conflict.Changes.Select(c => c.Plugin), Assert.Single(dry.ParentConflicts).Changes.Select(c => c.Plugin));
    }

    [Theory]
    [InlineData("CityMod.esp")]
    [InlineData("Lux.esp")]
    [InlineData("DeltaMaster.esm")]
    public void ATakeSettlesTheConflictAndEveryOverruledPluginBecomesAMaster(string plugin)
    {
        MakeCityModLighting();
        var o = CoreApply(new[] { new ParentTake(_cell, "Lighting", plugin) });
        Assert.True(o.Success, o.Error);
        var cell = WrittenCell(out var masters);
        var expected = plugin switch { "CityMod.esp" => CityAmbient, "Lux.esp" => LuxAmbient, _ => VanillaAmbient };
        Assert.Equal(expected.ToArgb(), cell.Lighting!.AmbientColor.ToArgb());
        Assert.Equal(ModWater, cell.WaterHeight);
        Assert.Contains("Lux.esp", masters);
        Assert.Contains("CityMod.esp", masters);
        Assert.Contains("WaterMod.esp", masters);
        var plan = Assert.Single(o.ParentPlans);
        if (plugin == "DeltaMaster.esm") Assert.Empty(plan.Sources);   // the base (WaterMod's copy) already holds the master's lighting
        else Assert.Contains(plan.Sources, s => s.Property == "Lighting.AmbientColor" && s.Taken && s.Plugin == plugin);
    }

    [Fact]
    public void AManualTakeOnAPropertyWithoutAConflictIsWritten()
    {
        var o = CoreApply(new[] { new ParentTake(_cell, "WaterHeight", "DeltaMaster.esm") });
        Assert.True(o.Success, o.Error);
        var cell = WrittenCell(out _);
        Assert.Equal(VanillaWater, cell.WaterHeight);
        Assert.Equal(LuxAmbient.ToArgb(), cell.Lighting!.AmbientColor.ToArgb());
    }

    [Theory]
    [InlineData("Lighting", "Nobody.esp", "Nobody.esp")]
    [InlineData("NotAProperty", "Lux.esp", "NotAProperty")]
    public void ATakeThatNamesNoProviderOrPropertyRefuses(string property, string plugin, string named)
    {
        var o = CoreApply(new[] { new ParentTake(_cell, property, plugin) });
        Assert.False(o.Success);
        Assert.Contains(named, o.Error);
        Assert.Contains("nothing was written", o.Error);
        Assert.False(File.Exists(PatchPath));
    }

    /// <summary>Contract item 9: one provider changing what the winner already holds writes the winner's cell as part 1
    /// does, and adds no master beyond the winner's.</summary>
    [Fact]
    public void DisjointChangesTheWinnerAlreadyHoldsChangeNothing()
    {
        var lux = ModKey.FromNameAndExtension("Lux.esp");
        Save(Variant("LuxWater", c => { c.Lighting!.AmbientColor = LuxAmbient; c.WaterHeight = ModWater; }), Master, lux);
        var o = CoreApply(null, false, "DeltaMaster.esm", "Lux.esp", "LuxWater.esp");
        Assert.True(o.Success, o.Error);
        Assert.Empty(Assert.Single(o.ParentPlans).Sources);
        Assert.Equal(CellRecordBytes(PluginPath("LuxWater.esp")), CellRecordBytes(PatchPath));
    }

    /// <summary>The coordinator's granularity ruling: two plugins changing different members of the lighting, or different
    /// bits of the cell's flags, changed different elements: both changes are carried, and nothing is a conflict.</summary>
    [Fact]
    public void DisjointMembersOfTheLightingAndBitsOfTheFlagsAreBothCarried()
    {
        Save(Variant("Fog", c => { c.Lighting!.FogFar = 9000; c.Flags |= Cell.Flag.UseSkyLighting; }), Master);
        Save(Variant("WaterMod", c => { c.WaterHeight = ModWater; c.Flags |= Cell.Flag.HasWater; }), Master);
        var o = CoreApply(null, false, "DeltaMaster.esm", "Lux.esp", "Fog.esp", "CityMod.esp", "WaterMod.esp");
        Assert.True(o.Success, o.Error);
        var cell = WrittenCell(out var masters);
        Assert.Equal(LuxAmbient.ToArgb(), cell.Lighting!.AmbientColor.ToArgb());
        Assert.Equal(9000, cell.Lighting.FogFar);
        Assert.Equal(5, cell.Lighting.FogNear);
        Assert.Equal(Cell.Flag.IsInteriorCell | Cell.Flag.UseSkyLighting | Cell.Flag.HasWater, cell.Flags);
        Assert.Equal(ModWater, cell.WaterHeight);
        Assert.Contains("Fog.esp", masters); Assert.Contains("Lux.esp", masters);
        var plan = Assert.Single(o.ParentPlans);
        Assert.Contains(plan.Sources, s => s.Property == "Flags.UseSkyLighting" && s.Plugin == "Fog.esp");
        Assert.Contains(plan.Sources, s => s.Property == "Lighting.FogFar" && s.Plugin == "Fog.esp");
    }

    /// <summary>The lab control's finding (tier 2, 2026-11-30): two mods' copies of an exterior cell carry different unused
    /// bits in the grid's "force hide land" flags (XCLC), an enum Mutagen leaves unmarked. Only the format's four quad bits
    /// are elements; the unused bits are nobody's choice and stay as the base copy has them, so they never conflict.</summary>
    [Fact]
    public void UnusedGridFlagBitsFromTwoModsAreNoConflict()
    {
        Save(Variant("Lux", c => { c.Lighting!.AmbientColor = LuxAmbient; c.Grid!.Flags = (CellGrid.Flag)unchecked((int)0xE4554A01); }), Master);
        Save(Variant("CityMod", c => c.Grid!.Flags = (CellGrid.Flag)unchecked((int)0xFA4D0A01)), Master);
        var o = CoreApply(null);
        Assert.True(o.Success, o.Error);
        var cell = WrittenCell(out _);
        Assert.Equal(LuxAmbient.ToArgb(), cell.Lighting!.AmbientColor.ToArgb());
        Assert.Equal(1, (int)cell.Grid!.Flags);   // the base (WaterMod's copy) keeps the master's bits
        Assert.DoesNotContain(Assert.Single(o.ParentPlans).Sources, s => s.Property.StartsWith("Grid."));
    }

    /// <summary>A persistent exterior reference: its cell is the worldspace's persistent top cell, and both the top cell and
    /// the worldspace have several providers. Each is built by the rule: the top cell takes Lux's lighting and WaterMod's
    /// water height, the worldspace CityMod's flag bit and WaterMod's LOD water height.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APersistentTopCellAndItsWorldspaceAreEachBuiltFromEveryPluginsChanges(bool app)
    {
        var worldKey = new FormKey(Master, 0x900);
        foreach (var path in Directory.GetFiles(Mods, "*.es?", SearchOption.AllDirectories))
        {
            var mod = SkyrimMod.CreateFromBinary(path, SkyrimRelease.SkyrimSE);
            var cell = mod.EnumerateMajorRecords<Cell>().Single();
            mod.Cells.Records.Clear(); cell.Flags &= ~Cell.Flag.IsInteriorCell; cell.MajorRecordFlagsRaw |= 0x400;
            foreach (var child in cell.Temporary) { child.MajorRecordFlagsRaw |= 0x400; cell.Persistent.Add(child); }
            cell.Temporary.Clear();
            var world = new Worldspace(worldKey, SkyrimRelease.SkyrimSE) { EditorID = "DeltaWorld", TopCell = cell, LodWaterHeight = 10 };
            if (mod.ModKey.Name == "CityMod") world.Flags |= Worldspace.Flag.NoSky;
            if (mod.ModKey.Name == "WaterMod") world.LodWaterHeight = 77;
            mod.Worldspaces.Add(world);
            var fileMasters = mod.ModKey == Master ? Array.Empty<ModKey>() : new[] { Master };
            mod.BeginWrite.ToPath(path).WithLoadOrder(fileMasters)
                .WithKnownMasters(fileMasters.Select(k => new KeyedMasterStyle(k, MasterStyle.Full)).ToArray()).Write();
        }
        var answer = app ? await Commit() : BinderApply();
        Assert.True(File.Exists(PatchPath), answer);
        using var written = SkyrimMod.CreateFromBinaryOverlay(PatchPath, SkyrimRelease.SkyrimSE);
        var w = Assert.Single(written.Worldspaces);
        Assert.Equal(Worldspace.Flag.NoSky, w.Flags & Worldspace.Flag.NoSky);
        Assert.Equal(77, w.LodWaterHeight);
        var top = w.TopCell!;
        Assert.Equal(_cell, top.FormKey);
        Assert.Equal(LuxAmbient.ToArgb(), top.Lighting!.AmbientColor.ToArgb());
        Assert.Equal(ModWater, top.WaterHeight);
        var moved = Assert.Single(top.Persistent);
        Assert.Equal(_child, moved.FormKey);
        Assert.Equal(new P3Float(40, 50, 60), ((IPlacedObjectGetter)moved).Placement!.Position);
        var masters = written.ModHeader.MasterReferences.Select(m => m.Master.FileName.String).ToList();
        Assert.Contains("CityMod.esp", masters); Assert.Contains("Lux.esp", masters); Assert.Contains("WaterMod.esp", masters);
    }

    /// <summary>Codex's review of hand-back 1 (finding 1): a localized name whose text could not be read is never equal to
    /// anything, so two unreadable names are not "no change"; the write refuses until a value is chosen. Two readable,
    /// equal names are no change.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void AnUnreadableLocalizedNameIsNeverInferred(bool luxUnreadable, bool cityUnreadable)
    {
        void Localized(string file, string text, bool dropStrings)
        {
            var path = PluginPath(file);
            var mod = SkyrimMod.CreateFromBinary(path, SkyrimRelease.SkyrimSE);
            mod.UsingLocalization = true;
            mod.EnumerateMajorRecords<Cell>().Single().Name = text;
            var masters = file == "DeltaMaster.esm" ? Array.Empty<ModKey>() : new[] { Master };
            mod.BeginWrite.ToPath(path).WithLoadOrder(masters)
                .WithKnownMasters(masters.Select(k => new KeyedMasterStyle(k, MasterStyle.Full)).ToArray()).Write();
            if (dropStrings) Directory.Delete(Path.Combine(Path.GetDirectoryName(path)!, "Strings"), true);
        }
        bool readable = !luxUnreadable && !cityUnreadable;
        // the master's own name is unreadable too where a mod's is: then both sides of a mod's change are unreadable
        if (!readable) Localized("DeltaMaster.esm", "Master name", true);
        string Esp(string n) => n + ".esp";
        void Localized2(string n, string text, bool drop) => Localized(Esp(n), text, drop);
        Localized2("Lux", readable ? "Same name" : "Lux name", luxUnreadable);
        Localized2("CityMod", readable ? "Same name" : "City name", cityUnreadable);
        var o = CoreApply(null, false, "DeltaMaster.esm", "Lux.esp", "CityMod.esp");
        if (readable)
        {
            Assert.True(o.Success, o.Error);
            Assert.Equal("Same name", WrittenCell(out _).Name?.String);
            return;
        }
        Assert.False(o.Success);
        Assert.Contains("Name", o.Error);
        Assert.Contains("could not be read", o.Error);
        Assert.Contains("nothing was written", o.Error);
        // the review's S8: what to try names the plugin whose strings are missing and the files
        Assert.Contains("restore the English strings files of", o.Error);
        Assert.Contains(luxUnreadable ? "'Lux.esp' (Strings\\Lux_English.STRINGS" : "'CityMod.esp' (Strings\\CityMod_English.STRINGS", o.Error);
        Assert.False(File.Exists(PatchPath));
        Assert.NotEmpty(Assert.Single(o.ParentPlans).Undecided);
        // the review's M2: the field a caller drives its chooser from holds them, with the unreadable plugin named
        Assert.Empty(o.ParentConflicts);
        Assert.NotEmpty(o.ParentUndecided);
        Assert.All(o.ParentUndecided, u => Assert.Equal(("Name", false), (u.Property, u.Complete)));
        Assert.Contains(o.ParentUndecided, u => u.Plugin == (luxUnreadable ? "Lux.esp" : "CityMod.esp"));
        // the dry run returns the same, and a take of a readable value settles it
        Assert.Equal(o.ParentUndecided.Select(u => u.Plugin), CoreApply(null, true, "DeltaMaster.esm", "Lux.esp", "CityMod.esp").ParentUndecided.Select(u => u.Plugin));
        if (cityUnreadable)
        {
            // an unreadable text is never written by a take either: the refusal says what to restore
            // (Lux's: the base, CityMod's copy, is carried as it is and needs no copy)
            var unreadable = CoreApply(new[] { new ParentTake(_cell, "Name", "Lux.esp") }, false, "DeltaMaster.esm", "Lux.esp", "CityMod.esp");
            Assert.False(unreadable.Success);
            Assert.Contains("'Lux.esp' (Strings\\Lux_English.STRINGS", unreadable.Error);
            Assert.False(File.Exists(PatchPath));
            return;
        }
        var settled = CoreApply(new[] { new ParentTake(_cell, "Name", "CityMod.esp") }, false, "DeltaMaster.esm", "Lux.esp", "CityMod.esp");
        Assert.True(settled.Success, settled.Error);
    }

    /// <summary>The read entry the record conflict view draws from: a row per element with every provider's value, the
    /// result and why, the made-from of every provider; nothing for the app to recompute.</summary>
    [Fact]
    public void ThePlanGivesTheViewEveryRowAndWhy()
    {
        using var r = LoadOrderResolver.Build(new[] { "DeltaMaster.esm", "Lux.esp", "CityMod.esp", "WaterMod.esp" }.Select(PluginPath).ToList());
        var plan = ParentDelta.Plan(r, _cell, PatchPath, null, out var refusal);
        Assert.Null(refusal);
        Assert.NotNull(plan);
        Assert.True(plan!.Settled);
        Assert.Equal(new[] { "DeltaMaster.esm" }, plan.MadeFromOf["Lux.esp"]);
        Assert.Equal(new[] { "DeltaMaster.esm" }, plan.MadeFromOf["CityMod.esp"]);
        Assert.Empty(plan.MadeFromOf["DeltaMaster.esm"]);
        var light = plan.Rows.Single(x => x.Element == "Lighting.AmbientColor");
        Assert.Equal(("Lux.esp", "change"), (light.Result, light.Why));
        Assert.Null(light.CannotWrite);
        Assert.Equal(plan.Rows.Count, plan.Rows.Select(x => x.Element).Distinct().Count());
        var water = plan.Rows.Single(x => x.Element == "WaterHeight");
        Assert.Equal(("WaterMod.esp", "change"), (water.Result, water.Why));
        var hasWater = plan.Rows.Single(x => x.Element == "Flags.HasWater");
        Assert.Equal(("DeltaMaster.esm", "unchanged"), (hasWater.Result, hasWater.Why));
        Assert.Equal("HasWater", hasWater.Label);
        Assert.Equal("not set", hasWater.Values["CityMod.esp"].Text);
        var taken = ParentDelta.Plan(r, _cell, PatchPath, new[] { new ParentTake(_cell, "WaterHeight", "DeltaMaster.esm") }, out _)!;
        Assert.Equal(("DeltaMaster.esm", "taken"), (taken.Rows.Single(x => x.Element == "WaterHeight").Result, taken.Rows.Single(x => x.Element == "WaterHeight").Why));
    }

    /// <summary>The masters the delta rule adds count against the writer's limit like any other, in the dry run and the
    /// write: 127 cells, each changed by one plugin and won by a later unaware copy, need 2 x 127 + the master = 255 masters
    /// (refused before anything is written); 126 cells need 253 (written).</summary>
    [Theory]
    [InlineData(126, true)]
    [InlineData(127, true)]
    [InlineData(127, false)]
    public void MastersTheDeltaRuleAddsCountAgainstTheLimit(int cells, bool dryRun)
    {
        var masterPath = PluginPath("DeltaMaster.esm");
        var master = SkyrimMod.CreateFromBinary(masterPath, SkyrimRelease.SkyrimSE);
        var obj = master.Statics.Records.First();
        var order = new List<string> { "DeltaMaster.esm" };
        var edits = new List<WritePatchBuilder.PatchEdit>();
        var mods = new List<SkyrimMod>();
        for (int i = 0; i < cells; i++)
        {
            var cell = new Cell(master.GetNextFormKey(), SkyrimRelease.SkyrimSE)
                { Flags = Cell.Flag.IsInteriorCell, WaterHeight = 1, Lighting = new Mutagen.Bethesda.Skyrim.CellLighting { FogNear = 1 } };
            var child = new PlacedObject(master.GetNextFormKey(), SkyrimRelease.SkyrimSE) { Placement = new Placement { Position = new P3Float(1, 2, 3) } };
            child.Base.SetTo(obj); cell.Temporary.Add(child); PutCell(master, cell);
            var changer = new SkyrimMod(new ModKey("LimitChange" + i, ModType.Plugin), SkyrimRelease.SkyrimSE);
            var changed = cell.DeepCopy(); changed.Temporary.Clear(); changed.Lighting!.FogNear = 100 + i; PutCell(changer, changed);
            var copy = new SkyrimMod(new ModKey("LimitCopy" + i, ModType.Plugin), SkyrimRelease.SkyrimSE);
            var same = cell.DeepCopy(); same.Temporary.Clear(); PutCell(copy, same);
            mods.Add(changer); mods.Add(copy);
            edits.Add(new WritePatchBuilder.PatchEdit { Target = child.FormKey, Path = new[] { "Placement", "Position" }, Verb = "Set", Value = "4,5,6" });
        }
        master.BeginWrite.ToPath(masterPath).WithNoLoadOrder().Write();
        foreach (var m in mods) { Save(m, Master); order.Add(m.ModKey.FileName.String); }
        Directory.CreateDirectory(Path.GetDirectoryName(PatchPath)!);
        using var r = LoadOrderResolver.Build(order.Select(PluginPath).ToList());
        var o = WritePatchBuilder.Apply(r, Book.Value, edits, PatchPath, extend: false, dryRun: dryRun);
        int needed = 2 * cells + 1;
        if (needed > 253)
        {
            Assert.False(o.Success);
            Assert.Contains($"requires {needed} masters; this Skyrim writer supports at most 253", o.Error);
            Assert.False(File.Exists(PatchPath));
            return;
        }
        Assert.True(o.Success, o.Error);
        Assert.Equal(needed, o.Masters.Count);
        Assert.Contains("LimitChange0.esp", o.Masters);
    }

    [Fact]
    public void TheMadeFromOwnerPicksTheNewestMasterBelow()
    {
        var touchers = new[] { "Skyrim.esm", "A.esp", "B.esp", "C.esp" };
        var masters = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Skyrim.esm", "A.esp" };
        Assert.Equal("A.esp", MadeFrom.Pole(touchers, "C.esp", masters));
        Assert.Equal("Skyrim.esm", MadeFrom.Pole(touchers, "A.esp", masters));
        Assert.Null(MadeFrom.Pole(touchers, "Skyrim.esm", masters));
        Assert.Equal("A.esp", MadeFrom.Pole(touchers, "Off.esp", masters));   // a plugin not among the touchers reads them all
        // what a plugin was built on: every master below it that holds the record, in load order (the Pole is the last)
        Assert.Equal(new[] { "Skyrim.esm", "A.esp" }, MadeFrom.BuiltOn(touchers, "C.esp", masters));
        Assert.Empty(MadeFrom.BuiltOn(touchers, "Skyrim.esm", masters));
        // the closure's one owner (the review's S6), with the lost-edit check's "blind" result for a header not read
        var headers = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
            { ["C.esp"] = new[] { "B.esp", "A.esp" }, ["A.esp"] = new[] { "Skyrim.esm" }, ["Skyrim.esm"] = Array.Empty<string>() };
        var (closure, blind) = MadeFrom.Masters("C.esp", p => headers.TryGetValue(p, out var m) ? m : null);
        Assert.Equal(new[] { "A.esp", "B.esp", "Skyrim.esm" }, closure.OrderBy(x => x, StringComparer.Ordinal));
        Assert.True(blind);   // B.esp's header was not read
        var lostEdit = SkyWright.Engine.RecordClashRule.Masters("C.esp", p => headers.TryGetValue(p, out var m) ? m : null);
        Assert.Equal(closure.OrderBy(x => x, StringComparer.Ordinal), lostEdit.Closure.OrderBy(x => x, StringComparer.Ordinal));
        Assert.Equal(blind, lostEdit.Blind);
    }

    [Fact]
    public void ParentPropertiesLeaveOutOwnedChildrenAndBookkeeping()
    {
        var ids = ParentDelta.PropertiesOf(_vanilla)!;
        Assert.Contains("WaterHeight", ids); Assert.Contains("Lighting.FogFar", ids); Assert.Contains("Lighting.AmbientColor", ids);
        Assert.Contains("Flags.HasWater", ids); Assert.Contains(ids, i => i.StartsWith("RecordFlags.")); Assert.Contains("Regions", ids);
        Assert.DoesNotContain("Lighting", ids); Assert.DoesNotContain("Flags", ids);
        Assert.Contains("Grid.Flags.Quad4", ids);
        // the coordinator's 16:35 ruling: LNAM (leftover flags, xEdit: ignore) and WRLD OffsetData (an offset table into
        // its own file; 53 distinct values in the 56 lab plugins that carry Tamriel's) are no elements; the water
        // velocity count goes with the velocities it counts
        Assert.DoesNotContain("LNAM", ids); Assert.DoesNotContain("XWCN", ids); Assert.DoesNotContain("XWCS", ids);
        Assert.Contains("WaterVelocity", ids); Assert.DoesNotContain(ids, i => i.StartsWith("WaterVelocity.")); Assert.DoesNotContain(ids, i => i.StartsWith("Flags.0x"));
        // the grid's land flags: the bits the field scope's integerMasks keeps (the low byte), Quad1..Quad4 by name
        Assert.Equal(new[] { "Quad1", "Quad2", "Quad3", "Quad4", "0x00000010", "0x00000020", "0x00000040", "0x00000080" }.Select(b => "Grid.Flags." + b),
                     ids.Where(i => i.StartsWith("Grid.Flags.", StringComparison.Ordinal))); Assert.DoesNotContain("Lighting.Versioning", ids);
        Assert.DoesNotContain(ids, i => i.StartsWith("RecordFlags.Compressed") || i == "RecordFlags.0x00004000");
        foreach (var no in new[] { "Temporary", "Persistent", "NavigationMeshes", "Landscape", "Timestamp", "FormVersion", "VersionControl",
                                   "MajorFlags", "FormKey", "OcclusionData", "MaxHeightData", "UnknownGroupData" })
            Assert.DoesNotContain(no, ids);
        var topic = ParentDelta.PropertiesOf(new DialogTopic(_cell, SkyrimRelease.SkyrimSE))!;
        Assert.Contains("Subtype", topic); Assert.DoesNotContain("SubtypeName", topic); Assert.DoesNotContain("Responses", topic);
        var world = ParentDelta.PropertiesOf(new Worldspace(_cell, SkyrimRelease.SkyrimSE))!;
        Assert.Contains(world, i => i.StartsWith("Parent.")); Assert.DoesNotContain("OffsetData", world); Assert.Contains("CloudModel", world);
        // every field CarriedParents.BodyOnly masks (owned children and their group bookkeeping) is no element
        foreach (var (ids2, masked) in new[]
        {
            (ids, new[] { "Landscape", "NavigationMeshes", "Persistent", "Temporary", "Timestamp", "UnknownGroupData", "PersistentTimestamp",
                          "PersistentUnknownGroupData", "TemporaryTimestamp", "TemporaryUnknownGroupData" }),
            (world, new[] { "TopCell", "SubCells", "SubCellsTimestamp", "SubCellsUnknown", "LargeReferences" }),
            (topic, new[] { "Responses", "Timestamp", "Unknown" }),
        })
            foreach (var m in masked) Assert.DoesNotContain(ids2, i => i == m || i.StartsWith(m + ".", StringComparison.Ordinal));
    }

    static byte[] CellRecordBytes(string path)
    {
        var bytes = File.ReadAllBytes(path);
        byte[]? Find(int start, int end)
        {
            for (int at = start; at < end;)
            {
                var sig = System.Text.Encoding.ASCII.GetString(bytes, at, 4);
                int size = checked((int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at + 4, 4)));
                if (sig == "GRUP") { if (Find(at + 24, at + size) is { } cell) return cell; at += size; }
                else { if (sig == "CELL") return bytes.AsSpan(at, 24 + size).ToArray(); at += 24 + size; }
            }
            return null;
        }
        return Find(0, bytes.Length) ?? throw new InvalidOperationException("no CELL: " + path);
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* fixture cleanup */ } }
}
