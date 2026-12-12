using Mutagen.Bethesda.Plugins;
using SkyWright.Core;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Item 14 of view round 3 (the coordinator's ruling of 2026-11-30, for the owner's review): the record conflict
/// view over the core's held-back water height, on the measured shape (WaterMod raises the exterior cell, Unaware restores
/// it and wins). The row's state is read from the core's data (ParentRow.Why "held back", HeldBack, Warning), never from
/// the element's name.</summary>
public sealed partial class DeltaParentTests
{
    RecordConflictState WaterView()
    {
        MakeExterior(new Dictionary<string, float?> { ["DeltaMaster"] = DefaultWrap, ["WaterMod"] = Raised });
        var resolver = LoadOrderResolver.Build(WaterOrder.Select(PluginPath).ToList());
        return new RecordConflictState(new CoreParentRecordSource(resolver, _cell, Path.Combine(Output, "(new patch)", "DeltaPatch.esp")));
    }

    /// <summary>The view over the exterior cell on <paramref name="order"/>, Fix.esp made from WaterMod.esp (it masters it) and
    /// Other.esp from the master alone, each with its level in <paramref name="levels"/>.</summary>
    RecordConflictState WaterView(IReadOnlyDictionary<string, float?> levels, params string[] order)
    {
        Save(Variant("Fix", _ => { }), Master, ModKey.FromNameAndExtension("WaterMod.esp"));
        Save(Variant("Other", _ => { }), Master);
        MakeExterior(levels);
        var resolver = LoadOrderResolver.Build(order.Select(PluginPath).ToList());
        return new RecordConflictState(new CoreParentRecordSource(resolver, _cell, Path.Combine(Output, "(new patch)", "DeltaPatch.esp")));
    }

    static RecordRow Water(RecordConflictState s) => s.Rows.Single(r => r.Property == "WaterHeight");

    /// <summary>Every text the drawn view holds, in its logical tree.</summary>
    static List<string> Texts(RecordConflictState s)
    {
        var said = new List<string>();
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var view = new RecordConflictView(s);
            void Walk(object o)
            {
                if (o is System.Windows.Controls.TextBlock t) said.Add(t.Text);
                if (o is System.Windows.DependencyObject d) foreach (var c in System.Windows.LogicalTreeHelper.GetChildren(d)) Walk(c);
            }
            Walk(view.Root);
            view.Detach();
        });
        return said;
    }

    /// <summary>The final held-back contract (core 4dc9071a): a change the winner replaced while mastering its plugin was
    /// replaced on purpose. The lab's Whiterun shape (the unofficial patch masters HearthFires, overrides its level and wins):
    /// an ordinary change row, never held back, though WaterMod's change is still not taken.</summary>
    [Fact]
    public void AChangeTheWinnerReplacedOnPurposeIsAnOrdinaryRowInTheView()
    {
        var s = WaterView(new Dictionary<string, float?> { ["DeltaMaster"] = DefaultWrap, ["WaterMod"] = Raised, ["Fix"] = -13900 },
                          "DeltaMaster.esm", "WaterMod.esp", "Fix.esp");
        var w = Water(s);
        Assert.Equal((PatchFrom.Change, "Fix.esp"), (w.Patch.From, w.Patch.Plugin));
        Assert.Null(w.HeldBack); Assert.Null(w.Why); Assert.False(w.Conflict);
        Assert.True(w.Cells.Single(c => c.Plugin == "WaterMod.esp").NotTaken);   // overruled, not held back
        var texts = Texts(s);
        Assert.Single(texts, t => t == RecordConflictView.HeldBackTag);   // the legend's only: no row is tagged
        Assert.DoesNotContain(texts, t => t.Contains("step in the water"));
        Assert.Contains("Fix.esp's change", texts);
        // "all properties" of WaterMod: the core warns about that take (the neighbours keep their level), so it is left as
        // the game shows it and named, like a held-back row
        var said = s.TakeAll("WaterMod.esp");
        Assert.DoesNotContain(s.Takes, t => t.Property == "WaterHeight");
        Assert.Equal((PatchFrom.Change, "Fix.esp"), (Water(s).Patch.From, Water(s).Patch.Plugin));
        Assert.Contains("Kept the water height at the pre-patch value. To change it, choose the value on its row.", said);
    }

    /// <summary>The final contract, mixed: Other's change is live, WaterMod's was replaced by Fix knowing it. The row is held
    /// back naming Other and Fix (the core's live subset), never WaterMod, in the plural.</summary>
    [Fact]
    public void AHeldBackRowNamesOnlyTheLiveChangesInThePlural()
    {
        var s = WaterView(new Dictionary<string, float?> { ["DeltaMaster"] = DefaultWrap, ["WaterMod"] = Raised, ["Fix"] = -13900, ["Other"] = -13000 },
                          "DeltaMaster.esm", "WaterMod.esp", "Other.esp", "Fix.esp", "Unaware.esp");
        var w = Water(s);
        Assert.Equal((PatchFrom.HeldBack, "Unaware.esp"), (w.Patch.From, w.Patch.Plugin));
        Assert.StartsWith("Other.esp and Fix.esp changed the water height of this cell;", w.HeldBack);
        Assert.Contains("take one of those plugins' values for it", w.HeldBack);
        Assert.DoesNotContain("WaterMod.esp", w.HeldBack);
        Assert.Contains(Texts(s), t => t.StartsWith("Other.esp and Fix.esp changed the water height"));
    }

    /// <summary>The final contract when the plugin the game uses today changed nothing: Fix (mastering WaterMod) restored the
    /// master's level, Unaware (made from the master alone) holds it and wins. Not held back: the patch keeps Unaware's copy,
    /// and the view does not call that copy Unaware's change.</summary>
    [Fact]
    public void ARowNotHeldBackWhoseCopyIsNoChangeIsNotCalledAChange()
    {
        var s = WaterView(new Dictionary<string, float?> { ["DeltaMaster"] = DefaultWrap, ["WaterMod"] = Raised, ["Fix"] = DefaultWrap },
                          "DeltaMaster.esm", "WaterMod.esp", "Fix.esp", "Unaware.esp");
        var w = Water(s);
        Assert.Null(w.HeldBack);
        Assert.Equal((PatchFrom.Change, "Unaware.esp"), (w.Patch.From, w.Patch.Plugin));   // the core's result: the copy the game uses
        Assert.False(w.Cells.Single(c => c.Plugin == "Unaware.esp").OwnChange);
        var texts = Texts(s);
        Assert.DoesNotContain("Unaware.esp's change", texts);
        Assert.Single(texts, t => t == RecordConflictView.HeldBackTag);   // the legend's only: no row is tagged
        Assert.Contains("Keeps the value from Unaware.esp", texts);
    }

    [Fact]
    public void AHeldBackRowIsItsOwnStateNotAConflictAndDoesNotCount()
    {
        var s = WaterView();
        var w = Water(s);
        Assert.Equal((PatchFrom.HeldBack, "Unaware.esp"), (w.Patch.From, w.Patch.Plugin));   // the copy the game uses today
        Assert.Equal("the worldspace's default", w.Patch.Value!.Text);
        Assert.False(w.Conflict); Assert.False(w.Undecided); Assert.Null(w.CannotWrite); Assert.Null(w.Why);
        Assert.StartsWith("WaterMod.esp changed the water height of this cell;", w.HeldBack);   // the core's sentence, shown under the row
        Assert.True(w.Cells.Single(c => c.Plugin == "WaterMod.esp").NotTaken);
        Assert.Contains(s.Shown, r => r.Property == "WaterHeight");   // under "Rows that differ"
        Assert.Equal(0, s.OpenValues);                                 // the count beside Write patch and the badge: nothing to choose
        Assert.Equal(0, s.OpenConflicts);
        Assert.Contains("No unresolved values in this record.", s.OpenSentence);
    }

    [Fact]
    public void AHeldBackRowCanBeTakenWithTheCoresWarningAndUndoneBackToHeldBack()
    {
        var s = WaterView();
        Assert.Null(s.Take("WaterHeight", "WaterMod.esp"));
        var w = Water(s);
        Assert.Equal((PatchFrom.Chosen, "WaterMod.esp"), (w.Patch.From, w.Patch.Plugin));
        Assert.Null(w.HeldBack);
        Assert.Contains("carried into this cell only", w.Warning);   // the core's warning, shown under the row
        Assert.Equal(0, s.OpenValues);
        Assert.Null(s.Undo("WaterHeight"));
        Assert.Equal(PatchFrom.HeldBack, Water(s).Patch.From);
        Assert.Null(Water(s).Warning);
    }

    /// <summary>The held-back row drawn with the app's theme, and the same row taken with the core's warning: two PNGs when
    /// WB_RECORD_VIEW_SHOTS names a folder (as the worked example's pictures).</summary>
    [Fact, Trait("tier", "render")]
    public void TheViewDrawsAHeldBackRowAndItsTake()
    {
        var shots = Environment.GetEnvironmentVariable("WB_RECORD_VIEW_SHOTS");
        var s = WaterView();
        RecordConflictViewTests.Draw(s, shots, "g-held-back-water-height.png");
        Assert.Null(s.Take("WaterHeight", "WaterMod.esp"));
        RecordConflictViewTests.Draw(s, shots, "h-held-back-water-height-taken.png");
    }

    /// <summary>The patch column's words that run past their cell when the view is <paramref name="width"/> wide, each as
    /// "words (ends at X, the cell is Y wide)"; and every text of the patch column.</summary>
    static (List<string> Cut, List<string> Words) PatchColumnAt(RecordConflictState s, double width)
    {
        var cut = new List<string>(); var words = new List<string>();
        ShellCollection.Ui.Value.Invoke(() =>
        {
            static IEnumerable<System.Windows.DependencyObject> All(System.Windows.DependencyObject d)
            {
                yield return d;
                for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(d); i++)
                    foreach (var c in All(System.Windows.Media.VisualTreeHelper.GetChild(d, i))) yield return c;
            }
            var view = new RecordConflictView(s);
            var host = new System.Windows.Controls.Border { Width = width, Height = 1400, Child = view.Root };
            host.Resources.MergedDictionaries.Add(Theme.Copy());   // the app's own styles, as the window draws them
            host.Measure(new System.Windows.Size(width, 1400)); host.Arrange(new System.Windows.Rect(0, 0, width, 1400)); host.UpdateLayout();
            int patchCol = s.Plugins.Count + 1;
            var grid = All(host).OfType<System.Windows.Controls.Grid>().First(g => g.ColumnDefinitions.Count == patchCol + 1);
            var scroll = All(host).OfType<System.Windows.Controls.ScrollViewer>().Single(v => ReferenceEquals(v.Content, grid));
            if (grid.MinWidth > width)
            {
                Assert.True(scroll.ScrollableWidth > 0);
                scroll.ScrollToRightEnd();
                host.UpdateLayout();
                Assert.True(scroll.HorizontalOffset > 0);
                Assert.InRange(grid.TranslatePoint(new System.Windows.Point(grid.ActualWidth, 0), scroll).X, 0, scroll.ActualWidth + 1);
            }
            foreach (var cell in grid.Children.OfType<System.Windows.FrameworkElement>()
                                     .Where(e => System.Windows.Controls.Grid.GetColumn(e) > 0 && System.Windows.Controls.Grid.GetColumnSpan(e) == 1))
                foreach (var t in All(cell).OfType<System.Windows.Controls.TextBlock>())
                {
                    if (System.Windows.Controls.Grid.GetColumn(cell) == patchCol) words.Add(t.Text);
                    double right = t.TranslatePoint(new System.Windows.Point(t.ActualWidth, 0), cell).X;
                    if (right > cell.ActualWidth + 0.5) cut.Add($"{t.Text} (ends at {right:0}, the cell is {cell.ActualWidth:0} wide)");
                }
            host.Child = null;
            view.Detach();
        });
        return (cut, words);
    }

    /// <summary>The patch column's words are read whole: with several plugin columns the column is narrow, and its words
    /// (the held-back sentence, the kept copy's, a choice with its Undo, the value) wrap inside the cell instead of running
    /// past it (lane 4's live capture cut "held back, as the game shows it: SWWH-Un…" at the window's edge).</summary>
    [Fact]
    public void ThePatchColumnsWordsWrapInsideTheirCellWhenTheColumnIsNarrow()
    {
        var held = WaterView();                                               // three plugins, the view 900 wide
        var (cut, words) = PatchColumnAt(held, 900);
        Assert.Contains("Held back. Keeps the value from Unaware.esp", words);
        Assert.Contains("the worldspace's default", words);
        Assert.Empty(cut);
        Assert.Null(held.Take("WaterHeight", "WaterMod.esp"));                // a choice, with its Undo beside the words
        (cut, words) = PatchColumnAt(held, 900);
        Assert.Contains("► your choice: WaterMod.esp", words);
        Assert.Empty(cut);
    }

    [Fact]
    public void ThePatchColumnsWordsWrapWithFivePluginColumns()
    {
        var plural = WaterView(new Dictionary<string, float?> { ["DeltaMaster"] = DefaultWrap, ["WaterMod"] = Raised, ["Fix"] = -13900, ["Other"] = -13000 },
                               "DeltaMaster.esm", "WaterMod.esp", "Other.esp", "Fix.esp", "Unaware.esp");
        var (cut, words) = PatchColumnAt(plural, 780);
        Assert.Contains("Held back. Keeps the value from Unaware.esp", words);
        Assert.Empty(cut);
    }

    [Fact]
    public void AllPropertiesLeavesAHeldBackRowAsTheGameShowsItAndSaysSo()
    {
        var s = WaterView();
        var said = s.TakeAll("WaterMod.esp");
        Assert.Equal(PatchFrom.HeldBack, Water(s).Patch.From);
        Assert.DoesNotContain(s.Takes, t => t.Property == "WaterHeight");
        Assert.NotEmpty(s.Takes);   // the other rows were taken
        Assert.Contains("Kept the water height at the pre-patch value. To change it, choose the value on its row.", said);
        int holding = s.Rows.Count(r => r.Cells.Any(c => c.Plugin == "WaterMod.esp" && c.Value is not null));
        Assert.Contains($"for {holding - 1} of {holding} properties", said);
        Assert.DoesNotContain("\n", said);
    }
}
