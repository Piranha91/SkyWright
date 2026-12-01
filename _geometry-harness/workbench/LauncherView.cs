using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Workbench;

/// <summary>The Start tab: the launcher's controls. Each one calls the same <see cref="Launcher"/>
/// method the matching <c>workbench_act</c> verb calls; a refusal shows its one sentence in the status line.
/// Probes are tiles in groups by family, each with a pill switch, its own Run and Abort, and while it runs a progress bar
/// and an ETA read from the run's own run log (never a made-up bar).</summary>
internal static class LauncherView
{
    static readonly ComboBox Mode = new() { ItemsSource = new[] { "free", "housecarl" }, SelectedIndex = 0, Width = 110, HorizontalAlignment = HorizontalAlignment.Left };
    static readonly TextBox Instance = new(), Output = new(), Work = new();
    static readonly ComboBox Profile = new() { IsEditable = true };
    static readonly StackPanel ModList = new(), ProbeGroups = new();
    static readonly TextBox ModSearch = new() { Width = 150, Margin = new Thickness(0, 0, 12, 0), ToolTip = "find a mod by name" };
    static readonly TextBlock ModCount = new() { VerticalAlignment = VerticalAlignment.Center, Foreground = Theme.Brush(Theme.Dim) };
    static readonly ScrollViewer ModScroll = new() { Content = ModList, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 320, Margin = new Thickness(2) };
    static readonly Dictionary<string, CheckBox> ModBoxes = new(StringComparer.OrdinalIgnoreCase);
    static string? _modsShown;
    static readonly TextBlock Status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    static readonly TextBlock Settings = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4), Foreground = Brushes.Salmon };
    static readonly TextBlock RunLine = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), Foreground = Theme.Brush(Theme.Dim) };
    // what the Work and Output Folders hold (DiskUse), read in the background when they change and every half minute
    static readonly TextBlock DiskLine = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), Foreground = Theme.Brush(Theme.Dim) };
    static int _diskTicks;
    static bool _diskReading;
    static void ReadDisk()
    {
        if (_diskReading) return;
        _diskReading = true;
        string? work = L.WorkFolder, output = L.Output;
        var ui = DiskLine.Dispatcher;
        Task.Run(() => DiskUse.Sentence(work, DiskUse.Measure(work), output, DiskUse.Measure(output)))
            .ContinueWith(t => ui.BeginInvoke(() =>
            {
                _diskReading = false;
                DiskLine.Text = t.IsCompletedSuccessfully ? t.Result : $"Disk: the folders' size could not be read ({t.Exception?.InnerException?.Message}).";
                DiskLine.Visibility = DiskLine.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            }));
    }
    static readonly TextBlock NotProbes = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 8, 4, 4), Foreground = Theme.Brush(Theme.Dim) };
    static readonly Button RunAll = new() { Content = "Run selected", Margin = new Thickness(4), FontWeight = FontWeights.SemiBold };
    static readonly Button AbortAll = new() { Content = "Abort run", Margin = new Thickness(4) };
    internal static readonly Button ContinueRun = new() { Content = "Continue scan", Margin = new Thickness(4),
        ToolTip = "Check the saved inputs and continue unfinished checks, with one more occlusion allowance; earlier results are retained." };
    // the one check a modder runs: always shown once a profile is loaded, greyed out with the reason in its tooltip
    static readonly Button FullCheck = new()
    {
        Content = new TextBlock { Text = "Check compatibility with my load order", TextWrapping = TextWrapping.Wrap },
        FontWeight = FontWeights.SemiBold, FontSize = 14, Padding = new Thickness(16, 8, 16, 8),
        Margin = new Thickness(0, 10, 0, 4), Background = Theme.Brush(Theme.AccentFill), Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left,
    };
    static readonly TextBlock FullCheckReason = new() { TextWrapping = TextWrapping.Wrap, Foreground = Theme.Brush(Theme.Dim), Visibility = Visibility.Collapsed };
    // when a new scan cannot start in this window: one sentence saying how to check again
    static readonly TextBlock BlockedNote = new() { TextWrapping = TextWrapping.Wrap, Foreground = Theme.Brush(Theme.Dim), Margin = new Thickness(0, 2, 0, 0), Visibility = Visibility.Collapsed };
    // finished: the second button beside "Review N clashes"
    static readonly Button CheckAgain = new()
    {
        Content = "Check again", FontWeight = FontWeights.SemiBold, FontSize = 14, Padding = new Thickness(16, 8, 16, 8),
        Margin = new Thickness(10, 10, 0, 4), HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed,
    };
    // at most two short lines under the button; everything else the page used to say is behind Details
    static readonly TextBlock Line1 = new() { TextWrapping = TextWrapping.Wrap, FontSize = 14, Margin = new Thickness(0, 8, 0, 0) };
    static readonly TextBlock Line2 = new() { TextWrapping = TextWrapping.Wrap, FontSize = 14, Margin = new Thickness(0, 4, 0, 0), Foreground = Theme.Brush(Theme.Dim) };
    static readonly TextBlock DetailsText = new() { TextWrapping = TextWrapping.Wrap, Foreground = Theme.Brush(Theme.Dim), Margin = new Thickness(12, 6, 0, 0), Visibility = Visibility.Collapsed };
    static bool _details;
    /// <summary>What the main button's last start said (the checks it runs, where its files go, what it left out): Details.</summary>
    static string? _started;
    static string? _lines;
    // when the page drew "Stop" for the scan going now, and the last press on the main button (a double click's second
    // press has ClickCount 2): Stop counts only for a single press after it was drawn
    static DateTime? _stopDrawnAt, _pressAt;
    static int _pressCount;
    static readonly StackPanel ModsSection = new() { Margin = new Thickness(0, 20, 0, 0), Visibility = Visibility.Collapsed };
    static readonly TextBlock ModsHeading = new() { FontWeight = FontWeights.SemiBold, FontSize = 16, Margin = new Thickness(0, 0, 0, 8),
        ToolTip = "Tick the mod to check, and any disabled mods to check together with it. As in MO2, the mod at the bottom wins. A disabled mod you tick is checked as if enabled; its plugins load last, where MO2 puts a newly enabled plugin." };
    static readonly CheckBox EnabledOnly = new() { Content = "enabled only", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), ToolTip = "hide the mods MO2 has switched off" };
    static readonly StackPanel RecentList = new();
    static readonly Button RunEvery = new() { Content = "Run all", Margin = new Thickness(4), ToolTip = "run every check that can run here, switched on or not" };
    /// <summary>The channel's heading (the owner's words), in the page's heading style; shown with the channel.</summary>
    internal const string ChannelTitle = "Conflict Detection Workflow";
    static readonly TextBlock ChannelHeading = new() { Text = ChannelTitle, FontWeight = FontWeights.SemiBold, FontSize = 16, Margin = new Thickness(0, 20, 0, 0) };
    static readonly Dictionary<string, Tile> Tiles = new(StringComparer.OrdinalIgnoreCase);
    static bool _filling;

    sealed record Tile(Ellipse Dot, TextBlock Line, ProgressBar Bar, TextBlock Eta, Button Run, Button Abort, ToggleButton Switch);

    static Launcher L => Shell.Launcher;

    /// <summary>Put a sentence in the status line (the restore at start says what it restored).</summary>
    internal static void Say(string s) => Status.Text = s;

    static void Try(Func<string> act) { try { Status.Text = act(); } catch (InvalidOperationException ex) { Status.Text = ex.Message; } Fill(); }

    // The tab is built once: its controls are static, and a second build would give them a second parent.
    static ScrollViewer? _built;

    internal static UIElement Build()
    {
        if (_built is not null) return _built;
        Button Browse(TextBox box, Action? after = null)
        {
            var b = new Button { Content = "Browse", Margin = new Thickness(4, 0, 0, 0) };
            b.Click += (_, _) =>
            {
                var d = new Microsoft.Win32.OpenFolderDialog { InitialDirectory = Directory.Exists(box.Text) ? box.Text : null };
                if (d.ShowDialog() == true) { box.Text = d.FolderName; after?.Invoke(); }
            };
            return b;
        }
        Instance.LostFocus += (_, _) => FillProfiles();
        var open = new Button { Content = "Open profile", Margin = new Thickness(4, 0, 0, 0) };
        open.Click += async (_, _) =>
        {
            try { Status.Text = await L.OpenProfileAsync((string)Mode.SelectedItem, Instance.Text, Profile.Text.Length > 0 ? Profile.Text : null, null); }
            catch (InvalidOperationException ex) { Status.Text = ex.Message; }
            Fill();
        };
        var setOut = new Button { Content = "Set", Margin = new Thickness(4, 0, 0, 0) };
        setOut.Click += (_, _) => Try(() => L.SetOutput(Output.Text));
        var setWork = new Button { Content = "Set", Margin = new Thickness(4, 0, 0, 0) };
        setWork.Click += (_, _) => Try(() => L.SetWorkFolder(Work.Text));
        RunAll.Click += (_, _) => Try(() => L.Run());
        RunEvery.Click += (_, _) => Try(() => L.RunAll());
        FullCheck.PreviewMouseLeftButtonDown += (_, e) => { _pressAt = DateTime.UtcNow; _pressCount = e.ClickCount; };
        FullCheck.Click += (_, _) => MainButton();
        CheckAgain.Click += (_, _) => Start();
        PipelineView.Switched = (id, on) => Try(() => L.SetSwitch(id, on));
        AbortAll.Click += (_, _) => Try(() => L.AbortRun());
        ContinueRun.Click += (_, _) => Try(() => L.Continue());
        Grid Row(string label, params UIElement[] els)
        {
            var r = new Grid { Margin = new Thickness(4, 2, 4, 2) };
            r.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            r.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            r.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
            var caption = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
            r.Children.Add(caption);
            for (int i = 0; i < els.Length; i++)
            {
                r.ColumnDefinitions.Add(new ColumnDefinition { Width = i == 0 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
                Grid.SetColumn(els[i], i + 1); r.Children.Add(els[i]);
            }
            System.Windows.Automation.AutomationProperties.SetLabeledBy(els[0], caption);
            r.SizeChanged += (_, _) =>
            {
                bool narrow = r.ActualWidth < 340;
                r.ColumnDefinitions[0].Width = new GridLength(narrow ? 0 : 90);
                Grid.SetColumnSpan(caption, narrow ? els.Length + 1 : 1);
                caption.Margin = new Thickness(0, 0, 0, narrow ? 4 : 0);
                foreach (var e in els) Grid.SetRow(e, narrow ? 1 : 0);
            };
            return r;
        }
        TextBlock Heading(string text, string? tip = null) =>
            new() { Text = text, FontWeight = FontWeights.SemiBold, FontSize = 16, Margin = new Thickness(0, 4, 0, 8), ToolTip = tip };
        // The tab is one task in order: load something, then (for an MO2 profile) tick a mod and check it. Explanations
        // sit in tooltips; the folders, the mode and the individual checks are under Advanced.
        var panel = new StackPanel { Background = Theme.Brush(Theme.Panel), Margin = new Thickness(16, 12, 16, 12) };
        panel.SetValue(TextElement.ForegroundProperty, Theme.Brush(Theme.Text));
        panel.Children.Add(Settings);
        panel.Children.Add(Heading("Load"));
        foreach (var c in LoadMenu.Choices)
        {
            var button = LoadMenu.Button(c, 280);
            button.SetBinding(FrameworkElement.MaxWidthProperty, new System.Windows.Data.Binding(nameof(FrameworkElement.ActualWidth)) { Source = panel });
            panel.Children.Add(button);
        }
        RecentList.Margin = new Thickness(0, 4, 0, 0);
        panel.Children.Add(RecentList);
        // the mods of the loaded profile and the one check a modder runs
        ModsSection.Children.Add(ModsHeading);
        var find = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        var findLabel = new TextBlock { Text = "Find", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        var search = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        search.Children.Add(findLabel); search.Children.Add(ModSearch);
        var filters = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        filters.Children.Add(EnabledOnly); filters.Children.Add(ModCount);
        find.Children.Add(search); find.Children.Add(filters);
        System.Windows.Automation.AutomationProperties.SetLabeledBy(ModSearch, findLabel);
        ModSearch.TextChanged += (_, _) => FilterMods();
        EnabledOnly.Click += (_, _) => FilterMods();
        ModsSection.Children.Add(find);
        ModsSection.Children.Add(new Border { BorderBrush = Theme.Brush(Theme.Line), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Child = ModScroll });
        var mainButtons = new WrapPanel();
        mainButtons.Children.Add(FullCheck); mainButtons.Children.Add(CheckAgain);
        ModsSection.Children.Add(mainButtons);
        ModsSection.Children.Add(FullCheckReason);
        ModsSection.Children.Add(BlockedNote);
        ModsSection.Children.Add(Line1);
        ModsSection.Children.Add(Line2);
        ModsSection.Children.Add(DetailsText);
        ModsSection.Children.Add(ChannelHeading);
        ModsSection.Children.Add(PipelineView.Element);
        panel.Children.Add(ModsSection);
        panel.Children.Add(Status);
        // everything else the launcher does, for whoever needs it
        var head = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        var buttons = new WrapPanel { Margin = new Thickness(-4, 4, 0, 0) };
        buttons.Children.Add(RunEvery); buttons.Children.Add(RunAll); buttons.Children.Add(ContinueRun); buttons.Children.Add(AbortAll);
        head.Children.Add(new TextBlock { Text = "Checks", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
                                          ToolTip = "each check on its own: switch the ones Run selected runs, or run one with its own Run" });
        head.Children.Add(buttons);
        var advanced = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        advanced.Children.Add(Row("Mode", Mode));
        advanced.Children.Add(Row("Instance", Instance, Browse(Instance, () => FillProfiles())));
        advanced.Children.Add(Row("Profile", Profile, open));
        advanced.Children.Add(Row("Output", Output, Browse(Output, () => Try(() => L.SetOutput(Output.Text))), setOut));
        advanced.Children.Add(Row("Work folder", Work, Browse(Work, () => Try(() => L.SetWorkFolder(Work.Text))), setWork));
        advanced.Children.Add(DiskLine);
        advanced.Children.Add(head);
        advanced.Children.Add(ProbeGroups);
        advanced.Children.Add(NotProbes);
        panel.Children.Add(new Expander { Header = "Advanced", Content = advanced, IsExpanded = false, Margin = new Thickness(0, 16, 0, 0),
                                          ToolTip = "the mode, the instance and profile fields, where patches and working files go, and each check on its own" });
        Mode.ToolTip = "free: open any MO2 instance; housecarl: the instance your houseCARL server manages";
        Output.ToolTip = "where SkyWright writes patch plugins";
        Work.ToolTip = "where SkyWright keeps its working files and run records";
        BuildTiles();
        // the run read again every second: each probe's progress from its own run record, and the whole run's line
        var tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        tick.Tick += (_, _) =>
        {
            // nothing to read while the page is not shown and no scan runs (a running scan still feeds the top strip)
            if (_built is { IsVisible: false } && L.RunTask is not { IsCompleted: false }) return;
            bool changed = Signature() != _seen;
            if (changed) Fill(); else Refresh();
            if (changed || ++_diskTicks % 30 == 0) ReadDisk();
        };
        tick.Start();
        var outer = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Background = Theme.Brush(Theme.Panel) };
        // the mod list scrolls on its own, at most about 40% of the tab, so the probes stay in view below it
        outer.SizeChanged += (_, _) => ModScroll.MaxHeight = Math.Max(160, outer.ActualHeight * 0.4);
        // a scroll the page did not make (the modder's wheel, bar or keys) stops the channel following the scan
        outer.ScrollChanged += (_, e) =>
        {
            if (e.OriginalSource == outer && e.VerticalChange != 0 && (DateTime.UtcNow - _autoScrollAt).TotalMilliseconds > 700) _follow = false;
        };
        return _built = outer;
    }

    /// <summary>One tile per probe, in a group box per family; checks that are not probes are said below in plain words.</summary>
    static void BuildTiles()
    {
        ProbeGroups.Children.Clear(); Tiles.Clear();
        IReadOnlyList<Launcher.RegistryCheck> reg;
        try { reg = Launcher.Registry(); }
        catch (InvalidOperationException ex) { ProbeGroups.Children.Add(new TextBlock { Text = ex.Message, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Salmon }); return; }
        foreach (var family in reg.Where(c => Launcher.ProbeKinds.Contains(c.Kind)).GroupBy(c => ProbeNames.Family(c.Id)))
        {
            var stack = new StackPanel();
            foreach (var c in family) stack.Children.Add(MakeTile(c));
            ProbeGroups.Children.Add(new GroupBox { Header = new TextBlock { Text = family.Key, FontWeight = FontWeights.SemiBold }, Content = stack });
        }
        var others = reg.Where(c => !Launcher.ProbeKinds.Contains(c.Kind)).ToList();
        NotProbes.Text = others.Count == 0 ? "" : "Not run from this tab: " +
            string.Join("; ", others.GroupBy(c => ProbeNames.NotAProbe(c.Kind)).Select(g => $"{string.Join(", ", g.Select(c => ProbeNames.Of(c.Id)))} ({(g.Key.StartsWith("is ") ? g.Key[3..] : g.Key)})")) + ".";
    }

    internal static Border MakeTile(Launcher.RegistryCheck c)
    {
        var id = c.Id;
        var dot = new Ellipse { Width = 10, Height = 10, Fill = Theme.Brush("#666666"), Margin = new Thickness(2, 6, 10, 0), VerticalAlignment = VerticalAlignment.Top };
        var name = new TextBlock { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        // the name, then its "?" help button on the same line (it wraps with the name on a narrow window)
        name.Inlines.Add(new Run(ProbeNames.Of(id)) { ToolTip = id });
        name.Inlines.Add(new InlineUIContainer(ProbeHelpPopup.Button(id)) { BaselineAlignment = BaselineAlignment.Center });
        var line = new TextBlock { Foreground = Theme.Brush(Theme.Dim), FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        var bar = new ProgressBar { Height = 6, Minimum = 0, Maximum = 100, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 4, 8, 0) };
        var eta = new TextBlock { Foreground = Theme.Brush(Theme.Dim), FontSize = 11, Margin = new Thickness(0, 2, 0, 0) };
        var run = new Button { Content = id == OcclusionRows.CheckId ? "Try search" : "Run", Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top };
        var abort = new Button { Content = "Abort", Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed };
        var sw = new ToggleButton { Style = (Style)Theme.Dark["Pill"], Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top, ToolTip = "include in Run selected" };
        System.Windows.Automation.AutomationProperties.SetName(sw, "include " + ProbeNames.Of(id) + " in Run selected");
        System.Windows.Automation.AutomationProperties.SetName(run, "run " + ProbeNames.Of(id));
        run.Click += (_, _) => Try(() => L.Run(new[] { id }));
        abort.Click += (_, _) => Try(() => L.AbortProbe(id));
        sw.Click += (_, _) =>
        {
            if (_filling) return;
            var want = L.Probes.Where(p => !L.AddedFor.ContainsKey(p)).ToList();
            if (sw.IsChecked == true) want.Add(id); else want.Remove(id);
            if (want.Count == 0) { L.Probes.Clear(); L.AddedFor.Clear(); Fill(); return; }
            Try(() => L.SelectProbes(want));
        };
        var text = new StackPanel();
        text.Children.Add(name); text.Children.Add(line); text.Children.Add(bar); text.Children.Add(eta);
        var grid = new Grid();
        foreach (var w in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto, GridLength.Auto })
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        void Put(UIElement e, int col) { Grid.SetColumn(e, col); grid.Children.Add(e); }
        Put(dot, 0); Put(text, 1); Put(run, 2); Put(abort, 3); Put(sw, 4);
        Tiles[id] = new Tile(dot, line, bar, eta, run, abort, sw);
        return new Border { Background = Theme.Brush(Theme.Tile), CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(2, 3, 2, 3), Child = grid };
    }

    /// <summary>The last few things loaded, under the Load buttons.</summary>
    static void FillRecent()
    {
        var recent = OpenBar.ReadRecent(OpenBar.RecentPath).Take(4).ToList();
        var key = string.Join("|", recent);
        if (RecentList.Tag as string == key) return;
        RecentList.Tag = key; RecentList.Children.Clear();
        if (recent.Count == 0) return;
        RecentList.Children.Add(new TextBlock { Text = "Recent", Foreground = Theme.Brush(Theme.Dim), Margin = new Thickness(0, 8, 0, 4) });
        foreach (var r in recent)
        {
            var button = LoadMenu.RecentButton(r, 280);
            button.SetBinding(FrameworkElement.MaxWidthProperty, new System.Windows.Data.Binding(nameof(FrameworkElement.ActualWidth)) { Source = RecentList });
            RecentList.Children.Add(button);
        }
    }

    /// <summary>The profile picker: the profiles folder of the instance typed or browsed to.</summary>
    internal static void FillProfiles(Launcher? launcher = null)
    {
        try { Profile.ItemsSource = Directory.Exists(Instance.Text) ? (launcher ?? L).ProfilesFor(Instance.Text) : Array.Empty<string>(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            SkyWright.Core.MemoryFailure.ThrowIfOutOfMemory(ex);
            Profile.ItemsSource = Array.Empty<string>();
            Say(ex.Message);
        }
    }

    static string? _seen;

    /// <summary>What the text fields and the mods list show; a change made through the state tools refills them.</summary>
    static string Signature() => string.Join("|", L.Instance, L.Profile, L.Output, L.WorkFolder, string.Join(",", L.Mods.Where(m => m.Selected).Select(m => m.Name)), L.Mods.Count);

    /// <summary>The mods as MO2 lists them: lowest priority at the top, the winning mod at the bottom, each separator above its mods.</summary>
    internal static IEnumerable<LauncherMod> InMo2Order(IEnumerable<LauncherMod> mods) => mods.OrderBy(m => m.Priority);

    internal static void Fill()
    {
        _seen = Signature();
        _filling = true;
        try
        {
            if (L.Instance is not null) { Instance.Text = L.Instance; FillProfiles(); Profile.Text = L.Profile ?? ""; }
            Output.Text = L.Output ?? Output.Text; Work.Text = L.WorkFolder ?? Work.Text;
            // the boxes are built once per opened profile (a large list is slow to rebuild); a tick only updates them
            var shown = $"{L.Instance}|{L.Profile}|{string.Join(",", L.Mods.Select(m => m.Name))}";
            if (shown != _modsShown)
            {
                _modsShown = shown;
                ModList.Children.Clear(); ModBoxes.Clear();
                // shown as MO2 shows it, lowest priority first and the winning mod last; each box selects by name, not position
                foreach (var m in InMo2Order(L.Mods))
                {
                    if (m.Separator) { ModList.Children.Add(new TextBlock { Text = "— " + m.Name[..^"_separator".Length] + " —", Tag = "separator", Margin = new Thickness(4, 4, 4, 0), Foreground = Theme.Brush(Theme.Dim) }); continue; }
                    var label = new TextBlock { Text = m.Name + (m.Unmanaged ? "  (unmanaged)" : m.Enabled ? "" : "  (disabled in MO2)") };
                    if (!m.Enabled && !m.Unmanaged) label.Foreground = Theme.Brush(Theme.Dim);
                    var cb = new CheckBox { Content = label, Tag = m.Name, IsEnabled = !m.Unmanaged, Margin = new Thickness(8, 1, 4, 1) };
                    var name = m.Name;
                    cb.Click += (_, _) => { if (_filling) return; Try(() => L.SelectMods(new[] { name }, cb.IsChecked == true ? "add" : "remove")); };
                    ModList.Children.Add(cb);
                    ModBoxes[m.Name] = cb;
                }
                FilterMods();
            }
            foreach (var m in L.Mods) if (ModBoxes.TryGetValue(m.Name, out var box)) box.IsChecked = m.Selected;
            ModsSection.Visibility = L.Instance is not null && L.Mods.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            ModsHeading.Text = L.Profile is { } pn ? $"Mods in {pn}" : "Mods";
            FillRecent();
            int sel = L.Mods.Count(m => m.Selected), off = L.Mods.Count(m => m.Selected && !m.Enabled);
            ModCount.Text = $"{sel} ticked" + (off > 0 ? $", {off} disabled in MO2" : "");
            Refresh();
        }
        finally { _filling = false; }
    }

    /// <summary>Show only the mods whose name holds the search text (any case); a tick is kept on a hidden mod, and the
    /// selected count beside the box still counts it. Separators show only while no filter is typed.</summary>
    internal static string Search(string? text)
    {
        ModSearch.Text = text ?? "";
        FilterMods();
        int shown = ModBoxes.Values.Count(b => b.Visibility == Visibility.Visible);
        return ModSearch.Text.Length == 0 ? "the mod list shows every mod" : $"{shown} mod(s) match '{ModSearch.Text}'";
    }

    static void FilterMods()
    {
        var q = ModSearch.Text.Trim();
        foreach (var e in ModList.Children.OfType<FrameworkElement>())
        {
            bool show = q.Length == 0 || (e.Tag is string n && n != "separator" && n.Contains(q, StringComparison.OrdinalIgnoreCase));
            if (EnabledOnly.IsChecked == true && e is CheckBox { Tag: string mod } && L.Mods.FirstOrDefault(m => m.Name == mod) is { Enabled: false }) show = false;
            e.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>The main button: Stop while a scan runs (Advanced's Abort), "Review N clashes" once one has finished with
    /// clashes (the Conflicts tab), else start a scan of the checks switched on below.</summary>
    static void MainButton()
    {
        if (L.RunTask is { IsCompleted: false })
        {
            // Stop counts only for a single press made after the page drew "Stop" for this scan
            if (!StartPage.StopClickCounts(_stopDrawnAt, _pressAt ?? DateTime.UtcNow, _pressAt is null ? 1 : _pressCount)) { _pressAt = null; return; }
            _pressAt = null;
            Try(() => L.Main(seenStop: true));
            Status.Text = "";                                        // the line under the button says the scan was stopped
            return;
        }
        _pressAt = null;
        if (L.RunState == "done" && Clashes() is { Total: > 0 })
        {
            try { Status.Text = Shell.ShowTab("Conflicts"); } catch (InvalidOperationException ex) { Status.Text = ex.Message; }
            return;
        }
        Start();
    }

    /// <summary>Start a scan of the switched-on checks; what the start says goes behind Details, a refusal stays in view.</summary>
    static void Start()
    {
        try
        {
            L.RunChecked();
            Status.Text = "";
            // the page's own sentence for Details, for this scan only
            _started = $"This scan runs {L.RunChecks.Count} check{(L.RunChecks.Count == 1 ? "" : "s")} on {L.ScanMod ?? "the selected mod"}; its files are in {L.RunFolder}.";
            _startedFolder = L.RunFolder;
        }
        catch (InvalidOperationException ex) { Status.Text = ex.Message; }
        Fill();
    }

    static string? _startedFolder, _followFolder;
    // the channel follows the scan (into view at the start, then the running check) until the modder scrolls by hand
    static bool _follow;
    static DateTime _autoScrollAt;
    static string? _followed;

    /// <summary>Bring the channel into view when a scan starts, and the running check's tube as the scan moves on, unless the
    /// modder has scrolled by hand since the start.</summary>
    static void FollowChannel(bool start = false)
    {
        if (!_follow || _built is not { IsVisible: true } outer) return;
        var target = start ? null : PipelineView.Running();
        if (!start && (target is null || target == _followed)) return;
        _followed = start ? null : target;
        outer.Dispatcher.BeginInvoke(() =>
        {
            if (!_follow) return;
            _autoScrollAt = DateTime.UtcNow;
            var el = (FrameworkElement)PipelineView.Element;
            if (start || PipelineView.TubeElement(target!) is not { } tube)
                // the channel's top: the main button and the lines just above it stay as close as the window allows
                el.BringIntoView(new Rect(0, -120, Math.Max(1, el.ActualWidth), Math.Min(el.ActualHeight + 120, Math.Max(200, outer.ViewportHeight))));
            else tube.BringIntoView(new Rect(0, -40, Math.Max(1, tube.ActualWidth), tube.ActualHeight + 80));
        }, DispatcherPriority.Loaded);
    }

    static StartPage.Buttons Buttons(bool running, bool done, int clashes, bool one, string? blocked) => StartPage.For(running, done, clashes, one, blocked);

    /// <summary>Clashes to review per check, from the scan's results when they are the ones open; null otherwise.</summary>
    static (Dictionary<string, int> Per, int Total)? Clashes()
    {
        if (L.RunBundle is not { } rb || Shell.Bundle is not { } ob
            || !string.Equals(System.IO.Path.GetFullPath(ob.Dir), System.IO.Path.GetFullPath(rb), StringComparison.OrdinalIgnoreCase)) return null;
        var per = ob.Checks.Where(c => c.State == "ran" && c.Rows is not null).ToDictionary(c => c.CheckId, c => c.Rows!.Value, StringComparer.OrdinalIgnoreCase);
        return (per, per.Values.Sum());
    }

    static Hyperlink Link(string text, Action act)
    {
        var h = new Hyperlink(new Run(text)) { Foreground = Theme.Brush("#6FA8FF") };
        h.Click += (_, _) => act();
        return h;
    }

    /// <summary>The scan's part of the page: the main button's words, the two short lines, Details, the channel and the top
    /// strip. Lines are rebuilt only when their words change, so a link is not replaced under the pointer.</summary>
    static void ShowScan(bool running, bool one)
    {
        var mod = L.ScanMod ?? "the selected mod";
        PipeModel m;
        var clashes = L.RunState == "done" ? Clashes() : null;
        try { m = L.Pipeline(clashes?.Per); }
        catch (InvalidOperationException ex) { Line1.Text = ex.Message; return; }
        bool done = !running && L.RunState == "done";
        var b = Buttons(running, done, clashes?.Total ?? 0, one, running ? null : L.RunBlocker?.Invoke());
        if ((FullCheck.Content as TextBlock)?.Text != b.Main)
        {
            FullCheck.Content = new TextBlock { Text = b.Main, TextWrapping = TextWrapping.Wrap };
            // "Stop" counts as drawn once the dispatcher has rendered it (ContextIdle runs after the render pass)
            _stopDrawnAt = null;
            if (running) FullCheck.Dispatcher.BeginInvoke(() => { if (L.RunTask is { IsCompleted: false }) _stopDrawnAt = DateTime.UtcNow; }, DispatcherPriority.ContextIdle);
        }
        FullCheck.Background = Theme.Brush(running ? Theme.Tile : Theme.AccentFill);
        FullCheck.IsEnabled = b.MainEnabled;
        if (b.Tip is not null) FullCheck.ToolTip = b.Tip;
        CheckAgain.Visibility = b.CheckAgain ? Visibility.Visible : Visibility.Collapsed;
        BlockedNote.Text = b.Note ?? "";
        BlockedNote.Visibility = b.Note is null ? Visibility.Collapsed : Visibility.Visible;
        // the lines: before, while scanning, finished, stopped, failed
        string? first = null, second = null; bool details = true, include = false;
        var scope = ScanPipeline.Scope(L.ScopeNote);
        if (running)
        {
            int mods = L.ScanMods.Count;
            (first, second) = ScanPipeline.ScanLines(mod, scope, mods);
            first ??= m.Phase == "preparing" ? $"Reading what {mod} {(mods > 1 ? "change" : "changes")}." : null;
            include = second is not null;
        }
        else if (done)
        {
            int withClashes = clashes?.Per.Count(kv => kv.Value > 0) ?? m.Checks.Count(c => c.Result == "found something");
            first = clashes is { } cl ? ScanPipeline.DoneLine(mod, withClashes, cl.Total)
                : withClashes == 0 ? $"No check found anything between {mod} and your load order." : $"{withClashes} check{(withClashes == 1 ? "" : "s")} found something between {mod} and your load order.";
        }
        else if (L.RunState == "aborted") first = $"You stopped the scan after {m.Done} of {m.Planned} checks; the button starts a new one.";
        else if (L.RunState == "refused") first = StartPage.FailedLine;
        else if (one) { first = StartPage.ReadyLine(L.Mods.Count(x => x.Selected)); details = false; }
        string key = $"{first}|{second}|{details}|{include}";
        if (key != _lines)
        {
            _lines = key;
            Line1.Inlines.Clear(); Line2.Inlines.Clear();
            if (first is not null)
            {
                Line1.Inlines.Add(new Run(first));
                if (details) { Line1.Inlines.Add(new Run("  ")); Line1.Inlines.Add(Link("Details", () => { _details = !_details; Fill(); })); }
            }
            if (second is not null)
            {
                Line2.Inlines.Add(new Run(second));
                if (include) { Line2.Inlines.Add(new Run("  ")); Line2.Inlines.Add(Link("Include some", IncludeSome)); }
            }
        }
        Line1.Visibility = first is null ? Visibility.Collapsed : Visibility.Visible;
        Line2.Visibility = second is null ? Visibility.Collapsed : Visibility.Visible;
        // Details: what the page no longer says on its face, and the scan's own log
        var said = new List<string>();
        if (L.PrepNote is { } pn) said.Add(char.ToUpperInvariant(pn[0]) + pn[1..] + ".");
        if (L.ScopeNote is { } sn) said.Add(sn);
        if (running) said.Add("Now: " + ScanPipeline.TopLine(m) + ".");
        // the start sentence only for the scan the main button started (not one started from Advanced)
        if (_started is { } st && _startedFolder == L.RunFolder) said.Add(st);
        if (!running && L.RunState == "refused" && L.RunRefusal is { } why) said.Add("What the scan said when it stopped: " + why);
        else if (!running && RunLine.Text.Length > 0) said.Add(RunLine.Text);
        if (L.ScanLog is { } log) said.Add("The scan's whole output is in " + log + ".");
        DetailsText.Text = string.Join(Environment.NewLine + Environment.NewLine, said);
        DetailsText.Visibility = _details && details && first is not null && said.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        PipelineView.Show(m, mod, L.Usual);
        // a scan just started (from the main button, Advanced or the state tools): the channel comes into view and follows it
        if (running && L.RunFolder != _followFolder) { _followFolder = L.RunFolder; _follow = true; FollowChannel(start: true); }
        else if (running) FollowChannel(); else _follow = false;
        PipelineView.Element.Visibility = one || running || L.RunFolder is not null ? Visibility.Visible : Visibility.Collapsed;
        ChannelHeading.Visibility = PipelineView.Element.Visibility;
        // the top strip: checks finished of checks planned, and the scan's time since it started
        if (running) Loading.Set("run", ScanPipeline.TopLine(m), ScanPipeline.Bar(m));
        else if (done && m.Phase == "done") Loading.Set("run", ScanPipeline.TopLine(m), 1);
        // a stopped or failed scan keeps its line (where it stopped, and its time, which no longer moves)
        else if (L.RunFolder is not null && m.Phase is "stopped" or "failed" && L.RunState is "aborted" or "refused") Loading.Set("run", ScanPipeline.TopLine(m), ScanPipeline.Bar(m));
        else Loading.Clear("run");
    }

    /// <summary>Include some: the disabled mods that also edit the scanned cells are ticked in the mod list, as the scope
    /// line's "tick it to test them together" says. The list shows every mod (enabled only off) and the named ones are
    /// found for the modder to tick; nothing is ticked for them.</summary>
    static void IncludeSome()
    {
        var named = ScanPipeline.Scope(L.ScopeNote)?.DisabledNamed ?? [];
        EnabledOnly.IsChecked = false;
        ModSearch.Text = named.Count == 1 ? named[0] : "";
        FilterMods();
        ModScroll.BringIntoView();
        Status.Text = StartPage.IncludeLine(L.ScanMod ?? "the mod", named);
    }

    /// <summary>Each tile's switch, reason, dot, progress, ETA and buttons, from the launcher's state now.</summary>
    static void Refresh()
    {
        bool was = _filling; _filling = true;
        try
        {
            Settings.Text = L.SettingsNote ?? "";
            Settings.Visibility = L.SettingsNote is null ? Visibility.Collapsed : Visibility.Visible;
            bool running = L.RunTask is { IsCompleted: false };
            RunAll.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
            RunEvery.Visibility = RunAll.Visibility;
            var ticked = L.Mods.Where(m => m.Selected).ToList();
            // every ticked mod, enabled or disabled, is checked together (the owner's option A for Include some)
            bool one = StartPage.CanStart(ticked.Count, L.Instance is not null);
            FullCheck.IsEnabled = one || running;
            ToolTipService.SetShowOnDisabled(FullCheck, true);
            int off = ticked.Count(t => !t.Enabled);
            FullCheck.ToolTip = running ? "stop the scan: every check it started is stopped"
                : ticked.Count == 0 ? "tick the mod you want to check"
                : $"checks {Launcher.Phrase(ticked.OrderBy(t => t.TickOrder).Select(t => t.Name).ToList())}{(off == 0 ? "" : ticked.Count == 1 ? " (disabled in MO2, checked as if enabled)" : $" together ({off} disabled in MO2, checked as if enabled)")} against every mod enabled in this profile, with every check switched on below";
            FullCheckReason.Text = one || running ? "" : (string)FullCheck.ToolTip;
            FullCheckReason.Visibility = one || running ? Visibility.Collapsed : Visibility.Visible;
            AbortAll.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            ContinueRun.Visibility = L.CanContinue ? Visibility.Visible : Visibility.Collapsed;
            RunLine.Text = L.RunState switch
            {
                "running" => (L.PipelineLine() ?? "running: " + (L.RunLine ?? "started")) + (L.PrepNote is { } pn ? Environment.NewLine + pn : "") + (L.ScopeNote is { } sn ? Environment.NewLine + sn : ""),
                "refused" => L.RunRefusal ?? "",
                "aborted" => L.RunRefusal ?? "aborted",
                "done" => (L.CanContinue ? "partial results: " : "done: ") + (L.RunTally is { } tl ? tl + "; " : "") + "the results are open in the Conflicts tab" + (L.RunBundle is { } b ? $" ({b})" : "") + (L.PrepNote is { } pd ? Environment.NewLine + pd : "") + (L.ScopeNote is { } sd ? Environment.NewLine + sd : ""),
                _ => "",
            };
            RunLine.Visibility = RunLine.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            ShowScan(running, one);
            foreach (var c in Launcher.Registry().Where(c => Launcher.ProbeKinds.Contains(c.Kind)))
            {
                if (!Tiles.TryGetValue(c.Id, out var t)) continue;
                var why = L.WhyNotHere(c);
                t.Switch.IsChecked = L.Probes.Contains(c.Id);
                t.Switch.IsEnabled = why is null && !running;
                var p = L.RunChecks.Contains(c.Id) ? L.ProgressOf(c.Id) : new ProbeProgress("idle", null, "", null);
                bool active = running && p.State is "running" or "waiting";
                // a button that cannot be used now is not shown: Run while nothing runs on a probe that can run here, Abort while it runs
                t.Run.Visibility = !running && why is null && L.Instance is not null ? Visibility.Visible : Visibility.Collapsed;
                t.Abort.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
                t.Line.Text = p.State == "idle"
                    ? (why ?? (L.AddedFor.TryGetValue(c.Id, out var f) ? $"added: {f}" : ProbeNames.Says(c.Id) is { Length: > 0 } says ? says : c.Title))
                    : p.Line;
                if (c.Id == OcclusionRows.CheckId && p.State != "idle") t.Line.Text += "; experimental — possible witnesses only; game behavior is not confirmed";
                t.Bar.Visibility = p.Fraction is not null && p.State is "running" or "done" ? Visibility.Visible : Visibility.Collapsed;
                t.Bar.Value = (p.Fraction ?? 0) * 100;
                t.Eta.Text = p.Eta ?? "";
                t.Eta.Visibility = p.Eta is null ? Visibility.Collapsed : Visibility.Visible;
                t.Dot.Fill = Theme.Brush(p.State switch
                {
                    "running" => "#FFB300", "waiting" => "#B0B0B0", "done" => "#4CAF50", "failed" or "aborted" => "#E57373",
                    _ => why is not null ? "#4A4A4A" : L.Probes.Contains(c.Id) ? "#4CAF50" : "#777777",
                });
            }
        }
        finally { _filling = was; }
    }
}

/// <summary>The Start page's rules that need no window: what the buttons offer in each state, and which click on Stop
/// counts. Kept apart from the view so tests can ask them without building controls.</summary>
internal static class StartPage
{
    /// <summary>The buttons in one state: the main button's words, whether it can be pressed and why not (its tooltip; null
    /// keeps the usual one), whether "Check again" shows, and the one sentence under them when a new scan cannot start in
    /// this window (<c>blocked</c>: the launcher's reason, or null).</summary>
    internal sealed record Buttons(string Main, bool MainEnabled, string? Tip, bool CheckAgain, string? Note);

    /// <summary>Said under the buttons, and the main button's tooltip, when this window cannot start another scan: one
    /// window keeps one set of results open (the launcher's RunBlocker), so a new scan needs SkyWright started again.</summary>
    internal const string AgainNote = "To check again, close SkyWright and open it again; this window keeps this scan's results open.";
    internal const string ScanNote = "To start a scan, close SkyWright and open it again; this window has results open.";
    /// <summary>The failed state's one sentence; what the scan itself said is behind Details with its log.</summary>
    internal const string FailedLine = "The scan stopped before it finished; Details has what it said and its log, and the button starts a new scan.";

    /// <summary>What Include some says: tick the disabled mods to check together with the scan's mod; the main button checks
    /// mods is a scan started from Advanced (Run all) with them ticked; the scan's named ones are listed.</summary>
    internal static string IncludeLine(string mod, IReadOnlyList<string> named) => named.Count == 0
        ? $"Tick the disabled mods to check together with {mod}; the main button checks every ticked mod together."
        : $"Tick {string.Join(", ", named)} to check {(named.Count == 1 ? "it" : "them")} together with {mod}; the main button checks every ticked mod together.";

    /// <summary>Whether the main button can start a scan: a profile is open and at least one mod is ticked. Every ticked mod
    /// is checked together, enabled or disabled (the scan compares the load order without them against it with them all on).</summary>
    internal static bool CanStart(int ticked, bool instance) => ticked >= 1 && instance;

    /// <summary>The line under the main button before a scan.</summary>
    internal static string ReadyLine(int ticked) => ticked > 1
        ? $"Every check runs on the {ticked} ticked mods unless you switch it off below."
        : "Every check runs unless you switch it off below.";

    internal const string BlockedTip ="This window keeps a scan's results open, so a new scan needs SkyWright closed and opened again.";

    internal static Buttons For(bool running, bool done, int clashes, bool one, string? blocked)
    {
        bool review = done && clashes > 0;
        string main = running ? "Stop" : review ? $"Review {clashes.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} clash{(clashes == 1 ? "" : "es")}" : "Check compatibility with my load order";
        // a window that keeps results open cannot start another scan (one scene per window): no button offers one
        if (!running && blocked is not null)
            return review ? new Buttons(main, true, null, false, done ? AgainNote : ScanNote)
                          : new Buttons(main, false, BlockedTip, false, done ? AgainNote : ScanNote);
        return new Buttons(main, one || running, null, review, null);
    }

    /// <summary>Whether a click on Stop counts: only a single click whose press began after the page drew "Stop" for the
    /// scan going now (the second click of a double click, or a click queued while the scan started, does not).</summary>
    internal static bool StopClickCounts(DateTime? stopDrawnAt, DateTime pressAt, int clickCount) =>
        stopDrawnAt is { } drawn && pressAt > drawn && clickCount == 1;
}
