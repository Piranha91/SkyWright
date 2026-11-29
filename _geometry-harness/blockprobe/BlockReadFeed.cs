using System.Diagnostics;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

/// <summary>
/// Acquire complete target spaces, then every historical holder and enable ancestor of their references.
/// The existing BlockWalk still decides which cells, floor records and navmeshes are admitted. In particular,
/// no new distance/OBND bound is used to exclude geometry. Other spaces need only the holders that can remove
/// a reference/navmesh from the target space, or resolve an enable chain. BOS and named states use the full walk.
/// </summary>
sealed class BlockReadFeed
{
    public WorldRead Read { get; }
    readonly List<WorldPluginCell>[] _cells;
    readonly Dictionary<(int, FormKey), List<int>> _rowsOf = new();
    readonly Dictionary<(int, int), CellPlacements> _data = new();
    readonly SortedSet<(int Plugin, int Row)> _selected = new();
    readonly HashSet<FormKey> _refs = new(), _navs = new();
    readonly Stopwatch _clock = Stopwatch.StartNew();
    long _units;
    int _parents;
    readonly long _planningBudget;

    BlockReadFeed(WorldRead read, long planningBudget)
    {
        Read = read; _planningBudget = planningBudget;
        _cells = Enumerable.Range(0, read.PluginNames.Count).Select(p => read.PluginCells(p).ToList()).ToArray();
        for (int p = 0; p < _cells.Length; p++)
            for (int r = 0; r < _cells[p].Count; r++)
            {
                var k = (p, _cells[p][r].Cell);
                if (!_rowsOf.TryGetValue(k, out var rows)) _rowsOf[k] = rows = new();
                rows.Add(r);
            }
    }

    public static BlockReadFeed Open(IReadOnlyList<string> paths, string cache, IEnumerable<CellPlacements> targets, long planningBudget = 2_000_000)
    {
        var feed = new BlockReadFeed(WorldRead.Open(paths, cache), planningBudget);
        feed.Plan(targets.ToList());
        return feed;
    }

    CellPlacements Cell(int p, int row)
    {
        if (_data.TryGetValue((p, row), out var c)) return c;
        c = Read.PluginCellAt(p, row);
        // Bound the extra retained planning data. A large selection uses the original streaming walk instead.
        _units += c.Refs.Count + (c.DeletedRefs?.Count ?? 0)
            + c.Navmeshes.Sum(n => (long)n.Vertices.Count + n.Triangles.Count);
        if (_units > _planningBudget) throw new WorldReadException("The selected route spaces exceed the prepared-read planning budget; use the full plugin walk.");
        return _data[(p, row)] = c;
    }

    void Plan(IReadOnlyList<CellPlacements> targets)
    {
        var targetKeys = targets.Select(c => c.Cell).ToHashSet();
        var interiors = new HashSet<FormKey>();
        var worlds = new HashSet<FormKey>();
        void Space(FormKey cell, bool interior, FormKey world)
        {
            if (interior) interiors.Add(cell);
            else if (!world.IsNull) worlds.Add(world);
            else throw new WorldReadException("A target route cell has no worldspace; use the full plugin walk.");
        }
        foreach (var c in targets) Space(c.Cell, c.Interior, c.Worldspace);
        // Cell overrides can change the space facts. Retain every version, not just the target plugin's version.
        foreach (var c in _cells.SelectMany(c => c))
            if (targetKeys.Contains(c.Cell)) Space(c.Cell, c.Interior, c.Worldspace);
        for (int p = 0; p < _cells.Length; p++)
            for (int r = 0; r < _cells[p].Count; r++)
            {
                var meta = _cells[p][r];
                if (!interiors.Contains(meta.Cell) && (meta.Interior || !worlds.Contains(meta.Worldspace))) continue;
                var c = Cell(p, r);
                _selected.Add((p, r));
                _refs.UnionWith(c.Refs.Select(v => v.FormKey));
                _refs.UnionWith((c.DeletedRefs ?? []).Select(v => v.FormKey));
                _navs.UnionWith(c.Navmeshes.Select(v => v.FormKey));
                _navs.UnionWith((c.DeletedNavmeshes ?? []).Select(v => v.FormKey));
            }

        var queue = new Queue<FormKey>(_refs);
        while (queue.TryDequeue(out var key))
            foreach (var h in Read.ReferenceHolders(key))
            {
                if (h.Duplicate) throw new WorldReadException($"{Read.PluginNames[h.Plugin]} holds duplicate reference {key}; use the full plugin walk.");
                foreach (int row in _rowsOf[(h.Plugin, h.Cell)])
                {
                    _selected.Add((h.Plugin, row));
                    foreach (var r in Cell(h.Plugin, row).Refs)
                        if (r.FormKey == key && r.EnableParent is { } parent && _refs.Add(parent))
                        { queue.Enqueue(parent); _parents++; }
                }
            }
        foreach (var key in _navs)
            foreach (var h in Read.NavmeshHolders(key))
            {
                if (h.Duplicate) throw new WorldReadException($"{Read.PluginNames[h.Plugin]} holds duplicate navmesh {key}; use the full plugin walk.");
                foreach (int row in _rowsOf[(h.Plugin, h.Cell)])
                { _selected.Add((h.Plugin, row)); Cell(h.Plugin, row); }
            }
    }

    public IEnumerable<CellPlacements> Cells(int plugin)
    {
        foreach (var (p, row) in _selected)
        {
            if (p != plugin) continue;
            var c = Cell(p, row);
            yield return c with
            {
                Refs = c.Refs.Where(r => _refs.Contains(r.FormKey)).ToList(),
                DeletedRefs = c.DeletedRefs?.Where(r => _refs.Contains(r.FormKey)).ToList(),
                Navmeshes = c.Navmeshes.Where(n => _navs.Contains(n.FormKey)).ToList(),
                DeletedNavmeshes = c.DeletedNavmeshes?.Where(n => _navs.Contains(n.FormKey)).ToList()
            };
        }
    }

    public string Describe() => $"world read: route spaces and complete holders: {_selected.Count:N0} plugin cells, {_refs.Count:N0} references ({_parents:N0} enable ancestors), {_navs.Count:N0} navmeshes; "
        + $"{Read.Prepared} files prepared, {Read.Reused} reused; open {Read.Timings.HashSeconds + Read.Timings.PrepareSeconds + Read.Timings.LoadSeconds:0.00}s, plan {_clock.Elapsed.TotalSeconds:0.00}s";
}
