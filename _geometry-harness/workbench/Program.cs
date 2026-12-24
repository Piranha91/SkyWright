using System.Reflection;
using ViewProbe;

namespace Workbench;

/// <summary>Entry point: viewprobe's own command line builds the scene (cell, instance, profile, camera — anything
/// <c>viewprobe --interactive</c> takes), then hands it to the workbench window instead of the fly-through.</summary>
internal static class Program
{
    /// <summary>A piece this workbench takes from its layout: its WB_* override, else the build the workbench sits in,
    /// else the checkout it was built in (<see cref="HarnessShared.CheckoutLayout"/> owns where). One sentence when none.</summary>
    internal static string Piece(HarnessShared.CheckoutLayout.Piece p, string what) => HarnessShared.CheckoutLayout.Resolve(p, what);

    /// <summary>viewprobe in its own folder of this build (Probes\viewprobe\), as every check's probe runs: never the copy
    /// beside SkyWright.exe, whose files the running app holds (item 8). Throws the layout's sentence when no build is found.</summary>
    internal static string ViewprobeExe() => HarnessShared.CheckoutLayout.ProgramExe(Shell.Launcher.Engine.HarnessDir(), "viewprobe");

    /// <summary>The rulebook the in-process houseCARL reads: WB_CORPUS, else the build's (Data\\corpus.json).</summary>
    internal static string Corpus() => Piece(HarnessShared.CheckoutLayout.Piece.Corpus, "rulebook corpus.json");

    /// <summary>A 3D view choice changed (a layer, Draw through, the snap, a cell switch): kept with the rest, and a change
    /// not kept said on the banner, where the view's own changes are said (R27). RS1-1: the sentence is handed to the
    /// banner's one owner for a switch (<see cref="WorkbenchHost.ViewChoiceKept"/>), which says it with the switch's words.</summary>
    internal static void RememberViewChoice() => WorkbenchHost.ViewChoiceKept(Shell.Launcher.RememberViewSwitch());

    /// <summary>The start with --bundle or --instance: the last session's choices first (R62: the colours, controls, view
    /// choices, weather and report choice; no profile is opened), then the results. What could not be restored is said.</summary>
    internal static string[]? StartOnBundle(string[] args)
    {
        // R97: the sentence stays on the Start page's settings line (Launcher.SettingsNote); the bundle's own banners follow
        if (Shell.Launcher.RestoreChoicesOnly() is { } no) WorkbenchHost.Say(no);
        return OpenBundle(args);
    }

    /// <summary>--bundle DIR [--arm A]: verify and read the bundle, rank its rows, and turn the cells its rows sit in into
    /// a worklist (one placeholder shot per cell: the workbench frames the camera on the reference after each build), so
    /// viewprobe's worklist cell switch is what loads another conflict's cell. Returns viewprobe's arguments.</summary>
    static string[]? OpenBundle(string[] args)
    {
        ClashList.Current = null;                              // a check's results replace a loaded clash list
        var rest = new List<string>(); string? dir = null; string? arm = null; string? outDir = null;
        var givenChecked = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--bundle" && i + 1 < args.Length) dir = args[++i];
            else if (args[i] == "--arm" && i + 1 < args.Length) arm = args[++i];
            // Codex Q29-C: the results' own checked mod is the scene's (added below, once); checked-mod options given on the
            // command line are left out, so viewprobe and the scene's key never read two checked sets
            else if (args[i] == CheckedScope.UnreadFlag) givenChecked.Add(args[i]);
            else if (args[i] is CheckedScope.PluginsFlag or CheckedScope.MastersFlag && i + 1 < args.Length) givenChecked.Add(args[i] + " " + args[++i]);
            else { if (args[i] == "--out" && i + 1 < args.Length) outDir = args[i + 1]; rest.Add(args[i]); }
        }
        if (dir is null) return args;
        if (givenChecked.Count > 0)
            WorkbenchHost.Say($"the results' own checked mod is used for the 3D view; left out: {string.Join(" ", givenChecked)}");
        arm ??= BundleConflicts.DefaultArm(dir);               // the plan's review arm in manual mode, else baseline
        // the scene is built on the load order the check measured this arm on: the arm's candidate file the bundle carries
        // (its plugins and mod folders, a ticked mod MO2 has switched off included), as the re-check and the navmesh repair
        // already read it; not on the profile's own enabled list, which leaves that mod's objects out (items 21 and 25)
        var (label, missing) = SceneOrder(dir, arm, rest);
        if (missing is not null)
        {
            WorkbenchHost.Say($"the scene uses the profile's own load order: {missing}");
            Shell.SetBanner("The scene uses the profile's own load order.", missing.TrimEnd('.') + "; a mod MO2 has switched off is not drawn");
        }
        Shell.BundleOrder = LoadOrderSpec.FromArgs(rest, label);
        // its plugins' world-read files, in the background, on the scene's own --world-read and --world-read-cache
        if (Shell.BundleOrder is { } bo) WorldReadPrepare.Start(bo, WorldReadPrepare.SettingsFor(rest, Shell.Launcher.WorkFolder));
        var work = Environment.GetEnvironmentVariable("WB_OUT") is { Length: > 0 } o ? o : outDir ?? Path.Combine(Path.GetTempPath(), "workbench");
        Directory.CreateDirectory(work);
        var sevPath = Piece(HarnessShared.CheckoutLayout.Piece.Severity, "severity table workbench-severity.json");
        Shell.Severity = SeverityTable.Load(sevPath);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        // listed in the choice the scan was made with (items 61 (a) and 49); a scan made before the choice, in today's choice,
        // and the results say so (B4)
        Shell.Bundle = ReportChoice.ListIn(BundleConflicts.Open(dir, arm, Path.Combine(work, "bundle-verify.json"), Shell.Launcher.Engine),
                                           dir, Shell.Launcher.Report);
        // the session's writes read the load order the scene is built on (correction 1 to items 21 and 25): a patch that
        // moves an object of a mod MO2 has switched off gets that mod's plugin as a master
        if (WorkbenchHost.TargetFromEnv() is { } mt) WorkbenchHost.ManualTarget = ResultsTarget(mt, Shell.BundleOrder?.OrderFile, work);
        WorkbenchHost.Say($"bundle {Shell.Bundle.Dir}: plan {Shell.Bundle.PlanId}, arm {arm}; {Shell.Bundle.VerifySummary}; "
                          + FormattableString.Invariant($"verified and read in {sw.Elapsed.TotalSeconds:0.0} s"));
        foreach (var n in Shell.Bundle.Notes) WorkbenchHost.Say("bundle note: " + n);
        // the bundle's rows as read; one clash, one row (item 34) is the list's to apply, to the rows it shows
        Shell.Ranked = ConflictRanking.Rank(Shell.Bundle.Rows, Shell.Severity);
        Shell.Findings = FindingRanking.Rank(Shell.Bundle.Findings, Shell.Severity);
        var first = Shell.Visible.FirstOrDefault(r => r.Row.Cell is not null);
        // a review saved earlier reopens on the row it was on, so its cell (and that cell's edits) come back first
        try
        {
            IWorkbenchSurface live = new LiveSurface();
            if (SessionFile.PathFor(live.WorkFolder, Shell.Bundle.PlanId, arm).Path is { } sp
                && SessionFile.StartRank(SessionFile.Read(sp), Shell.Visible) is { } start
                && Shell.Visible.FirstOrDefault(r => r.Rank == start && r.Row.Cell is not null) is { } saved)
            {
                first = saved;
                WorkbenchHost.Say($"reopening the saved review on conflict {start}");
            }
        }
        catch (InvalidOperationException ex) { WorkbenchHost.Say(ex.Message); }
        var firstFinding = first is null ? Shell.Findings.FirstOrDefault(f => f.Row.Clickable) : null;
        if (first is null && firstFinding is null)
        {
            // nothing to build a scene for: the results are listed in the window, and the Start tab stays usable
            Shell.WorklistCells = Array.Empty<string>(); Shell.CurrentRow = null; Shell.PendingLand = null;
            if (Shell.Window is not null) { Shell.FillConflicts(); Shell.FillFindings(); }
            Shell.SetBanner(NothingToOpen(Shell.Ranked.Count, Shell.Findings.Count, Shell.Bundle.Access is { } access ? Shell.AllWarnings(access).Count() : 0));
            return null;
        }
        var cells = SessionCells.From(new[] { first?.Row.Cell }.Concat(Shell.Ranked.Select(r => r.Row.Cell)),
                                      new[] { firstFinding?.Row.Cell }.Concat(Shell.Findings.Where(f => f.Row.Clickable).Select(f => f.Row.Cell))).ToList();
        Shell.WorklistCells = cells;
        Shell.PendingLand = first?.Row.RefKey ?? firstFinding!.Row.RefKey;
        Shell.CurrentRow = first;
        var wl = new HarnessShared.WorklistFile("conflict review workbench: the cells the bundle's placed-object rows sit in",
            cells.Select(c => new HarnessShared.WorklistCell(c, new[] { new HarnessShared.WorklistShot(
                "placeholder pose: the workbench frames the camera on the asked-for reference once the cell is built", new[] { 0f, 0f, 0f }) })).ToList());
        var wlPath = Path.Combine(work, "workbench-worklist.json");
        HarnessShared.WorklistIo.Write(wlPath, wl);
        WorkbenchHost.Say($"{Shell.Ranked.Count} rows ranked ({Shell.Ranked.Count(r => r.InvolvesTarget)} name a target), {Shell.Findings.Count} Findings rows"
                          + (Shell.Bundle.Manual ? $" ({Shell.Bundle.RowsBefore + Shell.Bundle.FindingsBefore} more were there before the selected mods and are not listed)" : "")
                          + $"; {cells.Count} cell(s) in {wlPath}; opening on "
                          + (first is not null ? $"conflict {first.Rank}'s cell {first.Row.Cell}" : $"finding {firstFinding!.Rank}'s cell {firstFinding.Row.Cell}"));
        if (Shell.Window is not null) { Shell.FillConflicts(); Shell.FillFindings(); }   // a window the launcher opened first
        // R65, R67: the results' own scene is told the checked plugins and their masters, as every later scene is
        return new[] { "--worklist", wlPath }.Concat(rest).Concat(SceneDirector.CheckedArgs(Shell.Bundle.Scope)).ToArray();
    }

    /// <summary>The session's write target for opened results (<see cref="OpenBundle"/>): on the check's load order
    /// <paramref name="orderFile"/>, staged under <paramref name="work"/>, when the results carry one; on the profile's own
    /// order when they do not. When the order cannot be staged the results still open and every write is refused with the
    /// reason, which the log and the banner say (round 2, point 5).</summary>
    internal static WriteTarget ResultsTarget(WriteTarget target, string? orderFile, string work)
    {
        var own = target with { OrderProfileDir = null, CheckPlugins = null, AddedByCheck = null, SwitchedOnByCheck = null, WriteRefusal = null };
        if (orderFile is null) return own;
        try
        {
            var t = own.OnCheckOrder(orderFile, work);
            WorkbenchHost.Say($"writes read the check's load order, staged at {t.OrderProfileDir}");
            return t;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            // round 3, point 7: whatever stops the staging is one sentence; the reader's own words go to the log only
            var why = ex is InvalidOperationException
                ? ex.Message
                : $"the check's load order could not be read ({ex.Message.TrimEnd('.')}), so writes are off for these results; open the results again.";
            WorkbenchHost.Say("writes are off: " + why + (ex.InnerException is { } inner ? $" (the reader: {inner.Message})" : ""));
            Shell.SetBanner("Writes are off for these results.", why);
            return own with { WriteRefusal = why };
        }
    }

    /// <summary>Point a bundle's scene arguments at the load order the check measured <paramref name="arm"/> on: its
    /// candidate file, unless the arguments already name an order. Returns the order's label and, when the bundle does
    /// not carry that file, why the scene falls back to the profile's own enabled list.</summary>
    internal static (string Label, string? Missing) SceneOrder(string dir, string arm, List<string> rest)
    {
        if (rest.Contains("--order")) return ("the given load order", null);
        string cand;
        try { cand = BundleConflicts.CandidateFile(dir, arm); }
        catch (InvalidOperationException ex) { return ("the bundle's profile", ex.Message); }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or IOException)
        { return ("the bundle's profile", $"The plan.json of these results could not be read ({ex.Message.TrimEnd('.')}), so nothing in them can be checked again; scan again."); }
        rest.Add("--order"); rest.Add(cand);
        return ("the check's load order", null);
    }

    /// <summary>Why results opened with no scene, and what is listed. An access warning opens nothing by itself (it can be of
    /// many places); each interaction under it does.</summary>
    internal static string NothingToOpen(int conflicts, int findings, int access) =>
        access == 0 ? $"None of these results names a placed object the 3D view can show, so no scene was opened; the {conflicts} Conflicts and {findings} Findings rows are listed to read."
        : "No scene was opened, because no Conflicts or Findings row names a placed object the 3D view can show. "
          + (access == 1 ? "1 access warning is listed; click an interaction under it to see its place." : $"{access} access warnings are listed; click an interaction under one to see its place.");

    /// <summary>Open a bundle folder in the window that is already shown (the Open control): its rows fill the tabs and,
    /// when a row names a placed reference, its first cell is asked for as a scene. Needs the launcher's profile, or
    /// WB_INSTANCE, WB_PROFILE and WB_GAME_DATA, to know the load order the bundle was measured on.</summary>
    internal static string OpenBundleInWindow(string dir)
    {
        var l = Shell.Launcher;
        string? inst = l.Instance ?? Env("WB_INSTANCE"), prof = l.Profile ?? Env("WB_PROFILE");
        string? game = l.Game ?? (Env("WB_GAME_DATA") is { } gd ? Path.GetDirectoryName(Path.GetFullPath(gd.TrimEnd('\\', '/'))) : null);
        if (inst is null || prof is null || game is null)
            throw new InvalidOperationException("a bundle's rows are shown on the load order they were measured on: open that profile on the Start tab first, then open the bundle.");
        if (OpenBundleRefusal(Shell.Current?.Session) is { } no) throw new InvalidOperationException(no);
        // the launcher's profile is the bundle's order, and so its write target too: the navmesh repair reads the order and
        // writes under the launcher's Output Folder, as a run the launcher made does
        if (l.Instance is not null && l.Profile is not null && l.Game is not null)
            WorkbenchHost.ManualTarget = new WriteTarget(l.Instance, l.Profile, Path.Combine(l.Game, "Data"), l.Output);
        var opened = OpenBundle(new[] { "--bundle", dir, "--instance", inst, "--profile", prof, "--game", game });
        Shell.ShowTab("Conflicts");
        if (opened is null) return Shell.BannerText;
        var order = Shell.BundleOrder ?? LoadOrderSpec.FromArgs(opened, $"profile '{prof}'")!;
        var first = Shell.WorklistCells.FirstOrDefault() ?? throw new InvalidOperationException("the bundle names no cell to open.");
        // T3b (review T3, RT3-1 and RT3-5): this open is the first row's own (OpenBundle made it the open row), so its
        // ticket names that row and the request does not close it, whether a scene is shown or a build is running. The
        // object to land on is read first: taking a ticket drops the one it was left on.
        var land = Shell.PendingLand;
        var ticket = SceneDirector.BeginOpen();
        ticket.Row = Shell.CurrentRow?.Row.Identity;
        return SceneDirector.Request(new SceneRequest(order, first, land, "the check's first clash", ReadOnly: false), ticket: ticket);
    }
    /// <summary>Why another bundle cannot be opened over the scene's session now (its staged edits would be dropped), or null.</summary>
    internal static string? OpenBundleRefusal(EditSession? s) =>
        s is { Pending.Count: > 0, WriteRunning: { } writing } ? EditSession.WhileWriting(writing)
        : s is { Pending.Count: > 0 } ? $"opening another bundle would drop {s.Pending.Count} staged edit(s); write or undo them first." : null;
    static string? Env(string n) => Environment.GetEnvironmentVariable(n) is { Length: > 0 } v ? v : null;

    /// <summary>Item 13: before a scan closes the scene, whether to drop its unwritten staged edits (Cancel is the default).</summary>
    static bool AskDropStaged(int n) =>
        System.Windows.MessageBox.Show(Shell.Window!, $"{SceneDirector.StagedWords(n)} not written. Starting the scan closes the 3D view and drops {(n == 1 ? "it" : "them")}.",
            "Start the scan?", System.Windows.MessageBoxButton.OKCancel, System.Windows.MessageBoxImage.Warning, System.Windows.MessageBoxResult.Cancel)
        == System.Windows.MessageBoxResult.OK;

    /// <summary>Show a sentence that would otherwise go only to the log: a message box when no parent is capturing the
    /// output (a person started the app), nothing more when one is (the tests read standard error).</summary>
    static void Tell(string sentence)
    {
        if (Console.IsErrorRedirected) return;
        System.Windows.MessageBox.Show(sentence, "SkyWright", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
    }

    [STAThread]
    static int Main(string[] args)
    {
        SessionLog.Start();                                    // no console window: the log file holds what it would have shown
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            var said = $"the workbench stopped on an error it did not expect: {(e.ExceptionObject as Exception)?.GetBaseException().Message}";
            Console.Error.WriteLine("workbench: " + said + Environment.NewLine + e.ExceptionObject);
            Tell(said + (SessionLog.FilePath is { } p ? $" The details are in {p}." : ""));
        };
        // which build the pieces come from, overrides named; outside a build only the WB_* overrides can name them
        if (HarnessShared.CheckoutLayout.Locate(null, out var noLayout) is { } layout) WorkbenchHost.Say(layout.Describe());
        else WorkbenchHost.Say(noLayout + "; only the WB_* overrides name its pieces.");
        args = FrameSwitches(args);
        InteractiveViewer.Host = WorkbenchHost.Run;
        RenderStages.Tick = SceneDirector.Tick;                // the window is answered while a scene builds
        // no bundle and no scene asked for: the window first (the launcher, or the world of the profile MO2 started the workbench in)
        bool manual = !args.Contains("--bundle") && !args.Contains("--instance");
        int code = 0;
        string[]? first = null;
        if (!manual)
        {
            try { first = StartOnBundle(args); }
            catch (InvalidOperationException ex) { Console.Error.WriteLine("workbench: " + ex.Message); Tell(ex.Message); return 2; }
            ViewChoices.Changed += RememberViewChoice;   // as after the other start's restore: each view choice changed is kept
            if (first is null)
            {
                // a bundle with nothing to open: shown in the window with no scene; the Open control and the tabs still work
                var w0 = Shell.EnsureWindow("SkyWright — results");
                w0.Show();
                Shell.FillConflicts(); Shell.FillFindings();
            }
        }
        else
        {
            var window = Shell.EnsureWindow("SkyWright — start");
            window.Show();
            // free mode remembers the instance, profile and Output Folder between sessions (workbench-settings.json beside the exe)
            window.Dispatcher.BeginInvoke(async () =>
            {
                try { var said = await Shell.Launcher.RestoreAsync(); if (said != Launcher.NothingToRestore) LauncherView.Say(said, Shell.Launcher.RestoreDetail); }
                catch (Exception ex) { LauncherView.Say("the last session's settings could not be restored: " + ex.GetBaseException().Message); }
                ViewChoices.Changed += RememberViewChoice;   // item 65: after the restore, each view choice changed is kept
                LauncherView.Fill();
                OpenBar.OpenAtStart();                           // the Data folder MO2 started the workbench in, when it did
            });
        }
        // a scan closes the scene in this window (item 13): it waits only for a write or re-check, and asks before dropping
        // staged edits (no one to ask when the output is captured: they are kept and the scan refused)
        Shell.Launcher.RunBlocker = () => Shell.Current is { } h ? SceneDirector.ScanWait(h.Session.WriteRunning, h.Rechecking, h.NudgeBusy) : null;
        Shell.Launcher.BeforeRun = () => SceneDirector.CloseForScan(Console.IsErrorRedirected ? null : AskDropStaged);
        string? ready = null;
        // a scan's results come first (correction 2): an open scene of earlier results closes for them as soon as nothing
        // in it would be lost, and until then the banner says they are ready and what they wait for
        System.Windows.Threading.DispatcherTimer? readyRetry = null;
        string? readyWhy = null;
        void OfferResults()
        {
            if (ready is null) { readyRetry?.Stop(); return; }
            var why = SceneDirector.CloseForResults();
            if (why is null) { readyRetry?.Stop(); readyWhy = null; SceneDirector.Wake(); return; }
            if (why != readyWhy) Shell.SetBanner("The new scan's results are ready; they open here when the 3D view is free.", why);
            readyWhy = why;
            if (readyRetry is null) { readyRetry = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) }; readyRetry.Tick += (_, _) => OfferResults(); }
            readyRetry.Start();
        }
        Shell.Launcher.BundleReady += b => Shell.Window?.Dispatcher.BeginInvoke(() => { ready = b; OfferResults(); });
        // One loop for the life of the window: wait for something to show (a finished launcher run, a row or a cell asked
        // for), run viewprobe on it, and come back when its scene closes. A scene viewprobe could not build is said on the
        // banner and the window stays.
        while (true)
        {
            string[] run; LoadOrderSpec? order; SceneRequest? request = null;
            if (first is not null) { run = first; first = null; order = LoadOrderSpec.FromArgs(run, "the bundle's profile"); }
            else
            {
                if (ready is null && !SceneDirector.HasPending) SceneDirector.WaitIdle();
                if (Shell.Closed) break;
                if (ready is { } bundle)
                {
                    // the new results first: a row of the earlier results asked for meanwhile is not opened over them
                    ready = null; SceneDirector.Take();
                    var l = Shell.Launcher;
                    // the session's writes go under the launcher's Output Folder; its re-checks and files under the Work Folder
                    WorkbenchHost.ManualTarget = new WriteTarget(l.Instance!, l.Profile!, Path.Combine(l.Game!, "Data"), l.Output);
                    Environment.SetEnvironmentVariable("WB_OUT", Path.Combine(l.RunFolder!, "workbench"));
                    string[]? opened;
                    try { opened = OpenBundle(new[] { "--bundle", bundle, "--instance", l.Instance!, "--profile", l.Profile!, "--game", l.Game! }); }
                    catch (InvalidOperationException ex) { Shell.SetBanner("the run's bundle could not be opened: " + ex.Message); continue; }
                    if (opened is null) continue;                 // listed with no scene; another run can open the next
                    run = opened; order = LoadOrderSpec.FromArgs(run, $"profile '{l.Profile}'");
                }
                else if (SceneDirector.Take() is { } req)
                {
                    request = req;
                    run = SceneDirector.ArgsFor(req, RequestWork());
                    order = req.Order;
                }
                else continue;
            }
            var a = run.Contains("--interactive") ? run : run.Append("--interactive").ToArray();
            var entry = typeof(InteractiveViewer).Assembly.EntryPoint
                ?? throw new InvalidOperationException("viewprobe has no entry point");
            SceneDirector.Began(order, request, a);
            WorldReadFolder.Apply(Shell.Launcher.WorkFolder);   // the world read's prepared files under the Work Folder (WorldReadFolder.cs)
            object? r;
            try { r = entry.Invoke(null, new object[] { a }); }
            finally { SceneDirector.Ended(); }
            code = r is int c ? c : 0;
            if (Shell.Closed) break;
            if (SceneDirector.HasPending) continue;              // the scene closed for a request on another load order
            // closed for a new scan (its results open when it is done) or for a finished scan's results (they open next)
            if (SceneDirector.TakeClosedFor() is var closedFor and not SceneDirector.ClosedFor.None)
            {
                Shell.SwitchClock = null;
                var (text, more) = SceneDirector.ClosedBanner(closedFor);
                Shell.SetBanner(text, more);
                continue;
            }
            if (!manual && Shell.Window is null) break;          // the viewer stopped before any window: its exit code is the answer
            Shell.SwitchClock = null;
            Shell.SetBanner($"the viewer stopped (exit {code}) without a scene to show{(request is null ? "" : $" for cell {request.Cell}")}; its own sentence is in the workbench log.");
            if (Shell.Window is not null) { Shell.FillConflicts(); Shell.FillFindings(); }
            if (!manual && Environment.GetEnvironmentVariable("WB_SCRIPT") is { Length: > 0 }) break;   // a scripted run ends with its scene
        }
        Shell.StopServer();
        if (Shell.ExpectFailures > 0) { Console.Error.WriteLine($"workbench: {Shell.ExpectFailures} expectation(s) failed"); return 4; }
        return code;
    }

    /// <summary>The window's own switches, taken off the command line before viewprobe reads it: <c>--fps</c> shows the
    /// readout (as <c>WB_FPS=on</c>), <c>--fps-log PATH</c> writes the frame log from the first scene on (as <c>WB_FPS_LOG</c>),
    /// and <c>--mcp-port N</c> serves the state tools on that port (as <c>WB_MCP_PORT</c>), for a launcher such as MO2's
    /// Executables that passes arguments but not environment variables.</summary>
    internal static string[] FrameSwitches(string[] args)
    {
        var rest = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--fps") Environment.SetEnvironmentVariable("WB_FPS", "on");
            else if (args[i] == "--fps-log" && i + 1 < args.Length) Environment.SetEnvironmentVariable("WB_FPS_LOG", args[++i]);
            else if (args[i] == "--mcp-port" && i + 1 < args.Length) Environment.SetEnvironmentVariable("WB_MCP_PORT", args[++i]);
            else rest.Add(args[i]);
        }
        return rest.ToArray();
    }

    /// <summary>Where a requested scene's worklist and captures go: WB_OUT, else the launcher's Work Folder, else the temp folder.</summary>
    internal static string RequestWork() =>
        Env("WB_OUT") ?? (Shell.Launcher.WorkFolder is { } w ? Path.Combine(w, "workbench") : Path.Combine(Path.GetTempPath(), "workbench"));
}
