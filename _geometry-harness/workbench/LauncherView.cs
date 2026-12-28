using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;

namespace Workbench;

/// <summary>The Start tab: the launcher's controls. Each one calls the same <see cref="Launcher"/>
/// method the matching <c>workbench_act</c> verb calls; a refusal shows its one sentence in the status line.
/// The checks are one channel (PipelineView): a switch per check before a scan, a right-click to run one alone, its
/// description as its tooltip, and while a scan runs each check's level read from its own run records (never a made-up
/// bar). The settings are on the Settings tab.</summary>
internal static class LauncherView
{
    static readonly ComboBox Mode = new()
    {
        ItemsSource = new[]
        {
            new ComboBoxItem { Content = "MO2 instance folder", Tag = "free" },
            new ComboBoxItem { Content = "Connected houseCARL instance", Tag = "housecarl" },
        },
        SelectedValuePath = "Tag", SelectedIndex = 0, MinWidth = 132, HorizontalAlignment = HorizontalAlignment.Left,
    };
    static readonly TextBox Instance = new(), Output = new(), Work = new();
    static readonly ComboBox Profile = new() { IsEditable = true };
    static readonly StackPanel ModList = new();
    static readonly TextBox ModSearch = new() { Width = 150, Margin = new Thickness(0, 0, 12, 0), ToolTip = "find a mod by name" };
    static readonly TextBlock ModCount = new() { VerticalAlignment = VerticalAlignment.Center, Foreground = Theme.Brush(Theme.Dim) };
    static readonly ScrollViewer ModScroll = new() { Content = ModList, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Height = 320, Margin = new Thickness(2) };
    static readonly Dictionary<string, CheckBox> ModBoxes = new(StringComparer.OrdinalIgnoreCase);
    // item 59: each plugin's own box under a mod with more than one, and each such mod's plugin list with its arrow
    static readonly Dictionary<(string Mod, string Plugin), CheckBox> PluginBoxes = new();
    static readonly Dictionary<string, (System.Windows.Controls.Primitives.ToggleButton Arrow, FrameworkElement List)> Expanders = new(StringComparer.OrdinalIgnoreCase);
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
                DiskLine.Text = t.IsCompletedSuccessfully ? t.Result : $"Couldn't read the folder sizes ({t.Exception?.InnerException?.Message}).";
                DiskLine.Visibility = DiskLine.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            }));
    }
    // beside the main button, only while the last scan left the search for wrongly hidden objects unfinished and no scene
    // holds the window (Launcher.CanContinueHere)
    internal static readonly Button ContinueRun = new()
    {
        Content = new TextBlock { Text = "Continue occlusion search", TextWrapping = TextWrapping.Wrap },
        FontSize = 14, Padding = new Thickness(16, 8, 16, 8), Margin = new Thickness(10, 10, 0, 4), HorizontalAlignment = HorizontalAlignment.Left,
        Visibility = Visibility.Collapsed,
        ToolTip = "Keep earlier results and search more viewpoints for disappearing objects.",
    };
    // the one check a modder runs: always shown once a profile is loaded, greyed out with the reason in its tooltip
    internal static readonly Button FullCheck = new()
    {
        Content = new TextBlock { Text = "Check load order", TextWrapping = TextWrapping.Wrap },
        FontWeight = FontWeights.SemiBold, FontSize = 14, Padding = new Thickness(16, 8, 16, 8),
        Margin = new Thickness(0, 10, 0, 4), Background = Theme.Brush(Theme.AccentFill), Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left,
    };
    // what a scan reports (items 61 (a) and 49), beside the scan button; with results open it lists them in the choice at once
    static readonly CheckBox MotionCacheBox = new()
    {
        Content = "Reuse motion calculations between scans",
        Margin = new Thickness(4, 6, 0, 6),
        ToolTip = "Keep up to 512 MiB of motion results in your local profile. Turning this off skips reads and writes. The same checks still run."
    };
    internal static readonly ComboBox ReportBox = new()
    {
        Margin = new Thickness(0, 10, 0, 4), VerticalAlignment = VerticalAlignment.Center, MinWidth = 230,
        ItemsSource = new[] { ReportMode.LoadOrder, ReportMode.Everything }.Select(m => new ComboBoxItem { Content = ReportChoice.Words(m), Tag = m, ToolTip = ReportChoice.Tip(m) }).ToList(),
    };
    static readonly TextBlock FullCheckReason = new() { TextWrapping = TextWrapping.Wrap, Foreground = Theme.Brush(Theme.Dim), Visibility = Visibility.Collapsed };
    // when a new scan cannot start in this window: one sentence saying how to check again
    static readonly TextBlock BlockedNote = new() { TextWrapping = TextWrapping.Wrap, Foreground = Theme.Brush(Theme.Dim), Margin = new Thickness(0, 2, 0, 0), Visibility = Visibility.Collapsed };
    // finished: the second button beside "Review N clashes"
    internal static readonly Button CheckAgain = new()
    {
        Content = "Check again", FontWeight = FontWeights.SemiBold, FontSize = 14, Padding = new Thickness(16, 8, 16, 8),
        Margin = new Thickness(10, 10, 0, 4), HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed,
    };
    // the comparison of the next scan's NPC warnings with the open scan's: off until the modder ticks it, for one scan
    internal static readonly CheckBox CompareBox = new() { Content = EarlierNpcScan.Label, Margin = new Thickness(4, 6, 0, 0) };
    internal static readonly TextBlock CompareLine = new() { TextWrapping = TextWrapping.Wrap, Foreground = Theme.Brush(Theme.Dim), Margin = new Thickness(24, 2, 0, 0) };
    // at most two short lines under the button; everything else the page used to say is behind Details
    static readonly TextBlock Line1 = new() { TextWrapping = TextWrapping.Wrap, FontSize = 14, Margin = new Thickness(0, 8, 0, 0) };
    internal static readonly TextBlock Line2 = new() { TextWrapping = TextWrapping.Wrap, FontSize = 14, Margin = new Thickness(0, 4, 0, 0), Foreground = Theme.Brush(Theme.Dim) };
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
        ToolTip = "The scan treats ticked, disabled mods as enabled and loads their plugins last. Your MO2 profile stays as it is." };
    // what was loaded, kept in view while the profile is open (the modder's proof that Load did something)
    static readonly TextBlock ProfileLine = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8), Foreground = Theme.Brush("#7BC47F") };
    static readonly CheckBox EnabledOnly = new() { Content = "Enabled only", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), ToolTip = "Show only mods enabled in MO2" };
    static readonly TextBlock EmptyProfile = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    static readonly StackPanel RecentList = new();
    static readonly Expander LoadSources = new() { Header = "Load", IsExpanded = true, Foreground = Theme.Brush(Theme.Text) };
    /// <summary>The channel's heading (the owner's words), in the page's heading style; shown with the channel.</summary>
    internal const string ChannelTitle = "Scan checks";
    static readonly TextBlock ChannelHeading = new() { Text = ChannelTitle, FontWeight = FontWeights.SemiBold, FontSize = 16, Margin = new Thickness(0, 20, 0, 0) };
    static bool _filling;
    static bool _syncingReport;   // the page setting the report choice to the launcher's (not the modder choosing)
    // under Details: a link per check the registry lets a modder try on its own though no scan runs it
    static readonly TextBlock DetailsTry = new() { TextWrapping = TextWrapping.Wrap, Foreground = Theme.Brush(Theme.Dim), Margin = new Thickness(12, 6, 0, 0), Visibility = Visibility.Collapsed };

    static Launcher L => Shell.Launcher;

    /// <summary>Put a sentence in the status line (the restore at start says what it restored).</summary>
    /// <summary>The Start line; <paramref name="detail"/>, when given, is its tooltip (the line stays one short sentence).</summary>
    internal static void Say(string s, string? detail = null) { Status.Text = s; Status.ToolTip = detail; }

    // the Settings tab's Dragon landing markers list (item 39)
    static readonly ComboBox DragonBox = new() { MinWidth = 200, HorizontalAlignment = HorizontalAlignment.Left };
    static bool _fillingDragon;

    static void ShowDragonChoice()
    {
        _fillingDragon = true;
        try { DragonBox.SelectedIndex = DragonLandingChoice.Items.ToList().FindIndex(i => i.Choice == DragonLandingChoice.Current); }
        finally { _fillingDragon = false; }
    }

    /// <summary>Choose what dragon landing markers are drawn as (the Settings tab's list, the script's dragon step): the
    /// shown scene redraws its Markers layer only, and the choice is remembered with the view's weather. One sentence back.</summary>
    internal static KeptNote ChooseDragonLanding(DragonLanding choice)
    {
        DragonLandingChoice.Set(choice);
        var kept = Shell.Launcher.RememberView("this choice");
        if (DragonBox.IsLoaded) ShowDragonChoice();
        return Launcher.AndKept(Shell.Current is { } h ? h.SetDragonLanding(choice)
            : $"Dragon landing markers will be drawn as {(choice == DragonLanding.Dragon ? "the dragon model" : "the Creation Kit's landing pad")}.", kept);
    }

    // the Settings tab's navmesh comparison colours (item 48)
    static readonly ComboBox NavBox = new() { MinWidth = 200, HorizontalAlignment = HorizontalAlignment.Left };
    static bool _fillingNav;
    static readonly TextBlock NavSays = PathBox.Note();

    static void ShowNavChoice()
    {
        _fillingNav = true;
        try { NavBox.SelectedIndex = NavColours.Presets.ToList().IndexOf(NavColours.Current); }
        finally { _fillingNav = false; }
    }

    /// <summary>Choose the colours a navmesh row's two versions are drawn in: remembered with the view's weather, and a shown
    /// comparison redrawn. One sentence back.</summary>
    internal static KeptNote ChooseNavColours(NavColours.Preset p)
    {
        NavColours.Set(p);
        var kept = Shell.Launcher.RememberView("this choice");
        if (NavBox.IsLoaded) ShowNavChoice();
        return Launcher.AndKept(Shell.Current is { } h ? h.SetNavColours(p) : $"Navmesh versions will be drawn in {p.FirstName} and {p.SecondName}.", kept);
    }

    static void Try(Func<string> act) { try { Say(act()); } catch (InvalidOperationException ex) { Say(ex.Message); } Fill(); }
    // the Settings tab: the Mod Organizer 2 fields, the folders and the editing switches; what each control did is said in
    // the line under it (item 41), not at the bottom of the tab
    static readonly TextBlock ProfileSays = PathBox.Note(), OutputSays = PathBox.Note(), WorkSays = PathBox.Note(), DragonSays = PathBox.Note();
    /// <summary>The line under the Output and the Work Folder box (what a test reads).</summary>
    internal static TextBlock OutputLine => OutputSays;
    /// <summary>SC-7: the Open profile line (what a test reads), and what it says first of a profile open but not kept.</summary>
    internal static TextBlock OpenProfileLine => ProfileSays;
    internal const string ProfileOpen = "Profile open.";
    internal static TextBlock WorkLine => WorkSays;
    // the folders the boxes last showed from the launcher: a box is refilled only when that changes, so a refused or
    // unapplied edit stays in the box to be corrected
    static string? _outShown, _workShown;
    static bool _workChosenShown;
    // the Work Folder's default, greyed inside its box while the box is empty (correction A2)
    internal static readonly TextBlock WorkHint = new();

    /// <summary>Apply the Output or Work box as Enter does, saying the result under it (Browse, and the state tools' press).</summary>
    static string ApplyOutput() { var said = PathBox.Apply(Output.Text, OutputSays, t => L.SetOutput(t), () => L.KeptFor("output")); Fill(); return said; }
    static string ApplyWork() { var said = PathBox.Apply(Work.Text, WorkSays, t => L.SetWorkFolder(t), () => L.KeptFor("workFolder")); Fill(); return said; }
    static ScrollViewer? _settings;

    /// <summary>The Settings tab's content (built with the Start page, whose fields it shares).</summary>
    internal static UIElement BuildSettings() { Build(); return _settings!; }

    // The tab is built once: its controls are static, and a second build would give them a second parent.
    static ScrollViewer? _built;

    internal static UIElement Build()
    {
        if (_built is not null) return _built;
        Button Browse(string folder, TextBox box, Action? after = null)
        {
            var b = new Button { Content = "Browse", Margin = new Thickness(4, 0, 0, 0) };
            System.Windows.Automation.AutomationProperties.SetName(b, "Browse for " + folder);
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
            try
            {
                var said = Callout.Sentence(await L.OpenProfileAsync((string)Mode.SelectedValue, Instance.Text, Profile.Text.Length > 0 ? Profile.Text : null, null));
                // SC-7, RS1c-2: no tick for a profile choice not kept; the line follows the settings save's one fact
                PathBox.Live(ProfileSays, () => L.KeptFor("profile") is { } k
                    ? (ProfileOpen + " " + Callout.Sentence(k.Line), Theme.HeldBack, said + "\n\n" + k.More)
                    : ("\u2714 " + said, "#7BC47F", null));
            }
            catch (InvalidOperationException ex) { PathBox.Say(ProfileSays, Callout.Sentence(ex.Message), "#F28B82"); }
            Fill();
        };
        // item 41: the folder boxes apply on Enter and on leaving them; no Set button
        PathBox.Wire(Output, OutputSays, () => L.Output, t => L.SetOutput(t), Fill, () => L.KeptFor("output"));
        PathBox.Wire(Work, WorkSays, () => L.WorkFolderChosen ? L.WorkFolder : "", t => L.SetWorkFolder(t), Fill, () => L.KeptFor("workFolder"));
        FullCheck.PreviewMouseLeftButtonDown += (_, e) => { _pressAt = DateTime.UtcNow; _pressCount = e.ClickCount; };
        FullCheck.Click += (_, _) => MainButton();
        CheckAgain.Click += (_, _) => Start(CheckAgain);
        CompareBox.Click += (_, _) => { L.CompareWith = CompareBox.IsChecked == true ? EarlierNow().Scan : null; Refresh(); };
        // a switch, before a scan or on a finished page for the next one (item 58); what it says beyond its own state (another
        // check switched with it) or a refusal is said at the switch
        PipelineView.Switched = (id, on, at) =>
        {
            try { var said = L.SetSwitch(id, on); if (said.Contains(" with it", StringComparison.Ordinal)) Callout.Show(at, said); }
            catch (InvalidOperationException ex) { Callout.Show(at, ex.Message); }
            Fill();
        };
        PipelineView.NextScan = () => L.SwitchedOn();
        ContinueRun.Click += (_, _) => Try(() => L.Continue());
        // a tube's right-click runs its check alone (what each Advanced tile's Run did)
        PipelineView.RunAlone = id => Try(() => L.Run(new[] { id }));
        PipelineView.WhyNotAlone = WhyNotAlone;
        // while a check runs, its tube's right-click stops it alone (what each Advanced tile's Abort did)
        // a stale press (the check ended after the menu opened) or a second one says what is true, and stops nothing
        PipelineView.StopAlone = (id, running) =>
        {
            Try(() => L.AbortedChecks.Contains(id) ? StartPage.AlreadyStoppedLine(ProbeNames.Of(id))
                : !running || L.RunTask is not { IsCompleted: false } ? StartPage.NotRunningLine(ProbeNames.Of(id)) : L.AbortProbe(id));
            _stopSaid = Status.Text;                       // said while the scan runs; cleared once it has ended (Refresh)
        };
        PipelineView.SharesWith = id => L.SharingProgram(id).Select(ProbeNames.Of).ToList();
        Grid Row(string label, params UIElement[] els)
        {
            var r = new Grid { Margin = new Thickness(4, 2, 4, 2) };
            r.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            r.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            r.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
            var caption = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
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
        // sit in tooltips; the folders and the mode are on the Settings tab, each check is on the channel.
        var panel = new StackPanel { Background = Theme.Brush(Theme.Panel), Margin = new Thickness(16, 12, 16, 12) };
        panel.SetValue(TextElement.ForegroundProperty, Theme.Brush(Theme.Text));
        panel.Children.Add(Settings);
        var sources = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        var moreSources = new StackPanel { Margin = new Thickness(12, 4, 0, 0) };
        var otherSources = new Expander { Header = "More sources", Content = moreSources, Foreground = Theme.Brush(Theme.Text) };
        foreach (var c in LoadMenu.Choices)
        {
            var button = LoadMenu.Button(c, 280);
            button.SetBinding(FrameworkElement.MaxWidthProperty, new System.Windows.Data.Binding(nameof(FrameworkElement.ActualWidth)) { Source = c.Secondary ? moreSources : sources });
            (c.Secondary ? moreSources : sources).Children.Add(button);
        }
        sources.Children.Add(otherSources);
        RecentList.Margin = new Thickness(0, 4, 0, 0);
        sources.Children.Add(RecentList);
        LoadSources.Content = sources;
        panel.Children.Add(LoadSources);
        panel.Children.Add(EmptyProfile);
        // the mods of the loaded profile and the one check a modder runs
        ModsSection.Children.Add(ModsHeading);
        ModsSection.Children.Add(ProfileLine);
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
        var columns = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 0, 0, 2) };
        columns.Children.Add(new TextBlock { Text = "Loaded", Width = LoadedColumn + 8, Padding = new Thickness(8, 0, 0, 0), Foreground = Theme.Brush(Theme.Dim), FontSize = 11,
                                             ToolTip = "Whether MO2 has enabled this mod" });
        columns.Children.Add(new TextBlock { Text = "Check", Foreground = Theme.Brush(Theme.Dim), FontSize = 11, ToolTip = "Compare these mods with your load order" });
        ModsSection.Children.Add(columns);
        ModsSection.Children.Add(new Border { BorderBrush = Theme.Brush(Theme.Line), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Child = ModScroll });
        var mainButtons = new WrapPanel();
        // the choice box with its two-word label in front (B9), kept together when the buttons wrap; in a narrow pane the box
        // goes under its label rather than past the pane's edge
        var report = new WrapPanel();
        report.Children.Add(new TextBlock { Text = ReportChoice.Label, Margin = new Thickness(0, 10, 6, 4), VerticalAlignment = VerticalAlignment.Center, Foreground = Theme.Brush(Theme.Dim) });
        report.Children.Add(ReportBox);
        mainButtons.Children.Add(FullCheck); mainButtons.Children.Add(CheckAgain); mainButtons.Children.Add(ContinueRun);
        var dragonLandings = new Button { Content = "Dragon landing spots", Margin = new Thickness(8, 0, 0, 0),
            ToolTip = "Read landing sites and dragon size inputs from a profile's load order. Fit remains not measured; no patch is written." };
        dragonLandings.Click += (_, _) => DragonLandingWindow.Open(L);
        mainButtons.Children.Add(dragonLandings);
        System.Windows.Automation.AutomationProperties.SetName(ReportBox, "What a scan reports");   // screen readers and UI Automation
        ReportBox.SelectionChanged += (_, _) =>
        {
            if (_syncingReport || ReportBox.SelectedItem is not ComboBoxItem { Tag: ReportMode m }) return;
            ReportBox.ToolTip = ReportChoice.Tip(m);
            if (m == L.Report && (Shell.Bundle is null || Shell.Bundle.Mode == m)) return;
            var kept = L.SetReport(m);   // R27: a choice not kept is said here, where it was made
            if (Shell.Bundle is not null) { var said = Launcher.AndKept(Shell.ApplyReport(m), kept); Say(said.Line, said.More); }
            else if (kept is { Held: false }) Say(Callout.Sentence(kept.Line), kept.More);   // SC-1: a refusal is on the settings line
            Refresh();
        };
        ModsSection.Children.Add(report);
        ModsSection.Children.Add(mainButtons);
        ModsSection.Children.Add(CompareBox);
        ModsSection.Children.Add(CompareLine);
        ModsSection.Children.Add(FullCheckReason);
        ModsSection.Children.Add(BlockedNote);
        ModsSection.Children.Add(Line1);
        ModsSection.Children.Add(Line2);
        ModsSection.Children.Add(DetailsText);
        ModsSection.Children.Add(DetailsTry);
        ModsSection.Children.Add(ChannelHeading);
        ModsSection.Children.Add(PipelineView.Element);
        panel.Children.Add(ModsSection);
        panel.Children.Add(Status);
        // the settings are a tab of their own (Settings, right of Explore), not a section of this page
        var settings = new StackPanel { Background = Theme.Brush(Theme.Panel), Margin = new Thickness(16, 12, 16, 12) };
        settings.SetValue(TextElement.ForegroundProperty, Theme.Brush(Theme.Text));
        settings.Children.Add(Heading("Mod Organizer 2"));
        settings.Children.Add(Row("Profile source", Mode));
        settings.Children.Add(Row("Instance folder", Instance, Browse("MO2 instance", Instance, () => FillProfiles())));
        settings.Children.Add(Row("Profile", Profile, open));
        settings.Children.Add(ProfileSays);
        var folders = Heading("Folders"); folders.Margin = new Thickness(0, 16, 0, 8);
        settings.Children.Add(folders);
        settings.Children.Add(Row("Patch output folder", Output, Browse("output folder", Output, () => ApplyOutput())));
        settings.Children.Add(OutputSays);
        settings.Children.Add(Row("Scan work folder", PathBox.WithHint(Work, WorkHint), Browse("work folder", Work, () => ApplyWork())));
        System.Windows.Automation.AutomationProperties.SetName(Work, "Scan work folder");
        System.Windows.Automation.AutomationProperties.SetName(Output, "Patch output folder");
        settings.Children.Add(WorkSays);
        settings.Children.Add(DiskLine);
        settings.Children.Add(MotionCacheBox);
        MotionCacheBox.Click += (_, _) => ApplyMotionCache();
        var editing = Heading("Editing"); editing.Margin = new Thickness(0, 16, 0, 8);
        settings.Children.Add(editing);
        settings.Children.Add(EditingSwitches.AllowEditing());
        settings.Children.Add(EditingSwitches.AutoBackups());
        settings.Children.Add(EditingSwitches.BackupFolder(() => Instance.Text));
        settings.Children.Add(EditingSwitches.NudgeCount());
        var view = Heading("3D view"); view.Margin = new Thickness(0, 16, 0, 8);
        settings.Children.Add(view);
        foreach (var (label, _) in DragonLandingChoice.Items) DragonBox.Items.Add(label);
        DragonBox.ToolTip = "Show a dragon at its usual size or the flat landing pad from the Creation Kit.";
        DragonBox.DropDownOpened += (_, _) => ShowDragonChoice();       // a restored choice shows when the list is opened
        DragonBox.SelectionChanged += (_, _) =>
        {
            if (_fillingDragon || DragonBox.SelectedIndex < 0) return;
            var said = ChooseDragonLanding(DragonLandingChoice.Items[DragonBox.SelectedIndex].Choice);
            if (L.Mode == "free") PathBox.SayKept(DragonSays, said.Line, () => L.KeptFor("dragonLanding"), null);   // SC-1: follows the fact
            else PathBox.Say(DragonSays, Callout.Sentence(said.Line), more: said.More);
        };
        DragonBox.Loaded += (_, _) => ShowDragonChoice();
        var dragonRow = Row("Dragon landing markers", DragonBox);
        dragonRow.ColumnDefinitions[0].Width = new GridLength(170);
        dragonRow.SizeChanged += (_, _) => { if (dragonRow.ActualWidth >= 340) dragonRow.ColumnDefinitions[0].Width = new GridLength(170); };
        settings.Children.Add(dragonRow);
        DragonSays.Margin = new Thickness(174, 0, 4, 6);
        settings.Children.Add(DragonSays);
        foreach (var p in NavColours.Presets) NavBox.Items.Add(p.Label);
        NavBox.ToolTip = "First colour for the checked mod’s navmesh, second for the other plugin’s.";
        NavBox.DropDownOpened += (_, _) => ShowNavChoice();
        NavBox.SelectionChanged += (_, _) =>
        {
            if (_fillingNav || NavBox.SelectedIndex < 0) return;
            var said = ChooseNavColours(NavColours.Presets[NavBox.SelectedIndex]);
            if (L.Mode == "free") PathBox.SayKept(NavSays, said.Line, () => L.KeptFor("navColours"), null);   // SC-1: follows the fact
            else PathBox.Say(NavSays, Callout.Sentence(said.Line), more: said.More);
        };
        NavBox.Loaded += (_, _) => ShowNavChoice();
        var navRow = Row("Navmesh comparison colours", NavBox);
        navRow.ColumnDefinitions[0].Width = new GridLength(170);
        navRow.SizeChanged += (_, _) => { if (navRow.ActualWidth >= 340) navRow.ColumnDefinitions[0].Width = new GridLength(170); };
        settings.Children.Add(navRow);
        NavSays.Margin = new Thickness(174, 0, 4, 6);
        settings.Children.Add(NavSays);
        Expander ViewOptions(string header, UIElement content) => new()
        {
            Header = header, Content = content, Foreground = Theme.Brush(Theme.Text), Margin = new Thickness(0, 8, 0, 0),
        };
        settings.Children.Add(ViewOptions("3D view colours", ColoursSettings.Section()));
        settings.Children.Add(ViewOptions("Keyboard and mouse controls", ControlsSettings.Section()));
        _settings = new ScrollViewer { Content = settings, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Background = Theme.Brush(Theme.Panel) };
        Mode.ToolTip = "Open an MO2 instance directly or use the instance managed by houseCARL.";
        Output.ToolTip = "Where SkyWright writes patch plugins";
        Work.ToolTip = "Where SkyWright keeps temporary files and scan records";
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
        // the mod list scrolls on its own, at most about 40% of the tab, so the channel stays in view below it
        // a fixed height, not a ceiling, so the box does not shrink and grow as the Find filter is typed
        outer.SizeChanged += (_, _) => ModScroll.Height = Math.Max(160, outer.ActualHeight * 0.4);
        // a scroll the page did not make (the modder's wheel, bar or keys) stops the channel following the scan
        outer.ScrollChanged += (_, e) =>
        {
            if (e.OriginalSource == outer && e.VerticalChange != 0 && (DateTime.UtcNow - _autoScrollAt).TotalMilliseconds > 700) _follow = false;
        };
        return _built = outer;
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
    static string Signature() => string.Join("|", L.Instance, L.Profile, L.Output, L.WorkFolder,
        string.Join(",", L.Mods.Where(m => m.Selected).Select(m => m.Name + (m.Unticked.Count > 0 ? "-" + string.Join("-", m.Unticked.Order(StringComparer.OrdinalIgnoreCase)) : ""))), L.Mods.Count);

    /// <summary>The mods as MO2 lists them: lowest priority at the top, the winning mod at the bottom, each separator above its mods.</summary>
    internal static IEnumerable<LauncherMod> InMo2Order(IEnumerable<LauncherMod> mods) => mods.OrderBy(m => m.Priority);

    internal static void Fill()
    {
        _seen = Signature();
        _filling = true;
        try
        {
            if (L.Instance is not null) { Instance.Text = L.Instance; FillProfiles(); Profile.Text = L.Profile ?? ""; }
            if (L.Output != _outShown) { _outShown = L.Output; Output.Text = L.Output ?? Output.Text; }
            // a Work Folder the modder chose is in the box; the default is greyed inside the empty box, not said in Output's line
            if (L.WorkFolder != _workShown || L.WorkFolderChosen != _workChosenShown)
            {
                _workShown = L.WorkFolder; _workChosenShown = L.WorkFolderChosen;
                if (L.WorkFolderChosen) Work.Text = L.WorkFolder ?? Work.Text;
                else if (!Work.IsKeyboardFocusWithin) Work.Text = "";
                WorkHint.Text = L.WorkFolderChosen || L.WorkFolder is null ? "" : L.WorkFolder;
                Work.ToolTip = L.WorkFolderChosen || L.WorkFolder is null ? null : $"Empty: SkyWright uses {L.WorkFolder}. Type a folder to use another.";
            }
            // the boxes are built once per opened profile (a large list is slow to rebuild); a tick only updates them
            var shown = $"{L.Instance}|{L.Profile}|{string.Join(",", L.Mods.Select(m => m.Name))}";
            if (shown != _modsShown)
            {
                _modsShown = shown;
                LoadSources.IsExpanded = L.Instance is null || L.Mods.Count == 0;
                LoadSources.Header = LoadSources.IsExpanded ? "Load" : "Open another source";
                ModList.Children.Clear(); ModBoxes.Clear(); PluginBoxes.Clear(); Expanders.Clear();
                // shown as MO2 shows it, lowest priority first and the winning mod last; each box selects by name, not position
                bool anyList = L.Mods.Any(x => x.HasPluginList);   // item 59: then every box sits after the arrows' column
                foreach (var m in InMo2Order(L.Mods))
                {
                    if (m.Separator) { ModList.Children.Add(new TextBlock { Text = "— " + m.Name[..^"_separator".Length] + " —", Tag = "separator", Margin = new Thickness(4, 4, 4, 0), Foreground = Theme.Brush(Theme.Dim) }); continue; }
                    // two marks per row, kept apart: whether the load order has the mod (MO2's own tick, or always for an
                    // unmanaged DLC or Creation Club file), then the box that picks it to be checked
                    var row = ModRow(m, out var cb);
                    var name = m.Name;
                    // item 59: the box ticks every plugin of the mod, or clears them all when all are ticked; a mixed box
                    // ticks them all (what is ticked is the model's, not the box's own three-state cycle)
                    cb.Click += (_, _) => { if (_filling) return; Try(() => L.SelectMods(new[] { name }, L.Mods.First(x => x.Name == name).Tick == true ? "remove" : "add")); };
                    if (m.HasPluginList) row = WithPlugins(m, row);
                    else if (anyList && row is DockPanel plain)
                    {
                        var gap = new FrameworkElement { Width = ArrowColumn };
                        DockPanel.SetDock(gap, Dock.Left);
                        plain.Children.Insert(1, gap);
                    }
                    ModList.Children.Add(row);
                    ModBoxes[m.Name] = cb;
                }
                FilterMods();
            }
            foreach (var m in L.Mods) if (ModBoxes.TryGetValue(m.Name, out var box)) box.IsChecked = m.Tick;
            foreach (var ((mod, plugin), pb) in PluginBoxes)
                pb.IsChecked = L.Mods.FirstOrDefault(x => x.Name == mod) is { } pm && pm.TickedPlugins.Contains(plugin, StringComparer.OrdinalIgnoreCase);
            ModsSection.Visibility = L.Instance is not null && L.Mods.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            EmptyProfile.Visibility = L.Profile is not null && L.Mods.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            EmptyProfile.Text = $"Profile ‘{L.Profile}’ has no mods to check.";
            ModsHeading.Text = "Mods to check";
            ProfileLine.Text = L.Profile is { } lp ? StartPage.ProfileLine(lp, L.Mods) : "";
            ProfileLine.ToolTip = L.Instance is { } li ? $"MO2 instance: {li}" : null;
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
        int shown = ModList.Children.OfType<FrameworkElement>().Count(e => e.Tag is string n && n != "separator" && e.Visibility == Visibility.Visible);
        return ModSearch.Text.Length == 0 ? "the mod list shows every mod" : $"{shown} mod(s) match '{ModSearch.Text}'";
    }

    static void FilterMods()
    {
        var q = ModSearch.Text.Trim();
        foreach (var e in ModList.Children.OfType<FrameworkElement>())
        {
            bool show = q.Length == 0 || (e.Tag is string n && n != "separator" && n.Contains(q, StringComparison.OrdinalIgnoreCase));
            if (EnabledOnly.IsChecked == true && e.Tag is string mod && mod != "separator" && L.Mods.FirstOrDefault(m => m.Name == mod) is { Enabled: false, Unmanaged: false }) show = false;
            e.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    // the width of the "in the load order" column, shared by the rows and the heading above them
    const double LoadedColumn = 52;
    const string LoadedGreen = "#7BC47F";

    /// <summary>One mod's row: a load-order mark (MO2's own state, read only), the box that picks the mod to be checked, and
    /// its name. An unmanaged file (DLC, Creation Club, a file put in Data by hand) is always in the load order and is not
    /// a mod SkyWright checks, so it has a mark and no box.</summary>
    static FrameworkElement ModRow(LauncherMod m, out CheckBox cb)
    {
        bool loaded = m.Enabled || m.Unmanaged;
        var mark = new TextBlock
        {
            Text = loaded ? "✔ on" : "off", Width = LoadedColumn, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0),
            Foreground = Theme.Brush(loaded ? LoadedGreen : Theme.Dim),
            ToolTip = m.Unmanaged ? "In the load order: not managed by MO2 (a DLC, Creation Club or other file in the game's Data folder), so always on."
                    : m.Enabled ? "In the load order: enabled in MO2."
                    : "Not in the load order: disabled in MO2. Tick it to check it as if enabled; MO2 is not changed.",
        };
        // MO2 names an unmanaged row "DLC: ...", "Creation Club: ..." or "Unmanaged: ...", which already says what it is
        bool named = m.Name.StartsWith("DLC: ", StringComparison.Ordinal) || m.Name.StartsWith("Creation Club: ", StringComparison.Ordinal) || m.Name.StartsWith("Unmanaged: ", StringComparison.Ordinal);
        var label = new TextBlock { Text = m.Name + (m.Unmanaged && !named ? "  (unmanaged)" : "") };
        if (!loaded) label.Foreground = Theme.Brush(Theme.Dim);
        cb = new CheckBox { Tag = m.Name, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 6, 1), ToolTip = "check this mod" };
        if (m.Unmanaged) cb.Visibility = Visibility.Hidden;    // keeps the column; nothing to tick
        var row = new DockPanel { Tag = m.Name, Margin = new Thickness(0, 1, 4, 1), Background = Brushes.Transparent };
        DockPanel.SetDock(mark, Dock.Left); DockPanel.SetDock(cb, Dock.Left);
        row.Children.Add(mark); row.Children.Add(cb); row.Children.Add(label);
        // a click on the name ticks the box, as a checkbox's own label would
        System.Windows.Automation.AutomationProperties.SetLabeledBy(cb, label);
        var box = cb;
        if (!m.Unmanaged) label.MouseLeftButtonUp += (_, _) => { box.IsChecked = box.IsChecked != true; box.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); };
        return row;
    }

    /// <summary>Item 59: a mod with more than one plugin: its row gets an arrow before the name, and under it a list (collapsed
    /// until the arrow is clicked) of its plugins, each with its own box. Nothing more shows for a mixed choice than the mod's
    /// three-state box.</summary>
    const double ArrowColumn = 24;
    static FrameworkElement WithPlugins(LauncherMod m, FrameworkElement row)
    {
        var arrow = new System.Windows.Controls.Primitives.ToggleButton
        {
            Content = "▸", Width = ArrowColumn, MinHeight = 20, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Center,
            ToolTip = $"Choose which plugins to check in {m.Name}",
        };
        System.Windows.Automation.AutomationProperties.SetName(arrow, $"Plugins in {m.Name}");
        if (row is DockPanel dp)
        {
            // the arrow sits just before the box, after the load-order mark
            DockPanel.SetDock(arrow, Dock.Left);
            dp.Children.Insert(1, arrow);
        }
        var list = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(LoadedColumn + 8 + ArrowColumn + 18, 0, 4, 2) };
        foreach (var p in m.Plugins)
        {
            bool off = m.NotLoaded.Contains(p);    // R13: flagged, and it starts unticked
            bool always = m.AlwaysLoaded.Contains(p);   // R80: ticked, and cannot be unticked
            var pb = new CheckBox
            {
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 6, 1), IsEnabled = !always,
                ToolTip = always ? SkyWright.Core.ProfilePlugins.AlwaysLoadedWhy(p) + "; it is ticked while the mod is"
                        : SkyWright.Core.ScanPlugins.TickTip(p, off, m.LooseFiles),   // R96: one rule for both tips
            };
            var name = m.Name; var plugin = p;
            pb.Click += (_, _) => { if (_filling) return; Try(() => L.SelectPlugins(name, new[] { plugin }, pb.IsChecked == true ? "add" : "remove")); };
            var label = new TextBlock { Text = off ? $"{p}  (off in MO2)" : always ? $"{p}  (always loaded)" : p, VerticalAlignment = VerticalAlignment.Center, ToolTip = pb.ToolTip };
            System.Windows.Automation.AutomationProperties.SetLabeledBy(pb, label);
            if (always) ToolTipService.SetShowOnDisabled(pb, true);
            label.MouseLeftButtonUp += (_, _) => { pb.IsChecked = pb.IsChecked != true; pb.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); };
            var prow = new DockPanel { Margin = new Thickness(0, 0, 4, 0), Background = Brushes.Transparent };
            DockPanel.SetDock(pb, Dock.Left);
            prow.Children.Add(pb); prow.Children.Add(label);
            list.Children.Add(prow);
            PluginBoxes[(m.Name, p)] = pb;
        }
        Expanders[m.Name] = (arrow, list);
        var mod = m.Name;
        arrow.Click += (_, _) => Expand(mod, arrow.IsChecked == true);
        var whole = new StackPanel { Tag = m.Name };
        whole.Children.Add(row); whole.Children.Add(list);
        return whole;
    }

    /// <summary>Open or close a mod's plugin list (the arrow's click, and the state tools' expand_mod); one sentence back.</summary>
    internal static string Expand(string mod, bool open)
    {
        if (!Expanders.TryGetValue(mod.Trim(), out var e))
            throw new InvalidOperationException(L.Mods.FirstOrDefault(m => string.Equals(m.Name, mod.Trim(), StringComparison.OrdinalIgnoreCase)) is not { } found
                ? $"'{mod}' is not a mod in the Start tab's list."
                // B-14, V4-6: why it has no list, from the mod's one sentence (a folder that cannot be read says R94's)
                : found.NoListWhy ?? $"'{found.Name}' has no plugin list to open.");
        e.List.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        e.Arrow.IsChecked = open;
        e.Arrow.Content = open ? "▾" : "▸";
        return $"{mod}: plugin list {(open ? "shown" : "hidden")}";
    }

    /// <summary>Whether a mod's plugin list is open (the launcher's state).</summary>
    internal static bool IsExpanded(string mod) => Expanders.TryGetValue(mod, out var e) && e.List.Visibility == Visibility.Visible;

    /// <summary>The main button: Stop while a scan runs (Advanced's Abort), "Review N clashes" once one has finished with
    /// clashes (the Conflicts tab), else start a scan of the checks switched on below.</summary>
    static void MainButton()
    {
        if (L.RunTask is { IsCompleted: false })
        {
            // Stop counts only for a single press made after the page drew "Stop" for this scan
            if (!StartPage.StopClickCounts(_stopDrawnAt, _pressAt ?? DateTime.UtcNow, _pressAt is null ? 1 : _pressCount)) { _pressAt = null; Callout.Show(FullCheck, Launcher.JustStarted); return; }   // said at the button, not silently ignored
            _pressAt = null;
            try { L.Main(seenStop: true); Say(""); }        // the line under the button says the scan was stopped
            catch (InvalidOperationException ex) { Refuse(FullCheck, ex); }
            Fill();
            return;
        }
        _pressAt = null;
        if (L.RunState == "done" && (Clashes() is { Total: > 0 } || L.OwnIssues() is > 0))
        {
            try { Say(Shell.ShowTab("Conflicts")); } catch (InvalidOperationException ex) { Refuse(FullCheck, ex); }
            return;
        }
        Start(FullCheck);
    }

    /// <summary>Start a scan of the switched-on checks; what the start says goes behind Details. A refusal is said in a
    /// popup at the button pressed (<paramref name="at"/>, item 40), with a button to the Settings tab when the fix is there.</summary>
    static void Start(FrameworkElement at)
    {
        try
        {
            Callout.Close();
            L.RunChecked();
            Say("");
            // the page's own sentence for Details, for this scan only
            _started = StartPage.StartedLine(L.RunChecks.Count, L.ScanMod ?? "the selected mod", L.RunFolder ?? "");
            _startedFolder = L.RunFolder;
        }
        catch (InvalidOperationException ex) { Refuse(at, ex); }
        Fill();
    }

    /// <summary>A refusal of the button at <paramref name="at"/>: its sentence in a popup at that button, with "Open Settings"
    /// when the fix is a folder on the Settings tab.</summary>
    static void Refuse(FrameworkElement at, InvalidOperationException ex)
    {
        Say("");
        Callout.Show(at, ex.Message, ex is SettingsRefusal ? ("Open Settings", () => { try { Shell.ShowTab("Settings"); } catch (InvalidOperationException) { } }) : null);
    }

    /// <summary>Press one of the page's buttons as a click does (the state tools' "press"): "scan" (the main button) or
    /// "check again"; or type <paramref name="text"/> into the Settings tab's "output" or "work folder" box and press Enter;
    /// or "report" with <paramref name="text"/> "everything" or "load order": the "What a scan reports" box's item picked,
    /// as the modder picks it (its own SelectionChanged does the rest).
    /// What it shows: the popup's sentence when it refused, the line under the box, or the main button's words.</summary>
    internal static string Press(string? name, string? text = null)
    {
        switch ((name ?? "").Trim().ToLowerInvariant())
        {
            case "scan" or "main": _pressAt = DateTime.UtcNow; _pressCount = 1; MainButton(); break;
            case "check again":
                if (CheckAgain.Visibility != Visibility.Visible) throw new InvalidOperationException("\"Check again\" is not on the page now; it shows once a scan has finished with clashes.");
                Start(CheckAgain); break;
            case "compare npc warnings":
                if ((text ?? "").Trim().ToLowerInvariant() is not ("on" or "off")) throw new InvalidOperationException("Choose on or off for the comparison of NPC warnings.");
                if (!CompareBox.IsEnabled) throw new InvalidOperationException(L.RunTask is { IsCompleted: false } ? "Wait for the scan to finish before choosing a comparison." : CompareLine.Text);
                L.CompareWith = text!.Trim().ToLowerInvariant() == "on" ? EarlierNow().Scan : null; Refresh();
                return CompareBox.IsChecked == true ? $"\"{EarlierNpcScan.Label}\" is on. {CompareLine.Text}" : $"\"{EarlierNpcScan.Label}\" is off.";
            // the Settings tab's folder boxes: the text typed, then Enter (item 41)
            case "output" or "work folder":
                var box = name!.Trim().ToLowerInvariant() == "output" ? Output : Work;
                box.Text = text ?? "";
                return box == Output ? ApplyOutput() : ApplyWork();
            case "motion cache":
                if (!MotionCacheBox.IsEnabled) throw new InvalidOperationException("Wait for the scan to finish before changing motion reuse.");
                MotionCacheBox.IsChecked = text switch
                {
                    "on" => true, "off" => false,
                    _ => throw new InvalidOperationException("Choose on or off for motion cache.")
                };
                ApplyMotionCache();
                return L.MotionCache ? "Motion reuse on." : "Motion reuse off.";
            case "report":
                var want = (text ?? "").Trim().ToLowerInvariant() switch
                {
                    "everything" => 1, "load order" => 0,
                    _ => throw new InvalidOperationException($"'{text}' is not a choice of \"What a scan reports\"; give everything or load order."),
                };
                if (!ReportBox.IsEnabled) throw new InvalidOperationException("\"What a scan reports\" cannot be changed while a scan runs.");
                ReportBox.SelectedIndex = -1;      // cleared first (the handler passes it by), so picking the shown item still applies it to an open scan
                ReportBox.SelectedIndex = want;
                return Status.Text;
            default: throw new InvalidOperationException($"'{name}' is not a button of the Start page or a folder box of the Settings tab; press takes scan, check again, compare npc warnings, output, work folder or report.");
        }
        return Callout.Shown is { } c ? "refused, in a popup at the button: " + c : (FullCheck.Content as TextBlock)?.Text is { } t ? $"pressed; the main button now reads \"{t}\"" : "pressed";
    }

    static void ApplyMotionCache()
    {
        var kept = L.SetMotionCache(MotionCacheBox.IsChecked == true);
        if (kept is { Held: false }) Say(Callout.Sentence(kept.Line), kept.More);
        Refresh();
    }

    static string? _startedFolder, _followFolder;
    // the status line's sentence from the last "Stop this check", while the scan it speaks of runs
    static string? _stopSaid;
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

    static StartPage.Buttons Buttons(bool running, bool done, int clashes, bool one, string? blocked, int own) => StartPage.For(running, done, clashes, one, blocked, own);

    /// <summary>Clashes to review per check, from the scan's results when they are the ones open; null otherwise.</summary>
    static ClashTally? Clashes() => L.Clashes();

    static Hyperlink Link(string text, Action act)
    {
        var h = new Hyperlink(new Run(text)) { Foreground = Theme.Brush("#6FA8FF") };
        h.Click += (_, _) => act();
        return h;
    }

    static EarlierNpcScan EarlierNow() => EarlierNpcScan.Of(Shell.Bundle, L.SwitchedOn().Contains(SkyWright.Engine.AccessKinds.NpcCheckId));

    /// <summary>The comparison box and its line. A tick holds for the scan it was made for: with other results open, or none that can be compared, it is off again.</summary>
    static void ShowCompare(bool running)
    {
        var earlier = EarlierNow();
        if (L.CompareWith != earlier.Scan) L.CompareWith = null;
        CompareBox.IsChecked = L.CompareWith is not null;
        CompareBox.IsEnabled = earlier.Can && !running;
        if (CompareLine.Text != earlier.Line) CompareLine.Text = earlier.Line;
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
        // the choice shows what the next scan reports; a running scan keeps the choice it started with
        _syncingReport = true;
        try { ReportBox.SelectedIndex = L.Report == ReportMode.Everything ? 1 : 0; } finally { _syncingReport = false; }
        ReportBox.ToolTip = ReportChoice.Tip(L.Report);
        ReportBox.IsEnabled = !running;
        MotionCacheBox.IsChecked = L.MotionCache;
        MotionCacheBox.IsEnabled = !running;
        var own = L.RunState == "done" ? L.OwnIssues() : null;
        var b = Buttons(running, done, clashes?.Total ?? 0, one, running ? null : L.RunBlocker?.Invoke(), own ?? 0);
        if ((FullCheck.Content as TextBlock)?.Text != b.Main)
        {
            FullCheck.Content = new TextBlock { Text = b.Main, TextWrapping = TextWrapping.Wrap };
            // "Stop" counts as drawn once the dispatcher has rendered it (ContextIdle runs after the render pass)
            _stopDrawnAt = null;
            if (running) FullCheck.Dispatcher.BeginInvoke(() => { if (L.RunTask is { IsCompleted: false }) _stopDrawnAt = DateTime.UtcNow; }, DispatcherPriority.ContextIdle);
        }
        // while a scan runs the main button is a red Abort (item 40); at rest the accent blue
        if (running) { FullCheck.Style = (Style)Theme.Dark["Danger"]; FullCheck.ClearValue(Control.BackgroundProperty); }
        else { FullCheck.ClearValue(FrameworkElement.StyleProperty); FullCheck.Background = Theme.Brush(Theme.AccentFill); }
        FullCheck.IsEnabled = b.MainEnabled;
        if (b.Tip is not null) FullCheck.ToolTip = b.Tip;
        else if (done && (clashes?.Total > 0 || own > 0)) FullCheck.ToolTip = "Open the results in Conflicts.";
        CheckAgain.Visibility = b.CheckAgain ? Visibility.Visible : Visibility.Collapsed;
        ShowCompare(running);
        BlockedNote.Text = b.Note ?? "";
        BlockedNote.Visibility = b.Note is null ? Visibility.Collapsed : Visibility.Visible;
        // the lines: before, while scanning, finished, stopped, failed
        string? first = null, second = null, countWhy = null; bool details = true, include = false;
        var scope = ScanPipeline.Scope(L.ScopeNote);
        // the checks that found clashes, counted once for the finished line and Details' tally
        int? withClashes = StartPage.WithClashes(m, clashes);
        if (running)
        {
            int mods = L.ScanMods.Count;
            (first, second) = ScanPipeline.ScanLines(mod, scope, mods);
            first ??= m.Phase == "preparing" ? $"Reading what {mod} {(mods > 1 ? "change" : "changes")}." : null;
            // while it runs, only the count: the main button is Stop now, so there is nothing to tick for
        }
        else if (done)
        {
            (first, countWhy) = StartPage.Finished(mod, m, clashes, own);
        }
        else if (L.RunState == "aborted") first = StartPage.StoppedLine(m.Done, m.Planned);
        else if (L.RunState == "refused") first = L.RunRefusedByScan ? L.RunRefusal : StartPage.FailedLine;   // R103: a refusal is said alone
        else if (one) first = StartPage.ReadyLine(L.Mods.Count(x => x.Selected));
        // Include some, once the last scan has said how many disabled mods also edit its cells: only when the modder can
        // follow it (no scan running, no results holding the window), so the main button can check them together
        if (StartPage.OfferInclude(running, running ? null : L.RunBlocker?.Invoke(), L.RunFolder is null ? null : scope))
        {
            second = ScanPipeline.ScanLines(mod, scope, L.ScanMods.Count).Second;
            include = true;
        }
        string key =$"{first}|{second}|{details}|{include}|{countWhy}";
        if (key != _lines)
        {
            _lines = key;
            Line1.Inlines.Clear(); Line2.Inlines.Clear();
            if (first is not null)
            {
                Line1.Inlines.Add(new Run(first));
                // W1d, rule 4: the count keeps its short form; what part of it is other plugins' clashes is behind a "?"
                if (countWhy is not null) Line1.Inlines.Add(new InlineUIContainer(ProbeHelpPopup.Why(countWhy)) { BaselineAlignment = BaselineAlignment.Center });
                if (details) { Line1.Inlines.Add(new Run("  ")); Line1.Inlines.Add(Link("Details", () => { _details = !_details; Fill(); })); }
            }
            if (second is not null)
            {
                Line2.Inlines.Add(new Run(second));
                if (include) { Line2.Inlines.Add(new Run("  ")); Line2.Inlines.Add(Link("Choose disabled mods", IncludeSome)); }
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
        if (!running && L.RunState == "refused" && !L.RunRefusedByScan && L.RunRefusal is { } why) said.Add("Scan error: " + why);
        else if (!running && RunLine.Text.Length > 0) said.Add(RunLine.Text);
        // a program the scan left running when it ended: whether SkyWright could make sure it was stopped (Launcher.WaitAndSettle)
        if (!running && L.AfterScanNote is { } after && !(L.RunState == "refused" && L.RunRefusal == after)) said.Add(after);
        // a finished scan: what every check did, counted as the finished line counts it, and what checks could not judge
        if (done)
        {
            said.Add(StartPage.TallyLine(m, withClashes));
            if (StartPage.UnjudgedLine(L.RunUnjudged, L.RunFolder is { } f ? Path.Combine(f, "run", "evaluation", "STATUS.md") : null) is { } uj) said.Add(uj);
        }
        // a check runcontrol refused by design: runcontrol's own sentence, read from its receipt; a check that ended without a
        // result: what happened and what to try, in the page's own sentence for the scan's reason (CheckEnds)
        foreach (var c in m.Checks.Where(c => c.State == "blocked")) said.Add(StartPage.BlockedLine(c.Name, c.Why));
        foreach (var c in m.Checks.Where(c => c.State == "failed")) said.Add(StartPage.EndedLine(c));
        if (L.RunFolder is { } rf && m.Checks.Any(c => c.State == "failed")) said.Add(StartPage.LogsLine(rf));
        // an unfinished search Continue cannot reach in this window (a scene holds it): say so, and what can be done
        if (!running && L.CanContinue && !L.CanContinueHere) said.Add(StartPage.UnfinishedSearchLine);
        if (L.ScanLogLine is { } log) said.Add(log);
        if (running && L.Untied is { } untied) said.Add(untied);
        if (NotHereLine() is { } nh) said.Add(nh);
        DetailsText.Text = string.Join(Environment.NewLine + Environment.NewLine, said);
        DetailsText.Visibility = _details && details && first is not null && said.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        FillTryAlone();
        DetailsTry.Visibility = DetailsText.Visibility == Visibility.Visible && DetailsTry.Inlines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        // an aborted scan's comb goes back to its rest state (item 40): the line under the button says where it stopped
        PipelineView.Show(!running && L.RunState == "aborted" ? ScanPipeline.Ready(L.Planned(next: true)) : m, mod, L.Usual);
        // a scan just started (from the main button, Advanced or the state tools): the channel comes into view and follows it
        if (running && L.RunFolder != _followFolder) { _followFolder = L.RunFolder; _follow = true; FollowChannel(start: true); }
        else if (running) FollowChannel(); else _follow = false;
        PipelineView.Element.Visibility = one || running || L.RunFolder is not null ? Visibility.Visible : Visibility.Collapsed;
        ChannelHeading.Visibility = PipelineView.Element.Visibility;
        // the top strip: checks finished of checks planned, and the scan's time since it started
        if (running) Loading.Set("run", ScanPipeline.TopLine(m), ScanPipeline.Bar(m));
        else if (done && m.Phase == "done" && L.RunFolder != _lineDismissedFor) Loading.Set("run", ScanPipeline.TopLine(m), 1);
        // a stopped or failed scan keeps its line (where it stopped, and its time, which no longer moves) until something
        // else is opened (correction A8)
        else if (L.RunFolder is not null && L.RunFolder != _lineDismissedFor && m.Phase is "stopped" or "failed" && L.RunState is "aborted" or "refused") Loading.Set("run", L.RunRefusedByScan ? L.RunRefusal! : ScanPipeline.TopLine(m), ScanPipeline.Bar(m));
        else Loading.Clear("run");
    }

    // the ended scan whose top line was put away because something else was opened since (correction A8)
    static string? _lineDismissedFor;

    /// <summary>Something was opened in the window (Load, Earlier results, a folder, the state tools' open): an ended scan's top
    /// line is put away, unless what opened is that scan's own results. A scan that runs keeps its line.</summary>
    internal static void Opened(string path)
    {
        if (!PutsAwayScanLine(L.RunFolder, L.RunTask is { IsCompleted: false }, path)) return;
        _lineDismissedFor = L.RunFolder;
        Loading.Clear("run");
    }

    /// <summary>Whether opening <paramref name="opened"/> puts away the top line of the scan in <paramref name="runFolder"/>:
    /// the scan has ended and what opened is not inside its folder.</summary>
    internal static bool PutsAwayScanLine(string? runFolder, bool running, string opened)
    {
        if (runFolder is null || running) return false;
        static string N(string p) { try { return Path.GetFullPath(p).TrimEnd('\\', '/'); } catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return p; } }
        var run = N(runFolder); var o = N(opened);
        return !(o.Equals(run, StringComparison.OrdinalIgnoreCase) || o.StartsWith(run + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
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
        // after a scan with clashes the main button reads "Review N clashes": the sentence names "Check again" instead
        bool review = L.RunTask is not { IsCompleted: false } && L.RunState == "done" && (Clashes() is { Total: > 0 } || L.OwnIssues() is > 0);
        Say(StartPage.IncludeLine(L.ScanMod ?? "the mod", named, review));
    }

    /// <summary>The Start tab's settings line from the launcher now (SC-1: the settings save's not-kept fact while it is
    /// outstanding, drawn again whenever it changes).</summary>
    static void ShowSettingsLine()
    {
        Settings.Text = L.SettingsNote ?? "";
        Settings.ToolTip = L.SettingsMore;   // RS1-3: the detail behind the short line's "?"
        if (L.SettingsNote is not null && L.SettingsMore is not null)
            Settings.Inlines.Add(new System.Windows.Documents.Run("  ?") { Foreground = Theme.Brush(Theme.Dim) });
        Settings.Visibility = L.SettingsNote is null ? Visibility.Collapsed : Visibility.Visible;
    }
    static readonly bool _settingsLineWired = WireSettingsLine();
    static bool WireSettingsLine()
    {
        Launcher.NotKeptChanged += () => { if (Settings.Dispatcher.CheckAccess()) ShowSettingsLine(); else Settings.Dispatcher.BeginInvoke(ShowSettingsLine); };
        return true;
    }

    /// <summary>The page's buttons, lines and channel from the launcher's state now.</summary>
    static void Refresh()
    {
        bool was = _filling; _filling = true;
        try
        {
            ShowSettingsLine();
            bool running = L.RunTask is { IsCompleted: false };
            // "Stop this check"'s sentence ("…; the rest of the scan goes on") is about a scan going on: gone once it has ended
            if (!running && _stopSaid is { } ss) { if (Status.Text == ss) Say(""); _stopSaid = null; }
            var ticked = L.Mods.Where(m => m.Selected).ToList();
            // every ticked mod, enabled or disabled, is checked together (the owner's option A for Include some)
            bool one = StartPage.CanStart(ticked.Count, L.Instance is not null);
            FullCheck.IsEnabled = one || running;
            ToolTipService.SetShowOnDisabled(FullCheck, true);
            int off = ticked.Count(t => !t.Enabled);
            FullCheck.ToolTip = running ? "Stop all checks in this scan"
                : ticked.Count == 0 ? "Tick at least one mod to scan."
                : $"checks {Launcher.Phrase(ticked.OrderBy(t => t.TickOrder).Select(t => t.Name).ToList())}{(off == 0 ? "" : ticked.Count == 1 ? " (disabled in MO2, checked as if enabled)" : $" together ({off} disabled in MO2, checked as if enabled)")} against every mod enabled in this profile, with every check switched on below";
            FullCheckReason.Text = one || running ? "" : (string)FullCheck.ToolTip;
            FullCheckReason.Visibility = one || running ? Visibility.Collapsed : Visibility.Visible;
            // only when it can act: open results usually hold a scene, which refuses every new run (review round 3)
            ContinueRun.Visibility = L.CanContinueHere ? Visibility.Visible : Visibility.Collapsed;
            RunLine.Text = L.RunState switch
            {
                "running" => (L.PipelineLine() ?? "running: " + (L.RunLine ?? "started")) + (L.PrepNote is { } pn ? Environment.NewLine + pn : "") + (L.ScopeNote is { } sn ? Environment.NewLine + sn : ""),
                "refused" => L.RunRefusal ?? "",
                "aborted" => L.RunRefusal ?? "aborted",
                // what each check did is Details' tally from the channel's own model (ShowScan), not the disposition's count
                "done" => StartPage.DoneRunLine(L.CanContinue, L.CanContinueHere, L.RunBundle, AnyResult()),
                // the preparation and scope lines are Details' own, said once there (review of round 5, should-fix 8)
                _ => "",
            };
            RunLine.Visibility = RunLine.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            ShowScan(running, one);
        }
        finally { _filling = was; }
    }

    /// <summary>Whether any check of the finished scan has a result (the channel's own model); null when no scan folder is
    /// known or its files cannot be read.</summary>
    static bool? AnyResult()
    {
        if (L.RunFolder is null) return null;
        try { return L.Pipeline().Checks.Any(c => c.State == "done"); }
        catch (InvalidOperationException) { return null; }
    }

    /// <summary>Why a check cannot run on its own now, in one sentence, or null (its tube's "Run only this check").</summary>
    static string? WhyNotAlone(string id)
    {
        if (L.RunTask is { IsCompleted: false }) return "A scan is running; run one check on its own when it has finished.";
        if (L.Instance is null) return "Open a profile first.";
        if (!L.Mods.Any(m => m.Selected)) return "Tick the mod to check first.";
        if (L.RunBlocker?.Invoke() is not null) return StartPage.BlockedTip;          // the page's sentence, not the launcher's
        var c = Launcher.Registry().FirstOrDefault(x => x.Id == id);
        return c is null ? "This is not a check a scan runs." : L.WhyNotHere(c) is { } why ? char.ToUpperInvariant(why[0]) + why[1..].TrimEnd('.') + "." : null;
    }

    /// <summary>Details' sentence on the checks no scan runs here, each with its reason; null when there are none.</summary>
    static string? NotHereLine()
    {
        List<(string Id, string Title, string Why)> not;
        try { not = L.NotInAScan(); } catch (InvalidOperationException) { return null; }
        return not.Count == 0 ? null : "Checks that do not run in a scan here: " + string.Join("; ", not.Select(n => $"{n.Title} ({n.Why})")) + ".";
    }

    static string? _tryShown;

    /// <summary>Under Details: a link to try on its own each check the registry lets a modder choose though no scan runs
    /// it (what the Advanced tile's "Try search" did).</summary>
    static void FillTryAlone()
    {
        List<Launcher.RegistryCheck> can;
        try { can = Launcher.Registry().Where(c => c.RequiresExplicitSelection && Launcher.ProbeKinds.Contains(c.Kind)).ToList(); }
        catch (InvalidOperationException) { return; }
        var key = string.Join(",", can.Select(c => c.Id));
        if (key == _tryShown) return;
        _tryShown = key;
        DetailsTry.Inlines.Clear();
        foreach (var c in can)
        {
            if (DetailsTry.Inlines.Count > 0) DetailsTry.Inlines.Add(new LineBreak());
            var id = c.Id;
            DetailsTry.Inlines.Add(Link($"Try \"{ProbeNames.Of(id)}\" on its own", () => Try(() => L.Run(new[] { id }))));
        }
    }
}

/// <summary>The Start page's rules that need no window: what the buttons offer in each state, and which click on Stop
/// counts. Kept apart from the view so tests can ask them without building controls.</summary>
internal static class StartPage
{
    /// <summary>W1d (rule 4, RW1c-5): when the finished line's count of <paramref name="clashes"/> holds rows that only appear
    /// with the ticked mods in the load order and name none of their plugins (<see cref="ScanScope.OnlyAppearsWith"/>), one
    /// sentence saying how many, for the "?" beside the line; null when it holds none.</summary>
    /// <summary>W1g (RW1f-2, WC-6): the finished line as the page draws it (<see cref="FinishedLine"/>, then which choice of
    /// what a scan reports the results list, in a few words beside the headline, items 61 (a) and 49) and the words behind its
    /// "?" (<see cref="CountWhy"/>); the page and both state surfaces read this one answer.</summary>
    internal static (string Line, string? Why) Finished(string mod, PipeModel m, ClashTally? clashes, int? own)
    {
        var line = FinishedLine(mod, m, WithClashes(m, clashes), clashes?.Total, own);
        if (clashes is not null && Shell.Bundle?.Mode is { } shown) line += " " + ReportChoice.Shown(shown) + ".";
        // the access checks' part of the count, in the joined file's words: which check it is from, and the warnings on both lines
        var why = string.Join(" ", new[] { CountWhy(mod, clashes?.Total), clashes?.AccessWords }.Where(s => s is { Length: > 0 }));
        return (line, why.Length > 0 ? why : null);
    }

    internal static string? CountWhy(string mod, int? clashes)
    {
        if (clashes is not { } n || n == 0 || Shell.Bundle?.Scope is not { } scope) return null;
        // W1f (Codex Q21): "K of N" counts among the same rows N counts (the mod's clashes, never its own issues)
        int k = Shell.Ranked.Count(r => r.Row.Standing == RowScope.Conflict && scope.OnlyAppearsWith(r.Row));
        // W1h (Codex Q23 case 1, Q26): and the other issues N counts on their own (a clash, counted as one, not held inside a
        // row, by the list's fold before any switch hides a row), whether drawn, folded, hidden or tied to no place
        var held = (Shell.ViewNow()?.Holding.Values ?? Enumerable.Empty<RankedRow>()).SelectMany(h => h.Also).Select(a => a.Rank).ToHashSet();
        k += Shell.Findings.Count(f => Shell.CountedAlone(f, held) && scope.OnlyAppearsWith(f.Row));
        if (k == 0) return null;
        return k == 1 ? $"1 of the {n} is a clash between other plugins that appears only with {mod} in your load order."
                      : $"{k} of the {n} are clashes between other plugins that appear only with {mod} in your load order.";
    }

    /// <summary>The buttons in one state: the main button's words, whether it can be pressed and why not (its tooltip; null
    /// keeps the usual one), whether "Check again" shows, and the one sentence under them when a new scan cannot start in
    /// this window (<c>blocked</c>: the launcher's reason, or null).</summary>
    internal sealed record Buttons(string Main, bool MainEnabled, string? Tip, bool CheckAgain, string? Note);

    /// <summary>Said under the buttons, and the main button's tooltip, while a scan cannot start yet: a write or a re-check is
    /// running in the 3D view (the launcher's RunBlocker). Otherwise a scan closes the 3D view itself (item 13).</summary>
    internal const string AgainNote = "Check again once the write or re-check in the 3D view has finished.";
    internal const string ScanNote = "A scan can start once the write or re-check in the 3D view has finished.";
    /// <summary>The failed state's one sentence; what the scan itself said is behind Details with its log.</summary>
    internal const string FailedLine = "Open Details for the scan error and log.";

    /// <summary>What Include some says: tick the disabled mods to check together with the scan's mod, and the main button
    /// checks every ticked mod together; the disabled mods the scan named are listed. <paramref name="review"/>: the main
    /// button reads "Review N clashes" (a finished scan with clashes), so the sentence names "Check again", which starts it.</summary>
    internal static string IncludeLine(string mod, IReadOnlyList<string> named, bool review = false)
    {
        var how = review ? "Check again" : "Check load order";
        var mods = named.Count == 0 ? "the disabled mods" : string.Join(", ", named);
        return $"Tick {mods} to include {(named.Count == 1 ? "it" : "them")} with {mod}, then choose {how}.";
    }

    /// <summary>Whether "Include some" is offered: the last scan named disabled mods that also edit its cells, and the modder
    /// can act on it now (no scan running, no results holding the window).</summary>
    internal static bool OfferInclude(bool running, string? blocked, ScanPipeline.ScopeCounts? scope) =>
        !running && blocked is null && scope is { Disabled: > 0 };

    /// <summary>The line under the mods heading once a profile is open: which profile, how many mods and how many are
    /// enabled, counted as MO2's list counts them (separators left out; an unmanaged DLC or Creation Club file is always on).</summary>
    internal static string ProfileLine(string profile, IEnumerable<LauncherMod> mods)
    {
        var list = mods.Where(m => !m.Separator).ToList();
        int enabled = list.Count(m => m.Enabled || m.Unmanaged);
        return $"\u2714 Profile {profile} loaded: {list.Count:N0} {(list.Count == 1 ? "mod" : "mods")}, {enabled:N0} enabled.";
    }

    /// <summary>Whether the main button can start a scan: a profile is open and at least one mod is ticked. Every ticked mod
    /// is checked together, enabled or disabled (the scan compares the load order without them against it with them all on).</summary>
    internal static bool CanStart(int ticked, bool instance) => ticked >= 1 && instance;

    /// <summary>The line under the main button before a scan.</summary>
    internal static string ReadyLine(int ticked) => ticked > 1
        ? $"The scan checks these {ticked} mods together."
        : "Ready to scan.";

    /// <summary>Details' line on a check runcontrol refused to start here: its title and runcontrol's own sentence (from the
    /// check's receipt), or the title alone when the receipt gives none.</summary>
    internal static string BlockedLine(string title, string? why) =>
        why is { Length: > 0 } w ? $"\"{title}\" could not run here: {w}" : $"\"{title}\" could not run here.";

    /// <summary>Details' line when the search for wrongly hidden objects ran out of its allowance while a write or re-check
    /// runs in the 3D view: Continue cannot act until that has finished (item 13: it no longer waits for a restart).</summary>
    internal static readonly string UnfinishedSearchLine =
        $"\"{ProbeNames.Of("environment.occlusion")}\" reached its limit — Continue is available after the current write or recheck.";

    /// <summary>Details' sentence on the scan the main button started.</summary>
    internal static string StartedLine(int checks, string mod, string folder) =>
        $"Running {checks} check{(checks == 1 ? "" : "s")} on {mod} · Scan folder {folder}";

    /// <summary>The line under the buttons after the modder stopped the scan.</summary>
    internal static string StoppedLine(int done, int planned) => $"You stopped the scan after {done} of {planned} checks.";

    /// <summary>"Stop this check" on a check that is not running now (its menu opened while it ran): nothing is stopped.</summary>
    internal static string NotRunningLine(string title) => $"\"{title}\" is no longer running.";

    /// <summary>"Stop this check" pressed again on a check already stopped.</summary>
    internal static string AlreadyStoppedLine(string title) => $"\"{title}\" is already stopped.";

    /// <summary>Details' line on a check that ended without a result (a crash, an error, or a blocked(...) that is a
    /// failure): what happened and what to try, the page's own sentence for the scan's reason (<see cref="CheckEnds"/>);
    /// runcontrol's own sentence stays in the scan's log.</summary>
    /// <summary>Details' line on where each check's own log is (the check sentences' "its log (Details says where)"):
    /// runcontrol writes each check's output under the scan's evaluation folder, the side-by-side checks' in each pass of its
    /// sweep folder, and its reason for every check in the ledger. The scan's own log (pipeline.log) lists its stages only.</summary>
    internal static string LogsLine(string runFolder)
    {
        var eval = Path.Combine(runFolder, "run", "evaluation");
        return $"Each check's own log is in {Path.Combine(eval, "logs")} (for the checks run side by side with and without the ticked mods, in {Path.Combine(eval, "sweep")}, in each pass's logs folder); the scan's reason for every check is in {Path.Combine(eval, "ledger.json")}.";
    }

    /// <summary>The line under the buttons once a scan is done: where its results are, and, when the search for wrongly hidden
    /// objects used up its allowance and Continue can act here, what is left and what continues it (never a bare "partial";
    /// when Continue cannot act here Details says so, <see cref="UnfinishedSearchLine"/>).
    /// <paramref name="anyResult"/>: whether any check of the scan has a result (false: none has, so the Conflicts tab shows
    /// nothing from it; null: not known, as before a scan's own files are read).</summary>
    internal static string DoneRunLine(bool canContinue, bool continueHere, string? bundle, bool? anyResult = null) => anyResult == false
        ? "Scan ended without results" + (bundle is { } nb ? $" (files in {nb})" : "") + "."
        : "Scan complete · Results in Conflicts" + (bundle is { } b ? $" ({b})" : "")
          + (canContinue && continueHere ? $" · \"{ProbeNames.Of("environment.occlusion")}\" reached its limit — choose Continue to search further." : "");

    /// <summary>The checks that found clashes, counted once for the finished line, Details' tally and the state tools: per
    /// check from the open results, sorted by the report's choice (ScanScope), when this scan's are open. Without them only
    /// 0 is known, when no finished check has a row at all; otherwise null: a row in the run's ledger may be the mod's own or
    /// one that cannot be sorted, so it is never counted as a clash (B2).</summary>
    internal static int? WithClashes(PipeModel m, ClashTally? clashes) =>
        clashes is not null ? m.Checks.Count(c => c.State == "done" && ScanPipeline.ClassOf(c) == CheckStatusWords.CheckClass.Clashes)   // V3-1: the tube's class
        : m.Checks.Any(c => c.State == "done" && c.Result is not ("nothing found" or CheckCoverage.NothingCompared)) ? null : 0;

    /// <summary>The finished line while this scan's results are not open: the run's own rows are not sorted yet, so it says
    /// where the count is, never a count (B2).</summary>
    internal static string UncountedLine(string mod) => $"Open the scan results to see conflicts with {mod}.";

    internal static string EndedLine(PipeCheck c) => (c.End ?? CheckEnds.For("failed", c.Name)).Sentence;

    /// <summary>The line under the buttons once a scan has finished (<paramref name="clashes"/>: the clashes to review when
    /// the results are open, else null; <paramref name="withClashes"/> is null when only the open results can count them). Whenever a
    /// check could not run here or ended without a result, the same sentence says how many and how each ended (in its tube's
    /// words); when none finished, it says only that (never "No check found a clash" for a scan in which nothing was measured).</summary>
    internal static string FinishedLine(string mod, PipeModel m, int? withClashes, int? clashes, int? own = null)
    {
        int refused = m.Checks.Count(c => c.State == "blocked"), unfinished = m.Checks.Count(c => c.State == "failed"), stopped = m.Checks.Count(c => c.State == "stopped");
        var found = clashes is { } cl ? ScanPipeline.DoneLine(mod, withClashes ?? 0, cl, own, m.Checks.Sum(c => c.Unsorted), Unread(m), UnfinishedSearches(m), NowhereSearches(m))
            : withClashes == 0 ? $"No check found anything between {mod} and your load order." : UncountedLine(mod);
        int not = refused + unfinished + stopped;
        if (not == 0) return found;
        var parts = Others(m);
        string list = And(parts);
        // one check alone: "The one check on X has no result: it found no program to run."
        if (not >= m.Planned && m.Planned == 1) return $"The one check on {mod} has no result: it {list[2..]}.";
        if (not >= m.Planned) return $"None of the {m.Planned} checks has a result on {mod}: {list}.";
        // the first count names what it counts: "1 check could not run here and 2 ended with an error"
        int sp = list.IndexOf(' ');
        return found.TrimEnd('.') + "; " + list[..sp] + (list.StartsWith("1 ", StringComparison.Ordinal) ? " check" : " checks") + list[sp..] + ".";
    }

    /// <summary>The checks with no result, counted the way the finished line counts them: "1 could not run here", one part
    /// per way of ending without a result (its tube's words), "2 were stopped".</summary>
    static List<string> Others(PipeModel m)
    {
        int refused = m.Checks.Count(c => c.State == "blocked"), stopped = m.Checks.Count(c => c.State == "stopped");
        var ended = m.Checks.Where(c => c.State == "failed").GroupBy(c => c.End?.Word ?? "ended without a result").Select(g => (g.Count(), g.Key));
        return new[] { (refused, "could not run here") }.Concat(ended).Append((stopped, stopped == 1 ? "was stopped" : "were stopped"))
            .Where(p => p.Item1 > 0).Select(p => $"{p.Item1} {p.Item2}").ToList();
    }

    /// <summary>R35, R69: the finished checks whose receipt could not be read and that hold no row, counted one way for the
    /// finished line and the tally.</summary>
    internal static int Unread(PipeModel m) => m.Checks.Count(c => c.State == "done" && ScanPipeline.ClassOf(c) == CheckStatusWords.CheckClass.Unread);

    /// <summary>O4b-2: the done checks whose search is not finished and that hold no row (so far), counted one way for the
    /// finished line and the tally: never among the checks that found nothing.</summary>
    internal static int UnfinishedSearches(PipeModel m) => m.Checks.Count(c => c.State == "done" && ScanPipeline.ClassOf(c) == CheckStatusWords.CheckClass.Unfinished);

    /// <summary>O6-4: the done checks whose search had nowhere to look and that hold no row, counted one way for the
    /// finished line and the tally: never among the checks that found nothing, nor among the unfinished searches.</summary>
    internal static int NowhereSearches(PipeModel m) => m.Checks.Count(c => c.State == "done" && ScanPipeline.ClassOf(c) == CheckStatusWords.CheckClass.Nowhere);

    static string And(IReadOnlyList<string> parts) => parts.Count == 1 ? parts[0] : string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[^1];

    /// <summary>Details' count of what every check of a finished scan did, from the same model and the same count of checks
    /// with clashes as the finished line (<see cref="FinishedLine"/>), so the two always agree.</summary>
    internal static string TallyLine(PipeModel m, int? withClashes)
    {
        int done = m.Checks.Count(c => c.State == "done");
        var parts = new List<string>();
        // R35: a check whose receipt could not be read is counted apart, never as finished with nothing found
        int unread = Unread(m);
        // O4b-2: a check whose search is not finished and has no row is counted apart, never as finished or as found nothing
        int unfinished = UnfinishedSearches(m);
        // O6-4: a check whose search had nowhere to look and has no row is counted apart, in its own words
        int nowhere = NowhereSearches(m);
        if (withClashes is null) { if (done - unread - unfinished - nowhere > 0) parts.Add($"{done - unread - unfinished - nowhere} finished"); }
        else if (withClashes > 0) parts.Add($"{withClashes} found clashes");
        int comparedNothing = m.Checks.Count(c => c.State == "done" && c.Result == CheckCoverage.NothingCompared);   // B21: never counted as found nothing
        // R3, V3-1: a check whose rows are all the mod's own, could not be sorted or are held in another check's row found
        // something, just no clash to review: its class and words are its tube's (CheckStatusWords)
        var other = withClashes is null ? [] : m.Checks.Where(c => c.State == "done" && ScanPipeline.ClassOf(c) == CheckStatusWords.CheckClass.OtherRows).ToList();
        int noClash = other.Count;
        if (noClash > 0) parts.Add($"{noClash} " + CheckStatusWords.OtherRowsWords(other.Any(c => c.Own > 0), other.Any(c => c.Unsorted > 0), other.Any(c => c.Held > 0)));
        if (done - withClashes - comparedNothing - noClash - unread - unfinished - nowhere > 0) parts.Add($"{done - withClashes - comparedNothing - noClash - unread - unfinished - nowhere} found nothing");
        if (comparedNothing > 0) parts.Add($"{comparedNothing} compared nothing");
        if (unread > 0) parts.Add($"{unread} whose counts could not be read");
        if (unfinished > 0) parts.Add($"{unfinished} whose search is not finished");
        if (nowhere > 0) parts.Add($"{nowhere} that had nowhere to look");
        parts.AddRange(Others(m));
        return parts.Count == 0 ? $"None of the {m.Planned} checks has a result." : $"Of the {m.Planned} check{(m.Planned == 1 ? "" : "s")}, {And(parts)}.";
    }

    /// <summary>Details' line on what the checks of a finished scan could not judge, in the modder's words
    /// (<see cref="ProbeNames.Population"/>); what has no plain name here is left to the scan's log. Null when every check
    /// judged everything it read.</summary>
    internal static string? UnjudgedLine(IReadOnlyList<(string Check, List<Launcher.Unjudgeable> Populations)> unjudged, string? status = null)
    {
        if (unjudged.Count == 0) return null;
        static string N(long n) => n.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
        var each = unjudged.Select(u =>
        {
            var named = u.Populations.Where(p => ProbeNames.Population(p.Population, u.Check) is not null).Select(p => $"{N(p.Count)} {ProbeNames.Population(p.Population, u.Check)}{ByReason(p)}").ToList();
            // a population with no plain name here: its count, without a name the page cannot vouch for
            long other = u.Populations.Where(p => ProbeNames.Population(p.Population, u.Check) is null).Sum(p => p.Count);
            if (other > 0) named.Add($"{N(other)} {(named.Count == 0 ? "" : "more ")}item{(other == 1 ? "" : "s")} it does not name");
            return $"{ProbeNames.Of(u.Check)}: {And(named)}";
        });
        // the scan's STATUS.md lists every population by the check's own reason (pipeline.log does not)
        // R125: the objects whose route a navcut box decides, and what to try for them
        long navcut = unjudged.SelectMany(u => u.Populations).Where(p => p.Population == RouteObstacles)
                              .SelectMany(p => p.Reasons).Where(r => r.Key.StartsWith("Navcut", StringComparison.Ordinal)).Sum(r => r.Count);
        return "What some checks could not judge, so those were not checked for clashes: " + string.Join("; ", each) + "."
               + (navcut > 0 ? $" SkyWright cannot tell whether a character gets past the {N(navcut)} object{(navcut == 1 ? "" : "s")} near navcut boxes. SkyWright removes whole navmesh triangles, so it may miss a path past a box. Check these routes in the game." : "")
               + (status is null ? "" : $" {status} lists each by the check's own reason.");
    }

    /// <summary>The route checks' population whose reasons are said one by one (R125).</summary>
    const string RouteObstacles = "route obstacles";

    /// <summary>R125: the route obstacles a check could not test, by reason in the modder's words, largest first; other
    /// populations keep their one name, which already says what they could not judge.</summary>
    static string ByReason(Launcher.Unjudgeable p) => p.Population != RouteObstacles || p.Reasons.Count == 0 ? ""
        : " (" + string.Join(", ", p.Reasons.OrderByDescending(r => r.Count).ThenBy(r => r.Key, StringComparer.Ordinal)
                                          .Select(r => $"{r.Count.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} {CheckCoverage.KeyWords(r.Key)}")) + ")";

    internal const string BlockedTip = "A write or re-check is running in the 3D view; a scan can start when it has finished.";

    /// <param name="own">The mod's own issues the results list (only under "Everything", items 61 (a) and 49): with no clash
    /// to review, the button reviews those.</param>
    internal static Buttons For(bool running, bool done, int clashes, bool one, string? blocked, int own = 0)
    {
        bool review = done && (clashes > 0 || own > 0);
        static string N(int n) => n.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
        string main = running ? "Abort" : review ? (clashes > 0 ? $"Review {N(clashes)} clash{(clashes == 1 ? "" : "es")}" : $"Review {N(own)} issue{(own == 1 ? "" : "s")} in the mod")
                    : "Check load order";
        // while a write or re-check runs in the 3D view, no button offers a scan (it would be refused until it ends)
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
