using System.Diagnostics;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;

namespace HarnessShared;

// READING EACH PLUGIN FILE ONCE IN A RUN (plan 13.70 (1); stage S3 part a, turn 5): the arms of an evaluation share most of
// their plugin files; each file is opened and read into its extraction (AccessOrderRead.Extract) once, and every arm replays the
// extractions in its own order (AccessOrderRead.Walk). With a store (turn 7, item 1), a plugin whose bytes a saved extraction
// was made from is not parsed at all: its extraction is loaded (AccessExtractStore).

/// <summary>Each plugin file read once within a run and shared by every arm that loads that file (plan 13.70 (1)): the file
/// opened once, and its extraction for a reading made once, by the file's resolved path and the name the order gives it. Each
/// arm still replays the extractions in its own order with its own masters (AccessOrderRead.Walk), so an arm that loads a plugin
/// from another file reads that file, and one that loads it in another place applies it there. Given a store, each extraction is
/// first looked up by the file's SHA-256, its name and the reading, and one read afresh is saved there. Disposing closes the
/// files.</summary>
public sealed class AccessPluginReads(AccessExtractStore? store = null) : IDisposable
{
    readonly Dictionary<string, ISkyrimModGetter> _mods = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<(string Path, string Name, AccessOrderRead.RoomsScope? Scope), AccessOrderRead.PluginExtract> _ex = new();
    readonly Dictionary<string, HeldPlugin> _held = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, (IEnumerator<ICellGetter> Next, List<ICellGetter> Seen)> _cells = new(StringComparer.OrdinalIgnoreCase);
    bool _cleaned;

    /// <summary>This run's use of the folder its store is in, let go when this is disposed.</summary>
    public AccessSavedUse? Use { get; init; }
    /// <summary>The store, unless this run could not take its place in its folder.</summary>
    AccessExtractStore? Store => Use is { Off: not null } ? null : store;

    /// <summary>Test seam: called with a plugin's path after its bytes are hashed and just before it is parsed.</summary>
    internal Action<string>? BeforeParse { get; set; }

    /// <summary>Extractions read from their plugin (parsed), asked for again in this run and reused, and loaded from the store.</summary>
    public int Reads { get; private set; }
    public int Reuses { get; private set; }
    public int Loaded { get; private set; }
    /// <summary>Plugins whose cell records were walked for a room's navmeshes after their extraction was loaded, and the records
    /// walked.</summary>
    public int PluginsReopened { get { lock (_cells) return _cells.Count; } }
    public int CellRecordsWalked { get { lock (_cells) return _cells.Values.Sum(c => c.Seen.Count); } }
    /// <summary>Extractions saved to the store in this run.</summary>
    public int Saved { get; private set; }
    /// <summary>Seconds spent hashing plugin files, loading saved extractions, parsing plugins and saving extractions.</summary>
    public double DigestSeconds { get; private set; }
    public double LoadSeconds { get; private set; }
    public double ParseSeconds { get; private set; }
    public double SaveSeconds { get; private set; }
    /// <summary>Saved extractions that could not be used, each with why; the plugin was read again.</summary>
    public List<AccessExtractMiss> Refused { get; } = new();
    /// <summary>Which of this run's extractions were not saved so far and why, in plain words (null: none, or there is no store).</summary>
    public string? SaveProblem
    {
        get { lock (_ex) return _stopped is { } s ? AccessSavedFile.NotSaved("reading", "plugin", "plugins", "read", _notSaved, Store!.Folder, s.Why, s.Check) : Use?.Off; }
    }
    /// <summary>The plugins whose extractions were not saved: the first that could not be, and every one read after it.</summary>
    public IReadOnlyList<string> NotSaved { get { lock (_ex) return [.. _notSaved]; } }
    readonly List<string> _notSaved = new();
    (string Why, string Check)? _stopped;

    /// <summary>The plugin files of a load order about to be walked: with a store, their cells are then opened together.</summary>
    public void Order(IEnumerable<string> paths) => Store?.Cells.Order(paths, Held);

    public ISkyrimModGetter Open(string path)
    {
        string full = Path.GetFullPath(path);
        lock (_mods)
            return _mods.TryGetValue(full, out var m) ? m : _mods[full] = PluginOpen.Open(full, "npcaccessprobe's arm walk");
    }

    /// <summary>SHA-256 of a plugin file's bytes, hashed once per file in a run. The plugin is opened first and stays open to the end of
    /// the run, and while it is open no other program can write, replace or rename it: the bytes hashed, the bytes parsed and the bytes
    /// a room's navmeshes are read from later are the same, so nothing is saved under the digest of other content.</summary>
    HeldPlugin Held(string path)
    {
        string full = Path.GetFullPath(path);
        lock (_held)
        {
            if (_held.TryGetValue(full, out var h)) return h;
            Open(full);
            var sw = Stopwatch.StartNew();
            _held[full] = h = HeldPlugin.Hold(full);
            DigestSeconds += sw.Elapsed.TotalSeconds;
            return h;
        }
    }
    public string Digest(string path) => Held(path).ContentSha;

    public AccessOrderRead.PluginExtract Extract(string path, string name, AccessOrderRead.RoomsScope? scope)
    {
        string full = Path.GetFullPath(path);
        var key = (full.ToLowerInvariant(), name.ToLowerInvariant(), scope);
        lock (_ex)
        {
            if (_ex.TryGetValue(key, out var hit)) { Reuses++; return hit; }
            HeldPlugin? plugin = null;
            var sw = Stopwatch.StartNew();
            if (Store is not null)
            {
                plugin = Held(full);
                sw.Restart();
                var (saved, why) = Store.Find(plugin, name, scope, place => SavedCell(plugin, name, place));
                LoadSeconds += sw.Elapsed.TotalSeconds;
                if (saved is not null) { Loaded++; return _ex[key] = saved; }
                if (why is not null) Refused.Add(new AccessExtractMiss(name, why));
            }
            BeforeParse?.Invoke(full);
            sw.Restart();
            var e = AccessOrderRead.Extract(Open(full), name, scope);
            ParseSeconds += sw.Elapsed.TotalSeconds;
            Reads++;
            if (Store is not null && _stopped is null)
            {
                sw.Restart();
                try
                {
                    if (!_cleaned) { _cleaned = true; AccessSavedFile.CleanStale(Store.Folder, Path.GetDirectoryName(Store.PathOf(plugin!.ContentSha, name, AccessOrderRead.ReadingKind(scope)))!, StaleName); }
                    Store.Save(plugin!, e); Saved++;
                }
                catch (Exception ex) when (ex is WorldReadException or IOException or UnauthorizedAccessException or System.Security.SecurityException or NotSupportedException or ArgumentException)
                {
                    // a store that cannot be written never costs the reading: the extraction stands, no other is tried, and the run says so once
                    _stopped = (AccessSavedFile.Redirected(Store.Folder, Store.PathOf(plugin!.ContentSha, name, AccessOrderRead.ReadingKind(scope))) ?? ex.Message.TrimEnd('.'),
                                ex is WorldReadException ? "the folder of prepared plugins can be written and has free space" : AccessSavedFile.CheckFolder);
                }
                SaveSeconds += sw.Elapsed.TotalSeconds;
            }
            if (_stopped is not null && !_notSaved.Contains(name, StringComparer.OrdinalIgnoreCase)) _notSaved.Add(name);
            return _ex[key] = e;
        }
    }

    static readonly System.Text.RegularExpressions.Regex StaleName = new(@"^.+\.extract\.(\d+)-[0-9a-f]{32}\.saving$");

    /// <summary>What a later look at a plugin file found that is not as it was, in one sentence (null: its size and time of last change are the
    /// same). Its content is not read again.</summary>
    public static string? Changed(string name, string full, long length, DateTime writtenUtc)
    {
        long now; DateTime at;
        try { var info = new FileInfo(full); now = info.Length; at = info.LastWriteTimeUtc; }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        { return $"{name} is no longer at {full}, where this scan first read it; put it back or take it out of the load order, then run the scan again."; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { return $"{name} could not be looked at again ({ex.Message.TrimEnd('.')}), so whether it is as this scan first read it is not known; check that the file can be read, then run the scan again."; }
        const string check = "check that no other program is changing it, then run the scan again.";
        return now != length ? $"{name} is {now:N0} bytes long, and it was {length:N0} when this scan first read it ({full}), so its content changed; {check}"
             : at != writtenUtc ? $"{name} has another time of last change than when this scan first read it ({full}). Its size is the same, and its content was not compared again; {check}" : null;
    }

    /// <summary>A cell record of a plugin whose extraction was loaded, by its place in the plugin: the plugin is opened when a
    /// walk first reads such a cell's navmeshes, and only when the file is still the one that was hashed.</summary>
    ICellGetter SavedCell(HeldPlugin was, string name, int place)
    {
        string full = was.Path;
        lock (_cells)
        {
            if (Changed(name, full, was.Length, was.WrittenUtc) is { } changed) throw new InvalidDataException(changed);
            if (!_cells.TryGetValue(full, out var c))
                _cells[full] = c = (PlacementExtract.CellRecords(Open(full)).Select(x => x.Cell).GetEnumerator(), new List<ICellGetter>());
            while (c.Seen.Count <= place && c.Next.MoveNext()) c.Seen.Add(c.Next.Current);
            if (place < 0 || place >= c.Seen.Count)
                throw new InvalidDataException($"{name} holds no cell record at place {place}, which its saved extraction names (digest {was.ContentSha[..12]}); run the scan again.");
            return c.Seen[place];
        }
    }

    public void Dispose()
    {
        lock (_cells) { foreach (var c in _cells.Values) c.Next.Dispose(); _cells.Clear(); }
        lock (_held) { foreach (var h in _held.Values) h.Dispose(); _held.Clear(); }
        lock (_mods) { foreach (var m in _mods.Values) (m as IDisposable)?.Dispose(); _mods.Clear(); }
        lock (_ex) _ex.Clear();
        Use?.Dispose();
    }
}
