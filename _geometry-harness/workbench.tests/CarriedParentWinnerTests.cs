using System.Buffers.Binary;
using System.Text;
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

/// <summary>The app's actual binder and placement commit must carry the parent's own winner,
/// even when that winner does not hold the child being edited. No production instance is read.</summary>
[Trait("tier", "integration")]
public sealed class CarriedParentWinnerTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "sw-carried-" + Guid.NewGuid().ToString("N"));
    string Instance => Path.Combine(_root, "instance");
    string Mods => Path.Combine(Instance, "mods");
    string Profile => Path.Combine(Instance, "profiles", "Default");
    string Data => Path.Combine(_root, "game", "Data");
    string Output => Path.Combine(_root, "output");
    readonly FormKey _cell;
    readonly FormKey _child;
    readonly string _a;
    readonly string _b;
    static readonly RefPlacementEdit.Pose Before = new(new Vec3(10, 20, 30), new Vec3(0, 0, 0), 1);

    public CarriedParentWinnerTests()
    {
        Directory.CreateDirectory(Data); Directory.CreateDirectory(Profile); Directory.CreateDirectory(Output);
        var master = new SkyrimMod(new ModKey("CarriedMaster", ModType.Master), SkyrimRelease.SkyrimSE);
        var obj = master.Statics.AddNew(); obj.EditorID = "CarriedObject";
        var cell = new Cell(master.GetNextFormKey(), SkyrimRelease.SkyrimSE)
            { EditorID = "CarriedCell", Flags = Cell.Flag.IsInteriorCell, WaterHeight = 1 };
        var child = new PlacedObject(master.GetNextFormKey(), SkyrimRelease.SkyrimSE)
            { EditorID = "CarriedChild", Placement = new Placement { Position = new P3Float(10, 20, 30), Rotation = new P3Float(0, 0, 0) } };
        child.Base.SetTo(obj); cell.Temporary.Add(child); PutCell(master, cell);
        _cell = cell.FormKey; _child = child.FormKey;
        var a = new SkyrimMod(new ModKey("CarriedA", ModType.Plugin), SkyrimRelease.SkyrimSE);
        PutCell(a, cell.DeepCopy());
        var b = new SkyrimMod(new ModKey("CarriedB", ModType.Plugin), SkyrimRelease.SkyrimSE);
        var later = cell.DeepCopy(); later.Temporary.Clear(); later.WaterHeight = 123;
        later.Flags |= Cell.Flag.PublicArea; PutCell(b, later);
        void Save(SkyrimMod mod, params ModKey[] masters)
        {
            var dir = Path.Combine(Mods, mod.ModKey.Name); Directory.CreateDirectory(dir);
            mod.BeginWrite.ToPath(Path.Combine(dir, mod.ModKey.FileName)).WithLoadOrder(masters)
                .WithKnownMasters(masters.Select(k => new KeyedMasterStyle(k, MasterStyle.Full)).ToArray()).Write();
        }
        Save(master); Save(a, master.ModKey); Save(b, master.ModKey);
        _a = Path.Combine(Mods, a.ModKey.Name, a.ModKey.FileName);
        _b = Path.Combine(Mods, b.ModKey.Name, b.ModKey.FileName);
        File.WriteAllText(Path.Combine(Instance, "ModOrganizer.ini"),
            "[General]\ngameName=Skyrim Special Edition\nselected_profile=@ByteArray(Default)\ngamePath=@ByteArray("
            + Path.Combine(_root, "game").Replace(@"\", @"\\") + ")\n");
        File.WriteAllText(Path.Combine(Profile, "modlist.txt"), "+CarriedB\n+CarriedA\n+CarriedMaster\n");
    }

    static void PutCell(SkyrimMod mod, Cell cell)
    {
        var block = new CellBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock };
        var sub = new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock };
        sub.Cells.Add(cell); block.SubBlocks.Add(sub); mod.Cells.Records.Add(block);
    }

    void Order(bool parentAfterChild)
    {
        var names = parentAfterChild ? new[] { "CarriedMaster.esm", "CarriedA.esp", "CarriedB.esp" }
                                    : new[] { "CarriedMaster.esm", "CarriedB.esp", "CarriedA.esp" };
        File.WriteAllLines(Path.Combine(Profile, "loadorder.txt"), names);
        File.WriteAllLines(Path.Combine(Profile, "plugins.txt"), names.Select(n => "*" + n));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BinderApplyCarriesTheParentsOwnWinner(bool parentAfterChild)
    {
        Order(parentAfterChild);
        using var svc = HousecarlCalls.Open(Data, Mods, Profile, Path.Combine(_root, "binder-data"), TestCorpus.Path);
        var answer = HousecarlCalls.Invoke(svc, "housecarl_apply", new Dictionary<string, object?>()
        {
            ["patch"] = "CarriedPatch", ["out_path"] = Output,
            ["ops"] = new[] { new Dictionary<string, object?> { ["formid"] = _child.ToString(), ["field_path"] = "Placement.Position", ["value"] = "40,50,60" } }
        }, default);
        Check(parentAfterChild, answer);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WorkbenchCommitCarriesTheParentsOwnWinner(bool parentAfterChild)
    {
        Order(parentAfterChild);
        await using var writer = PatchWriter.OpenInProcess(new WriteTarget(Instance, "Default", Data, Output),
            Path.Combine(_root, "writer-data"), TestCorpus.Path, _ => { });
        var answer = await writer.CommitAsync(new[] { new PendingEdit(_child, Before, Before with { Position = new Vec3(40, 50, 60) }) }, "CarriedPatch", false);
        Check(parentAfterChild, answer);
    }

    void Check(bool parentAfterChild, string answer)
    {
        var patch = Path.Combine(Output, "houseCARL - CarriedPatch", "CarriedPatch.esp");
        Assert.True(File.Exists(patch), answer);
        using var written = SkyrimMod.CreateFromBinaryOverlay(patch, SkyrimRelease.SkyrimSE);
        Assert.Equal(new P3Float(40, 50, 60), written.EnumerateMajorRecords<IPlacedObjectGetter>().Single().Placement!.Position);
        // Independent on-disk comparison of the entire CELL record, without its following child GRUP.
        // Both files put the defining master first, and this CELL has no links: no FormID normalization is needed.
        // The owner's delta ruling (decision 154): B's water height and flag are its own changes against the master; A's
        // copy equals the master, so A, loading later or not, contributes nothing. Either way the patch carries B's values.
        Assert.Equal(CellBody(_b), CellBody(patch));
        Assert.Contains(written.ModHeader.MasterReferences, m => m.Master.FileName.String == "CarriedB.esp");
        if (!parentAfterChild) Assert.Contains(written.ModHeader.MasterReferences, m => m.Master.FileName.String == "CarriedA.esp");
    }

    [Theory]
    [Trait("tier", "unit")]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    public async Task PersistentAndSubCellParentsCarryThroughBinderAndWorkbench(bool topCell, bool app, bool compressed)
    {
        var worldKey = new FormKey(new ModKey("CarriedMaster", ModType.Master), 0x900);
        foreach (var path in Directory.GetFiles(Mods, "*.*", SearchOption.AllDirectories))
        {
            var mod = SkyrimMod.CreateFromBinary(path, SkyrimRelease.SkyrimSE);
            var cell = mod.EnumerateMajorRecords<Cell>().Single();
            mod.Cells.Records.Clear(); cell.Flags &= ~Cell.Flag.IsInteriorCell;
            cell.IsCompressed = compressed;
            // Only B changes the worldspace (decision 154: A's and the master's copies must agree, or A and B would be two
            // different changes to its EditorID and name, a conflict the write rightly refuses).
            string owner = mod.ModKey.Name == "CarriedB" ? "CarriedB" : "CarriedMaster";
            var world = new Worldspace(worldKey, SkyrimRelease.SkyrimSE) { EditorID = "World" + owner, Name = "World " + owner };
            if (topCell)
            {
                cell.MajorRecordFlagsRaw |= 0x400;
                foreach (var child in cell.Temporary) { child.MajorRecordFlagsRaw |= 0x400; cell.Persistent.Add(child); }
                cell.Temporary.Clear(); world.TopCell = cell;
            }
            else
            {
                cell.Grid = new CellGrid { Point = new P2Int(0, 0) };
                var sub = new WorldspaceSubBlock { GroupType = GroupTypeEnum.ExteriorCellSubBlock };
                sub.Items.Add(cell);
                var block = new WorldspaceBlock { GroupType = GroupTypeEnum.ExteriorCellBlock }; block.Items.Add(sub);
                world.SubCells.Add(block);
            }
            mod.Worldspaces.Add(world);
            var masters = mod.ModKey == worldKey.ModKey ? Array.Empty<ModKey>() : new[] { worldKey.ModKey };
            mod.BeginWrite.ToPath(path).WithLoadOrder(masters)
                .WithKnownMasters(masters.Select(k => new KeyedMasterStyle(k, MasterStyle.Full)).ToArray()).Write();
        }
        if (app) await WorkbenchCommitCarriesTheParentsOwnWinner(true);
        else BinderApplyCarriesTheParentsOwnWinner(true);
        var patch = Path.Combine(Output, "houseCARL - CarriedPatch", "CarriedPatch.esp");
        using var written = SkyrimMod.CreateFromBinaryOverlay(patch, SkyrimRelease.SkyrimSE);
        var carriedWorld = Assert.Single(written.Worldspaces);
        Assert.Equal("WorldCarriedB", carriedWorld.EditorID);
        Assert.Equal(_cell, written.EnumerateMajorRecords<ICellGetter>().Single().FormKey);
        if (topCell)
        {
            Assert.Equal(_cell, carriedWorld.TopCell!.FormKey);
            Assert.Equal(_child, Assert.Single(carriedWorld.TopCell.Persistent).FormKey);
            Assert.Empty(carriedWorld.SubCells);
        }
        else
        {
            Assert.Null(carriedWorld.TopCell);
            Assert.Equal(_cell, Assert.Single(Assert.Single(Assert.Single(carriedWorld.SubCells).Items).Items).FormKey);
        }
    }

    [Theory]
    [InlineData("extend")]
    [InlineData("in-place")]
    [InlineData("copy")]
    [InlineData("forward")]
    [InlineData("forward-in-place")]
    [InlineData("create")]
    public void EveryWriteLaneCarriesNewParentsAndKeepsExistingParents(string lane)
    {
        Order(true);
        using var svc = HousecarlCalls.Open(Data, Mods, Profile, Path.Combine(_root, "lane-data"), TestCorpus.Path);
        Dictionary<string, object?> Op() => new() { ["formid"] = _child.ToString(), ["field_path"] = "Placement.Position", ["value"] = "40,50,60" };
        string Call(string tool, Dictionary<string, object?> args) => args.ContainsKey("in_place")
            ? tool == "housecarl_apply"
                ? ApplyTools.Apply(svc, ops: JsonSerializer.SerializeToElement(args["ops"]), in_place: "CarriedA.esp", acknowledge: true)
                : ForwardTools.Forward(svc, formids: new[] { _child.ToString() }, source: "CarriedMaster.esm", in_place: "CarriedA.esp", acknowledge: true)
            : HousecarlCalls.Invoke(svc, tool, args, default);
        var args = new Dictionary<string, object?> { ["patch"] = "CarriedPatch", ["ops"] = new[] { Op() } };
        string tool = "housecarl_apply";
        byte[]? keptBody = lane.EndsWith("in-place") ? CellBody(_a) : null;
        if (lane == "extend")
        {
            var seed = Call(tool, args);
            Assert.DoesNotContain("error:", seed);
            var existing = Directory.GetFiles(Mods, "CarriedPatch.esp", SearchOption.AllDirectories).Single();
            // A copy of an older version may be a deliberate forward; child-only writes must preserve it.
            var stale = SkyrimMod.CreateFromBinary(existing, SkyrimRelease.SkyrimSE);
            var cell = stale.EnumerateMajorRecords<Cell>().Single(); cell.WaterHeight = 1; cell.Flags &= ~Cell.Flag.PublicArea;
            stale.BeginWrite.ToPath(existing).WithLoadOrder(new[] { ModKey.FromNameAndExtension("CarriedMaster.esm") })
                .WithKnownMasters(new[] { new KeyedMasterStyle(ModKey.FromNameAndExtension("CarriedMaster.esm"), MasterStyle.Full) }).Write();
            // Decision 154 (hand-back 2): the stale copy equals what the patch was made from (the master), so it changed
            // nothing; B's water and flag are B's own changes and come in from below, and B becomes a master again.
            args.Remove("patch"); args["into"] = Path.GetDirectoryName(existing);
        }
        else if (lane == "copy")
            args["ops"] = new[] { new Dictionary<string, object?> { ["formid"] = _child.ToString(), ["field_path"] = "Placement.Position", ["op"] = "CopyFrom", ["from_source"] = "CarriedMaster.esm" } };
        else if (lane.StartsWith("forward"))
        {
            tool = "housecarl_forward"; args.Remove("ops"); args["formids"] = new[] { _child.ToString() }; args["source"] = "CarriedMaster.esm";
        }
        else if (lane == "create")
        {
            var made = svc.CreateRecordsBatch(new[] { new CreateOp { RecordType = "PlacedObject", Editorid = "CarriedNew", Parent = _cell.ToString(), Collection = "Temporary" } }, "CarriedPatch", into: null);
            Assert.True(made.Success, made.Error);
        }
        if (lane.EndsWith("in-place")) { args.Remove("patch"); args["in_place"] = "CarriedA.esp"; args["acknowledge"] = true; }
        string result = lane == "create" ? "" : Call(tool, args);
        Assert.DoesNotContain("error:", result);
        var path = lane.EndsWith("in-place") ? _a : Directory.GetFiles(Mods, "CarriedPatch.esp", SearchOption.AllDirectories).Single();
        Assert.Equal(keptBody ?? CellBody(_b), CellBody(path));
        using var written = SkyrimMod.CreateFromBinaryOverlay(path, SkyrimRelease.SkyrimSE);
        if (keptBody is null) Assert.Contains(written.ModHeader.MasterReferences, m => m.Master.FileName.String == "CarriedB.esp");
        else Assert.DoesNotContain(written.ModHeader.MasterReferences, m => m.Master.FileName.String == "CarriedB.esp");
        Assert.Single(written.EnumerateMajorRecords<IPlacedObjectGetter>());
    }

    [Fact]
    public void DryRunIncludesTheCarriedWinnersMasterWithoutWriting()
    {
        Order(true);
        using var svc = HousecarlCalls.Open(Data, Mods, Profile, Path.Combine(_root, "dry-data"), TestCorpus.Path);
        var result = ApplyTools.Apply(svc, patch: "CarriedDry", out_path: Output, dry_run: true,
            ops: JsonSerializer.SerializeToElement(new[] { new { formid = _child.ToString(), field_path = "Placement.Position", value = "40,50,60" } }));
        Assert.DoesNotContain("error:", result);
        Assert.Contains("CarriedB.esp", result);
        Assert.Empty(Directory.GetFileSystemEntries(Output));
    }

    [Fact]
    public void ParentComparisonIncludesTheWholeBodyButNotOwnedChildGroups()
    {
        var a = SkyrimMod.CreateFromBinary(_a, SkyrimRelease.SkyrimSE).EnumerateMajorRecords<Cell>().Single();
        var b = a.DeepCopy(); b.Temporary.Clear(); b.Timestamp = 42; b.TemporaryTimestamp = 73;
        Assert.True(EqualParentBody(a, b));
        b.WaterHeight++;
        Assert.False(EqualParentBody(a, b));
        b = a.DeepCopy(); b.VersionControl++;
        Assert.False(EqualParentBody(a, b));

        var world = new Worldspace(_cell, SkyrimRelease.SkyrimSE) { EditorID = "ParentWorld", TopCell = a };
        var worldCopy = world.DeepCopy(); worldCopy.TopCell = null; worldCopy.SubCellsTimestamp = 13;
        Assert.True(EqualParentBody(world, worldCopy));
        worldCopy.LodWaterHeight = 42;
        Assert.False(EqualParentBody(world, worldCopy));

        var topic = new DialogTopic(_cell, SkyrimRelease.SkyrimSE) { EditorID = "ParentTopic" };
        topic.Responses.Add(new DialogResponses(_child, SkyrimRelease.SkyrimSE));
        var topicCopy = topic.DeepCopy(); topicCopy.Responses.Clear(); topicCopy.Timestamp = 19;
        Assert.True(EqualParentBody(topic, topicCopy));
        topicCopy.Priority++;
        Assert.False(EqualParentBody(topic, topicCopy));
    }

    [Theory]
    [InlineData(false, false, "apply")]
    [InlineData(true, false, "apply")]
    [InlineData(false, true, "apply")]
    [InlineData(false, false, "forward")]
    [InlineData(true, false, "forward")]
    [InlineData(false, false, "create")]
    public void APreviousDeliberateParentEditSurvivesAChildOnlyWrite(bool inPlace, bool activePatch, string lane)
    {
        Order(true);
        string folder = Path.Combine(Mods, "houseCARL - CarriedOwn");
        string path = inPlace ? _a : Path.Combine(folder, "CarriedOwn.esp");
        if (!inPlace)
        {
            using var initial = HousecarlCalls.Open(Data, Mods, Profile, Path.Combine(_root, "seed-own"), TestCorpus.Path);
            var seed = ApplyTools.Apply(initial, patch: "CarriedOwn", ops: JsonSerializer.SerializeToElement(new[]
                { new { formid = _child.ToString(), field_path = "Placement.Position", value = "40,50,60" } }));
            Assert.DoesNotContain("error:", seed);
            path = Directory.GetFiles(Mods, "CarriedOwn.esp", SearchOption.AllDirectories).Single();
            folder = Path.GetDirectoryName(path)!;
        }
        var own = SkyrimMod.CreateFromBinary(path, SkyrimRelease.SkyrimSE);
        own.EnumerateMajorRecords<Cell>().Single().WaterHeight = 777;
        var masters = own.ModHeader.MasterReferences.Select(m => m.Master).ToArray();
        own.BeginWrite.ToPath(path).WithLoadOrder(masters)
            .WithKnownMasters(masters.Select(k => new KeyedMasterStyle(k, MasterStyle.Full)).ToArray())
            .WithExtraIncludedMasters(masters).Write();
        var before = CellBody(path);
        if (activePatch)
        {
            var partial = new SkyrimMod(new ModKey("CarriedPartial", ModType.Plugin), SkyrimRelease.SkyrimSE);
            var partialCell = new Cell(_cell, SkyrimRelease.SkyrimSE) { EditorID = "PartialParent", MajorRecordFlagsRaw = 0x4000 };
            PutCell(partial, partialCell);
            var partialFolder = Path.Combine(Mods, "CarriedPartial"); Directory.CreateDirectory(partialFolder);
            var defining = ModKey.FromNameAndExtension("CarriedMaster.esm");
            partial.BeginWrite.ToPath(Path.Combine(partialFolder, "CarriedPartial.esp")).WithLoadOrder(new[] { defining })
                .WithKnownMasters(new[] { new KeyedMasterStyle(defining, MasterStyle.Full) }).Write();
            File.AppendAllText(Path.Combine(Profile, "loadorder.txt"), "CarriedPartial.esp\n");
            File.AppendAllText(Path.Combine(Profile, "plugins.txt"), "*CarriedPartial.esp\n");
            File.AppendAllText(Path.Combine(Profile, "loadorder.txt"), "CarriedOwn.esp\n");
            File.AppendAllText(Path.Combine(Profile, "plugins.txt"), "*CarriedOwn.esp\n");
            File.WriteAllText(Path.Combine(Profile, "modlist.txt"), "+" + Path.GetFileName(folder) + "\n+CarriedPartial\n" + File.ReadAllText(Path.Combine(Profile, "modlist.txt")));
        }
        using var svc = HousecarlCalls.Open(Data, Mods, Profile, Path.Combine(_root, "preserve-own"), TestCorpus.Path);
        string result;
        if (lane == "create")
        {
            var made = svc.CreateRecordsBatch(new[] { new CreateOp { RecordType = "PlacedObject", Editorid = "OwnNewChild", Parent = _cell.ToString(), Collection = "Temporary" } }, patchName: null, into: folder);
            Assert.True(made.Success, made.Error);
            result = made.Warning ?? "";
            Assert.Contains("kept", made.Created.Single().ParentHost);
        }
        else if (lane == "forward")
            result = ForwardTools.Forward(svc, into: inPlace ? null : folder,
                in_place: inPlace ? "CarriedA.esp" : null, acknowledge: inPlace,
                source: "CarriedMaster.esm", formids: new[] { _child.ToString() });
        else
            result = ApplyTools.Apply(svc, into: inPlace ? null : folder,
                in_place: inPlace ? "CarriedA.esp" : null, acknowledge: inPlace,
                ops: JsonSerializer.SerializeToElement(new[]
                    { new { formid = _child.ToString(), field_path = "Placement.Position", value = "70,80,90" } }));
        Assert.DoesNotContain("error:", result);
        // Decision 154 (hand-back 2): the water height 777 is the destination's own change against what it was made from,
        // so it is kept; nothing below changed anything else, so the cell's bytes stay and no notice is owed.
        Assert.Equal(before, CellBody(path));
        Assert.DoesNotContain("kept existing parent", result);
        using var written = SkyrimMod.CreateFromBinaryOverlay(path, SkyrimRelease.SkyrimSE);
        if (lane != "create")
            Assert.Equal(lane == "apply" ? new P3Float(70, 80, 90) : new P3Float(10, 20, 30),
                written.EnumerateMajorRecords<IPlacedObjectGetter>().Single().Placement!.Position);
        else Assert.Equal(2, written.EnumerateMajorRecords<IPlacedObjectGetter>().Count());
    }

    [Fact]
    public void AnUnrelatedExtensionKeepsTheExistingCarriedMaster()
    {
        Order(true);
        using var svc = HousecarlCalls.Open(Data, Mods, Profile, Path.Combine(_root, "keep-data"), TestCorpus.Path);
        var seed = ApplyTools.Apply(svc, patch: "CarriedKeep", out_path: Output,
            ops: JsonSerializer.SerializeToElement(new[] { new { formid = _child.ToString(), field_path = "Placement.Position", value = "40,50,60" } }));
        Assert.DoesNotContain("error:", seed);
        var folder = Path.Combine(Output, "houseCARL - CarriedKeep");
        FormKey obj;
        using (var a = SkyrimMod.CreateFromBinaryOverlay(_a, SkyrimRelease.SkyrimSE)) obj = a.EnumerateMajorRecords<IPlacedObjectGetter>().Single().Base.FormKey;
        var result = ApplyTools.Apply(svc, into: folder,
            ops: JsonSerializer.SerializeToElement(new[] { new { formid = obj.ToString(), field_path = "EditorID", value = "CarriedRenamed" } }));
        Assert.DoesNotContain("error:", result);
        using var written = SkyrimMod.CreateFromBinaryOverlay(Path.Combine(folder, "CarriedKeep.esp"), SkyrimRelease.SkyrimSE);
        Assert.Contains(written.ModHeader.MasterReferences, m => m.Master.FileName.String == "CarriedB.esp");
    }

    [Fact]
    public void ALaterParentWinnerDoesNotBecomeAnInPlaceTargetsMaster()
    {
        var b = SkyrimMod.CreateFromBinary(_b, SkyrimRelease.SkyrimSE);
        var keys = new[] { ModKey.FromNameAndExtension("CarriedMaster.esm"), ModKey.FromNameAndExtension("CarriedA.esp") };
        b.BeginWrite.ToPath(_b).WithLoadOrder(keys).WithKnownMasters(keys.Select(k => new KeyedMasterStyle(k, MasterStyle.Full)).ToArray())
            .WithExtraIncludedMasters(keys).Write();
        Order(true);
        using var svc = HousecarlCalls.Open(Data, Mods, Profile, Path.Combine(_root, "cycle-data"), TestCorpus.Path);
        var before = CellBody(_a);
        var result = ApplyTools.Apply(svc, in_place: "CarriedA.esp", acknowledge: true,
            ops: JsonSerializer.SerializeToElement(new[] { new { formid = _child.ToString(), field_path = "Placement.Position", value = "40,50,60" } }));
        Assert.DoesNotContain("error:", result);
        Assert.Equal(before, CellBody(_a));
        using var written = SkyrimMod.CreateFromBinaryOverlay(_a, SkyrimRelease.SkyrimSE);
        Assert.DoesNotContain(written.ModHeader.MasterReferences, m => m.Master.FileName.String == "CarriedB.esp");
        Assert.Equal(new P3Float(40, 50, 60), written.EnumerateMajorRecords<IPlacedObjectGetter>().Single().Placement!.Position);
        Assert.Empty(Directory.GetFileSystemEntries(Output));
    }


    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void AFreshParentInAnActiveExtendedPatchUsesOnlyProvidersBelowIt(bool partialBefore, bool excludedBefore)
    {
        if (partialBefore)
        {
            var a = SkyrimMod.CreateFromBinary(_a, SkyrimRelease.SkyrimSE);
            a.EnumerateMajorRecords<Cell>().Single().MajorRecordFlagsRaw |= 0x4000;
            var master = ModKey.FromNameAndExtension("CarriedMaster.esm");
            a.BeginWrite.ToPath(_a).WithLoadOrder(new[] { master })
                .WithKnownMasters(new[] { new KeyedMasterStyle(master, MasterStyle.Full) }).Write();
        }
        Order(true);
        FormKey obj;
        using (var a = SkyrimMod.CreateFromBinaryOverlay(_a, SkyrimRelease.SkyrimSE)) obj = a.EnumerateMajorRecords<IPlacedObjectGetter>().Single().Base.FormKey;
        using (var seed = HousecarlCalls.Open(Data, Mods, Profile, Path.Combine(_root, "active-seed"), TestCorpus.Path))
        {
            var result = ApplyTools.Apply(seed, patch: "CarriedActive", ops: JsonSerializer.SerializeToElement(new[]
                { new { formid = obj.ToString(), field_path = "EditorID", value = "ActiveStatic" } }));
            Assert.DoesNotContain("error:", result);
        }
        var path = Directory.GetFiles(Mods, "CarriedActive.esp", SearchOption.AllDirectories).Single();
        var folder = Path.GetDirectoryName(path)!;
        if (excludedBefore)
        {
            var bad = new SkyrimMod(new ModKey("CarriedBlocked", ModType.Plugin), SkyrimRelease.SkyrimSE);
            PutCell(bad, new Cell(_cell, SkyrimRelease.SkyrimSE) { WaterHeight = 321 });
            bad.Packages.AddNew().EditorID = "BrokenParentPackage";
            var badFolder = Path.Combine(Mods, "Blocked"); Directory.CreateDirectory(badFolder);
            var badPath = Path.Combine(badFolder, bad.ModKey.FileName);
            var master = ModKey.FromNameAndExtension("CarriedMaster.esm");
            bad.BeginWrite.ToPath(badPath).WithLoadOrder(new[] { master })
                .WithKnownMasters(new[] { new KeyedMasterStyle(master, MasterStyle.Full) }).Write();
            var bytes = File.ReadAllBytes(badPath);
            int pos = bytes.AsSpan().IndexOf("PKCU"u8); Assert.True(pos >= 0);
            BitConverter.GetBytes((ushort)99).CopyTo(bytes, pos + 4); File.WriteAllBytes(badPath, bytes);
            File.AppendAllText(Path.Combine(Profile, "modlist.txt"), "+Blocked\n");
        }
        var names = new List<string> { "CarriedMaster.esm", "CarriedA.esp" };
        if (excludedBefore) names.Add("CarriedBlocked.esp");
        names.AddRange(new[] { "CarriedActive.esp", "CarriedB.esp" });
        File.WriteAllLines(Path.Combine(Profile, "loadorder.txt"), names);
        File.WriteAllLines(Path.Combine(Profile, "plugins.txt"), names.Select(n => "*" + n));
        File.AppendAllText(Path.Combine(Profile, "modlist.txt"), "+" + Path.GetFileName(folder) + "\n");
        using var svc = HousecarlCalls.Open(Data, Mods, Profile, Path.Combine(_root, "active-extend"), TestCorpus.Path);
        var before = File.ReadAllBytes(path);
        var answer = ApplyTools.Apply(svc, into: folder, ops: JsonSerializer.SerializeToElement(new[]
            { new { formid = _child.ToString(), field_path = "Placement.Position", value = "40,50,60" } }));
        if (excludedBefore)
        {
            Assert.Contains("CarriedBlocked.esp", answer);
            Assert.Contains("this write could undo", answer);
            Assert.Equal(before, File.ReadAllBytes(path));
            return;
        }
        Assert.DoesNotContain("error:", answer);
        using var written = SkyrimMod.CreateFromBinaryOverlay(path, SkyrimRelease.SkyrimSE);
        Assert.Equal(1, written.EnumerateMajorRecords<ICellGetter>().Single().WaterHeight);
        Assert.Equal(0, written.EnumerateMajorRecords<ICellGetter>().Single().MajorRecordFlagsRaw & 0x4000);
        Assert.DoesNotContain(written.ModHeader.MasterReferences, m => m.Master.FileName.String == "CarriedB.esp");
        Assert.Contains(written.ModHeader.MasterReferences, m => m.Master.FileName.String == (partialBefore ? "CarriedMaster.esm" : "CarriedA.esp"));
    }

    [Fact]
    public void ADeliberatelyForwardedLowerParentSurvivesAChildOnlyExtension()
    {
        Order(true);
        using var svc = HousecarlCalls.Open(Data, Mods, Profile, Path.Combine(_root, "forward-keep"), TestCorpus.Path);
        // Decision 154 (hand-back 2): a forward of a cell carries only what its source changed. A's copy equals the
        // master's, so the forward says so and the patch carries the cell built from B's changes; a child-only extension
        // then keeps it byte for byte.
        var seed = ForwardTools.Forward(svc, source: "CarriedA.esp", formids: new[] { _cell.ToString() }, patch: "KeepForward");
        Assert.DoesNotContain("error:", seed);
        Assert.Contains("changes none of its elements", seed);
        var path = Directory.GetFiles(Mods, "KeepForward.esp", SearchOption.AllDirectories).Single();
        using (var forwardedFile = SkyrimMod.CreateFromBinaryOverlay(path, SkyrimRelease.SkyrimSE))
            Assert.Equal(123, forwardedFile.EnumerateMajorRecords<ICellGetter>().Single().WaterHeight);
        var before = CellBody(path);
        var result = ApplyTools.Apply(svc, into: Path.GetDirectoryName(path), ops: JsonSerializer.SerializeToElement(new[]
            { new { formid = _child.ToString(), field_path = "Placement.Position", value = "40,50,60" } }));
        Assert.DoesNotContain("error:", result);
        Assert.Equal(before, CellBody(path));
    }

    [Fact]
    public void ALocalizedProviderBecomesEmbeddedTextAndSurvivesExtension()
    {
        Order(true);
        var provider = SkyrimMod.CreateFromBinary(_b, SkyrimRelease.SkyrimSE);
        provider.UsingLocalization = true;
        provider.EnumerateMajorRecords<Cell>().Single().Name = "Localized parent name";
        var master = ModKey.FromNameAndExtension("CarriedMaster.esm");
        provider.BeginWrite.ToPath(_b).WithLoadOrder(new[] { master })
            .WithKnownMasters(new[] { new KeyedMasterStyle(master, MasterStyle.Full) }).Write();
        Assert.NotEmpty(Directory.GetFiles(Path.Combine(Path.GetDirectoryName(_b)!, "Strings")));
        using (var source = SkyrimMod.CreateFromBinaryOverlay(_b, SkyrimRelease.SkyrimSE))
            Assert.Equal("Localized parent name", source.EnumerateMajorRecords<ICellGetter>().Single().Name?.String);
        using var svc = HousecarlCalls.Open(Data, Mods, Profile, Path.Combine(_root, "localized-data"), TestCorpus.Path);
        var seed = ApplyTools.Apply(svc, patch: "LocalizedParent", out_path: Output,
            ops: JsonSerializer.SerializeToElement(new[] { new { formid = _child.ToString(), field_path = "Placement.Position", value = "40,50,60" } }));
        Assert.True(!seed.Contains("error:"), seed);
        var path = Path.Combine(Output, "houseCARL - LocalizedParent", "LocalizedParent.esp");
        var before = CellBody(path);
        var result = ApplyTools.Apply(svc, into: Path.GetDirectoryName(path),
            ops: JsonSerializer.SerializeToElement(new[] { new { formid = _child.ToString(), field_path = "Placement.Position", value = "70,80,90" } }));
        Assert.True(!result.Contains("error:"), result);
        Assert.DoesNotContain("own changes", result);
        Assert.Equal(before, CellBody(path));
        using var written = SkyrimMod.CreateFromBinaryOverlay(path, SkyrimRelease.SkyrimSE);
        Assert.False(written.UsingLocalization);
        Assert.Equal("Localized parent name", written.EnumerateMajorRecords<ICellGetter>().Single().Name?.String);
        Assert.Equal(new P3Float(70, 80, 90), written.EnumerateMajorRecords<IPlacedObjectGetter>().Single().Placement!.Position);
    }

    [Fact]
    public void RemovingTheLastChildRemovesTheCarriedParentThatHoldsNothingOfItsOwn()
    {
        Order(true);
        using var svc = HousecarlCalls.Open(Data, Mods, Profile, Path.Combine(_root, "remove-data"), TestCorpus.Path);
        var seed = ApplyTools.Apply(svc, patch: "CarriedRemove", out_path: Output,
            ops: JsonSerializer.SerializeToElement(new[] { new { formid = _child.ToString(), field_path = "Placement.Position", value = "40,50,60" } }));
        Assert.DoesNotContain("error:", seed);
        var path = Path.Combine(Output, "houseCARL - CarriedRemove", "CarriedRemove.esp");
        using (var initial = SkyrimMod.CreateFromBinaryOverlay(path, SkyrimRelease.SkyrimSE))
            Assert.Contains(initial.ModHeader.MasterReferences, m => m.Master.FileName.String == "CarriedB.esp");
        var result = RemoveTools.Remove(svc, formids: new[] { _child.ToString() }, into: Path.GetDirectoryName(path));
        Assert.DoesNotContain("error:", result);
        // the coordinator's S5 ruling (Transfer.MD 2026-11-30 17:26:35): the carried cell held no other record of the patch
        // and equals the winner below, so it goes with its last child, and the answer says so (it used to stay, masterless)
        Assert.Contains("also removed the carried parent cell", result);
        using var written = SkyrimMod.CreateFromBinaryOverlay(path, SkyrimRelease.SkyrimSE);
        Assert.Empty(written.EnumerateMajorRecords<IPlacedObjectGetter>());
        Assert.Empty(written.EnumerateMajorRecords<ICellGetter>());
        Assert.DoesNotContain(written.ModHeader.MasterReferences, m => m.Master.FileName.String == "CarriedB.esp");
    }

    [Fact]
    public void TooManyRequiredParentMastersRefuseBeforeReplacingTheFile()
    {
        // Exercise the same explicit-master atomic serializer without constructing an impossible live game order.
        var path = Path.Combine(Output, "CarriedLimit.esp");
        var patch = new SkyrimMod(new ModKey("CarriedLimit", ModType.Plugin), SkyrimRelease.SkyrimSE);
        patch.BeginWrite.ToPath(path).WithNoLoadOrder().Write();
        var before = File.ReadAllBytes(path);
        var known = Enumerable.Range(0, 256).Select(i => (ISkyrimModGetter)new SkyrimMod(new ModKey("Limit" + i, ModType.Plugin), SkyrimRelease.SkyrimSE)).ToArray();
        var failure = Assert.ThrowsAny<Exception>(() => WriteEngine.RewriteWithMasters(patch, known, known.Select(m => m.ModKey).ToArray(), path));
        Assert.True(failure.ToString().Contains("master", StringComparison.OrdinalIgnoreCase), failure.ToString());
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal(new[] { path }, Directory.GetFileSystemEntries(Output));
    }

    [Theory]
    [InlineData(252, false)]
    [InlineData(253, false)]
    [InlineData(253, true)]
    [InlineData(255, false)]
    [InlineData(255, true)]
    public void ARealBatchAndItsDryRunRespectTheCombinedMasterLimit(int providers, bool dryRun)
    {
        // A synthetic boundary order: each readable provider wins one parent but holds no child.
        // The defining master is required by links in addition to these carried providers.
        var masterPath = Path.Combine(Mods, "CarriedMaster", "CarriedMaster.esm");
        var master = SkyrimMod.CreateFromBinary(masterPath, SkyrimRelease.SkyrimSE);
        var obj = master.Statics.Records.Single();
        var order = new List<string> { master.ModKey.FileName.String };
        var edits = new List<object>();
        for (int i = 0; i < providers; i++)
        {
            var cell = new Cell(master.GetNextFormKey(), SkyrimRelease.SkyrimSE)
                { Flags = Cell.Flag.IsInteriorCell, WaterHeight = 1 };
            var child = new PlacedObject(master.GetNextFormKey(), SkyrimRelease.SkyrimSE)
                { Placement = new Placement { Position = new P3Float(1, 2, 3) } };
            child.Base.SetTo(obj); cell.Temporary.Add(child); PutCell(master, cell);
            var provider = new SkyrimMod(new ModKey("LimitParent" + i, ModType.Plugin), SkyrimRelease.SkyrimSE);
            var copy = cell.DeepCopy(); copy.Temporary.Clear(); copy.WaterHeight = 100 + i;
            PutCell(provider, copy);
            var dir = Path.Combine(Mods, provider.ModKey.Name); Directory.CreateDirectory(dir);
            provider.BeginWrite.ToPath(Path.Combine(dir, provider.ModKey.FileName)).WithLoadOrder(new[] { master.ModKey })
                .WithKnownMasters(new[] { new KeyedMasterStyle(master.ModKey, MasterStyle.Full) }).Write();
            order.Add(provider.ModKey.FileName.String);
            edits.Add(new { formid = child.FormKey.ToString(), field_path = "Placement.Position", value = "40,50,60" });
        }
        master.BeginWrite.ToPath(masterPath).WithNoLoadOrder().Write();
        File.WriteAllLines(Path.Combine(Profile, "loadorder.txt"), order);
        File.WriteAllLines(Path.Combine(Profile, "plugins.txt"), order.Select(n => "*" + n));
        File.WriteAllLines(Path.Combine(Profile, "modlist.txt"), order.Select(n => "+" + Path.GetFileNameWithoutExtension(n)));
        using var svc = HousecarlCalls.Open(Data, Mods, Profile, Path.Combine(_root, "limit-data"), TestCorpus.Path);
        var answer = ApplyTools.Apply(svc, patch: "BatchLimit", out_path: Output, dry_run: dryRun,
            ops: JsonSerializer.SerializeToElement(edits));
        if (providers >= 253)
        {
            Assert.True(answer.Contains($"requires {providers + 1} masters; this Skyrim writer supports at most 253. Split the edits into smaller patches and retry; nothing was written."), answer);
            Assert.Empty(Directory.GetFileSystemEntries(Output));
        }
        else
        {
            Assert.True(!answer.Contains("error:"), answer);
            using var written = SkyrimMod.CreateFromBinaryOverlay(Directory.GetFiles(Output, "BatchLimit.esp", SearchOption.AllDirectories).Single(), SkyrimRelease.SkyrimSE);
            Assert.Equal(253, written.ModHeader.MasterReferences.Count);
            Assert.Equal(providers, written.EnumerateMajorRecords<IPlacedObjectGetter>().Count());
        }
    }

    static bool EqualParentBody(IMajorRecordGetter a, IMajorRecordGetter b)
    {
        var type = typeof(WriteEngine).Assembly.GetType("SkyWright.Core.CarriedParents", throwOnError: true)!;
        var flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
        var body = type.GetMethod("BodyOnly", flags)!;
        return (bool)type.GetMethod("SameBody", flags)!.Invoke(null,
            new[] { body.Invoke(null, new object[] { a }), body.Invoke(null, new object[] { b }) })!;
    }
    static byte[] CellBody(string path)
    {
        var bytes = File.ReadAllBytes(path);
        byte[]? Find(int start, int end)
        {
            for (int at = start; at < end;)
            {
                var sig = Encoding.ASCII.GetString(bytes, at, 4);
                int size = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at + 4, 4)));
                if (sig == "GRUP") { if (Find(at + 24, at + size) is { } cell) return cell; at += size; }
                else { if (sig == "CELL") return bytes.AsSpan(at, 24 + size).ToArray(); at += 24 + size; }
            }
            return null;
        }
        return Find(0, bytes.Length) ?? throw new InvalidOperationException("fixture has no CELL: " + path);
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* fixture cleanup */ } }
}
