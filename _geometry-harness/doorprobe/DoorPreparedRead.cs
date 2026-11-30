using HarnessShared;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

sealed record DoorReadCost(int CellSections, long RecordsDecoded, int RetainedVersions, int CandidateDoors,
    int DependencyRecords, int Prepared, int Reused);

/// <summary>Door records and their dependencies, detached from the prepared reader. A cell scan
/// retains only teleport candidates; holder batches then retrieve their complete histories, far
/// doors and enable parents. No navmesh, LAND or model payload is requested by record pairing.</summary>
sealed class DoorPreparedRead
{
    readonly WorldRead _read;
    readonly IReadOnlyList<WorldPluginCell>[] _tables;
    readonly Dictionary<FormKey, int[]>[] _rows;
    public Dictionary<FormKey, List<RefSight>> History { get; } = new();
    public HashSet<FormKey> Candidates { get; } = new();
    public HashSet<FormKey> SourceCells { get; }
    public int CellSections { get; private set; }
    public long RecordsDecoded { get; private set; }
    public int RetainedVersions => History.Values.Sum(h => h.Count);
    public string Identity => _read.Identity;
    public int Prepared => _read.Prepared;
    public int Reused => _read.Reused;
    public IReadOnlyList<WorldCell> AllCells => _read.AllCells;
    public void ConfirmUnchanged() => _read.ConfirmUnchanged();

    public DoorPreparedRead(DoorInput input)
    {
        _read = WorldRead.Open(input.Paths, input.CacheFolder ?? WorldReadSwitch.CacheFolder);
        _tables = Enumerable.Range(0, input.Paths.Count).Select(_read.PluginCells).ToArray();
        _rows = _tables.Select(t => t.Select((c, row) => (c.Cell, row)).GroupBy(c => c.Cell)
            .ToDictionary(g => g.Key, g => g.Select(c => c.row).ToArray())).ToArray();
        var winningCells = _read.AllCells;
        SourceCells = winningCells.Where(c => input.Cells is null || input.Cells.Contains(c.Cell.ToString())
            || c.EditorId is { } id && input.Cells.Contains(id)).Select(c => c.Cell).ToHashSet();
        if (input.Cells is { } requested)
            foreach (string name in requested)
                if (!winningCells.Any(c => string.Equals(c.Cell.ToString(), name, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(c.EditorId, name, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException($"The door source cell {name} is absent from the load order; check the requested cells.");

        // Do not retain every placed record while discovering doors. In a scoped run only the
        // requested containing cells are inventoried; global holders still follow moved winners.
        for (int p = 0; p < _tables.Length; p++)
            foreach (var cell in SourceCells)
                if (_rows[p].TryGetValue(cell, out var rows))
                    foreach (int row in rows)
                        foreach (var record in Read(p, row))
                            if (record.Ref?.Teleport is not null) Candidates.Add(record.Reference);

        var pending = Candidates.ToHashSet();
        while (pending.Count > 0)
        {
            var batch = pending; pending = new();
            var wanted = new Dictionary<(int Plugin, FormKey Cell), Dictionary<FormKey, WorldHolder>>();
            foreach (var key in batch)
            {
                History.Add(key, new());
                foreach (var h in _read.ReferenceHolders(key))
                {
                    if (!wanted.TryGetValue((h.Plugin, h.Cell), out var set)) wanted[(h.Plugin, h.Cell)] = set = new();
                    set.Add(key, h);
                }
            }
            foreach (var (at, keys) in wanted.OrderBy(kv => kv.Key.Plugin).ThenBy(kv => kv.Key.Cell.ToString(), StringComparer.Ordinal))
            {
                var records = _rows[at.Plugin][at.Cell].SelectMany(row => Read(at.Plugin, row))
                    .Where(r => keys.ContainsKey(r.Reference)).GroupBy(r => r.Reference).ToDictionary(g => g.Key, g => g.ToArray());
                foreach (var (key, holder) in keys)
                {
                    if (!records.TryGetValue(key, out var versions) || versions.Length == 0)
                        throw new InvalidDataException($"The prepared door record {key} is missing from its cell; rebuild the world-read cache and retry.");
                    var last = versions[^1]; var r = last.Ref;
                    bool complete = !holder.Duplicate && versions.Length == 1 && (r is not null || last.Deleted);
                    History[key].Add(new(at.Plugin, at.Cell, last.Deleted, r?.Position ?? default, r?.Teleport,
                        r?.InitiallyDisabled ?? false, r?.EnableParent, r?.EnableParentOpposite ?? false, r?.EditorId, complete));
                    foreach (var version in versions)
                    {
                        // Only source candidates need their far door. A far door's destination is
                        // already a key for LeadsBack, not another scene to traverse recursively.
                        if (Candidates.Contains(key) && version.Ref?.Teleport is { } tele && !tele.Door.IsNull) Need(tele.Door);
                        if (version.Ref?.EnableParent is { } parent && !EnableState.Resolve(parent, _ => null).Resolved) Need(parent);
                    }
                }
            }
            void Need(FormKey key) { if (!History.ContainsKey(key)) pending.Add(key); }
        }
        _read.ConfirmUnchanged();
    }

    IReadOnlyList<WorldPlacedRecord> Read(int plugin, int row)
    {
        var records = _read.PlacedAt(plugin, row); CellSections++; RecordsDecoded += records.Count; return records;
    }

    public WorldPluginCell? Cell(FormKey key, Func<int, bool> include)
    {
        for (int p = _tables.Length - 1; p >= 0; p--)
            if (include(p) && _rows[p].TryGetValue(key, out var rows))
                return rows.Length == 1 ? _tables[p][rows[0]] : null;
        return null;
    }

    public RefSight? Last(FormKey key, Func<int, bool> include)
        => History.GetValueOrDefault(key)?.LastOrDefault(r => include(r.Plugin));

    public EnableResolution Enabled(FormKey key, Func<int, bool> include)
        => EnableState.Resolve(key, k => Last(k, include) is { Complete: true, Deleted: false } r
            ? new EnableFacts(r.InitiallyDisabled, r.EnableParent, r.Opposite) : null);

    public DoorReadCost Cost => new(CellSections, RecordsDecoded, RetainedVersions, Candidates.Count,
        History.Count - Candidates.Count, Prepared, Reused);
}
