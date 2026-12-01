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
        _session = _resolver.OpenSession();
        return new RecordConflictState(new CoreParentRecordSource(_resolver.Capture(), _session, _cell, Patch));
    }

    static RecordRow Row(RecordConflictState s, string property) => Assert.Single(s.Rows, r => r.Property == property);
    static RecordCell CellOf(RecordRow r, string plugin) => Assert.Single(r.Cells, c => c.Plugin == plugin);

    [Fact]
    public void DisjointChangesAreAllForwardedAndNothingIsOpen()
    {
        var s = Open();
        Assert.Equal(new[] { "Skyrim.esm", "Lux.esp", "CityMod.esp", "WaterMod.esp" }, s.Plugins);
        Assert.Equal(0, s.OpenConflicts);
        Assert.Null(s.Grid.MadeFrom["Skyrim.esm"]);
        Assert.Equal("Skyrim.esm", s.Grid.MadeFrom["CityMod.esp"]);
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

    [Fact]
    public void RowNamesReadAsSseEditGroupsAndWords()
    {
        Assert.Equal(("XCLL - Lighting", "Ambient Color"), RecordConflictNames.Of("Lighting.AmbientColor"));
        Assert.Equal(("DATA - Flags", "Has Water"), RecordConflictNames.Of("Flags.HasWater"));
        Assert.Equal(("XCLW - Water Height", "Water Height"), RecordConflictNames.Of("WaterHeight"));
        Assert.Equal(("XCLC - Grid", "Flags › Quad 1"), RecordConflictNames.Of("Grid.Flags.Quad1"));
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
    }

    static void Draw(RecordConflictState state, string? folder, string file)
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
