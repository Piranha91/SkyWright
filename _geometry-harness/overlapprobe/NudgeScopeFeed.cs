using HarnessShared;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;

/// <summary>overlapprobe --nudge-scope from the shared world read (the nudge's first press): instead of indexing every
/// reference of the load order, the index is fed only the references the neighbourhood can read, each with every record the
/// order holds of it, in the load order's own walk order, so every rule after pass 1 runs unchanged on it and the scope file
/// is the whole-order one byte for byte. GATE-1.md (C:/hc-runs/2026-11-28-nudge-first-press) argues the closure.
///
/// The strict tests are NudgeScopeFeedSelfTest.cs (overlapprobe --self-test, NS-1 to NS-17).</summary>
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
    /// the swapper is off). Returns why the neighbourhood must be read from every plugin instead, or null. The closure (GATE-1.md
    /// section 2): the seeds (C1); every record standing in their squares, widened by the swapper's largest relative shift of a
    /// base (C2, C3, C7), found by each cell row's placed-square box; the references a swapper line moves by reference (C6);
    /// each of those with every record any plugin holds of it (C4) and, transitively, the enable parent of every one of those
    /// records (C5). A base given an absolute position by the swapper (C8) and a reference a plugin holds twice (C9) fall back.</summary>
    public string? Populate(OverlapIndex idx, BosLayer? layer, int bosPlugin, IReadOnlyList<FormKey> seeds)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        _read.Clear();
        try
        {
            // the swapper's lines that can move a reference: by reference (C6), or every reference of a base (C7, C8)
            var byRef = new HashSet<FormKey>();
            float shift = 0;
            if (layer is not null)
            {
                // byBase: null when the line's key may be a reference or a base (BOS does not tell them apart in [Transforms])
                string? Moves(FormKey key, BosPoint3Range? pos, bool? byBase, string where)
                {
                    if (pos is null) return null;
                    bool isRef = byBase != true && Read.ReferenceHolders(key).Count > 0;
                    if (isRef) { byRef.Add(key); return null; }
                    if (byBase == false) return null;   // a reference line naming a reference this order does not hold moves nothing
                    if (!pos.Relative)
                        return $"a swapper line ({where}) gives every object of the base {key} the absolute position it names, so any of them anywhere in the load order may stand in the neighbourhood";
                    shift = Math.Max(shift, new[] { pos.X.Min, pos.X.Max, pos.Y.Min, pos.Y.Max }.Max(MathF.Abs));
                    return null;
                }
                foreach (var (k, list) in layer.SwapRefs) foreach (var e in list) if (Moves(k, e.Properties.Position, false, e.Where.ToString()) is { } why) return why;
                foreach (var (k, list) in layer.Properties) foreach (var e in list) if (Moves(k, e.Properties.Position, null, e.Where.ToString()) is { } why) return why;
                foreach (var (k, list) in layer.SwapForms) foreach (var e in list) if (Moves(k, e.Properties.Position, true, e.Where.ToString()) is { } why) return why;
                foreach (var (k, slots) in layer.SwapFormsConditional) foreach (var (_, slot) in slots) foreach (var e in slot.Lines) if (Moves(k, e.Properties.Position, true, e.Where.ToString()) is { } why) return why;
                foreach (var (k, slots) in layer.PropertiesConditional) foreach (var (_, slot) in slots) foreach (var e in slot.Lines) if (Moves(k, e.Properties.Position, true, e.Where.ToString()) is { } why) return why;
            }
            int widen = (int)MathF.Ceiling(shift / WorldGrid.Size);

            // phase 1: the seeds alone, with the swapper applied, for the squares the scope reads by
            var seedKeys = seeds.ToHashSet();
            if (Duplicate(seedKeys) is { } dupSeed) return dupSeed;
            var scratch = new OverlapIndex(trackShape: true) { Bos = idx.Bos };
            Feed(scratch, seedKeys);
            if (layer is not null) BosHook.Apply(scratch, layer, bosPlugin);
            var interiors = new HashSet<FormKey>();
            var exterior = new Dictionary<FormKey, HashSet<(int X, int Y)>>();
            foreach (var k in seeds)
            {
                if (scratch.WinningGeometryPose(k) is not { } s) continue;
                if (s.Interior) { interiors.Add(s.Cell); continue; }
                if (!exterior.TryGetValue(s.Worldspace, out var set)) exterior[s.Worldspace] = set = new();
                foreach (var (gx, gy) in NudgeQuick.NeighbourGrid(s.Pos))
                    for (int dx = -widen; dx <= widen; dx++)
                        for (int dy = -widen; dy <= widen; dy++) set.Add((gx + dx, gy + dy));
            }

            // phase 2: every record standing in the (widened) squares, any plugin
            var keys = new HashSet<FormKey>(seedKeys);
            keys.UnionWith(byRef);
            for (int p = 0; p < _cells.Length; p++)
                for (int row = 0; row < _cells[p].Count; row++)
                {
                    var c = _cells[p][row];
                    if (interiors.Contains(c.Cell))
                    {
                        foreach (var e in PlacedAt(p, row)) keys.Add(e.Reference);
                        continue;
                    }
                    if (c.Worldspace.IsNull || c.PlacedSquares is not { } box || !exterior.TryGetValue(c.Worldspace, out var set)) continue;
                    if (!set.Any(q => q.X >= box.MinX && q.X <= box.MaxX && q.Y >= box.MinY && q.Y <= box.MaxY)) continue;
                    foreach (var e in PlacedAt(p, row))
                        if (e.Ref is { } r && set.Contains(WorldGrid.Of(r.Position))) keys.Add(e.Reference);
                }

            // every record of each, and the enable parents of every record, transitively
            var queue = new Queue<FormKey>(keys);
            while (queue.Count > 0)
            {
                var k = queue.Dequeue();
                foreach (var h in Read.ReferenceHolders(k))
                {
                    if (h.Duplicate) return Twice(k, h.Plugin);
                    if (!_rowsOf.TryGetValue((h.Plugin, h.Cell), out var rs)) continue;
                    foreach (var r in rs)
                        foreach (var e in PlacedAt(h.Plugin, r))
                            if (e.Reference == k && e.Ref?.EnableParent is { } parent && keys.Add(parent)) { queue.Enqueue(parent); _parents++; }
                }
            }
            Feed(idx, keys);
            FillBases(idx);
        }
        catch (WorldReadException ex) { return ex.Message; }
        finally { _read.Clear(); _planSeconds = sw.Elapsed.TotalSeconds; }
        return null;
    }

    readonly Dictionary<(int, int), IReadOnlyList<WorldPlacedRecord>> _read = new();
    int _parents;
    IReadOnlyList<WorldPlacedRecord> PlacedAt(int p, int row)
        => _read.TryGetValue((p, row), out var l) ? l : _read[(p, row)] = Read.PlacedAt(p, row);

    string? Duplicate(IEnumerable<FormKey> keys)
    {
        foreach (var k in keys) foreach (var h in Read.ReferenceHolders(k)) if (h.Duplicate) return Twice(k, h.Plugin);
        return null;
    }

    string Twice(FormKey k, int plugin)
        => $"{Read.PluginNames[plugin]} holds more than one record of {k}, and the prepared file keeps only the last";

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
            foreach (var e in PlacedAt(p, row))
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
        $"world read: on (prepared-file schema {WorldRead.Schema}): {_rows:N0} plugin cells read for the neighbourhood, {_keys:N0} references followed to every plugin holding them ({_parents:N0} enable parents); "
      + $"open {_openSeconds:0.00} s ({Read.Prepared} plugin file(s) prepared{Read.PastWaitNote}, {Read.Reused} reused{(Read.Waited > 0 ? $", {Read.Waited} waited for while another program prepared them" : "")}, in {Read.Folder}), plan {_planSeconds:0.00} s";
}
