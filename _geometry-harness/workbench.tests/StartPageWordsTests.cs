using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>The owner's rulings on the Start page's words (decisions rows 183 and 185): the channel is headed "Conflict
/// Detection Workflow", and the word "probe" is nowhere a modder can see it: the page's text, its tooltips, its buttons,
/// the sentences the launcher puts on the page. Internal names, logs and state-tool keys keep their words.</summary>
[Collection("Shell"), Trait("tier", "render")]
public sealed class StartPageWordsTests
{
    /// <summary>Every string the page shows or announces: text, tooltips, button and header contents, accessible names;
    /// collapsed parts included (Details, Advanced), read from the logical tree.</summary>
    internal static List<string> Words(DependencyObject root)
    {
        var said = new List<string>();
        void Add(object? o) { if (o is string s && s.Length > 0) said.Add(s); else if (o is DependencyObject d) Walk(d); }
        void Walk(DependencyObject node)
        {
            switch (node)
            {
                case TextBlock t: said.Add(t.Text); break;
                case Run r: said.Add(r.Text); break;
                case TextBox: return;                                 // the folders the modder typed are not the page's words
            }
            if (node is FrameworkElement fe) { Add(fe.ToolTip); Add(AutomationProperties.GetName(fe)); }
            if (node is FrameworkContentElement fce) { Add(fce.ToolTip); }
            if (node is ContentControl { Content: string c }) said.Add(c);
            if (node is HeaderedContentControl { Header: string h }) said.Add(h);
            foreach (var child in LogicalTreeHelper.GetChildren(node))
                if (child is DependencyObject d) Walk(d); else if (child is string s) said.Add(s);
        }
        Walk(root);
        return said;
    }

    internal static string Instance(string name)
    {
        var inst = Path.Combine(Path.GetTempPath(), "hc-wb-" + name + "-" + Guid.NewGuid().ToString("N"));
        foreach (var d in new[] { "profiles/P", "mods/TopMod", "mods/OnMod", "mods/OffMod", "overwrite", "Data" }) Directory.CreateDirectory(Path.Combine(inst, d));
        File.WriteAllText(Path.Combine(inst, "ModOrganizer.ini"), "[General]" + Environment.NewLine + "selected_profile=@ByteArray(P)" + Environment.NewLine);
        File.WriteAllLines(Path.Combine(inst, "profiles", "P", "modlist.txt"), new[] { "+TopMod", "+Stuff_separator", "+OnMod", "-OffMod", "*DLC: Dawnguard" });
        return inst;
    }

    [Fact]
    public void TheChannelIsHeadedConflictDetectionWorkflowAndThePageNeverSaysProbe()
    {
        var inst = Instance("words");
        Exception? failed = null; List<string>? words = null;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            try
            {
                var l = Shell.Launcher;
                l.SettingsPath = Path.Combine(inst, "settings.json");
                l.OpenProfileAsync("free", inst, "P", inst).GetAwaiter().GetResult();
                l.SelectMods(new[] { "OnMod" }, "set");
                l.SetOutput(inst + "-out");
                var ui = (FrameworkElement)LauncherView.Build();
                LauncherView.Fill();
                words = Words(ui);
            }
            catch (Exception ex) { failed = ex; }
        });
        Assert.True(failed is null, "the Start tab did not build: " + failed);
        Assert.Contains("Conflict Detection Workflow", words!);
        // each check's tube is named by its title and says what it looks for in its tooltip
        Assert.Contains("Overlapping objects", words!);
        Assert.Contains(ProbeNames.Says("geometry.object-overlap"), words!);
        string? tip = null, bypassTip = null;
        ShellCollection.Ui.Value.Invoke(() => { tip = PipelineView.TipOf("geometry.route-cut"); bypassTip = PipelineView.TipOf("geometry.bos-overlay"); });
        Assert.Equal(ProbeNames.Says("geometry.route-cut"), tip);
        Assert.Equal(ProbeNames.Says("geometry.bos-overlay"), bypassTip);
        var probe = words!.Where(w => w.Contains("probe", StringComparison.OrdinalIgnoreCase)).Distinct().ToList();
        Assert.True(probe.Count == 0, "the page says probe: " + string.Join(" | ", probe));
    }

    static IEnumerable<DependencyObject> Logical(DependencyObject root)
    {
        yield return root;
        foreach (var c in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var d in Logical(c)) yield return d;
    }

    /// <summary>The owner's ruling "ok to remove tiles from Advanced", once their four jobs have a home: several mods (the
    /// main button, IncludeSomeTests), one check alone (a tube's right-click "Run only this check"), Continue scan (a button
    /// on the page while there is something to continue), and each check's description (its tube's tooltip) with the checks
    /// that cannot run here listed under Details. Advanced keeps the settings only.</summary>
    [Fact]
    public void AdvancedKeepsTheSettingsOnlyAndEachJobOfTheTilesHasAHomeOnThePage()
    {
        var inst = Instance("tiles");
        Exception? failed = null; List<string>? advanced = null, words = null;
        (string? Header, bool Enabled, object? Tip)[]? route = null, bos = null;
        bool continueInAdvanced = true; List<(string Id, string Title, string Why)>? notHere = null;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            try
            {
                var l = Shell.Launcher;
                l.SettingsPath = Path.Combine(inst, "settings.json");
                l.OpenProfileAsync("free", inst, "P", inst).GetAwaiter().GetResult();
                l.SelectMods(new[] { "OnMod" }, "set");
                l.SetOutput(inst + "-out");
                var ui = (FrameworkElement)LauncherView.Build();
                LauncherView.Fill();
                words = Words(ui);
                var exp = Logical(ui).OfType<Expander>().Single(e => Equals(e.Header, "Advanced"));
                advanced = Words(exp);
                Assert.Empty(Logical(exp).OfType<GroupBox>());
                continueInAdvanced = Logical(exp).Contains(LauncherView.ContinueRun);
                (string?, bool, object?)[] Items(string id)
                {
                    var m = PipelineView.MenuOf(id) ?? throw new InvalidOperationException($"{id}'s tube has no menu");
                    PipelineView.Prepare(m);
                    return m.Items.OfType<MenuItem>().Select(i => (i.Header as string, i.IsEnabled, i.ToolTip)).ToArray();
                }
                route = Items("geometry.route-cut");
                bos = Items("geometry.bos-overlay");
                notHere = l.NotInAScan();
            }
            catch (Exception ex) { failed = ex; }
        });
        Assert.True(failed is null, "the Start tab did not build: " + failed);
        foreach (var gone in new[] { "Run selected", "Run all", "Abort run", "Continue scan", "Checks" }) Assert.DoesNotContain(gone, advanced!);
        Assert.False(continueInAdvanced, "Continue scan is still under Advanced");
        // one check alone: the tube's right-click, refused with its reason where the check cannot run here
        Assert.Equal("Run only this check", route![0].Header);
        Assert.True(route[0].Enabled);
        Assert.Equal("What this check does and how it works", route[1].Header);
        Assert.False(bos![0].Enabled);
        Assert.Contains("_SWAP.ini", bos[0].Tip as string);
        // the checks no scan runs here are listed under Details, each with its reason
        Assert.Contains(notHere!, n => n.Id == "loadability.dangling-references" && n.Title == "References to missing records" && n.Why.Length > 0);
        Assert.Contains(notHere!, n => n.Id == "environment.generated-output-regeneration" && n.Why == "a step done by hand");
        Assert.DoesNotContain(notHere!, n => n.Id == "geometry.route-cut");
        Assert.Contains(words!, w => w.Contains("References to missing records (") && w.StartsWith("Checks that do not run in a scan here:"));
    }

    /// <summary>The tube's tooltip and its right-click menu, drawn offscreen in the window's theme to PNGs under
    /// WB_RENDER_DIR when it is set (a picture for the record: a popup is not in a window capture). The menu is the
    /// tube's own, prepared as it is when it opens; the tooltip shows the tube's own tooltip text. Asserts nothing else.</summary>
    [Fact]
    public void TheTubesTooltipAndRightClickMenuAreDrawnForTheRecord()
    {
        if (Environment.GetEnvironmentVariable("WB_RENDER_DIR") is not { Length: > 0 } dir) return;
        var inst = Instance("popups");
        Exception? failed = null;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            try
            {
                var l = Shell.Launcher;
                l.SettingsPath = Path.Combine(inst, "settings.json");
                l.OpenProfileAsync("free", inst, "P", inst).GetAwaiter().GetResult();
                l.SelectMods(new[] { "OnMod" }, "set");
                LauncherView.Build(); LauncherView.Fill();
                var menu = PipelineView.MenuOf("geometry.route-cut")!;
                PipelineView.Prepare(menu);
                var bos = PipelineView.MenuOf("geometry.bos-overlay")!;
                PipelineView.Prepare(bos);
                void Draw(FrameworkElement e, string name)
                {
                    var host = new Border { Background = Theme.Brush(Theme.Back), Padding = new Thickness(12), Child = e };
                    host.Resources.MergedDictionaries.Add(Theme.Copy());
                    TextElement.SetForeground(host, Theme.Brush(Theme.Text));
                    host.Measure(new Size(520, double.PositiveInfinity)); host.Arrange(new Rect(host.DesiredSize)); host.UpdateLayout();
                    var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(host.ActualWidth), (int)Math.Ceiling(host.ActualHeight), 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                    bmp.Render(host);
                    var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                    Directory.CreateDirectory(dir);
                    using (var fs = File.Create(Path.Combine(dir, name))) enc.Save(fs);
                    host.Child = null;
                }
                Draw(new Border { Background = Theme.Brush("#2D2D30"), BorderBrush = Theme.Brush("#55555C"), BorderThickness = new Thickness(1), Padding = new Thickness(6, 3, 6, 3), MaxWidth = 480, Child = new TextBlock { Text = PipelineView.TipOf("geometry.route-cut"), TextWrapping = TextWrapping.Wrap } }, "tube-tooltip-route-cut.png");   // a ToolTip cannot be drawn outside its popup: its text in the theme's tooltip colours
                // a context menu cannot be put in a host: it is opened for real beside a window off the screen and drawn as it opened
                void Open(ContextMenu m, string name)
                {
                    var w = new Window { Width = 300, Height = 120, Left = -3000, Top = -3000, ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None };
                    w.Resources.MergedDictionaries.Add(Theme.Copy());
                    w.Show();
                    try
                    {
                        m.PlacementTarget = w; m.Placement = System.Windows.Controls.Primitives.PlacementMode.Relative; m.IsOpen = true; m.UpdateLayout();
                        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(m.ActualWidth), (int)Math.Ceiling(m.ActualHeight), 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                        bmp.Render(m);
                        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                        using var fs = File.Create(Path.Combine(dir, name)); enc.Save(fs);
                    }
                    finally { m.IsOpen = false; m.PlacementTarget = null; w.Close(); }
                }
                Open(menu, "tube-menu-route-cut.png");
                Open(bos, "tube-menu-bos-overlay.png");
                var why = new TextBlock { Text = "Run only this check, greyed: " + ((MenuItem)bos.Items[0]).ToolTip, TextWrapping = TextWrapping.Wrap, MaxWidth = 480 };
                Draw(why, "tube-menu-bos-overlay-why.png");
                // Advanced, expanded, as the page draws it (settings only): the page laid out at 640 wide, the section drawn alone
                var page = (FrameworkElement)LauncherView.Build();
                var frame = new Border { Width = 640, Background = Theme.Brush(Theme.Back), Child = page };
                frame.Resources.MergedDictionaries.Add(Theme.Copy());
                TextElement.SetForeground(frame, Theme.Brush(Theme.Text));
                try
                {
                    var exp = Logical(page).OfType<Expander>().Single(e => Equals(e.Header, "Advanced"));
                    exp.IsExpanded = true;
                    frame.Measure(new Size(640, 4000)); frame.Arrange(new Rect(0, 0, 640, 4000)); frame.UpdateLayout();
                    var dv = new System.Windows.Media.DrawingVisual();
                    using (var dc = dv.RenderOpen())
                    {
                        dc.DrawRectangle(Theme.Brush(Theme.Panel), null, new Rect(0, 0, exp.ActualWidth, exp.ActualHeight));
                        dc.DrawRectangle(new System.Windows.Media.VisualBrush(exp), null, new Rect(0, 0, exp.ActualWidth, exp.ActualHeight));
                    }
                    var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(exp.ActualWidth), (int)Math.Ceiling(exp.ActualHeight), 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                    bmp.Render(dv);
                    var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                    using var fs = File.Create(Path.Combine(dir, "advanced-640-settings-only.png")); enc.Save(fs);
                    exp.IsExpanded = false;
                }
                finally { frame.Child = null; }
            }
            catch (Exception ex) { failed = ex; }
        });
        Assert.True(failed is null, "the popups did not draw: " + failed);
    }

    [Fact]
    public void TheSentencesTheLauncherPutsOnThePageSayCheckNotProbe()
    {
        const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
        var l = new Launcher();
        typeof(Launcher).GetProperty(nameof(Launcher.RunTask), Any)!.SetValue(l, new TaskCompletionSource().Task);
        var said = new List<string> { l.AbortRun(), new Launcher().SelectProbes(new[] { "geometry.object-overlap" }) };
        said.AddRange(new string?[] { "census", "prepare", "scope", "plan", "evaluate", "records", "scenes", "bundle", null }.Select(PipelineAt.Words));
        foreach (var refusal in new Func<string>[] { () => new Launcher().SelectProbes(new[] { "environment.generated-output-regeneration" }), () => new Launcher().AbortProbe("geometry.object-overlap") })
            said.Add(Assert.Throws<InvalidOperationException>(refusal).Message);
        foreach (var s in said) Assert.DoesNotContain("probe", s, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Stopped the scan and every check it started.", said[0]);
    }
}
