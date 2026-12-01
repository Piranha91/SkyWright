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
    {
        if (order.Length == 0) order = new[] { "DeltaMaster.esm", "Lux.esp", "CityMod.esp", "WaterMod.esp" };
        Directory.CreateDirectory(Path.GetDirectoryName(PatchPath)!);
        using var r = LoadOrderResolver.Build(order.Select(PluginPath).ToList());
        return WritePatchBuilder.Apply(r, Book.Value, new[]
        {
            new WritePatchBuilder.PatchEdit { Target = _child, Path = new[] { "Placement", "Position" }, Verb = "Set", Value = "40,50,60" },
        }, PatchPath, extend: false, dryRun: dryRun, parentTakes: takes);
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

    [Fact]
    public void TheMadeFromOwnerPicksTheNewestMasterBelow()
    {
        var touchers = new[] { "Skyrim.esm", "A.esp", "B.esp", "C.esp" };
        var masters = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Skyrim.esm", "A.esp" };
        Assert.Equal("A.esp", MadeFrom.Pole(touchers, "C.esp", masters));
        Assert.Equal("Skyrim.esm", MadeFrom.Pole(touchers, "A.esp", masters));
        Assert.Null(MadeFrom.Pole(touchers, "Skyrim.esm", masters));
        Assert.Equal("A.esp", MadeFrom.Pole(touchers, "Off.esp", masters));   // a plugin not among the touchers reads them all
    }

    [Fact]
    public void ParentPropertiesLeaveOutOwnedChildrenAndBookkeeping()
    {
        var ids = ParentDelta.PropertiesOf(_vanilla)!;
        Assert.Contains("WaterHeight", ids); Assert.Contains("Lighting.FogFar", ids); Assert.Contains("Lighting.AmbientColor", ids);
        Assert.Contains("Flags.HasWater", ids); Assert.Contains(ids, i => i.StartsWith("RecordFlags.")); Assert.Contains("Regions", ids);
        Assert.DoesNotContain("Lighting", ids); Assert.DoesNotContain("Flags", ids);
        Assert.Contains("Grid.Flags.Quad4", ids); Assert.DoesNotContain(ids, i => i.StartsWith("Grid.Flags.0x") || i.StartsWith("Flags.0x")); Assert.DoesNotContain("Lighting.Versioning", ids);
        Assert.DoesNotContain(ids, i => i.StartsWith("RecordFlags.Compressed") || i == "RecordFlags.0x00004000");
        foreach (var no in new[] { "Temporary", "Persistent", "NavigationMeshes", "Landscape", "Timestamp", "FormVersion", "VersionControl",
                                   "MajorFlags", "FormKey", "OcclusionData", "MaxHeightData", "UnknownGroupData" })
            Assert.DoesNotContain(no, ids);
        var topic = ParentDelta.PropertiesOf(new DialogTopic(_cell, SkyrimRelease.SkyrimSE))!;
        Assert.Contains("Subtype", topic); Assert.DoesNotContain("SubtypeName", topic); Assert.DoesNotContain("Responses", topic);
        var world = ParentDelta.PropertiesOf(new Worldspace(_cell, SkyrimRelease.SkyrimSE))!;
        Assert.Contains(world, i => i.StartsWith("Parent.")); Assert.Contains("CloudModel", world);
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
