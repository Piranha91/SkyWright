using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Workbench;

/// <summary>The Start page's comb (Piranha's item 36): a spine down the left and one tooth per check, top to bottom in the
/// order the scan runs them (ScanSchedule); each tooth is that check's bar, growing rightward. The checks that are ready
/// together (ScanSchedule.Groups) share one stretch of the spine, apart from the next group's by a gap; a thin line is a
/// check that does not apply, is switched off or is held back. A tube fills from its two runs (without the selected mods,
/// with them), with a notch where one run ends and the next begins (the scan may leave a check there and come back): a
/// level only from a real counter (ScanPipeline); a run with none shows the moving "working" stripes across its half,
/// never a level. Getting ready says how long its current step has run. Built in code.
/// Motion: one shared striped brush whose offset is animated (15 frames a second) only while a run is working, the window
/// is not minimised and Windows shows animations; a bend's colour runs in once when the tube before it finishes.</summary>
internal static class PipelineView
{
    const string Blue = "#3D8BFD", Fill = "#286AC4", Grey = "#3F3F46", Amber = "#F0B429";
    static readonly Grid Root = new() { Margin = new Thickness(0, 12, 0, 0) };
    static readonly Dictionary<string, Tube> Tubes = new(StringComparer.Ordinal);
    /// <summary>The spine's parts: each group's stretch lights when a check of it has started, each tooth's stub when its
    /// check has; the joint between two groups when the first is over.</summary>
    static readonly List<(Border Part, Func<PipeModel, bool> Lit)> Spine = new();
    static readonly Dictionary<string, Border> Lines = new(StringComparer.Ordinal);
    static string? _shape;
    static bool _animating;
    static readonly TranslateTransform Flow = new();
    /// <summary>The stripes every working run shares: one animation moves them all.</summary>
    static readonly LinearGradientBrush Stripes = new()
    {
        MappingMode = BrushMappingMode.Absolute, StartPoint = new Point(0, 0), EndPoint = new Point(28, 0), SpreadMethod = GradientSpreadMethod.Repeat, Transform = Flow,
        GradientStops = { new GradientStop(Color.FromArgb(0x6B, 0x3D, 0x8B, 0xFD), 0), new GradientStop(Color.FromArgb(0x14, 0x3D, 0x8B, 0xFD), 0.5), new GradientStop(Color.FromArgb(0x6B, 0x3D, 0x8B, 0xFD), 1) },
    };

    /// <summary>Called with a check id, the switch's new state and the switch itself when the modder flips a switch (before a
    /// scan, or on a finished page for the next one).</summary>
    internal static Action<string, bool, FrameworkElement>? Switched;
    /// <summary>The checks the next scan runs (the launcher's switches as they stand); set by the page. A switch drawn on a
    /// finished page shows this, not what the last scan ran (item 58).</summary>
    internal static Func<IReadOnlyCollection<string>>? NextScan;
    static readonly Dictionary<string, ToggleButton> Switches = new(StringComparer.Ordinal);

    /// <summary>A check's switch as drawn now, or null when its row has none (the state tools and tests).</summary>
    internal static ToggleButton? SwitchOf(string id) => Switches.GetValueOrDefault(id);

    internal static UIElement Element => Root;

    /// <summary>The name of a tube's status row (its words and its clock), for reading the line it shows.</summary>
    internal const string StatusRowName = "TubeStatus";

    sealed class Tube
    {
        internal required Border Shell;
        internal required ColumnDefinition FillCol, WorkCol, RestCol;
        internal required Rectangle FillRect, WorkRect;
        internal required TextBlock Name, Status, Clock;
        internal required Border Pill;
        internal required Grid Words, Row;
        internal ToggleButton? Switch;
        internal bool Rev, Lane, Held;
        // a result (no clock, not running) is never cut: Under when it sits on its own line under the name (correction A1)
        internal bool Result, Under;
        internal double H;
        internal required Canvas Notches;
        internal double[] Stops = Array.Empty<double>();
    }

    /// <summary>The clock Getting ready's step time is read from (tests set it).</summary>
    internal static Func<DateTime> Now = () => DateTime.UtcNow;
    static int _prepPart = -1;
    static DateTime _prepSince;

    static SolidColorBrush B(string hex) => Theme.Brush(hex);

    // ---- a check's right-click: run it alone, or read what it does (the jobs the Advanced tiles had)
    /// <summary>Why <c>id</c> cannot run on its own now (one sentence), or null when it can; set by the page.</summary>
    internal static Func<string, string?>? WhyNotAlone;
    /// <summary>Runs <c>id</c> on its own; set by the page.</summary>
    internal static Action<string>? RunAlone;
    /// <summary>Stops <c>id</c> while the scan goes on (what the Advanced tile's Abort did); set by the page. Its second
    /// argument says whether the channel drawn last shows the check running at the moment of the click (the menu may have
    /// opened while it ran and been clicked after it ended).</summary>
    internal static Action<string, bool>? StopAlone;
    /// <summary>The titles of the other checks the same program does in the scan going now, which stop with <c>id</c>; set by
    /// the page.</summary>
    internal static Func<string, IReadOnlyList<string>>? SharesWith;
    // the checks running now, from the model drawn last: only their tubes offer Stop this check
    static readonly HashSet<string> RunningNow = new(StringComparer.Ordinal);
    static readonly Dictionary<string, ContextMenu> Menus = new(StringComparer.Ordinal);

    /// <summary>A check's right-click menu, for the state tools and tests; null for a step that is not a check.</summary>
    internal static ContextMenu? MenuOf(string id) => Menus.GetValueOrDefault(id);

    static ContextMenu? Menu(string id, FrameworkElement on)
    {
        if (ProbeNames.Says(id).Length == 0) return null;                     // Getting ready and Collecting are not checks
        var run = new MenuItem { Header = "Run only this check" };
        run.Click += (_, _) => RunAlone?.Invoke(id);
        ToolTipService.SetShowOnDisabled(run, true);
        var help = new MenuItem { Header = "What this check does and how it works" };
        help.Click += (_, _) => ProbeHelpPopup.Show(id, on);
        var stop = new MenuItem { Header = "Stop this check", Visibility = Visibility.Collapsed, ToolTip = "stop this check now; the rest of the scan goes on" };
        stop.Click += (_, _) => StopAlone?.Invoke(id, RunningNow.Contains(id));        // re-checked at the click, not when the menu opened
        var menu = new ContextMenu { Tag = id, Items = { run, help, stop } };
        menu.Opened += (_, _) => Prepare(menu);
        Menus[id] = menu;
        return menu;
    }

    /// <summary>Set the menu's items for now: Run only this check is greyed with its reason when it cannot run alone.</summary>
    internal static void Prepare(ContextMenu m)
    {
        if (m.Tag is not string id || m.Items[0] is not MenuItem run || m.Items[1] is not MenuItem help) return;
        var why = WhyNotAlone?.Invoke(id);
        run.IsEnabled = why is null;
        run.ToolTip = why ?? $"scan your load order with \"{ScanPipeline.ShortName(id)}\" alone";
        help.IsEnabled = ProbeHelp.Of(id) is not null;
        if (m.Items.Count > 2 && m.Items[2] is MenuItem stop)
        {
            stop.Visibility = StopAlone is not null && RunningNow.Contains(id) ? Visibility.Visible : Visibility.Collapsed;
            // a check whose program also does another check stops that one too: said before the press (review round 5, 2)
            var also = stop.Visibility == Visibility.Visible ? SharesWith?.Invoke(id) ?? Array.Empty<string>() : Array.Empty<string>();
            string named = string.Join(" and ", also.Select(t => $"\"{t}\""));
            stop.Header = also.Count == 0 ? "Stop this check" : $"Stop this check and {named}";
            stop.ToolTip = also.Count == 0 ? "stop this check now; the rest of the scan goes on"
                : $"stop this check now, and {named} with it (the same program does both); the rest of the scan goes on";
        }
    }

    /// <summary>A tube's tooltip: what its check looks for (<see cref="ProbeNames.Says"/>); none for the steps around them.</summary>
    static string? Says(string id) => ProbeNames.Says(id) is { Length: > 0 } s ? s : null;

    /// <summary>The tooltip a check's tube shows now, for the state tools and tests; null when it shows none.</summary>
    internal static string? TipOf(string id) =>
        Tubes.TryGetValue(id, out var t) ? (t.Shell.Parent as FrameworkElement)?.ToolTip as string
        : Lines.TryGetValue(id, out var l) ? (l.Parent as FrameworkElement)?.ToolTip as string : null;

    /// <summary>Draw <paramref name="m"/>. The rows are rebuilt only when the checks or their bypasses change; otherwise
    /// each tube's fill, stripes, words and colours are set in place.</summary>
    internal static void Show(PipeModel m, string mod, Func<string?, double?> usual)
    {
        bool ready = m.Phase == "ready";
        // no scan running (before one, or once one has ended): every check's row has its switch for the next scan (item 58)
        bool idle = ready || Ended(m);
        var shape = (ready ? "R|" : idle ? "E|" : "S|") + string.Join(",", m.Checks.Select(c => c.Id + ":" + (c.Bypass ?? "")));
        if (shape != _shape) { _shape = shape; Build(m, ready, idle); }
        // what the next scan runs: before a scan the channel's own bypasses say it; after one, the launcher's switches
        var next = ready ? null : NextScan?.Invoke();
        _running = m.Checks.FirstOrDefault(c => c.State == "running")?.Id;
        RunningNow.Clear();
        foreach (var c in m.Checks.Where(c => c.State == "running")) RunningNow.Add(c.Id);
        int row = 0;
        // Getting ready: four parts, the one going now working
        var prep = Tubes["prep"];
        bool prepDone = m.PrepPart >= 4;
        // a scan stopped or failed while getting ready: that step says so and its stripes stop
        bool halted = m.Phase is "stopped" or "failed";
        // a step that has no counter says how long it has run, so a long one reads as alive (Piranha's item 14)
        // the time is the step's own, from the run's record; before the run has one, counted here from when the scan left
        // "ready" (the idle page also has part 0, so a change of part alone would count from the page's first draw)
        int prepKey = ready ? -1 : m.PrepPart;
        if (prepKey != _prepPart) { _prepPart = prepKey; _prepSince = Now(); }
        double stepTime = m.StepSeconds ?? (Now() - _prepSince).TotalSeconds;
        string prepWords = ready ? "" : prepDone ? "done" : halted ? (m.Phase == "stopped" ? "stopped" : "ended with an error")
            : $"{PipeModel.PrepWords[m.PrepPart]} · {ScanPipeline.Clock(stepTime)}";
        Set(prep, ready ? 0 : prepDone ? 1 : m.PrepPart / 4.0, !ready && !prepDone && !halted ? 0.25 : 0, ready ? "ready" : prepDone || halted ? "done" : "active", ready,
            prepWords, null, stops: new[] { 0.25, 0.5, 0.75 });
        row++;
        foreach (var c in m.Checks)
        {
            if (Tubes.TryGetValue(c.Id, out var t))
            {
                var (k, w) = ScanPipeline.Fill(c);
                var run = c.Without.State is "running" or "stopped" ? (c.Without, false) : (c.With, true);
                // with no earlier scans to go by, the run with the mods is shown beside the time the run without them took
                double? without = run.Item2 && c.Without.State == "done" ? c.Without.Seconds : null;
                string status = ready ? "" : c.State switch
                {
                    "running" => ScanPipeline.RunWords(mod, run.Item2, run.Item1, usual(run.Item1.Exe), run.Item2 ? m.WithSetup : m.WithoutSetup, without),
                    "done" when m.Phase == "done" => c.Found is { } n ? (n > 0 ? $"{n} to review" : "nothing found") : c.Result ?? "done",
                    "done" => "done",
                    "failed" => c.End?.Word ?? "ended without a result",
                    "blocked" => "could not run here",
                    "stopped" => "stopped",
                    "waiting" when c.WaitsForMemory => "waiting for memory",
                    _ => "",
                };
                bool pill = m.Phase == "done" && (c.Found is > 0 || c.Found is null && c.Result == "found something");
                bool off = ready && c.Bypass == "switched off";
                Set(t, off ? 0 : k, w,ready ? "ready" : c.State switch { "done" => "done", "running" => "active", "failed" or "stopped" or "blocked" => "done", _ => "wait" },
                    ready, status, pill ? status : null, failed: c.State == "failed", stops: Stops(c));
                // a finished bar says how long its check took, not "done" (item 43)
                if (ScanPipeline.FinishedTip(c) is { } finished) t.Pill.ToolTip = finished;
                if (t.Switch is { } sw) sw.IsChecked = next?.Contains(c.Id) ?? c.Bypass is null;
                // a check runcontrol refused to start says why in its tooltip, in runcontrol's own sentence; one that ended
                // without a result says what happened and what to try, in the page's own (CheckEnds)
                // a run in passes says its time to compare with here, not on the tube
                string? compare = c.State == "running" && run.Item1.Pass is not null && run.Item1.Count is null
                    ? ScanPipeline.TimeToCompare(usual(run.Item1.Exe), without) : null;
                if (t.Shell.Parent is FrameworkElement holder)
                    holder.ToolTip = Finished(c, WithHeld(c.Id, Tip(c.Id, ((c.Why ?? c.End?.Sentence) is { } why ? why : c.Sweep ? SweepNote : null) is { } note
                        ? note + (compare is null ? "" : $" This run so far: {ScanPipeline.Clock(run.Item1.Seconds)}; {compare}.")
                        : compare is null ? null : $"This run so far: {ScanPipeline.Clock(run.Item1.Seconds)}; {compare}.")));
            }
            else if (Lines.TryGetValue(c.Id, out var line))
            {
                line.Background = B(Passed(m, c.Id) ? Blue : Grey);
                if (Switches.TryGetValue(c.Id, out var lsw)) lsw.IsChecked = next?.Contains(c.Id) ?? c.Bypass is null;
                // a held-back check's reason, under what it looks for
                if (line.Parent is FrameworkElement holder) holder.ToolTip = Tip(c.Id, c.Why);
            }
        }
        var collect = Tubes["collect"];
        Set(collect, m.CollectState == "done" ? 1 : 0, m.CollectState == "running" ? 1 : 0, ready ? "ready" : m.CollectState switch { "done" => "done", "running" => "active", _ => "wait" },
            ready, m.CollectState switch { "done" => "done", "running" => "writing what the checks found", "stopped" => "stopped", _ => "" }, null);
        // the spine carries colour to each part the scan has reached
        foreach (var (part, lit) in Spine) Pour(part, !ready && lit(m));
        Animate(m.Checks.Any(c => c.State == "running" && (c.Without is { State: "running", Fraction: null } || c.With is { State: "running", Fraction: null }))
                || m.Phase == "preparing" || m.CollectState == "running");
    }

    /// <summary>A finished check's tooltip: how long it took first, then the rest.</summary>
    static string? Finished(PipeCheck c, string? tip) => ScanPipeline.FinishedTip(c) is not { } f ? tip : tip is null ? f : f + Environment.NewLine + Environment.NewLine + tip;

    /// <summary>A sweep check's tooltip line: why its bar waits half full while the other checks of its group run.</summary>
    internal const string SweepNote = "One of a group of checks that each run without the mod first, then each again with it. The left half of its bar is the run without the mod, the right half the run with it; the bar waits half full in between.";

    /// <summary>A held-back check's tooltip ends with why it is held back (item 33), in the page's one plain reason.</summary>
    static string? WithHeld(string id, string? tip) => HeldNote(id) is not { } held ? tip : tip is null ? held : tip + Environment.NewLine + Environment.NewLine + held;

    /// <summary>"Not validated: why", for a check SkyWright holds back; null for any other.</summary>
    internal static string? HeldNote(string id) => ProbeNames.Says(id).Length > 0 && Launcher.IsHeld(id)
        ? $"Not validated: {Launcher.HeldReasonOf(id)}." : null;

    /// <summary>What a check looks for, then a second paragraph when there is one.</summary>
    static string? Tip(string id, string? more) =>
        more is null ? Says(id) : (Says(id) is { } says ? says + Environment.NewLine + Environment.NewLine : "") + more;

    /// <summary>Where a check's bar has a notch: between its runs (without the mods, with them; a setup with nothing to
    /// measure takes no part of the bar), the places the scan may stop and come back.</summary>
    internal static double[] Stops(PipeCheck c)
    {
        int runs = new[] { c.Without, c.With }.Count(r => r.State != "na");
        return runs < 2 ? Array.Empty<double>() : Enumerable.Range(1, runs - 1).Select(k => (double)k / runs).ToArray();
    }

    /// <summary>Whether a step has begun: a check with a run under way or over, or Collecting once it runs.</summary>
    static bool Started(PipeModel m, string id)
    {
        if (id == "collect") return m.CollectState != "waiting";
        var c = m.Checks.FirstOrDefault(x => x.Id == id);
        if (c is null) return false;
        if (c.State == "bypass") return Passed(m, id);
        return c.State != "waiting" || c.Without.State is not ("waiting" or "na") || c.With.State is not ("waiting" or "na");
    }

    /// <summary>Whether the channel has passed a point: the step or check is over (finished, refused, ended without a result
    /// or stopped; a bypass is passed once the check before it is).</summary>
    internal static bool Passed(PipeModel m, string id)
    {
        if (id == "prep") return m.PrepPart >= 4 && m.Phase != "ready";
        if (id == "sweep") return m.Checks.Where(c => c.Sweep && c.Bypass is null).All(c => c.State is "done" or "failed" or "blocked" or "stopped");
        int i = m.Checks.ToList().FindIndex(c => c.Id == id);
        if (i < 0) return false;
        var c = m.Checks[i];
        if (c.Bypass is not null) return i == 0 ? Passed(m, "prep") : Passed(m, m.Checks[i - 1].Id);
        return c.State is "done" or "failed" or "blocked" or "stopped";
    }

    /// <summary>The width of the spine's column, and the spine's own thickness.</summary>
    const double SpineCol = 30, SpineW = 6;

    /// <summary>Whether the scan drawn has ended (finished, stopped or ended with an error).</summary>
    internal static bool Ended(PipeModel m) => m.Phase is "done" or "stopped" or "failed";

    /// <summary>The bypasses whose row keeps a switch: a check the modder can turn on for a scan (switched off, held back, or
    /// left out of the last scan); not one that cannot run here.</summary>
    static bool Switchable(string? bypass) => bypass is "switched off" or Launcher.HeldBypass or "not in this scan";

    static void Build(PipeModel m, bool ready, bool idle)
    {
        Root.Children.Clear(); Root.RowDefinitions.Clear(); Root.ColumnDefinitions.Clear(); Tubes.Clear(); Spine.Clear(); Lines.Clear(); Menus.Clear(); Switches.Clear();
        Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(SpineCol) });
        Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        // the teeth: Getting ready, each check in run order, Collecting the results; each with its group (the steps around
        // the checks are groups of their own)
        var group = ScanPipeline.GroupOf(Launcher.Registry());
        // at rest the steps around the checks are named as steps, not as work going on (item 40: "Getting ready" read as a
        // scan that had started)
        var teeth = new List<(string Id, int Group, FrameworkElement El)> { ("prep", -1, MakeTube("prep", ready ? RestPrep : "Getting ready", false, 28, rev: false, null)) };
        foreach (var c in m.Checks)
            teeth.Add((c.Id, group.GetValueOrDefault(c.Id, int.MaxValue - 1),
                c.Bypass is not null ? BypassLine(c.Id, $"{c.Name} · {c.Bypass}", idle && Switchable(c.Bypass) ? c.Id : null, 28)
                                     : MakeTube(c.Id, c.Name, false, 28, rev: false, idle ? c.Id : null)));
        teeth.Add(("collect", int.MaxValue, MakeTube("collect", ready ? RestCollect : "Collecting the results", false, 28, rev: false, null)));
        // rows: a tooth, then a gap (wider between groups, where the spine breaks)
        int row = 0;
        var firstRow = new Dictionary<int, int>(); var lastRow = new Dictionary<int, int>();
        var ids = new Dictionary<int, List<string>>();
        for (int i = 0; i < teeth.Count; i++)
        {
            var (id, g, el) = teeth[i];
            // a skipped check's label may wrap to a second line at a narrow width rather than be cut off: its row grows
            Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, MinHeight = 28 });
            Grid.SetRow(el, row); Grid.SetColumn(el, 1);
            el.Margin = new Thickness(0);
            Root.Children.Add(el);
            if (!firstRow.ContainsKey(g)) firstRow[g] = row;
            lastRow[g] = row;
            (ids.TryGetValue(g, out var l) ? l : ids[g] = new()).Add(id);
            // the tooth's stub from the spine
            var stub = new Border { Height = SpineW, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(SpineW + 2, 0, 0, 0), Background = B(Grey),
                                    CornerRadius = new CornerRadius(0, 3, 3, 0) };
            Grid.SetRow(stub, row); Grid.SetColumn(stub, 0);
            Root.Children.Add(stub);
            string tid = id;
            Spine.Add((stub, mm => Started(mm, tid) || Passed(mm, tid)));
            row++;
            if (i < teeth.Count - 1)
            {
                bool between = teeth[i + 1].Group != g;
                Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(between ? 16 : 8) });
                if (between)
                {
                    // the joint to the next group: a thin line down the spine's middle, lit once this group is over
                    var joint = new Border { Width = 2, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(SpineW / 2 + 1, 0, 0, 0), Background = B(Grey) };
                    Grid.SetRow(joint, row); Grid.SetColumn(joint, 0);
                    Root.Children.Add(joint);
                    var done = ids[g].ToList();
                    Spine.Add((joint, mm => done.All(d => Passed(mm, d))));
                }
                row++;
            }
        }
        // each group's stretch of the spine, top of its first tooth to bottom of its last; a group of several checks says
        // what it is in its tooltip
        foreach (var g in firstRow.Keys)
        {
            var members = ids[g].ToList();
            var part = new Border { Width = SpineW, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(2, 4, 0, 4), CornerRadius = new CornerRadius(3), Background = B(Grey) };
            Grid.SetRow(part, firstRow[g]); Grid.SetRowSpan(part, lastRow[g] - firstRow[g] + 1); Grid.SetColumn(part, 0);
            if (members.Count > 1)
            {
                part.ToolTip = GroupTip;
                Panel.SetZIndex(part, 1);
            }
            Root.Children.Add(part);
            Spine.Add((part, mm => members.Any(d => Started(mm, d) || Passed(mm, d))));
        }
    }

    /// <summary>The first and last teeth's names before a scan starts (and after one was aborted).</summary>
    internal const string RestPrep = "Preparation", RestCollect = "Results";

    /// <summary>A group's tooltip on the spine.</summary>
    internal const string GroupTip = "These checks need nothing from one another, so they can run at the same time.";

    /// <summary>The spine's parts, for the state tools and tests: how many there are and which are lit now.</summary>
    internal static (int Parts, int Lit) SpineState() => (Spine.Count, Spine.Count(p => p.Part.Background is SolidColorBrush b && b.Color == (Color)ColorConverter.ConvertFromString(Blue)));

    static FrameworkElement BypassLine(string id, string label, string? switchFor, double h)
    {
        // the label has the row's width less the switch's column, and wraps there rather than run under the switch and be
        // cut off (the held-back rows at a narrow panel, 2026-12-08)
        var g = new Grid { MinHeight = h, ToolTip = Says(id), Background = Brushes.Transparent };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ContextMenu = Menu(id, g);
        var line = new Border { Height = 6, CornerRadius = new CornerRadius(3), VerticalAlignment = VerticalAlignment.Center, Background = B(Grey) };
        Grid.SetColumnSpan(line, 2);
        Lines[id] = line;
        g.Children.Add(line);
        g.Children.Add(new Border
        {
            Background = B(Theme.Back), Padding = new Thickness(12, 2, 12, 2), Margin = new Thickness(0, 2, 0, 2), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = label, FontSize = 12, Foreground = B(Launcher.IsHeld(id) ? Theme.HeldBack : Theme.Dim), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center },
        });
        if (switchFor is not null) { var sw = MakeSwitch(switchFor, false, h); Grid.SetColumn(sw, 1); g.Children.Add(sw); }
        return g;
    }

    static ToggleButton MakeSwitch(string id, bool lane, double h)
    {
        var sw = new ToggleButton
        {
            Style = (Style)Theme.Dark["Pill"], HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, lane ? 6 : 10, 0), LayoutTransform = lane ? new ScaleTransform(0.7, 0.7) : new ScaleTransform(0.85, 0.85),
            ToolTip = "run this check when you check your load order",
        };
        // a held-back check's switch: off at every start, its tooltip why it is held back; greyed with the reason when a scan
        // cannot run it at all (item 33: no switch that does nothing)
        if (HeldNote(id) is { } held)
        {
            var cannot = Launcher.Registry().FirstOrDefault(c => c.Id == id) is { } rc ? Launcher.HeldCannotRun(rc) : null;
            sw.IsEnabled = cannot is null;
            ToolTipService.SetShowOnDisabled(sw, true);
            sw.ToolTip = cannot is null ? held + " Switch it on to run it in your next scan; it is off again when SkyWright starts."
                                        : held + $" It cannot be switched on: {cannot}.";
        }
        System.Windows.Automation.AutomationProperties.SetName(sw, "run " + ScanPipeline.ShortName(id));
        sw.Click += (_, _) => Switched?.Invoke(id, sw.IsChecked == true, sw);
        Switches[id] = sw;
        return sw;
    }

    static FrameworkElement MakeTube(string id, string name, bool lane, double h, bool rev, string? switchFor)
    {
        var fill = new ColumnDefinition { Width = new GridLength(0, GridUnitType.Star) };
        var work = new ColumnDefinition { Width = new GridLength(0, GridUnitType.Star) };
        var rest = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) };
        var inner = new Grid();
        // every bar fills from its left, whichever way the channel runs through its row, so a sweep check's left half is
        // always its run without the mod and its right half the run with it (correction 16)
        foreach (var col in new[] { fill, work, rest }) inner.ColumnDefinitions.Add(col);
        var fillRect = new Rectangle { Fill = B(Fill) };
        var workRect = new Rectangle { Fill = Stripes };
        Grid.SetColumn(fillRect, 0); Grid.SetColumn(workRect, 1);
        inner.Children.Add(fillRect); inner.Children.Add(workRect);
        // the notches between runs, over the fill: placed again whenever the tube's width changes
        var notches = new Canvas { IsHitTestVisible = false };
        Grid.SetColumnSpan(notches, 3);
        inner.Children.Add(notches);
        double r = h / 2;
        var shell = new Border
        {
            Height = h, CornerRadius = new CornerRadius(r), BorderThickness = new Thickness(2), BorderBrush = B(Grey), Background = B(Theme.Tile),
            Child = inner, ClipToBounds = true,
        };
        // the tube's content is clipped to its rounded shape
        shell.SizeChanged += (_, _) => inner.Clip = new RectangleGeometry(new Rect(0, 0, Math.Max(0, shell.ActualWidth - 4), Math.Max(0, shell.ActualHeight - 4)), r - 2, r - 2);
        // the name stays whole (correction 10): the status gives way, trimmed, with its whole words in its tooltip
        var nameText = new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, FontSize = lane ? 11 : 13, VerticalAlignment = VerticalAlignment.Center };
        bool held = HeldNote(id) is not null;
        var status = new TextBlock { FontSize = lane ? 11 : 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        // the running clock keeps its own column (round 3, point 9): the words before it shorten, the clock never does
        var clock = new TextBlock { FontSize = lane ? 11 : 12, VerticalAlignment = VerticalAlignment.Center, Foreground = B("#FFFFFF") };
        var statusRow = new Grid { Name = StatusRowName };
        statusRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        statusRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(clock, 1);
        statusRow.Children.Add(status); statusRow.Children.Add(clock);
        var pill = new Border { CornerRadius = new CornerRadius(9), Padding = new Thickness(9, 1, 9, 1), VerticalAlignment = VerticalAlignment.Center, Child = statusRow,
                                HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8, 0, 0, 0) };
        // with a switch at its right end, the words stop short of it, so a result beside the switch is not under it
        var words = new Grid { Margin = new Thickness(lane ? 12 : 14, 0, (lane ? 12 : 14) + (switchFor is null ? 0 : 46), 0), VerticalAlignment = VerticalAlignment.Center };
        words.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        words.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        words.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        words.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetColumn(pill, 1);
        words.Children.Add(nameText); words.Children.Add(pill);
        var g = new Grid { Height = h, ToolTip = WithHeld(id, Says(id)) };
        g.ContextMenu = Menu(id, g);
        g.Children.Add(shell); g.Children.Add(words);
        ToggleButton? sw = null;
        if (switchFor is not null) { sw = MakeSwitch(switchFor, lane, h); g.Children.Add(sw); }
        var tube = Tubes[id] = new Tube { Shell = shell, FillCol = fill, WorkCol = work, RestCol = rest, FillRect = fillRect, WorkRect = workRect, Name = nameText, Status = status, Clock = clock, Pill = pill, Switch = sw, Rev = rev, Lane = lane, Held = held, Notches = notches, Words = words, Row = g, H = h };
        notches.SizeChanged += (_, _) => PlaceNotches(tube);
        words.SizeChanged += (_, _) => Fit(tube);
        return g;
    }

    /// <summary>Draw a tube's notches at its stops (fractions of its length, from its left, where it fills from).</summary>
    static void PlaceNotches(Tube t)
    {
        t.Notches.Children.Clear();
        double w = t.Notches.ActualWidth, h = t.Notches.ActualHeight;
        if (w <= 0) return;
        foreach (var f in t.Stops)
        {
            double x = f * w;
            var n = new Rectangle { Width = 2, Height = Math.Max(0, h), Fill = B(Theme.Back), Opacity = 0.9 };
            Canvas.SetLeft(n, x - 1); Canvas.SetTop(n, 0);
            t.Notches.Children.Add(n);
        }
    }

    /// <summary>A tube's notches, for the state tools and tests.</summary>
    internal static IReadOnlyList<double> StopsOf(string id) => Tubes.TryGetValue(id, out var t) ? t.Stops : Array.Empty<double>();

    /// <summary>One tube: fill <paramref name="k"/> (0..1) and working stripes over <paramref name="w"/> after it; its state
    /// (ready, wait, active, done) sets the border and the name's colour; a found count shows amber on a dark pill.</summary>
    static void Set(Tube t, double k, double w, string state, bool ready, string status, string? pill, bool failed = false, double[]? stops = null)
    {
        if (stops is not null && !stops.SequenceEqual(t.Stops)) { t.Stops = stops; PlaceNotches(t); }
        // a full bar needs no stops marked
        t.Notches.Visibility = Math.Clamp(k, 0, 1) >= 1 ? Visibility.Collapsed : Visibility.Visible;
        k = Math.Clamp(k, 0, 1); w = Math.Clamp(Math.Min(w, 1 - k), 0, 1);
        t.FillCol.Width = new GridLength(k, GridUnitType.Star);
        t.WorkCol.Width = new GridLength(w, GridUnitType.Star);
        t.RestCol.Width = new GridLength(Math.Max(0, 1 - k - w), GridUnitType.Star);
        if (t.Shell.BorderThickness.Left >= 2) t.Shell.BorderBrush = B(state switch { "done" => Fill, "active" => Blue, _ => Grey });
        // a check left part done (the sweep comes back to it) keeps a readable name over its fill
        // a held-back check's name stays orange whatever its state (item 33)
        t.Name.Foreground = B(t.Held ? Theme.HeldBack : ready ? Theme.Text : state == "wait" ? (k > 0 ? Theme.Text : Theme.Dim) : "#FFFFFF");
        var (words, clock) = ScanPipeline.SplitClock(status);
        t.Status.Text = words;
        t.Clock.Text = clock is null ? "" : words.Length == 0 ? clock : " · " + clock;
        t.Clock.Visibility = clock is null ? Visibility.Collapsed : Visibility.Visible;
        t.Pill.ToolTip = status.Length == 0 ? null : status;              // its whole words when the tube trims them
        t.Status.Foreground = B(pill is not null ? Amber : failed ? "#F28B82" : state == "wait" ? Theme.Dim : "#FFFFFF");
        t.Status.FontWeight = pill is not null ? FontWeights.SemiBold : FontWeights.Normal;
        t.Clock.Foreground = t.Status.Foreground;
        t.Pill.Background = pill is not null ? B(Theme.Back) : Brushes.Transparent;
        t.Pill.Padding = pill is not null ? new Thickness(9, 1, 9, 1) : new Thickness(0);
        t.Pill.Visibility = status.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        t.Result = !ready && clock is null && state != "active";
        Fit(t);
    }

    /// <summary>A result is never cut (correction A1): when the name and the result do not fit side by side, the result goes on
    /// its own line under the name and the tube grows to hold it; words still changing (a running check's) keep their place
    /// and give way, trimmed, as correction 10 has it, so the row does not jump while a check runs.</summary>
    static void Fit(Tube t)
    {
        double room = t.Words.ActualWidth;
        if (room <= 0) return;
        bool under = t.Result && t.Pill.Visibility == Visibility.Visible
                     && t.Name.ActualWidth + 8 + t.Pill.Padding.Left + t.Pill.Padding.Right + WholeWidth(t.Status) > room;
        if (under == t.Under) return;
        t.Under = under;
        Grid.SetRow(t.Pill, under ? 1 : 0); Grid.SetColumn(t.Pill, under ? 0 : 1); Grid.SetColumnSpan(t.Pill, under ? 2 : 1);
        t.Pill.HorizontalAlignment = under ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        t.Pill.Margin = under ? new Thickness(0, 0, 0, 4) : new Thickness(8, 0, 0, 0);
        // on its own line a result wraps rather than cut, however narrow the window
        t.Status.TextWrapping = under ? TextWrapping.Wrap : TextWrapping.NoWrap;
        t.Status.TextTrimming = under ? TextTrimming.None : TextTrimming.CharacterEllipsis;
        t.Row.Height = under ? double.NaN : t.H;
        t.Shell.Height = under ? double.NaN : t.H;
        t.Shell.MinHeight = t.H;
    }

    /// <summary>The width a text block's words take on one line, uncut.</summary>
    static double WholeWidth(TextBlock b) =>
        new FormattedText(b.Text ?? "", System.Globalization.CultureInfo.CurrentUICulture, b.FlowDirection,
                          new Typeface(b.FontFamily, b.FontStyle, b.FontWeight, b.FontStretch), b.FontSize, Brushes.White,
                          VisualTreeHelper.GetDpi(b).PixelsPerDip).WidthIncludingTrailingWhitespace;

    /// <summary>The checks whose result the page shows cut short now (tests): a result wider than the room it is given.</summary>
    internal static IReadOnlyList<string> CutResults() => Tubes.Where(kv => kv.Value.Result && kv.Value.Pill.Visibility == Visibility.Visible
            && kv.Value.Status.ActualWidth > 0 && kv.Value.Status.TextTrimming != TextTrimming.None && WholeWidth(kv.Value.Status) > kv.Value.Status.ActualWidth + 0.5)
        .Select(kv => $"{kv.Key}: {kv.Value.Status.Text}").ToList();

    static void Pour(Border bend, bool passed)
    {
        var target = (Color)ColorConverter.ConvertFromString(passed ? Blue : Grey);
        var brush = bend.Background as SolidColorBrush;
        if (brush is not null && brush.Color == target) return;
        var fresh = new SolidColorBrush(brush?.Color ?? target);
        bend.Background = fresh;
        if (passed && bend.IsLoaded && Motion()) fresh.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(target, TimeSpan.FromMilliseconds(600)));
        else fresh.Color = target;
    }

    /// <summary>Animations are shown only when Windows shows them (Settings, Accessibility, Animation effects) and the
    /// window is not minimised.</summary>
    static bool Motion() => SystemParameters.ClientAreaAnimation && Application.Current?.MainWindow is not { WindowState: WindowState.Minimized };

    static void Animate(bool on)
    {
        on &= Motion();
        if (on == _animating) return;
        _animating = on;
        if (!on) { Flow.BeginAnimation(TranslateTransform.XProperty, null); return; }
        var a = new DoubleAnimation(0, 28, TimeSpan.FromSeconds(1.2)) { RepeatBehavior = RepeatBehavior.Forever };
        Timeline.SetDesiredFrameRate(a, 15);
        Flow.BeginAnimation(TranslateTransform.XProperty, a);
    }

    /// <summary>The check running now (drawn last), or null; and a check's tube, for the page to bring into view.</summary>
    internal static string? Running() => _running;
    internal static FrameworkElement? TubeElement(string id) => Tubes.TryGetValue(id, out var t) ? t.Shell : null;
    static string? _running;

    /// <summary>Whether the stripes are moving now, for the state tools and the cost measurement.</summary>
    internal static bool Animating => _animating;
}
