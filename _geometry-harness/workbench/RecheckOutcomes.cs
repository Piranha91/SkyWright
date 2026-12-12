namespace Workbench;

/// <summary>M5d (RM5-2): what a re-check's answer rests on, taken when it starts: the patch file it re-checks (its full path,
/// length and last write time), the write target whose profile and game it runs on, the results it re-runs (the bundle's
/// folder and arm), and (M5e, RM5d-1) the target profile's MO2 mod list (modlist.txt's length and last write time), which
/// decides which mod's copy of a plugin wins. The load order's plugin files are the other part (<see cref="RecheckPlugins"/>).
/// While these are unchanged its answer still stands. Not part of it: the scene's load order key (its navmesh part changes
/// on a layer reload without changing the answer), loose files such as meshes, and the probes' own builds.</summary>
internal sealed record RecheckStamp(WriteTarget? Target, string? Results, string? Arm, string? Patch, long Length, DateTime WrittenUtc,
                                    string? Modlist, long ModlistLength, DateTime ModlistWrittenUtc)
{
    /// <summary>The stamp as things are now; a file that cannot be found (no target, not exactly one folder holding the patch,
    /// no mod list) has no path, length -1.</summary>
    internal static RecheckStamp Now(WriteTarget? target, BundleConflicts? bundle, string plugin)
    {
        var (path, length, written) = Stat(() => Path.Combine(Recheck.PatchFolder(target!.PatchRoot, plugin), plugin), target);
        var (modlist, mlength, mwritten) = Stat(() => Path.Combine(SkyWright.Core.Mo2Instance.Folders(target!.Instance).ProfilesDir, target.Profile, "modlist.txt"), target);
        return new(target, bundle?.Dir, bundle?.Arm, path, length, written, modlist, mlength, mwritten);
    }

    static (string? Path, long Length, DateTime Written) Stat(Func<string> file, WriteTarget? target)
    {
        if (target is null) return (null, -1, default);
        try
        {
            var f = new FileInfo(file());
            if (f.Exists) return (f.FullName, f.Length, f.LastWriteTimeUtc);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException) { }
        return (null, -1, default);
    }

    /// <summary>RM5f-1: whether the patch file this stamp names is still at its own path with the same length and last write
    /// time, re-read there (not looked up again under the Output Folder as it is now, which another Output Folder or MO2
    /// instance would not hold). False when it is gone or cannot be read.</summary>
    internal bool PatchStillAsStamped()
    {
        if (Patch is null) return false;
        try
        {
            var f = new FileInfo(Patch);
            return f.Exists && f.Length == Length && f.LastWriteTimeUtc == WrittenUtc;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    internal bool SameModlist(RecheckStamp other) =>
        string.Equals(Modlist, other.Modlist, StringComparison.OrdinalIgnoreCase) && ModlistLength == other.ModlistLength && ModlistWrittenUtc == other.ModlistWrittenUtc;
}

/// <summary>M5e (RM5d-1): the load order's plugin files when a re-check started (<see cref="LoadOrderIndexes.PathsOf"/> of the
/// results' load order, which has no navmesh part), with each file's size and last write time as
/// <see cref="MapTileCache.Identity"/> reads them. Read off the window's thread when the re-check starts: with a candidate
/// order file the paths come through the resolver, which hashes a plugin it has not read before. A landing re-reads only
/// these files' sizes and times (<see cref="Changed"/>), so a mod's plugin replaced at the same path is seen; a mod list
/// change that makes another copy win is seen through the mod list in <see cref="RecheckStamp"/>.</summary>
internal sealed record RecheckPlugins(IReadOnlyList<string> Paths, string Identity)
{
    /// <summary>The plugin files of <paramref name="order"/> now; null when no load order is known for the results or it
    /// cannot be read (then a landing cannot tell whether a plugin file changed: T4-3, it asks for a scan and does not say
    /// the earlier outcome, <see cref="RecheckOutcomes.Landed"/>).</summary>
    internal static RecheckPlugins? Of(LoadOrderSpec? order)
    {
        if (order is null) return null;
        try { var paths = LoadOrderIndexes.PathsOf(order); return new(paths, Said(paths)); }
        catch (Exception) { return null; }   // read on the pool: a refusal here must not become the re-check's refusal
    }

    /// <summary>Whether any of the files has another size or write time now, or is gone.</summary>
    internal bool Changed() => Said(Paths) != Identity;

    static string Said(IEnumerable<string> paths) => MapTileCache.IdentityText(paths);
}

/// <summary>M5d: one row's last re-check outcome: the verdict (<paramref name="Result"/>) or the refusal, the banner words
/// it said or would have said, the row as the list numbered it when it started, the stamp, the read of the load order's
/// plugin files started with it (<see cref="RecheckPlugins"/>; held as its task, so a refusal before the first await is
/// still said at once), and whether the banner has shown it since it was made.</summary>
internal sealed record RecheckOutcome(string Row, string? Of, string Plugin, RecheckResult? Result, string? Refusal, string Text,
                                      RecheckStamp Stamp, Task<RecheckPlugins?> Plugins, bool Shown);

/// <summary>M5d (RM5-2): the one owner of each row's last re-check outcome, keyed by the row's identity, for the session
/// only (nothing is written to disk; a restart forgets them). A re-check that ends writes its outcome under its own row, so
/// re-checks of different rows never overwrite each other; of two re-checks of the same row, the later to finish wins. A
/// row's next opening says an outcome the banner has not shown, once (<see cref="Landed"/>). A refusal with no row open is
/// kept under the empty key, which no row has.</summary>
internal sealed class RecheckOutcomes
{
    readonly Dictionary<string, RecheckOutcome> _byRow = new(StringComparer.Ordinal);

    internal RecheckOutcome? Of(string? row) => row is not null && _byRow.TryGetValue(row, out var o) ? o : null;

    internal void Keep(RecheckOutcome outcome) => _byRow[outcome.Row] = outcome;

    /// <summary>What the banner says when <paramref name="row"/> lands as <paramref name="of"/> ("conflict 3"), with
    /// <paramref name="now"/> the stamp as things are now: null when there is no outcome the banner has not shown. The
    /// outcome counts as shown afterwards, so a later landing of the row is a normal landing.</summary>
    internal string? Landed(string row, string of, RecheckStamp now)
    {
        if (Of(row) is not { Shown: false } o) return null;
        _byRow[row] = o with { Shown = true };
        // T4-2 (Codex C20): the re-check found no single patch file when it started (none, several, or a folder it could not
        // read: the stamp cannot tell which), so no patch is known to be gone, and one found now may already hold the fix.
        // Nothing here says the fix must be made again: the sentence asks for a scan.
        if (o.Stamp.Patch is null && now.Patch is not null)
            return $"The re-check of {of} run earlier is out of date: it found no single patch file to read when it started, and there is one now; scan again to confirm.";
        // RM5f-1: the patch file stamped at the start, re-read at its own path; another Output Folder, profile or instance since
        // then is the target's reason below (TargetChange), not a changed patch. With no patch stamped at the start,
        // there is no file to re-read (and none is found now: see above).
        var patchChanged = o.Stamp.Patch is not null && !o.Stamp.PatchStillAsStamped();
        // T4-3 (Codex C20): the read of the plugin files started with the re-check is resolved before anything of the earlier
        // outcome is said (a row opened within ms of an early refusal finds it still running); null when it cannot be
        // (Resolved). Not needed when the patch file is the reason already.
        var plugins = patchChanged ? null : Resolved(o.Plugins);
        bool moved = false;
        var what = patchChanged ? "the patch file"
                 : plugins is { } p && p.Changed() ? "a plugin file of the load order"
                 // T2b (RT2-1): the mod list only when it is the same file (the same instance and profile) and it changed;
                 // another instance or profile has another mod list, and is named as itself below
                 : SameProfile(o.Stamp.Target, now.Target) && !o.Stamp.SameModlist(now) ? "the MO2 mod list"
                 : (moved = o.Stamp != now) ? TargetChange(o.Stamp.Target, now.Target) : null;
        // T4-3: with nothing known to have changed, the earlier outcome is said only when the plugin files were compared;
        // otherwise one of them may have changed unseen, so the sentence asks for a scan and says no verdict
        if (what is null && plugins is null)
            return $"The re-check of {of} run earlier is not shown: SkyWright could not tell whether a plugin file of the load order changed since it started; scan again to confirm.";
        if (what is null) return $"This is the result of the re-check of {of} run earlier: {o.Text}";
        // T4-2: no single patch file then or now, and the target or the results moved: there is no fix on disk for a scan to
        // confirm, so the sentence says what is known and what a scan will show
        if (moved && o.Stamp.Patch is null)
            return $"The re-check of {of} run earlier is out of date: {what} changed since it started, and it found no single patch file to read then or now; scan again to see whether this conflict is still there.";
        // M5f (RM5e-1): only a changed patch file may mean the fix is gone, so only then is the modder told to make it again
        // (RM5d-12: by the button's own label); whatever else changed with it. Otherwise the fix is still in the patch on disk,
        // and Write patch would write a second patch with the same edit, so the sentence asks for a scan, in Scenes' words.
        if (patchChanged)
            return $"The re-check of {of} run earlier is out of date: {what} changed since it started; to re-check it, make the fix again and press {WorkbenchHost.WritePatchLabel}.";
        return $"The re-check of {of} run earlier is out of date: {what} changed since it started; scan again to confirm.";
    }

    /// <summary>T4-3: how long a landing waits, on the window's thread, for the read of the load order's plugin files that
    /// started with the re-check (it runs on the pool, and has almost always ended long before a row is opened again).</summary>
    internal static readonly TimeSpan PluginsWait = TimeSpan.FromMilliseconds(500);

    /// <summary>T4-3: the plugin files as the re-check's start read them, waited for at most <see cref="PluginsWait"/>; null
    /// when that read has not ended by then, failed, or found no load order it could read. The wait has a limit, so the
    /// window never hangs on a read that does not end.</summary>
    static RecheckPlugins? Resolved(Task<RecheckPlugins?> read)
    {
        try { return read.Wait(PluginsWait) ? read.Result : null; }
        catch (AggregateException) { return null; }
    }

    static bool Same(string? a, string? b) =>
        string.Equals(a?.TrimEnd('\\', '/'), b?.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether two write targets are the same MO2 instance and profile (so the same mod list file); two with no
    /// target are.</summary>
    static bool SameProfile(WriteTarget? a, WriteTarget? b) =>
        a is null || b is null ? a is null && b is null : Same(a.Instance, b.Instance) && Same(a.Profile, b.Profile);

    /// <summary>T2b (RT2-1): what of the target or results changed, in the modder's words: the MO2 instance, else the profile,
    /// when the code can tell; otherwise (the Output Folder, the open results, a target appeared or went, or more than the
    /// stamp's fields can say) the general wording.</summary>
    static string TargetChange(WriteTarget? was, WriteTarget? now) =>
        was is not null && now is not null && !Same(was.Instance, now.Instance) ? "the MO2 instance"
        : was is not null && now is not null && !Same(was.Profile, now.Profile) ? "the profile"
        : "the profile, the Output Folder or the open results";
}
