namespace Workbench;

/// <summary>The window's side of closing during a write (DESIGN.md, "Closing during a write"): which write a close request
/// is about, and which write a forced close may act on. Only a real write into a plugin that is still running when the
/// close is asked is ever put back; a write that has ended is forgotten at its end, so a later close never touches it. A
/// dry run changes no file, so a close during one closes at once, as a close during a patch dry run always has.
/// <see cref="WorkbenchHost"/> drives it from its write and its Closing event; the tests drive it the same way.</summary>
internal sealed class WriteCloser
{
    /// <summary>One write from the window into a plugin: its task, and the write as noted once its backup and record were
    /// made (before the writer ran).</summary>
    internal sealed class Write
    {
        internal readonly bool DryRun, Backups;
        internal Task<(string Said, PluginEditWrite? Done)>? Task;
        internal PluginEditWrite? Noted;
        internal Write(bool dryRun, bool backups) { DryRun = dryRun; Backups = backups; }
    }

    Write? _now;   // the write into a plugin from this window that runs now; null once it has ended

    /// <summary>The modder chose Abort and force close: a write that has not reached its writer yet stops at its note.</summary>
    internal bool Aborting { get; private set; }

    /// <summary>The modder chose Wait: the window closes once the write has ended.</summary>
    internal bool CloseAfterWrite { get; private set; }

    /// <summary>The forced close has done its part: the window's own Close goes through.</summary>
    internal bool Forced { get; private set; }

    /// <summary>A write into a plugin starts, with no other write held (<paramref name="running"/>: the plugin a write runs
    /// into now, before this one takes its hold); null when one runs, so a refused second write never replaces the first.
    /// <paramref name="backups"/>: Auto backups is on, so a forced close can put the plugin back.</summary>
    internal Write? Begin(string? running, bool dryRun, bool backups = true) => running is not null ? null : _now = new Write(dryRun, backups);

    /// <summary>The task of <paramref name="w"/>, once it is started.</summary>
    internal void Track(Write? w, Task<(string Said, PluginEditWrite? Done)> task) { if (w is not null) w.Task = task; }

    /// <summary>The host's note of <paramref name="x"/>, before its writer runs; a close forced already stops it here.</summary>
    internal void Noted(Write? w, PluginEditWrite x)
    {
        if (w is not null) w.Noted = x;
        if (Aborting) throw new InvalidOperationException(ExistingPlugin.AbortedBeforeWrite(x.Plugin));
    }

    /// <summary><paramref name="w"/> has ended (its result taken): it is forgotten, so no later close acts on it. True when
    /// the window should close now (the modder chose Wait).</summary>
    internal bool Ended(Write? w)
    {
        if (w is null || !ReferenceEquals(_now, w)) return false;
        _now = null;
        if (!CloseAfterWrite || Aborting) return false;
        CloseAfterWrite = false;
        return true;
    }

    /// <summary>A write to a new patch (which this class does not track) has ended: true when the window should close now
    /// (the modder chose Wait during it), so a Wait never waits on into a later write.</summary>
    internal bool PatchEnded()
    {
        if (_now is not null || !CloseAfterWrite || Aborting) return false;
        CloseAfterWrite = false;
        return true;
    }

    /// <summary>A close request while <paramref name="running"/> (the plugin a write holds the staged edits for, or null):
    /// <see cref="ExistingPlugin.OnClose"/> for a real write; a dry run into a plugin closes without asking.</summary>
    internal ExistingPlugin.CloseChoice OnClosing(string? running, Func<string, bool> askForce)
    {
        // a forced close is under way: a second request starts nothing, the first closes the window when it is done
        if (Aborting && !Forced) return ExistingPlugin.CloseChoice.Aborting;
        if (_now is { DryRun: true }) return ExistingPlugin.CloseChoice.Close;
        // what Abort can do: put the plugin back (with a backup), not put it back (without), or a write to a new patch
        var kind = _now is null ? ExistingPlugin.Underway.Patch : (_now.Noted is { } n ? n.BackupPath is not null : _now.Backups)
            ? ExistingPlugin.Underway.BackedUp : ExistingPlugin.Underway.NoBackup;
        var choice = ExistingPlugin.OnClose(running, askForce, kind);
        if (choice == ExistingPlugin.CloseChoice.Wait) CloseAfterWrite = true;
        return choice;
    }

    /// <summary>Abort and force close: the real write into a plugin that runs now (none when it has ended, or the write is
    /// a dry run) is waited on for at most <paramref name="limit"/>, then <see cref="ExistingPlugin.ForceEnd"/> puts its
    /// plugin back. The log's sentence, and the write to take off the session when it had ended, been recorded and was put
    /// back.</summary>
    internal async Task<(string Said, PluginEditWrite? Undone)> ForceAsync(TimeSpan limit)
    {
        Aborting = true;
        try
        {
            if (_now is not { DryRun: false } w) return ("no write into a plugin was running, so no plugin was changed or put back.", null);
            bool ended = w.Task is not { } t || await Task.WhenAny(t, Task.Delay(limit)) == t;
            // a write that ended: its own result says whether it was recorded (its continuation may not have run yet)
            var done = ended && w.Task is { IsCompletedSuccessfully: true } ok ? ok.Result.Done : null;
            var (said, back) = ExistingPlugin.ForceEnd(done ?? w.Noted, ended, recorded: done is not null);
            return (said, back && ended && done is not null ? done : null);
        }
        finally { Forced = true; }
    }
}
