namespace Workbench;

/// <summary>M5d (RM5-2): what a re-check's answer rests on, taken when it starts: the patch file it re-checks (its full path,
/// length and last write time; T4-1: its bytes are bound by a digest read beside this, <see cref="RecheckPatch"/>), the write
/// target whose profile and game it runs on, the results it re-runs (the bundle's folder and arm), and (M5e, RM5d-1) the
/// target profile's MO2 mod list (modlist.txt's length and last write time), which decides which mod's copy of a plugin
/// wins. The load order's plugin files are the other part (<see cref="RecheckPlugins"/>). While these are unchanged its
/// answer still stands. Not part of it: the scene's load order key (its navmesh part changes on a layer reload without
/// changing the answer), loose files such as meshes, and the probes' own builds.</summary>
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
    /// instance would not hold). False when it is gone or cannot be read. T4-1: a landing no longer decides by this (it
    /// compares the file's bytes, <see cref="RecheckPatch.Now"/>); the digest read at the start uses it to make sure the
    /// bytes it hashed are those of the file the stamp names.</summary>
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

/// <summary>T4-1 (Codex C20): what a landing finds of the patch file at the path stamped when its re-check started.</summary>
internal enum PatchNow
{
    /// <summary>The file opens and its bytes have the digest read when the re-check started.</summary>
    Same,
    /// <summary>The file opens and its bytes have another digest.</summary>
    Changed,
    /// <summary>Known to be gone: no file is at the path, and the folder the patch's own folder was made in (the Output
    /// Folder then) can be listed, as can each folder in it, and none holds a file of that name.</summary>
    Gone,
    /// <summary>Nothing certain: the file is there but cannot be opened, its bytes were not read when the re-check started,
    /// no file is at the path while that Output Folder cannot be listed or another folder in it holds a file of that name,
    /// or the read did not end in time.</summary>
    Unknown,
}

/// <summary>T4-1 (Codex C20): the patch file's identity by its contents. What is hashed: all the bytes of the patch file at
/// the stamped path (<see cref="RecheckStamp.Patch"/>), with SHA-256. When: once when a re-check starts
/// (<see cref="Start"/>) and once at each landing of a row whose outcome the banner has not said (<see cref="Now"/>); both
/// on the pool, never on the window's thread; a landing awaits the second, with a limit
/// (<see cref="RecheckOutcomes.EvidenceWait"/>). A size and a write time cannot tell other bytes written with the time put
/// back from the same file, nor the same bytes with another time from a changed file; the digest can.</summary>
internal static class RecheckPatch
{
    /// <summary>The read, started on the pool, of the digest of the patch file <paramref name="stamp"/> names: null when the
    /// stamp names none, the file cannot be read, or it no longer has the stamp's length and write time once read (then
    /// the bytes hashed may not be those the stamp names, so no digest is bound).</summary>
    internal static Task<string?> Start(RecheckStamp stamp) => Task.Run(() =>
    {
        if (stamp.Patch is null) return null;
        try { var digest = Digest(stamp.Patch); return stamp.PatchStillAsStamped() ? digest : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    });

    /// <summary>The patch file <paramref name="stamp"/> names as it is now, against the digest <paramref name="at"/> read
    /// when the re-check started; read on the pool (the caller waits for it with a limit).</summary>
    internal static Task<PatchNow> Now(RecheckStamp stamp, Task<string?>? at) => Task.Run(async () =>
    {
        if (stamp.Patch is not { } path) return PatchNow.Unknown;
        string? was = null;
        if (at is not null) try { was = await at.ConfigureAwait(false); } catch (Exception) { }
        string digest;
        try { digest = Digest(path); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return KnownGone(path) ? PatchNow.Gone : PatchNow.Unknown; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return PatchNow.Unknown; }
        return was is null ? PatchNow.Unknown : string.Equals(was, digest, StringComparison.Ordinal) ? PatchNow.Same : PatchNow.Changed;
    });

    /// <summary>SHA-256 of the file's bytes. Opened so that a program writing or deleting the file meanwhile is not held up;
    /// a file another program lets no one read throws, as does a missing one.</summary>
    static string Digest(string path)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(f));
    }

    /// <summary>With no file at <paramref name="path"/>: whether the patch is known to be gone from where it was written.
    /// The patch's own folder sat directly in the Output Folder of then (<see cref="Recheck.PatchFolder"/>); that folder must
    /// be there and list, and so must each folder in it, with no file of the patch's name in any. A folder that cannot be
    /// listed, or the file in another folder (its folder renamed), is not a known deletion.</summary>
    static bool KnownGone(string path)
    {
        var name = Path.GetFileName(path);
        try
        {
            if (Path.GetDirectoryName(Path.GetDirectoryName(path)) is not { } root || !Directory.Exists(root)) return false;
            foreach (var folder in Directory.EnumerateDirectories(root))
                if (Directory.EnumerateFiles(folder, name).Any()) return false;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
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
    /// the earlier outcome, <see cref="RecheckOutcomes.Sentence"/>).</summary>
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
                                      RecheckStamp Stamp, Task<RecheckPlugins?> Plugins, bool Shown)
{
    /// <summary>T4-1: the read of the patch file's digest that started with the re-check (<see cref="RecheckPatch.Start"/>),
    /// held as its task like <see cref="Plugins"/>. A re-check gives its own, started with its stamp; an outcome kept
    /// without one gets a read of the patch as it is when it is kept (<see cref="RecheckOutcomes.Keep"/>).</summary>
    internal Task<string?>? PatchAt { get; init; }
}

/// <summary>M5d (RM5-2): the one owner of each row's last re-check outcome, keyed by the row's identity, for the session
/// only (nothing is written to disk; a restart forgets them). A re-check that ends writes its outcome under its own row, so
/// re-checks of different rows never overwrite each other; of two re-checks of the same row, the later to finish wins. A
/// row's next opening says an outcome the banner has not shown, once (<see cref="Sentence"/>). A refusal with no row open is
/// kept under the empty key, which no row has.</summary>
internal sealed class RecheckOutcomes
{
    readonly Dictionary<string, RecheckOutcome> _byRow = new(StringComparer.Ordinal);

    internal RecheckOutcome? Of(string? row) => row is not null && _byRow.TryGetValue(row, out var o) ? o : null;

    /// <summary>Keeps <paramref name="outcome"/> under its row. T4-1: every kept outcome has a digest read of its patch
    /// (<see cref="RecheckOutcome.PatchAt"/>); one given none is bound to the patch as it is now.</summary>
    internal void Keep(RecheckOutcome outcome) =>
        _byRow[outcome.Row] = outcome.PatchAt is null ? outcome with { PatchAt = RecheckPatch.Start(outcome.Stamp) } : outcome;

    /// <summary>T5-1: counts <paramref name="o"/> as shown, so a later landing of its row is a normal landing. False, and
    /// nothing is counted, when it is no longer its row's kept outcome (a re-check of the row ended while the landing
    /// awaited its reads: the row's words are that one's now).</summary>
    internal bool Said(RecheckOutcome o)
    {
        if (!ReferenceEquals(Of(o.Row), o)) return false;
        _byRow[o.Row] = o with { Shown = true };
        return true;
    }

    /// <summary>What the banner says when the row of <paramref name="o"/>, an outcome the banner has not shown, lands as
    /// <paramref name="of"/> ("conflict 3"), with <paramref name="now"/> the stamp as things are now. T5-1: the reads it
    /// needs first are awaited, so the window's thread is not held while they run. It only words the sentence: the
    /// landing says it, and counts the outcome as shown (<see cref="Said"/>), only if it is still the one to say it.</summary>
    internal static async Task<string> Sentence(RecheckOutcome o, string of, RecheckStamp now)
    {
        // T4-2 (Codex C20): the re-check found no single patch file when it started (none, several, or a folder it could not
        // read: the stamp cannot tell which), so no patch is known to be gone, and one found now may already hold the fix.
        // Nothing here says the fix must be made again: the sentence asks for a scan.
        if (o.Stamp.Patch is null && now.Patch is not null)
            return $"The re-check of {of} run earlier is out of date: it found no single patch file to read when it started, and there is one now; scan again to confirm.";
        // one limit for both reads this landing awaits (T4-3)
        long until = Environment.TickCount64 + (long)EvidenceWait.TotalMilliseconds;
        // RM5f-1, T4-1 (Codex C20): the patch file stamped at the start comes first, re-read at its own path (another Output
        // Folder, profile or instance since then is the target's reason below, not a changed patch), and by its bytes, not
        // its size and write time. With no patch stamped at the start there is no file to re-read (and none is found now:
        // see above).
        if (o.Stamp.Patch is not null)
            switch (await Resolved(RecheckPatch.Now(o.Stamp, o.PatchAt), until, PatchNow.Unknown))
            {
                // the file is there with other contents: whether the fix is still in it is not known, and Write patch is
                // not the way to find out
                case PatchNow.Changed:
                    return $"The re-check of {of} run earlier is out of date: the patch file is still there but its contents changed since it started; scan again to confirm.";
                // nothing certain about the file: no verdict and no advice to write
                case PatchNow.Unknown:
                    return $"The re-check of {of} run earlier is not shown: SkyWright could not tell whether the patch file changed since it started; scan again to see whether this conflict is still there.";
                // M5f (RM5e-1): only a patch known to be gone means the fix is gone, so only then is the modder told to make
                // it again (RM5d-12: by the button's own label), whatever else changed with it, and (T4-1) only while a
                // new patch would be written for the same MO2 instance, profile and game into the same Output Folder
                case PatchNow.Gone:
                    return SameDestination(o.Stamp.Target, now.Target)
                        ? $"The re-check of {of} run earlier is out of date: the patch file changed since it started; to re-check it, make the fix again and press {WorkbenchHost.WritePatchLabel}."
                        : $"The re-check of {of} run earlier is out of date: the patch file is no longer where it was written and {TargetChange(o.Stamp.Target, now.Target)} changed since it started; scan again to see whether this conflict is still there.";
            }
        // T4-3 (Codex C20): the read of the plugin files started with the re-check is resolved before anything of the earlier
        // outcome is said (a row opened within ms of an early refusal finds it still running); null when it cannot be
        // (Resolved).
        var plugins = await Resolved(o.Plugins, until, null);
        bool moved = false;
        var what = plugins is { } p && p.Changed() ? "a plugin file of the load order"
                 // T2b (RT2-1): the mod list only when it is the same file (the same instance and profile) and it changed;
                 // another instance or profile has another mod list, and is named as itself below
                 : SameProfile(o.Stamp.Target, now.Target) && !o.Stamp.SameModlist(now) ? "the MO2 mod list"
                 // T4-1: the patch file's size and write time are no part of this: its bytes were compared above, and a
                 // write time moved on over the same bytes is no change
                 : (moved = o.Stamp with { Length = now.Length, WrittenUtc = now.WrittenUtc } != now) ? TargetChange(o.Stamp.Target, now.Target) : null;
        // T4-3: with nothing known to have changed, the earlier outcome is said only when the plugin files were compared;
        // otherwise one of them may have changed unseen, so the sentence asks for a scan and says no verdict
        if (what is null && plugins is null)
            return $"The re-check of {of} run earlier is not shown: SkyWright could not tell whether a plugin file of the load order changed since it started; scan again to confirm.";
        if (what is null) return $"This is the result of the re-check of {of} run earlier: {o.Text}";
        // T4-2: no single patch file then or now, and the target or the results moved: there is no fix on disk for a scan to
        // confirm, so the sentence says what is known and what a scan will show
        if (moved && o.Stamp.Patch is null)
            return $"The re-check of {of} run earlier is out of date: {what} changed since it started, and it found no single patch file to read then or now; scan again to see whether this conflict is still there.";
        // M5f (RM5e-1): the fix is still in the patch on disk, and Write patch would write a second patch with the same edit,
        // so the sentence asks for a scan, in Scenes' words
        return $"The re-check of {of} run earlier is out of date: {what} changed since it started; scan again to confirm.";
    }

    /// <summary>T4-3, T4-1: how long a landing waits for what it must know before it says an earlier outcome: the read of
    /// the patch file's bytes it starts on the pool, then the read of the load order's plugin files that started with the
    /// re-check (also on the pool, and almost always ended long before a row is opened again). One limit for both. T5-1:
    /// the landing awaits them, so the window's thread is not held meanwhile.</summary>
    internal static readonly TimeSpan EvidenceWait = TimeSpan.FromMilliseconds(500);

    /// <summary>T4-3: what <paramref name="read"/> answers, awaited (T5-1) until <paramref name="until"/>
    /// (<see cref="Environment.TickCount64"/>) at most; <paramref name="otherwise"/> when it has not ended by then or
    /// failed. The limit keeps a landing from waiting for ever on a read that does not end.</summary>
    static async Task<T> Resolved<T>(Task<T> read, long until, T otherwise)
    {
        var left = TimeSpan.FromMilliseconds(Math.Max(0, until - Environment.TickCount64));
        try { return await read.WaitAsync(left); }
        catch (Exception) { return otherwise; }   // past the limit (a TimeoutException), or the read's own failure
    }

    static bool Same(string? a, string? b) =>
        string.Equals(a?.TrimEnd('\\', '/'), b?.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether two write targets are the same MO2 instance and profile (so the same mod list file); two with no
    /// target are.</summary>
    static bool SameProfile(WriteTarget? a, WriteTarget? b) =>
        a is null || b is null ? a is null && b is null : Same(a.Instance, b.Instance) && Same(a.Profile, b.Profile);

    /// <summary>T4-1: whether a patch written now would go where the re-checked one was written, for the same load order: both
    /// targets are set, and are the same MO2 instance, profile and game Data folder with the same Output Folder.</summary>
    static bool SameDestination(WriteTarget? was, WriteTarget? now) =>
        was is not null && now is not null && SameProfile(was, now) && Same(was.DataDir, now.DataDir) && Same(was.PatchRoot, now.PatchRoot);

    /// <summary>T2b (RT2-1): what of the target or results changed, in the modder's words: the MO2 instance, else the profile,
    /// when the code can tell; otherwise (the Output Folder, the open results, a target appeared or went, or more than the
    /// stamp's fields can say) the general wording.</summary>
    static string TargetChange(WriteTarget? was, WriteTarget? now) =>
        was is not null && now is not null && !Same(was.Instance, now.Instance) ? "the MO2 instance"
        : was is not null && now is not null && !Same(was.Profile, now.Profile) ? "the profile"
        : "the profile, the Output Folder or the open results";
}
