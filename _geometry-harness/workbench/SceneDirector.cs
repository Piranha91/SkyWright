using System.Diagnostics;
using System.Windows.Threading;
using ViewProbe;
using HarnessShared;

namespace Workbench;

/// <summary>The load order a scene is built on, as viewprobe takes it: an MO2 instance, profile and game folder, and
/// optionally a candidate order file (<c>--order</c>). <see cref="Label"/> is what the window calls it.</summary>
internal sealed record LoadOrderSpec(string Instance, string Profile, string Game, string? OrderFile, string Label)
{
    /// <summary>Draw the navmesh in scenes built on this order (viewprobe decides it once per run, so it is part of the key).</summary>
    internal bool Navmesh { get; init; } = true;
    /// <summary>Only a switch preview draws arrivals in place of the objects present at load time.</summary>
    internal string? DrawState { get; init; }
    /// <summary>Two specs with one key build the same scene for a cell.</summary>
    internal string Key => (string.Join("|", Full(Instance), Profile, Full(Game), OrderFile is null ? "" : Full(OrderFile), Navmesh ? "nav" : "no-nav")
        + (DrawState is null ? "" : "|state=" + DrawState)).ToLowerInvariant();
    static string Full(string p) => Path.GetFullPath(p).TrimEnd('\\', '/');

    internal IEnumerable<string> Args()
    {
        yield return "--instance"; yield return Instance;
        yield return "--profile"; yield return Profile;
        yield return "--game"; yield return Game;
        if (OrderFile is not null) { yield return "--order"; yield return OrderFile; }
        if (!Navmesh) { yield return "--nav"; yield return "off"; }
        if (DrawState is not null) { yield return "--state"; yield return DrawState; }
    }

    /// <summary>The spec viewprobe's own arguments name, or null when they leave a part to the environment.</summary>
    internal static LoadOrderSpec? FromArgs(IReadOnlyList<string> args, string label)
    {
        string? V(string n) { for (int i = 0; i + 1 < args.Count; i++) if (args[i] == n) return args[i + 1]; return null; }
        return V("--instance") is { } i && V("--profile") is { } p && V("--game") is { } g
            ? new LoadOrderSpec(i, p, g, V("--order"), label) { Navmesh = V("--nav") != "off", DrawState = V("--state") } : null;
    }
}

/// <summary>One cell to show: its load order, the cell as viewprobe names it (a FormKey), the reference to land on, and
/// the words the banner uses. A read-only scene has no move handles and writes nothing.</summary>
internal sealed record SceneRequest(LoadOrderSpec Order, string Cell, string? LandOn, string Why, bool ReadOnly = true)
{
    /// <summary>Called on the UI thread once the scene for this request is shown.</summary>
    internal Action? Shown { get; init; }
    internal OpenTicket? Ticket { get; set; }
    /// <summary>Build the cell again even when it is the scene shown (a layer it was built without was asked for).</summary>
    internal bool Reload { get; init; }
    /// <summary>A saved observer camera, applied without centring on a reference or changing its field of view.</summary>
    internal WorklistShot? Camera { get; init; }
}

/// <summary>The one place a scene is asked for. A request reaches viewprobe in one of three ways: the idle loop in
/// <see cref="Program"/> starts viewprobe on it; a scene on the same load order hands viewprobe the cell and closes its
/// frame; a scene on another load order closes and viewprobe is started again. A request made while a scene is being
/// built abandons that build at its next tick.</summary>
internal static class SceneDirector
{
    static SceneRequest? _pending;
    static bool _abandon;
    static long _lastPump = Stopwatch.GetTimestamp();
    static DispatcherFrame? _idle;

    /// <summary>The load order and request of the viewprobe run in progress; null when viewprobe is not running.</summary>
    internal static LoadOrderSpec? Order { get; private set; }
    internal static SceneRequest? Showing { get; private set; }
    /// <summary>True from the start of a viewprobe run to its return.</summary>
    internal static bool Running { get; private set; }
    /// <summary>True while viewprobe builds a scene: it is running and no scene is shown.</summary>
    internal static bool Building => Running && Shell.Current is null;
    /// <summary>The cell a build in progress is for, or null.</summary>
    internal static string? BuildingCell { get; private set; }

    // ---- what the build's ticks measured (the window's answer time while a scene loads)
    internal static double LongestGapMs { get; private set; }
    internal static int Pumps { get; private set; }
    internal static double LastBuildSeconds { get; private set; }
    internal static double LastBuildLongestGapMs { get; private set; }
    static readonly Stopwatch BuildClock = new();

    /// <summary>The pump interval: the window is answered at most this often while a scene builds.</summary>
    internal const double PumpEveryMs = 30;

    internal static bool HasPending => _pending is not null;
    /// <summary>RC1-4: another scene has been asked for and has not landed yet (a rebuild on any load order, or the next
    /// cell of the running build); the scene shown is closing.</summary>
    internal static bool Waiting => _pending is not null || _next is not null;
    /// <summary>Requests answered by the scene already shown (its own cell, or one drawn beside it), with no rebuild.</summary>
    internal static int Reused { get; private set; }
    /// <summary>Why the last request on an open scene rebuilt instead of reusing it; null when it reused it.</summary>
    internal static string? LastRebuildWhy { get; private set; }

    /// <summary>The latest user action number; one increment per click, including a refusal. Re-check gates may compare it.</summary>
    internal static long Intent => CurrentTicket.Number;
    internal static OpenTicket CurrentTicket { get; private set; } = new(0);
    internal static OpenTicket BeginOpen()
    {
        CurrentTicket.Drop();
        return CurrentTicket = new OpenTicket(Intent + 1);
    }
    static SceneRequest? _building;
    static OpenTicket _buildTicket = CurrentTicket;

    /// <summary>Take the request waiting for a new viewprobe run.</summary>
    internal static SceneRequest? Take() { var r = _pending; _pending = null; return r; }

    /// <summary>Ask for a scene. Returns one sentence saying what happens; a refusal is an <see cref="InvalidOperationException"/>.
    /// RC1d-2: a request that is not an open (<paramref name="open"/> false: a layer's reload) takes no number, so an open
    /// still reading is not dropped by it.</summary>
    internal static SceneReceipt Request(SceneRequest req, bool open = true, OpenTicket? ticket = null)
    {
        var mine = ticket ?? (open ? BeginOpen() : req.Ticket ?? CurrentTicket);
        req.Ticket = mine;
        SceneReceipt Answer(string text) => new(mine, text);
        if ((open && !mine.IsCurrent) || (!open && Waiting)) return Answer("Another row or cell was opened meanwhile.");
        try { return RequestOwned(); }
        catch { mine.Drop(); throw; }

        SceneReceipt RequestOwned()
        {
            if (Shell.Current is { Session.Pending.Count: > 0 } hs)
            {
                Requested?.Invoke(req);
                if (hs.Session.WriteRunning is { } writing) throw new InvalidOperationException(EditSession.WhileWriting(writing));
                throw new InvalidOperationException($"opening cell {req.Cell} would drop {hs.Session.Pending.Count} staged edit(s); write or undo them first.");
            }
            Requested?.Invoke(req);
            if (open && !mine.IsCurrent) return Answer("Another row or cell was opened meanwhile.");
            if (Shell.Current is { } h)
            {
                bool same = SameScene(req);   // R65: the load order and the checked mod
                bool shown = string.Equals(h.SceneCell, req.Cell, StringComparison.OrdinalIgnoreCase) || string.Equals(h.SceneLabel, req.Cell, StringComparison.OrdinalIgnoreCase);
                // a cell this scene already draws beside its own, on the same load order: land there, no rebuild
                string? partner = req.LandOn is { } lo ? Shell.PartnerFor?.Invoke(lo) : null;
                LastRebuildWhy = shown && same ? null : !same ? (Order?.Key == req.Order.Key ? "the checked mod differs" : "another load order") : req.Reload ? "a layer it was built without was asked for"
                               : h.ReadOnly != req.ReadOnly ? "the scene's read-only state differs" : h.WhyNotShown(req.Cell, req.LandOn, partner);
                // Codex Q35: another cell already waits (this scene's frame is stopping for it): the scene shown cannot answer,
                // so this request becomes the one destination below instead of the older one
                if (Waiting && LastRebuildWhy is null) LastRebuildWhy = "another cell was already loading";
                bool beside = !shown && LastRebuildWhy is null;
                // a cell of the live scene's prepared square: the scene recentres on it, building only the cells that come in
                if (same && !shown && !Waiting && !req.Reload && h.ReadOnly == req.ReadOnly && h.RecentreGrid(req.Cell) is { } grid)
                {
                    Showing = req; Reused++; LastRebuildWhy = null;
                    h.NavCompareGone();   // Codex Q33: a comparison is drawn only in its own cell's scene
                    var moved = h.Recentre(req.Cell, null, grid);
                    if (req.LandOn is { } k0 && Mutagen.Bethesda.Plugins.FormKey.TryFactory(k0, out var key0)) h.Land(key0, mine);
                    if (req.Camera is { } camera0) h.SetPose(camera0);
                    if (mine.IsCurrent) req.Shown?.Invoke();
                    return Answer(moved + (req.LandOn is null ? "" : $"; {Shell.BannerText}"));
                }
                if (same && !Waiting && !req.Reload && h.ReadOnly == req.ReadOnly && (shown || beside))
                {
                    Showing = req; Reused++;
                    if (open) h.NavCompareGone();   // a new open owns the presentation, even in the same cell
                    if (req.LandOn is { } k && Mutagen.Bethesda.Plugins.FormKey.TryFactory(k, out var key)) h.Land(key, mine);
                    if (req.Camera is { } camera) h.SetPose(camera);
                    if (mine.IsCurrent) req.Shown?.Invoke();
                    return Answer((shown ? $"cell {req.Cell} is the scene shown" : $"cell {req.Cell} is already drawn beside cell {h.SceneLabel} on this load order, so the scene is not rebuilt")
                           + (req.LandOn is null ? "" : $"; {Shell.BannerText}"));
                }
                mine.Land = req.LandOn; Shell.SwitchCell = req.Cell; Shell.SwitchClock = Stopwatch.StartNew();
                // T3: the scene closes for another cell, and the open Conflicts row closes with it, unless this request is
                // that row's own open (its ticket names the row): then the row stays open through the rebuild, as it does when
                // nothing is shown yet, so its landing in the new scene marks the clash's other object
                if (Shell.CurrentRow?.Row.Identity != mine.Row) Shell.CurrentRow = null;
                Shell.ReadOnlyScene = req.ReadOnly;
                string said;
                // Codex Q35: one destination, as in the running-build branch below; a request admitted before the frame stops
                // (Shell.Flush) replaces the other slot, so nothing older is left waiting under the scene that lands
                if (same)
                {
                    InteractiveViewer.CellRequest = req.Cell; InteractiveViewer.CellRequestNav = ViewLayers.NavFor(req.Order); _next = req; _pending = null;
                    said = $"loading cell {req.Cell} ({req.Why}); picking another cell stops this load.";
                }
                else
                {
                    InteractiveViewer.CellRequest = null; InteractiveViewer.CellRequestNav = null; _next = null; _pending = req;
                    said = $"loading cell {req.Cell} on {req.Order.Label} ({req.Why}): the scene is rebuilt on that load order; picking another cell stops this load.";
                }
                if (mine.IsCurrent) Shell.SetBanner($"Loading cell {req.Cell}.", said);
                Shell.Flush();
                h.StopFrame();
                return Answer(said);
            }
            if (Running)
            {
                // a build is running: it is abandoned at its next tick, for this request
                bool same = SameScene(req);   // R65: the load order and the checked mod
                if (same) { InteractiveViewer.CellRequest = req.Cell; InteractiveViewer.CellRequestNav = ViewLayers.NavFor(req.Order); _next = req; _pending = null; }
                else { InteractiveViewer.CellRequest = null; InteractiveViewer.CellRequestNav = null; _next = null; _pending = req; }
                _abandon = true; Shell.ReadOnlyScene = req.ReadOnly;
                // T3b (review T3, RT3-1): the build is given up for another cell, and the open Conflicts row closes with it,
                // unless this request is that row's own open, exactly as when a shown scene closes (T3, above): a row whose
                // cell was still building does not stay open over the scene another list asked for
                if (Shell.CurrentRow?.Row.Identity != mine.Row) Shell.CurrentRow = null;
                mine.Land = req.LandOn; Shell.SwitchCell = req.Cell; Shell.SwitchClock = Stopwatch.StartNew();
                var said = $"stopping the load of cell {BuildingCell} to open cell {req.Cell} ({req.Why}).";
                if (mine.IsCurrent) Shell.SetBanner($"Loading cell {req.Cell} instead.", said);
                return Answer(said);
            }
            // T6-1 (review T5, RT5-1): nothing shown and no build running (a row's build ended with no scene): the open
            // Conflicts row closes unless this request is that row's own open, as in the two branches above
            if (Shell.CurrentRow?.Row.Identity != mine.Row) Shell.CurrentRow = null;
            _pending = req;
            mine.Land = req.LandOn; Shell.SwitchCell = req.Cell; Shell.SwitchClock = Stopwatch.StartNew();
            var s = $"loading cell {req.Cell} on {req.Order.Label} ({req.Why}); picking another cell stops this load.";
            if (mine.IsCurrent) Shell.SetBanner($"Loading cell {req.Cell}.", s);
            Wake();
            return Answer(s);
        }
    }
    /// <summary>Raised for every request before it is acted on (the load-order panel follows the scene's load order).</summary>
    internal static event Action<SceneRequest>? Requested;
    static SceneRequest? _next;      // the request the running viewprobe continues with (same load order)

    /// <summary>End the idle wait in <see cref="Program"/> (a request or a finished launcher run is ready, or the window
    /// closed).</summary>
    internal static void Wake() { if (_idle is { } f) f.Continue = false; }

    /// <summary>Wait, answering the window, until something asks for a scene or the window closes.</summary>
    internal static void WaitIdle()
    {
        if (HasPending || Shell.Closed) return;
        _idle = new DispatcherFrame();
        Dispatcher.PushFrame(_idle);
        _idle = null;
    }

    /// <summary>viewprobe's arguments for a request: a one-cell worklist under the work folder and the request's load order.</summary>
    internal static string[] ArgsFor(SceneRequest req, string work)
    {
        Directory.CreateDirectory(work);
        var wl = new HarnessShared.WorklistFile("workbench: the cell asked for",
            new[] { new HarnessShared.WorklistCell(req.Cell, new[] { new HarnessShared.WorklistShot(
                "placeholder pose: the workbench frames the camera once the cell is built", new[] { 0f, 0f, 0f }) { Nav = ViewLayers.NavFor(req.Order) } }) }.ToList());
        var path = Path.Combine(work, "workbench-request-worklist.json");
        HarnessShared.WorklistIo.Write(path, wl);
        // --ring/--live: the walk prepares the cells for a loaded square up to 2*LiveReach+1 wide, and the view adds and drops
        // them live (LiveCells.cs); an interior ignores both
        // item 64: the navmesh layer in the palette's one colour (the scene's, not the load order's: it is not in Args)
        var nav = req.Order.Navmesh ? new[] { "--nav-color", Palette.Hex(Palette.Role.Navmesh) } : Array.Empty<string>();
        // item 60, R67: the occlusion planes' edges tell what the checked mod did to each, so the scene is told the checked
        // plugins and their masters, from the open results' own scope
        var chk = CheckedArgs(Shell.Bundle?.Scope);
        return new[] { "--worklist", path }.Concat(req.Order.Args()).Concat(nav).Concat(chk)
            .Concat(new[] { "--ring", LiveReach.ToString(System.Globalization.CultureInfo.InvariantCulture), "--live", "--out", work }).ToArray();
    }

    /// <summary>R67: the checked mod's plugins and their masters, from the scan's own scope (<see cref="ScanScope"/>: the
    /// plan's targets, and the masters down the whole chain); its folder names are left out, and so is a name with a comma,
    /// which the comma list cannot carry. Empty with no results open (or results made by hand, which have no scope).
    /// <c>Unread</c> (V2-1, Codex Q8): a header on the way down could not be read (<see cref="ScanScope.Blind"/>), so the
    /// masters may be more than those listed.</summary>
    internal static (IReadOnlyList<string> Checked, IReadOnlyList<string> Masters, bool Unread) CheckedOf(ScanScope? scope)
    {
        static bool Plugin(string n) => SkyWright.Core.PluginFile.IsPlugin(n) && !n.Contains(',');
        if (scope is null) return (Array.Empty<string>(), Array.Empty<string>(), false);
        var chk = scope.Checked.Where(Plugin).Order(StringComparer.OrdinalIgnoreCase).ToList();
        var masters = scope.Trusted.Where(p => Plugin(p) && !scope.Checked.Contains(p)).Order(StringComparer.OrdinalIgnoreCase).ToList();
        return (chk, masters, scope.Blind);
    }

    /// <summary>viewprobe's arguments for <see cref="CheckedOf"/>: none when no plugin is checked. V2-1: the masters are
    /// always given, an empty value when there are none (viewprobe reads that as none, never as missing), and a scope that
    /// could not read every master's header adds <c>--checked-masters-unread</c>.</summary>
    internal static string[] CheckedArgs(ScanScope? scope) => CheckedOf(scope) is { Checked.Count: > 0 } c
        ? new[] { "--checked", string.Join(",", c.Checked), "--checked-masters", string.Join(",", c.Masters) }
            .Concat(c.Unread ? new[] { "--checked-masters-unread" } : Array.Empty<string>()).ToArray()
        : Array.Empty<string>();

    /// <summary>R65: the checked set a scene was started with, as its arguments carry it ("" for none): part of what a scene
    /// is, with its load order.</summary>
    internal static string CheckedKeyOf(IReadOnlyList<string> args)
    {
        string Value(string flag) { int i = args.ToList().IndexOf(flag); return i >= 0 && i + 1 < args.Count ? args[i + 1].ToLowerInvariant() : ""; }
        return Value("--checked") is { Length: > 0 } c
            ? c + "|" + Value("--checked-masters") + (args.Contains("--checked-masters-unread") ? "|unread" : "") : "";
    }

    /// <summary>R65: the checked set of the viewprobe run in progress ("" for none); the key's "a mod is checked" reads this.</summary>
    internal static string BuiltChecked { get; private set; } = "";

    /// <summary>RI1d-1: for a scene told its checked mod's masters are not all known, why (<see cref="ScanScope.HeaderFailed"/>
    /// of the results whose scope gave the scene its checked set); null when they are known or the reason is not.</summary>
    internal static bool? BuiltHeaderFailed { get; private set; }

    /// <summary>R65: whether a scene built on <paramref name="built"/> with <paramref name="builtChecked"/> can answer a
    /// request on <paramref name="wanted"/> with the checked set of the results open now: the same load order AND the same
    /// checked mod, else the planes would keep another scan's origins.</summary>
    internal static bool SameScene(LoadOrderSpec? built, string builtChecked, LoadOrderSpec wanted, string wantedChecked) =>
        built is not null && built.Key == wanted.Key && builtChecked == wantedChecked;

    static bool SameScene(SceneRequest req) => SameScene(Order, BuiltChecked, req.Order, CheckedKeyOf(CheckedArgs(Shell.Bundle?.Scope)));

    /// <summary>How many cells out from the scene's cell the walk prepares: the widest loaded square is 2*LiveReach+1.</summary>
    internal const int LiveReach = 5;

    /// <summary>A viewprobe run starts on this load order (null: one the command line or the launcher named in full).</summary>
    internal static void Began(LoadOrderSpec? order, SceneRequest? first, IReadOnlyList<string> args)
    {
        Running = true; Order = order; Showing = first; _building = first;
        _buildTicket = first is null ? CurrentTicket : first.Ticket ??= CurrentTicket;
        _next = null; _abandon = false; BuiltChecked = CheckedKeyOf(args);
        BuiltHeaderFailed = args.Contains("--checked-masters-unread") && Shell.Bundle?.Scope is { Blind: true } s
                            && CheckedKeyOf(CheckedArgs(s)) == BuiltChecked ? s.HeaderFailed : null;
        BuildingCell = first?.Cell; Shell.ReadOnlyScene = first?.ReadOnly ?? false;
        BuildStarted();
    }

    /// <summary>Why the 3D view's scene was closed: for a new scan, or for a finished scan's results (round 2, point 7).</summary>
    internal enum ClosedFor { None, Scan, Results }
    static ClosedFor _closedFor;
    /// <summary>Why the viewprobe run that just returned was closed, if it was closed for a scan or its results (said once).</summary>
    internal static ClosedFor TakeClosedFor() { var c = _closedFor; _closedFor = ClosedFor.None; return c; }

    /// <summary>The banner once the scene has closed for <paramref name="why"/>: a scan still running, or results that open now.</summary>
    internal static (string Text, string? More) ClosedBanner(ClosedFor why) => why == ClosedFor.Results
        ? ("Opening the new results.", null)
        : ("The 3D view closed for the new scan.", "its results open here when the scan is done; a row of the earlier results still opens in the 3D view meanwhile");

    /// <summary>Why a scan cannot start while the 3D view does something that must finish first, or null (item 13).</summary>
    internal static string? ScanWait(string? writing, bool rechecking, bool nudging = false) =>
        writing is not null ? $"A write into {writing} is running in the 3D view; start the scan when it has finished."
        : rechecking ? "A re-check is running in the 3D view; start the scan when it has finished."
        // closing the scene would cancel a nudge search or its proof without a word (correction 3)
        : nudging ? "A nudge is running in the 3D view; start the scan when it has finished, or abort it." : null;

    /// <summary>Item 13: a scan may start while a scene is open, and the scene closes for it. Null when the scan may go ahead
    /// (the scene, if any, is closing); else why not: a write or a re-check still running, or staged edits the modder keeps.
    /// <paramref name="ask"/> asks whether to drop that many unwritten staged edits; null (no one to ask) keeps them.</summary>
    internal static string? CloseForScan(Func<int, bool>? ask)
    {
        if (!Running) return null;
        if (Shell.Current is { } h)
        {
            if (ScanWait(h.Session.WriteRunning, h.Rechecking, h.NudgeBusy) is { } wait) return wait;
            int n = h.Session.Pending.Count;
            if (n > 0 && ask is null) return $"The scan did not start: {StagedWords(n)} not written; write or undo {(n == 1 ? "it" : "them")} first.";
            if (n > 0 && !ask!(n)) return "The scan did not start; the staged edits are kept.";
        }
        CloseNow(ClosedFor.Scan);
        return null;
    }

    static void CloseNow(ClosedFor why)
    {
        _pending = null; _next = null; InteractiveViewer.CellRequest = null; InteractiveViewer.CellRequestNav = null;
        _closedFor = why; Shell.CurrentRow = null;
        if (Shell.Current is { } shown) shown.StopFrame(); else _abandon = true;   // a build in progress stops at its next tick
    }

    /// <summary>A new scan's results are ready while a scene of earlier results is open (correction 2): the scene closes for
    /// them when nothing in it must finish first and no edit would be lost. Null when it is closing (or none is open); else
    /// what keeps it open, in a sentence that says the results open once that is done.</summary>
    internal static string? CloseForResults()
    {
        if (!Running) return null;
        if (Shell.Current is { } h)
        {
            if (h.Session.WriteRunning is { } w) return $"a write into {w} is running in the 3D view.";
            if (h.Rechecking) return "a re-check is running in the 3D view.";
            if (h.NudgeBusy) return "a nudge is running in the 3D view; abort it to open them now.";
            if (h.Session.Pending.Count is var n and > 0) return $"{StagedWords(n)} not written in the 3D view; write or undo {(n == 1 ? "it" : "them")}.";
        }
        CloseNow(ClosedFor.Results);
        return null;
    }

    /// <summary>"1 staged edit is" or "3 staged edits are".</summary>
    internal static string StagedWords(int n) => n == 1 ? "1 staged edit is" : $"{n} staged edits are";

    internal static void Ended() { Running = false; Order = null; Showing = null; _building = null; _next = null; BuildingCell = null; _abandon = false; BuiltChecked = ""; BuiltHeaderFailed = null; Loading.Clear("scene"); }

    static void BuildStarted() { BuildClock.Restart(); LongestGapMs = 0; Pumps = 0; _lastPump = Stopwatch.GetTimestamp(); ShowProgress(); }

    /// <summary>The loading strip's line for the build: its cell, and the stage the build's run record is in, with that
    /// stage's share done when the stage knows its total.</summary>
    static void ShowProgress()
    {
        var stage = SkyWright.RunLog.RunLog.Current?.Record.Stages.LastOrDefault();
        var cell = BuildingCell ?? Shell.SwitchCell;
        // the build's stages in a modder's words; a stage this list does not know keeps the build's own title
        var words = stage?.Id switch
        {
            RenderStages.FindCell => "finding the cell",
            RenderStages.RecordWalk => "reading the plugins",
            // the lean way (SceneMemoryRoute.cs) is said while it builds
            RenderStages.SceneBuild => "building the meshes and textures"
                + (SceneMemoryRoute.Last is { Lean: true } ? " the slower, lean way (memory is short)" : ""),
            RenderStages.Report or RenderStages.Encode => "finishing",
            _ => stage?.Title,
        };
        var what = (cell is null ? "Loading the scene" : $"Loading cell {cell}") + (words is { Length: > 0 } t ? ": " + t : "");
        double? f = stage is { Total: > 0 } st ? (double)st.Processed / st.Total.Value : null;
        if (stage is { Total: > 0 } s2) what += $" ({s2.Processed:N0} of {s2.Total:N0} {s2.Unit})";
        Loading.Set("scene", what, f);
    }

    /// <summary>A scene arrived (the host calls this before its frame loop): the request it answers is the one shown.</summary>
    internal static void SceneShown()
    {
        Showing = _building;
        Shell.Current?.BindScene(Showing, _buildTicket);
        LastBuildSeconds = BuildClock.Elapsed.TotalSeconds; LastBuildLongestGapMs = LongestGapMs;
        BuildClock.Stop();
        BuildingCell = null;
        Loading.Clear("scene");
        WorkbenchHost.Say(FormattableString.Invariant(
            $"scene build: {LastBuildSeconds:0.0} s; the window was answered {Pumps} time(s) meanwhile, longest wait {LastBuildLongestGapMs:0} ms")
            + (SceneBuildProfile.EndedAt is > 0 and var ended
                ? FormattableString.Invariant($"; {(Stopwatch.GetTimestamp() - ended) * 1000.0 / Stopwatch.Frequency:0} ms of it after the build's breakdown line (the window's own set-up)")
                : ""));
        // a change of the memory route is said once on the banner: the lean way's reason, or that the fast way is back
        if (SceneMemoryRoute.Last is { } route && route.Lean != _leanSaid)
        {
            _leanSaid = route.Lean;
            if (route.Lean) Shell.SetBanner("Memory is short: scenes load more slowly for now.",
                                            route.Warning ?? "scenes are built the lean way (one thread, nothing kept between scenes) until memory is free");
            else Shell.SetBanner("Memory is free again: scenes load at full speed.");
        }
        if (_buildTicket.IsCurrent) Showing?.Shown?.Invoke();
    }
    static bool _leanSaid;

    /// <summary>A scene closed for another cell of the same run: the next build's clock starts.</summary>
    internal static void SceneClosed()
    {
        if (!Running || Shell.Closed) return;
        BeginNextBuild();
        BuildStarted();
    }

    static void BeginNextBuild()
    {
        if (_next is { } n) { _building = n; _buildTicket = n.Ticket!; _next = null; }
        else if (Order is null) { _building = null; _buildTicket = CurrentTicket; } // command-line worklist switch
        BuildingCell = _building?.Cell ?? Shell.SwitchCell;
    }

    /// <summary>viewprobe's tick while it builds (<see cref="RenderStages.Tick"/>): answer the window every
    /// <see cref="PumpEveryMs"/>, and abandon the build when another request, or the window's close, asks.</summary>
    internal static void Tick()
    {
        if (!Running || Shell.Current is not null || Shell.Window is null) return;
        long now = Stopwatch.GetTimestamp();
        double since = (now - _lastPump) * 1000.0 / Stopwatch.Frequency;
        if (since < PumpEveryMs) return;
        if (since > LongestGapMs) LongestGapMs = since;
        Pumps++;
        ShowProgress();
        Shell.Flush();
        _lastPump = Stopwatch.GetTimestamp();
        SceneBuildProfile.Stop(SceneBuildProfile.Part.Window, now);   // counted only while a scene-build stage runs
        if (_abandon || Shell.Closed)
        {
            _abandon = false;
            if (Shell.Closed) { InteractiveViewer.CellRequest = null; InteractiveViewer.CellRequestNav = null; _next = null; }
            if (_next is not null) { BeginNextBuild(); BuildStarted(); }
            throw new BuildAbandoned();
        }
    }

    /// <summary>The <c>scene</c> part of the state: what is shown or loading, on which load order, and the last build's times.</summary>
    internal static object State() => new
    {
        running = Running, building = Building, buildingCell = BuildingCell,
        loadOrder = Order?.Label, orderFile = Order?.OrderFile, profile = Order?.Profile,
        showing = Showing is null ? null : new { cell = Showing.Cell, landOn = Showing.LandOn, why = Showing.Why, readOnly = Showing.ReadOnly },
        pending = _pending?.Cell ?? _next?.Cell,
        reused = Reused, lastRebuildWhy = LastRebuildWhy, lastBuildSeconds = LastBuildSeconds, lastBuildLongestWaitMs = LastBuildLongestGapMs, lastBuildPumps = Pumps,
        pumpEveryMs = PumpEveryMs,
    };
}
