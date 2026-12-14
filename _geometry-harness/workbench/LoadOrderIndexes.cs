using SkyWright.Core;

namespace Workbench;

/// <summary>The record index of each load order the window has opened (<see cref="WorldIndex"/>), built once per load
/// order on a background task and kept for the session: the World tab's tree and the Results tab's row places read it.</summary>
internal static class LoadOrderIndexes
{
    const int Keep = 6;                                    // a results pair's two setups, a browsed load order, and room to go back
    static readonly object Gate = new();
    static readonly List<Kept> Built = new();

    /// <summary>A kept index: its load order (<see cref="Order"/>: instance, profile, game, order file), M3b's key (the order
    /// and its plugin files' identity), the files a lookup re-reads to decide a hit (the order's list files, then the plugin
    /// paths the index was built from) and what they read when it was kept. M3d: no stamp (null) when the lists named an
    /// active plugin no folder provided, so such an order is read again on every lookup.</summary>
    sealed class Kept(string order, string key, IReadOnlyList<string> lists, IReadOnlyList<string> paths, string? stamp, Task<WorldIndex> index)
    {
        public string Order { get; } = order;
        public string Key { get; } = key;
        public IReadOnlyList<string> Lists { get; } = lists;
        public IReadOnlyList<string> Paths { get; } = paths;
        public string? Stamp { get => Volatile.Read(ref _stamp); set => Volatile.Write(ref _stamp, value); }
        string? _stamp = stamp;
        public Task<WorldIndex> Index { get; } = index;
    }

    /// <summary>The stamp a lookup compares: the list files' sizes and write times, then the plugin files'.</summary>
    static string StampOf(IReadOnlyList<string> lists, IReadOnlyList<string> paths) =>
        MapTileCache.IdentityText(lists) + "\n" + MapTileCache.IdentityText(paths);

    /// <summary>The files that say what a load order is: the profile's plugins.txt, loadorder.txt and modlist.txt (a
    /// candidate is resolved through the profile's mod list too), the instance's ModOrganizer.ini (MO2's folder settings,
    /// which say where the mods, profiles and overwrite folders are; M3d), and the candidate's order file when there is one.</summary>
    static IReadOnlyList<string> ListFiles(LoadOrderSpec o)
    {
        var profileDir = Path.Combine(SkyWright.Core.Mo2Instance.Folders(o.Instance).ProfilesDir, o.Profile);
        var files = new List<string> { Path.Combine(profileDir, "plugins.txt"), Path.Combine(profileDir, "loadorder.txt"), Path.Combine(profileDir, "modlist.txt"), SkyWright.Core.Mo2Instance.IniPath(o.Instance) };
        if (o.OrderFile is not null) files.Add(Path.GetFullPath(o.OrderFile));
        return files;
    }

    /// <summary>M3c, a test seam: how many times <see cref="For"/> has read a load order (<see cref="ListedPathsOf"/>) on this
    /// thread. Per thread, so a test reads only its own calls.</summary>
    [ThreadStatic] static int _orderReadsHere;
    internal static int OrderReadsHere => _orderReadsHere;

    /// <summary>The load order's plugin files, winner last, read by the owner viewprobe reads them with: the profile's
    /// own lists, or the candidate order file resolved through that profile. Refused in one sentence.</summary>
    internal static IReadOnlyList<string> PathsOf(LoadOrderSpec o) => PathsOf(o, null);

    /// <summary><see cref="PathsOf(LoadOrderSpec)"/>; for a candidate, <paramref name="read"/> is the order file as a caller
    /// already read it, resolved in place of the file as it is now.</summary>
    static IReadOnlyList<string> PathsOf(LoadOrderSpec o, HarnessShared.CandidateFile? read)
    {
        if (o.OrderFile is null) return ProfileOrder(o).OrderedPaths;
        var (profileDir, mods, data, overwrite) = FoldersOf(o);
        var cfg = read is null
            ? HarnessShared.HarnessOrderCli.Resolve(o.Profile, profileDir, mods, data, overwrite, o.Game, o.OrderFile, null, null)
            : HarnessShared.HarnessOrderCli.Resolve(o.Profile, profileDir, mods, data, overwrite, o.Game, o.OrderFile, read);
        if (cfg.Refused) throw new InvalidOperationException(cfg.RefusedReason ?? $"the order file '{o.OrderFile}' was refused.");
        return cfg.OrderedPaths;
    }

    /// <summary>A profile's order as <see cref="Mo2LoadOrder.Build"/> reads it from the profile's lists; refused in one sentence
    /// when it is empty.</summary>
    static Mo2OrderResult ProfileOrder(LoadOrderSpec o)
    {
        var (profileDir, mods, data, overwrite) = FoldersOf(o);
        var r = Mo2LoadOrder.Build(profileDir, mods, data, overwrite);
        if (r.OrderedPaths.Count == 0)
            throw new InvalidOperationException($"the load order of {o.Label} is empty ({string.Join("; ", r.Warnings.DefaultIfEmpty("its plugins.txt and loadorder.txt list nothing"))}).");
        return r;
    }

    /// <summary>The order's folders (profile, mods, Data, overwrite), refused in one sentence when the profile folder, the
    /// game's Data folder or the candidate's order file is missing.</summary>
    static (string ProfileDir, string Mods, string Data, string Overwrite) FoldersOf(LoadOrderSpec o)
    {
        var mo2Folders = SkyWright.Core.Mo2Instance.Folders(o.Instance);
        string profileDir = Path.Combine(mo2Folders.ProfilesDir, o.Profile), data = Path.Combine(o.Game, "Data");
        if (!Directory.Exists(profileDir)) throw new InvalidOperationException($"the profile folder '{profileDir}' does not exist, so its load order cannot be read.");
        if (!Directory.Exists(data)) throw new InvalidOperationException($"'{o.Game}' has no Data folder, so the load order's plugins cannot be found.");
        if (o.OrderFile is not null && !File.Exists(o.OrderFile)) throw new InvalidOperationException($"the order file '{o.OrderFile}' does not exist, so {o.Label} cannot be read.");
        return (profileDir, mo2Folders.ModsDir, data, mo2Folders.OverwriteDir);
    }

    /// <summary>M3d (RM3c-2): what a lookup reads on the caller's thread. A profile's order is read as <see cref="PathsOf(LoadOrderSpec)"/>
    /// reads it (no plugin is hashed there); a candidate's names are only mapped to their files through the profile's lists
    /// (<see cref="HarnessShared.HarnessOrderCli.CandidatePaths"/>), and the candidate as read here is handed back for the build
    /// task's full resolve (legality and hashing).</summary>
    static IReadOnlyList<string> ListedPathsOf(LoadOrderSpec o, out HarnessShared.CandidateFile? read, out bool complete)
    {
        read = null;
        complete = true;   // a candidate naming a plugin no folder provides is refused, so it is never kept
        if (o.OrderFile is null)
        {
            var r = ProfileOrder(o);
            complete = r.ResolvedCount == r.ActiveCount;
            return r.OrderedPaths;
        }
        var (profileDir, mods, data, overwrite) = FoldersOf(o);
        try { read = HarnessShared.CandidateFile.Read(o.OrderFile); }
        catch (Exception ex) { throw new InvalidOperationException(ex.Message, ex); }   // the sentence the full resolve refuses with
        return HarnessShared.HarnessOrderCli.CandidatePaths(read, profileDir, mods, data, overwrite);
    }

    /// <summary>The index of a load order: the one already built or being built, else a new build. A build that failed
    /// is not kept, so asking again tries again. M3b: the key holds the order's plugin files as they are now (their paths
    /// in load order, each with its size and last write time, as <see cref="MapTileCache.Identity"/> reads them), so a
    /// plugin switched on or off in MO2, an order file rewritten, or a plugin replaced at the same path is a new index,
    /// built from exactly those paths; a reader holding the old index keeps it.
    /// M3c: a lookup first re-reads only the sizes and write times of the files the newest kept index of this load order
    /// was decided by (plugins.txt, loadorder.txt, modlist.txt, ModOrganizer.ini, the order file if any, and the plugin paths
    /// it was built from); if none changed it returns that index without reading the order. Otherwise it reads the order on
    /// the caller's thread, so the order a caller asked for is the one built, and keys it as M3b does. M3d: for a candidate
    /// that read only maps its names to files through the profile's lists, hashing nothing; its full resolve runs in the
    /// build task. A profile whose lists name an active plugin that no folder provided is read again on every lookup, so the
    /// plugin is seen as soon as it appears. The limit: a plugin copy that appears in a higher MO2 layer (for example the
    /// overwrite folder) with no list file changing is not seen until one of those files or one of the kept paths changes.
    /// CB1-1: a candidate read here (its files' stamp changed) whose names map to a kept index's files is validated by the
    /// full resolve before that index is handed back (<see cref="ValidatedHit"/>); a same-stamp hit reads nothing.</summary>
    internal static Task<WorldIndex> For(LoadOrderSpec o, IProgress<string>? say = null)
    {
        var order = string.Join("|", Path.GetFullPath(o.Instance), o.Profile, Path.GetFullPath(o.Game), o.OrderFile is null ? "" : Path.GetFullPath(o.OrderFile)).ToLowerInvariant();
        Kept? newest;
        lock (Gate)
        {
            Built.RemoveAll(b => b.Index.IsFaulted || b.Index.IsCanceled);
            newest = Built.LastOrDefault(b => b.Order == order);
        }
        if (newest?.Stamp is { } keptStamp && StampOf(newest.Lists, newest.Paths) == keptStamp)
            lock (Gate)
            {
                int at = Built.IndexOf(newest);
                if (at >= 0) { Built.RemoveAt(at); Built.Add(newest); return newest.Index; }
            }

        IReadOnlyList<string> lists, paths;
        HarnessShared.CandidateFile? read;
        bool complete;
        string listsSaid;
        try
        {
            lists = ListFiles(o);
            listsSaid = MapTileCache.IdentityText(lists);   // read before the order, so a list changed while it is read misses next time
            _orderReadsHere++;
            paths = ListedPathsOf(o, out read, out complete);
        }
        catch (Exception ex) { return Task.FromException<WorldIndex>(ex); }   // as before: the order's refusal is the task's
        var pathsSaid = MapTileCache.IdentityText(paths);
        var key = (order + "\n" + pathsSaid).ToLowerInvariant();
        var stamp = complete ? listsSaid + "\n" + pathsSaid : null;   // M3d: a named plugin no folder has is looked for again next time
        lock (Gate)
        {
            Built.RemoveAll(b => b.Index.IsFaulted || b.Index.IsCanceled);
            int at = Built.FindIndex(b => b.Key == key);
            if (at >= 0)
            {
                var hit = Built[at]; Built.RemoveAt(at); Built.Add(hit);
                if (read is null) { hit.Stamp = stamp; return hit.Index; }
                return ValidatedHit(o, read, paths, hit, stamp);   // CB1-1: a newly read candidate is validated before reuse
            }
            var task = Task.Run(async () =>
            {
                // M3d: a candidate's full resolve (its legality, and the hashing that needs) runs here, off the caller's thread,
                // on the candidate as the caller read it; a refusal is the task's, and so is an order whose files changed
                // between the caller's mapping and this read
                if (read is not null) Validate(o, read, paths);
                WorldReadPrepare.Start(o, WorldReadPrepare.SettingsFor(Array.Empty<string>(), Shell.Launcher.WorkFolder));   // its world-read files, beside the index (WorldReadPrepare.cs)
                say?.Report($"reading {paths.Count} plugin(s) of {o.Label}");
                var corpus = Program.Corpus();
                return await WorldIndex.BuildAsync(paths, say, CancellationToken.None, corpus);
            });
            Built.Add(new Kept(order, key, lists, paths, stamp, task));
            // the oldest is forgotten, not disposed: a tab may still be showing it, and it holds no file open
            while (Built.Count > Keep) Built.RemoveAt(0);
            return task;
        }
    }

    /// <summary>A candidate's full resolve (<see cref="PathsOf(LoadOrderSpec, HarnessShared.CandidateFile?)"/>: its legality, and
    /// the hashing that needs) on the candidate as the caller read it: refused in Resolve's sentence, or in one sentence when
    /// its files changed between the caller's mapping (<paramref name="paths"/>) and this read.</summary>
    static void Validate(LoadOrderSpec o, HarnessShared.CandidateFile read, IReadOnlyList<string> paths)
    {
        if (!PathsOf(o, read).SequenceEqual(paths, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException($"the files of {o.Label} changed on disk while it was read, so open it again.");
    }

    /// <summary>CB1-1: a kept index whose plugin files a NEWLY READ candidate maps to. The mapping is not validation: a name
    /// listed twice or one no folder provides drops out of it, and the base profile is not in the key, so the candidate is
    /// validated (<see cref="Validate"/>, off the caller's thread, as a new build's) before the kept index is handed back; a
    /// refusal is the returned task's. Only a validated reading gets the new stamp, so a refused candidate is read and refused
    /// again on the next lookup, never answered by the cheap same-stamp hit.</summary>
    static Task<WorldIndex> ValidatedHit(LoadOrderSpec o, HarnessShared.CandidateFile read, IReadOnlyList<string> paths, Kept hit, string? stamp) =>
        Task.Run(async () =>
        {
            Validate(o, read, paths);
            hit.Stamp = stamp;
            return await hit.Index.ConfigureAwait(false);
        });
}
