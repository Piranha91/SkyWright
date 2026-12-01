using SkyWright.Core;
using SkyWright.Patch;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins.Records;
using Noggog;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Xunit;

namespace WorkbenchTests;

/// <summary>The independent review of the delta-parent core (CLAUDE-REVIEW-delta-parents-core.md) and the coordinator's
/// rulings on it (Transfer.MD, 2026-11-30 17:26:35), on the worked example's fixture.</summary>
public sealed partial class DeltaParentTests
{
    static readonly ModKey LuxKey = ModKey.FromNameAndExtension("Lux.esp");
    static readonly ModKey CityKey = ModKey.FromNameAndExtension("CityMod.esp");
    static readonly ModKey WaterKey = ModKey.FromNameAndExtension("WaterMod.esp");

    // ---- M1: a plugin's change is measured against what its masters together give ----

    /// <summary>`LuxWater Patch.esp` masters Skyrim, Lux and WaterMod and keeps the vanilla lighting with WaterMod's water.
    /// It knew Lux's lighting and set it back: that is its own change, it overrules Lux, and the vanilla lighting is what
    /// the patch carries (the review's M1; before, its newest master WaterMod alone was its made-from, so it "changed
    /// nothing" and Lux's lighting was written silently).</summary>
    [Fact]
    public void APatchMasteringLuxAndWaterModThatKeepsVanillaLightingOverrulesLux()
    {
        Save(Variant("LuxWater Patch", c => c.WaterHeight = ModWater), Master, LuxKey, WaterKey);
        var o = CoreApply(null, false, "DeltaMaster.esm", "Lux.esp", "WaterMod.esp", "LuxWater Patch.esp");
        Assert.True(o.Success, o.Error);
        var cell = WrittenCell(out var masters);
        Assert.Equal(VanillaAmbient.ToArgb(), cell.Lighting!.AmbientColor.ToArgb());
        Assert.Equal(ModWater, cell.WaterHeight);
        Assert.Contains("LuxWater Patch.esp", masters);
        var plan = Assert.Single(o.ParentPlans);
        var change = Assert.Single(plan.Changes, c => c.Property == "Lighting.AmbientColor" && c.Plugin == "LuxWater Patch.esp");
        Assert.Equal("Lux.esp", change.MadeFrom);   // measured against Lux's value, which it knew
        Assert.Equal(new[] { "DeltaMaster.esm", "Lux.esp", "WaterMod.esp" }, plan.MadeFromOf["LuxWater Patch.esp"]);
        var row = plan.Rows.Single(r => r.Element == "Lighting.AmbientColor");
        Assert.Equal(("LuxWater Patch.esp", "change"), (row.Result, row.Why));
        // its water height agrees with WaterMod's change: no change of its own there
        Assert.DoesNotContain(plan.Changes, c => c.Property == "WaterHeight" && c.Plugin == "LuxWater Patch.esp");
    }

    /// <summary>A resolution patch mastering Lux and CityMod, whose lighting changes conflict, keeps CityMod's value: its
    /// masters conflict and it holds one of their values, so that is its own change superseding both. No question is
    /// asked; the patch carries CityMod's value by that patch's choice.</summary>
    [Fact]
    public void AResolutionPatchThatKeepsCityModsLightingSettlesTheConflict()
    {
        MakeCityModLighting();
        Save(Variant("Resolve", c => c.Lighting!.AmbientColor = CityAmbient), Master, LuxKey, CityKey);
        var o = CoreApply(null, false, "DeltaMaster.esm", "Lux.esp", "CityMod.esp", "Resolve.esp", "WaterMod.esp");
        Assert.True(o.Success, o.Error);
        Assert.Empty(o.ParentConflicts);
        var cell = WrittenCell(out var masters);
        Assert.Equal(CityAmbient.ToArgb(), cell.Lighting!.AmbientColor.ToArgb());
        Assert.Equal(ModWater, cell.WaterHeight);
        Assert.Contains("Resolve.esp", masters);
        var row = Assert.Single(o.ParentPlans).Rows.Single(r => r.Element == "Lighting.AmbientColor");
        Assert.Equal(("Resolve.esp", "change"), (row.Result, row.Why));
        var change = Assert.Single(Assert.Single(o.ParentPlans).Changes, c => c.Plugin == "Resolve.esp");
        Assert.Null(change.MadeFrom);   // its masters conflict: no one value it was made from
        Assert.Contains("Lux.esp", change.Old.Text); Assert.Contains("CityMod.esp", change.Old.Text);
    }

    /// <summary>Rewrite every plugin's cell (the master's and each mod's) with <paramref name="change"/>.</summary>
    void EditEveryCell(Action<Cell> change)
    {
        foreach (var path in Directory.GetFiles(Mods, "*.es?", SearchOption.AllDirectories))
        {
            var mod = SkyrimMod.CreateFromBinary(path, SkyrimRelease.SkyrimSE);
            change(mod.EnumerateMajorRecords<Cell>().Single());
            var fileMasters = mod.ModKey == Master ? Array.Empty<ModKey>() : mod.ModHeader.MasterReferences.Select(m => m.Master).ToArray();
            mod.BeginWrite.ToPath(path).WithLoadOrder(fileMasters)
                .WithKnownMasters(fileMasters.Select(k => new KeyedMasterStyle(k, MasterStyle.Full)).ToArray()).Write();
        }
    }

    // ---- M3 (the view lane's 17:22:31 finding): CannotWrite speaks only where the element is copied ----

    /// <summary>An interior cell with no Grid in any copy: the Grid rows are unchanged and nothing copies them, so no row
    /// says it cannot be written.</summary>
    [Fact]
    public void NoRowSaysCannotWriteWhereNothingIsCopied()
    {
        EditEveryCell(c => c.Grid = null);
        using var r = LoadOrderResolver.Build(new[] { "DeltaMaster.esm", "Lux.esp", "CityMod.esp", "WaterMod.esp" }.Select(PluginPath).ToList());
        var plan = ParentDelta.Plan(r, _cell, PatchPath, null, out var refusal);
        Assert.Null(refusal);
        Assert.Contains(plan!.Rows, x => x.Element.StartsWith("Grid.", StringComparison.Ordinal));
        Assert.All(plan.Rows, x => Assert.Null(x.CannotWrite));
    }

    // ---- S1: a held parent's own value against a different value below is named, never kept silently ----

    /// <summary>The patch holds WaterMod's water height 123 and masters WaterMod; WaterMod is updated to 200. SkyWright
    /// cannot tell the patch's value from one it carried before the update, so it keeps the patch's own value (the ruling)
    /// and says so, naming the element, the patch's value, the plugin and its value, and how to take that one instead.</summary>
    [Fact]
    public void AHeldCellsOwnValueAgainstADifferentValueBelowIsNamed()
    {
        Assert.True(CoreApply(null).Success);
        Save(Variant("WaterMod", c => c.WaterHeight = 200), Master);
        var o = CoreWrite(null, false, extend: true);
        Assert.True(o.Success, o.Error);
        Assert.Equal(ModWater, WrittenCell(out _).WaterHeight);
        Assert.NotNull(o.Warning);
        Assert.Contains("the patch's own value", o.Warning);
        Assert.Contains("WaterHeight 123", o.Warning);
        Assert.Contains("'WaterMod.esp' sets 200", o.Warning);
        Assert.Contains("take", o.Warning);
        Assert.DoesNotContain("decision", o.Warning);
        Assert.DoesNotContain("Lighting", o.Warning);   // the patch agrees with Lux there: not its own value
        Assert.Equal("own", Assert.Single(o.ParentPlans).Rows.Single(r => r.Element == "WaterHeight").Why);
    }

    // ---- S3: one public entry for the view, which decides held or fresh itself ----

    /// <summary>The view names only the destination file: with no patch there the plan is a fresh parent built on the
    /// winner below; once the patch holds the cell, the same call plans the held copy (its own value is the top provider),
    /// as the write does. A conflict shows in both.</summary>
    [Fact]
    public void TheViewsEntryDecidesHeldOrFreshFromTheDestination()
    {
        using (var r = LoadOrderResolver.Build(new[] { "DeltaMaster.esm", "Lux.esp", "CityMod.esp", "WaterMod.esp" }.Select(PluginPath).ToList()))
        {
            var fresh = ParentDelta.Plan(r, _cell, PatchPath, null, out var none)!;
            Assert.Null(none);
            Assert.Equal("WaterMod.esp", fresh.BasePlugin);
            Assert.DoesNotContain("DeltaPatch.esp", fresh.Providers);
        }
        Assert.True(CoreApply(null).Success);
        EditPatchCell(c => c.WaterHeight = 5, "DeltaMaster.esm", "Lux.esp", "WaterMod.esp");   // the patch's own value
        using (var r = LoadOrderResolver.Build(new[] { "DeltaMaster.esm", "Lux.esp", "CityMod.esp", "WaterMod.esp" }.Select(PluginPath).ToList()))
        {
            var held = ParentDelta.Plan(r, _cell, PatchPath, null, out var refusal)!;
            Assert.Null(refusal);
            Assert.Equal("DeltaPatch.esp", held.BasePlugin);
            Assert.Equal("DeltaPatch.esp", held.Providers[^1]);
            Assert.Equal(new[] { "DeltaMaster.esm", "Lux.esp", "WaterMod.esp" }, held.MadeFromOf["DeltaPatch.esp"]);
            Assert.Equal(("DeltaPatch.esp", "own"), (held.Rows.Single(x => x.Element == "WaterHeight").Result, held.Rows.Single(x => x.Element == "WaterHeight").Why));
            // and with the destination loaded by the caller, the same plan
            using var mod = SkyrimMod.CreateFromBinaryOverlay(PatchPath, SkyrimRelease.SkyrimSE);
            var same = ParentDelta.Plan(r, _cell, mod, null, out _)!;
            Assert.Equal(held.Rows.Select(x => (x.Element, x.Result, x.Why)), same.Rows.Select(x => (x.Element, x.Result, x.Why)));
        }
    }

    // ---- S4: the cannot-write remedy names something that works ----

    /// <summary>Lux gives the worldspace a cloud model in a copy saved at another form version than the base's: the model's
    /// bytes are laid out by form version, so it cannot be copied in. The view's row and the write say so, and the remedy is
    /// a value that needs no copy (the base's), never "forward the whole record" (a forward carries only its changes now).</summary>
    [Fact]
    public void ACloudModelFromAnotherFormVersionNamesARemedyThatWorks()
    {
        var worldKey = new FormKey(Master, 0x900);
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
        using (var r = LoadOrderResolver.Build(new[] { "DeltaMaster.esm", "Lux.esp", "CityMod.esp", "WaterMod.esp" }.Select(PluginPath).ToList()))
        {
            var row = ParentDelta.Plan(r, worldKey, PatchPath, null, out _)!.Rows.Single(x => x.Element == "CloudModel");
            Assert.Equal("Lux.esp", row.Result);
            Assert.NotNull(row.CannotWrite);
            Assert.Contains("form version", row.CannotWrite);
            Assert.Contains("such as the one 'WaterMod.esp' holds", row.CannotWrite);
            Assert.DoesNotContain("forward the whole record", row.CannotWrite);
        }
        var o = CoreApply(null);
        Assert.False(o.Success);
        Assert.Contains("such as the one 'WaterMod.esp' holds", o.Error);
        Assert.DoesNotContain("forward the whole record", o.Error);
        // the remedy works: taking the base's value writes the patch
        var taken = CoreApply(new[] { new ParentTake(worldKey, "CloudModel", "WaterMod.esp") });
        Assert.True(taken.Success, taken.Error);
    }

    // ---- S6: one place each for the storage bits and the grid's land flags ----

    /// <summary>The field scope (data/record-field-scope.json, as the core embeds it) is the one list of the header's
    /// storage bits, partial form included, and PartialForms' bit is the scope's; no storage bit is an element.</summary>
    [Fact]
    public void TheStorageBitsAreTheFieldScopesAndPartialFormIsOne()
    {
        using var s = typeof(ParentDelta).Assembly.GetManifestResourceStream("SkyWright.Core.record-field-scope.json")!;
        using var d = System.Text.Json.JsonDocument.Parse(s);
        var rf = d.RootElement.GetProperty("recordFlags");
        Assert.Equal(new[] { "Compressed", "PartialForm" }, rf.GetProperty("storageOnly").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal(PartialForms.Flag, (uint)rf.GetProperty("bits").GetProperty("PartialForm").GetInt64());
        var ids = ParentDelta.PropertiesOf(_vanilla)!;
        Assert.DoesNotContain(ids, i => i is "RecordFlags.Compressed" or "RecordFlags.PartialForm" or "RecordFlags.0x00004000" or "RecordFlags.0x00040000");
    }

    /// <summary>A land-flag bit inside the byte the game reads (the scope's mask), above the four named quads, is game data
    /// by that one rule: one plugin's change to it is carried like any other element.</summary>
    [Fact]
    public void ALandFlagBitTheGameReadsIsCarried()
    {
        Save(Variant("Lux", c => { c.Lighting!.AmbientColor = LuxAmbient; c.Grid!.Flags = (CellGrid.Flag)0x11; }), Master);
        var o = CoreApply(null);
        Assert.True(o.Success, o.Error);
        Assert.Equal(0x11, (int)WrittenCell(out _).Grid!.Flags);
        Assert.Contains(Assert.Single(o.ParentPlans).Sources, x => x.Property == "Grid.Flags.0x00000010" && x.Plugin == "Lux.esp");
    }

    // ---- parent_takes and parent_conflicts on the tools (housecarl_apply, housecarl_forward; create's json) ----

    string BinderApplyWith(object? takes, bool json = true)
    {
        using var svc = HousecarlCalls.Open(Data, Mods, Profile, Path.Combine(_root, "binder-" + Guid.NewGuid().ToString("N")), TestCorpus.Path);
        var args = new Dictionary<string, object?>
        {
            ["patch"] = "DeltaPatch", ["out_path"] = Output, ["format"] = json ? "json" : null,
            ["ops"] = new[] { new Dictionary<string, object?> { ["formid"] = _child.ToString(), ["field_path"] = "Placement.Position", ["value"] = "40,50,60" } },
        };
        if (takes is not null) args["parent_takes"] = takes;
        return HousecarlCalls.Invoke(svc, "housecarl_apply", args, default);
    }

    static Dictionary<string, object?> Take(string formid, string property, string plugin) =>
        new() { ["formid"] = formid, ["property"] = property, ["plugin"] = plugin };

    /// <summary>The conflict comes back as data in the tool's json (parent_conflicts) and nothing is written; a take on the
    /// tool settles it and the patch is written with the chosen value.</summary>
    [Fact]
    public void TheApplyToolReturnsParentConflictsAndTakesAChoice()
    {
        MakeCityModLighting();
        using (var refused = System.Text.Json.JsonDocument.Parse(BinderApplyWith(null)))
        {
            Assert.False(refused.RootElement.GetProperty("ok").GetBoolean());
            var c = Assert.Single(refused.RootElement.GetProperty("parent_conflicts").EnumerateArray());
            Assert.Equal("Lighting.AmbientColor", c.GetProperty("property").GetString());
            Assert.Equal(new[] { "Lux.esp", "CityMod.esp" }, c.GetProperty("changes").EnumerateArray().Select(x => x.GetProperty("plugin").GetString()));
            Assert.False(refused.RootElement.TryGetProperty("parent_undecided", out _));
        }
        Assert.Empty(Directory.GetFileSystemEntries(Output));
        var answer = BinderApplyWith(new[] { Take(_cell.ToString(), "Lighting.AmbientColor", "CityMod.esp") }, json: false);
        Assert.DoesNotContain("error:", answer);
        Assert.Equal(CityAmbient.ToArgb(), WrittenCell(out _).Lighting!.AmbientColor.ToArgb());
    }

    /// <summary>A take that names no parent the write carries, no element of it, or a plugin that holds no full copy of it
    /// below the patch is refused by name, and nothing is written; a malformed row is refused before anything runs.</summary>
    [Theory]
    [InlineData("other", "Lighting", "Lux.esp", "names no parent record this write carries")]
    [InlineData("cell", "NotAnElement", "Lux.esp", "NotAnElement")]
    [InlineData("cell", "Lighting", "Nobody.esp", "Nobody.esp")]
    [InlineData("bad", "Lighting", "Lux.esp", "is not a record as")]
    public void TheApplyToolRefusesATakeItCannotHonourByName(string which, string property, string plugin, string named)
    {
        string formid = which switch { "cell" => _cell.ToString(), "other" => new FormKey(Master, 0x800).ToString(), _ => "nonsense" };
        var answer = BinderApplyWith(new[] { Take(formid, property, plugin) }, json: false);
        Assert.StartsWith("error:", answer);
        Assert.Contains(named, answer);
        Assert.Empty(Directory.GetFileSystemEntries(Output));
    }

    /// <summary>housecarl_forward takes parent_takes too: forwarding WaterMod's cell meets the lighting conflict below it,
    /// refuses with it as data, and writes with the choice.</summary>
    [Fact]
    public void TheForwardToolReturnsParentConflictsAndTakesAChoice()
    {
        MakeCityModLighting();
        using var svc = HousecarlCalls.Open(Data, Mods, Profile, Path.Combine(_root, "forward-data"), TestCorpus.Path);
        var refused = ForwardTools.Forward(svc, source: "WaterMod.esp", formids: new[] { _cell.ToString() }, patch: "DeltaForward", format: "json");
        using (var doc = System.Text.Json.JsonDocument.Parse(refused))
            Assert.Equal("Lighting.AmbientColor", Assert.Single(doc.RootElement.GetProperty("parent_conflicts").EnumerateArray()).GetProperty("property").GetString());
        var takes = System.Text.Json.JsonSerializer.SerializeToElement(new[] { Take(_cell.ToString(), "Lighting", "Lux.esp") });
        var answer = ForwardTools.Forward(svc, source: "WaterMod.esp", formids: new[] { _cell.ToString() }, patch: "DeltaForward", parent_takes: takes);
        Assert.DoesNotContain("error:", answer);
        using var written = SkyrimMod.CreateFromBinaryOverlay(Directory.GetFiles(Mods, "DeltaForward.esp", SearchOption.AllDirectories).Single(), SkyrimRelease.SkyrimSE);
        var cell = written.EnumerateMajorRecords<ICellGetter>().Single();
        Assert.Equal(LuxAmbient.ToArgb(), cell.Lighting!.AmbientColor.ToArgb());
        Assert.Equal(ModWater, cell.WaterHeight);
    }

    // ---- a forward from a file outside the load order (ruled: allowed, the whole record, said in one sentence) ----

    /// <summary>The user names a plugin that is on disk but not in the load order: its cell is taken whole (vanilla
    /// lighting, its own water height), not built from the order's changes, and the answer says so in one sentence.</summary>
    [Fact]
    public void AForwardFromAFileOutsideTheOrderTakesTheWholeRecordAndSaysSo()
    {
        Save(Variant("Disabled", c => c.WaterHeight = 999), Master);   // in the mods folder, not in the profile's order
        using var svc = HousecarlCalls.Open(Data, Mods, Profile, Path.Combine(_root, "offorder-data"), TestCorpus.Path);
        var answer = ForwardTools.Forward(svc, source: "Disabled.esp", formids: new[] { _cell.ToString() }, patch: "DeltaOff");
        Assert.DoesNotContain("error:", answer);
        Assert.Contains("whole from 'Disabled.esp', a file outside the load order", answer);
        using var written = SkyrimMod.CreateFromBinaryOverlay(Directory.GetFiles(Mods, "DeltaOff.esp", SearchOption.AllDirectories).Single(), SkyrimRelease.SkyrimSE);
        var cell = written.EnumerateMajorRecords<ICellGetter>().Single();
        Assert.Equal(999, cell.WaterHeight);
        Assert.Equal(VanillaAmbient.ToArgb(), cell.Lighting!.AmbientColor.ToArgb());
    }

    // ---- a compressed parent and the post-write decompression check ----

    /// <summary>Every copy of the cell is stored compressed: the rule builds the patch's cell into the base's compressed
    /// copy (storage bits are the base's), and the written file passes the writer's post-write decompression check
    /// (PluginCompression.Verify, which the write runs before publishing); read again here, with the record compressed.</summary>
    [Fact]
    public void APatchBuiltFromCompressedParentsPassesTheDecompressionCheck()
    {
        foreach (var name in new[] { "Lux", "WaterMod", "CityMod" })
        {
            var path = PluginPath(name + ".esp");
            var mod = SkyrimMod.CreateFromBinary(path, SkyrimRelease.SkyrimSE);
            mod.EnumerateMajorRecords<Cell>().Single().IsCompressed = true;
            mod.BeginWrite.ToPath(path).WithLoadOrder(new[] { Master })
                .WithKnownMasters(new[] { new KeyedMasterStyle(Master, MasterStyle.Full) }).Write();
        }
        var o = CoreApply(null);
        Assert.True(o.Success, o.Error);
        var check = PluginCompression.Verify(PatchPath);
        Assert.True(check.CompressedRecords >= 1, $"{check.CompressedRecords} compressed of {check.Records}");
        using var written = SkyrimMod.CreateFromBinaryOverlay(PatchPath, SkyrimRelease.SkyrimSE);
        var cell = written.EnumerateMajorRecords<ICellGetter>().Single();
        Assert.True(cell.IsCompressed);
        Assert.Equal(LuxAmbient.ToArgb(), cell.Lighting!.AmbientColor.ToArgb());
        Assert.Equal(ModWater, cell.WaterHeight);
    }

    // ---- S2: every write lane accepts takes and returns the open conflicts as data ----

    /// <summary>The final review's SF2, as the coordinator ruled 19:36:41 (for the owner's review): an in-place write into a
    /// mod's own file that already holds the cell keeps that cell whole. With the Lux/CityMod lighting conflict below, moving
    /// WaterMod's own reference in place writes, adds no master, leaves the cell record's bytes as they were and says no
    /// "patch's own value" sentence; a choice naming that cell is refused in one sentence.</summary>
    [Fact]
    public void InPlaceKeepsAParentTheTargetAlreadyHoldsWhole()
    {
        MakeCityModLighting();
        Save(Variant("WaterMod", c =>
        {
            c.WaterHeight = ModWater;
            var child = new PlacedObject(_child, SkyrimRelease.SkyrimSE) { EditorID = "DeltaChild", Placement = new Placement { Position = new P3Float(10, 20, 30), Rotation = new P3Float(0, 0, 0) } };
            child.Base.SetTo(new FormKey(Master, 0x800));
            c.Temporary.Add(child);
        }), Master);
        var order = new[] { "DeltaMaster.esm", "Lux.esp", "CityMod.esp", "WaterMod.esp" };
        string waterPath = PluginPath("WaterMod.esp");
        var cellBefore = CellRecordBytes(waterPath);
        WritePatchBuilder.PatchOutcome Move(IReadOnlyList<ParentTake>? takes)
        {
            using var r = LoadOrderResolver.Build(order.Select(PluginPath).ToList());
            return WritePatchBuilder.ApplyInPlace(r, Book.Value, new[] { new WritePatchBuilder.PatchEdit { Target = _child, Path = new[] { "Placement", "Position" }, Verb = "Set", Value = "40,50,60" } },
                waterPath, "WaterMod.esp", parentTakes: takes);
        }
        var refused = Move(new[] { new ParentTake(_cell, "Lighting.AmbientColor", "Lux.esp") });
        Assert.False(refused.Success);
        Assert.Contains("already holds, which an in-place write leaves as it is", refused.Error);
        Assert.Equal(cellBefore, CellRecordBytes(waterPath));
        var o = Move(null);
        Assert.True(o.Success, o.Error);
        Assert.Empty(o.ParentConflicts);
        Assert.DoesNotContain("own value", o.Warning ?? "");
        Assert.Equal(cellBefore, CellRecordBytes(waterPath));
        using var written = SkyrimMod.CreateFromBinaryOverlay(waterPath, SkyrimRelease.SkyrimSE);
        Assert.Equal(new[] { "DeltaMaster.esm" }, written.ModHeader.MasterReferences.Select(m => m.Master.FileName.String));
        Assert.Equal(new P3Float(40, 50, 60), written.EnumerateMajorRecords<IPlacedObjectGetter>().Single().Placement!.Position);
    }

    /// <summary>Forward, forward in place and create each meet the Lux/CityMod lighting conflict on the cell: each refuses
    /// with the conflict as data and writes nothing, and each accepts a take that settles it. (In place into a file that
    /// already holds the cell keeps it whole: InPlaceKeepsAParentTheTargetAlreadyHoldsWhole.)</summary>
    [Theory]
    [InlineData("forward")]
    [InlineData("forward in place")]
    [InlineData("create")]
    public void EveryWriteLaneReturnsTheConflictAndAcceptsATake(string lane)
    {
        MakeCityModLighting();
        Save(Variant("Fog", c => c.Lighting!.FogFar = 9000), Master);
        var order = new[] { "DeltaMaster.esm", "Lux.esp", "CityMod.esp", "Fog.esp", "WaterMod.esp" };
        if (lane == "in place")   // in place edits only what the file holds: WaterMod carries the child too
            Save(Variant("WaterMod", c =>
            {
                c.WaterHeight = ModWater;
                var child = new PlacedObject(_child, SkyrimRelease.SkyrimSE) { EditorID = "DeltaChild", Placement = new Placement { Position = new P3Float(10, 20, 30), Rotation = new P3Float(0, 0, 0) } };
                child.Base.SetTo(new FormKey(Master, 0x800));
                c.Temporary.Add(child);
            }), Master);
        string waterPath = PluginPath("WaterMod.esp");
        var waterBefore = File.ReadAllBytes(waterPath);
        Directory.CreateDirectory(Path.GetDirectoryName(PatchPath)!);
        (bool Success, string? Error, IReadOnlyList<ParentConflict> Conflicts) Write(IReadOnlyList<ParentTake>? takes)
        {
            using var r = LoadOrderResolver.Build(order.Select(PluginPath).ToList());
            var forward = new[] { new WritePatchBuilder.ForwardSpec { Target = _cell, FromPlugin = "WaterMod.esp" } };
            switch (lane)
            {
                case "in place":
                {
                    var o = WritePatchBuilder.ApplyInPlace(r, Book.Value, new[] { new WritePatchBuilder.PatchEdit { Target = _child, Path = new[] { "Placement", "Position" }, Verb = "Set", Value = "40,50,60" } },
                        waterPath, "WaterMod.esp", parentTakes: takes);
                    return (o.Success, o.Error, o.ParentConflicts);
                }
                case "forward":
                {
                    var o = WritePatchBuilder.ForwardRecords(r, forward, PatchPath, extend: false, sourceParam: "WaterMod.esp", parentTakes: takes);
                    return (o.Success, o.Error, o.ParentConflicts);
                }
                case "forward in place":
                {
                    // Fog's cell (only its fog changed) forwarded into WaterMod's own file: the lighting conflict below stays open
                    var fwd = new[] { new WritePatchBuilder.ForwardSpec { Target = _cell, FromPlugin = "Fog.esp" } };
                    var o = WritePatchBuilder.ForwardRecordsInPlace(r, fwd, waterPath, "WaterMod.esp", "Fog.esp", parentTakes: takes);
                    return (o.Success, o.Error, o.ParentConflicts);
                }
                default:
                {
                    var spec = new WritePatchBuilder.CreateSpec
                    {
                        RecordType = "PlacedObject", EditorId = "DeltaNew", ParentRef = _cell.ToString(), IntoCollection = "Temporary",
                        Edits = new[] { new WriteRequest { RecordType = "PlacedObject", Path = new[] { "Base" }, Verb = "Set", Value = new FormKey(Master, 0x800).ToString() } },
                    };
                    var o = WritePatchBuilder.CreateRecords(r, Book.Value, new[] { spec }, PatchPath, extend: false, parentTakes: takes);
                    return (o.Success, o.Error, o.ParentConflicts);
                }
            }
        }
        var refused = Write(null);
        Assert.False(refused.Success);
        Assert.True(refused.Conflicts.Count == 1, refused.Error);
        var conflict = refused.Conflicts[0];
        Assert.Equal("Lighting.AmbientColor", conflict.Property);
        Assert.Contains("nothing was written", refused.Error);
        Assert.False(File.Exists(PatchPath));
        Assert.Equal(waterBefore, File.ReadAllBytes(waterPath));
        var settled = Write(new[] { new ParentTake(_cell, "Lighting.AmbientColor", "Lux.esp") });
        Assert.True(settled.Success, settled.Error);
        Assert.Empty(settled.Conflicts);
    }

    /// <summary>Three plugins changing the lighting, where Lux is among LuxFix's masters and CityMod is not: LuxFix
    /// overrules Lux; CityMod and LuxFix do not know each other, so they conflict. Where LuxFix keeps Lux's value, it
    /// agrees with Lux, and Lux and CityMod conflict.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void APluginThatMastersOneOfTwoChangersStillConflictsWithTheOther(bool ownValue)
    {
        MakeCityModLighting();
        var fix = System.Drawing.Color.FromArgb(0, 9, 9, 9);
        Save(Variant("LuxFix", c => c.Lighting!.AmbientColor = ownValue ? fix : LuxAmbient), Master, LuxKey);
        var o = CoreApply(null, false, "DeltaMaster.esm", "Lux.esp", "CityMod.esp", "LuxFix.esp");
        Assert.False(o.Success);
        var conflict = Assert.Single(o.ParentConflicts);
        Assert.Equal(ownValue ? new[] { "CityMod.esp", "LuxFix.esp" } : new[] { "Lux.esp", "CityMod.esp" }, conflict.Changes.Select(c => c.Plugin));
    }

    // ---- the view lane's asks (Transfer.MD 20:07:20, ruled 20:07:48) ----

    static string[] ParentRecords(System.Text.Json.JsonElement root) => root.GetProperty("parent_records").EnumerateArray()
        .Select(x => x.GetProperty("formid").GetString() + " " + x.GetProperty("record_type").GetString()).ToArray();

    /// <summary>With parent_takes given (an empty list asks without choosing), the tools' json lists every parent the
    /// write carries, refused for a conflict, as a dry run and written; without parent_takes the answer has no such list.</summary>
    [Fact]
    public void TheToolsListTheParentsAWriteCarriesWhenAskedWithParentTakes()
    {
        MakeCityModLighting();
        string want = FormIdToken.Of(_cell) + " cell";
        using (var refused = System.Text.Json.JsonDocument.Parse(BinderApplyWith(Array.Empty<object>())))
        {
            Assert.False(refused.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal(new[] { want }, ParentRecords(refused.RootElement));
        }
        using (var plain = System.Text.Json.JsonDocument.Parse(BinderApplyWith(null)))
            Assert.False(plain.RootElement.TryGetProperty("parent_records", out _));
        var take = new[] { Take(_cell.ToString(), "Lighting.AmbientColor", "Lux.esp") };
        using (var written = System.Text.Json.JsonDocument.Parse(BinderApplyWith(take)))
        {
            Assert.True(written.RootElement.GetProperty("ok").GetBoolean(), written.RootElement.ToString());
            Assert.Equal(new[] { want }, ParentRecords(written.RootElement));
        }
        using var svc = HousecarlCalls.Open(Data, Mods, Profile, Path.Combine(_root, "records-forward"), TestCorpus.Path);
        var fwd = ForwardTools.Forward(svc, source: "WaterMod.esp", formids: new[] { _cell.ToString() }, patch: "DeltaRecords", format: "json",
                                       dry_run: true, parent_takes: System.Text.Json.JsonDocument.Parse("[]").RootElement);
        using var dry = System.Text.Json.JsonDocument.Parse(fwd);
        Assert.Equal(new[] { want }, ParentRecords(dry.RootElement));
    }

    /// <summary>The owner's undo rule, test (c): a cell forwarded on request (WaterMod's water), then extended with a child,
    /// then the child taken back. Over CityMod, an unaware later winner, the cell differs (WaterMod's water, Lux's lighting)
    /// and stays, saying what it still carries; with WaterMod the winner below, it is identical and goes.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UndoOfAForwardedCellKeepsItOnlyWhereItDiffersFromTheWinner(bool differs)
    {
        var order = differs ? new[] { "DeltaMaster.esm", "Lux.esp", "WaterMod.esp", "CityMod.esp" } : new[] { "DeltaMaster.esm", "WaterMod.esp" };
        Directory.CreateDirectory(Path.GetDirectoryName(PatchPath)!);
        using (var r = LoadOrderResolver.Build(order.Select(PluginPath).ToList()))
        {
            var fwd = WritePatchBuilder.ForwardRecords(r, new[] { new WritePatchBuilder.ForwardSpec { Target = _cell, FromPlugin = "WaterMod.esp" } },
                                                       PatchPath, extend: false, sourceParam: "WaterMod.esp");
            Assert.True(fwd.Success, fwd.Error);
        }
        var extended = CoreWrite(null, false, extend: true, order);
        Assert.True(extended.Success, extended.Error);
        WritePatchBuilder.RemovalOutcome removed;
        using (var r = LoadOrderResolver.Build(order.Select(PluginPath).ToList()))
            removed = WritePatchBuilder.RemoveRecords(r, new[] { _child }, PatchPath);
        Assert.True(removed.Success, removed.Error);
        using var written = SkyrimMod.CreateFromBinaryOverlay(PatchPath, SkyrimRelease.SkyrimSE);
        Assert.Empty(written.EnumerateMajorRecords<IPlacedObjectGetter>());
        if (!differs)
        {
            Assert.Contains(removed.Removed, x => x.Target == _cell);
            Assert.Empty(written.EnumerateMajorRecords<ICellGetter>());
            Assert.Equal(0, removed.RemainingRecords);
            return;
        }
        Assert.DoesNotContain(removed.Removed, x => x.Target == _cell);
        Assert.Contains("stays in the patch: it still carries", removed.Note);
        Assert.Contains("WaterMod.esp's Water Height 123, which differs from CityMod.esp's 1", removed.Note);
        Assert.Contains("Lux.esp's Ambient Color (Lighting) RGB 200,150,100, which differs from CityMod.esp's RGB 10,20,30", removed.Note);
        Assert.Equal(ModWater, written.EnumerateMajorRecords<ICellGetter>().Single().WaterHeight);
        var masters = written.ModHeader.MasterReferences.Select(m => m.Master.FileName.String).ToList();
        Assert.Contains("WaterMod.esp", masters); Assert.Contains("Lux.esp", masters);
    }

    /// <summary>The owner's undo rule, test (d): an exterior cell in a worldspace, where CityMod sets the worldspace's
    /// small-world flag and WaterMod (the winner below) does not, while the cell is WaterMod's own. Undo of the cell's only
    /// child removes the cell (identical to WaterMod's) and keeps the worldspace (CityMod's flag differs).</summary>
    [Fact]
    public void UndoRemovesOnlyTheParentThatEqualsItsWinner()
    {
        var worldKey = new FormKey(Master, 0x900);
        foreach (var path in Directory.GetFiles(Mods, "*.es?", SearchOption.AllDirectories))
        {
            var mod = SkyrimMod.CreateFromBinary(path, SkyrimRelease.SkyrimSE);
            var cell = mod.EnumerateMajorRecords<Cell>().Single();
            mod.Cells.Records.Clear(); cell.Flags &= ~Cell.Flag.IsInteriorCell;
            var world = new Worldspace(worldKey, SkyrimRelease.SkyrimSE) { EditorID = "DeltaWorld" };
            if (mod.ModKey.Name == "CityMod") world.Flags = Worldspace.Flag.SmallWorld;
            var sub = new WorldspaceSubBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellSubBlock };
            sub.Items.Add(cell);
            var block = new WorldspaceBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellBlock };
            block.Items.Add(sub); world.SubCells.Add(block);
            mod.Worldspaces.Add(world);
            var fileMasters = mod.ModKey == Master ? Array.Empty<ModKey>() : new[] { Master };
            mod.BeginWrite.ToPath(path).WithLoadOrder(fileMasters)
                .WithKnownMasters(fileMasters.Select(k => new KeyedMasterStyle(k, MasterStyle.Full)).ToArray()).Write();
        }
        var order = new[] { "DeltaMaster.esm", "CityMod.esp", "WaterMod.esp" };
        var o = CoreApply(null, false, order);
        Assert.True(o.Success, o.Error);
        WritePatchBuilder.RemovalOutcome removed;
        using (var r = LoadOrderResolver.Build(order.Select(PluginPath).ToList()))
            removed = WritePatchBuilder.RemoveRecords(r, new[] { _child }, PatchPath);
        Assert.True(removed.Success, removed.Error);
        Assert.Contains(removed.Removed, x => x.Target == _cell);
        Assert.DoesNotContain(removed.Removed, x => x.Target == worldKey);
        Assert.Contains("also removed the carried parent cell", removed.Note);
        Assert.Contains($"the worldspace {FormIdToken.Of(worldKey)} stays in the patch: it still carries CityMod.esp's Small World (Flags) set, which differs from WaterMod.esp's not set", removed.Note);
        using var written = SkyrimMod.CreateFromBinaryOverlay(PatchPath, SkyrimRelease.SkyrimSE);
        Assert.Empty(written.EnumerateMajorRecords<ICellGetter>());
        Assert.Single(written.EnumerateMajorRecords<IWorldspaceGetter>());
        Assert.Contains(written.ModHeader.MasterReferences, m => m.Master.FileName.String == "CityMod.esp");
    }

    /// <summary>The coordinator's ruling after the view lane's Tamriel capture (for the owner's review): a worldspace's
    /// max-height table (MHDT) is derived data, as the cell's is. Lux and CityMod, neither knowing the other, each carry their
    /// own table; the write plans no conflict on it and the patch keeps the base's (WaterMod's: none).</summary>
    [Fact]
    public void AWorldspacesMaxHeightTableIsNeverAConflict()
    {
        var worldKey = new FormKey(Master, 0x900);
        foreach (var path in Directory.GetFiles(Mods, "*.es?", SearchOption.AllDirectories))
        {
            var mod = SkyrimMod.CreateFromBinary(path, SkyrimRelease.SkyrimSE);
            var cell = mod.EnumerateMajorRecords<Cell>().Single();
            mod.Cells.Records.Clear(); cell.Flags &= ~Cell.Flag.IsInteriorCell;
            var world = new Worldspace(worldKey, SkyrimRelease.SkyrimSE) { EditorID = "DeltaWorld" };
            short k = mod.ModKey.Name switch { "Lux" => 1, "CityMod" => 2, _ => 0 };
            if (k > 0) world.MaxHeight = new WorldspaceMaxHeight { Min = new P2Int16(k, k), Max = new P2Int16(k, k), CellData = new byte[] { (byte)k } };
            var sub = new WorldspaceSubBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellSubBlock };
            sub.Items.Add(cell);
            var block = new WorldspaceBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellBlock };
            block.Items.Add(sub); world.SubCells.Add(block);
            mod.Worldspaces.Add(world);
            var fileMasters = mod.ModKey == Master ? Array.Empty<ModKey>() : new[] { Master };
            mod.BeginWrite.ToPath(path).WithLoadOrder(fileMasters)
                .WithKnownMasters(fileMasters.Select(k2 => new KeyedMasterStyle(k2, MasterStyle.Full)).ToArray()).Write();
        }
        var o = CoreApply(null);
        Assert.True(o.Success, o.Error);
        Assert.Empty(o.ParentConflicts);
        using var written = SkyrimMod.CreateFromBinaryOverlay(PatchPath, SkyrimRelease.SkyrimSE);
        Assert.Null(written.Worldspaces.Single().MaxHeight);
    }

    /// <summary>The owner's ruling on the offset table (decisions row 161, "strip after one in game check"), on every way a
    /// worldspace record reaches a patch (the coordinator's ask): a fresh carried parent, whose winner has a table or not; a
    /// parent the patch already holds (extend), whose own copy was written with a table or not; a forward on request from a
    /// plugin in the order; and the off-order forward that copies the record whole. Each written worldspace holds no table.
    /// Before the strip in CarriedParents.Refresh the extend lane kept the patch's own table; the other lanes dropped it at a
    /// step not traced.</summary>
    [Theory]
    [InlineData("fresh, winner with a table")]
    [InlineData("fresh, winner without")]
    [InlineData("extend, patch copy with a table")]
    [InlineData("extend, patch copy without")]
    [InlineData("forward from the order")]
    [InlineData("forward from outside the order")]
    public void ACarriedWorldspaceHoldsNoOffsetTable(string lane)
    {
        var worldKey = new FormKey(Master, 0x900);
        var table = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
        bool winnerTable = lane != "fresh, winner without" && lane != "extend, patch copy without";
        if (lane == "forward from outside the order") Save(Variant("Disabled", c => c.WaterHeight = 999), Master);
        foreach (var path in Directory.GetFiles(Mods, "*.es?", SearchOption.AllDirectories))
        {
            var mod = SkyrimMod.CreateFromBinary(path, SkyrimRelease.SkyrimSE);
            var cell = mod.EnumerateMajorRecords<Cell>().Single();
            mod.Cells.Records.Clear(); cell.Flags &= ~Cell.Flag.IsInteriorCell;
            var world = new Worldspace(worldKey, SkyrimRelease.SkyrimSE) { EditorID = "DeltaWorld" };
            if (mod.ModKey.Name is "WaterMod" or "Disabled" && winnerTable && !lane.StartsWith("extend")) world.OffsetData = table;
            if (mod.ModKey.Name is "WaterMod" or "Disabled") world.Flags = Worldspace.Flag.SmallWorld;   // a change of its own, so a forward carries something
            var sub = new WorldspaceSubBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellSubBlock };
            sub.Items.Add(cell);
            var block = new WorldspaceBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellBlock };
            block.Items.Add(sub); world.SubCells.Add(block);
            mod.Worldspaces.Add(world);
            var fileMasters = mod.ModKey == Master ? Array.Empty<ModKey>() : new[] { Master };
            mod.BeginWrite.ToPath(path).WithLoadOrder(fileMasters)
                .WithKnownMasters(fileMasters.Select(k => new KeyedMasterStyle(k, MasterStyle.Full)).ToArray()).Write();
        }
        string written;
        switch (lane)
        {
            case "fresh, winner with a table":
            case "fresh, winner without":
            {
                using (var winner = SkyrimMod.CreateFromBinaryOverlay(PluginPath("WaterMod.esp"), SkyrimRelease.SkyrimSE))
                    Assert.Equal(winnerTable, winner.Worldspaces.Single().OffsetData is { Length: > 0 });
                var o = CoreApply(null, false, "DeltaMaster.esm", "Lux.esp", "WaterMod.esp");
                Assert.True(o.Success, o.Error);
                written = PatchPath;
                break;
            }
            case "extend, patch copy with a table":
            case "extend, patch copy without":
            {
                Assert.True(CoreApply(null, false, "DeltaMaster.esm", "Lux.esp", "WaterMod.esp").Success);
                var patch = SkyrimMod.CreateFromBinary(PatchPath, SkyrimRelease.SkyrimSE);
                var keys = patch.ModHeader.MasterReferences.Select(m => m.Master).ToArray();
                if (winnerTable) patch.Worldspaces.Single().OffsetData = table;   // the patch as an older tool left it
                patch.BeginWrite.ToPath(PatchPath).WithLoadOrder(keys)
                    .WithKnownMasters(keys.Select(k => new KeyedMasterStyle(k, MasterStyle.Full)).ToArray()).WithExtraIncludedMasters(keys).Write();
                using (var before = SkyrimMod.CreateFromBinaryOverlay(PatchPath, SkyrimRelease.SkyrimSE))
                    Assert.Equal(winnerTable, before.Worldspaces.Single().OffsetData is { Length: > 0 });
                var o = CoreWrite(null, false, extend: true, "DeltaMaster.esm", "Lux.esp", "WaterMod.esp");
                Assert.True(o.Success, o.Error);
                written = PatchPath;
                break;
            }
            default:
            {
                bool outside = lane == "forward from outside the order";
                using var svc = HousecarlCalls.Open(Data, Mods, Profile, Path.Combine(_root, "ofst-data"), TestCorpus.Path);
                var answer = ForwardTools.Forward(svc, source: outside ? "Disabled.esp" : "WaterMod.esp", formids: new[] { worldKey.ToString() }, patch: "DeltaOfst");
                Assert.DoesNotContain("error:", answer);
                written = Directory.GetFiles(Mods, "DeltaOfst.esp", SearchOption.AllDirectories).Single();
                break;
            }
        }
        using var result = SkyrimMod.CreateFromBinaryOverlay(written, SkyrimRelease.SkyrimSE);
        var w = result.Worldspaces.Single();
        Assert.False(w.OffsetData is { Length: > 0 }, $"{lane}: the written worldspace holds an offset table");
    }

    /// <summary>The owner's undo rule, test (e): when a value cannot be read (the winner's localized name, its strings files
    /// gone), whether the copy is identical cannot be told, so the cell stays and the answer says why.</summary>
    [Fact]
    public void UndoKeepsAParentWhoseComparisonCannotBeMade()
    {
        var order = new[] { "DeltaMaster.esm", "WaterMod.esp" };
        Assert.True(CoreApply(null, false, order).Success);
        var path = PluginPath("WaterMod.esp");
        var mod = SkyrimMod.CreateFromBinary(path, SkyrimRelease.SkyrimSE);
        mod.UsingLocalization = true;
        mod.EnumerateMajorRecords<Cell>().Single().Name = "Water name";
        mod.BeginWrite.ToPath(path).WithLoadOrder(new[] { Master }).WithKnownMasters(new[] { new KeyedMasterStyle(Master, MasterStyle.Full) }).Write();
        Directory.Delete(Path.Combine(Path.GetDirectoryName(path)!, "Strings"), true);
        WritePatchBuilder.RemovalOutcome removed;
        using (var r = LoadOrderResolver.Build(order.Select(PluginPath).ToList()))
            removed = WritePatchBuilder.RemoveRecords(r, new[] { _child }, PatchPath);
        Assert.True(removed.Success, removed.Error);
        Assert.DoesNotContain(removed.Removed, x => x.Target == _cell);
        Assert.Contains("stays in the patch: whether it equals WaterMod.esp's copy cannot be told, since its Name could not be read", removed.Note);
    }

    /// <summary>The final review's N4: a choice naming a record the write does not carry is refused in the same answer as
    /// the open conflict, not on the next try.</summary>
    [Fact]
    public void AStrayChoiceIsRefusedWithTheOpenConflict()
    {
        MakeCityModLighting();
        var o = CoreApply(new[] { new ParentTake(new FormKey(Master, 0x800), "Lighting", "Lux.esp") });
        Assert.False(o.Success);
        Assert.Contains("names no parent record this write carries", o.Error);
        Assert.Contains("Lighting.AmbientColor", o.Error);
        Assert.Single(o.ParentConflicts);
        Assert.EndsWith("nothing was written.", o.Error);
    }

    /// <summary>The final review's N8: the view's entry refuses in one sentence on a destination file it cannot read.</summary>
    [Fact]
    public void ThePlanEntryRefusesAnUnreadableDestination()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PatchPath)!);
        File.WriteAllText(PatchPath, "not a plugin");
        using var r = LoadOrderResolver.Build(new[] { "DeltaMaster.esm", "Lux.esp", "CityMod.esp", "WaterMod.esp" }.Select(PluginPath).ToList());
        var plan = ParentDelta.Plan(r, _cell, PatchPath, null, out var refusal);
        Assert.Null(plan);
        Assert.Contains("could not be read", refusal);
        Assert.Contains("ask again", refusal);
    }

    /// <summary>A row says which plugins' own changes the result does not take: settled by a take of Lux's lighting, CityMod's
    /// change is not taken; a row with one change taken has none; an open row has none.</summary>
    [Fact]
    public void ARowNamesThePluginsWhoseChangeTheResultDoesNotTake()
    {
        MakeCityModLighting();
        using var r = LoadOrderResolver.Build(new[] { "DeltaMaster.esm", "Lux.esp", "CityMod.esp", "WaterMod.esp" }.Select(PluginPath).ToList());
        var open = ParentDelta.Plan(r, _cell, PatchPath, null, out _)!;
        Assert.Empty(open.Rows.Single(x => x.Element == "Lighting.AmbientColor").NotTaken);
        var taken = ParentDelta.Plan(r, _cell, PatchPath, new[] { new ParentTake(_cell, "Lighting.AmbientColor", "Lux.esp") }, out _)!;
        Assert.Equal(new[] { "CityMod.esp" }, taken.Rows.Single(x => x.Element == "Lighting.AmbientColor").NotTaken);
        Assert.Empty(taken.Rows.Single(x => x.Element == "WaterHeight").NotTaken);
    }
}
