using HarnessShared;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;

/// <summary>overlapprobe --nudge-scope from the shared world read (the nudge's first press): instead of indexing every
/// reference of the load order, the index is fed only the references the neighbourhood can read, each with every record the
/// order holds of it, in the load order's own walk order, so every rule after pass 1 runs unchanged on it and the scope file
/// is the whole-order one byte for byte. GATE-1.md (C:/hc-runs/2026-11-28-nudge-first-press) argues the closure.
///
/// STUB (Gate 2): feeds the seeds alone; the strict tests (NudgeScopeFeedSelfTest.cs) are red against it.</summary>
public sealed class NudgeScopeFeed
{
    public WorldRead Read { get; }
    readonly IReadOnlyList<string> _paths;
    readonly List<WorldPluginCell>[] _cells;
    /// <summary>(plugin, cell key) -> that plugin's rows of the cell.</summary>
    readonly Dictionary<(int, FormKey), List<int>> _rowsOf = new();
    readonly double _openSeconds;
    double _planSeconds;
    int _keys, _rows;

    NudgeScopeFeed(WorldRead read, IReadOnlyList<string> paths, double openSeconds)
    {
        Read = read; _paths = paths; _openSeconds = openSeconds;
        _cells = new List<WorldPluginCell>[paths.Count];
        for (int p = 0; p < paths.Count; p++)
        {
            _cells[p] = read.PluginCells(p).ToList();
            for (int r = 0; r < _cells[p].Count; r++)
            {
                var k = (p, _cells[p][r].Cell);
                if (!_rowsOf.TryGetValue(k, out var l)) _rowsOf[k] = l = new List<int>(1);
                l.Add(r);
            }
        }
    }

    /// <summary>Open the world read over the order; a <see cref="WorldReadException"/> is the caller's reason to fall back.</summary>
    public static NudgeScopeFeed Open(IReadOnlyList<string> orderedPaths, string cacheFolder)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var read = WorldRead.Open(orderedPaths, cacheFolder);
        return new NudgeScopeFeed(read, orderedPaths, sw.Elapsed.TotalSeconds);
    }

    /// <summary>The swapper's form index for one plugin, as Ingest's walk fills it (WorldRead.FillBosIndex), from the plugin
    /// the caller opened.</summary>
    public void FillBos(BosFormIndex index, int plugin, ISkyrimModGetter mod)
        => Read.FillBosIndex(index, plugin, WorldRead.TopLevelRecords(mod));

    /// <summary>Feed <paramref name="idx"/> the neighbourhood of <paramref name="seeds"/> under <paramref name="layer"/> (null:
    /// the swapper is off), and the facts of the bases its references stand on. Returns why the neighbourhood must be read from
    /// every plugin instead, or null.</summary>
    public string? Populate(OverlapIndex idx, BosLayer? layer, int bosPlugin, IReadOnlyList<FormKey> seeds)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Feed(idx, seeds.ToHashSet());
        FillBases(idx);
        _planSeconds = sw.Elapsed.TotalSeconds;
        return null;
    }

    /// <summary>Every record of every key, in (plugin, row, record) order: the order Ingest records them in.</summary>
    void Feed(OverlapIndex idx, HashSet<FormKey> keys)
    {
        var rows = new SortedSet<(int P, int Row)>();
        foreach (var k in keys)
            foreach (var h in Read.ReferenceHolders(k))
                if (_rowsOf.TryGetValue((h.Plugin, h.Cell), out var rs)) foreach (var r in rs) rows.Add((h.Plugin, r));
        foreach (var (p, row) in rows)
        {
            var c = _cells[p][row];
            foreach (var e in Read.PlacedAt(p, row))
            {
                if (!keys.Contains(e.Reference)) continue;
                if (e.Ref is { } r) idx.Record(p, c.Cell, c.Worldspace, r);
                else idx.Deletions.Note(p, e.Reference, e.Deleted, hasPlacement: false);
            }
        }
        _keys = keys.Count; _rows = rows.Count;
    }

    /// <summary>The winning facts of every base the fed references stand on (BOS's effective bases too, when called after
    /// BosHook.Apply), as Ingest's walk keeps them: type and editor id, the model, the marker flag.</summary>
    public void FillBases(OverlapIndex idx)
    {
        foreach (var b in idx.RefBase.Values.Distinct().ToList())
        {
            if (Read.Base(b) is not { } f) continue;
            idx.BaseInfo[b] = (f.TypeName, f.EditorId);
            if (f.Model is { } m) idx.BaseMesh[b] = m; else idx.BaseMesh.Remove(b);
            if (f.IsMarker) idx.BaseIsMarker.Add(b); else idx.BaseIsMarker.Remove(b);
        }
    }

    /// <summary>The one line a fed scope prints.</summary>
    public string Describe() =>
        $"world read: on (prepared-file schema {WorldRead.Schema}): {_rows:N0} plugin cells read for the neighbourhood, {_keys:N0} references followed to every plugin holding them; "
      + $"open {_openSeconds:0.00} s ({Read.Prepared} plugin file(s) prepared, {Read.Reused} reused, in {Read.Folder}), plan {_planSeconds:0.00} s";
}
