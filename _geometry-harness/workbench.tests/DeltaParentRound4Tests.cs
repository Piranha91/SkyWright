using SkyWright.Core;
using SkyWright.Patch;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Noggog;
using Mutagen.Bethesda.Skyrim;
using Xunit;

namespace WorkbenchTests;

/// <summary>Codex's review of core 3 (C:/hc-runs/2026-11-30-decouple-coord/CODEX-REVIEW-delta-parents-core3.md): its
/// must-fixes and other findings, each reproduced at the boundary the app and the tools write through.</summary>
public sealed partial class DeltaParentTests
{
    /// <summary>Broken.esp: a copy of the cell with its own water height, beside a package whose PKCU is cut short, so the
    /// index excludes the plugin as unreadable (the shape of CarriedParentWinnerTests' excluded plugin).</summary>
    void MakeBroken()
    {
        var bad = new SkyrimMod(new ModKey("Broken", ModType.Plugin), SkyrimRelease.SkyrimSE);
        var copy = _vanilla.DeepCopy(); copy.WaterHeight = 321; PutCell(bad, copy);
        bad.Packages.AddNew().EditorID = "BrokenParentPackage";
        Save(bad, Master);
        var path = PluginPath("Broken.esp");
        var bytes = File.ReadAllBytes(path);
        int pos = bytes.AsSpan().IndexOf("PKCU"u8); Assert.True(pos >= 0);
        BitConverter.GetBytes((ushort)99).CopyTo(bytes, pos + 4); File.WriteAllBytes(path, bytes);
    }

    /// <summary>MF1: the patch's cell equals WaterMod's, the readable winner below it; Broken.esp, excluded as unreadable,
    /// also holds the cell with another water height. Below the patch it may be the copy the game uses, and it was never
    /// compared: undo of the last child keeps the cell, with its masters, and says why. Above the patch (in the order) it is
    /// no concern and the cell goes. Outside the order the patch sees the whole order, so the cell stays.</summary>
    [Theory]
    [InlineData("below, patch in the order")]
    [InlineData("above, patch in the order")]
    [InlineData("patch outside the order")]
    public void UndoKeepsAParentAnUnreadablePluginMayWin(string shape)
    {
        Assert.True(CoreApply(null, false, "DeltaMaster.esm", "WaterMod.esp").Success);
        MakeBroken();
        var order = shape switch
        {
            "below, patch in the order" => new[] { PluginPath("DeltaMaster.esm"), PluginPath("WaterMod.esp"), PluginPath("Broken.esp"), PatchPath },
            "above, patch in the order" => new[] { PluginPath("DeltaMaster.esm"), PluginPath("WaterMod.esp"), PatchPath, PluginPath("Broken.esp") },
            _ => new[] { PluginPath("DeltaMaster.esm"), PluginPath("WaterMod.esp"), PluginPath("Broken.esp") },
        };
        WritePatchBuilder.RemovalOutcome removed;
        using (var r = LoadOrderResolver.Build(order.ToList()))
            removed = WritePatchBuilder.RemoveRecords(r, new[] { _child }, PatchPath);
        Assert.True(removed.Success, removed.Error);
        if (shape.StartsWith("above"))
        {
            Assert.Contains(removed.Removed, x => x.Target == _cell);
            return;
        }
        Assert.DoesNotContain(removed.Removed, x => x.Target == _cell);
        Assert.Contains($"the cell {FormIdToken.Of(_cell)} stays in the patch: whether it equals the copy the game uses without it cannot be told, since Broken.esp also holds it below the patch and could not be read this session", removed.Note);
        Assert.Contains("WaterMod.esp", WrittenCellMasters());
        using var written = SkyrimMod.CreateFromBinaryOverlay(PatchPath, SkyrimRelease.SkyrimSE);
        Assert.Equal(ModWater, written.EnumerateMajorRecords<ICellGetter>().Single().WaterHeight);
    }

    // ---- MF3: a refused write still says which parents it carries ----

    /// <summary>The cell made the persistent top cell of a worldspace, whose cloud model Lux sets in a copy saved at another
    /// form version than the base's (ACloudModelFromAnotherFormVersionNamesARemedyThatWorks's shape): the model cannot be
    /// copied, so a write that carries the worldspace refuses after planning.</summary>
    void MakeCloudModelWorld(FormKey worldKey)
    {
        foreach (var path in Directory.GetFiles(Mods, "*.es?", SearchOption.AllDirectories))
        {
            var mod = SkyrimMod.CreateFromBinary(path, SkyrimRelease.SkyrimSE);
            var cell = mod.EnumerateMajorRecords<Cell>().Single();
            mod.Cells.Records.Clear(); cell.Flags &= ~Cell.Flag.IsInteriorCell; cell.MajorRecordFlagsRaw |= 0x400;
            foreach (var child in cell.Temporary) { child.MajorRecordFlagsRaw |= 0x400; cell.Persistent.Add(child); }
            cell.Temporary.Clear();
            var world = new Worldspace(worldKey, SkyrimRelease.SkyrimSE) { EditorID = "DeltaWorld", TopCell = cell, FormVersion = 44 };
            if (mod.ModKey.Name == "Lux") { world.CloudModel = new Model { File = @"Sky\LuxClouds.nif" }; world.FormVersion = 43; }
            mod.Worldspaces.Add(world);
            var fileMasters = mod.ModKey == Master ? Array.Empty<ModKey>() : new[] { Master };
            mod.BeginWrite.ToPath(path).WithLoadOrder(fileMasters)
                .WithKnownMasters(fileMasters.Select(k => new KeyedMasterStyle(k, MasterStyle.Full)).ToArray()).Write();
        }
    }

    /// <summary>MF3: with parent_takes [] the tools list every parent the write carries even when the write is refused after
    /// the parents were reached: a value that cannot be copied (the cloud model), and a take naming no element of a carried
    /// parent; on apply and on forward (WaterMod's cell, forwarded on request). The master limit is below, at the core.</summary>
    [Theory]
    [InlineData("uncopyable", false)]
    [InlineData("uncopyable", true)]
    [InlineData("stale take", false)]
    [InlineData("stale take", true)]
    public void ARefusedWriteStillListsTheParentsItCarries(string why, bool forward)
    {
        var worldKey = new FormKey(Master, 0x900);
        var want = new List<string> { FormIdToken.Of(_cell) + " cell" };
        if (why == "uncopyable") { MakeCloudModelWorld(worldKey); want.Add(FormIdToken.Of(worldKey) + " worldspace"); }
        var takes = why == "stale take" ? new[] { Take(_cell.ToString(), "NotAnElement", "Lux.esp") } : Array.Empty<Dictionary<string, object?>>();
        string answer;
        if (forward)
        {
            using var svc = HousecarlCalls.Open(Data, Mods, Profile, Path.Combine(_root, "mf3-forward"), TestCorpus.Path);
            answer = ForwardTools.Forward(svc, source: "WaterMod.esp", formids: new[] { _cell.ToString() }, patch: "DeltaMf3", format: "json",
                                          parent_takes: System.Text.Json.JsonSerializer.SerializeToElement(takes));
        }
        else answer = BinderApplyWith(takes);
        using var doc = System.Text.Json.JsonDocument.Parse(answer);
        Assert.False(doc.RootElement.GetProperty("ok").GetBoolean(), answer);
        Assert.Contains(why == "uncopyable" ? "form version" : "NotAnElement", answer);
        Assert.Equal(want.OrderBy(x => x, StringComparer.Ordinal), ParentRecords(doc.RootElement).OrderBy(x => x, StringComparer.Ordinal));
    }

    /// <summary>The master-limit shape of MastersTheDeltaRuleAddsCountAgainstTheLimit: <paramref name="cells"/> cells, each
    /// changed by LimitChange_i and won by an unaware LimitCopy_i, so carrying them needs 2 x cells + 1 masters.</summary>
    (List<string> Order, List<WritePatchBuilder.PatchEdit> Edits, List<FormKey> Cells) LimitShape(int cells)
    {
        var masterPath = PluginPath("DeltaMaster.esm");
        var master = SkyrimMod.CreateFromBinary(masterPath, SkyrimRelease.SkyrimSE);
        var obj = master.Statics.Records.First();
        var order = new List<string> { "DeltaMaster.esm" };
        var edits = new List<WritePatchBuilder.PatchEdit>();
        var keys = new List<FormKey>();
        var mods = new List<SkyrimMod>();
        for (int i = 0; i < cells; i++)
        {
            var cell = new Cell(master.GetNextFormKey(), SkyrimRelease.SkyrimSE)
                { Flags = Cell.Flag.IsInteriorCell, WaterHeight = 1, Lighting = new Mutagen.Bethesda.Skyrim.CellLighting { FogNear = 1 } };
            var child = new PlacedObject(master.GetNextFormKey(), SkyrimRelease.SkyrimSE) { Placement = new Placement { Position = new Noggog.P3Float(1, 2, 3) } };
            child.Base.SetTo(obj); cell.Temporary.Add(child); PutCell(master, cell);
            var changer = new SkyrimMod(new ModKey("LimitChange" + i, ModType.Plugin), SkyrimRelease.SkyrimSE);
            var changed = cell.DeepCopy(); changed.Temporary.Clear(); changed.Lighting!.FogNear = 100 + i; PutCell(changer, changed);
            var copy = new SkyrimMod(new ModKey("LimitCopy" + i, ModType.Plugin), SkyrimRelease.SkyrimSE);
            var same = cell.DeepCopy(); same.Temporary.Clear(); PutCell(copy, same);
            mods.Add(changer); mods.Add(copy);
            keys.Add(cell.FormKey);
            edits.Add(new WritePatchBuilder.PatchEdit { Target = child.FormKey, Path = new[] { "Placement", "Position" }, Verb = "Set", Value = "4,5,6" });
        }
        master.BeginWrite.ToPath(masterPath).WithNoLoadOrder().Write();
        foreach (var m in mods) { Save(m, Master); order.Add(m.ModKey.FileName.String); }
        Directory.CreateDirectory(Path.GetDirectoryName(PatchPath)!);
        return (order, edits, keys);
    }

    /// <summary>MF3 at the master limit, at the tools: 127 cells need 255 masters, so apply (each cell's child moved) and a
    /// forward of the cells from their defining plugin refuse, dry run and real; with parent_takes [] the refusal still lists
    /// all 127 carried cells.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void TheMasterLimitRefusalStillListsTheParents(bool dryRun, bool forward)
    {
        var (order, edits, keys) = LimitShape(127);
        Order(order.ToArray());
        var empty = System.Text.Json.JsonDocument.Parse("[]").RootElement;
        using var svc = HousecarlCalls.Open(Data, Mods, Profile, Path.Combine(_root, "mf3-limit"), TestCorpus.Path);
        string answer = forward
            ? ForwardTools.Forward(svc, source: "DeltaMaster.esm", formids: keys.Select(k => k.ToString()).ToArray(), patch: "DeltaLimit", format: "json",
                                   dry_run: dryRun, parent_takes: empty)
            : HousecarlCalls.Invoke(svc, "housecarl_apply", new Dictionary<string, object?>
            {
                ["patch"] = "DeltaPatch", ["out_path"] = Output, ["format"] = "json", ["dry_run"] = dryRun, ["parent_takes"] = Array.Empty<object>(),
                ["ops"] = edits.Select(e => new Dictionary<string, object?> { ["formid"] = e.Target.ToString(), ["field_path"] = "Placement.Position", ["value"] = "4,5,6" }).ToArray(),
            }, default);
        using var doc = System.Text.Json.JsonDocument.Parse(answer);
        Assert.False(doc.RootElement.GetProperty("ok").GetBoolean(), answer);
        Assert.Contains("requires 255 masters; this Skyrim writer supports at most 253", answer);
        Assert.Equal(keys.Select(k => FormIdToken.Of(k) + " cell").OrderBy(x => x, StringComparer.Ordinal),
                     ParentRecords(doc.RootElement).OrderBy(x => x, StringComparer.Ordinal));
    }

    // ---- Codex's other findings 1 to 4 ----

    /// <summary>Finding 1: parent_takes given as "@file" whose file holds [] asks for parent_records without choosing, as the
    /// inline [] does, on apply and on forward.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnEmptyTakesFileAsksAsTheInlineEmptyListDoes(bool forward)
    {
        var file = Path.Combine(_root, "takes.json");
        File.WriteAllText(file, "[]");
        string answer;
        if (forward)
        {
            using var svc = HousecarlCalls.Open(Data, Mods, Profile, Path.Combine(_root, "empty-forward"), TestCorpus.Path);
            answer = ForwardTools.Forward(svc, source: "WaterMod.esp", formids: new[] { _cell.ToString() }, patch: "DeltaEmpty", format: "json",
                                          dry_run: true, parent_takes: System.Text.Json.JsonSerializer.SerializeToElement("@" + file));
        }
        else answer = BinderApplyWith("@" + file);
        using var doc = System.Text.Json.JsonDocument.Parse(answer);
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean(), answer);
        Assert.Equal(new[] { FormIdToken.Of(_cell) + " cell" }, ParentRecords(doc.RootElement));
    }

    FormKey WorldKey => new(Master, 0x900);
    FormKey ChildB => new(Master, 0x960);

    /// <summary>Every plugin's cell made exterior cell A of one worldspace, beside cell B (the master's B holds a reference of
    /// its own), or with <paramref name="top"/> the worldspace's persistent top cell alone. <paramref name="noSky"/>: the
    /// plugin that sets the worldspace's NoSky flag.</summary>
    void MakeWorld(bool top, string? noSky = null)
    {
        foreach (var path in Directory.GetFiles(Mods, "*.es?", SearchOption.AllDirectories))
        {
            var mod = SkyrimMod.CreateFromBinary(path, SkyrimRelease.SkyrimSE);
            var a = mod.EnumerateMajorRecords<Cell>().Single();
            mod.Cells.Records.Clear(); a.Flags &= ~Cell.Flag.IsInteriorCell;
            var world = new Worldspace(WorldKey, SkyrimRelease.SkyrimSE) { EditorID = "DeltaWorld" };
            if (mod.ModKey.Name == noSky) world.Flags |= Worldspace.Flag.NoSky;
            if (top)
            {
                a.MajorRecordFlagsRaw |= 0x400;
                foreach (var child in a.Temporary) { child.MajorRecordFlagsRaw |= 0x400; a.Persistent.Add(child); }
                a.Temporary.Clear();
                world.TopCell = a;
            }
            else
            {
                var b = new Cell(CellB, SkyrimRelease.SkyrimSE) { EditorID = "DeltaCellB", Grid = new CellGrid { Point = new P2Int(1, 0) } };
                if (mod.ModKey == Master)
                {
                    var obj = mod.Statics.Records.First();
                    var rb = new PlacedObject(ChildB, SkyrimRelease.SkyrimSE) { EditorID = "DeltaChildB", Placement = new Placement { Position = new P3Float(1, 2, 3) } };
                    rb.Base.SetTo(obj); b.Temporary.Add(rb);
                }
                var sub = new WorldspaceSubBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellSubBlock };
                sub.Items.Add(a); sub.Items.Add(b);
                var block = new WorldspaceBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellBlock };
                block.Items.Add(sub); world.SubCells.Add(block);
            }
            mod.Worldspaces.Add(world);
            var fileMasters = mod.ModKey == Master ? Array.Empty<ModKey>() : new[] { Master };
            mod.BeginWrite.ToPath(path).WithLoadOrder(fileMasters)
                .WithKnownMasters(fileMasters.Select(k => new KeyedMasterStyle(k, MasterStyle.Full)).ToArray()).Write();
        }
    }

    /// <summary>Finding 2: one call names cell A and the last reference of its sibling cell B. Undo judges parents bottom up:
    /// once B goes, the worldspace, identical to its winner and now holding nothing of the patch, goes too, whichever order the
    /// call names them in.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UndoReconsidersAWorldspaceWhenItsLastCellGoesInTheSameCall(bool cellFirst)
    {
        MakeWorld(top: false);
        var order = new[] { "DeltaMaster.esm", "WaterMod.esp" };
        using (var r0 = LoadOrderResolver.Build(order.Select(PluginPath).ToList()))
        {
            var o = WritePatchBuilder.Apply(r0, Book.Value, new[]
            {
                new WritePatchBuilder.PatchEdit { Target = _child, Path = new[] { "Placement", "Position" }, Verb = "Set", Value = "40,50,60" },
                new WritePatchBuilder.PatchEdit { Target = ChildB, Path = new[] { "Placement", "Position" }, Verb = "Set", Value = "4,5,6" },
            }, PatchPath, extend: false);
            Assert.True(o.Success, o.Error);
        }
        var targets = cellFirst ? new[] { _cell, ChildB } : new[] { ChildB, _cell };
        WritePatchBuilder.RemovalOutcome removed;
        using (var r = LoadOrderResolver.Build(order.Select(PluginPath).ToList()))
            removed = WritePatchBuilder.RemoveRecords(r, targets, PatchPath);
        Assert.True(removed.Success, removed.Error);
        Assert.Contains(removed.Removed, x => x.Target == CellB);
        Assert.Contains(removed.Removed, x => x.Target == WorldKey);
        Assert.DoesNotContain("holds other records of the patch", removed.Note ?? "");
    }

    /// <summary>Finding 3: undo under a worldspace's persistent top cell. With CityMod's NoSky flag carried (WaterMod, the
    /// winner below, lacks it), the cell goes and the worldspace stays; with no such difference both go.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UndoUnderAPersistentTopCell(bool worldDiffers)
    {
        MakeWorld(top: true, noSky: worldDiffers ? "CityMod" : null);
        var order = new[] { "DeltaMaster.esm", "CityMod.esp", "WaterMod.esp" };
        Assert.True(CoreApply(null, false, order).Success);
        WritePatchBuilder.RemovalOutcome removed;
        using (var r = LoadOrderResolver.Build(order.Select(PluginPath).ToList()))
            removed = WritePatchBuilder.RemoveRecords(r, new[] { _child }, PatchPath);
        Assert.True(removed.Success, removed.Error);
        Assert.Contains(removed.Removed, x => x.Target == _cell);
        using var written = SkyrimMod.CreateFromBinaryOverlay(PatchPath, SkyrimRelease.SkyrimSE);
        Assert.Empty(written.EnumerateMajorRecords<ICellGetter>());
        if (worldDiffers)
        {
            Assert.DoesNotContain(removed.Removed, x => x.Target == WorldKey);
            Assert.Contains($"the worldspace {FormIdToken.Of(WorldKey)} stays in the patch: it still carries CityMod.esp's", removed.Note);
            Assert.Null(Assert.Single(written.Worldspaces).TopCell);
            Assert.Contains(written.ModHeader.MasterReferences, m => m.Master.FileName.String == "CityMod.esp");
            return;
        }
        Assert.Contains(removed.Removed, x => x.Target == WorldKey);
        Assert.Empty(written.Worldspaces);
        Assert.Equal(0, removed.RemainingRecords);
    }

    /// <summary>Finding 4: explicit takes (each cell's fog from its changer) count their masters like the rule's own: 126
    /// cells need 253 masters and are written; 127 need 255 and are refused, dry run and real, before anything is written.</summary>
    [Theory]
    [InlineData(126, false)]
    [InlineData(127, true)]
    [InlineData(127, false)]
    public void ExplicitTakesCountAgainstTheMasterLimit(int cells, bool dryRun)
    {
        var (order, edits, keys) = LimitShape(cells);
        var takes = keys.Select((k, i) => new ParentTake(k, "Lighting.FogNear", $"LimitChange{i}.esp")).ToList();
        using var r = LoadOrderResolver.Build(order.Select(PluginPath).ToList());
        var o = WritePatchBuilder.Apply(r, Book.Value, edits, PatchPath, extend: false, dryRun: dryRun, parentTakes: takes);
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
        using var written = SkyrimMod.CreateFromBinaryOverlay(PatchPath, SkyrimRelease.SkyrimSE);
        Assert.Equal(needed, written.ModHeader.MasterReferences.Count);
        Assert.Equal(100, written.EnumerateMajorRecords<ICellGetter>().Single(c => c.FormKey == keys[0]).Lighting!.FogNear);
    }
}
