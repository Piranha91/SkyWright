using System.Reflection;
using HarnessShared;
using SkyWright.Engine;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;

namespace ViewProbe;

// THE WORLD READ FEED (shared world read, unit 2b): the render's load-order walk (Program.cs) reads the world through the
// prepared files of SkyWright.Engine's WorldRead instead of walking every cell of every plugin.
//
// The walk's own rules are unchanged and still run: WinningRefWalk, NavmeshSelection, RefWhere, PlaneHistory, the enable
// chain tables and every record table are fed the same CellPlacements and the same Mutagen records, per plugin in load
// order and in each plugin's own order. What changes is WHICH cells are fed. The last-sighting rule
// (_shared/LastSighting.cs) says a later sighting in a cell the filter rejects is what removes an earlier version, so the
// feed is a closure, not the wanted cells:
//   1. The area: the target cell and the --nav-cell cells; for an exterior every cell of the target's worldspace that a
//      reference can be admitted or tracked from (within LargeRadius of the target, the loaded cells and one cell round
//      them, and any cell with no grid of its own); and EVERY worldspace cell holding a persistent reference, because the
//      persistent-merge candidates (persistentWin, refCellOf) are kept for the whole world and read by position. Every
//      plugin's every record of an area cell is fed.
//   2. Every reference and navmesh with a sighting in an area cell, and every watched door: each of their holders' cells
//      (WorldRead.ReferenceHolders / NavmeshHolders) is fed, so each of them is seen in every sighting it has.
//   3. The enable parent of every sighting of a reference fed by 2, followed transitively: its holders' cells are fed.
// A reference fed only partly (one in a holder cell that is not in the area) can be admitted nowhere, is no merge
// candidate, and is read by no table that is read for anything drawn; DESIGN.md (unit 2b) goes through each table.
//
// The non-placed records: every top-level record group of the plugin except the cell groups (worldspace records come
// without their cells), then the CELL records of the fed cells and the placed objects in them, which is what the record
// loop reads of the cell groups (CellLighting's interior XCLL and placed-light offsets, SceneWeather's regions).
internal static class WorldReadChoice
{
    internal const string SwitchVariable = "SKYWRIGHT_WORLD_READ", CacheVariable = "SKYWRIGHT_WORLD_READ_CACHE";

    /// <summary>--world-read on|off; null leaves it to the environment, then <see cref="Default"/>.</summary>
    internal static bool? Option;
    /// <summary>--world-read-cache DIR.</summary>
    internal static string? CacheOption;

    /// <summary>The setting when neither the option nor the environment states one.</summary>
    internal const bool Default = true;

    /// <summary>The switch, or a refusal sentence when the environment names neither on nor off.</summary>
    internal static bool On(out string? refusal)
    {
        refusal = null;
        if (Option is { } o) return o;
        string? v = Environment.GetEnvironmentVariable(SwitchVariable)?.Trim();
        if (string.IsNullOrEmpty(v)) return Default;
        if (v.Equals("on", StringComparison.OrdinalIgnoreCase)) return true;
        if (v.Equals("off", StringComparison.OrdinalIgnoreCase)) return false;
        refusal = $"{SwitchVariable} is '{v}', which is neither on nor off; set it to on or off, or unset it for {(Default ? "on" : "off")}.";
        return false;
    }

    internal static bool On() => On(out _);

    /// <summary>The prepared files' folder: --world-read-cache, then the environment, then %LOCALAPPDATA%/SkyWright/world-read.</summary>
    internal static string CacheFolder
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(CacheOption)) return Path.GetFullPath(CacheOption);
            string? env = Environment.GetEnvironmentVariable(CacheVariable)?.Trim();
            if (!string.IsNullOrEmpty(env)) return Path.GetFullPath(env);
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SkyWright", "world-read");
        }
    }

    static bool _printed;
    /// <summary>The choice, the reader's schema and the folder, once per process.</summary>
    internal static void PrintOnce()
    {
        if (_printed) return;
        _printed = true;
        Console.WriteLine(On()
            ? $"world read: on (prepared-file schema {WorldRead.Schema}): a view reads the load order from prepared files in {CacheFolder}, unless it needs every cell of every plugin walked"
            : "world read: off (every cell of every plugin is walked)");
    }

    /// <summary>The one rule for a view whose tables need every cell of every plugin walked: why, or null when the world
    /// read can feed it. Every input is known before anything is read, so such a view never opens the world read.
    /// <paramref name="swapIniCount"/> is asked only when the BOS index is still to be filled.</summary>
    internal static string? WholeWalkReason(bool stations, bool state, bool npcWatched, bool navLink, bool bosIndexToFill, Func<int> swapIniCount) =>
        stations ? "--stations files its floor from every cell of every plugin"
        : state ? "--state looks its switches up among the enable parents of every reference in the load order"
        : npcWatched ? "a watched NPC is looked up by its base in every cell of every plugin"
        : navLink ? "--nav-link counts every cell of every plugin it sees"
        : bosIndexToFill && swapIniCount() is > 0 and var n
            ? $"the Base Object Swapper's form index needs every record of the load order ({n} *_SWAP.ini found)"
        : null;

    /// <summary>The token a picture's recorded identity carries: which read produced the walk it was drawn from.</summary>
    internal static string Token(bool fed) => fed ? $"world-read={WorldRead.Schema}" : "world-read=off";

    /// <summary>This shot's token (set by the walk, or by the retained walk it reused).</summary>
    internal static string ShotToken = "world-read=off";
    /// <summary>A retained walk's token, by its prepared key.</summary>
    internal static readonly Dictionary<string, string> RetainedTokens = new(StringComparer.Ordinal);
}

internal sealed class WorldReadFeed
{
    internal WorldRead Read { get; }
    readonly IReadOnlyList<string> _paths;
    readonly List<WorldPluginCell>[] _cells;
    /// <summary>cell key -> every (plugin, row) holding a record of it, in load order.</summary>
    readonly Dictionary<FormKey, List<(int Plugin, int Row)>> _rowsOf = new();
    readonly double _openSeconds;

    // the plan
    SortedSet<int>[] _fed = Array.Empty<SortedSet<int>>();
    /// <summary>The fed rows whose CELL record and placed objects the record loop is given (Records): the target cell's, and
    /// every row holding a record of a reference that can be drawn.</summary>
    SortedSet<int>[] _recordRows = Array.Empty<SortedSet<int>>();
    readonly Dictionary<(int, int), CellPlacements> _read = new();
    int _keysFollowed, _parentsFollowed;
    double _planSeconds;

    WorldReadFeed(WorldRead read, IReadOnlyList<string> paths, double openSeconds)
    {
        Read = read; _paths = paths; _openSeconds = openSeconds;
        _cells = new List<WorldPluginCell>[paths.Count];
        for (int p = 0; p < paths.Count; p++)
        {
            _cells[p] = read.PluginCells(p).ToList();
            for (int r = 0; r < _cells[p].Count; r++)
            {
                var k = _cells[p][r].Cell;
                if (!_rowsOf.TryGetValue(k, out var l)) _rowsOf[k] = l = new List<(int, int)>(2);
                l.Add((p, r));
            }
        }
    }

    /// <summary>Open the reader over the order: every plugin hashed, the missing prepared files made. An unreadable plugin
    /// is refused as every walk refuses one (PluginRead.cs), naming it and its place in the order.</summary>
    internal static WorldReadFeed Open(IReadOnlyList<string> orderedPaths)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        WorldRead read;
        try { read = WorldRead.Open(orderedPaths, WorldReadChoice.CacheFolder); }
        catch (WorldReadException ex) { throw Refusal(ex, orderedPaths, "the world read (preparing its plugin files)"); }
        return new WorldReadFeed(read, orderedPaths, sw.Elapsed.TotalSeconds);
    }

    // The refusal every walk gives (PluginRead.cs): a plugin that will not open is PluginUnreadable; one that opens but whose
    // records fail while they are read is PluginWalkFailed, whose stack is printed; a plugin that changed while the order
    // was read, or a cache folder problem, is the reader's own sentence.
    static ReadRefusal Refusal(WorldReadException ex, IReadOnlyList<string> paths, string walk)
    {
        if (ex.PluginPath is not { } pp || ex.InnerException is not { } inner) return new ReadRefusal(ex.Message, ex);
        int i = -1;
        for (int k = 0; k < paths.Count; k++) if (string.Equals(Path.GetFullPath(paths[k]), Path.GetFullPath(pp), StringComparison.OrdinalIgnoreCase)) { i = k; break; }
        if (inner.GetType().Name == "WorldFileUnreadable") return new ReadRefusal(ex.Message, ex);   // the cache folder's file, not the plugin
        if (inner is IOException or UnauthorizedAccessException) return new PluginUnreadable(pp, i, paths.Count, walk, inner);
        try { using var probe = SkyrimMod.CreateFromBinaryOverlay(pp, SkyrimRelease.SkyrimSE); }
        catch (Exception openFailed) { return new PluginUnreadable(pp, i, paths.Count, walk, openFailed); }
        return new PluginWalkFailed(pp, i, paths.Count, walk, inner);
    }

    /// <summary>One plugin's cells, in its own walk order (the find-cell pass reads the facts only).</summary>
    internal IReadOnlyList<WorldPluginCell> PluginCells(int plugin) => _cells[plugin];

    CellPlacements CellAt(int p, int row)
    {
        if (_read.TryGetValue((p, row), out var cp)) return cp;
        try { cp = Read.PluginCellAt(p, row); }
        catch (WorldReadException ex) { throw Refusal(ex, _paths, "the world read"); }
        return _read[(p, row)] = cp;
    }

    /// <summary>Decide which cells feed the walk (the closure in the header), and read them.</summary>
    internal void Plan(FormKey target, bool interior, FormKey worldspace, (int X, int Y)? grid,
                       IReadOnlySet<(int X, int Y)>? visible, IEnumerable<FormKey> navCells, IEnumerable<FormKey> watchedDoors)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        int n = _cells.Length;
        _fed = Enumerable.Range(0, n).Select(_ => new SortedSet<int>()).ToArray();
        _read.Clear(); _keysFollowed = _parentsFollowed = 0;

        // 1. the area; drawArea: the area cells a drawn reference can come from (all but other worldspaces' persistent cells)
        var area = new HashSet<FormKey> { target };
        var drawArea = new HashSet<FormKey> { target };
        area.UnionWith(navCells);
        HashSet<(int X, int Y)>? nearVisible = null;
        if (visible is not null)
        {
            nearVisible = new();
            int reach = WinningRefWalk.EdgeRadius - 1;
            foreach (var v in visible)
                for (int dx = -reach; dx <= reach; dx++)
                    for (int dy = -reach; dy <= reach; dy++) nearVisible.Add((v.X + dx, v.Y + dy));
        }
        bool exterior = !interior && grid is not null && !worldspace.IsNull;
        for (int p = 0; p < n; p++)
            foreach (var c in _cells[p])
            {
                bool inWorld = exterior && c.Worldspace == worldspace;
                if (!c.Worldspace.IsNull && c.HoldsPersistent) { area.Add(c.Cell); if (inWorld) drawArea.Add(c.Cell); continue; }
                if (!inWorld) continue;
                if (c.Grid is not { } cg) { area.Add(c.Cell); drawArea.Add(c.Cell); continue; }   // its references are anchored by position
                if (RingReach.Ring(cg, grid!.Value) <= WinningRefWalk.LargeRadius || (nearVisible?.Contains(cg) ?? false)) { area.Add(c.Cell); drawArea.Add(c.Cell); }
            }

        // 2 and 3: every sighting of what the area holds, and the enable parents of those, transitively
        var keys = new HashSet<FormKey>(); var navs = new HashSet<FormKey>();
        var queue = new Queue<FormKey>(); var navQueue = new Queue<FormKey>();
        var parentsOf = new Dictionary<FormKey, List<FormKey>>();
        void Note(CellPlacements cp)
        {
            foreach (var r in cp.Refs)
                if (r.EnableParent is { } ep)
                {
                    if (!parentsOf.TryGetValue(r.FormKey, out var l)) parentsOf[r.FormKey] = l = new List<FormKey>(1);
                    l.Add(ep);
                    if (keys.Contains(r.FormKey) && keys.Add(ep)) { queue.Enqueue(ep); _parentsFollowed++; }
                }
        }
        bool Feed(int p, int row)
        {
            if (!_fed[p].Add(row)) return false;
            Note(CellAt(p, row));
            return true;
        }
        void FeedCell(int p, FormKey cell)
        {
            if (!_rowsOf.TryGetValue(cell, out var rows)) return;
            foreach (var (hp, hr) in rows) if (hp == p) Feed(hp, hr);
        }
        foreach (var cell in area)
            if (_rowsOf.TryGetValue(cell, out var rows))
                foreach (var (p, row) in rows) Feed(p, row);
        foreach (var cell in area)
            if (_rowsOf.TryGetValue(cell, out var rows))
                foreach (var (p, row) in rows)
                {
                    var cp = CellAt(p, row);
                    foreach (var r in cp.Refs) if (keys.Add(r.FormKey)) queue.Enqueue(r.FormKey);
                    if (cp.DeletedRefs is { } dr) foreach (var d in dr) if (keys.Add(d.FormKey)) queue.Enqueue(d.FormKey);
                    foreach (var nv in cp.Navmeshes) if (navs.Add(nv.FormKey)) navQueue.Enqueue(nv.FormKey);
                    if (cp.DeletedNavmeshes is { } dn) foreach (var d in dn) if (navs.Add(d.FormKey)) navQueue.Enqueue(d.FormKey);
                }
        foreach (var d in watchedDoors) if (keys.Add(d)) queue.Enqueue(d);
        while (queue.Count > 0 || navQueue.Count > 0)
        {
            while (navQueue.Count > 0)
            {
                var k = navQueue.Dequeue();
                foreach (var h in Read.NavmeshHolders(k)) FeedCell(h.Plugin, h.Cell);
            }
            while (queue.Count > 0)
            {
                var k = queue.Dequeue(); _keysFollowed++;
                foreach (var h in Read.ReferenceHolders(k)) FeedCell(h.Plugin, h.Cell);
                if (parentsOf.TryGetValue(k, out var ps))
                    foreach (var ep in ps) if (keys.Add(ep)) { queue.Enqueue(ep); _parentsFollowed++; }
            }
        }
        // The record loop's cell records: CellLighting reads the target's lighting and each drawn light's placed offsets,
        // SceneWeather the target's regions; a drawn reference has a sighting in a drawArea cell, and its every record is in
        // a holder's cell.
        _recordRows = Enumerable.Range(0, n).Select(_ => new SortedSet<int>()).ToArray();
        var drawn = new HashSet<FormKey>();
        foreach (var cell in drawArea)
            if (_rowsOf.TryGetValue(cell, out var rows))
                foreach (var (p, row) in rows)
                {
                    if (cell == target) _recordRows[p].Add(row);
                    var cp = CellAt(p, row);
                    foreach (var r in cp.Refs) drawn.Add(r.FormKey);
                }
        foreach (var k in drawn)
            foreach (var h in Read.ReferenceHolders(k))
                if (_rowsOf.TryGetValue(h.Cell, out var rows))
                    foreach (var (hp, hr) in rows) if (hp == h.Plugin) _recordRows[hp].Add(hr);
        _planSeconds = sw.Elapsed.TotalSeconds;
    }

    internal int FedCells => _fed.Sum(s => s.Count);
    /// <summary>Whether the plan feeds some record of <paramref name="cell"/> in <paramref name="plugin"/>.</summary>
    internal bool Fed(int plugin, FormKey cell) => _fed[plugin].Any(r => _cells[plugin][r].Cell == cell);
    internal int AllCells => _cells.Sum(c => c.Count);

    /// <summary>The one line a fed walk prints.</summary>
    internal string Describe() =>
        $"   world read: {FedCells:N0} of {AllCells:N0} plugin cells fed to the walk, {_recordRows.Sum(s => s.Count):N0} with their cell records ({_keysFollowed:N0} references followed to every plugin "
      + $"holding them, {_parentsFollowed:N0} of them enable parents); open {_openSeconds:0.00}s ({Read.Prepared} plugin file(s) prepared, "
      + $"{Read.Reused} reused, in {Read.Folder}), plan {_planSeconds:0.00}s";

    /// <summary>The fed cells of one plugin, in the plugin's own order, as LastSighting.Cells gives them.</summary>
    internal IEnumerable<CellPlacements> Cells(int plugin)
    {
        foreach (int row in _fed[plugin]) yield return CellAt(plugin, row);
    }

    // Every top-level record group of a plugin that is a record group (ISkyrimModGetter's IGroupGetter properties). The
    // cell groups are not one (a list group), and the worldspace group's records come without their cells.
    static readonly PropertyInfo[] Groups = typeof(ISkyrimModGetter).GetInterfaces().Append(typeof(ISkyrimModGetter))
        .SelectMany(i => i.GetProperties())
        .Where(p => typeof(IGroupGetter).IsAssignableFrom(p.PropertyType) && p.GetIndexParameters().Length == 0)
        .GroupBy(p => p.Name).Select(g => g.First()).ToArray();

    /// <summary>What the walk's record loop reads of one plugin, in place of EnumerateMajorRecords: every record of every
    /// top-level group (worldspace records without their cells), then the CELL record and the placed objects of the target
    /// cell and of every cell holding a record of a reference that can be drawn. The cell groups hold nothing else the loop reads: their LAND, NAVM and placed NPCs, hazards and the like
    /// match none of its branches.</summary>
    internal IEnumerable<IMajorRecordGetter> Records(ISkyrimModGetter mod, int plugin)
    {
        foreach (var g in Groups)
            if (g.GetValue(mod) is IGroupGetter group)
                foreach (var rec in group.Records) yield return rec;
        IEnumerable<(int Row, ICellGetter Cell)> cells;
        try { cells = Read.CellRecords(mod, plugin, _recordRows[plugin]).ToList(); }
        catch (WorldReadException ex) { throw Refusal(ex, _paths, "the world read"); }
        foreach (var (_, cell) in cells)
        {
            yield return cell;
            foreach (var placed in cell.Persistent) if (placed is IPlacedObjectGetter po) yield return po;
            foreach (var placed in cell.Temporary) if (placed is IPlacedObjectGetter po) yield return po;
        }
    }

    /// <summary>The groups Records walks, for the self-test.</summary>
    internal static IReadOnlyList<string> GroupNames => Groups.Select(g => g.Name).ToList();

    /// <summary>Drop the plan's cell reads once the walk is done.</summary>
    internal void Release() => _read.Clear();
}
