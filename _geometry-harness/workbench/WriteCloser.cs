namespace Workbench;

/// <summary>The one owner of what a close request does while something runs (DESIGN.md, "Closing during a write"). It
/// knows what runs (a write into a plugin, with its task and its note; a write to a new patch; a dry run; a second kind
/// of running thing with its own question, such as a scan), asks the window the questions in order (the write's first,
/// then the second one's), and decides: close now, stay open, close once what the modder waits for has ended, or abort
/// the write and force the close (putting the plugin back). The window only asks what it is told to ask and does what it
/// is told, through <see cref="IWindow"/>; <see cref="WorkbenchHost"/> drives it from its write routes and its Closing
/// event, and the tests drive the same object through the same routes.</summary>
internal sealed class WriteCloser(WriteCloser.IWindow window)
{
    /// <summary>What the owner needs of the window: its two questions' answers, its banner and log, its own Close, and the
    /// session's stack of writes (a write put back by a forced close is taken off the session too).</summary>
    internal interface IWindow
    {
        /// <summary>The write's question; true for "Abort and force close" (Wait is the default).</summary>
        bool AskWrite(string question);
        void Banner(string text);
        void Say(string text);
        /// <summary>The window's own Close; true when the window did close (another handler may keep it open).</summary>
        bool Close();
        /// <summary>The write as the session's stack holds it (the same write, whichever object noted it), or null.</summary>
        PluginEditWrite? Held(PluginEditWrite w);
        /// <summary><paramref name="held"/> was put back: taken off the session, and the session saved.</summary>
        void Reverted(PluginEditWrite held);
        /// <summary>Ends once the window's event under way now has returned (at once outside one).</summary>
        Task AfterEvent();
    }

    /// <summary>A second kind of running thing with its own close question (a scan, Shell's): asked after the write's.</summary>
    internal sealed class Other(Func<bool> running, Func<bool> askStop, Func<Task<string>> stop)
    {
        /// <summary>It runs now.</summary>
        internal bool Running => running();
        /// <summary>Its question; true for "stop it and close" (keeping the window open is the default).</summary>
        internal bool AskStop() => askStop();
        /// <summary>Stops it; what happened, for the log.</summary>
        internal Task<string> Stop() => stop();
    }

    /// <summary>One write from the window into a plugin: its task, and the write as noted once its backup and record were
    /// made (before the writer ran).</summary>
    internal sealed class Write
    {
        internal readonly bool DryRun, Backups;
        internal readonly string Plugin;
        internal Task<(string Said, PluginEditWrite? Done)>? Task;
        /// <summary>Its task, once the route has it: the route's note can come before (a write whose first await is its writer).</summary>
        internal readonly TaskCompletionSource<Task<(string Said, PluginEditWrite? Done)>> Tracked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal PluginEditWrite? Noted;
        internal Write(string plugin, bool dryRun, bool backups) { Plugin = plugin; DryRun = dryRun; Backups = backups; }
        /// <summary>Its task has not ended (a write not started yet counts as running).</summary>
        internal bool Running => Task is not { IsCompleted: true };
    }

    /// <summary>One write to a new patch from the window.</summary>
    sealed class Patch(WriteCloser owner, string name) : IDisposable
    {
        internal readonly string Name = name;
        internal bool Running = true;
        public void Dispose() { if (Running) { Running = false; owner.PatchEnded(this); } }
    }

    sealed class Nothing : IDisposable { public void Dispose() { } }

    readonly IWindow _win = window;
    Write? _now;          // the write into a plugin from this window that runs now; null once it has ended
    Patch? _patch;        // the write to a new patch that runs now
    object? _waitFor;     // the write the modder chose Wait for (a Write or a Patch); null once it has ended
    Other? _stopping;     // the second running thing the modder chose to stop and close for
    bool _closeWhenEnded; // the window closes once both of those have ended
    bool _asking;         // a close question is open now
    bool _closing;        // the owner itself closes the window now: its own close request goes through

    /// <summary>The second running thing, with its own question (null: none).</summary>
    internal Other? Second { get; set; }

    /// <summary>A close question of this owner is open, or a forced close is under way: no other close question may open
    /// now (Shell's own question waits for it).</summary>
    internal bool Busy => _asking || (Aborting && !Forced);

    /// <summary>The modder chose Abort and force close: a write that has not reached its writer yet stops at its note.</summary>
    internal bool Aborting { get; private set; }

    /// <summary>The forced close has done its part: the window's own Close goes through.</summary>
    internal bool Forced { get; private set; }

    /// <summary>The forced close under way (null before one starts): the tests await it.</summary>
    internal Task? Forcing { get; private set; }

    /// <summary>A write into <paramref name="plugin"/> starts, with no other write held (<paramref name="running"/>: the
    /// plugin a write runs into now, before this one takes its hold); null when one runs, so a refused second write never
    /// replaces the first. <paramref name="backups"/>: Auto backups is on, so a forced close can put the plugin back.</summary>
    internal Write? Begin(string? running, string plugin, bool dryRun, bool backups = true) =>
        running is not null ? null : _now = new Write(plugin, dryRun, backups);

    /// <summary>The task of <paramref name="w"/>, once it is started.</summary>
    internal void Track(Write? w, Task<(string Said, PluginEditWrite? Done)> task)
    {
        if (w is null) return;
        w.Task = task;
        w.Tracked.TrySetResult(task);
    }

    /// <summary>How long a forced close waits for a write already inside its writer (the tests shorten it).</summary>
    internal TimeSpan Limit { get; set; } = ExistingPlugin.ForceCloseLimit;

    /// <summary>The host's note of <paramref name="x"/>, before its writer runs; a close forced already stops it here.</summary>
    internal void Noted(Write? w, PluginEditWrite x)
    {
        if (w is not null) w.Noted = x;
        if (Aborting) throw new InvalidOperationException(ExistingPlugin.AbortedBeforeWrite(x.Plugin));
    }

    /// <summary><paramref name="w"/> has ended (its result taken): it is forgotten, so no later close acts on it; when the
    /// modder chose Wait for it, the window closes now (once a stopped second thing has ended too).</summary>
    internal void Ended(Write? w)
    {
        if (w is null) return;
        // a route that failed before it had its task: a forced close waiting on it goes on
        w.Tracked.TrySetResult(w.Task ?? System.Threading.Tasks.Task.FromResult<(string Said, PluginEditWrite? Done)>(("", null)));
        if (ReferenceEquals(_now, w)) _now = null;
        if (ReferenceEquals(_waitFor, w)) _waitFor = null;
        CloseIfEnded();
    }

    /// <summary>A write to the new patch <paramref name="name"/> starts (<paramref name="running"/>: the plugin a write runs
    /// into now, before this one takes its hold); disposing the result ends it, on every ending, success or not. A refused
    /// second write gets a token that ends nothing.</summary>
    internal IDisposable BeginPatch(string? running, string name) =>
        running is not null || _patch is not null ? new Nothing() : _patch = new Patch(this, name);

    void PatchEnded(Patch p)
    {
        if (ReferenceEquals(_patch, p)) _patch = null;
        if (ReferenceEquals(_waitFor, p)) _waitFor = null;
        CloseIfEnded();
    }

    /// <summary>The second running thing has ended (its own end, or the stop asked for it).</summary>
    internal void OtherEnded() => CloseIfEnded();

    /// <summary>The write a close request asks about: a real write into a plugin still running, or a patch write.</summary>
    object? Asked() => _now is { DryRun: false, Running: true } w ? w : _patch is { Running: true } p ? p : null;

    static bool StillRunning(object? asked) => asked switch { Write w => w.Running, Patch p => p.Running, _ => false };

    /// <summary>A close request: true when the window stays open now (the request is cancelled). The write's question is
    /// asked first (none for a dry run, which changes no file), then the second running thing's; Wait for a write that has
    /// ended while it was asked closes at once; Abort starts the forced close, after which nothing asks again.</summary>
    internal bool Closing()
    {
        if (_closing || Forced) return false;    // the owner's own close, or the forced close's: it goes through
        if (Aborting || _asking) return true;    // a forced close is under way, or a question is open: nothing more
        _asking = true;
        try
        {
            bool waited = false;
            var asked = Asked();
            if (asked is not null)
            {
                // Abort stops a running scan without asking it: the question says so
                bool scan = Second is { Running: true };
                var question = asked is Write w
                    ? ExistingPlugin.CloseDuringWrite(w.Plugin, (w.Noted is { } n ? n.BackupPath is not null : w.Backups) ? ExistingPlugin.Underway.BackedUp : ExistingPlugin.Underway.NoBackup, scan)
                    : ExistingPlugin.CloseDuringWrite(((Patch)asked).Name, ExistingPlugin.Underway.Patch, scan);
                if (_win.AskWrite(question))
                {
                    _closeWhenEnded = false; _waitFor = null;
                    Aborting = true;
                    // a write that ended while the question was open: the question's promise stands for it
                    Forcing = ForceCloseAsync(asked, whileAsked: !StillRunning(asked));
                    return true;
                }
                // Wait: the window closes once that write has ended; at once when it ended while the question was open
                _waitFor = StillRunning(asked) ? asked : null;
                waited = true;
            }
            // a scan being stopped for an earlier request is not asked about again
            if (Second is { Running: true } other && !ReferenceEquals(_stopping, other))
            {
                // not stopped: with the scan still running that is "Keep scanning", which keeps the window open and drops a
                // Wait chosen above; with the scan ended under the question (which then closes itself, Shell.AskStopScan) a
                // Wait chosen above stands, and the window closes once that write has ended (at once if it has); with no
                // Wait, the window stays open showing the finished scan
                bool stop = other.AskStop();
                if (!stop && (!waited || other.Running)) { _waitFor = null; _closeWhenEnded = false; return true; }
                if (stop && other.Running) { _stopping = other; _ = StopAsync(other); }
            }
            if (!Waiting()) { _closeWhenEnded = false; return false; }
            _closeWhenEnded = true;
            _win.Banner(WaitBanner());
            return true;
        }
        finally { _asking = false; }
    }

    bool Waiting() => StillRunning(_waitFor) || _stopping is { Running: true };

    string WaitBanner()
    {
        var write = _waitFor switch { Write w => $"the write into {w.Plugin}", Patch p => $"the write of the new patch {p.Name}", _ => null };
        var other = _stopping is { Running: true } ? "the scan has stopped" : null;
        return "The window closes once " + (write is null ? other : other is null ? write + " has ended" : write + " has ended and " + other) + ".";
    }

    async Task StopAsync(Other other)
    {
        string said;
        try { said = await other.Stop(); }
        catch (Exception ex) { said = "stopping it failed: " + (ex is AggregateException ae ? ae.GetBaseException() : ex).Message; }
        _win.Say("closing: " + said);
        // stopped as far as it will be (what is left of it ends with SkyWright): the window no longer waits on it
        if (ReferenceEquals(_stopping, other)) _stopping = null;
        OtherEnded();
    }

    void CloseIfEnded()
    {
        if (_asking || !_closeWhenEnded || Waiting()) return;
        _closeWhenEnded = false; _stopping = null;
        CloseNow();
    }

    bool CloseNow()
    {
        _closing = true;
        try { return _win.Close(); }
        // WPF refuses Close while the window is inside its Closing event: the window stays open, and that is said
        catch (InvalidOperationException ex)
        {
            _win.Say($"closing: the window could not be closed then ({ex.Message.Trim().TrimEnd('.')}), so it stays open; close it again to close SkyWright.");
            return false;
        }
        finally { _closing = false; }
    }

    /// <summary>Abort and force close of <paramref name="asked"/> (the write the question was about, even when it ended
    /// while it was asked): a write into a plugin is waited on for at most <see cref="ExistingPlugin.ForceCloseLimit"/>,
    /// then put back (<see cref="ForceWriteAsync"/>); a second running thing is stopped without asking; then the window
    /// closes. When something else keeps the window open the owner is reset, so later writes are not refused.</summary>
    async Task ForceCloseAsync(object asked, bool whileAsked)
    {
        _win.Banner("Aborting the write and closing…");
        // the window's Close is refused inside its own Closing event, which asked: everything below runs after it
        // a dispatcher shutting down cancels that wait: the put-back below still runs
        try { await _win.AfterEvent(); } catch (OperationCanceledException) { }
        string said;
        try { said = asked is Write w ? await ForceWriteAsync(w, Limit, whileAsked) : PatchAborted(((Patch)asked).Name); }
        catch (Exception ex) { said = "putting the write back failed: " + (ex is AggregateException ae ? ae.GetBaseException() : ex).Message; }
        _win.Say("forced close: " + said);
        if (Second is { Running: true } other)
        {
            try { _win.Say("closing: " + await other.Stop()); }
            catch (Exception ex) { _win.Say("closing: stopping it failed: " + (ex is AggregateException ae ? ae.GetBaseException() : ex).Message); }
        }
        Forced = true;
        if (CloseNow()) return;
        Aborting = Forced = false;
        const string stayed = "The window stayed open, so SkyWright goes on; close it again to close SkyWright.";
        _win.Say("forced close: " + stayed);
        _win.Banner(stayed);
    }

    /// <summary>The forced close of a patch write: no plugin of the modder's was put back.</summary>
    internal static string PatchAborted(string patch) =>
        $"the write of the new patch {patch} was running, so SkyWright put no plugin back; when SkyWright starts again, check {patch} and write the edits again if they are not in it.";

    /// <summary>Abort of <paramref name="w"/>: waited on for at most <paramref name="limit"/>; then
    /// <see cref="ExistingPlugin.ForceEnd"/> puts its plugin back when it changed, and a write the session's own stack holds
    /// is taken off the session (whether its task ended well or not). The log's sentence.</summary>
    internal async Task<string> ForceWriteAsync(Write w, TimeSpan limit, bool whileAsked = false)
    {
        var t = await w.Tracked.Task;
        bool ended = await System.Threading.Tasks.Task.WhenAny(t, System.Threading.Tasks.Task.Delay(limit)) == t;
        var done = ended && t.IsCompletedSuccessfully ? t.Result.Done : null;
        var x = done ?? w.Noted;
        var held = x is null ? null : _win.Held(x);
        var (said, back) = ExistingPlugin.ForceEnd(held ?? x, ended, recorded: held is not null, whileAsked: whileAsked);
        if (back && ended && held is not null)
        {
            try { _win.Reverted(held); }
            catch (Exception ex) { said += $" The session could not be updated after that ({(ex is AggregateException ae ? ae.GetBaseException() : ex).Message.Trim().TrimEnd('.')}), so the next start may still show its objects as written into {held.Plugin}, although {held.Plugin} is as it was before that write."; }
        }
        return said;
    }
}
