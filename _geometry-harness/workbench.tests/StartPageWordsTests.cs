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
    /// <summary>Piranha's 2026-12-06 item 11: once a profile loads, the page says which and how many mods, counted as MO2
    /// counts them (the log's "325 mod folder(s), 80 enabled"): separators left out, an unmanaged DLC or Creation Club file
    /// counted as an enabled mod.</summary>
    [Fact]
    public void TheProfileLineCountsTheModsAsMo2Does()
    {
        var mods = new[]
        {
            new LauncherMod("Lights_separator", 0, false, true),
            new LauncherMod("On", 1, true, false), new LauncherMod("Off", 2, false, false),
            new LauncherMod("DLC: Dawnguard", 3, false, false) { Unmanaged = true },
        };
        Assert.Equal("✔ Profile Test Drive loaded: 3 mods, 2 enabled.", StartPage.ProfileLine("Test Drive", mods));
    }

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
            if (node is HeaderedItemsControl { Header: string mh }) said.Add(mh);     // a menu item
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
    public void TheChannelIsHeadedScanChecksAndThePageNeverSaysProbe()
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
        Assert.Contains("Scan checks", words!);
        // each check's tube is named by its title and says what it looks for in its tooltip
        Assert.Contains("Overlapping objects", words!);
        // a sweep check's tooltip adds why its bar waits half full (the group runs without the mod first, then with it)
        Assert.Contains(ProbeNames.Says("geometry.object-overlap") + Environment.NewLine + Environment.NewLine + PipelineView.SweepNote, words!);
        string? tip = null, bypassTip = null, heldTip = null;
        ShellCollection.Ui.Value.Invoke(() => { tip = PipelineView.TipOf("geometry.route-cut"); bypassTip = PipelineView.TipOf("geometry.bos-overlay"); heldTip = PipelineView.TipOf("loadability.missing-assets"); });
        Assert.Equal(ProbeNames.Says("geometry.route-cut"), tip);
        Assert.Equal(ProbeNames.Says("geometry.bos-overlay"), bypassTip);
        // Piranha's item 20: a check the registry holds back has a row of its own, marked skipped, its reason in the tooltip
        Assert.Contains($"{ScanPipeline.ShortName("loadability.missing-assets")} · {Launcher.HeldBypass}", words!);
        Assert.Equal(ProbeNames.Says("loadability.missing-assets") + Environment.NewLine + Environment.NewLine + "Skipped: held back until it has found a real clash between two mods.", heldTip);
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
                // the settings are the Settings tab now (Piranha's 2026-12-06 item 10): no Advanced section on the page
                Assert.DoesNotContain(Logical(ui).OfType<Expander>(), e => Equals(e.Header, "Advanced"));
                var exp = (FrameworkElement)LauncherView.BuildSettings();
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
        Assert.Equal("About this check", route[1].Header);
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
                // the Settings tab (settings only): laid out at 640 wide and drawn alone
                var page = (FrameworkElement)LauncherView.BuildSettings();
                var frame = new Border { Width = 640, Background = Theme.Brush(Theme.Back), Child = page };
                frame.Resources.MergedDictionaries.Add(Theme.Copy());
                TextElement.SetForeground(frame, Theme.Brush(Theme.Text));
                try
                {
                    var exp = page;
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
                }
                finally { frame.Child = null; }
            }
            catch (Exception ex) { failed = ex; }
        });
        Assert.True(failed is null, "the popups did not draw: " + failed);
    }

    /// <summary>The words no modder should meet anywhere on the Start page: "probe" and the tool's own terms (the list the
    /// titles test bans), matched at the start of a word.</summary>
    // the owner's rule (2026-12-01): a check's ending is said in what happened, never "did not finish/complete"
    internal static readonly string[] Banned = { "probe", "fixture", "piece", "alias", "census", "host", "dependent", "XESP", "did not finish", "did not complete", "not complete",
        // review of round 6, should-fix 5: never a bare "partial" or "incomplete", and never "None of the N checks finished"
        "partial", "incomplete", @"None of the \d+ checks? finished" };

    const System.Reflection.BindingFlags AnyMember = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;

    /// <summary>Review of round 3, must-fix 1 and its answer 1: everything the Start page can show, not only the page at rest
    /// with one mod ticked: each tube's help popup and right-click menu (at rest, while a scan runs, and in a window that keeps
    /// results open), the main button's tooltips for each kind of tick, the tubes' words while scanning and once finished, the
    /// top strip in each phase, the lines under the button, and the status line after each action the page offers. A
    /// sentence built from run-time values is built here with representative values.</summary>
    [Fact]
    public void EverythingTheStartPageCanShowIsInTheModdersWords()
    {
        var inst = Instance("all-words");
        Exception? failed = null; var said = new List<(string Where, string Text)>();
        void Add(string where, IEnumerable<string?> texts) { foreach (var t in texts) if (t is { Length: > 0 }) said.Add((where, t)); }
        const string Mod = "JK's Skyrim and 1 more mod";
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var l = Shell.Launcher;
            var runTask = typeof(Launcher).GetProperty(nameof(Launcher.RunTask), AnyMember)!;
            try
            {
                l.SettingsPath = Path.Combine(inst, "settings.json");
                l.OpenProfileAsync("free", inst, "P", inst).GetAwaiter().GetResult();
                l.SetOutput(inst + "-out");
                var ui = (FrameworkElement)LauncherView.Build();
                void Page(string where) { LauncherView.Fill(); Add(where, Words(ui)); }
                void Menus(string where)
                {
                    foreach (var p in l.Planned())
                        if (PipelineView.MenuOf(p.Id) is { } m) { PipelineView.Prepare(m); Add(where + ", menu of " + p.Id, Words(m)); }
                }
                // the main button's tooltip for each kind of tick, and what ticking says
                Add("status", new[] { l.SelectMods(Array.Empty<string>(), "set") }); Page("nothing ticked");
                Add("status", new[] { l.SelectMods(new[] { "OffMod" }, "set") }); Page("a disabled mod ticked");
                Add("status", new[] { l.SelectMods(new[] { "OnMod" }, "add") }); Page("two mods ticked");
                Add("status", new[] { l.SelectMods(new[] { "OnMod" }, "set") }); Page("one mod ticked"); Menus("at rest");
                Add("settings tab", Words(LauncherView.BuildSettings()));
                // each check's help, as its tube's right-click opens it, and the help of a check with none written
                foreach (var p in l.Planned()) Add("help of " + p.Id, Words(ProbeHelpPopup.Content(p.Id)));
                Add("help of a check with none", Words(ProbeHelpPopup.Content("geometry.no-such-check")));
                // a window that keeps a scan's results open (the page says its own sentence, whatever the launcher's is)
                l.RunBlocker = () => "a scene is open";
                Page("results open"); Menus("results open");
                l.RunBlocker = null;
                // while a scan runs
                runTask.SetValue(l, new TaskCompletionSource().Task);
                Page("scanning"); Menus("scanning");
                runTask.SetValue(l, null);
                // the status line after each action the page offers
                Add("status", new[] { l.SetSwitch("state.switch-census", false), l.SetSwitch("state.conditional-geometry", true), l.SetSwitch("geometry.route-cut", false), l.SetSwitch("geometry.route-cut", true) });
                foreach (var act in new Func<string>[] { () => l.Continue(), () => l.AbortRun(), () => l.AbortProbe("geometry.object-overlap"),
                                                         () => new Launcher().Run(new[] { "geometry.object-overlap" }), () => new Launcher().RunChecked() })
                    try { Add("status", new[] { act() }); } catch (InvalidOperationException ex) { Add("status", new[] { ex.Message }); }
                // the tubes' words while a scan runs and once it has finished, read from the channel itself
                var plan = l.Planned();
                var ready = ScanPipeline.Ready(plan);
                var done = new PipeRun("done", 30);
                int i = 0;
                var checks = ready.Checks.Select(c => c.Bypass is not null ? c : ++i switch
                {
                    1 => c with { State = "done", Without = done, With = done },
                    2 => c with { State = "running", Without = done, With = new PipeRun("running", 75, 0.4, "40 of 100 cells", "contactprobe", "measuring with the mod (1 of 3)") },
                    3 => c with { State = "running", Without = new PipeRun("running", 12, Exe: "lightprobe") },
                    4 => c with { State = "failed", Without = done, With = new PipeRun("failed", 3) },
                    5 => c with { State = "stopped", Without = new PipeRun("stopped", 3) },
                    _ => c,
                }).ToList();
                var scanning = new PipeModel("checking", 4, "waiting", checks, 3, plan.Count(p => p.Bypass is null), checks.First(c => c.State == "running").Name, 294)
                    { WithoutSetup = "without-selection", WithSetup = "combined" };
                PipelineView.Show(scanning, Mod, _ => 120);
                Add("channel, scanning", Words(PipelineView.Element));
                var found = ready.Checks.Where(c => c.Bypass is null).Select((c, k) => c with { State = "done", Without = done, With = done, Result = k % 2 == 0 ? "found something" : "nothing found", Found = k % 3 == 0 ? 12 : k % 3 == 1 ? 0 : null }).ToList();
                var finished = new PipeModel("done", 4, "done", found.Concat(ready.Checks.Where(c => c.Bypass is not null)).ToList(), found.Count, found.Count, null, 812);
                PipelineView.Show(finished, Mod, _ => null);
                Add("channel, finished", Words(PipelineView.Element));
                // the top strip in each phase
                foreach (var m in new[] { ready, scanning, finished }
                    .Concat(Enumerable.Range(0, 4).Select(k => ready with { Phase = "preparing", PrepPart = k, Seconds = 40 }))
                    .Concat(new[] { scanning with { Phase = "collecting" }, scanning with { Phase = "stopped" }, scanning with { Phase = "failed" } }))
                    Add("top strip, " + m.Phase, new[] { ScanPipeline.TopLine(m) });
                // the lines under the button and the tubes' run words, from representative values
                foreach (var (s, n) in new[] { (new ScanPipeline.ScopeCounts(194, 3, 2, new[] { "OffMod" }), 2), (new ScanPipeline.ScopeCounts(1, 0, 0, Array.Empty<string>()), 1) })
                {
                    var (first, second) = ScanPipeline.ScanLines(Mod, s, n);
                    Add("scan lines", new[] { first, second });
                }
                Add("done line", new[] { ScanPipeline.DoneLine(Mod, 0, 0), ScanPipeline.DoneLine(Mod, 1, 1), ScanPipeline.DoneLine(Mod, 3, 3728) });
                foreach (var setup in new string?[] { null, "without-selection", "combined", "the profile as it is" })
                    foreach (var run in new[] { new PipeRun("running", 75, 0.4, "40 of 100 cells", Pass: "measuring again without it (2 of 3)"), new PipeRun("running", 3725) })
                        Add("run words", new[] { ScanPipeline.RunWords(Mod, true, run, 600, setup), ScanPipeline.RunWords(Mod, false, run, null, setup) });
                Add("page sentences", new[] { Launcher.JustStarted, StartPage.AgainNote, StartPage.ScanNote, StartPage.FailedLine, StartPage.BlockedTip,
                    StartPage.ReadyLine(1), StartPage.ReadyLine(3), StartPage.IncludeLine(Mod, Array.Empty<string>()), StartPage.IncludeLine(Mod, new[] { "OffMod", "OffB" }) });
                foreach (var b in new[] { StartPage.For(true, false, 0, true, null), StartPage.For(false, true, 3728, true, null), StartPage.For(false, true, 0, true, "x"), StartPage.For(false, false, 0, false, "x") })
                    Add("buttons", new[] { b.Main, b.Tip, b.Note });
            }
            catch (Exception ex) { failed = ex; }
            finally
            {
                runTask.SetValue(l, null); l.RunBlocker = null;
                try { l.SelectMods(new[] { "OnMod" }, "set"); LauncherView.Fill(); } catch (InvalidOperationException) { }
            }
        });
        Assert.True(failed is null, "the Start page did not build: " + failed);
        Assert.Contains(said, s => s.Where.StartsWith("help of geometry.object-overlap", StringComparison.Ordinal) && s.Text == "How it works");
        Assert.Contains(said, s => s.Where.StartsWith("scanning, menu of", StringComparison.Ordinal));
        // the Settings tab's two editing switches (from Allow editing) and their tooltips are among the words read
        Assert.Contains(said, s => s.Text == "Allow editing");
        Assert.Contains(said, s => s.Text == "Auto backups");
        Assert.Contains(said, s => s.Text.StartsWith("Allow changes to an existing mod plugin", StringComparison.Ordinal));
        Assert.Contains(said, s => s.Text.StartsWith("Keep a backup before changing an existing plugin", StringComparison.Ordinal));
        var bad = said.Where(s => Banned.Any(b => System.Text.RegularExpressions.Regex.IsMatch(s.Text, $@"\b{b}", System.Text.RegularExpressions.RegexOptions.IgnoreCase)))
                      .Select(s => $"[{s.Where}] {s.Text}").Distinct().ToList();
        Assert.True(bad.Count == 0, $"{bad.Count} thing(s) the page shows use a word a modder would not: " + string.Join(" || ", bad));
    }

    /// <summary>Review of round 4, should-fix 7: what the words test did not reach. The page while a scan runs, once it has
    /// finished, after the modder stopped it and after it failed, Details included (the start sentence, the run's line, the
    /// preparation and scope lines as runcontrol says them); the finished line for every kind of unfinished check; a channel
    /// with a check refused here and one that did not finish, with their tooltips; and the sentences after Continue, Stop
    /// the scan and Stop this check succeed.</summary>
    [Fact]
    public void TheRestOfWhatTheStartPageSaysIsInTheModdersWords()
    {
        var inst = Instance("rest-words");
        Exception? failed = null; var said = new List<(string Where, string Text)>();
        void Add(string where, IEnumerable<string?> texts) { foreach (var t in texts) if (t is { Length: > 0 }) said.Add((where, t)); }
        const string Mod = "JK's Skyrim and 1 more mod";
        const string LightNote = "Without the selected mods the profile loads only what the selection itself needs, so nothing can clash with it; scan a profile with other mods.";
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var l = Shell.Launcher;
            void Set(string name, object? v) => typeof(Launcher).GetProperty(name, AnyMember)!.SetValue(l, v);
            try
            {
                l.SettingsPath = Path.Combine(inst, "settings.json");
                l.OpenProfileAsync("free", inst, "P", inst).GetAwaiter().GetResult();
                l.SelectMods(new[] { "OnMod" }, "set");
                l.SetOutput(inst + "-out");
                var ui = (FrameworkElement)LauncherView.Build();
                void Page(string where) { LauncherView.Fill(); Add(where, Words(ui)); }
                // a scan the main button started, with the preparation and scope lines runcontrol prints
                Set(nameof(Launcher.RunFolder), inst + "-work");
                l.RunChecks.Clear(); l.RunChecks.AddRange(new[] { "geometry.object-overlap", "geometry.route-cut", "environment.lighting" });
                l.RunMods.Clear(); l.RunMods.Add("OnMod");
                Set(nameof(Launcher.PrepNote), Launcher.PrepWords("not reused: no earlier run in the Work Folder recorded its preparation"));
                Set(nameof(Launcher.ScopeNote), "OnMod edits 194 cells in Tamriel (WhiterunWindDistrict03 and 193 more); 3 other enabled plugins touch those cells; OffMod (disabled in MO2) also edits these cells; tick it to test them together.");
                Set(nameof(Launcher.RunTask), new TaskCompletionSource().Task); Set(nameof(Launcher.RunState), "running");
                Page("scanning");
                Add("the start sentence", new[] { StartPage.StartedLine(3, Mod, inst + "-work") });
                // finished, with the run's line
                Set(nameof(Launcher.RunTask), Task.CompletedTask); Set(nameof(Launcher.RunState), "done");
                Set(nameof(Launcher.RunBundle), Path.Combine(inst + "-work", "run", "bundle", "evidence"));
                // what the real two-mod scan's checks could not judge (its disposition names runcontrol's populations)
                Set(nameof(Launcher.RunUnjudged), Launcher.Unjudged(DispositionFixtures.Real("two-mod-lab-scan"), Launcher.Registry().Select(c => c.Id).ToList()));
                Page("finished");
                // stopped by the modder: Stop the scan's own sentence, then the page
                Set(nameof(Launcher.RunTask), new TaskCompletionSource().Task); Set(nameof(Launcher.RunState), "running");
                Add("after Stop the scan", new[] { l.AbortRun() });
                Set(nameof(Launcher.RunTask), Task.CompletedTask);
                Page("stopped");
                // failed
                Set(nameof(Launcher.RunState), "refused"); Set(nameof(Launcher.RunRefusal), Launcher.StoppedSentence(new InvalidOperationException("the scan's program ended with exit code 1, and the last thing it said was \"evaluate: refused\""), Path.Combine(inst + "-work", "pipeline.log")));
                Page("failed");
                Add("after Continue", new[] { Launcher.ContinueSaid, Launcher.ContinuingLine });
                Add("a finished scan whose search Continue can take further, and the search's own lines", new[] { StartPage.DoneRunLine(true, true, "B"), StartPage.DoneRunLine(true, false, "B"),
                    OcclusionRows.SearchLeft("render allowance exhausted", true), OcclusionRows.SearchLeft("no exterior footprint", false) });
                Add("after Stop this check", new[] { StartPage.NotRunningLine(ProbeNames.Of("geometry.route-cut")), StartPage.AlreadyStoppedLine(ProbeNames.Of("geometry.route-cut")),
                    StartPage.UnfinishedSearchLine, StartPage.StoppedLine(3, 15), StartPage.FailedLine });
                // a channel with a check refused here and one that did not finish, finished
                var ready = ScanPipeline.Ready(l.Planned());
                var done = new PipeRun("done", 30);
                var checks = ready.Checks.Select(c => c.Bypass is not null ? c : c.Id switch
                {
                    "environment.lighting" => c with { State = "blocked", Without = new PipeRun("na"), With = new PipeRun("blocked"), Result = "could not run here", Why = LightNote },
                    "geometry.route-cut" => c with { State = "failed", Without = new PipeRun("na"), With = new PipeRun("failed", 3), Result = "found no program to run",
                        End = CheckEnds.For("blocked(tool-missing)", c.Name) },
                    "records.contested-fields" => c with { State = "failed", Without = done, With = new PipeRun("failed", 3), Result = "closed unexpectedly",
                        End = CheckEnds.For(CheckEnds.Crashed, c.Name) },
                    "records.cell-attributes" => c with { State = "stopped", Without = done, With = new PipeRun("stopped", 3) },
                    _ => c with { State = "done", Without = done, With = done, Result = "nothing found", Found = 0 },
                }).ToList();
                int planned = checks.Count(c => c.Bypass is null);
                var finished = new PipeModel("done", 4, "done", checks, planned, planned, null, 900);
                PipelineView.Show(finished, Mod, _ => null);
                Add("channel, refused and failed", Words(PipelineView.Element));
                Add("tooltips", new[] { PipelineView.TipOf("environment.lighting"), PipelineView.TipOf("geometry.route-cut"), PipelineView.TipOf("records.contested-fields") });
                Add("finished lines", new[] { StartPage.FinishedLine(Mod, finished, 0, 0), StartPage.FinishedLine(Mod, finished, 2, 9), StartPage.FinishedLine(Mod, finished, 0, null),
                    StartPage.FinishedLine(Mod, finished with { Checks = checks.Select(c => c.Bypass is null ? c with { State = "failed" } : c).ToList() }, 0, 0) });
                Add("Details lines", new[] { StartPage.BlockedLine(ProbeNames.Of("environment.lighting"), LightNote) }
                    .Concat(checks.Where(c => c.State == "failed").Select(StartPage.EndedLine)));
                // the top strip and the Getting ready step of a scan whose own program ended badly
                var broke = finished with { Phase = "failed", PrepPart = 2 };
                PipelineView.Show(broke, Mod, _ => null);
                Add("scan failed", Words(PipelineView.Element).Append(ScanPipeline.TopLine(broke)));
            }
            catch (Exception ex) { failed = ex; }
            finally
            {
                Set(nameof(Launcher.RunTask), null); Set(nameof(Launcher.RunFolder), null); Set(nameof(Launcher.RunBundle), null);
                Set(nameof(Launcher.RunUnjudged), new List<(string, List<Launcher.Unjudgeable>)>());
                // AbortRun above marked the shared launcher's scan stopped; later tests must not read every check as stopped
                typeof(Launcher).GetField("_groupAborted", AnyMember)!.SetValue(l, false);                Set(nameof(Launcher.PrepNote), null); Set(nameof(Launcher.ScopeNote), null); Set(nameof(Launcher.RunRefusal), null); Set(nameof(Launcher.RunState), "idle");
                l.RunChecks.Clear(); l.RunMods.Clear();
                try { LauncherView.Fill(); } catch (InvalidOperationException) { }
            }
        });
        Assert.True(failed is null, "the Start page did not build: " + failed);
        // the states were reached: Details carries the start of the preparation line, the run's line and the stopped line.
        // The finished page's run folder holds no record of any check, so no check has a result and its Done line is this
        // one, not "the results are open" (review of round 8, should-fix 10)
        const string NoResultDone = "Done: no check has a result, so the Conflicts tab shows nothing from this scan";
        Assert.Contains(said, s => s.Where == "scanning" && s.Text.Contains("Prepared afresh", StringComparison.Ordinal));
        Assert.Contains(said, s => s.Where == "finished" && s.Text.Contains(NoResultDone, StringComparison.Ordinal));
        Assert.Contains(said, s => s.Where == "finished" && s.Text.Contains("Of the ", StringComparison.Ordinal) && s.Text.Contains(" checks, ", StringComparison.Ordinal));
        Assert.Contains(said, s => s.Where == "finished" && s.Text.Contains("What some checks could not judge", StringComparison.Ordinal));
        // review of round 5, should-fix 8: Details says the preparation and scope lines once, not again inside the run's line
        static int Times(string s, string part) => (s.Length - s.Replace(part, "", StringComparison.Ordinal).Length) / part.Length;
        var details = said.Where(s => s.Where == "finished" && s.Text.Contains(NoResultDone, StringComparison.Ordinal)).Select(s => s.Text).ToList();
        Assert.NotEmpty(details);
        Assert.All(details, d => { Assert.Equal(1, Times(d, "Prepared afresh")); Assert.Equal(1, Times(d, "OnMod edits 194 cells")); });
        Assert.Contains(said, s => s.Where == "stopped" && s.Text.StartsWith("You stopped the scan after", StringComparison.Ordinal));
        Assert.Contains(said, s => s.Where == "failed" && s.Text == StartPage.FailedLine);
        Assert.Contains(said, s => s.Where == "channel, refused and failed" && s.Text == "could not run here");
        Assert.Contains(said, s => s.Where == "channel, refused and failed" && s.Text == "found no program to run");
        Assert.Contains(said, s => s.Where == "Details lines" && s.Text.StartsWith("\"Blocked NPC paths\" could not run because its program is missing", StringComparison.Ordinal));
        Assert.Contains(said, s => s.Where == "scan failed" && s.Text.StartsWith("The scan ended with an error", StringComparison.Ordinal));
        var bad = said.Where(s => Banned.Any(b => System.Text.RegularExpressions.Regex.IsMatch(s.Text, $@"\b{b}", System.Text.RegularExpressions.RegexOptions.IgnoreCase)))
                      .Select(s => $"[{s.Where}] {s.Text}").Distinct().ToList();
        Assert.True(bad.Count == 0, $"{bad.Count} thing(s) the page shows use a word a modder would not: " + string.Join(" || ", bad));
    }

    /// <summary>Review of round 4, must-fix 1: the page shows runcontrol's note only for a refusal by design (lighting's),
    /// so every note it can show is one of the sentences LightingArrangements.cs writes (read from that file, their one
    /// owner, never copied here); each, as Details and the tooltip say it, and the page's own line on a check that did not
    /// finish, is in the modder's words.</summary>
    [Fact]
    public void EveryRefusalNoteThePageCanShowIsInTheModdersWords()
    {
        var src = File.ReadAllText(Path.Combine(ReviewSpeedPart2Tests.RepoRoot(), "_geometry-harness", "runcontrol", "LightingArrangements.cs"));
        var notes = System.Text.RegularExpressions.Regex.Matches(src, @"(?:refusal = |return )\$?""([^""]+\.)""").Select(m => m.Groups[1].Value).ToList();
        Assert.True(notes.Count >= 6, $"read {notes.Count} of lighting's refusal sentences");
        var said = notes.Select(n => StartPage.BlockedLine("Orphaned or blocked lights", n)).Append(CheckEnds.For("failed", "Orphaned or blocked lights").Sentence).ToList();
        var bad = said.Where(s => Banned.Any(b => System.Text.RegularExpressions.Regex.IsMatch(s, $@"\b{b}", System.Text.RegularExpressions.RegexOptions.IgnoreCase))).ToList();
        Assert.True(bad.Count == 0, string.Join(" || ", bad));
    }

    /// <summary>Review of round 3, should-fix 2: Continue needs this scan's results open, and open results usually hold a
    /// scene, which refuses a new run (RunBlocker). It can act when the results opened without a scene (no row names a
    /// placed object to open): the button shows then, and only then; with a scene open it is not offered at all.</summary>
    [Fact]
    public void ContinueShowsOnlyWhenItCanAct()
    {
        var inst = Instance("continue");
        Exception? failed = null; var seen = new List<(string State, bool CanHere, Visibility Shown, string? Refusal)>();
        var said = new List<List<string>>(); FrameworkElement ui = null!;
        var oldBundle = ShellCollection.Ui.Value.Invoke(() => Shell.Bundle);
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var l = Shell.Launcher;
            void Set(string name, object? v) => typeof(Launcher).GetProperty(name, AnyMember)!.SetValue(l, v);
            try
            {
                l.SettingsPath = Path.Combine(inst, "settings.json");
                l.OpenProfileAsync("free", inst, "P", inst).GetAwaiter().GetResult();
                l.SelectMods(new[] { "OnMod" }, "set");
                ui = (FrameworkElement)LauncherView.Build();
                var bundle = Path.Combine(inst + "-work", "run", "bundle", "evidence");
                Set(nameof(Launcher.RunFolder), inst + "-work"); Set(nameof(Launcher.RunBundle), bundle);
                Set(nameof(Launcher.RunTask), Task.CompletedTask); Set(nameof(Launcher.RunState), "done");
                Shell.Bundle = new BundleConflicts { Dir = bundle, PlanId = "stand-in", Arm = "baseline", Targets = [], VerifyPath = "", VerifySummary = "",
                    Rows = [], Notes = [], EmitsRead = [], OcclusionPending = true };
                foreach (var (state, blocker) in new (string, Func<string?>?)[] { ("a scene is open", () => "a scene is open"), ("results open without a scene", null) })
                {
                    l.RunBlocker = blocker;
                    LauncherView.Fill();
                    string? refusal = null;
                    if (blocker is not null) try { l.Continue(); } catch (InvalidOperationException ex) { refusal = ex.Message; }
                    seen.Add((state, l.CanContinueHere, LauncherView.ContinueRun.Visibility, refusal));
                    said.Add(Words(ui));
                }
            }
            catch (Exception ex) { failed = ex; }
            finally
            {
                l.RunBlocker = null; Shell.Bundle = oldBundle;
                Set(nameof(Launcher.RunFolder), null); Set(nameof(Launcher.RunBundle), null);
                Set(nameof(Launcher.RunTask), null); Set(nameof(Launcher.RunState), "idle");
                try { LauncherView.Fill(); } catch (InvalidOperationException) { }
            }
        });
        Assert.True(failed is null, "the Start tab did not build: " + failed);
        // with a scene open, Continue would refuse: it is not offered
        Assert.Equal("a scene is open", seen[0].Refusal);
        Assert.False(seen[0].CanHere);
        Assert.Equal(Visibility.Collapsed, seen[0].Shown);
        // results open without a scene: Continue can act, and the button is there
        Assert.True(seen[1].CanHere);
        Assert.Equal(Visibility.Visible, seen[1].Shown);
        // review of round 4, should-fix 4: with a scene open, Details says the search is unfinished and what the modder
        // can do; without one, the Continue button says it
        Assert.Contains(said[0], w => w.Contains(StartPage.UnfinishedSearchLine, StringComparison.Ordinal));
        Assert.DoesNotContain(said[1], w => w.Contains(StartPage.UnfinishedSearchLine, StringComparison.Ordinal));
    }

    /// <summary>Item 13: a scan no longer needs SkyWright restarted while a scene is open. A run that passed every check asks
    /// the window first (BeforeRun: it closes the scene, asking about unwritten staged edits), and its answer refuses the run.</summary>
    [Fact]
    public void A_run_asks_the_window_to_close_its_scene_and_its_refusal_stops_the_run()
    {
        var inst = Instance("before-run");
        Exception? failed = null; string? refusal = null; int asked = 0;
        var oldBundle = ShellCollection.Ui.Value.Invoke(() => Shell.Bundle);
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var l = Shell.Launcher;
            void Set(string name, object? v) => typeof(Launcher).GetProperty(name, AnyMember)!.SetValue(l, v);
            try
            {
                l.SettingsPath = Path.Combine(inst, "settings.json");
                l.OpenProfileAsync("free", inst, "P", inst).GetAwaiter().GetResult();
                var bundle = Path.Combine(inst + "-work", "run", "bundle", "evidence");
                Set(nameof(Launcher.RunFolder), inst + "-work"); Set(nameof(Launcher.RunBundle), bundle);
                Set(nameof(Launcher.RunTask), Task.CompletedTask); Set(nameof(Launcher.RunState), "done");
                Shell.Bundle = new BundleConflicts { Dir = bundle, PlanId = "stand-in", Arm = "baseline", Targets = [], VerifyPath = "", VerifySummary = "",
                    Rows = [], Notes = [], EmitsRead = [], OcclusionPending = true };
                l.BeforeRun = () => { asked++; return "The scan did not start; the staged edits are kept."; };
                Assert.True(l.CanContinueHere);           // nothing in the 3D view must finish first: Continue is offered
                try { l.Continue(); } catch (InvalidOperationException ex) { refusal = ex.Message; }
            }
            catch (Exception ex) { failed = ex; }
            finally
            {
                l.BeforeRun = null; Shell.Bundle = oldBundle;
                Set(nameof(Launcher.RunFolder), null); Set(nameof(Launcher.RunBundle), null);
                Set(nameof(Launcher.RunTask), null); Set(nameof(Launcher.RunState), "idle");
            }
        });
        Assert.True(failed is null, "the launcher did not open: " + failed);
        Assert.Equal(1, asked);
        Assert.Equal("The scan did not start; the staged edits are kept.", refusal);
        // what the page and the window say while the 3D view must finish something first, and about staged edits
        Assert.Equal("A write into P.esp is running in the 3D view; start the scan when it has finished.", SceneDirector.ScanWait("P.esp", false));
        Assert.Equal("A re-check is running in the 3D view; start the scan when it has finished.", SceneDirector.ScanWait(null, true));
        Assert.Null(SceneDirector.ScanWait(null, false));
        Assert.Equal("A nudge is running in the 3D view; start the scan when it has finished, or abort it.", SceneDirector.ScanWait(null, false, nudging: true));
        Assert.Equal("1 staged edit is", SceneDirector.StagedWords(1));
        Assert.Equal("3 staged edits are", SceneDirector.StagedWords(3));
        // no scene is open in the test's window: nothing to close, the scan may go ahead
        Assert.Null(ShellCollection.Ui.Value.Invoke(() => SceneDirector.CloseForScan(null)));
        // nor for a scan's results that arrive: they open at once (correction 2)
        Assert.Null(ShellCollection.Ui.Value.Invoke(() => SceneDirector.CloseForResults()));
        // round 2, point 7: a scene closed for results says they are opening, not that a scan is running
        var (forResults, forScan) = ShellCollection.Ui.Value.Invoke(() =>
        {
            SceneDirector.Began(null, null, Array.Empty<string>());
            try { SceneDirector.CloseForResults(); var r = SceneDirector.TakeClosedFor(); SceneDirector.CloseForScan(null); return (r, SceneDirector.TakeClosedFor()); }
            finally { SceneDirector.Ended(); }
        });
        Assert.Equal(SceneDirector.ClosedFor.Results, forResults);
        Assert.Equal(SceneDirector.ClosedFor.Scan, forScan);
        Assert.Equal(("Opening the new results.", (string?)null), SceneDirector.ClosedBanner(SceneDirector.ClosedFor.Results));
        Assert.Equal("The 3D view closed for the new scan.", SceneDirector.ClosedBanner(SceneDirector.ClosedFor.Scan).Text);
    }

    /// <summary>Review of round 3, should-fix 3: in a window that keeps results open, a tube's greyed "Run only this check"
    /// says the page's own sentence (StartPage.BlockedTip), never the launcher's raw one.</summary>
    [Fact]
    public void RunOnlyThisCheckInAWindowWithResultsSaysThePagesSentence()
    {
        var inst = Instance("alone-blocked");
        Exception? failed = null; bool enabled = true; object? tip = null;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var l = Shell.Launcher;
            try
            {
                l.SettingsPath = Path.Combine(inst, "settings.json");
                l.OpenProfileAsync("free", inst, "P", inst).GetAwaiter().GetResult();
                l.SelectMods(new[] { "OnMod" }, "set");
                LauncherView.Build(); LauncherView.Fill();
                l.RunBlocker = () => "A re-check is running in the 3D view; start the scan when it has finished.";
                var m = PipelineView.MenuOf("geometry.route-cut")!;
                PipelineView.Prepare(m);
                var run = (MenuItem)m.Items[0];
                enabled = run.IsEnabled; tip = run.ToolTip;
            }
            catch (Exception ex) { failed = ex; }
            finally { l.RunBlocker = null; }
        });
        Assert.True(failed is null, "the Start tab did not build: " + failed);
        Assert.False(enabled);
        Assert.Equal(StartPage.BlockedTip, tip);
    }

    /// <summary>Review of round 3, should-fix 5: stopping one check had no home once the tiles left. While a check runs, its
    /// tube's right-click offers "Stop this check" (what the tile's Abort called, Launcher.AbortProbe), and the status line
    /// says in one sentence what happened to the rest of the scan. A check that is not running offers no Stop.</summary>
    [Fact]
    public void WhileACheckRunsItsTubeOffersStopThisCheck()
    {
        var inst = Instance("stop-one");
        Exception? failed = null; bool? runningOffers = null, doneOffers = null; List<string>? words = null, again = null, stale = null; bool aborted = false, staleAborted = false;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var l = Shell.Launcher;
            void Set(string name, object? v) => typeof(Launcher).GetProperty(name, AnyMember)!.SetValue(l, v);
            try
            {
                l.SettingsPath = Path.Combine(inst, "settings.json");
                l.OpenProfileAsync("free", inst, "P", inst).GetAwaiter().GetResult();
                l.SelectMods(new[] { "OnMod" }, "set");
                var ui = (FrameworkElement)LauncherView.Build(); LauncherView.Fill();
                // a scan going now: the route check running, the overlap check done
                Set(nameof(Launcher.RunFolder), inst + "-work");
                l.RunChecks.Clear(); l.RunChecks.AddRange(new[] { "geometry.object-overlap", "geometry.route-cut" });
                Set(nameof(Launcher.RunTask), new TaskCompletionSource().Task);
                var ready = ScanPipeline.Ready(l.Planned());
                var done = new PipeRun("done", 30);
                var m = ready with { Phase = "checking", PrepPart = 4, Checks = ready.Checks.Select(c => c.Id switch
                {
                    "geometry.route-cut" => c with { State = "running", Without = new PipeRun("na"), With = new PipeRun("running", 12, Exe: "blockprobe") },
                    "geometry.object-overlap" => c with { State = "done", Without = done, With = done },
                    _ => c,
                }).ToList() };
                PipelineView.Show(m, "OnMod", _ => null);
                MenuItem? Stop(string id)
                {
                    var menu = PipelineView.MenuOf(id)!;
                    PipelineView.Prepare(menu);
                    return menu.Items.OfType<MenuItem>().FirstOrDefault(i => i.Header as string == "Stop this check" && i.Visibility == Visibility.Visible);
                }
                var running = Stop("geometry.route-cut");
                runningOffers = running is not null;
                Assert.Equal("Stop only this check and keep the scan running.", running?.ToolTip);
                doneOffers = Stop("geometry.object-overlap") is not null;
                // for the record: the running tube's menu, opened for real beside a window off the screen (WB_RENDER_DIR)
                if (Environment.GetEnvironmentVariable("WB_RENDER_DIR") is { Length: > 0 } dir)
                {
                    var menu = PipelineView.MenuOf("geometry.route-cut")!;
                    var w = new Window { Width = 300, Height = 120, Left = -3000, Top = -3000, ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None };
                    w.Resources.MergedDictionaries.Add(Theme.Copy());
                    w.Show();
                    try
                    {
                        menu.PlacementTarget = w; menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Relative; menu.IsOpen = true; menu.UpdateLayout();
                        PipelineView.Prepare(menu); menu.UpdateLayout();
                        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(menu.ActualWidth), (int)Math.Ceiling(menu.ActualHeight), 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                        bmp.Render(menu);
                        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                        Directory.CreateDirectory(dir);
                        using var fs = File.Create(Path.Combine(dir, "tube-menu-route-cut-running.png")); enc.Save(fs);
                    }
                    finally { menu.IsOpen = false; menu.PlacementTarget = null; w.Close(); }
                }
                var stopRoute = Stop("geometry.route-cut");
                stopRoute?.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                aborted = l.AbortedChecks.Contains("geometry.route-cut");
                words = Words(ui);
                // review of round 4, should-fix 5: a second press, and a press on a menu opened while the check ran but
                // clicked after it ended, say what is true and stop nothing
                stopRoute?.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                again = Words(ui);
                var stopOverlap = (MenuItem)PipelineView.MenuOf("geometry.object-overlap")!.Items[2];   // its menu opened while it ran
                stopOverlap.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                stale = Words(ui);
                staleAborted = l.AbortedChecks.Contains("geometry.object-overlap");
            }
            catch (Exception ex) { failed = ex; }
            finally
            {
                Set(nameof(Launcher.RunTask), null); Set(nameof(Launcher.RunFolder), null); l.RunChecks.Clear(); l.AbortedChecks.Clear();
                try { LauncherView.Fill(); } catch (InvalidOperationException) { }
            }
        });
        Assert.True(failed is null, "the Start tab did not build: " + failed);
        Assert.True(runningOffers, "a running check's tube offers no Stop this check");
        Assert.False(doneOffers, "a finished check's tube offers Stop this check");
        Assert.True(aborted, "Stop this check did not stop the check");
        Assert.Contains("\"Blocked NPC paths\" will stop as soon as it starts; the rest of the scan goes on.", words!);
        Assert.Contains("\"Blocked NPC paths\" is already stopped.", again!);
        Assert.Contains($"\"{ProbeNames.Of("geometry.object-overlap")}\" is no longer running.", stale!);
        Assert.False(staleAborted, "a stale press stopped a check that had ended");
    }

    /// <summary>Review of round 5, should-fixes 2 and 3: in the real scan, stopping "Floating or sunken objects" also stopped
    /// "Orphaned objects" (one program does both), and the menu did not say so before the press; and the Stop sentence ("…;
    /// the rest of the scan goes on") stayed on the status line under the finished scan.</summary>
    [Fact]
    public void StopThisCheckNamesWhatElseStopsAndItsSentenceGoesWhenTheScanEnds()
    {
        var inst = Instance("stop-shared");
        Exception? failed = null; string? header = null, tip = null; List<string>? during = null, after = null;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var l = Shell.Launcher;
            void Set(string name, object? v) => typeof(Launcher).GetProperty(name, AnyMember)!.SetValue(l, v);
            try
            {
                l.SettingsPath = Path.Combine(inst, "settings.json");
                l.OpenProfileAsync("free", inst, "P", inst).GetAwaiter().GetResult();
                l.SelectMods(new[] { "OnMod" }, "set");
                var ui = (FrameworkElement)LauncherView.Build(); LauncherView.Fill();
                Set(nameof(Launcher.RunFolder), inst + "-work");
                l.RunChecks.Clear(); l.RunChecks.AddRange(new[] { "geometry.placement-contact", "geometry.fixture-empty-space", "geometry.route-cut" });
                var running = new TaskCompletionSource();
                Set(nameof(Launcher.RunTask), running.Task); Set(nameof(Launcher.RunState), "running");
                var ready = ScanPipeline.Ready(l.Planned());
                var m = ready with { Phase = "checking", PrepPart = 4, Checks = ready.Checks.Select(c => c.Id == "geometry.placement-contact"
                    ? c with { State = "running", Without = new PipeRun("running", 12, Exe: "contactprobe"), With = PipeRun.Waiting } : c).ToList() };
                PipelineView.Show(m, "OnMod", _ => null);
                var menu = PipelineView.MenuOf("geometry.placement-contact")!;
                PipelineView.Prepare(menu);
                var stop = (MenuItem)menu.Items[2];
                header = stop.Header as string; tip = stop.ToolTip as string;
                stop.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                during = Words(ui);
                // the scan ends on its own
                running.SetResult(); Set(nameof(Launcher.RunState), "done");
                LauncherView.Fill();
                after = Words(ui);
            }
            catch (Exception ex) { failed = ex; }
            finally
            {
                Set(nameof(Launcher.RunTask), null); Set(nameof(Launcher.RunFolder), null); Set(nameof(Launcher.RunState), "idle"); l.RunChecks.Clear(); l.AbortedChecks.Clear();
                try { LauncherView.Fill(); } catch (InvalidOperationException) { }
            }
        });
        Assert.True(failed is null, "the Start tab did not build: " + failed);
        Assert.Equal("Stop this check and \"Orphaned objects\"", header);
        Assert.Equal("Stop this check and \"Orphaned objects\" while the others continue.", tip);
        Assert.Contains(during!, w => w.Contains("\"Orphaned objects\" with it", StringComparison.Ordinal) && w.EndsWith("the rest of the scan goes on.", StringComparison.Ordinal));
        Assert.DoesNotContain(after!, w => w.Contains("the rest of the scan goes on", StringComparison.Ordinal));
    }

    /// <summary>Review of round 3, should-fix 6: "Choose disabled mods" says to tick disabled mods and press the main button, so it
    /// shows only when the modder can do that: no scan running and no results holding the window, with the count of disabled
    /// mods known from the last scan. While a scan runs the page says only the count, which is what is true then.</summary>
    [Fact]
    public void IncludeSomeShowsOnlyWhenItsAdviceCanBeFollowed()
    {
        var inst = Instance("include");
        Exception? failed = null; var seen = new Dictionary<string, List<string>>();
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var l = Shell.Launcher;
            void Set(string name, object? v) => typeof(Launcher).GetProperty(name, AnyMember)!.SetValue(l, v);
            try
            {
                l.SettingsPath = Path.Combine(inst, "settings.json");
                l.OpenProfileAsync("free", inst, "P", inst).GetAwaiter().GetResult();
                l.SelectMods(new[] { "OnMod" }, "set");
                var ui = (FrameworkElement)LauncherView.Build();
                Set(nameof(Launcher.RunFolder), inst + "-work");
                l.RunMods.Clear(); l.RunMods.Add("OnMod");
                Set(nameof(Launcher.ScopeNote), "OnMod edits 194 cells in Tamriel; 3 other enabled plugins touch them; OffMod (disabled in MO2) also edits these cells; tick it to test them together.");
                Set(nameof(Launcher.RunTask), new TaskCompletionSource().Task); Set(nameof(Launcher.RunState), "running");
                LauncherView.Fill(); seen["scanning"] = Words(ui);
                Set(nameof(Launcher.RunTask), Task.CompletedTask); Set(nameof(Launcher.RunState), "aborted");
                LauncherView.Fill(); seen["stopped"] = Words(ui);
                l.RunBlocker = () => "a scene is open";
                LauncherView.Fill(); seen["stopped, results open"] = Words(ui);
            }
            catch (Exception ex) { failed = ex; }
            finally
            {
                l.RunBlocker = null; Set(nameof(Launcher.RunTask), null); Set(nameof(Launcher.RunFolder), null); Set(nameof(Launcher.ScopeNote), null);
                Set(nameof(Launcher.RunState), "idle"); l.RunMods.Clear();
                try { LauncherView.Fill(); } catch (InvalidOperationException) { }
            }
        });
        Assert.True(failed is null, "the Start tab did not build: " + failed);
        Assert.Contains("1 disabled mod also edits those cells.", seen["scanning"]);
        Assert.DoesNotContain("Choose disabled mods", seen["scanning"]);
        Assert.Contains("1 disabled mod also edits those cells.", seen["stopped"]);
        Assert.Contains("Choose disabled mods", seen["stopped"]);
        Assert.DoesNotContain("Choose disabled mods", seen["stopped, results open"]);
    }

    /// <summary>Review of round 4, should-fix 3: a finished scan with clashes and no scene open offers Include some while the
    /// main button reads "Review N clashes", so its sentence names the button that checks every ticked mod together:
    /// "Check again", never "the main button".</summary>
    [Fact]
    public void IncludeSomeAfterAScanWithClashesNamesCheckAgain()
    {
        var inst = Instance("include-review");
        Exception? failed = null; List<string>? words = null; string? main = null; bool again = false, offered = false;
        var oldBundle = ShellCollection.Ui.Value.Invoke(() => Shell.Bundle);
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var l = Shell.Launcher;
            void Set(string name, object? v) => typeof(Launcher).GetProperty(name, AnyMember)!.SetValue(l, v);
            try
            {
                l.SettingsPath = Path.Combine(inst, "settings.json");
                l.OpenProfileAsync("free", inst, "P", inst).GetAwaiter().GetResult();
                l.SelectMods(new[] { "OnMod" }, "set");
                var ui = (FrameworkElement)LauncherView.Build();
                var bundle = Path.Combine(inst + "-work", "run", "bundle", "evidence");
                Set(nameof(Launcher.RunFolder), inst + "-work"); Set(nameof(Launcher.RunBundle), bundle);
                l.RunMods.Clear(); l.RunMods.Add("OnMod");
                Set(nameof(Launcher.ScopeNote), "OnMod edits 194 cells in Tamriel; 3 other enabled plugins touch them; OffMod (disabled in MO2) also edits these cells; tick it to test them together.");
                Set(nameof(Launcher.RunTask), Task.CompletedTask); Set(nameof(Launcher.RunState), "done");
                // the results open without a scene (record-only findings, or the viewer closed): no RunBlocker
                Shell.Bundle = new BundleConflicts { Dir = bundle, PlanId = "stand-in", Arm = "baseline", Targets = [], VerifyPath = "", VerifySummary = "",
                    Rows = [], Notes = [], EmitsRead = [], Checks = [new CheckStatus("geometry.route-cut", "ran", 3, null)] };
                LauncherView.Fill();
                main = (LauncherView.FullCheck.Content as TextBlock)?.Text;
                again = LauncherView.CheckAgain.Visibility == Visibility.Visible;
                offered = LauncherView.Line2.Inlines.OfType<Hyperlink>().FirstOrDefault(h => h.Inlines.FirstInline is Run { Text: "Choose disabled mods" }) is { } link;
                if (offered) ((Hyperlink)LauncherView.Line2.Inlines.OfType<Hyperlink>().First()).RaiseEvent(new RoutedEventArgs(Hyperlink.ClickEvent));
                words = Words(ui);
            }
            catch (Exception ex) { failed = ex; }
            finally
            {
                Shell.Bundle = oldBundle; Set(nameof(Launcher.RunTask), null); Set(nameof(Launcher.RunFolder), null); Set(nameof(Launcher.RunBundle), null);
                Set(nameof(Launcher.ScopeNote), null); Set(nameof(Launcher.RunState), "idle"); l.RunMods.Clear();
                LauncherView.Search(null);                                     // Include some typed the mod's name in the search
                try { LauncherView.Fill(); } catch (InvalidOperationException) { }
            }
        });
        Assert.True(failed is null, "the Start tab did not build: " + failed);
        Assert.Equal("Review 3 clashes", main);
        Assert.True(again, "Check again is not shown");
        Assert.True(offered, "Include some is not offered: " + string.Join(" | ", words!));
        Assert.Contains("Tick OffMod to include it with OnMod, then choose Check again.", words!);
        Assert.DoesNotContain(words!, w => w.Contains("the main button checks", StringComparison.Ordinal));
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
        Assert.Equal("Stopping the scan and every check it started.", said[0]);
    }
}
