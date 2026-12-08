using System.Text.Json;
using SkyWright.Core;
using SkyWright.Patch;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using Xunit;

namespace WorkbenchTests;

/// <summary>#1209 read half: a partial-form override (record flag 0x4000) loads none of its data in game, so it does
/// not win. The winner is the full copy below it, for every read; the partial's plugin still touches the key.</summary>
[Trait("tier", "integration")]
public sealed class PartialFormWinnerTests : IDisposable
{
    const string MasterName = "HcPfMaster.esm";
    const string MasterPartialName = "HcPfMasterPartial.esm";
    const string PartialName = "HcPfPartial.esp";
    const string LateName = "HcPfLate.esp";
    const int Partial = 0x4000;

    readonly string _root = Path.Combine(Path.GetTempPath(), "hc-partial-form-" + Guid.NewGuid().ToString("N"));
    readonly string _mods;
    readonly LoadOrderService _svc;
    readonly LoadOrderResolver _resolver;
    readonly FormKey _cell;        // the master's interior cell; the esp overrides it as a partial form
    readonly FormKey _ref;         // a placed object in that cell
    readonly FormKey _location;    // the cell's location, which only the full copy carries
    readonly FormKey _masterCell;  // a master interior cell; the master-flagged plugin overrides it as a partial form
    readonly FormKey _gridCell;    // a temporary exterior cell; the esp overrides it with 0x4000 set
    readonly FormKey _plainCell;   // a master interior cell the esp overrides normally
    readonly FormKey _strayCell;   // a master interior cell the esp overrides as a partial form carrying a grid
    readonly FormKey _dupCell;     // a master interior cell the esp holds twice: full, then partial
    readonly FormKey _deepCell;    // a master interior cell both later plugins override as partial forms
    readonly FormKey _persistCell; // a master exterior cell the esp overrides as a persistent partial carrying a grid
    readonly FormKey _world;       // the master's worldspace; the esp overrides it as a partial form
    readonly FormKey _topic;       // a master topic; the esp overrides it as a partial form
    readonly FormKey _info;
    readonly FormKey _mixed;       // a master static the esp overrides as a partial DIAL, so the key's class is mixed
    readonly FormKey _ghost;       // a cell whose definer is absent: partial, then full (the esp), then partial
    readonly FormKey _ghost2;      // a cell whose definer is absent and every copy is partial
    readonly FormKey _winBack;     // a master static: a partial DIAL, then a full DIAL (the esp), then a partial DIAL

    public PartialFormWinnerTests()
    {
        HousecarlRulebook.Use(TestCorpus.Path);
        Directory.CreateDirectory(Path.Combine(_root, "game", "Data"));
        var master = new SkyrimMod(new ModKey("HcPfMaster", ModType.Master), SkyrimRelease.SkyrimSE);
        var loc = master.Locations.AddNew(); loc.EditorID = "HcPfLocation";
        _location = loc.FormKey;
        var obj = master.Statics.AddNew(); obj.EditorID = "HcPfStatic";
        Cell Interior(FormKey fk, string edid) => new(fk, SkyrimRelease.SkyrimSE)
            { EditorID = edid, Flags = Cell.Flag.IsInteriorCell | Cell.Flag.PublicArea };
        var cell = Interior(master.GetNextFormKey(), "HcPfCell");
        cell.Location.SetTo(loc);
        var placed = new PlacedObject(master.GetNextFormKey(), SkyrimRelease.SkyrimSE) { EditorID = "HcPfRef" };
        placed.Base.SetTo(obj);
        cell.Temporary.Add(placed);
        var masterCell = Interior(master.GetNextFormKey(), "HcPfMasterCell");
        var plainCell = Interior(master.GetNextFormKey(), "HcPfPlainCell");
        var strayCell = Interior(master.GetNextFormKey(), "HcPfStrayCell");
        var dupCell = Interior(master.GetNextFormKey(), "HcPfDupCell");
        var deepCell = Interior(master.GetNextFormKey(), "HcPfDeepCell");
        deepCell.Location.SetTo(loc);
        FileInterior(master, cell, masterCell, plainCell, strayCell, dupCell, deepCell);
        var ws = new Worldspace(master.GetNextFormKey(), SkyrimRelease.SkyrimSE) { EditorID = "HcPfWorld", Name = "Full world name" };
        var grid = new Cell(master.GetNextFormKey(), SkyrimRelease.SkyrimSE)
            { EditorID = "HcPfGridCell", Flags = Cell.Flag.HasWater, WaterHeight = 123, Grid = new CellGrid { Point = new P2Int(0, 0) } };
        var persist = new Cell(master.GetNextFormKey(), SkyrimRelease.SkyrimSE)
            { EditorID = "HcPfPersistCell", Flags = Cell.Flag.HasWater, Grid = new CellGrid { Point = new P2Int(1, 0) } };
        FileExterior(ws, grid, persist);
        master.Worldspaces.Add(ws);
        var topic = master.DialogTopics.AddNew(); topic.EditorID = "HcPfTopic";
        topic.Name = "Full topic name"; topic.Priority = 73;
        var info = new DialogResponses(master.GetNextFormKey(), SkyrimRelease.SkyrimSE) { Prompt = "Original prompt" };
        topic.Responses.Add(info); _info = info.FormKey;
        var mixed = master.Statics.AddNew(); mixed.EditorID = "HcPfMixed";
        var winBack = master.Statics.AddNew(); winBack.EditorID = "HcPfWinBack";
        _winBack = winBack.FormKey;
        DialogTopic Topic(int flags) => new(_winBack, SkyrimRelease.SkyrimSE) { EditorID = "HcPfWinBack", MajorRecordFlagsRaw = flags };
        _cell = cell.FormKey; _ref = placed.FormKey; _masterCell = masterCell.FormKey;
        _gridCell = grid.FormKey; _plainCell = plainCell.FormKey; _strayCell = strayCell.FormKey; _dupCell = dupCell.FormKey; _deepCell = deepCell.FormKey;
        _persistCell = persist.FormKey; _world = ws.FormKey; _topic = topic.FormKey; _mixed = mixed.FormKey;
        var gone = new ModKey("HcPfGone", ModType.Master);
        _ghost = new FormKey(gone, 0x800); _ghost2 = new FormKey(gone, 0x801);

        // Each override carries its EDID only, as an xEdit-made partial form does (Mutagen pads the rest).
        Cell Over(Cell of, int flags, Cell.Flag cellFlags) => new(of.FormKey, SkyrimRelease.SkyrimSE)
            { EditorID = of.EditorID, MajorRecordFlagsRaw = flags, Flags = cellFlags };
        Cell Ghost(FormKey fk, int flags) => new(fk, SkyrimRelease.SkyrimSE)
            { EditorID = "HcPfGhost" + fk.ID, MajorRecordFlagsRaw = flags, Flags = Cell.Flag.IsInteriorCell };

        var masterPartial = new SkyrimMod(new ModKey("HcPfMasterPartial", ModType.Master), SkyrimRelease.SkyrimSE);
        FileInterior(masterPartial, Over(masterCell, Partial, 0), Over(deepCell, Partial, 0), Ghost(_ghost, Partial));
        masterPartial.DialogTopics.Add(Topic(Partial));

        var esp = new SkyrimMod(ModKey.FromNameAndExtension(PartialName), SkyrimRelease.SkyrimSE);
        // The stray cell's partial carries a grid it should not; it is still interior, so still partial.
        var stray = Over(strayCell, Partial, 0);
        stray.Grid = new CellGrid { Point = new P2Int(3, 3) };
        FileInterior(esp, Over(cell, Partial, 0), Over(plainCell, 0, Cell.Flag.IsInteriorCell), stray,
                     Over(dupCell, 0, Cell.Flag.IsInteriorCell), Over(dupCell, Partial, 0), Over(deepCell, Partial, 0),
                     Ghost(_ghost, 0), Ghost(_ghost2, Partial));
        var espWs = new Worldspace(ws.FormKey, SkyrimRelease.SkyrimSE) { EditorID = ws.EditorID, MajorRecordFlagsRaw = Partial };
        // A persistent exterior partial loses though it carries a grid.
        var persistOver = Over(persist, Partial | (int)Cell.MajorFlag.Persistent, 0);
        persistOver.Grid = new CellGrid { Point = new P2Int(1, 0) };
        var gridPartial = Over(grid, Partial, Cell.Flag.HasWater);
        gridPartial.Grid = new CellGrid { Point = new P2Int(0, 0) };
        gridPartial.WaterHeight = 456;
        FileExterior(espWs, gridPartial, persistOver);
        esp.Worldspaces.Add(espWs);
        esp.DialogTopics.Add(new DialogTopic(topic.FormKey, SkyrimRelease.SkyrimSE) { EditorID = topic.EditorID, MajorRecordFlagsRaw = Partial });
        // The mixed key's partial copy is another class than the full copy below it.
        esp.DialogTopics.Add(new DialogTopic(mixed.FormKey, SkyrimRelease.SkyrimSE) { EditorID = mixed.EditorID, MajorRecordFlagsRaw = Partial });
        esp.DialogTopics.Add(Topic(0));

        var late = new SkyrimMod(ModKey.FromNameAndExtension(LateName), SkyrimRelease.SkyrimSE);
        FileInterior(late, Ghost(_ghost, Partial), Ghost(_ghost2, Partial));
        late.DialogTopics.Add(Topic(Partial));

        _mods = Path.Combine(_root, "inst", "mods");
        void Place(string mod, SkyrimMod m, params ModKey[] order)
        {
            Directory.CreateDirectory(Path.Combine(_mods, mod));
            // The esp holds one cell twice, which Mutagen refuses unless told not to check.
            m.BeginWrite.ToPath(Path.Combine(_mods, mod, m.ModKey.FileName)).WithLoadOrder(order)
             .WithKnownMasters(order.Select(k => new KeyedMasterStyle(k, MasterStyle.Full)).ToArray()).NoFormIDUniquenessCheck().Write();
        }
        Place("MasterMod", master);
        Place("MasterPartialMod", masterPartial, gone, master.ModKey);
        Place("PartialMod", esp, gone, master.ModKey);
        Place("LateMod", late, gone, master.ModKey);

        var inst = Path.Combine(_root, "inst");
        File.WriteAllText(Path.Combine(inst, "ModOrganizer.ini"),
            "[General]\r\ngameName=Skyrim Special Edition\r\nselected_profile=@ByteArray(Default)\r\ngamePath=@ByteArray("
            + Path.Combine(_root, "game").Replace(@"\", @"\\") + ")\r\n");
        var prof = Path.Combine(inst, "profiles", "Default");
        Directory.CreateDirectory(prof);
        var names = new[] { MasterName, MasterPartialName, PartialName, LateName };
        File.WriteAllText(Path.Combine(prof, "loadorder.txt"), "# header\r\n" + string.Join("\r\n", names) + "\r\n");
        File.WriteAllText(Path.Combine(prof, "plugins.txt"), string.Join("", names.Select(n => "*" + n + "\r\n")));
        File.WriteAllText(Path.Combine(prof, "modlist.txt"), "# header\r\n+LateMod\r\n+PartialMod\r\n+MasterPartialMod\r\n+MasterMod\r\n");
        _svc = LoadOrderService.WithInstance(inst, 0, new UserConfigStore(Path.Combine(_root, "user.json")));
        _resolver = LoadOrderResolver.Build(new[] { "MasterMod", "MasterPartialMod", "PartialMod", "LateMod" }
            .Zip(names, (mod, name) => Path.Combine(_mods, mod, name)).ToArray());
    }

    public void Dispose()
    {
        _svc.Dispose();
        _resolver.Dispose();
        try { Directory.Delete(_root, true); } catch { /* temp cleanup best-effort */ }
    }

    static void FileInterior(SkyrimMod m, params Cell[] cells)
    {
        var block = new CellBlock { BlockNumber = 1, GroupType = GroupTypeEnum.InteriorCellBlock };
        var sub = new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock };
        foreach (var c in cells) sub.Cells.Add(c);
        block.SubBlocks.Add(sub); m.Cells.Records.Add(block);
    }

    static void FileExterior(Worldspace ws, params Cell[] cells)
    {
        var blk = new WorldspaceBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellBlock };
        var sub = new WorldspaceSubBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellSubBlock };
        foreach (var c in cells) sub.Items.Add(c);
        blk.Items.Add(sub); ws.SubCells.Add(blk);
    }

    [Fact]
    public void HeaderOnlyPartialFactsAgreeWithTheReadableContextRule()
    {
        var headers = RecordHeaderKeys.Read(Path.Combine(_mods, "PartialMod", PartialName));
        foreach (var (key, partial) in new[] {
            (_cell, true), (_plainCell, false), (_gridCell, true), (_persistCell, true), (_world, true), (_topic, true) })
        {
            Assert.Equal(partial, headers.Single(h => h.Key == key).Partial);
            using var session = _resolver.OpenSession();
            Assert.Equal(partial, _resolver.ResolveTree(session, key)!.Nodes.Single(n => n.Plugin == PartialName).IsPartial);
            Assert.Equal(partial, _resolver.Capture().StreamTree(session, key, winnerFirst: true)!.Single(n => n.Plugin == PartialName).IsPartial);
        }
        Assert.All(RecordHeaderKeys.Read(Path.Combine(_mods, "MasterMod", MasterName)), h => Assert.False(h.Partial));
    }

    static string Fid(FormKey fk) => FormIdToken.Of(fk);

    string Fields(FormKey fk, JsonElement? source, params string[] fields) =>
        RecordsTools.Records(_svc, formids: new[] { Fid(fk) }, source: source,
                             project: new RecordsTools.RecordsProject { form = "fields", fields = fields });

    static JsonElement Pole(string plugin) => JsonDocument.Parse(JsonSerializer.Serialize(plugin)).RootElement.Clone();

    [Fact]
    public void ResolveNamesTheFullCopyBelowAPartialFormAsTheWinner()
    {
        Assert.Equal(MasterName, _resolver.Capture().ResolveWinner(_cell)!.Value.WinnerPlugin);
        var r = Fields(_cell, null, "Location", "Flags");
        Assert.Contains("winner=" + MasterName, r);
        Assert.Contains(Fid(_location), r);
        Assert.Contains("PublicArea", r);
    }

    [Fact]
    public void TheTreeLabelsAndDiffsAgainstTheFullCopy()
    {
        var r = RecordsTools.Records(_svc, formids: new[] { Fid(_cell) },
                                     project: new RecordsTools.RecordsProject { form = "tree", fields = new[] { "Location" } });
        Assert.Contains("1. " + MasterName + "  (winner)", r);
        Assert.DoesNotContain(PartialName + "  (winner)", r);
        Assert.Contains("vs " + MasterName, r);
    }

    [Fact]
    public void AWinnerScanCountsThePartialsCellUnderTheFullCopysPlugin()
    {
        var r = RecordsTools.Records(_svc, types: new[] { "CELL" }, where: new[] { "winner = " + PartialName },
                                     project: new RecordsTools.RecordsProject { form = "summary" });
        Assert.DoesNotContain("HcPfCell ", r);
        Assert.Contains("HcPfPlainCell", r);
        var m = RecordsTools.Records(_svc, types: new[] { "CELL" }, where: new[] { "winner = " + MasterName },
                                     project: new RecordsTools.RecordsProject { form = "summary" });
        Assert.Contains("HcPfCell ", m);
    }

    [Fact]
    public void AParentHopFromARefInThatCellReadsTheFullCopy() =>
        Assert.Contains("PublicArea", Fields(_ref, null, "*parent.Flags"));

    [Fact]
    public void ANamedReadOfThePartialsPluginStillReturnsItsOwnCopy()
    {
        var r = Fields(_cell, Pole(PartialName), "MajorFlags", "Location");
        // The pin prints numeric flag values; the upstream bit14 label is outside this port.
        Assert.DoesNotContain("error:", r);
        Assert.DoesNotContain(Fid(_location), r);
        var view = _resolver.Capture();
        using var session = view.OpenSession();
        var named = Assert.IsAssignableFrom<ICellGetter>(view.GetRecord(session, PartialName, _cell));
        Assert.Equal(Partial, named.MajorRecordFlagsRaw & Partial);
        Assert.True(named.Location.IsNull);
    }

    [Fact]
    public void MembershipStillCountsThePartialsPlugin()
    {
        var view = _resolver.Capture();
        Assert.Equal(new[] { MasterName, PartialName }, view.TouchingPlugins(_cell));
        Assert.Equal(2, view.ResolveWinner(_cell)!.Value.OverrideDepth);
        Assert.True(view.Touches(_cell, PartialName));
    }

    [Fact]
    public void AnApplyBuildsItsOverrideFromTheFullCopyWithoutThePartialFlag()
    {
        var r = ApplyTools.Apply(_svc, ops: JsonDocument.Parse(JsonSerializer.Serialize(new[]
            { new { formid = Fid(_cell), field_path = "EditorID", value = "HcPfCellEdited" } })).RootElement.Clone(), patch: "HcPfApply");
        var path = Directory.GetFiles(_mods, "HcPfApply*.esp", SearchOption.AllDirectories).Single();
        using var patch = SkyrimMod.CreateFromBinaryOverlay(path, SkyrimRelease.SkyrimSE);
        var cell = patch.EnumerateMajorRecords<ICellGetter>().Single(c => c.FormKey == _cell);
        Assert.True((cell.MajorRecordFlagsRaw & Partial) == 0, r);
        Assert.Equal(_location, cell.Location.FormKey);
        Assert.True(cell.Flags.HasFlag(Cell.Flag.PublicArea), r);
    }

    [Fact]
    public void APartialFormInAMasterFlaggedPluginDoesNotWinEither() =>
        Assert.Equal(MasterName, _resolver.Capture().ResolveWinner(_masterCell)!.Value.WinnerPlugin);

    [Fact]
    public void AFlaggedOrdinaryExteriorCellDoesNotReplaceTheFullWaterFields()
    {
        Assert.Equal(MasterName, _resolver.Capture().ResolveWinner(_gridCell)!.Value.WinnerPlugin);
        using var session = _resolver.OpenSession();
        var cell = Assert.IsAssignableFrom<ICellGetter>(_resolver.Capture().GetRecord(session, MasterName, _gridCell));
        Assert.Equal(123, cell.WaterHeight);
    }

    [Fact]
    public void AnInteriorPartialCarryingAGridStillLoses() =>
        Assert.Equal(MasterName, _resolver.Capture().ResolveWinner(_strayCell)!.Value.WinnerPlugin);

    [Fact]
    public void APartialWorldspaceAndAPartialTopicEachLoseToTheFullCopy()
    {
        var view = _resolver.Capture();
        Assert.Equal(MasterName, view.ResolveWinner(_world)!.Value.WinnerPlugin);
        Assert.Equal(MasterName, view.ResolveWinner(_topic)!.Value.WinnerPlugin);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NestedWritesReadBackTheFullWorldOrTopicAndTheEditedChild(bool dialogue)
    {
        var child = dialogue ? _info : _gridCell;
        string result = ApplyTools.Apply(_svc, patch: "ParentReadback", ops: JsonSerializer.SerializeToElement(new[] {
            new { formid = Fid(child), field_path = dialogue ? "Prompt" : "EditorID", value = "Edited child" }
        }));
        Assert.DoesNotContain("error:", result);
        string path = Directory.GetFiles(_mods, "ParentReadback.esp", SearchOption.AllDirectories).Single();
        using var written = SkyrimMod.CreateFromBinaryOverlay(path, SkyrimRelease.SkyrimSE);
        if (dialogue)
        {
            var parent = written.DialogTopics.Single(t => t.FormKey == _topic);
            Assert.Equal("Full topic name", parent.Name?.String);
            Assert.Equal(73, parent.Priority);
            Assert.Equal(0, parent.MajorRecordFlagsRaw & Partial);
            Assert.Equal("Edited child", parent.Responses.Single(r => r.FormKey == _info).Prompt?.String);
        }
        else
        {
            var parent = written.Worldspaces.Single(w => w.FormKey == _world);
            Assert.Equal("Full world name", parent.Name?.String);
            Assert.Equal(0, parent.MajorRecordFlagsRaw & Partial);
            Assert.Equal("Edited child", written.EnumerateMajorRecords<ICellGetter>().Single(c => c.FormKey == _gridCell).EditorID);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DirectWorldAndTopicWritesStartFromTheFullCopy(bool dialogue)
    {
        var key = dialogue ? _topic : _world;
        string result = ApplyTools.Apply(_svc, patch: "DirectParent", ops: JsonSerializer.SerializeToElement(new[] {
            new { formid = Fid(key), field_path = "EditorID", value = "EditedParent" }
        }));
        Assert.DoesNotContain("error:", result);
        string path = Directory.GetFiles(_mods, "DirectParent.esp", SearchOption.AllDirectories).Single();
        using var written = SkyrimMod.CreateFromBinaryOverlay(path, SkyrimRelease.SkyrimSE);
        var record = written.EnumerateMajorRecords().Single(r => r.FormKey == key);
        Assert.Equal("EditedParent", record.EditorID);
        Assert.Equal(0, record.MajorRecordFlagsRaw & Partial);
        if (dialogue) Assert.Equal("Full topic name", Assert.IsAssignableFrom<IDialogTopicGetter>(record).Name?.String);
        else Assert.Equal("Full world name", Assert.IsAssignableFrom<IWorldspaceGetter>(record).Name?.String);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void AnExistingWorldOrTopicSurvivesAChildWriteThroughFiles(bool dialogue, bool compressed)
    {
        var key = dialogue ? _topic : _world;
        var child = dialogue ? _info : _gridCell;
        var seed = ApplyTools.Apply(_svc, patch: "KeptParent", ops: JsonSerializer.SerializeToElement(new[] {
            new { formid = Fid(child), field_path = dialogue ? "Prompt" : "EditorID", value = "First child edit" }
        }));
        Assert.DoesNotContain("error:", seed);
        string path = Directory.GetFiles(_mods, "KeptParent.esp", SearchOption.AllDirectories).Single();
        var patch = SkyrimMod.CreateFromBinary(path, SkyrimRelease.SkyrimSE);
        var parent = patch.EnumerateMajorRecords().Single(r => r.FormKey == key);
        parent.EditorID = "DeliberateParent";
        if (compressed) parent.MajorRecordFlagsRaw |= 0x40000;
        var masters = patch.ModHeader.MasterReferences.Select(m => m.Master).ToArray();
        patch.BeginWrite.ToPath(path).WithLoadOrder(masters)
            .WithKnownMasters(masters.Select(m => new KeyedMasterStyle(m, MasterStyle.Full)).ToArray()).Write();
        var before = ParentBytes(path, dialogue ? "DIAL" : "WRLD");
        var answer = ApplyTools.Apply(_svc, into: Path.GetDirectoryName(path), ops: JsonSerializer.SerializeToElement(new[] {
            new { formid = Fid(child), field_path = dialogue ? "Prompt" : "EditorID", value = "Second child edit" }
        }));
        Assert.True(!answer.Contains("error:"), answer);
        // Decision 154 (hand-back 2): the held parent is built with the patch as its top provider; its own change
        // (the EditorID) is kept, nothing below changed anything else, so the bytes stay and no notice is owed.
        Assert.DoesNotContain("kept existing parent", answer);
        Assert.DoesNotContain("own changes", answer);
        Assert.Equal(before, ParentBytes(path, dialogue ? "DIAL" : "WRLD"));
        using var written = SkyrimMod.CreateFromBinaryOverlay(path, SkyrimRelease.SkyrimSE);
        Assert.Equal("DeliberateParent", written.EnumerateMajorRecords().Single(r => r.FormKey == key).EditorID);
        if (dialogue)
        {
            var topic = written.DialogTopics.Single(t => t.FormKey == key);
            Assert.Single(topic.Responses); // Actual DIAL/INFO serialization, including its generated info count.
            Assert.Equal("Second child edit", topic.Responses.Single().Prompt?.String);
        }
        else Assert.Equal("Second child edit", written.EnumerateMajorRecords<ICellGetter>().Single(c => c.FormKey == child).EditorID);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IndependentlyCompressedWorldspacesSurviveFreshAndExtendedChildWrites(bool alreadyInPatch)
    {
        var master = Path.Combine(_mods, "MasterMod", MasterName);
        var plainBody = ParentBytes(master, "WRLD")[24..];
        string Apply(string value, string? into = null) => ApplyTools.Apply(_svc,
            patch: into is null ? "CompressedParent" : null, into: into,
            ops: JsonSerializer.SerializeToElement(new[] { new { formid = Fid(_gridCell), field_path = "EditorID", value } }));
        string PatchPath() => Directory.GetFiles(_mods, "CompressedParent.esp", SearchOption.AllDirectories).Single();
        string source = master;
        if (alreadyInPatch)
        {
            var seed = Apply("First child edit");
            Assert.DoesNotContain("error:", seed);
            source = PatchPath();
        }
        // Compress the on-disk WRLD ourselves, not through Mutagen's writer. Only this record's payload, its compressed
        // flag, and containing GRUP sizes change. Independently decompress it before asking SkyWright to read or write.
        CompressWorldRecord(source);
        Assert.Equal(plainBody, WorldBody(source));
        var answer = Apply("Compressed child edit", alreadyInPatch ? Path.GetDirectoryName(source) : null);
        Assert.True(!answer.Contains("error:"), answer);
        var path = PatchPath();
        Assert.Equal(plainBody, WorldBody(path));
        var again = Apply("Second compressed child edit", Path.GetDirectoryName(path));
        Assert.True(!again.Contains("error:"), again);
        Assert.Equal(plainBody, WorldBody(path));
        using var reopened = LoadOrderResolver.Build(new[] { master, path });
        using var session = reopened.OpenSession();
        var view = reopened.Capture();
        var parent = Assert.IsAssignableFrom<IWorldspaceGetter>(view.GetRecord(session, "CompressedParent.esp", _world));
        Assert.Equal("Full world name", parent.Name?.String);
        Assert.Equal("HcPfWorld", parent.EditorID);
        var child = Assert.IsAssignableFrom<ICellGetter>(view.GetRecord(session, "CompressedParent.esp", _gridCell));
        Assert.Equal("Second compressed child edit", child.EditorID);
    }

    [Fact]
    public void AnIndependentlyCompressedWorldspaceSurvivesAnInPlaceChildWrite()
    {
        var master = Path.Combine(_mods, "MasterMod", MasterName);
        var plainBody = ParentBytes(master, "WRLD")[24..];
        CompressWorldRecord(master);
        Assert.Equal(plainBody, WorldBody(master));
        var answer = ApplyTools.Apply(_svc, in_place: MasterName, acknowledge: true,
            ops: JsonSerializer.SerializeToElement(new[] {
                new { formid = Fid(_gridCell), field_path = "EditorID", value = "InPlaceCompressedChild" }
            }));
        Assert.True(!answer.Contains("error:"), answer);
        Assert.Equal(plainBody, WorldBody(master));
        using var reopened = LoadOrderResolver.Build(new[] { master });
        using var session = reopened.OpenSession();
        var child = Assert.IsAssignableFrom<ICellGetter>(reopened.Capture().GetRecord(session, MasterName, _gridCell));
        Assert.Equal("InPlaceCompressedChild", child.EditorID);
    }

    [Theory]
    [InlineData("interior", true)]
    [InlineData("exterior", true)]
    [InlineData("top", true)]
    [InlineData("top", false)]
    public void CompressedCellsKeepTheirWholeBodiesThroughTheParallelWriter(string shape, bool compressed)
    {
        var master = Path.Combine(_mods, "MasterMod", MasterName);
        var mod = SkyrimMod.CreateFromBinary(master, SkyrimRelease.SkyrimSE);
        var world = mod.Worldspaces.Single();
        Assert.False(world.IsCompressed); // all three shapes must exercise the ordinary parallel path
        var parent = shape == "interior" ? mod.EnumerateMajorRecords<Cell>().Single(c => c.FormKey == _cell)
            : shape == "exterior" ? mod.EnumerateMajorRecords<Cell>().Single(c => c.FormKey == _gridCell)
            : world.TopCell = new Cell(mod.GetNextFormKey(), SkyrimRelease.SkyrimSE) {
                EditorID = "CompressedTop", MajorRecordFlagsRaw = 0x400, Flags = Cell.Flag.HasWater, WaterHeight = 456 };
        var child = new PlacedObject(mod.GetNextFormKey(), SkyrimRelease.SkyrimSE) { EditorID = "CompressionControlChild" };
        child.Base.SetTo(mod.Statics.First());
        if (shape == "top") parent.Persistent.Add(child); else parent.Temporary.Add(child);
        mod.BeginWrite.ToPath(master).WithNoLoadOrder().Write();
        var plainBody = ParentBytes(master, "CELL", parent.FormKey.ID)[24..];
        if (compressed) CompressWorldRecord(master, "CELL", parent.FormKey.ID);
        byte[] Body(string file) => compressed ? CompressedBody(file, "CELL", parent.FormKey.ID) : ParentBytes(file, "CELL", parent.FormKey.ID)[24..];
        Assert.Equal(plainBody, Body(master));
        if (shape == "top")
        {
            // Exercise both product serializers directly; the separate binder/app regression covers carrying
            // a top cell while these assertions pin its independently compressed body through both writers.
            var written = SkyrimMod.CreateFromBinary(master, SkyrimRelease.SkyrimSE);
            Assert.False(written.Worldspaces.Single().IsCompressed);
            WriteEngine.RewriteWithMasters(written, Array.Empty<ISkyrimModGetter>(), Array.Empty<ModKey>(), master);
            Assert.Equal(plainBody, Body(master));
            written.EnumerateMajorRecords<PlacedObject>().Single(r => r.FormKey == child.FormKey).EditorID = "TopWriterChild";
            WriteEngine.WriteInPlace(written, Array.Empty<ISkyrimModGetter>(), master, null, null);
            Assert.Equal(plainBody, Body(master));
            using var topRead = LoadOrderResolver.Build(new[] { master });
            using var topSession = topRead.OpenSession();
            Assert.Equal("TopWriterChild", topRead.Capture().GetRecord(topSession, MasterName, child.FormKey)!.EditorID);
            return;
        }
        string Apply(string value, string? into = null, bool inPlace = false) => ApplyTools.Apply(_svc,
            patch: into is null && !inPlace ? "CompressedCell" : null, into: into,
            in_place: inPlace ? MasterName : null, acknowledge: inPlace,
            ops: JsonSerializer.SerializeToElement(new[] { new { formid = Fid(child.FormKey), field_path = "EditorID", value } }));
        var fresh = Apply("FreshChild"); Assert.True(!fresh.Contains("error:"), fresh);
        var path = Directory.GetFiles(_mods, "CompressedCell.esp", SearchOption.AllDirectories).Single();
        Assert.Equal(plainBody, Body(path));
        var extend = Apply("ExtendedChild", Path.GetDirectoryName(path)); Assert.True(!extend.Contains("error:"), extend);
        Assert.Equal(plainBody, Body(path));
        var inPlace = Apply("InPlaceChild", inPlace: true); Assert.True(!inPlace.Contains("error:"), inPlace);
        Assert.Equal(plainBody, Body(master));
        using var reopened = LoadOrderResolver.Build(new[] { master, path });
        using var session = reopened.OpenSession();
        Assert.Equal("ExtendedChild", reopened.Capture().GetRecord(session, "CompressedCell.esp", child.FormKey)!.EditorID);
    }

    static byte[] WorldBody(string path) => CompressedBody(path, "WRLD");

    static byte[] CompressedBody(string path, string type, uint? rawId = null)
    {
        var record = ParentBytes(path, type, rawId);
        Assert.NotEqual(0u, System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(8, 4)) & 0x40000);
        using var packed = new MemoryStream(record[28..]);
        using var zlib = new System.IO.Compression.ZLibStream(packed, System.IO.Compression.CompressionMode.Decompress);
        using var unpacked = new MemoryStream();
        zlib.CopyTo(unpacked);
        Assert.Equal(System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(24, 4)), (uint)unpacked.Length);
        return unpacked.ToArray();
    }

    static void CompressWorldRecord(string path, string type = "WRLD", uint? rawId = null)
    {
        var bytes = File.ReadAllBytes(path);
        int changed = 0;
        byte[] Rewrite(int start, int end)
        {
            using var output = new MemoryStream();
            for (int at = start; at < end;)
            {
                var header = bytes.AsSpan(at, 24).ToArray();
                string sig = System.Text.Encoding.ASCII.GetString(header, 0, 4);
                int size = checked((int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4, 4)));
                int next = at + (sig == "GRUP" ? size : 24 + size);
                var body = sig == "GRUP" ? Rewrite(at + 24, next) : bytes[(at + 24)..next];
                if (sig == type && (rawId is null || System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12, 4)) == rawId))
                {
                    uint flags = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8, 4));
                    Assert.Equal(0u, flags & 0x40000);
                    using var packed = new MemoryStream();
                    packed.Write(BitConverter.GetBytes(body.Length));
                    using (var zlib = new System.IO.Compression.ZLibStream(packed, System.IO.Compression.CompressionLevel.SmallestSize, leaveOpen: true))
                        zlib.Write(body);
                    body = packed.ToArray();
                    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8, 4), flags | 0x40000);
                    changed++;
                }
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4, 4), checked((uint)(body.Length + (sig == "GRUP" ? 24 : 0))));
                output.Write(header); output.Write(body);
                at = next;
            }
            return output.ToArray();
        }
        var rewritten = Rewrite(0, bytes.Length);
        Assert.Equal(1, changed);
        File.WriteAllBytes(path, rewritten);
    }

    static byte[] ParentBytes(string path, string type, uint? rawId = null)
    {
        var bytes = File.ReadAllBytes(path);
        byte[]? Find(int start, int end)
        {
            for (int at = start; at < end;)
            {
                string sig = System.Text.Encoding.ASCII.GetString(bytes, at, 4);
                int size = checked((int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at + 4, 4)));
                if (sig == "GRUP") { if (Find(at + 24, at + size) is { } found) return found; at += size; }
                else { if (sig == type && (rawId is null || System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at + 12, 4)) == rawId)) return bytes.AsSpan(at, 24 + size).ToArray(); at += 24 + size; }
            }
            return null;
        }
        return Find(0, bytes.Length) ?? throw new InvalidOperationException("missing fixture parent " + type);
    }

    [Fact]
    public void APersistentExteriorPartialCarryingAGridLoses() =>
        Assert.Equal(MasterName, _resolver.Capture().ResolveWinner(_persistCell)!.Value.WinnerPlugin);

    [Fact]
    public void AKeyWhoseDefinerIsAbsentWinsOnItsFullCopy()
    {
        var view = _resolver.Capture();
        Assert.Equal(PartialName, view.ResolveWinner(_ghost)!.Value.WinnerPlugin);
        Assert.Equal(LateName, view.ResolveWinner(_ghost2)!.Value.WinnerPlugin);
    }

    [Fact]
    public void AChunkOfMixedRowsLabelsAndDiffsEachAgainstItsWinner()
    {
        var r = RecordsTools.Records(_svc, formids: new[] { Fid(_cell), Fid(_plainCell), Fid(_deepCell) },
                                     project: new RecordsTools.RecordsProject { form = "tree", fields = new[] { "Location" } });
        var rows = r.Split("\n" + Fid(_plainCell));
        var plainAndDeep = rows[1].Split("\n" + Fid(_deepCell));
        Assert.Contains("1. " + MasterName + "  (winner)", rows[0]);
        Assert.Contains("Location", rows[0]);
        Assert.Contains("2. " + PartialName + "  (winner)", plainAndDeep[0]);
        Assert.DoesNotContain("Location", plainAndDeep[0]);
        Assert.Contains("1. " + MasterName + "  (winner)", plainAndDeep[1]);
        Assert.Contains("Location", plainAndDeep[1]);
    }

    [Fact]
    public void EachRowOfAChunkDiffsAgainstItsOwnWinnersCopy()
    {
        var json = RecordsTools.Records(_svc, formids: new[] { Fid(_cell), Fid(_plainCell), Fid(_deepCell) }, format: "json",
                                        project: new RecordsTools.RecordsProject { form = "tree", fields = new[] { "Location" } });
        using var doc = JsonDocument.Parse(json);
        var rows = doc.RootElement.GetProperty("rows").EnumerateArray().ToDictionary(r => r.GetProperty("formid").GetString()!);
        void Baseline(FormKey fk, string winner, int differing)
        {
            var nodes = rows[Fid(fk)].GetProperty("nodes").EnumerateArray().ToList();
            Assert.Equal(winner, nodes.Single(n => n.GetProperty("is_reference").GetBoolean()).GetProperty("plugin").GetString());
            Assert.Equal(differing, nodes.Count(n => n.TryGetProperty("delta_count", out var c) && c.GetInt32() > 0));
        }
        Baseline(_cell, MasterName, 1);
        Baseline(_plainCell, PartialName, 0);
        Baseline(_deepCell, MasterName, 2);
    }

    [Fact]
    public void TheCoreTreeAndWinnerFirstStreamUseTheFullCopy()
    {
        var view = _resolver.Capture();
        using var session = view.OpenSession();
        var tree = view.ResolveTree(session, _deepCell)!;
        Assert.Equal(MasterName, tree.Winner.Plugin);
        Assert.Equal(_location, Assert.IsAssignableFrom<ICellGetter>(tree.Winner.Record).Location.FormKey);
        Assert.Equal(MasterName, view.StreamTree(session, _deepCell, winnerFirst: true)!.First().Plugin);
        Assert.Equal(new[] { MasterName, MasterPartialName, PartialName }, tree.Nodes.Select(n => n.Plugin));
    }

    [Fact]
    public void AChildWriteCarriesTheFullParentAndReadsBackBoth()
    {
        var result = ApplyTools.Apply(_svc, ops: JsonDocument.Parse(JsonSerializer.Serialize(new[]
            { new { formid = Fid(_ref), field_path = "EditorID", value = "HcPfChildEdited" } })).RootElement.Clone(), patch: "HcPfChild");
        var path = Directory.GetFiles(_mods, "HcPfChild*.esp", SearchOption.AllDirectories).Single();
        using var patch = SkyrimMod.CreateFromBinaryOverlay(path, SkyrimRelease.SkyrimSE);
        var parent = patch.EnumerateMajorRecords<ICellGetter>().Single(c => c.FormKey == _cell);
        Assert.Equal(0, parent.MajorRecordFlagsRaw & Partial);
        Assert.Equal(_location, parent.Location.FormKey);
        Assert.True(parent.Flags.HasFlag(Cell.Flag.PublicArea), result);
        Assert.Equal("HcPfChildEdited", parent.Temporary.OfType<IPlacedObjectGetter>().Single(c => c.FormKey == _ref).EditorID);
    }

    [Fact]
    public void AnUnflaggedOverrideStillWins() =>
        Assert.Equal(PartialName, _resolver.Capture().ResolveWinner(_plainCell)!.Value.WinnerPlugin);

    [Fact]
    public void PartialStackTextDoesNotPromiseThatTheLastProviderWins()
    {
        var tree = RecordsTools.Records(_svc, formids: new[] { Fid(_deepCell) }, project: new() { form = "tree" });
        Assert.DoesNotContain("winner last", tree);
        var delta = RecordsTools.Records(_svc, formids: new[] { Fid(_deepCell) }, source: Pole(MasterPartialName),
            versus: Pole("previous_provider"), project: new() { form = "delta" });
        Assert.Contains("stack above the subject", delta);
        Assert.DoesNotContain("closer to winning", delta);
        Assert.DoesNotContain("winner last", delta);
        var absent = Fields(_cell, Pole(LateName), "Location");
        Assert.Contains("does not touch", absent);
        Assert.DoesNotContain("winner last", absent);
        Assert.Contains("winner: " + MasterName, absent);
        var refusedTree = RecordsTools.Records(_svc, formids: new[] { Fid(_cell) }, versus: Pole(LateName),
            project: new() { form = "tree" });
        Assert.Contains("versus:", refusedTree);
        Assert.DoesNotContain("winner last", refusedTree);
    }

    [Fact]
    public void OrdinaryStackTextKeepsItsExistingWording()
    {
        var tree = RecordsTools.Records(_svc, formids: new[] { Fid(_plainCell) }, project: new() { form = "tree" });
        Assert.Contains("2 plugin(s) touch this record (load order, winner last):", tree);
        Assert.Contains("Touched by (load order, winner last): " + MasterName + ", " + PartialName,
            Fields(_plainCell, Pole(MasterPartialName), "Location"));
    }

    [Fact]
    public void HeldPartialsAnswerChildDeclarersFromTheirOwnCopies()
    {
        var text = RecordsTools.Records(_svc, formids: new[] { Fid(_cell) }, format: "json", project: new() { form = "tree" });
        using var doc = JsonDocument.Parse(text);
        var declarers = doc.RootElement.GetProperty("rows")[0].GetProperty("child_declarers").EnumerateArray().ToList();
        Assert.Contains(declarers, d => d.GetProperty("declaring").EnumerateArray().Any(p => p.GetString() == MasterName));
        foreach (var d in declarers)
        {
            Assert.DoesNotContain(PartialName, d.GetProperty("declaring").EnumerateArray().Select(p => p.GetString()));
            Assert.DoesNotContain(PartialName, d.GetProperty("unreadable").EnumerateArray().Select(p => p.GetString()));
        }
    }

    [Fact]
    public void MixedClassesAndAFullCopyAfterAPartialUseTheFullWinner()
    {
        var view = _resolver.Capture();
        using var session = view.OpenSession();
        Assert.IsAssignableFrom<IStaticGetter>(view.ResolveTree(session, _mixed)!.Winner.Record);
        var tree = view.ResolveTree(session, _winBack)!;
        Assert.Equal(PartialName, tree.Winner.Plugin);
        Assert.IsAssignableFrom<IDialogTopicGetter>(tree.Winner.Record);
        Assert.Equal(2, view.WinnerAt(_winBack));
        var json = RecordsTools.Records(_svc, formids: new[] { Fid(_mixed), Fid(_winBack) }, format: "json", project: new() { form = "tree" });
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(new[] { MasterName, PartialName }, doc.RootElement.GetProperty("rows").EnumerateArray()
            .Select(r => r.GetProperty("nodes").EnumerateArray().Single(n => n.GetProperty("is_reference").GetBoolean()).GetProperty("plugin").GetString()));
    }

    [Fact]
    public void DuplicatePluginCopiesHaveOnlyOneWinningPosition()
    {
        var view = _resolver.Capture();
        Assert.Equal(1, view.WinnerAt(_dupCell));
        var tree = RecordsTools.Records(_svc, formids: new[] { Fid(_dupCell) }, project: new() { form = "tree" });
        Assert.Contains("2. " + PartialName + "  (winner)", tree);
        Assert.DoesNotContain("3. " + PartialName + "  (winner)", tree);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ANamedPartialReferenceIsDistinctFromTheWinningNode(bool exterior)
    {
        var text = RecordsTools.Records(_svc, formids: new[] { Fid(exterior ? _gridCell : _cell) }, versus: Pole(PartialName), format: "json",
            project: new() { form = "tree", fields = new[] { "Location", "WaterHeight" } });
        using var doc = JsonDocument.Parse(text);
        var nodes = doc.RootElement.GetProperty("rows")[0].GetProperty("nodes").EnumerateArray().ToList();
        Assert.Equal(MasterName, nodes.Single(n => n.GetProperty("is_winner").GetBoolean()).GetProperty("plugin").GetString());
        Assert.Equal(PartialName, nodes.Single(n => n.GetProperty("is_reference").GetBoolean()).GetProperty("plugin").GetString());
        Assert.True(nodes.Single(n => n.GetProperty("plugin").GetString() == PartialName).GetProperty("is_partial").GetBoolean());
        Assert.False(nodes.Single(n => n.GetProperty("plugin").GetString() == MasterName).TryGetProperty("is_partial", out _));
        Assert.True(nodes[0].GetProperty("delta_count").GetInt32() > 0);
        // B27: a compared node carries the writer's no-verdict count and whether its read was capped
        Assert.True(nodes[0].TryGetProperty("no_verdict_count", out var nv) && nv.ValueKind == JsonValueKind.Number && nv.GetInt32() == 0, "no_verdict_count 0 on a compared node");
        Assert.True(nodes[0].TryGetProperty("capped", out var cp) && cp.ValueKind == JsonValueKind.False, "capped false on a compared node");
    }
    [Theory]
    [InlineData("apply", false)]
    [InlineData("apply", true)]
    [InlineData("apply-in-place", false)]
    [InlineData("apply-in-place", true)]
    [InlineData("forward", false)]
    [InlineData("forward", true)]
    [InlineData("forward-in-place", false)]
    [InlineData("forward-in-place", true)]
    [InlineData("off-order-apply", false)]
    [InlineData("off-order-apply", true)]
    [InlineData("off-order-forward", false)]
    [InlineData("off-order-forward", true)]
    public void APartialCopyIsRefusedAsAnExplicitWriteSource(string lane, bool exterior)
    {
        var key = exterior ? _gridCell : _cell;
        string source = PartialName;
        if (lane.StartsWith("off-order"))
        {
            string dir = Path.Combine(_root, "off-order"); Directory.CreateDirectory(dir);
            source = Path.Combine(dir, PartialName);
            File.Copy(Path.Combine(_mods, "PartialMod", PartialName), source);
        }
        RecordsTools.Records(_svc, formids: new[] { Fid(key) });
        string[] Snapshot() => Directory.GetFiles(_root, "*", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(_root, p) + " " + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(p))))
            .Concat(Directory.GetDirectories(_root, "*", SearchOption.AllDirectories).Select(p => "directory " + Path.GetRelativePath(_root, p)))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
        var before = Snapshot();
        bool inPlace = lane.EndsWith("in-place");
        string result = lane.Contains("forward")
            ? ForwardTools.Forward(_svc, formids: new[] { Fid(key) }, source: source,
                patch: inPlace ? null : "PartialForward", in_place: inPlace ? MasterName : null, acknowledge: inPlace)
            : ApplyTools.Apply(_svc, patch: inPlace ? null : "PartialCopy", in_place: inPlace ? MasterName : null, acknowledge: inPlace,
                ops: JsonSerializer.SerializeToElement(new[] { new { formid = Fid(key), field_path = "Flags", op = "CopyFrom", from_source = source } }));
        Assert.Contains("partial-form copy", result);
        Assert.Contains(MasterName, result);
        Assert.Contains("full copy", result);
        Assert.Equal(before, Snapshot());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FullInteriorAndExteriorCopiesRemainValidWriteSources(bool exterior)
    {
        string result = ForwardTools.Forward(_svc, formids: new[] { Fid(exterior ? _gridCell : _cell) },
            source: MasterName, patch: "FullSourceControl");
        Assert.DoesNotContain("error:", result);
        string path = Directory.GetFiles(_mods, "FullSourceControl.esp", SearchOption.AllDirectories).Single();
        using var written = SkyrimMod.CreateFromBinaryOverlay(path, SkyrimRelease.SkyrimSE);
        Assert.Contains(written.EnumerateMajorRecords<ICellGetter>(), c => c.FormKey == (exterior ? _gridCell : _cell));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExcludedOrdinaryExteriorHeadersDistinguishPartialAndFull(bool partial)
    {
        var bad = new SkyrimMod(new ModKey("ExcludedExterior", ModType.Plugin), SkyrimRelease.SkyrimSE);
        var world = new Worldspace(_world, SkyrimRelease.SkyrimSE);
        FileExterior(world, new Cell(_gridCell, SkyrimRelease.SkyrimSE) {
            MajorRecordFlagsRaw = partial ? Partial : 0, WaterHeight = 456,
            Flags = Cell.Flag.HasWater, Grid = new CellGrid { Point = new P2Int(0, 0) } });
        bad.Worldspaces.Add(world);
        bad.Packages.AddNew().EditorID = "BrokenExteriorPackage";
        var path = Path.Combine(_root, bad.ModKey.FileName);
        var master = ModKey.FromNameAndExtension(MasterName);
        bad.BeginWrite.ToPath(path).WithLoadOrder(new[] { master })
            .WithKnownMasters(new[] { new KeyedMasterStyle(master, MasterStyle.Full) }).Write();
        var bytes = File.ReadAllBytes(path);
        int pos = bytes.AsSpan().IndexOf("PKCU"u8);
        Assert.True(pos >= 0);
        BitConverter.GetBytes((ushort)99).CopyTo(bytes, pos + 4);
        File.WriteAllBytes(path, bytes);
        using var resolver = LoadOrderResolver.Build(new[] { Path.Combine(_mods, "MasterMod", MasterName), path });
        Assert.Equal(partial, RecordHeaderKeys.Read(path).Single(h => h.Key == _gridCell).Partial);
        Assert.Equal(partial ? Array.Empty<string>() : new[] { bad.ModKey.FileName.String }, resolver.Capture().ExcludedTouchers(_gridCell));
        Assert.Equal(MasterName, resolver.Capture().ResolveWinner(_gridCell)!.Value.WinnerPlugin);
    }

}
