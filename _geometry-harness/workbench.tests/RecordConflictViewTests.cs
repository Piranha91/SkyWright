using System.Drawing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using SkyWright.Core;
using Workbench;
using Xunit;
using Size = System.Windows.Size;
using Color = System.Drawing.Color;

namespace WorkbenchTests;

/// <summary>The record conflict view's state on the worked example (decisions 154, 155): Skyrim.esm defines an interior
/// cell; Lux.esp changes its lighting (ambient colour and fog near); CityMod.esp loads after Lux with the vanilla lighting
/// (an unaware copy); WaterMod.esp changes the water height; the patch is last. Every plan is the core's
/// (<see cref="ParentDelta.Plan"/>); these tests check what the view's state makes of it. With WB_RECORD_VIEW_SHOTS naming a
/// folder, the view is drawn offscreen with the app's theme to four PNGs there.</summary>
[Collection("Shell"), Trait("tier", "integration")]
public sealed class RecordConflictViewTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "sw-recview-" + Guid.NewGuid().ToString("N"));
    readonly Cell _vanilla;
    readonly FormKey _cell;
    static readonly ModKey Master = ModKey.FromNameAndExtension("Skyrim.esm");
    static readonly Color VanillaAmbient = Color.FromArgb(0, 46, 40, 34), LuxAmbient = Color.FromArgb(0, 92, 78, 64), CityAmbient = Color.FromArgb(0, 120, 96, 72);
    const float VanillaFogNear = 64, LuxFogNear = 220, VanillaWater = 0, ModWater = 96;
    const string Patch = "SkyWright Patch.esp";
    LoadOrderResolver? _resolver;
    LoadOrderResolver.OverlaySession? _session;

    public RecordConflictViewTests()
    {
        Directory.CreateDirectory(_root);
        var master = new SkyrimMod(Master, SkyrimRelease.SkyrimSE);
        var cell = new Cell(master.GetNextFormKey(), SkyrimRelease.SkyrimSE)
        {
            EditorID = "WhiterunBanneredMare", Flags = Cell.Flag.IsInteriorCell, WaterHeight = VanillaWater,
            Lighting = new CellLighting { AmbientColor = VanillaAmbient, FogNear = VanillaFogNear, FogFar = 3000 },
        };
        PutCell(master, cell);
        _cell = cell.FormKey;
        _vanilla = cell.DeepCopy();
        Save(master);
        Save(Variant("Lux", c => { c.Lighting!.AmbientColor = LuxAmbient; c.Lighting.FogNear = LuxFogNear; }), Master);
        Save(Variant("CityMod", _ => { }), Master);
        Save(Variant("WaterMod", c => c.WaterHeight = ModWater), Master);
    }

    SkyrimMod Variant(string name, Action<Cell> change)
    {
        var mod = new SkyrimMod(new ModKey(name, ModType.Plugin), SkyrimRelease.SkyrimSE);
        var copy = _vanilla.DeepCopy(); change(copy); PutCell(mod, copy);
        return mod;
    }

    string PathOf(string file) => Path.Combine(_root, file);

    void Save(SkyrimMod mod, params ModKey[] masters) =>
        mod.BeginWrite.ToPath(PathOf(mod.ModKey.FileName)).WithLoadOrder(masters)
            .WithKnownMasters(masters.Select(k => new KeyedMasterStyle(k, MasterStyle.Full)).ToArray())
            .WithExtraIncludedMasters(masters).Write();

    static void PutCell(SkyrimMod mod, Cell cell)
    {
        var block = new CellBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock };
        var sub = new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock };
        sub.Cells.Add(cell); block.SubBlocks.Add(sub); mod.Cells.Records.Add(block);
    }

    /// <summary>CityMod with its own ambient colour: a real second change to Lux's element.</summary>
    void MakeCityModLighting()
    {
        _session?.Dispose(); _resolver?.Dispose(); _session = null; _resolver = null;   // nothing holds the old file
        Save(Variant("CityMod", c => c.Lighting!.AmbientColor = CityAmbient), Master);
    }

    RecordConflictState Open(params string[] order)
    {
        if (order.Length == 0) order = new[] { "Skyrim.esm", "Lux.esp", "CityMod.esp", "WaterMod.esp" };
        _session?.Dispose(); _resolver?.Dispose();
        _resolver = LoadOrderResolver.Build(order.Select(PathOf).ToList());
        return new RecordConflictState(new CoreParentRecordSource(_resolver, _cell, PathOf(Patch)));
    }

    /// <summary>The patch already holds the cell, made from Lux.esp (its masters Skyrim.esm and Lux.esp): Lux's lighting, and
    /// its own fog far (5000) that nobody below changed: the modder's earlier decision.</summary>
    RecordConflictState OpenHeld()
    {
        var patch = new SkyrimMod(ModKey.FromNameAndExtension(Patch), SkyrimRelease.SkyrimSE);
        var copy = _vanilla.DeepCopy(); copy.Lighting!.AmbientColor = LuxAmbient; copy.Lighting.FogNear = LuxFogNear; copy.Lighting.FogFar = 5000;
        PutCell(patch, copy);
        Save(patch, Master, ModKey.FromNameAndExtension("Lux.esp"));
        // the core sees a file at the destination path that holds the cell: the held plan, the patch's copy on top
        return Open("Skyrim.esm", "Lux.esp", "CityMod.esp", "WaterMod.esp", Patch);
    }

    /// <summary>The cell's name made localized in Skyrim.esm, Lux.esp and CityMod.esp with different texts, then the string
    /// files removed: SkyWright cannot tell whether Lux or CityMod changed it.</summary>
    void MakeNamesUnreadable()
    {
        _session?.Dispose(); _resolver?.Dispose(); _session = null; _resolver = null;
        foreach (var (file, text) in new[] { ("Skyrim.esm", "The Bannered Mare"), ("Lux.esp", "Bannered Mare (Lux)"), ("CityMod.esp", "Bannered Mare (City)") })
        {
            var mod = SkyrimMod.CreateFromBinary(PathOf(file), SkyrimRelease.SkyrimSE);
            mod.UsingLocalization = true;
            mod.EnumerateMajorRecords<Cell>().Single().Name = text;
            var masters = file == "Skyrim.esm" ? Array.Empty<ModKey>() : new[] { Master };
            mod.BeginWrite.ToPath(PathOf(file)).WithLoadOrder(masters)
                .WithKnownMasters(masters.Select(k => new KeyedMasterStyle(k, MasterStyle.Full)).ToArray()).Write();
        }
        Directory.Delete(Path.Combine(_root, "Strings"), true);
    }

    /// <summary>A plan the view is handed by a stand-in source, for the one state no small fixture reaches through the core:
    /// a value the core says cannot be written (the core's own sentence shape). Lux's fog near is the planned value and
    /// cannot be written; taking Skyrim.esm's cannot either; taking WaterMod.esp's (the copy the patch is built on) can.</summary>
    sealed class CannotWriteSource : IParentRecordSource
    {
        readonly FormKey _cell;
        internal CannotWriteSource(FormKey cell) => _cell = cell;
        public string Title => "Cell WhiterunBanneredMare 000800:Skyrim.esm";
        public string Destination => Patch;
        static readonly string[] Providers = { "Skyrim.esm", "Lux.esp", "WaterMod.esp" };
        string Sentence(string plugin) => $"cannot write cell 000800:Skyrim.esm Lighting.FogNear from '{plugin}': the copy it goes into has no Lighting; choose another plugin's value for it or forward the whole record from '{plugin}'.";
        public ParentPlan? Plan(IReadOnlyList<ParentTake> takes, out string? refusal)
        {
            refusal = null;
            var take = takes.LastOrDefault(t => t.Property == "Lighting.FogNear");
            string result = take?.Plugin ?? "Lux.esp";
            var values = new Dictionary<string, ParentValue>(StringComparer.OrdinalIgnoreCase)
                { ["Skyrim.esm"] = new(true, "64"), ["Lux.esp"] = new(true, "220"), ["WaterMod.esp"] = new(false, "none") };
            var water = new Dictionary<string, ParentValue>(StringComparer.OrdinalIgnoreCase)
                { ["Skyrim.esm"] = new(true, "0"), ["Lux.esp"] = new(true, "0"), ["WaterMod.esp"] = new(true, "96") };
            var rows = new[]
            {
                new ParentRow("Lighting.FogNear", "Lighting", "XCLL", "FogNear", values, new[] { "Lux.esp" }, result, take is null ? "change" : "taken",
                              result == "WaterMod.esp" ? null : Sentence(result)),
                new ParentRow("WaterHeight", "WaterHeight", "XCLW", "WaterHeight", water, new[] { "WaterMod.esp" }, "WaterMod.esp", "change", null),
            };
            return new ParentPlan(_cell, "cell", Patch, "WaterMod.esp", Providers, Array.Empty<ParentChange>(), Array.Empty<ParentConflict>(),
                                  Array.Empty<ParentChange>(), Array.Empty<ParentSource>(), Array.Empty<string>())
                { Rows = rows, MadeFromOf = new Dictionary<string, IReadOnlyList<string>> { ["Skyrim.esm"] = Array.Empty<string>(), ["Lux.esp"] = new[] { "Skyrim.esm" }, ["WaterMod.esp"] = new[] { "Skyrim.esm" } } };
        }
    }

    /// <summary>An open conflict row the core also gives a cannot-write sentence (the first changer's value could not be
    /// written if taken): one value to choose, not two.</summary>
    sealed class OpenAndCannotSource : IParentRecordSource
    {
        readonly FormKey _cell;
        internal OpenAndCannotSource(FormKey cell) => _cell = cell;
        public string Title => "Cell WhiterunBanneredMare 000800:Skyrim.esm";
        public string Destination => Patch;
        public ParentPlan? Plan(IReadOnlyList<ParentTake> takes, out string? refusal)
        {
            refusal = null;
            var values = new Dictionary<string, ParentValue>(StringComparer.OrdinalIgnoreCase)
                { ["Skyrim.esm"] = new(true, "64"), ["Lux.esp"] = new(true, "220"), ["CityMod.esp"] = new(true, "300") };
            var changes = new[] { new ParentChange(_cell, "cell", "Lighting.FogNear", "Lux.esp", "Skyrim.esm", new(true, "64"), new(true, "220"), true),
                                  new ParentChange(_cell, "cell", "Lighting.FogNear", "CityMod.esp", "Skyrim.esm", new(true, "64"), new(true, "300"), true) };
            var row = new ParentRow("Lighting.FogNear", "Lighting", "XCLL", "FogNear", values, new[] { "Lux.esp", "CityMod.esp" }, null, "conflict",
                                    "cannot write cell 000800:Skyrim.esm Lighting.FogNear from 'Lux.esp': the copy it goes into has no Lighting.");
            return new ParentPlan(_cell, "cell", Patch, "CityMod.esp", new[] { "Skyrim.esm", "Lux.esp", "CityMod.esp" }, changes,
                                  new[] { new ParentConflict(_cell, "cell", "Lighting.FogNear", changes) }, Array.Empty<ParentChange>(), Array.Empty<ParentSource>(), Array.Empty<string>())
                { Rows = new[] { row } };
        }
    }

    /// <summary>A source that notes the thread of every plan and throws on a plan with a take of <see cref="Throws"/> (a
    /// plugin file rewritten under the open view).</summary>
    sealed class RecordingSource(IParentRecordSource inner) : IParentRecordSource
    {
        internal readonly System.Collections.Concurrent.ConcurrentBag<int> Threads = new();
        internal string Throws = "WaterHeight";
        public string Title => inner.Title;
        public string Destination => inner.Destination;
        public ParentPlan? Plan(IReadOnlyList<ParentTake> takes, out string? refusal)
        {
            Threads.Add(Environment.CurrentManagedThreadId);
            if (takes.Any(t => t.Property == Throws)) throw new IOException("the plugin file is being written");
            return inner.Plan(takes, out refusal);
        }
    }

    /// <summary>Review S4: a click's plan runs off the window's thread with a visible working state, and a plan that throws is
    /// said in one sentence instead of ending the app.</summary>
    [Fact]
    public async Task AClicksPlanRunsOffTheWindowsThreadAndAThrowIsSaid()
    {
        var src = new RecordingSource(new CannotWriteSource(_cell));
        var state = new RecordConflictState(src);   // opened off the window's thread, as the window opens it
        int ui = 0; string? working = null, said = null;
        await await ShellCollection.Ui.Value.InvokeAsync(async () =>
        {
            ui = Environment.CurrentManagedThreadId;
            var view = new RecordConflictView(state);
            var click = view.Take("WaterHeight", "Skyrim.esm");
            working = view.Working;
            await click;
            said = view.Said;
            view.Detach();
        });
        Assert.DoesNotContain(ui, src.Threads);
        Assert.NotNull(working);
        Assert.NotNull(said);
        Assert.Contains("could not be planned", said);
        Assert.Contains("being written", said);
        Assert.Empty(state.Takes);
    }

    /// <summary>A source whose load order can be changed under the view (its stamp) and whose next plan waits, once
    /// <see cref="Hold"/> is set, until <see cref="Go"/> is set (a slow re-plan, seen while it runs).</summary>
    sealed class HeldSource(IParentRecordSource inner) : IParentRecordSource
    {
        internal volatile bool Hold;
        internal readonly ManualResetEventSlim Planning = new(), Go = new(), StampReading = new(), StampGo = new();
        /// <summary>Once set, the next read of the stamp waits until <see cref="StampGo"/> is set (a slow load-order check,
        /// as ProfileView.Read rebuilding the index); the reads after it do not.</summary>
        internal volatile bool StampHold;
        object? _stamp = "first load order";
        public object? Stamp
        {
            get
            {
                var now = _stamp;
                if (StampHold) { StampHold = false; StampReading.Set(); StampGo.Wait(TimeSpan.FromMinutes(2)); }
                return now;
            }
            set => _stamp = value;
        }
        public string Title => inner.Title;
        public string Destination => inner.Destination;
        public ParentPlan? Plan(IReadOnlyList<ParentTake> takes, out string? refusal)
        {
            if (Hold) { Planning.Set(); Go.Wait(TimeSpan.FromMinutes(2)); }
            return inner.Plan(takes, out refusal);
        }
    }

    /// <summary>Re-review S1: a re-plan after the load order changed goes through the same guarded path as a click: the view
    /// says it is working, takes no click meanwhile, and what the view draws with (the takes, what a value would meet) is
    /// read without waiting for the plan.</summary>
    [Fact]
    public async Task ARePlanShowsItIsWorkingAndDrawingNeverWaitsForIt()
    {
        var src = new HeldSource(new CannotWriteSource(_cell));
        var state = new RecordConflictState(src, new[] { new ParentTake(_cell, "WaterHeight", "Skyrim.esm") });
        string? working = null; bool clickTaken = true, readWaited = true; Task? replan = null;
        try
        {
            await await ShellCollection.Ui.Value.InvokeAsync(async () =>
            {
                var view = new RecordConflictView(state);
                src.Stamp = "the load order changed in MO2"; src.Hold = true;
                replan = view.ReplanAsync();
                await Task.Run(() => src.Planning.Wait(TimeSpan.FromMinutes(2)));   // the re-plan is inside the core now
                working = view.Working;
                var click = view.Take("Lighting.FogNear", "WaterMod.esp");
                clickTaken = !click.IsCompleted;                                  // a click while it works starts nothing
                var read = Task.Run(() => (state.Takes.Count, state.KnownWouldFail("Lighting.FogNear", "Skyrim.esm")));
                readWaited = await Task.WhenAny(read, Task.Delay(TimeSpan.FromSeconds(20))) != read;
                src.Go.Set();
                await replan;
                view.Detach();
            });
        }
        finally { src.Go.Set(); }
        Assert.NotNull(working);
        Assert.Contains("planned again", working);
        Assert.False(clickTaken, "a click while the re-plan works started a plan");
        Assert.False(readWaited, "reading the takes and what a value would meet waited for the re-plan");
        Assert.Equal(new[] { new ParentTake(_cell, "WaterHeight", "Skyrim.esm") }, state.Takes);
        Assert.False(state.LoadOrderChanged);
    }

    /// <summary>View round 3's review, must-fix 1: a click that lands while the re-plan is still checking the load order
    /// (a stamp read that takes seconds on a large order) does not lose the re-plan: the click plans the record again for
    /// the load order now before its own choice.</summary>
    [Fact]
    public async Task AClickDuringTheLoadOrderCheckStillPlansAgain()
    {
        var src = new HeldSource(new CannotWriteSource(_cell));
        var state = new RecordConflictState(src, new[] { new ParentTake(_cell, "WaterHeight", "Skyrim.esm") });
        try
        {
            await await ShellCollection.Ui.Value.InvokeAsync(async () =>
            {
                var view = new RecordConflictView(state);
                src.Stamp = "the load order changed in MO2"; src.StampHold = true;
                var replan = view.ReplanAsync();
                await Task.Run(() => src.StampReading.Wait(TimeSpan.FromMinutes(2)));   // the check is reading the load order
                src.Hold = true;
                var click = view.Take("Lighting.FogNear", "WaterMod.esp");             // the modder clicks meanwhile
                await Task.Run(() => src.Planning.Wait(TimeSpan.FromMinutes(2)));      // the click's plan is in the core
                src.StampGo.Set();
                await replan;                                                          // the check ends while the click works
                src.Go.Set();
                await click;
                view.Detach();
            });
        }
        finally { src.StampGo.Set(); src.Go.Set(); }
        Assert.False(state.LoadOrderChanged, "the record was not planned again for the load order now");
    }

    /// <summary>Review S10: whether a plugin's own change is not taken is the core's fact (ParentRow.NotTaken), never read from
    /// display text: two colours that differ only in the unused alpha byte read the same, yet one is not taken.</summary>
    sealed class SameTextSource(FormKey cell) : IParentRecordSource
    {
        public string Title => "Cell";
        public string Destination => Patch;
        public ParentPlan? Plan(IReadOnlyList<ParentTake> takes, out string? refusal)
        {
            refusal = null;
            var values = new Dictionary<string, ParentValue>(StringComparer.OrdinalIgnoreCase)
                { ["Skyrim.esm"] = new(true, "RGB 46,40,34"), ["Lux.esp"] = new(true, "RGB 92,78,64"), ["CityMod.esp"] = new(true, "RGB 92,78,64") };
            var row = new ParentRow("Lighting.AmbientColor", "Lighting", "XCLL", "AmbientColor", values, new[] { "Lux.esp", "CityMod.esp" }, "CityMod.esp", "change", null)
                { NotTaken = new[] { "Lux.esp" } };
            return new ParentPlan(cell, "cell", Patch, "CityMod.esp", new[] { "Skyrim.esm", "Lux.esp", "CityMod.esp" }, Array.Empty<ParentChange>(),
                                  Array.Empty<ParentConflict>(), Array.Empty<ParentChange>(), Array.Empty<ParentSource>(), Array.Empty<string>()) { Rows = new[] { row } };
        }
    }

    [Fact]
    public void NotTakenIsTheCoresFactNotTheText()
    {
        var ambient = Row(new RecordConflictState(new SameTextSource(_cell)), "Lighting.AmbientColor");
        Assert.True(CellOf(ambient, "Lux.esp").NotTaken);
        Assert.False(CellOf(ambient, "CityMod.esp").NotTaken);
    }

    /// <summary>Review S2: the view's badge counts distinct rows, as the bar beside Write patch counts the core's.</summary>
    [Fact]
    public void AnOpenRowThatAlsoCannotBeWrittenIsOneValueToChoose()
    {
        var s = new RecordConflictState(new OpenAndCannotSource(_cell));
        Assert.Equal(1, s.OpenValues);
        Assert.Equal(1, s.OpenConflicts);
        Assert.Equal(0, s.CannotWriteRows);
        Assert.Contains("1 conflict is open", s.OpenSentence);
        Assert.EndsWith("for it.", s.OpenSentence);
    }

    static RecordRow Row(RecordConflictState s, string property) => Assert.Single(s.Rows, r => r.Property == property);
    static RecordCell CellOf(RecordRow r, string plugin) => Assert.Single(r.Cells, c => c.Plugin == plugin);

    [Fact]
    public void DisjointChangesAreAllForwardedAndNothingIsOpen()
    {
        var s = Open();
        Assert.Equal(new[] { "Skyrim.esm", "Lux.esp", "CityMod.esp", "WaterMod.esp" }, s.Plugins);
        Assert.Equal(0, s.OpenConflicts);
        Assert.Empty(s.BuiltOn("Skyrim.esm"));
        Assert.Equal(new[] { "Skyrim.esm" }, s.BuiltOn("CityMod.esp"));
        Assert.All(s.Rows, r => Assert.Null(r.CannotWrite));   // nothing here needs a copy the write cannot make
        // the rows are the core's, in the core's order, nothing added or dropped
        Assert.Equal(s.Plan.Rows.Select(r => r.Element), s.Rows.Select(r => r.Property));
        Assert.StartsWith("XCLL - ", Row(s, "Lighting.AmbientColor").Group);
        var ambient = Row(s, "Lighting.AmbientColor");
        Assert.Equal(PatchFrom.Change, ambient.Patch.From);
        Assert.Equal("Lux.esp", ambient.Patch.Plugin);
        Assert.Equal(CellOf(ambient, "Lux.esp").Value, ambient.Patch.Value);
        Assert.True(CellOf(ambient, "Lux.esp").OwnChange);
        Assert.False(CellOf(ambient, "CityMod.esp").OwnChange);   // an unaware copy: carried, not a change
        Assert.Equal(CellOf(ambient, "Skyrim.esm").Value, CellOf(ambient, "CityMod.esp").Value);
        Assert.True(CellOf(ambient, "WaterMod.esp").WinsToday);
        var water = Row(s, "WaterHeight");
        Assert.Equal("WaterMod.esp", water.Patch.Plugin);
        Assert.Equal(PatchFrom.Change, water.Patch.From);
        // the default filter shows the three rows some plugin changed; all rows shows every element
        Assert.Equal(new[] { "Lighting.AmbientColor", "Lighting.FogNear", "WaterHeight" }, s.Shown.Select(r => r.Property).OrderBy(p => p, StringComparer.Ordinal));
        s.AllRows = true;
        Assert.True(s.Shown.Count > 10);
        Assert.Contains(s.Shown, r => r.Property == "Lighting.FogFar" && r.Patch.From == PatchFrom.Unchanged);
        Assert.Empty(s.Takes);
    }

    [Fact]
    public void AConflictIsOpenUntilChosenAndTheTakeIsWhatTheWriteGets()
    {
        MakeCityModLighting();
        var s = Open();
        Assert.Equal(1, s.OpenConflicts);
        var ambient = Row(s, "Lighting.AmbientColor");
        Assert.True(ambient.Conflict);
        Assert.Equal(PatchFrom.Open, ambient.Patch.From);
        Assert.Null(ambient.Patch.Value);
        Assert.Contains("Lux.esp", ambient.Why); Assert.Contains("CityMod.esp", ambient.Why);
        Assert.Contains("neither has the other as a master", ambient.Why);   // SSEEdit's words (review, owner item 4)
        Assert.True(CellOf(ambient, "Lux.esp").InConflict && CellOf(ambient, "CityMod.esp").InConflict);
        Assert.False(CellOf(ambient, "Skyrim.esm").InConflict);
        Assert.False(Row(s, "Lighting.FogNear").Conflict);   // Lux's other lighting change is still forwarded
        Assert.Contains("1 conflict is open", s.OpenSentence);

        Assert.Null(s.Take("Lighting.AmbientColor", "CityMod.esp"));
        Assert.Equal(0, s.OpenConflicts);
        ambient = Row(s, "Lighting.AmbientColor");
        Assert.False(ambient.Conflict);
        Assert.Equal(PatchFrom.Chosen, ambient.Patch.From);
        Assert.Equal(CellOf(ambient, "CityMod.esp").Value, ambient.Patch.Value);
        Assert.Equal(new[] { new ParentTake(_cell, "Lighting.AmbientColor", "CityMod.esp") }, s.Takes);
        Assert.True(CellOf(ambient, "Lux.esp").NotTaken);   // the overruled change is marked, not shown as a winning change
        Assert.False(CellOf(ambient, "CityMod.esp").NotTaken);
        // a second choice on the row replaces the first
        Assert.Null(s.Take("Lighting.AmbientColor", "Lux.esp"));
        Assert.Equal(new[] { new ParentTake(_cell, "Lighting.AmbientColor", "Lux.esp") }, s.Takes);
        // undo returns to the core's proposal: the conflict is open again
        Assert.Null(s.Undo("Lighting.AmbientColor"));
        Assert.Equal(1, s.OpenConflicts);
        Assert.Empty(s.Takes);
        Assert.Equal(PatchFrom.Open, Row(s, "Lighting.AmbientColor").Patch.From);
    }

    [Fact]
    public void AManualTakeBackToTheDefiningPluginIsTheModdersChoiceAndCanBeUndone()
    {
        var s = Open();
        Assert.Null(s.Take("WaterHeight", "Skyrim.esm"));
        var water = Row(s, "WaterHeight");
        Assert.Equal(PatchFrom.Chosen, water.Patch.From);
        Assert.Equal("Skyrim.esm", water.Patch.Plugin);
        Assert.Equal(CellOf(water, "Skyrim.esm").Value, water.Patch.Value);
        Assert.Contains(s.Plan.Sources, x => x.Property == "WaterHeight" && x.Plugin == "Skyrim.esm" && x.Taken);
        Assert.Equal(0, s.OpenConflicts);
        Assert.Null(s.Undo("WaterHeight"));
        Assert.Equal(PatchFrom.Change, Row(s, "WaterHeight").Patch.From);
        Assert.Equal("WaterMod.esp", Row(s, "WaterHeight").Patch.Plugin);
    }

    [Fact]
    public void ATakeTheCoreRefusesChangesNothing()
    {
        var s = Open();
        var said = s.Take("WaterHeight", "Nobody.esp");
        Assert.NotNull(said);
        Assert.Contains("Nobody.esp", said);
        Assert.Empty(s.Takes);
        Assert.Equal(PatchFrom.Change, Row(s, "WaterHeight").Patch.From);
    }

    /// <summary>Review must-fix 3: an earlier choice naming a plugin that left the load order is no dead end: the record
    /// opens without it, keeps the choices the core still accepts, and says in one sentence which was dropped and why.</summary>
    [Fact]
    public void AnEarlierChoiceTheCoreNoLongerAcceptsIsDroppedOnOpeningAndSaid()
    {
        MakeCityModLighting();
        Open();   // builds the resolver over the four plugins
        var s = new RecordConflictState(new CoreParentRecordSource(_resolver!, _cell, PathOf(Patch)),
            new[] { new ParentTake(_cell, "Lighting.AmbientColor", "Gone.esp"), new ParentTake(_cell, "WaterHeight", "Skyrim.esm") });
        Assert.Equal(new[] { new ParentTake(_cell, "WaterHeight", "Skyrim.esm") }, s.Takes);
        Assert.NotNull(s.Dropped);
        Assert.Contains("Gone.esp", s.Dropped); Assert.Contains("Ambient Color", s.Dropped); Assert.Contains("dropped", s.Dropped);
        Assert.DoesNotContain("\n", s.Dropped);
        Assert.Equal(1, s.OpenConflicts);   // the conflict it settled is open again, to choose
        Assert.Equal(PatchFrom.Chosen, Row(s, "WaterHeight").Patch.From);
        Assert.Null(Open().Dropped);        // nothing dropped where nothing was stale
    }

    /// <summary>Review must-fix 5: a record of a patch already written (or in a read-only scene) is read only: no click takes
    /// a value, one sentence says how to change it, and the footer never says the patch can be written with these values.</summary>
    [Fact]
    public void AWrittenPatchsRecordTakesNoChoiceAndSaysHowToChangeIt()
    {
        OpenHeld();   // the patch file holds the cell
        var s = new RecordConflictState(new CoreParentRecordSource(_resolver!, _cell, PathOf(Patch)), null, RecordConflictState.WrittenWhy);
        Assert.Equal(RecordConflictState.WrittenWhy, s.Take("WaterHeight", "Skyrim.esm"));
        Assert.Equal(RecordConflictState.WrittenWhy, s.Undo("WaterHeight"));
        Assert.Empty(s.Takes);
        Assert.Equal(PatchFrom.Change, Row(s, "WaterHeight").Patch.From);
        Assert.DoesNotContain("can be written", s.OpenSentence);
        Assert.Contains("take the patch back", s.OpenSentence);
    }

    /// <summary>Item 13 (the owner's batch setting): "Make WaterMod.esp the winner for all properties" takes its value on every
    /// row, hidden ones included, one take per element; undo all takes them back. "This property" is the click's take.</summary>
    [Fact]
    public void MakingAPluginTheWinnerForAllPropertiesTakesEveryRowAndUndoesInOne()
    {
        var s = Open();
        var said = s.TakeAll("WaterMod.esp");
        int rows = s.Rows.Count(r => r.Cells.Any(c => c.Plugin == "WaterMod.esp" && c.Value is not null));
        Assert.Equal(rows, s.Takes.Count);
        Assert.All(s.Takes, t => Assert.Equal(("WaterMod.esp", _cell), (t.Plugin, t.Record)));
        Assert.Equal(s.Takes.Count, s.Takes.Select(t => t.Property).Distinct().Count());
        Assert.Contains(s.Takes, t => t.Property == "Lighting.FogFar");   // a row "Rows that differ" hides
        Assert.Contains($"for {rows} of {rows} properties", said);
        // Lux's ambient change is overruled by WaterMod's (vanilla) value: the patch takes it, as the modder's choice
        var ambient = Row(s, "Lighting.AmbientColor");
        Assert.Equal((PatchFrom.Chosen, "WaterMod.esp"), (ambient.Patch.From, ambient.Patch.Plugin));
        Assert.Null(s.UndoAll());
        Assert.Empty(s.Takes);
        Assert.Equal("Lux.esp", Row(s, "Lighting.AmbientColor").Patch.Plugin);
        // this property: the same take a click makes
        Assert.Null(s.Take("WaterHeight", "Skyrim.esm"));
        Assert.Equal(new[] { new ParentTake(_cell, "WaterHeight", "Skyrim.esm") }, s.Takes);
    }

    /// <summary>Item 13: a row the core refuses for that plugin (its value cannot be written) is left as it was inside the
    /// batch, and the one sentence names it with the reason.</summary>
    [Fact]
    public void ARowTheCoreRefusesInABatchIsLeftAndNamed()
    {
        var s = new RecordConflictState(new CannotWriteSource(_cell));
        var said = s.TakeAll("Skyrim.esm");
        Assert.Equal(new[] { new ParentTake(_cell, "WaterHeight", "Skyrim.esm") }, s.Takes);
        Assert.Equal("Lux.esp", Row(s, "Lighting.FogNear").Patch.Plugin);   // left as it was
        Assert.Contains("1 of 2 properties", said);
        Assert.Contains("not taken: Fog Near", said);
        Assert.Contains("has no Lighting", said);
        Assert.DoesNotContain("\n", said);
        // read only: nothing is taken
        var ro = new RecordConflictState(new CannotWriteSource(_cell), null, RecordConflictState.WrittenWhy);
        Assert.Equal(RecordConflictState.WrittenWhy, ro.TakeAll("Skyrim.esm"));
        Assert.Empty(ro.Takes);
    }

    [Fact]
    public void RowNamesReadAsSseEditGroupsAndWords()
    {
        Assert.Equal("Ambient Color", RecordConflictNames.Name("Lighting.AmbientColor"));
        Assert.Equal("Water Height", RecordConflictNames.Name("WaterHeight"));
        Assert.Equal("Flags › Quad 1", RecordConflictNames.Name("Grid.Flags.Quad1"));
        Assert.Equal("Flags › bit 4 (no name in the editor)", RecordConflictNames.Name("Grid.Flags.0x00000010"));   // never a bare hex id
        var v = new Dictionary<string, ParentValue>();
        Assert.Equal("XCLL - Lighting", RecordConflictNames.Group(new ParentRow("Lighting.FogNear", "Lighting", "XCLL", "FogNear", v, Array.Empty<string>(), null, "unchanged", null)));
        Assert.Equal("Flags", RecordConflictNames.Group(new ParentRow("Flags.HasWater", "Flags", null, "HasWater", v, Array.Empty<string>(), null, "unchanged", null)));
    }

    [Fact]
    public void AHeldParentShowsThePatchsOwnEarlierDecision()
    {
        var s = OpenHeld();
        var fogFar = Row(s, "Lighting.FogFar");
        Assert.Equal(PatchFrom.Own, fogFar.Patch.From);
        Assert.Equal("5000", fogFar.Patch.Value!.Text);
        Assert.Empty(s.Takes);   // an earlier decision is not a take made now
        Assert.Contains(s.Shown, r => r.Property == "Lighting.FogFar");
        Assert.Equal(PatchFrom.Change, Row(s, "WaterHeight").Patch.From);
        Assert.Equal("WaterMod.esp", Row(s, "WaterHeight").Patch.Plugin);
        Assert.Equal(0, s.OpenConflicts);
    }

    [Fact]
    public void AnUnreadableLocalizedNameIsOpenUntilChosen()
    {
        MakeNamesUnreadable();
        var s = Open();
        var name = Row(s, "Name");
        Assert.True(name.Undecided);
        Assert.Equal(PatchFrom.Open, name.Patch.From);
        Assert.Contains("string files", name.Why);
        Assert.True(s.OpenConflicts >= 1);
        // Lux's text itself cannot be read, so the core says it cannot be written: refused before it is taken
        Assert.Contains("could not be read", s.Take("Name", "Lux.esp"));
        Assert.Empty(s.Takes);
        // the copy the patch is built on (WaterMod.esp's, no name) can be
        Assert.Null(s.Take("Name", "WaterMod.esp"));
        Assert.Equal(PatchFrom.Chosen, Row(s, "Name").Patch.From);
        Assert.False(Row(s, "Name").Undecided);
    }

    [Fact]
    public void AValueTheCoreCannotWriteSaysSoAndIsNotOffered()
    {
        var s = new RecordConflictState(new CannotWriteSource(_cell));
        var fog = Row(s, "Lighting.FogNear");
        Assert.Contains("has no Lighting", fog.CannotWrite);
        Assert.Equal(1, s.CannotWriteRows);
        Assert.Contains("cannot be written", s.OpenSentence);
        Assert.Contains(s.Shown, r => r.Property == "Lighting.FogNear");
        // taking Skyrim.esm's value would fail too: refused before it is taken, with the core's sentence
        Assert.NotNull(s.WouldFail("Lighting.FogNear", "Skyrim.esm"));
        Assert.Contains("Skyrim.esm", s.Take("Lighting.FogNear", "Skyrim.esm"));
        Assert.Empty(s.Takes);
        // the base's own value can be written
        Assert.Null(s.WouldFail("Lighting.FogNear", "WaterMod.esp"));
        Assert.Null(s.Take("Lighting.FogNear", "WaterMod.esp"));
        Assert.Equal(0, s.CannotWriteRows);
    }

    /// <summary>The four first-look pictures for the owner: (a) disjoint changes forwarded, (b) the conflict unchosen,
    /// (c) the conflict chosen, (d) a manual take back to the defining plugin's value. Drawn when WB_RECORD_VIEW_SHOTS is set.</summary>
    [Fact, Trait("tier", "render")]
    public void TheViewDrawsTheWorkedExample()
    {
        var shots = Environment.GetEnvironmentVariable("WB_RECORD_VIEW_SHOTS");
        var a = Open();
        Draw(a, shots, "a-disjoint-changes-forwarded-no-conflict.png");
        MakeCityModLighting();
        var b = Open();
        Draw(b, shots, "b-conflict-unchosen.png");
        Assert.Null(b.Take("Lighting.AmbientColor", "Lux.esp"));
        Draw(b, shots, "c-conflict-chosen-lux.png");
        var d = Open();
        Assert.Null(d.Take("Lighting.AmbientColor", "Lux.esp"));
        Assert.Null(d.Take("WaterHeight", "Skyrim.esm"));
        Draw(d, shots, "d-manual-take-water-back-to-skyrim.png");
        _session?.Dispose(); _resolver?.Dispose(); _session = null; _resolver = null;
        Save(Variant("CityMod", _ => { }), Master);   // back to the worked example: CityMod an unaware copy again
        Draw(OpenHeld(), shots, "e-held-parent-earlier-decision.png");
        Draw(new RecordConflictState(new CannotWriteSource(_cell)), shots, "f-cannot-write-row-constructed-plan.png");
    }

    /// <summary>Re-review must-fix 4: every menu entry is readable on the dark theme. The theme styled ContextMenu only, so a
    /// submenu ("Make PLUGIN the winner for" with "this property" and "all properties" under it) drew its entries' light text
    /// on the default template's light popup. With the theme's MenuItem style the submenu's popup is dark under light text.</summary>
    [Fact]
    public void ASubmenusEntriesAreLightOnADarkPopup()
    {
        double popupBack = -1, entryText = -1; string? missing = null;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var menu = new ContextMenu();
            menu.Resources.MergedDictionaries.Add(Theme.Copy());
            var head = new MenuItem { Header = "Make Lux.esp the winner for" };
            var one = new MenuItem { Header = "this property" };
            head.Items.Add(one); head.Items.Add(new MenuItem { Header = "all properties" });
            menu.Items.Add(head);
            menu.Measure(new Size(400, 400)); menu.Arrange(new Rect(0, 0, 400, 400)); menu.UpdateLayout();
            if (head.Template?.FindName("PART_Popup", head) is not System.Windows.Controls.Primitives.Popup { Child: { } child }) { missing = "the submenu has no popup"; return; }
            // the first Border of the popup's content is what the entries are drawn on
            Border? Find(object o) => o is Border b && b.Background is SolidColorBrush ? b
                : o is DependencyObject d ? LogicalTreeHelper.GetChildren(d).Cast<object>().Select(Find).FirstOrDefault(x => x is not null) : null;
            if (Find(child) is not { Background: SolidColorBrush back }) { missing = "the submenu's popup has no background"; return; }
            static double L(System.Windows.Media.Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255;
            popupBack = L(back.Color);
            entryText = L(((SolidColorBrush)one.Foreground).Color);
            // an entry paints its own dark ground, so the default ContextMenu template's light icon gutter never shows under it
            if (head.Background is not SolidColorBrush { Color.A: 255 } ground || L(ground.Color) > 0.25) missing = "a menu entry does not paint a dark ground of its own";
        });
        Assert.Null(missing);
        Assert.True(popupBack < 0.25, $"the submenu's popup is light (luminance {popupBack:0.00}), under entries of luminance {entryText:0.00}");
        Assert.True(entryText > 0.7, $"the submenu's entries are dark (luminance {entryText:0.00})");
    }

    /// <summary>The coordinator's follow-up to the Cell borders capture (2026-12-01): the default ContextMenu template drew its
    /// light icon gutter (#F1F1F1, from 1 px inside the scroll area) under the entries, which start 1 px further in, so a
    /// light 1 px line showed just inside the menu's left border. Inside the border, left of the entries' words, no pixel is
    /// brighter than the menu's dark ground; and the menu keeps the default template's size and the place of its entries
    /// (measured on the default template: 161x54, the first entry at (4, 3)).</summary>
    [Fact]
    public void AMenuDrawsNoLightLineInsideItsBorder()
    {
        string? found = null; int w = 0, h = 0; System.Windows.Point at = default;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var menu = new ContextMenu();
            menu.Resources.MergedDictionaries.Add(Theme.Copy());
            var first = new MenuItem { Header = "Draw through objects", IsCheckable = true };
            menu.Items.Add(first); menu.Items.Add(new MenuItem { Header = "Show fence", IsCheckable = true });
            menu.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var size = menu.DesiredSize;
            menu.Arrange(new Rect(size)); menu.UpdateLayout();
            w = (int)Math.Ceiling(size.Width); h = (int)Math.Ceiling(size.Height);
            var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(menu);
            var px = new byte[w * h * 4]; bmp.CopyPixels(px, w * 4, 0);
            static double L(byte b, byte g, byte r) => (0.2126 * r + 0.7152 * g + 0.0722 * b) / 255;
            at = first.TranslatePoint(new System.Windows.Point(0, 0), menu);
            // the strip from just inside the border to the middle of the entries' check column, inside the border top to bottom
            double ground = L(0x26, 0x25, 0x25), worst = 0; int wx = -1;
            for (int y = 1; y < h - 1; y++)
                for (int x = 1; x < (int)at.X + 12; x++)
                {
                    int i = (y * w + x) * 4;
                    double l = L(px[i], px[i + 1], px[i + 2]);
                    if (l > worst) { worst = l; wx = x; }
                }
            if (worst > ground + 0.05) found = $"a pixel column {wx} px inside the menu is light (luminance {worst:0.00} on a ground of {ground:0.00})";
        });
        Assert.True(found is null, found);
        Assert.Equal((161, 54), (w, h));
        Assert.Equal(new System.Windows.Point(4, 3), at);
    }

    /// <summary>View round 3's review, theme detail: a disabled submenu entry dims its arrow with its text.</summary>
    [Fact]
    public void ADisabledSubmenusArrowDimsWithItsText()
    {
        double arrow = -1, text = -1; string? missing = null;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var menu = new ContextMenu();
            menu.Resources.MergedDictionaries.Add(Theme.Copy());
            var head = new MenuItem { Header = "Make Lux.esp the winner for", IsEnabled = false };
            head.Items.Add(new MenuItem { Header = "this property" });
            menu.Items.Add(head);
            menu.Measure(new Size(400, 400)); menu.Arrange(new Rect(0, 0, 400, 400)); menu.UpdateLayout();
            if (head.Template?.FindName("Arrow", head) is not System.Windows.Shapes.Path { Fill: SolidColorBrush fill }) { missing = "the submenu entry has no arrow"; return; }
            static double L(System.Windows.Media.Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255;
            arrow = L(fill.Color);
            text = L(((SolidColorBrush)head.Foreground).Color);
        });
        Assert.Null(missing);
        Assert.True(Math.Abs(arrow - text) < 0.05, $"a disabled entry's arrow (luminance {arrow:0.00}) is not dimmed with its text ({text:0.00})");
    }

    internal static void Draw(RecordConflictState state, string? folder, string file)
    {
        Exception? failed = null; int lit = 0;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            try
            {
                var view = new RecordConflictView(state);
                const double W = 1180;
                var host = new Border { Width = W, Background = Theme.Brush(Theme.Back), Child = view.Root };
                host.Resources.MergedDictionaries.Add(Theme.Copy());   // the app's own styles, as the window draws them
                System.Windows.Documents.TextElement.SetForeground(host, Theme.Brush(Theme.Text));
                host.Measure(new Size(W, double.PositiveInfinity));
                double h = Math.Max(host.DesiredSize.Height, 200);
                host.Height = h;
                host.Measure(new Size(W, h)); host.Arrange(new Rect(0, 0, W, h)); host.UpdateLayout();
                const double scale = 1.25;
                var bmp = new RenderTargetBitmap((int)Math.Ceiling(W * scale), (int)Math.Ceiling(h * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
                bmp.Render(host);
                var px = new byte[bmp.PixelWidth * bmp.PixelHeight * 4]; bmp.CopyPixels(px, bmp.PixelWidth * 4, 0);
                for (int i = 0; i < px.Length; i += 4) if (px[i] > 160 && px[i + 1] > 160 && px[i + 2] > 160) lit++;   // light pixels: text on the dark theme
                if (folder is { Length: > 0 })
                {
                    Directory.CreateDirectory(folder);
                    var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
                    using var fs = File.Create(Path.Combine(folder, file)); enc.Save(fs);
                }
                host.Child = null;
                view.Detach();
            }
            catch (Exception ex) { failed = ex; }
        });
        Assert.True(failed is null, "the record view did not draw: " + failed);
        Assert.True(lit > 2000, $"the record view drew {lit} light pixels; its text is not on it");
    }

    public void Dispose()
    {
        _session?.Dispose(); _resolver?.Dispose();
        try { Directory.Delete(_root, true); } catch { /* fixture cleanup */ }
    }
}
