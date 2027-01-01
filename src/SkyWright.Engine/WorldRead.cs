using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;

namespace SkyWright.Engine;

// ======================================================================
//  WorldRead — the SHARED, CACHED WORLD READ for given cells (shared world read, unit 1).
//
//  One prepared file per plugin (WorldReadFile), keyed by the plugin file's content hash, the file's schema and the
//  reader source/parser identity, holds a directory of every placed record the plugin holds, those records filed by
//  cell, the cells it holds and the facts of its modeled base records. A read of some cells replays the wanted cell
//  sections in load order and asks the directories which plugin's record of each reference wins: the last plugin in
//  the order that holds a record of it at all, with or without placement data. Record headers carry no position, so
//  every "where" comes from placement data.
// ======================================================================

/// <summary>A problem the reader cannot work around: one plain sentence saying what went wrong and what to try.</summary>
/// <param name="PluginPath">The plugin the problem is with, when it is one plugin's.</param>
public sealed class WorldReadException(string message, Exception? inner = null, string? pluginPath = null) : Exception(message, inner)
{
    public string? PluginPath { get; } = pluginPath;
}

/// <summary>One cell as the last plugin in the order that holds its record states it.</summary>
/// <param name="Worldspace">Null for an interior.</param>
/// <param name="Grid">Null for an interior and for a worldspace's persistent cell.</param>
/// <param name="IsPersistentCell">The worldspace's persistent cell (its top cell), which holds persistent references
/// wherever they stand.</param>
public sealed record WorldCell(FormKey Cell, string? EditorId, bool Interior, FormKey? Worldspace, (int X, int Y)? Grid, bool IsPersistentCell);

/// <summary>The winning record of one reference.</summary>
/// <param name="Ref">Everything the record's placement says; null when the winning record carries no placement data
/// (a deletion, nearly always).</param>
/// <param name="Plugin">The load-order index of the plugin whose record wins.</param>
/// <param name="Cell">The cell the winning record is filed under.</param>
/// <param name="Persistent">The winning record is in its cell's persistent list.</param>
/// <param name="Deleted">The winning record is flagged deleted.</param>
public sealed record WorldRef(FormKey Reference, PlacedRef? Ref, int Plugin, string PluginName, FormKey Cell, bool Persistent, bool Deleted)
{
    public bool HasPlacement => Ref is not null;
}

/// <summary>A reference an earlier plugin placed in the requested area whose winning record stands elsewhere.</summary>
/// <param name="FromPlugin">The last plugin whose record of it is in the requested area.</param>
/// <param name="FromCell">The cell that plugin files it under.</param>
/// <param name="Winner">The winning record, and where it is filed.</param>
public sealed record MovedOutRef(FormKey Reference, int FromPlugin, string FromPluginName, FormKey FromCell, WorldRef Winner);

/// <summary>What stands in the requested cells.</summary>
/// <param name="Cells">The requested cells that some plugin holds.</param>
/// <param name="Winners">The references standing in the area: winning, not deleted, with placement data.</param>
/// <param name="MovedOut">References placed in the area by an earlier plugin whose winning record stands elsewhere.</param>
/// <param name="Deleted">References seen in the area whose winning record is deleted, with or without placement
/// data, wherever that record is filed.</param>
/// <param name="Unplaced">References seen in the area whose winning record carries no placement data and is not
/// flagged deleted: it has no position the reader could give.</param>
public sealed record WorldAnswer(
    IReadOnlyList<WorldCell> Cells,
    IReadOnlyList<WorldRef> Winners,
    IReadOnlyList<MovedOutRef> MovedOut,
    IReadOnlyList<WorldRef> Deleted,
    IReadOnlyList<WorldRef> Unplaced);

/// <summary>The facts of one modeled base record, as the winning plugin's record gives them.</summary>
/// <param name="TypeName">Mutagen's record type name ("Static", "Light", "Armor", ...).</param>
/// <param name="Model">The model it is drawn with in the world (<see cref="BaseModel.Of"/>).</param>
/// <param name="FemaleModel">An armour's female ground model, else its male one (<see cref="BaseModel.FemaleOf"/>); null
/// for any other record.</param>
/// <param name="Obnd">OBND extents, |second − first| per axis; null when the record has none.</param>
/// <param name="IsMarker">The Is-Marker header flag (0x00800000).</param>
/// <param name="LightCanBeCarried">A light flagged Can Be Carried.</param>
public sealed record BaseFacts(FormKey Key, string TypeName, string? EditorId, string? Model, string? FemaleModel, Vec3? Obnd,
                               bool IsMarker, bool LightCanBeCarried, int Plugin, string PluginName)
{
    /// <summary>The winning base record is deleted.</summary>
    public bool Deleted { get; init; }
}

/// <summary>One placed record of one plugin's cell as its prepared file holds it (<see cref="WorldRead.PlacedAt"/>).</summary>
/// <param name="Ref">Its placement; null for a record with no placement data (a deletion, nearly always).</param>
public sealed record WorldPlacedRecord(FormKey Reference, PlacedRef? Ref, bool Persistent, bool Deleted);

/// <summary>Where <see cref="WorldRead.Open"/> spent its time, in seconds.</summary>
public sealed record WorldReadTimings(double HashSeconds, double PrepareSeconds, double LoadSeconds);

/// <summary>One plugin's record of a reference or a navmesh: the plugin, the cell it files the record under, and whether
/// the record is flagged deleted. <paramref name="Duplicate"/>: the plugin holds more than one record of the key
/// (references from schema 5, navmeshes from schema 6), so <paramref name="Cell"/> names only the last one walked.</summary>
public sealed record WorldHolder(int Plugin, FormKey Cell, bool Deleted, bool Duplicate = false);

/// <summary>One cell one plugin holds, with the facts <see cref="PlacementExtract.FromCell"/> gives it: the Interior flag as
/// the record states it, the worldspace (Null for an interior), the grid as the record states it (null for an interior).</summary>
/// <param name="IsPersistentCell">The record is its worldspace's persistent (top) cell.</param>
/// <param name="HoldsPersistent">Some placed reference with placement data in it is persistent (schema 3).</param>
/// <param name="Location">Where the cell record sits in the plugin (schema 3; <see cref="WorldRead.CellRecords"/>).</param>
/// <param name="PlacedSquares">The grid squares (<see cref="WorldGrid.Of"/>) its placed records with placement data stand
/// in, as a box: their least and greatest X and Y (schema 5); null when it holds none.</param>
/// <param name="NavmeshSquares">The box of grid squares touched by actual undeleted navmesh vertices (schema 6),
/// independent of the cell's filed grid and the navmesh's declared Min/Max. Null when no known vertices exist.</param>
/// <param name="NavmeshBoundsComplete">Every undeleted navmesh has finite, supported vertices; false means this cell
/// cannot be excluded by its bounds. Deleted headers do not supply geometry; unread undeleted headers remain unknown.</param>
public sealed record WorldPluginCell(FormKey Cell, string? EditorId, bool Interior, FormKey Worldspace, (int X, int Y)? Grid, bool IsPersistentCell,
                                     bool HoldsPersistent, WorldCellLocation Location, (int MinX, int MinY, int MaxX, int MaxY)? PlacedSquares = null,
                                     (int MinX, int MinY, int MaxX, int MaxY)? NavmeshSquares = null, bool NavmeshBoundsComplete = false);

/// <summary>The shared world read over one load order. Thread-safe for reads once open.</summary>
public sealed class WorldRead
{
    /// <summary>The prepared file's layout version. A change to what the file holds bumps it.</summary>
    public const int Schema = 10;   // 10: acoustic spaces and deleted bases; 9: a primitive's colour

    /// <summary>The reader/writer source and parser dependencies that determine prepared facts. Unrelated Engine
    /// edits and Debug/Release builds share this identity; changes to a preparation source or parser invalidate it.</summary>
    public static Guid ReaderVersion => WorldReadSourceIdentity.Version;
    /// <summary>Compatibility alias for existing callers and the prepared header's 16-byte reader identity.</summary>
    public static Guid EngineVersion => ReaderVersion;

    /// <summary>Plugins whose prepared file was made by this <see cref="Open"/>.</summary>
    public int Prepared { get; private set; }
    /// <summary>Plugins whose prepared file was already present and read.</summary>
    public int Reused { get; private set; }
    /// <summary>Plugins whose prepared file another reader was making when this one needed it: this one waited for that
    /// file and read it whole, and did not prepare it again.</summary>
    public int Waited { get; private set; }
    /// <summary>Of <see cref="Prepared"/>, the files this open made itself after another reader held the turn to make them
    /// longer than <see cref="PrepareWaitLimit"/>.</summary>
    public int PreparedPastWait { get; private set; }
    /// <summary>For a program's world-read line: ", N of them after ..." when some file was prepared past the wait, else "".</summary>
    public string PastWaitNote => PreparedPastWait > 0
        ? $", {PreparedPastWait} of them after another reader had been preparing them for {PrepareWaitLimit.TotalSeconds:0} s without finishing"
        : "";

    /// <summary>How long an open waits for another reader preparing the same file before it prepares that file itself: 120 s,
    /// about 17 times the longest preparation measured (Skyrim.esm, about 7 s on the lab), so a loaded machine still waits
    /// for a working preparer, and a hung one holds up every later reader by two minutes at most, not for ever.</summary>
    internal static TimeSpan PrepareWaitLimit = TimeSpan.FromSeconds(120);
    /// <summary>Prepared files rebuilt during a read because a cell's data failed its hash on disk after the open.</summary>
    public int Rebuilt { get; private set; }
    /// <summary>Schema, reader version and the ordered plugin names with their content hashes, for receipts.</summary>
    public string Identity { get; private set; } = "";
    public WorldReadTimings Timings { get; private set; } = new(0, 0, 0);
    /// <summary>The folder this read's prepared files are in: one per schema and reader version under the cache folder.</summary>
    public string Folder => WorldReadFile.BuildFolder(_cache, Schema, _engine);
    /// <summary>The folder this reader version's prepared files go in under <paramref name="cacheFolder"/>.</summary>
    public static string FolderFor(string cacheFolder) => WorldReadFile.BuildFolder(cacheFolder, Schema, EngineVersion);
    /// <summary>The plugins' file names, in load order.</summary>
    public IReadOnlyList<string> PluginNames { get; private set; } = Array.Empty<string>();

    readonly string[] _paths, _shas;
    readonly string _cache;
    readonly Guid _engine;
    readonly WorldFile[] _files;
    readonly object _rebuild = new();
    /// <summary>cell -> (plugin, row in that plugin's cell table), in load order.</summary>
    readonly Dictionary<FormKey, List<(int Plugin, int Row)>> _holders = new();
    readonly Dictionary<FormKey, WorldCell> _cells = new();
    readonly Dictionary<(FormKey Ws, int X, int Y), List<FormKey>> _grid = new();
    readonly Dictionary<FormKey, List<FormKey>> _persistentCells = new();

    WorldRead(string[] paths, string[] shas, string cache, Guid engine, WorldFile[] files)
    {
        _paths = paths; _shas = shas; _cache = cache; _engine = engine; _files = files;
        PluginNames = paths.Select(Path.GetFileName).ToArray()!;
        Identity = $"world read schema {Schema}; reader {engine:D}; plugins: " + string.Join("; ", PluginNames.Select((n, i) => $"{n} {shas[i]}"));
        for (int p = 0; p < files.Length; p++)
            for (int r = 0; r < files[p].Cells.Length; r++)
            {
                var c = files[p].Cells[r];
                if (!_holders.TryGetValue(c.Cell, out var list)) _holders[c.Cell] = list = new List<(int, int)>(1);
                list.Add((p, r));
                _cells[c.Cell] = new WorldCell(c.Cell, c.EditorId, c.Interior, c.Worldspace, c.Grid, c.IsPersistentCell);   // the last holder states it
            }
        foreach (var c in _cells.Values)
        {
            if (c.Worldspace is not { } ws) continue;
            if (c.IsPersistentCell) { if (!_persistentCells.TryGetValue(ws, out var pl)) _persistentCells[ws] = pl = new(); pl.Add(c.Cell); }
            else if (c.Grid is { } g) { if (!_grid.TryGetValue((ws, g.X, g.Y), out var gl)) _grid[(ws, g.X, g.Y)] = gl = new(); gl.Add(c.Cell); }
        }
    }

    /// <summary>Hash each plugin, prepare the files that are missing or do not match, and load their directories.</summary>
    public static WorldRead Open(IReadOnlyList<string> orderedPluginPaths, string cacheFolder) => Open(orderedPluginPaths, cacheFolder, EngineVersion);

    /// <summary><see cref="Open(IReadOnlyList{string}, string)"/>, saying how the preparation goes: <paramref name="onPrepared"/>
    /// is called with (files ready, files to prepare) once the plugins are hashed, when some file is missing, and after each
    /// missing file is ready, from any thread.</summary>
    public static WorldRead Open(IReadOnlyList<string> orderedPluginPaths, string cacheFolder, Action<int, int>? onPrepared) =>
        Open(orderedPluginPaths, cacheFolder, EngineVersion, onPrepared);

    /// <summary><see cref="Open(IReadOnlyList{string}, string)"/> for plugins the caller holds: they were hashed when they were taken
    /// hold of and cannot have changed since, so they are not hashed again. Keep them held while this read is used.</summary>
    public static WorldRead Open(IReadOnlyList<HeldPlugin> orderedPlugins, string cacheFolder) =>
        Open(orderedPlugins.Select(p => p.Path).ToList(), cacheFolder, EngineVersion, null, orderedPlugins.Select(p => p.ContentSha).ToList());

    /// <summary>The sha256 of the content of the plugin at <paramref name="plugin"/> this read was opened on, lower-case hex.</summary>
    public string ContentSha(int plugin) => _shas[plugin];

    /// <summary>Test seam: called with a plugin's path just before its prepared file is made (between the hash and the
    /// parse), so a test can change the plugin there.</summary>
    internal static Action<string>? BeforePrepare;

    /// <summary>Test seam: called with a plugin's path just before its records are parsed into the prepared file, so a test
    /// can write to the plugin while it is being prepared.</summary>
    internal static Action<string>? WhilePreparing;

    /// <summary><see cref="Open"/> as the Engine build <paramref name="engine"/> would (tests simulate a second build).</summary>
    internal static WorldRead Open(IReadOnlyList<string> orderedPluginPaths, string cacheFolder, Guid engine, Action<int, int>? onPrepared = null,
                                   IReadOnlyList<string>? known = null)
    {
        var paths = orderedPluginPaths.ToArray();
        foreach (var p in paths)
            if (!File.Exists(p)) throw new WorldReadException($"The plugin {Path.GetFileName(p)} was not found at {p}; check the load order's plugin paths.", null, p);
        try { Directory.CreateDirectory(cacheFolder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { throw new WorldReadException($"The world read's cache folder {cacheFolder} could not be made ({ex.Message}); choose a folder that can be written.", ex); }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var shas = known?.ToArray() ?? new string[paths.Length];
        if (known is null) Parallel.For(0, paths.Length, i =>
        {
            try { shas[i] = WorldReadFile.ContentSha(paths[i]); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { throw new WorldReadException($"The plugin {Path.GetFileName(paths[i])} could not be read ({ex.Message}); check that the file is not locked.", ex, paths[i]); }
        });
        double hash = sw.Elapsed.TotalSeconds;
        PreparedCache.Maintain(cacheFolder, engine, paths, shas);

        var files = new WorldFile[paths.Length];
        var missing = new List<int>();
        sw.Restart();
        Parallel.For(0, paths.Length, i => files[i] = TryLoad(cacheFolder, paths[i], shas[i], engine)!);
        for (int i = 0; i < paths.Length; i++) if (files[i] is null) missing.Add(i);
        double load = sw.Elapsed.TotalSeconds;

        sw.Restart();
        int ready = 0, waited = 0, pastWait = 0;
        if (missing.Count > 0) onPrepared?.Invoke(0, missing.Count);
        try
        {
            Parallel.ForEach(missing, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 8) }, i =>
            {
                bool w, late;
                (files[i], shas[i], w, late) = Prepare(cacheFolder, paths[i], shas[i], engine, refuseIfChanged: false);
                if (w) Interlocked.Increment(ref waited);
                if (late) Interlocked.Increment(ref pastWait);
                onPrepared?.Invoke(Interlocked.Increment(ref ready), missing.Count);
            });
        }
        catch (AggregateException ae) when (ae.InnerExceptions.FirstOrDefault(e => e is WorldReadException) is { } first) { throw first; }
        double prepare = sw.Elapsed.TotalSeconds;

        sw.Restart();
        var read = new WorldRead(paths, shas, cacheFolder, engine, files) { Prepared = missing.Count - waited, Reused = paths.Length - missing.Count, Waited = waited, PreparedPastWait = pastWait };
        read.Timings = new WorldReadTimings(hash, prepare, load + sw.Elapsed.TotalSeconds);
        return read;
    }

    static WorldFile? TryLoad(string cache, string path, string sha, Guid engine)
    {
        try { return WorldReadFile.Load(WorldReadFile.PathFor(cache, sha, Path.GetFileName(path), Schema, engine), sha, Path.GetFileName(path), Schema, engine); }
        catch (Exception ex) when (ex is WorldFileUnreadable or IOException or UnauthorizedAccessException or EndOfStreamException
                                      or ArgumentException or FormatException or OverflowException or IndexOutOfRangeException)
        { return null; }
    }

    /// <summary>Make the plugin's prepared file and load it, from the content <paramref name="sha"/> was taken of. The plugin
    /// is opened readable by others but not writable, movable or deletable, and hashed once more through that handle: the
    /// bytes parsed are then the bytes hashed. A plugin up to <see cref="InMemoryLimit"/> is read whole through it and the
    /// file let go before the parse, which reads those bytes; a larger one is held for its whole parse. When they are not the bytes hashed earlier, the
    /// plugin changed since: <paramref name="refuseIfChanged"/> (a query's rebuild, which answers beside the old content)
    /// refuses and writes nothing; otherwise (the open, which has answered nothing yet) the plugin is read under its new
    /// hash, which the result returns. An unreadable plugin is an error naming it.
    /// <para>One reader at a time, on this machine, prepares a given file (<see cref="PrepareTurn"/>): a reader that meets
    /// another preparing it waits its turn, and the open (not a query's rebuild, whose file on disk is the damaged one) then
    /// reads the file the other made, whole, and returns Waited. Files are only ever renamed into place complete, so no
    /// reader can see one half-written either way.</para></summary>
    static (WorldFile File, string Sha, bool Waited, bool PastWait) Prepare(string cache, string path, string sha, Guid engine, bool refuseIfChanged)
    {
        string name = Path.GetFileName(path);
        using var turn = PrepareTurn.Take(WorldReadFile.PathFor(cache, sha, name, Schema, engine));
        bool late = !turn.Owned;
        if (!refuseIfChanged && TryLoad(cache, path, sha, engine) is { } made) return (made, sha, !late, false);
        BeforePrepare?.Invoke(path);
        FileStream hold;
        try { hold = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { throw new WorldReadException($"The plugin {name} could not be read ({ex.Message}); check that the file is not locked.", ex, path); }
        byte[]? content = null;
        using (hold)
        {
            string now;
            if (hold.Length <= InMemoryLimit)
            {
                // A plugin up to the limit is read whole through the hold and parsed from those bytes, so the file is let
                // go before the parse: a patch the app writes meanwhile lands (risk 1 of the shared world read).
                try { content = ReadWhole(hold); }
                catch (IOException ex)
                { throw new WorldReadException($"The plugin {name} could not be read ({ex.Message}); check that the file is not locked.", ex, path); }
                now = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(content)).ToLowerInvariant();
            }
            else now = WorldReadFile.ContentSha(hold);
            if (now != sha)
            {
                if (refuseIfChanged)
                    throw new WorldReadException($"The plugin {name} changed while the load order was being read; read the load order again.", null, path);
                sha = now;
                if (TryLoad(cache, path, sha, engine) is { } ready) return (ready, sha, false, false);
            }
            if (content is null)
            {
                // A larger plugin (a base-game master) stays held for its whole parse, readable by others but not writable.
                WhilePreparing?.Invoke(path);
                return (Write(cache, path, sha, engine, name, null), sha, false, late);
            }
        }
        WhilePreparing?.Invoke(path);
        return (Write(cache, path, sha, engine, name, content), sha, false, late);
    }

    /// <summary>The largest plugin read into memory for its preparation, 64 MiB: on the lab every plugin but Skyrim.esm (250
    /// MB; Dragonborn.esm is 64.7 MB, the mods' largest 22 MB), and at most 8 preparations at once hold 512 MiB. Larger ones
    /// are held open while parsed, so a write to one of them fails until that parse ends (about 7 s for Skyrim.esm).</summary>
    internal static long InMemoryLimit = 64L << 20;

    static byte[] ReadWhole(FileStream fs)
    {
        fs.Position = 0;
        var bytes = new byte[fs.Length];
        int at = 0;
        while (at < bytes.Length)
        {
            int n = fs.Read(bytes, at, bytes.Length - at);
            if (n == 0) throw new IOException($"the file ended after {at:N0} of {bytes.Length:N0} bytes");
            at += n;
        }
        return bytes;
    }

    /// <summary>The turn to prepare one prepared file: a machine-wide named mutex per file path, so two programs (the app's
    /// background preparation and a probe it starts) and two threads of one program never make the same file at once. A
    /// reader that holds it longer than <see cref="PrepareWaitLimit"/> blocks nobody: the waiter goes on without the turn
    /// (<see cref="Owned"/> false) and prepares the file itself, into a temporary file of its own renamed into place whole,
    /// exactly as with the turn; the two files are made from the same content, so whichever rename lands last is right.</summary>
    sealed class PrepareTurn : IDisposable
    {
        readonly Mutex _m;
        internal bool Owned { get; }
        PrepareTurn(Mutex m, bool owned) { _m = m; Owned = owned; }
        internal static PrepareTurn Take(string preparedPath)
        {
            var id = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(preparedPath).ToLowerInvariant())), 0, 16);
            var m = new Mutex(false, @"Local\SkyWright.WorldRead." + id);
            bool owned;
            try { owned = m.WaitOne(PrepareWaitLimit); }
            catch (AbandonedMutexException) { owned = true; }   // its holder ended mid-preparation: the turn is ours, and its file was never renamed into place
            return new PrepareTurn(m, owned);
        }
        public void Dispose() { if (Owned) _m.ReleaseMutex(); _m.Dispose(); }
    }

    /// <summary>Prepare and load: from <paramref name="content"/>, the plugin's bytes, or else from the file the caller holds unchanged.</summary>
    static WorldFile Write(string cache, string path, string sha, Guid engine, string name, byte[]? content)
    {
        string at, final = WorldReadFile.PathFor(cache, sha, name, Schema, engine);
        try { at = WorldReadFile.WriteFor(path, sha, final, Schema, engine, content); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new WorldReadException($"The plugin {name} could not be read for the world read ({ex.GetType().Name}: {ex.Message}); check that it is a complete Skyrim Special Edition plugin, or take it out of the load order.", ex, path);
        }
        try
        {
            var f = WorldReadFile.Load(at, sha, name, Schema, engine);
            if (at != final)
            {
                // The rename failed (another reader holds the old file): keep this complete copy in memory and delete it,
                // so no temporary file is left; the next open tries the rename again.
                f.Bytes = File.ReadAllBytes(at);
                try { File.Delete(at); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            return f;
        }
        catch (WorldFileUnreadable why)
        { throw new WorldReadException($"The world read's prepared file for {name} could not be read back ({why.Message}); check the cache folder {cache} is not being changed by another program.", why, path); }
    }

    /// <summary>One cell blob; a blob that fails its hash rebuilds the plugin's prepared file once and reads again.</summary>
    List<WorldEntry> ReadCell(int plugin, int row) => WithRebuild(plugin, row, (f, r) => f.ReadCell(r), () => new List<WorldEntry>());

    T WithRebuild<T>(int plugin, int row, Func<WorldFile, int, T> read, Func<T> none)
    {
        var f = _files[plugin];
        try { return read(f, row); }
        catch (Exception ex) when (ex is WorldFileUnreadable or IOException or EndOfStreamException)
        {
            lock (_rebuild)
            {
                if (ReferenceEquals(_files[plugin], f)) { _files[plugin] = Prepare(_cache, _paths[plugin], _shas[plugin], _engine, refuseIfChanged: true).File; Rebuilt++; }
                var nf = _files[plugin];
                // The rebuilt file holds the same cells in the same walk order, so the row stands.
                return row < nf.Cells.Length && nf.Cells[row].Cell == f.Cells[row].Cell ? read(nf, row) : none();
            }
        }
    }

    /// <summary>For a reader that takes some records from the prepared files and others from the plugins themselves: hash
    /// every plugin again, and refuse in one sentence, naming the first plugin whose content is no longer the content this
    /// read was opened on.</summary>
    public void ConfirmUnchanged()
    {
        var now = new string?[_paths.Length];
        var unreadable = new Exception?[_paths.Length];
        Parallel.For(0, _paths.Length, i =>
        {
            try { now[i] = WorldReadFile.ContentSha(_paths[i]); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { unreadable[i] = ex; }
        });
        for (int i = 0; i < _paths.Length; i++)
        {
            if (unreadable[i] is { } ex)
                throw new WorldReadException($"The plugin {PluginNames[i]} could not be read again to check it had not changed while this view was reading it ({ex.Message}); run the view again.", ex, _paths[i]);
            if (now[i] != _shas[i])
                throw new WorldReadException($"The plugin {PluginNames[i]} changed while this view was reading it, so the view could mix its old and new records; run the view again.", null, _paths[i]);
        }
    }

    /// <summary>Every cell some plugin holds, as the last plugin holding it states it.</summary>
    public IReadOnlyList<WorldCell> AllCells => _cells.Values.ToList();

    /// <summary>One cell by its key, whole: an interior, a grid cell or a worldspace's persistent cell.</summary>
    public WorldAnswer Cell(FormKey cell) => Answer(new HashSet<FormKey> { cell }, new HashSet<FormKey>(), _ => false);

    /// <summary>The grid cells of <paramref name="worldspace"/> within <paramref name="ring"/> cells of (x, y), and
    /// with <paramref name="includePersistent"/> the worldspace's persistent references whose position lies in them.</summary>
    public WorldAnswer Exterior(FormKey worldspace, int x, int y, int ring, bool includePersistent)
    {
        if (ring < 0) throw new WorldReadException($"The ring {ring} is negative; ask for 0 (the one cell) or more.");
        var whole = new HashSet<FormKey>();
        for (int gx = x - ring; gx <= x + ring; gx++)
            for (int gy = y - ring; gy <= y + ring; gy++)
                if (_grid.TryGetValue((worldspace, gx, gy), out var cs)) whole.UnionWith(cs);
        var persistent = includePersistent && _persistentCells.TryGetValue(worldspace, out var pc) ? pc.ToHashSet() : new HashSet<FormKey>();
        return Answer(whole, persistent, p =>
        {
            var (gx, gy) = WorldGrid.Of(p);
            return Math.Abs(gx - x) <= ring && Math.Abs(gy - y) <= ring;
        });
    }

    /// <summary>The answer for the cells read whole and the persistent cells read by position: a reference with any
    /// record in the area is answered from its winning record.</summary>
    WorldAnswer Answer(HashSet<FormKey> whole, HashSet<FormKey> persistent, Func<Vec3, bool> inRing)
    {
        bool InArea(FormKey cell, PlacedRef? r) => whole.Contains(cell) || (persistent.Contains(cell) && r is not null && inRing(r.Position));
        var cells = new List<WorldCell>();
        var read = new Dictionary<(int Plugin, FormKey Key), (WorldEntry E, FormKey Cell)>();
        var lastIn = new Dictionary<FormKey, (int Plugin, FormKey Cell)>();
        foreach (var cell in whole.Concat(persistent))
        {
            if (!_cells.TryGetValue(cell, out var wc)) continue;
            cells.Add(wc);
            foreach (var (p, row) in _holders[cell])
                foreach (var e in ReadCell(p, row))
                {
                    read[(p, e.Key)] = (e, cell);
                    if (InArea(cell, e.Ref) && (!lastIn.TryGetValue(e.Key, out var li) || li.Plugin <= p)) lastIn[e.Key] = (p, cell);
                }
        }
        var winners = new List<WorldRef>(); var moved = new List<MovedOutRef>(); var deleted = new List<WorldRef>(); var unplaced = new List<WorldRef>();
        foreach (var (key, from) in lastIn)
        {
            if (Winner(key, read) is not { } w) continue;
            if (w.Deleted) deleted.Add(w);
            else if (w.Ref is null) unplaced.Add(w);
            else if (InArea(w.Cell, w.Ref)) winners.Add(w);
            else moved.Add(new MovedOutRef(key, from.Plugin, PluginNames[from.Plugin], from.Cell, w));
        }
        return new WorldAnswer(cells, winners, moved, deleted, unplaced);
    }

    /// <summary>The plugin whose record of the reference wins: the last in the order that holds one at all.</summary>
    (int Plugin, int Row)? WinnerRow(FormKey key)
    {
        for (int p = _files.Length - 1; p >= 0; p--)
        {
            int row = _files[p].Find(key);
            if (row >= 0) return (p, row);
        }
        return null;
    }

    WorldRef? Winner(FormKey key, Dictionary<(int Plugin, FormKey Key), (WorldEntry E, FormKey Cell)>? read)
    {
        if (WinnerRow(key) is not { } at) return null;
        var f = _files[at.Plugin];
        int cellRow = f.DirCell[at.Row];
        var cell = f.Cells[cellRow].Cell;
        WorldEntry e;
        if (read is not null && read.TryGetValue((at.Plugin, key), out var hit) && hit.Cell == cell) e = hit.E;
        else
        {
            var found = ReadCell(at.Plugin, cellRow).Where(x => x.Key == key).ToList();
            if (found.Count == 0) return null;
            e = found[^1];
        }
        return new WorldRef(key, e.Ref, at.Plugin, PluginNames[at.Plugin], cell, e.Persistent, e.Deleted);
    }

    /// <summary>The winning record of a reference wherever it is filed; null when no plugin holds one.</summary>
    public WorldRef? Lookup(FormKey reference) => Winner(reference, null);

    /// <summary>Every plugin's record of a reference, in load order, with the cell each files it under.</summary>
    public IReadOnlyList<WorldHolder> ReferenceHolders(FormKey reference)
    {
        var list = new List<WorldHolder>();
        for (int p = 0; p < _files.Length; p++)
        {
            var f = _files[p]; int i = f.Find(reference);
            if (i >= 0) list.Add(new WorldHolder(p, f.Cells[f.DirCell[i]].Cell, (f.DirFlags[i] & WorldFile.FlagDeleted) != 0, (f.DirFlags[i] & WorldFile.FlagDuplicate) != 0));
        }
        return list;
    }

    /// <summary>Per-plugin cells containing a placement whose raw base is <paramref name="baseKey"/>. Membership
    /// includes every historical version, disabled/deleted placements and duplicate records. Read the cell payload
    /// and apply the caller's existing winner/population rules; membership alone is not a current reference.</summary>
    public IEnumerable<(int Plugin, int Row)> PlacementCellsUsingBase(FormKey baseKey)
    {
        for (int p = 0; p < _files.Length; p++)
            foreach (int row in _files[p].PlacementCells(baseKey, parent: false)) yield return (p, row);
    }

    /// <summary>Per-plugin cells containing a placement whose raw enable parent is <paramref name="parent"/>.
    /// Locates historical children without reading unrelated cell payloads. Missing parents still have memberships;
    /// resolution, cycles and opposite-of-parent semantics remain the enable-state owner's job.</summary>
    public IEnumerable<(int Plugin, int Row)> PlacementCellsNamingParent(FormKey parent)
    {
        for (int p = 0; p < _files.Length; p++)
            foreach (int row in _files[p].PlacementCells(parent, parent: true)) yield return (p, row);
    }

    /// <summary>Modeled base keys held anywhere in this order, once each. Ask <see cref="Base"/> for winning facts.</summary>
    public IEnumerable<FormKey> ModeledBaseKeys()
    {
        var seen = new HashSet<FormKey>();
        foreach (var f in _files)
            foreach (ulong packed in f.BaseKeys)
            {
                var key = new FormKey(f.Keys[checked((int)(packed >> 32))], (uint)packed);
                if (seen.Add(key)) yield return key;
            }
    }

    /// <summary>Every plugin's record of a navmesh, in load order, with the cell each files it under.</summary>
    public IReadOnlyList<WorldHolder> NavmeshHolders(FormKey navmesh)
    {
        var list = new List<WorldHolder>();
        for (int p = 0; p < _files.Length; p++)
        {
            var f = _files[p]; int i = f.FindNav(navmesh);
            if (i >= 0) list.Add(new WorldHolder(p, f.Cells[f.NavCell[i]].Cell, (f.NavFlags[i] & WorldFile.FlagDeleted) != 0,
                (f.NavFlags[i] & WorldFile.FlagDuplicate) != 0));
        }
        return list;
    }

    /// <summary>The cells one plugin holds, in the order <see cref="PlacementExtract.FromMod"/> walks them with
    /// includeEmpty and includeDeletions (every cell record): keys and facts only, no cell data read.</summary>
    public IReadOnlyList<WorldPluginCell> PluginCells(int plugin)
        => _files[plugin].Cells.Select(c => new WorldPluginCell(c.Cell, c.EditorId, c.FcInterior, c.FcWorldspace, c.FcGrid, c.IsPersistentCell,
                                                                c.HoldsPersistent, c.Location, c.PlacedSquares, c.NavmeshSquares, c.NavmeshBoundsComplete)).ToList();

    // Every top-level record group of a plugin (ISkyrimModGetter's IGroupGetter properties). The cell groups are not one
    // (a list group), and the worldspace group's records come without their cells.
    static readonly System.Reflection.PropertyInfo[] Groups = typeof(ISkyrimModGetter).GetInterfaces().Append(typeof(ISkyrimModGetter))
        .SelectMany(i => i.GetProperties())
        .Where(p => typeof(Mutagen.Bethesda.Plugins.Records.IGroupGetter).IsAssignableFrom(p.PropertyType) && p.GetIndexParameters().Length == 0)
        .GroupBy(p => p.Name).Select(g => g.First()).ToArray();

    /// <summary>Every record of every top-level group of <paramref name="mod"/> (worldspace records without their cells),
    /// group by group: the records the world read does not hold, which a reader takes from the plugin itself.</summary>
    public static IEnumerable<Mutagen.Bethesda.Plugins.Records.IMajorRecordGetter> TopLevelRecords(ISkyrimModGetter mod)
    {
        foreach (var g in Groups)
            if (g.GetValue(mod) is Mutagen.Bethesda.Plugins.Records.IGroupGetter group)
                foreach (var rec in group.Records) yield return (Mutagen.Bethesda.Plugins.Records.IMajorRecordGetter)rec;
    }

    /// <summary>Fill the Base Object Swapper's index with one plugin, in load order, exactly as the walk over every record
    /// and every cell of it fills it: every record noted in the plugin's own EnumerateMajorRecords order (the first claim
    /// of an editor id follows that order), a record of a top-level group taken live from <paramref name="topLevel"/>
    /// (<see cref="TopLevelRecords"/> of the same plugin), the others from the swapper section; then the cells with placed
    /// content and every placed reference's list membership, in walk order.</summary>
    public void FillBosIndex(BosFormIndex index, int plugin, IEnumerable<Mutagen.Bethesda.Plugins.Records.IMajorRecordGetter> topLevel)
    {
        var bos = WithRebuildWhole(plugin, f => f.ReadBos());
        var live = new Dictionary<FormKey, Queue<Mutagen.Bethesda.Plugins.Records.IMajorRecordGetter>>();
        foreach (var r in topLevel)
        {
            if (!live.TryGetValue(r.FormKey, out var q)) live[r.FormKey] = q = new();
            q.Enqueue(r);
        }
        string Mismatch() => $"The prepared file for {PluginNames[plugin]} does not list the records the plugin holds; delete the cache folder {_cache} and try again.";
        foreach (var e in bos.Records)
        {
            if (!e.TopLevel) { index.Note(e.Key, e.Deleted, e.EditorId, e.Cell); continue; }
            if (!live.TryGetValue(e.Key, out var q) || q.Count == 0) throw new WorldReadException(Mismatch(), null, _paths[plugin]);
            index.Note(q.Dequeue());
        }
        if (live.Values.Any(q => q.Count > 0)) throw new WorldReadException(Mismatch(), null, _paths[plugin]);
        foreach (var (cell, ws) in bos.Cells) index.NoteCell(cell, ws);
        foreach (var (reference, persistent) in bos.Placed) index.NotePlaced(reference, persistent);
    }

    /// <summary>A whole-file read; a file that fails its hash rebuilds once, as a cell read does.</summary>
    T WithRebuildWhole<T>(int plugin, Func<WorldFile, T> read)
    {
        var f = _files[plugin];
        try { return read(f); }
        catch (Exception ex) when (ex is WorldFileUnreadable or IOException or EndOfStreamException)
        {
            lock (_rebuild)
            {
                if (ReferenceEquals(_files[plugin], f)) { _files[plugin] = Prepare(_cache, _paths[plugin], _shas[plugin], _engine, refuseIfChanged: true).File; Rebuilt++; }
                return read(_files[plugin]);
            }
        }
    }

    /// <summary>The cell records at <paramref name="rows"/> of <see cref="PluginCells"/>, from <paramref name="mod"/> (the
    /// plugin itself, opened by the caller), found by their <see cref="WorldPluginCell.Location"/> without walking the
    /// plugin's other cells. A row whose record is not where the prepared file says, or is another cell, is an error.</summary>
    public IEnumerable<(int Row, ICellGetter Cell)> CellRecords(ISkyrimModGetter mod, int plugin, IEnumerable<int> rows)
    {
        var f = _files[plugin];
        List<ICellBlockGetter>? blocks = null; List<IWorldspaceGetter>? worlds = null;
        foreach (int row in rows)
        {
            var c = f.Cells[row]; var at = c.Location;
            ICellGetter? cell = null;
            try
            {
                switch (at.Kind)
                {
                    case WorldCellKind.Interior:
                        blocks ??= mod.Cells.Records.ToList();
                        cell = blocks[at.A].SubBlocks[at.B].Cells[at.C];
                        break;
                    case WorldCellKind.PersistentCell:
                        worlds ??= mod.Worldspaces.Records.ToList();
                        cell = worlds[at.A].TopCell;
                        break;
                    case WorldCellKind.Exterior:
                        worlds ??= mod.Worldspaces.Records.ToList();
                        cell = worlds[at.A].SubCells[at.B].Items[at.C].Items[at.D];
                        break;
                }
            }
            catch (Exception ex) when (ex is ArgumentOutOfRangeException or IndexOutOfRangeException) { cell = null; }
            if (cell is null || cell.FormKey != c.Cell)
                throw new WorldReadException($"The cell {c.Cell} is not where the world read's prepared file for {PluginNames[plugin]} says it is; delete the cache folder {_cache} and try again.", null, _paths[plugin]);
            yield return (row, cell);
        }
    }

    /// <summary>Every placed record the prepared file holds for the cell at <paramref name="row"/> of <see cref="PluginCells"/>,
    /// in the plugin's own order (its references with placement data first, as <see cref="PlacementExtract.FromCell"/> gives
    /// them, then those without): a record with no placement data is kept, because it is still the reference's record here.</summary>
    public IReadOnlyList<WorldPlacedRecord> PlacedAt(int plugin, int row)
        => ReadCell(plugin, row).Select(e => new WorldPlacedRecord(e.Key, e.Ref, e.Persistent, e.Deleted)).ToList();

    /// <summary>The cell at <paramref name="row"/> of <see cref="PluginCells"/>, read back as the plugin read gives it.</summary>
    public CellPlacements PluginCellAt(int plugin, int row) => PluginCellAt(plugin, row, referencesOnly: false);

    /// <summary>Every cell of <see cref="PluginCells"/> in its order, read back through one open of the prepared file: whole, or, where
    /// <paramref name="referencesOnly"/> says so of a cell, as <see cref="PlacementExtract.FromCell(ICellGetter, FormKey, bool)"/>
    /// gives it for its references alone, whose navmeshes and land are then not read from the file. <paramref name="work"/> is the
    /// bytes of cells read and the cells whose navmeshes and land were read.</summary>
    public IReadOnlyList<CellPlacements> PluginCellsRead(int plugin, Func<WorldPluginCell, bool> referencesOnly, out (long Bytes, long CellData) work)
    {
        var rows = PluginCells(plugin);
        var cells = new CellPlacements[rows.Count];
        var f = _files[plugin];
        var (bytes, data) = (f.CellBytes, f.CellDataReads);
        using (var h = f.Bytes is null ? Hold(f.FilePath) : null)
        {
            f.Held = h;
            try { for (int i = 0; i < cells.Length; i++) cells[i] = PluginCellAt(plugin, i, referencesOnly(rows[i])); }
            finally { f.Held = null; }
        }
        work = (f.CellBytes - bytes, f.CellDataReads - data);
        return cells;
    }

    /// <summary>A prepared file open for many reads, or null when it cannot be opened (each read then meets that itself, and rebuilds).</summary>
    static Microsoft.Win32.SafeHandles.SafeFileHandle? Hold(string path)
    {
        try { return File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    CellPlacements PluginCellAt(int plugin, int row, bool referencesOnly)
    {
        var c = _files[plugin].Cells[row];
        var entries = ReadCell(plugin, row);
        var none = new WorldCellData(new(), null, null, false, new());
        var data = referencesOnly ? none : WithRebuild(plugin, row, (f, r) => f.ReadCellData(r), () => none);
        var refs = entries.Where(e => e.Ref is not null).Select(e => e.Ref!).ToList();
        var deleted = entries.Where(e => e.Ref is null && e.Deleted).Select(e => new DeletedRef(e.Key, e.RecordType ?? "", e.Persistent)).ToList();
        return new CellPlacements(c.Cell, c.EditorId, c.FcInterior, c.FcWorldspace, c.FcGrid, refs, data.Navmeshes, data.Land, deleted,
                                  data.LandUnreadableReason, data.LandDeclaresNoHeights, data.DeletedNavmeshes);
    }

    /// <summary>The cell one plugin holds under this key, as <see cref="PlacementExtract.FromCell"/> gives it from the
    /// plugin; null when the plugin holds no record of the cell. A plugin holding two records of one cell gives the first.</summary>
    public CellPlacements? PluginCell(int plugin, FormKey cell)
    {
        int row = Array.FindIndex(_files[plugin].Cells, c => c.Cell == cell);
        return row < 0 ? null : PluginCellAt(plugin, row);
    }

    /// <summary>The winning facts of a modeled base record wherever it is defined; null when no plugin holds one.</summary>
    public BaseFacts? Base(FormKey key)
    {
        for (int p = _files.Length - 1; p >= 0; p--)
        {
            int i = _files[p].FindBase(key);
            if (i < 0) continue;
            var b = _files[p].Bases[i];
            return new BaseFacts(key, b.TypeName, b.EditorId, b.Model, b.FemaleModel, b.Obnd, b.IsMarker, b.LightCanBeCarried, p, PluginNames[p]) { Deleted = b.Deleted };
        }
        return null;
    }
}
