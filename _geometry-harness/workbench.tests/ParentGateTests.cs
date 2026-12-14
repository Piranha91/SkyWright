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
/// (<see cref="ParentChoices"/>) settles it, and the app's commit writes it into the patch.</summary>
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

    void Choose(string property, string plugin) => ParentChoices.Offer(Target, _cell, new[] { new ParentTake(_cell, property, plugin) });
    void Forget() => ParentChoices.Offer(Target, _cell, Array.Empty<ParentTake>());   // never Clear(): other tests run beside this one

    PendingEdit Move => new(_child, Before, Before with { Position = new Vec3(40, 50, 60) });

    /// <summary>The commit's gate as the app runs it: the core's dry run of the staged edits.</summary>
    Task<ParentGateResult> Gate(PatchWriter writer, string? patch = null) =>
        ParentGate.CheckAsync(writer, s => writer.ApplyArgs(new[] { Move }, patch ?? _patch, dryRun: true, into: null, outPath: null, s));

    /// <summary>Review S1, S2: the gate and the count are the core's (its dry run's parent_records, parent_conflicts,
    /// parent_undecided); the app keeps no list of its own of the parents a write carries.</summary>
    [Fact]
    public async Task AnOpenConflictStopsTheWriteInOneSentenceWithTheWayIn()
    {
        await using var writer = PatchWriter.OpenInProcess(Target, Path.Combine(_root, "writer"), TestCorpus.Path, _ => { });
        var gate = await Gate(writer);
        Assert.Equal(new[] { (_cell, "cell") }, gate.Answer.Carried);   // the core names the parent the write carries
        Assert.Equal(1, gate.Answer.OpenCount);
        var said = gate.Refusal;
        Assert.NotNull(said);
        Assert.Contains("Ambient Color", said);
        Assert.Contains(FormIdToken.Of(_cell), said);
        Assert.Contains("Parent records", said);
        Assert.Contains("not written", said);
        Assert.DoesNotContain("\n", said);
        Assert.Empty(Directory.GetFiles(Output, Plugin, SearchOption.AllDirectories));   // the dry runs wrote nothing
    }

    /// <summary>Review S2: one count, distinct rows: an element open twice over (two unreadable changes, or an open row the
    /// core also says cannot be written) is one value to choose, on the bar as in the view.</summary>
    [Fact]
    public void TheCountIsOfDistinctRows()
    {
        var a = new OpenParent(_cell, "cell", "Name");
        Assert.Equal(1, new ParentAnswer(Array.Empty<(FormKey, string)>(), new[] { a, a with { } }, null).OpenCount);
        Assert.Equal(2, ParentGate.Count(new[] { (_cell, "Name"), (_cell, "Name"), (_cell, "WaterHeight") }));
    }

    [Fact]
    public async Task TheViewsChoiceSettlesTheGateAndTheCommitWritesIt()
    {
        Choose("Lighting.AmbientColor", "CityMod.esp");
        try
        {
            await using var writer = PatchWriter.OpenInProcess(Target, Path.Combine(_root, "writer"), TestCorpus.Path, _ => { });
            var gate = await Gate(writer);
            Assert.Null(gate.Refusal);
            Assert.Equal(0, gate.Answer.OpenCount);
            Assert.Equal("CityMod.esp", Assert.Single(gate.Sent.Takes).Plugin);
            var answer = await writer.CommitAsync(new[] { Move }, _patch, false, choices: gate.Sent);
            var file = Directory.GetFiles(Output, Plugin, SearchOption.AllDirectories).Single();
            using var written = SkyrimMod.CreateFromBinaryOverlay(file, SkyrimRelease.SkyrimSE);
            var cell = written.EnumerateMajorRecords<ICellGetter>().Single();
            Assert.Equal(CityAmbient.ToArgb(), cell.Lighting!.AmbientColor.ToArgb());
            Assert.Equal(96, cell.WaterHeight);   // WaterMod's change still carried
            Assert.Contains("Lux.esp", written.ModHeader.MasterReferences.Select(m => m.Master.FileName.String));   // the overruled change's plugin
        }
        finally { Forget(); }
    }

    /// <summary>Review must-fix 3: a write refused because of a choice the core no longer accepts names the way out.</summary>
    [Fact]
    public async Task AStaleChoiceRefusesTheWriteWithTheWayOut()
    {
        Choose("Lighting.AmbientColor", "Gone.esp");
        try
        {
            await using var writer = PatchWriter.OpenInProcess(Target, Path.Combine(_root, "writer"), TestCorpus.Path, _ => { });
            var said = (await Gate(writer)).Refusal;
            Assert.NotNull(said);
            Assert.Contains("Gone.esp", said);
            Assert.Contains("Parent records", said); Assert.Contains("dropped", said);
            Assert.DoesNotContain("\n", said);
            // view round 3's review: the refusal is said once (the core's own "nothing was written" is not repeated)
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(said!, "written"));
        }
        finally { Forget(); }
    }

    /// <summary>View round 3's review, should-fixes: the count's tooltip when it could not count and the banner when a record
    /// view could not open each say what to try; the repair's refusal without an Output Folder names the Start page, as the
    /// write's does.</summary>
    [Fact]
    public void TheCountTheRecordViewAndTheRepairSayWhatToTry()
    {
        Assert.Contains("stage or remove an edit to count them again", WorkbenchHost.NotCountedTip("the file is locked."));
        Assert.Contains("open the record again", RecordConflictWindow.CannotOpen("000D62:Skyrim.esm", "the file is locked."));
        Assert.Contains("Choose a Patch output folder in Settings", NavRepairLane.NoOutputFolder);
        foreach (var s in new[] { WorkbenchHost.NotCountedTip("the file is locked."), RecordConflictWindow.CannotOpen("000D62:Skyrim.esm", "the file is locked."), NavRepairLane.NoOutputFolder })
            Assert.DoesNotContain(". ", s.TrimEnd('.'));   // one sentence
    }

    /// <summary>Review S6 and its "not checked": the record view's index (the app's one <see cref="ProfileView"/>) and the
    /// write read the same plugins when MO2's folders are relocated under a base directory and a plugin sits in the overwrite
    /// folder: both see CityMod.esp, there, and its conflict with Lux.</summary>
    [Fact]
    public async Task TheViewAndTheWriteReadTheSamePluginsWithRelocatedFoldersAndAnOverwrite()
    {
        var baseDir = Path.Combine(_root, "relocated");
        Directory.CreateDirectory(baseDir);
        Directory.Move(Mods, Path.Combine(baseDir, "mods"));
        Directory.Move(Path.Combine(Instance, "profiles"), Path.Combine(baseDir, "profiles"));
        var overwrite = Path.Combine(baseDir, "overwrite");
        Directory.CreateDirectory(overwrite);
        File.Move(Path.Combine(baseDir, "mods", "CityMod", "CityMod.esp"), Path.Combine(overwrite, "CityMod.esp"));
        File.AppendAllText(Path.Combine(Instance, "ModOrganizer.ini"), "[Settings]\nbase_directory=" + baseDir.Replace(@"\", "/") + "\n");
        var target = new WriteTarget(Instance, "Default", Data, Output);
        Assert.StartsWith(baseDir, target.ModsDir, StringComparison.OrdinalIgnoreCase);
        var view = ProfileViews.For(target);
        Assert.Contains(view.PathsNow(), p => string.Equals(p, Path.Combine(overwrite, "CityMod.esp"), StringComparison.OrdinalIgnoreCase));
        // re-review S7: the target's one load-order read (the disable read-back, the large-reference lists at a commit and the
        // written read-back read through it too) sees the overwrite copy
        Assert.Contains(target.LoadOrder().OrderedPaths, p => string.Equals(p, Path.Combine(overwrite, "CityMod.esp"), StringComparison.OrdinalIgnoreCase));
        var state = new RecordConflictState(new CoreParentRecordSource(view, _cell, NewPatch));
        Assert.Equal(1, state.OpenConflicts);
        Assert.Contains("CityMod.esp", state.Plugins);
        await using var writer = PatchWriter.OpenInProcess(target, Path.Combine(_root, "writer"), TestCorpus.Path, _ => { });
        var gate = await ParentGate.CheckAsync(writer, s => writer.ApplyArgs(new[] { Move }, _patch, dryRun: true, into: null, outPath: null, s));
        Assert.Equal(1, gate.Answer.OpenCount);
        Assert.Equal(state.Plan.Conflicts.Single().Changes.Select(c => c.Plugin).OrderBy(p => p), new[] { "CityMod.esp", "Lux.esp" });
    }

    /// <summary>Review S5: an open view is planned again when the load order changes under it (here CityMod.esp is switched
    /// off in MO2 while the view is open): the conflict it raised is gone from the view.</summary>
    [Fact]
    public void AnOpenViewIsPlannedAgainWhenTheLoadOrderChanges()
    {
        var target = Target with { Output = Output };
        var state = new RecordConflictState(new CoreParentRecordSource(ProfileViews.For(target), _cell, NewPatch));
        Assert.Equal(1, state.OpenConflicts);
        Assert.Null(state.Replan());   // nothing changed: nothing planned again
        File.WriteAllLines(Path.Combine(Profile, "plugins.txt"), new[] { "*Skyrim.esm", "*Lux.esp", "CityMod.esp", "*WaterMod.esp" });
        Assert.Null(state.Replan());
        Assert.Equal(0, state.OpenConflicts);
        Assert.DoesNotContain("CityMod.esp", state.Plugins);
    }

    /// <summary>Re-review must-fix 1: a read-only view (a written patch's copy of the record) planned again after the load
    /// order changed leaves the modder's choices for that record as they were: it is not wired to offer choices.</summary>
    [Fact]
    public void AReadOnlyViewPlannedAgainLeavesTheChoicesAsTheyWere()
    {
        Choose("WaterHeight", "Skyrim.esm");
        try
        {
            var ro = new RecordConflictState(new CoreParentRecordSource(ProfileViews.For(Target), _cell, NewPatch), null, RecordConflictState.WrittenWhy);
            RecordConflictWindow.FollowChoices(ro, Target);
            File.WriteAllLines(Path.Combine(Profile, "plugins.txt"), new[] { "*Skyrim.esm", "*Lux.esp", "CityMod.esp", "*WaterMod.esp" });
            ro.Replan();
            Assert.DoesNotContain("CityMod.esp", ro.Plugins);   // it was planned again
            Assert.Equal(new[] { new ParentTake(_cell, "WaterHeight", "Skyrim.esm") }, ParentChoices.Of(Target, _cell));
        }
        finally { Forget(); }
    }

    /// <summary>Re-review S2: the app's one index of a load order is never disposed while a reader holds it. A plan holds the
    /// index it reads; the plugin list changing (a second reader builds a new index) or the view being let go (the LRU) only
    /// retires it, and it is disposed when that plan is done.</summary>
    [Fact]
    public void AnIndexIsNeverDisposedWhileAPlanReadsIt()
    {
        var freed = new System.Collections.Concurrent.ConcurrentBag<LoadOrderResolver>();
        void Freed(LoadOrderResolver r) => freed.Add(r);
        ProfileView.Disposing += Freed;
        try
        {
            var view = new ProfileView(Target);
            LoadOrderResolver first;
            using (var plan = view.Read())
            {
                first = plan.Resolver;
                File.WriteAllLines(Path.Combine(Profile, "plugins.txt"), new[] { "*Skyrim.esm", "*Lux.esp", "CityMod.esp", "*WaterMod.esp" });
                using (var second = view.Read()) Assert.NotSame(first, second.Resolver);   // the order changed: a new index
                Assert.DoesNotContain(first, freed);                                       // the first plan still reads its own
                view.Dispose();                                                            // the LRU lets the view go
                Assert.DoesNotContain(first, freed);
            }
            Assert.Contains(first, freed);   // disposed once its reader is done
        }
        finally { ProfileView.Disposing -= Freed; }
    }

    /// <summary>Re-review question 3 (item 12): the state tools' parents verb is a driving and capture surface only. It has
    /// no op that writes; a take the core refuses changes nothing; with no choice made the gate still refuses the write; a
    /// take the core accepts is a choice like a click's, which only a commit through the gate writes. Nothing is written.</summary>
    [Fact]
    public async Task TheParentsVerbWritesNoPatchAndCannotBypassTheGate()
    {
        var ui = ShellCollection.Ui.Value;
        var before = RecordConflictWindow.Present;
        string refused = "", took = "", others = "";
        try
        {
            await await ui.InvokeAsync(async () =>
            {
                RecordConflictWindow.Present = (s, t, _) => { RecordConflictWindow.FollowChoices(s, t); return new System.Windows.Window { Tag = new RecordConflictView(s) }; };
                await RecordConflictWindow.OpenAsync(Target, _cell, NewPatch);
                foreach (var op in new[] { "write", "commit", "apply", "repair_write" })
                    try { await ParentRecordTools.ActAsync(op, _cell.ToString(), "CityMod.esp", "Lighting.AmbientColor", null); others += $"accepted {op}; "; }
                    catch (InvalidOperationException ex) { others += ex.Message; }
                refused = await ParentRecordTools.ActAsync("take", _cell.ToString(), "Gone.esp", "Lighting.AmbientColor", null);
            });
            Assert.DoesNotContain("accepted", others);
            Assert.Equal(new[] { "open", "take", "undo_all", "menu", "capture", "window_menu" }, ParentRecordTools.Ops);
            Assert.Contains("Gone.esp", refused);
            Assert.Empty(ParentChoices.Of(Target, _cell));
            await using var writer = PatchWriter.OpenInProcess(Target, Path.Combine(_root, "writer"), TestCorpus.Path, _ => { });
            Assert.NotNull((await Gate(writer)).Refusal);   // nothing chosen: the gate still refuses
            took = await await ui.InvokeAsync(() => ParentRecordTools.ActAsync("take", _cell.ToString(), "CityMod.esp", "Lighting.AmbientColor", null));
            Assert.Equal("CityMod.esp", Assert.Single(ParentChoices.Of(Target, _cell)).Plugin);   // a choice like a click's
            Assert.Null((await Gate(writer)).Refusal);
            Assert.Empty(Directory.GetFiles(Output, "*.esp", SearchOption.AllDirectories));    // and nothing was written
        }
        finally { await ui.InvokeAsync(() => { RecordConflictWindow.CloseAll(); RecordConflictWindow.Present = before; }); Forget(); }
        Assert.StartsWith("took CityMod.esp's value", took);
    }

    /// <summary>Review must-fix 4: one window per record. A second open of a record already open, or still being planned
    /// (two quick clicks), brings that one forward; two writable states for one load order and record never exist, whatever
    /// patch each route plans it in (re-review must-fix 2).</summary>
    [Fact]
    public async Task ARecordAlreadyOpenIsBroughtForwardNotOpenedTwice()
    {
        var made = new List<RecordConflictState>();
        var ui = ShellCollection.Ui.Value;
        var before = RecordConflictWindow.Present;
        try
        {
            await await ui.InvokeAsync(async () =>
            {
                RecordConflictWindow.Present = (s, _, _) => { made.Add(s); return new System.Windows.Window(); };
                var first = RecordConflictWindow.OpenAsync(Target, _cell, NewPatch);
                var second = RecordConflictWindow.OpenAsync(Target, _cell, NewPatch);   // a second click while the first plans
                await Task.WhenAll(first, second);
                await RecordConflictWindow.OpenAsync(Target, _cell, NewPatch);          // and once it is open
                // re-review must-fix 2: the repair desk's route plans the record in its own patch; it meets the same window
                await RecordConflictWindow.OpenAsync(Target, _cell, Path.Combine(Output, "(new patch)", "WbNavRepair.esp"));
            });
            Assert.Single(made);
            // read-only views keep their patch in the key: two written patches' copies are two windows, beside the writable one
            await await ui.InvokeAsync(async () =>
            {
                await RecordConflictWindow.OpenAsync(Target, _cell, Path.Combine(Output, "A", "WbFixA.esp"), readOnlyWhy: RecordConflictState.WrittenWhy);
                await RecordConflictWindow.OpenAsync(Target, _cell, Path.Combine(Output, "B", "WbFixB.esp"), readOnlyWhy: RecordConflictState.WrittenWhy);
                await RecordConflictWindow.OpenAsync(Target, _cell, Path.Combine(Output, "B", "WbFixB.esp"), readOnlyWhy: RecordConflictState.WrittenWhy);
            });
            Assert.Equal(3, made.Count);
            Assert.Equal(1, made.Count(s => s.ReadOnlyWhy is null));
        }
        finally { await ui.InvokeAsync(() => { RecordConflictWindow.CloseAll(); RecordConflictWindow.Present = before; }); }
    }

    /// <summary>Review must-fix 2: a choice belongs to the load order and the record, so a nudge trial's and a batch proof's
    /// patch (their own names, their own folders) carry it as the commit does, and a write of another load order carries none.</summary>
    [Fact]
    public async Task EveryWriteOfTheEditsCarriesTheChoiceWhateverThePatchIsCalled()
    {
        Choose("Lighting.AmbientColor", "CityMod.esp");
        try
        {
            await using var writer = PatchWriter.OpenInProcess(Target, Path.Combine(_root, "writer"), TestCorpus.Path, _ => { });
            foreach (var (patch, outPath) in new[] { ("Workbench", (string?)null), ("WbTrial7", Path.Combine(_root, "trials", "t7")), ("WbBatch2", Path.Combine(_root, "trials", "b2")) })
            {
                var args = writer.ApplyArgs(new[] { Move }, patch, dryRun: false, into: null, outPath, ParentChoices.ForWrite(Target, new[] { _cell }));
                Assert.True(args.ContainsKey("parent_takes"), $"the write of {patch} carries no parent_takes");
                var row = Assert.Single((List<Dictionary<string, object?>>)args["parent_takes"]!);
                Assert.Equal((_cell.ToString(), "Lighting.AmbientColor", "CityMod.esp"), ((string)row["formid"]!, (string)row["property"]!, (string)row["plugin"]!));
            }
            // a trial write (its own name and folder, no choices passed by its caller) writes the chosen value; a choice for a
            // record it does not carry is not sent (the core would refuse it): the core names what the write carries
            ParentChoices.Offer(Target, new FormKey(Master, 0xABC), new[] { new ParentTake(new FormKey(Master, 0xABC), "WaterHeight", "Skyrim.esm") });
            var trials = Path.Combine(_root, "trials", "t8"); Directory.CreateDirectory(trials);
            await writer.CommitAsync(new[] { Move }, "WbTrial8", dryRun: false, outPath: trials);
            using var written = SkyrimMod.CreateFromBinaryOverlay(Directory.GetFiles(trials, "WbTrial8.esp", SearchOption.AllDirectories).Single(), SkyrimRelease.SkyrimSE);
            Assert.Equal(CityAmbient.ToArgb(), written.EnumerateMajorRecords<ICellGetter>().Single().Lighting!.AmbientColor.ToArgb());
            // another load order's write carries none
            var other = Target with { Profile = "Other" };
            Assert.Empty(ParentChoices.ForWrite(other, new[] { _cell }).Takes);
        }
        finally { Forget(); ParentChoices.Offer(Target, new FormKey(Master, 0xABC), Array.Empty<ParentTake>()); }
    }

    /// <summary>Review S7: a write clears only the choices it sent, and a choice made after they were read stays.</summary>
    [Fact]
    public void AWriteClearsOnlyTheChoicesItSent()
    {
        var otherCell = new FormKey(Master, 0xABC);
        Choose("Lighting.AmbientColor", "CityMod.esp");
        try
        {
            var sent = ParentChoices.ForWrite(Target, null);
            ParentChoices.Offer(Target, otherCell, new[] { new ParentTake(otherCell, "WaterHeight", "Skyrim.esm") });   // made while the write ran
            ParentChoices.Written(sent);
            Assert.Empty(ParentChoices.Of(Target, _cell));
            Assert.Single(ParentChoices.Of(Target, otherCell));
            // a record whose choice changed after the write read it keeps the newer one
            Choose("Lighting.AmbientColor", "Lux.esp");
            var stale = ParentChoices.ForWrite(Target, null);
            Choose("Lighting.AmbientColor", "CityMod.esp");
            ParentChoices.Written(stale);
            Assert.Equal("CityMod.esp", Assert.Single(ParentChoices.Of(Target, _cell)).Plugin);
        }
        finally { Forget(); ParentChoices.Offer(Target, otherCell, Array.Empty<ParentTake>()); }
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

    /// <summary>The owner's item 1 (ruled): choices live as long as the load order does. Another scene on the same target
    /// keeps them; a change of target (instance, profile) forgets them; a first target forgets nothing.</summary>
    [Fact]
    public void ChoicesLiveAsLongAsTheTarget()
    {
        Assert.False(ParentChoices.ClearsFor(Target, Target));
        Assert.False(ParentChoices.ClearsFor(Target, new WriteTarget(Instance, "Default", Data, Output)));   // the same target, made again
        Assert.False(ParentChoices.ClearsFor(null, Target));
        Assert.True(ParentChoices.ClearsFor(Target, Target with { Profile = "Other" }));
        Assert.True(ParentChoices.ClearsFor(Target, Target with { Instance = Instance + "2" }));
    }

    [Fact]
    public void ChoicesAreHeldPerLoadOrderAndRecord()
    {
        Choose("WaterHeight", "Skyrim.esm");
        try
        {
            Assert.Single(ParentChoices.Of(Target, _cell));
            Assert.Empty(ParentChoices.Of(Target with { Instance = Instance + "2" }, _cell));
            var wire = Assert.Single(ParentChoices.Wire(ParentChoices.ForWrite(Target, null).Takes));
            Assert.Equal((_cell.ToString(), "WaterHeight", "Skyrim.esm"), ((string)wire["formid"]!, (string)wire["property"]!, (string)wire["plugin"]!));
        }
        finally { Forget(); }
        Assert.Empty(ParentChoices.Of(Target, _cell));
    }

    // ---- the repair desk's write (review MF2): the same choices, asked of the core in a dry run before it writes ----

    List<Dictionary<string, object?>> MoveOps() =>
        new() { new() { ["formid"] = _child.ToString(), ["field_path"] = "Placement.Position", ["value"] = "40,50,60" } };

    [Fact]
    public async Task TheRepairsCallCarriesTheChoicesForTheRecordsItCarries()
    {
        var bare = RepairParentGate.Args(MoveOps(), Plugin, Output, SentChoices.None(Target));
        Assert.False(bare.ContainsKey("parent_takes"));
        Assert.Equal(_patch, bare["patch"]);
        Choose("Lighting.AmbientColor", "Lux.esp");
        var notCarried = new FormKey(Master, 0xABC);
        ParentChoices.Offer(Target, notCarried, new[] { new ParentTake(notCarried, "WaterHeight", "Skyrim.esm") });
        try
        {
            await using var writer = PatchWriter.OpenInProcess(Target, Path.Combine(_root, "writer"), TestCorpus.Path, _ => { });
            var gate = await RepairParentGate.CheckAsync(writer, MoveOps(), Plugin, Output);
            Assert.Null(gate.Refusal);
            var args = RepairParentGate.Args(MoveOps(), Plugin, Output, gate.Sent);
            // the repair's own cell's choice is sent; a choice for a record the repair does not carry is not (the write refuses one)
            var row = Assert.Single((List<Dictionary<string, object?>>)args["parent_takes"]!);
            Assert.Equal((_cell.ToString(), "Lighting.AmbientColor", "Lux.esp"), ((string)row["formid"]!, (string)row["property"]!, (string)row["plugin"]!));
        }
        finally { Forget(); ParentChoices.Offer(Target, notCarried, Array.Empty<ParentTake>()); }
    }

    [Fact]
    public async Task TheRepairIsRefusedWhileAParentValueIsOpenAndGoesOnOnceChosen()
    {
        await using var writer = PatchWriter.OpenInProcess(Target, Path.Combine(_root, "writer"), TestCorpus.Path, _ => { });
        var open = (await RepairParentGate.CheckAsync(writer, MoveOps(), Plugin, Output)).Answer.Open;
        var o = Assert.Single(open);
        Assert.Equal((_cell, "Lighting.AmbientColor"), (o.Record, o.Property));
        var said = new RepairParentsOpen(open, Plugin).Message;
        Assert.Contains("Ambient Color", said); Assert.Contains("Parent records", said); Assert.Contains("not written", said);
        Assert.Empty(Directory.GetFiles(Output, Plugin, SearchOption.AllDirectories));   // the dry run wrote nothing
        Choose("Lighting.AmbientColor", "Lux.esp");
        try { Assert.Empty((await RepairParentGate.CheckAsync(writer, MoveOps(), Plugin, Output)).Answer.Open); }
        finally { Forget(); }
    }

    /// <summary>Re-review must-fix 3, the gate both repair routes share (the houseCARL writer's and the set's navedit write,
    /// each through <see cref="RepairParentGate.Refuse"/>): a choice that no longer fits refuses the repair with the repair
    /// bar's own way out, never the write bar's, and names the record the repair bar's "Parent records" then lists.</summary>
    [Fact]
    public async Task AStaleChoiceRefusesTheRepairWithTheRepairBarsWayOut()
    {
        Choose("Lighting.AmbientColor", "Gone.esp");
        try
        {
            await using var writer = PatchWriter.OpenInProcess(Target, Path.Combine(_root, "writer"), TestCorpus.Path, _ => { });
            var gate = await RepairParentGate.CheckAsync(writer, MoveOps(), Plugin, Output);
            Assert.NotNull(gate.Refusal);
            Assert.Contains("\"Parent records\" beside Write repair", gate.Refusal);
            Assert.DoesNotContain("Write patch", gate.Refusal);
            Assert.Contains("Gone.esp", gate.Refusal); Assert.Contains("dropped", gate.Refusal);
            Assert.DoesNotContain("\n", gate.Refusal);
            var refused = Assert.Throws<RepairParentsOpen>(() => RepairParentGate.Refuse(gate, Plugin));
            Assert.Equal(gate.Refusal, refused.Message);
            Assert.Equal((_cell, "cell"), (Assert.Single(refused.Open).Record, refused.Open[0].RecordType));
            Assert.Empty(Directory.GetFiles(Output, Plugin, SearchOption.AllDirectories));
        }
        finally { Forget(); }
    }

    /// <summary>Re-review S4, S8: the count's "not counted" for want of an Output Folder names no environment variable and says
    /// where to choose one; the writer's own refusal says the same; a parent list that could not be read is one sentence with
    /// something to try.</summary>
    [Fact]
    public async Task TheSentencesNameNoVariableAndSayWhatToTry()
    {
        Assert.Contains("Choose a Patch output folder in Settings", WorkbenchHost.NoOutputFolder);
        var refused = await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            await using var w = PatchWriter.OpenInProcess(Target with { Output = null }, Path.Combine(_root, "writer"), TestCorpus.Path, _ => { });
        });
        Assert.Contains("Choose a Patch output folder in Settings", refused.Message);
        foreach (var s in new[] { WorkbenchHost.NoOutputFolder, refused.Message, WorkbenchHost.ParentsUnreadSentence("the file is locked.") })
        {
            Assert.DoesNotContain("WB_", s);
            Assert.DoesNotContain(". ", s.TrimEnd('.'));   // one sentence
        }
        Assert.EndsWith("then click Parent records again.", WorkbenchHost.ParentsUnreadSentence("the file is locked."));
    }

    [Fact]
    public void AnAnswerWithoutJsonListsNothingOpen()
    {
        Assert.Empty(RepairParentGate.OpenIn("error: the write was refused for another reason."));
        var open = RepairParentGate.OpenIn("{\"error\":\"x\",\"parent_undecided\":[{\"formid\":\"000800:Skyrim.esm\",\"record_type\":\"cell\",\"property\":\"Name\",\"change\":{}}]}");
        Assert.Equal("Name", Assert.Single(open).Property);
        // every repair route sends the modder to the same way in, and names no program
        var said = new RepairParentsOpen(open, "WbNavRepair.esp").Message;
        Assert.Contains("Parent records", said); Assert.DoesNotContain("navedit", said);
    }

    /// <summary>Item 12: the set-carrying repair's write (navedit write --repair-plan) passes the record view's choices as
    /// --parent-takes FILE and reads the values it left open from its one data line, never from its sentences (contract
    /// 2026-11-30 19:55:16).</summary>
    [Fact]
    public void TheSetRepairPassesTheChoicesToItsWriteAndReadsItsDataLine()
    {
        Assert.Equal(new[] { "write", "--repair-plan", "p.json", "--out", "x.esp", "--parent-takes", "t.json" }, NavRepairLane.NaveditWriteArgs("p.json", "x.esp", "t.json"));
        Assert.DoesNotContain("--parent-takes", NavRepairLane.NaveditWriteArgs("p.json", "x.esp", null));
        var output = "navedit write: the write engine refused the patch: anything at all\n"
                     + "parent choices open: {\"parent_conflicts\":[{\"formid\":\"000801:Skyrim.esm\",\"record_type\":\"cell\",\"property\":\"Lighting.AmbientColor\",\"changes\":[]}],"
                     + "\"parent_records\":[{\"formid\":\"000801:Skyrim.esm\",\"record_type\":\"cell\"}]}\n"
                     + "navedit write: choose each with --parent-takes TAKES.json\n";
        var o = Assert.Single(NavRepairLane.NaveditOpen(output));
        Assert.Equal(("Lighting.AmbientColor", "cell"), (o.Property, o.RecordType));
        Assert.Empty(NavRepairLane.NaveditOpen("navedit write: the write engine refused the patch: parent choices open somewhere\n"));
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* fixture cleanup */ } }
}
