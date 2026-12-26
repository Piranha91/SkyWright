namespace HarnessShared;

/// <summary>What became of the clean-up when a scan took the folder of saved results: not asked for; done; not done because the folder
/// was in use (by another scan, as far as SkyWright itself goes; who holds it is not known); or something in it could not be done (<see cref="AccessSavedUse.Problems"/> says what).</summary>
public enum AccessSavedCleaning { NotAsked, Done, AnotherScan, Failed }

/// <summary>A scan's use of the folder of saved results (plan 13.231 (2), (3) and (5)). While any scan, in this process or another,
/// holds one, no clean-up runs there: each holds a shared open of one file, and a clean-up needs that file alone; Windows lets go of it
/// when a program ends, however it ends. A scan that cannot take its place keeps off the folder (<see cref="Off"/>).
/// <para>A scan that finds no other removes the plugin readings and room results that no scan of this build can use: another build saved
/// them, or they are damaged. It deletes only files whose names the savers themselves give (<see cref="AccessExtractStore.IsFileName"/>,
/// <see cref="AccessSavedResults.IsFileName"/>), in the folders they use; every other file is left and listed (<see cref="NotOurs"/>).
/// A folder or file in it that Windows marks as a link (or as another special one) is never entered, measured or deleted (<see cref="Links"/>), and a scan keeps
/// off a folder of saved results that is itself a link: nothing behind it is opened. The model answers are left to their own cache, which keeps itself within its size.</para></summary>
public sealed class AccessSavedUse : IDisposable
{
    public const string UseName = "in-use", CleanedName = "cleaned-for-build.txt";
    const int SharingViolation = unchecked((int)0x80070020), LockViolation = unchecked((int)0x80070021);
    readonly string _dir;
    FileStream? _use;
    AccessSavedUse(string dir) => _dir = dir;

    /// <summary>Why this scan must not use the folder, in one plain sentence (null: it may, and is protected until this is disposed).</summary>
    public string? Off { get; private set; }
    public AccessSavedCleaning Cleaning { get; private set; }
    /// <summary>The files removed, and their bytes.</summary>
    public List<string> Removed { get; } = new();
    public long RemovedBytes { get; private set; }
    /// <summary>What could not be done, each in one plain sentence.</summary>
    public List<string> Problems { get; } = new();
    /// <summary>Files in the folder whose names are not ones SkyWright gives, and links to other places: left as they are.</summary>
    public List<string> NotOurs { get; } = new();
    public List<string> Links { get; } = new();
    /// <summary>The bytes of the files in the folder after the clean-up, links left out; null when it could not all be read, with
    /// <see cref="SizeWhy"/>.</summary>
    public long? Bytes { get; private set; }
    public string? SizeWhy { get; private set; }

    /// <summary>Use <paramref name="dir"/> until this is disposed, removing first what builds other than the ones named saved there (null
    /// builds: remove nothing). Another scan's clean-up is waited for up to <paramref name="wait"/> (a minute).</summary>
    public static AccessSavedUse Take(string dir, string? engineBuild = null, string? readerBuild = null, TimeSpan? wait = null)
    {
        dir = Path.GetFullPath(dir);
        var u = new AccessSavedUse(dir);
        string file = Path.Combine(dir, UseName), mark = Path.Combine(dir, CleanedName), now = engineBuild + "\n" + readerBuild + "\n";
        // before any file under it is touched
        if (AccessSavedFile.Redirected(dir, file) is { } link)
        {
            u.SizeWhy = link;
            u.Off = $"The saved results in {dir} were not used or measured, because {link}; check that it is an ordinary {(AccessSavedFile.Redirected(dir, dir) is null ? "file" : "folder")} that can be read and written.";
            return u;
        }
        bool clean = engineBuild is not null && readerBuild is not null;
        string what = "the folder could not be made";
        try
        {
            Directory.CreateDirectory(dir);
            what = $"{file} could not be opened";
            if (clean)
            {
                FileStream? alone = null;
                try { alone = new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
                catch (IOException ex) when (InUse(ex)) { u.Cleaning = AccessSavedCleaning.AnotherScan; }
                using (alone) if (alone is not null) u.Clean(mark, now, engineBuild!, readerBuild!);
            }
            var limit = wait ?? TimeSpan.FromMinutes(1);
            for (var until = DateTime.UtcNow + limit; ; Thread.Sleep(50))
                try { u._use = new FileStream(file, FileMode.OpenOrCreate, FileAccess.Read, FileShare.Read); break; }
                catch (IOException ex) when (InUse(ex))
                {
                    if (DateTime.UtcNow < until) continue;
                    u.SizeWhy = "the folder was in use by another program";
                    u.Off = $"The saved results in {dir} were not used, because the folder was in use by another program and could not be taken; run the scan again when no other program is using it.";
                    return u;
                }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            u._use?.Dispose(); u._use = null;
            u.SizeWhy = ex.Message.TrimEnd('.');
            u.Off = $"The saved results in {dir} were not used, because {what} ({ex.Message.TrimEnd('.')}); check that the folder can be read and written.";
            return u;
        }
        u.Measure();
        return u;
    }

    /// <summary>What the last clean-up wrote (null: no such file, or a link, which is not read).</summary>
    static string? Marked(string mark) => AccessSavedFile.Redirected(Path.GetDirectoryName(mark)!, mark) is null && File.Exists(mark) ? File.ReadAllText(mark) : null;

    static bool InUse(IOException ex) => ex.HResult is SharingViolation or LockViolation;

    public void Dispose() => _use?.Dispose();

    /// <summary>How many rooms' results the clean-up tried to open to see whether this build can use them.</summary>
    public int RoomResultsRead { get; private set; }
    public int RoomFoldersListed { get; private set; }
    public int RoomResultsSeen { get; private set; }

    void Clean(string mark, string now, string engine, string reader)
    {
        try
        {
            foreach (var d in Inside(new DirectoryInfo(Path.Combine(_dir, AccessExtractStore.FolderName))))
                if (AccessExtractStore.IsBuildFolder(d.Name) && d.Name != AccessExtractStore.Build[..16]) Empty(d, AccessExtractStore.IsFileName, _ => true);
            // each build's model answers have a folder of their own; the ones directly in the models folder are of builds before that
            var models = new DirectoryInfo(Path.Combine(_dir, ModelsName));
            foreach (var d in Inside(models))
                if (d.Name == SkyWright.Engine.MotionDiskCache.FolderName) EmptyModels(d);
                else if (AccessExtractStore.IsBuildFolder(d.Name) && d.Name != ModelsBuild)
                {
                    EmptyModels(new DirectoryInfo(Path.Combine(d.FullName, SkyWright.Engine.MotionDiskCache.FolderName)));
                    RemoveEmpty(d);
                }
            // A room's result names its builds inside it, and its file is named by a digest of them and all else it rests on, so no other
            // build can save under the name of a result of this one. The mark lists the names that were found to be this build's; every
            // other result is looked into, whoever saved it and whenever, for an older build may save here without a word. A mark that is
            // missing, cut or another build's only has more of them looked into.
            string? last = Marked(mark);
            var known = last?.StartsWith(now, StringComparison.Ordinal) == true ? last[now.Length..].Split('\n').ToHashSet(StringComparer.Ordinal) : [];
            var ours = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var d in Inside(new DirectoryInfo(_dir)).Where(d => AccessSavedResults.IsRoomFolder(d.Name)))
            {
                RoomFoldersListed++;
                Empty(d, AccessSavedResults.IsFileName, f =>
                {
                    RoomResultsSeen++;
                    string name = Path.GetFileNameWithoutExtension(f.Name);
                    if (!known.Contains(name))
                    {
                        RoomResultsRead++;
                        if (AccessSavedResults.NotReusable(f.FullName, engine, reader)) return true;
                    }
                    if (f.Extension == ".json") ours.Add(name);
                    return false;
                });
            }
            string text = now + string.Concat(ours.Select(n => n + "\n"));
            if (text != last && AccessSavedFile.Redirected(_dir, mark) is null)
                try { AccessSavedFile.Replace(_dir, mark, System.Text.Encoding.UTF8.GetBytes(text)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { Problems.Add($"The list of the room results this clean-up looked at could not be saved as {mark} ({ex.Message.TrimEnd('.')}), so a later clean-up may need to open them again; check that the folder can be written."); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Problems.Add($"The saved results folder {_dir} could not all be looked through for files that this build of SkyWright cannot reuse ({ex.Message.TrimEnd('.')}); check that it can be read."); }
        Cleaning = Problems.Count > 0 ? AccessSavedCleaning.Failed : AccessSavedCleaning.Done;
    }

    /// <summary>The folders in <paramref name="folder"/>, none when it is not there or is a link; a link among them is left out.</summary>
    IEnumerable<DirectoryInfo> Inside(DirectoryInfo folder) =>
        !folder.Exists || AccessSavedFile.IsLink(folder) ? [] : folder.GetDirectories().Where(d => !AccessSavedFile.IsLink(d)).ToList();

    /// <summary>Remove a model cache's own files, asked of the cache, and the folders that are empty then.</summary>
    void EmptyModels(DirectoryInfo version)
    {
        var buckets = Inside(version).ToList();
        foreach (var b in buckets) Empty(b, n => SkyWright.Engine.MotionDiskCache.IsOwnFile(Path.Combine(b.FullName, n)), _ => true);
        if (buckets.Count > 0) RemoveEmpty(version);
    }

    void Empty(DirectoryInfo folder, Func<string, bool> ours, Func<FileInfo, bool> old)
    {
        foreach (var f in folder.GetFiles())
        {
            if (!ours(f.Name) || AccessSavedFile.IsLink(f)) continue;
            bool known = false;
            try { if (!old(f)) continue; known = true; long n = f.Length; f.Delete(); Removed.Add(f.FullName); RemovedBytes += n; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Problems.Add(known ? $"{f.FullName}, which this build of SkyWright could not reuse, could not be removed ({ex.Message.TrimEnd('.')}); check that it is not read-only or open in another program."
                                   : $"{f.FullName} could not be read to see whether this build of SkyWright can reuse it ({ex.Message.TrimEnd('.')}), so it was left; check that it can be read and is not open in another program.");
            }
        }
        RemoveEmpty(folder);
    }

    /// <summary>Remove a folder with nothing in it. One that stays, because an older build saves into it at this moment, costs nothing.</summary>
    static void RemoveEmpty(DirectoryInfo folder)
    {
        if (folder.EnumerateFileSystemInfos().Any()) return;
        try { folder.Delete(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>One walk over the folder: its size, the files SkyWright did not name and the links.</summary>
    void Measure()
    {
        Bytes = null; SizeWhy = null; NotOurs.Clear(); Links.Clear();
        long bytes = 0;
        void Walk(DirectoryInfo d, Func<FileInfo, bool> ours, Func<DirectoryInfo, Func<FileInfo, bool>> below)
        {
            if (AccessSavedFile.IsLink(d)) { Links.Add(d.FullName); return; }
            foreach (var f in d.GetFiles())
                if (AccessSavedFile.IsLink(f)) Links.Add(f.FullName);
                else if (AccessSavedFile.Same(d.FullName, _dir) && (AccessSavedFile.Same(f.Name, UseName) || AccessSavedFile.Same(f.Name, CleanedName))) continue;   // this class's own two
                else { bytes += f.Length; if (!ours(f)) NotOurs.Add(f.FullName); }
            foreach (var s in d.GetDirectories()) { var o = below(s); Walk(s, o, _ => o); }
        }
        try
        {
            Walk(new DirectoryInfo(_dir), _ => false, d =>
                AccessSavedFile.Same(d.Name, AccessExtractStore.FolderName) ? f => AccessExtractStore.IsBuildFolder(f.Directory!.Name) && AccessExtractStore.IsFileName(f.Name)
                : AccessSavedFile.Same(d.Name, ModelsName) ? f => OwnModel(Path.GetRelativePath(d.FullName, f.FullName))
                : AccessSavedResults.IsRoomFolder(d.Name) ? f => f.DirectoryName == d.FullName && AccessSavedResults.IsFileName(f.Name)
                : _ => false);
            Bytes = bytes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SizeWhy = ex.Message.TrimEnd('.'); }
    }

    /// <summary>The folder of the model answers; in it each build of SkyWright gives MotionDiskCache a folder of its own.</summary>
    public const string ModelsName = "models";
    static readonly string ModelsBuild = SkyWright.Engine.MotionDiskCache.BuildOf(typeof(AccessSavedUse).Module);

    /// <summary>Whether a file of the models folder is the model cache's, in a build's folder or, from builds before those, directly.</summary>
    static bool OwnModel(string relative)
    {
        var at = relative.Split(Path.DirectorySeparatorChar);
        return (at.Length == 3 || at.Length == 4 && AccessExtractStore.IsBuildFolder(at[0])) && SkyWright.Engine.MotionDiskCache.IsOwnFile(relative);
    }

    /// <summary>The saved model answers of this folder; null when this scan keeps off it, when a link leads out of the place of its version of
    /// them anywhere, or when that is not known because the folder could not be looked through whole: the cache is then neither read nor
    /// written.</summary>
    public SkyWright.Engine.MotionDiskCache? ModelAnswers() => Off is null && NoModelAnswers() is null ? new(Answers) : null;

    /// <summary>Why this scan keeps off the saved model answers of a folder it otherwise uses, in one sentence (null: it does not).</summary>
    string? NoModelAnswers()
    {
        const string no = "This scan neither uses nor adds saved model answers, because";
        return Links.FirstOrDefault(OfModels) is { } link ? $"{no} {link} {AccessSavedFile.Kind(link)}."
             : Bytes is null ? $"{no} the saved results folder {_dir} could not be looked through for links ({SizeWhy}); check that it can be read."
             : AccessSavedFile.Redirected(_dir, Answers) is { } why ? $"{no} {why}; check that it is an ordinary folder that can be read." : null;
    }

    string Answers => Path.Combine(_dir, ModelsName, ModelsBuild);
    bool OfModels(string link) => AccessSavedFile.Same(link, Path.Combine(_dir, ModelsName)) || AccessSavedFile.Same(link, Answers)
        || link.StartsWith(Answers + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>What a link costs the scan, by what it stands in for (null: nothing this scan would use).</summary>
    string? Cost(string link)
    {
        string plugins = Path.Combine(_dir, AccessExtractStore.FolderName);
        if (AccessSavedFile.Same(link, plugins) || AccessSavedFile.Same(link, Path.Combine(plugins, AccessExtractStore.Build[..16])))
            return $"This scan neither uses nor saves plugin readings in {link}, so it reads the plugins themselves.";
        if (AccessSavedFile.Same(link, Path.Combine(_dir, CleanedName)))
            return $"The list of room results a clean-up has looked at is neither read from {link} nor saved there. When this folder can be cleaned up, SkyWright must check each saved room result; this scan tried to open {RoomResultsRead:N0}.";
        return AccessSavedFile.Same(Path.GetDirectoryName(link)!, _dir) && AccessSavedResults.IsRoomFolder(Path.GetFileName(link))
            ? $"This scan neither uses nor saves results in {link}, so if it checks that room it judges it afresh." : null;
    }

    /// <summary>What a run says of the folder: where the results are, how big they are, and what the clean-up did, one line each.</summary>
    public IEnumerable<string> Lines() => Off is not null ? [Off] : new[] { Now() }.Concat(Told());

    /// <summary>What a run's result says of the folder when the run has saved: the size then, not the one it started with, and beside it the
    /// other place that holds what a scan prepared, the plugins in <paramref name="prepared"/>.</summary>
    public IReadOnlyList<string> Ended(string prepared)
    {
        var told = Off is not null ? [Off] : Told().ToList();   // of the start: what was left out and removed then
        if (Off is null)
        {
            Measure();
            string but = Links.Count > 0 ? ", not counting what is named here as left out" : "";
            told.Insert(0, Bytes is { } b ? $"When this scan ended, the files in the saved results folder {_dir} took {Size(b)}{but}." : $"When this scan ended, the size of the saved results folder {_dir} could not be read ({SizeWhy}).");
        }
        var (bytes, links, why) = SizeOf(prepared);
        told.Insert(1, bytes is null && why is null ? $"There are no prepared plugins in {prepared}: the folder is not there."
                     : bytes is { } p ? $"When this scan ended, the files in the prepared plugins folder {prepared}, which other scans use too, took {Size(p)}{(links == 0 ? "" : links == 1 ? ", not counting 1 link or special file" : $", not counting {links:N0} links or special files")}."
                                      : $"When this scan ended, the size of the prepared plugins folder {prepared}, which other scans use too, could not be read ({why}).");
        return told;
    }

    static string Size(long bytes) => bytes == 0 ? "no space" : bytes < 100_000 ? "less than 0.1 MB" : $"{bytes / 1e6:N1} MB";

    /// <summary>The bytes of all files below <paramref name="folder"/> and how many links in it were left out, or why they could not be read;
    /// neither: no such folder.</summary>
    static (long? Bytes, int Links, string? Why) SizeOf(string folder)
    {
        try
        {
            var at = File.GetAttributes(folder);
            if (at.HasFlag(FileAttributes.ReparsePoint)) return (null, 0, $"it {AccessSavedFile.Kind(folder)} and was left alone");
            if (!at.HasFlag(FileAttributes.Directory)) return (null, 0, "a file stands where the folder should be");
            long bytes = 0; int links = 0;
            void Walk(DirectoryInfo d)
            {
                foreach (var f in d.EnumerateFileSystemInfos())
                    if (AccessSavedFile.IsLink(f)) links++;
                    else if (f is DirectoryInfo below) Walk(below);
                    else bytes += ((FileInfo)f).Length;
            }
            Walk(new DirectoryInfo(folder));
            return (bytes, links, null);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return (null, 0, null); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (null, 0, ex.Message.TrimEnd('.')); }
    }
    string Now() => Bytes is { } b ? $"Results are saved in {_dir}, which holds {(Links.Count > 0 ? $"{b / 1e6:N1} MB, not counting what is named here as left out" : b == 0 ? "no saved results" : $"{b / 1e6:N1} MB")}." : $"Results are saved in {_dir}, whose size could not be read ({SizeWhy}).";

    IEnumerable<string> Told()
    {
        if (Removed.Count > 0) yield return $"{(Removed.Count == 1 ? "1 file" : $"{Removed.Count:N0} files")} in the saved results folder that this build of SkyWright could not reuse {(Removed.Count == 1 ? "was" : "were")} removed ({Size(RemovedBytes)}).";
        if (Cleaning == AccessSavedCleaning.AnotherScan) yield return "The saved results folder was in use by another program, so this scan cleaned up nothing there.";
        foreach (var p in Problems) yield return p;
        // a folder that could not be looked through whole may hold more of them
        if (NotOurs.Count > 0) yield return $"SkyWright did not recognize {(Bytes is null ? "at least " : "")}{(NotOurs.Count == 1 ? $"1 file in the saved results folder and left it: {NotOurs[0]}" : $"{NotOurs.Count:N0} files in the saved results folder and left them, the first {NotOurs[0]}")}.";
        foreach (var l in Links)
        {
            yield return $"{l} {AccessSavedFile.Kind(l)}, so it was left out.";
            if (Cost(l) is { } cost) yield return cost;
        }
        if (NoModelAnswers() is { } no) yield return no;
    }
}
