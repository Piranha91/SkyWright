using System.Diagnostics;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

/// <summary>Read complete spaces reached by S1-S4, then every holder and enable ancestor. No mesh-size
/// or cell-ring assumption. Delta files absent from this arm are planning input only, never indexed.</summary>
sealed class PopulationReadFeed
{
    public const string Policy = "+population-spaces-v1";
    public WorldRead Read { get; }
    readonly int _armPlugins;
    readonly IReadOnlyList<WorldPluginCell>[] _cells;
    readonly Dictionary<(int, FormKey), List<int>> _rowsOf = new();
    readonly Dictionary<(int, int), IReadOnlyList<WorldPlacedRecord>> _data = new();
    readonly SortedSet<(int Plugin, int Row)> _selected = new();
    readonly HashSet<FormKey> _keys = new();
    readonly long _budget;
    long _units;
    int _parents, _spaces;
    double _planSeconds;

    PopulationReadFeed(WorldRead read, int armPlugins, long budget)
    {
        Read = read; _armPlugins = armPlugins; _budget = budget;
        _cells = Enumerable.Range(0, read.PluginNames.Count).Select(read.PluginCells).ToArray();
        for (int p = 0; p < _cells.Length; p++)
            for (int r = 0; r < _cells[p].Count; r++)
            {
                var key = (p, _cells[p][r].Cell);
                if (!_rowsOf.TryGetValue(key, out var rows)) _rowsOf[key] = rows = new();
                rows.Add(r);
            }
    }

    public static PopulationReadFeed Open(IReadOnlyList<string> paths, PopulationScope population, string cache, long budget = 2_000_000)
    {
        var all = paths.Select(Path.GetFullPath).ToList();
        foreach (var p in population.PluginPaths)
            if (!all.Contains(p, StringComparer.OrdinalIgnoreCase)) all.Add(p);
        return new(WorldRead.Open(all, cache), paths.Count, budget);
    }

    IReadOnlyList<WorldPlacedRecord> Placed(int plugin, int row)
    {
        if (_data.TryGetValue((plugin, row), out var records)) return records;
        records = Read.PlacedAt(plugin, row);
        _units += records.Count;
        if (_units > _budget) throw new WorldReadException("The population spaces exceed the prepared-read planning budget; use the full plugin walk.");
        return _data[(plugin, row)] = records;
    }

    IEnumerable<(int Plugin, int Row)> Holders(FormKey key)
    {
        foreach (var h in Read.ReferenceHolders(key))
        {
            if (h.Duplicate) throw new WorldReadException($"{Read.PluginNames[h.Plugin]} holds duplicate reference {key}; use the full plugin walk.");
            foreach (var row in _rowsOf[(h.Plugin, h.Cell)]) yield return (h.Plugin, row);
        }
    }

    static FormKey Space(WorldPluginCell c) => c.Worldspace.IsNull ? c.Cell : c.Worldspace;

    public void Populate(OverlapIndex idx, PopulationScope population, IEnumerable<FormKey> predicateKeys)
    {
        var clock = Stopwatch.StartNew();
        var seeds = population.AcquisitionSeeds(Read, idx, Placed);
        var spaces = new HashSet<FormKey>();
        foreach (var key in seeds)
            foreach (var (p, row) in Holders(key)) spaces.Add(Space(_cells[p][row]));
        foreach (var c in _cells.SelectMany(c => c))
            if (population.FileCells.Contains(c.Cell)) spaces.Add(Space(c));
        _spaces = spaces.Count;
        for (int p = 0; p < _cells.Length; p++)
            for (int row = 0; row < _cells[p].Count; row++)
                if (spaces.Contains(Space(_cells[p][row])))
                {
                    _selected.Add((p, row));
                    _keys.UnionWith(Placed(p, row).Select(r => r.Reference));
                }
        _keys.UnionWith(seeds);
        _keys.UnionWith(predicateKeys);
        var queue = new Queue<FormKey>(_keys);
        while (queue.TryDequeue(out var key))
            foreach (var (p, row) in Holders(key))
            {
                _selected.Add((p, row));
                foreach (var e in Placed(p, row))
                    if (e.Reference == key && e.Ref?.EnableParent is { } parent && _keys.Add(parent))
                    { queue.Enqueue(parent); _parents++; }
            }
        Read.ConfirmUnchanged();
        // Planning must finish before any placement mutates the index: failures take a clean full-walk fallback.
        foreach (var (p, row) in _selected)
        {
            if (p >= _armPlugins) continue;
            var cell = Read.PluginCellAt(p, row);
            idx.NoteCell(cell);
            foreach (var e in Placed(p, row))
            {
                if (!_keys.Contains(e.Reference)) continue;
                if (e.Ref is { } r) idx.Record(p, cell.Cell, cell.Worldspace, r);
                else idx.Deletions.Note(p, e.Reference, e.Deleted, hasPlacement: false);
            }
        }
        _planSeconds = clock.Elapsed.TotalSeconds;
        _data.Clear();
    }

    public string Describe() => $"world read: population spaces and complete holders: {_spaces:N0} spaces, "
        + $"{_selected.Count(c => c.Plugin < _armPlugins):N0} plugin cells, {_keys.Count:N0} reference keys ({_parents:N0} enable ancestors); "
        + $"{Read.Prepared} files prepared, {Read.Reused} reused; open {Read.Timings.HashSeconds + Read.Timings.PrepareSeconds + Read.Timings.LoadSeconds:0.00}s, plan {_planSeconds:0.00}s";
}
