using HarnessShared;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;

/// <summary>Bind raw record paths to the same prepared read by construction, once per scene analysis.</summary>
sealed class StationSceneSource
{
    internal StationAcquisitionCosts Costs { get; } = new();
    internal WorldRead Read { get; }
    internal IReadOnlyList<string> Paths { get; }
    StationRawFacts? _metadata;
    OcclusionNavDirectory? _navigation;
    internal OcclusionNavDirectory Navigation => _navigation ??= new(Read);
    (IReadOnlyDictionary<string, WorldFacts> Worlds, IReadOnlyList<StationLargeList> Lists)? _worlds;
    internal int MetadataPluginReads { get; private set; }
    internal int WorldMetadataPluginReads { get; private set; }
    StationSceneSource(string[] paths, string cache)
    {
        Paths = Array.AsReadOnly(paths); Read = WorldRead.Open(Paths, cache);
    }
    internal static StationSceneSource Open(IEnumerable<string> paths, string cache)
        => new(paths.Select(Path.GetFullPath).ToArray(), cache);

    /// <summary>World topology needs world records only, not every base or placed record in every plugin.</summary>
    internal IReadOnlyDictionary<string, WorldFacts> Worlds(CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (_worlds is { } saved) return saved.Worlds;
        var worlds = new Dictionary<string, WorldFacts>(StringComparer.Ordinal);
        var partial = new Dictionary<FormKey, bool>();
        var lists = new List<StationLargeList>();
        for (int p = 0; p < Paths.Count; p++)
        {
            cancel.ThrowIfCancellationRequested();
            using var mod = SkyrimMod.CreateFromBinaryOverlay(Paths[p], SkyrimRelease.SkyrimSE);
            WorldMetadataPluginReads++;
            foreach (var ws in mod.Worldspaces)
            {
                cancel.ThrowIfCancellationRequested();
                bool incoming = SkyWright.Core.PartialForms.InEffect(ws, mod.ModKey);
                if (!partial.TryGetValue(ws.FormKey, out var earlier) || SkyWright.Core.PartialForms.LaterCopyWins(earlier, incoming))
                {
                    partial[ws.FormKey] = incoming;
                    if (ws.IsDeleted) worlds.Remove(ws.FormKey.ToString());
                    else worlds[ws.FormKey.ToString()] = new(SkyWright.Core.WorldWater.DefaultHeight(ws),
                        ws.Parent?.Worldspace.FormKeyNullable is { IsNull: false } parent ? parent.ToString() : null);
                }
                // RNAM is still collected independently from every provider; its partial-form behavior is unmeasured.
                lists.Add(new(ws.FormKey, Read.PluginNames[p], Array.AsReadOnly(LargeReferenceLists.ListedIn(ws).ToArray()),
                    !(ws.Parent?.Worldspace.FormKey ?? FormKey.Null).IsNull));
            }
        }
        _worlds = (new System.Collections.ObjectModel.ReadOnlyDictionary<string, WorldFacts>(worlds), lists.AsReadOnly());
        return _worlds.Value.Worlds;
    }

    /// <summary>One retained metadata set, scoped to the bases the record snapshot can ask about. No
    /// placed-record walk or NIF parse. Returning a new scope evicts this memo, not any caller's facts.</summary>
    internal StationRawFacts Metadata(OcclusionSnapshot snapshot, CancellationToken cancel)
    {
        if (snapshot.WorldReadIdentity != Read.Identity) throw new ArgumentException("Station metadata belongs to another prepared read.");
        if (_metadata?.Snapshot == snapshot.Identity) return _metadata;
        var bases = new Dictionary<FormKey, StationBaseFacts>();
        var worlds = Worlds(cancel);
        var needed = snapshot.Bases.Keys.ToHashSet();
        var bounds = new FloorFeed.FloorIndex();
        for (int p = 0; p < Paths.Count; p++)
        {
            cancel.ThrowIfCancellationRequested();
            using var mod = SkyrimMod.CreateFromBinaryOverlay(Paths[p], SkyrimRelease.SkyrimSE);
            MetadataPluginReads++;
            var seen = new HashSet<FormKey>();
            foreach (var rec in WorldRead.TopLevelRecords(mod))
            {
                cancel.ThrowIfCancellationRequested();
                if (needed.Contains(rec.FormKey))
                {
                    bounds.NoteBase(rec);
                    bases[rec.FormKey] = new(BaseModel.Of(rec), !seen.Add(rec.FormKey) || rec.IsDeleted,
                        bounds.ReachOf(FormKey.Null).BoundsOf(rec.FormKey));
                }
            }
        }
        return _metadata = new(snapshot.Identity, new System.Collections.ObjectModel.ReadOnlyDictionary<FormKey, StationBaseFacts>(bases),
            worlds, _worlds!.Value.Lists);
    }
}

sealed record StationBaseFacts(string? Model, bool Unread, (Vec3 Min, Vec3 Max)? Bounds);
sealed record StationLargeList(FormKey World, string Plugin, IReadOnlyList<FormKey> References, bool HasParent);
sealed record StationRawFacts(string Snapshot, IReadOnlyDictionary<FormKey, StationBaseFacts> Bases,
    IReadOnlyDictionary<string, WorldFacts> Worlds, IReadOnlyList<StationLargeList> Lists);

/// <summary>Prepared cell sections for a finite set of station squares. Floor filing, large-reference
/// reach, water and enable resolution retain their existing owners. No NIF is decoded until a field
/// actually asks for it, and no route sampling runs here. The caller owns navmesh/child/primitive proof.</summary>
sealed class StationSceneFacts
{
    /// <summary>The same cell selection used by the reader, exposed before record closure is built.
    /// Persistent, displaced and large-reference anchor cells cannot disappear from the planned scope.</summary>
    internal static IReadOnlySet<FormKey> RequiredCells(WorldRead read, FormKey world,
        IReadOnlySet<(int X, int Y)> stationSquares)
    {
        var floorSquares = FloorSquares(stationSquares);
        bool Anchor((int X, int Y) a) => stationSquares.Any(g => Math.Abs((long)a.X - g.X) <= RingReach.LargeRadius
            && Math.Abs((long)a.Y - g.Y) <= RingReach.LargeRadius);
        return Enumerable.Range(0, read.PluginNames.Count).SelectMany(read.PluginCells)
            .Where(c => !c.Interior && c.Worldspace == world
                && (c.IsPersistentCell || c.HoldsPersistent || c.Grid is not { } grid || Anchor(grid)
                    || (c.PlacedSquares is { } b && floorSquares.Any(g => g.X >= b.MinX && g.X <= b.MaxX && g.Y >= b.MinY && g.Y <= b.MaxY))))
            .Select(c => c.Cell).ToHashSet();
    }

    static HashSet<(int X, int Y)> FloorSquares(IReadOnlySet<(int X, int Y)> squares)
    {
        var result = new HashSet<(int X, int Y)>();
        foreach (var (x, y) in squares)
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++) result.Add((checked(x + dx), checked(y + dy)));
        return result;
    }

    readonly FormKey _world;
    readonly FormKey? _interior;
    readonly List<PlacedRef> _interiorRefs = new();
    readonly OcclusionSnapshot _snapshot;
    readonly FloorFeed.FloorIndex _floor;
    readonly Dictionary<(int, int), GridCellFacts> _cells = new();
    readonly Dictionary<string, WorldFacts> _worlds = new(StringComparer.Ordinal);
    readonly HashSet<(int X, int Y)> _squares;
    readonly EnablePopulation _population;
    readonly List<string> _refusals = new();
    readonly Dictionary<FormKey, string?> _models = new();
    readonly HashSet<FormKey> _unreadModels = new();
    internal IReadOnlyList<string> Refusals => _refusals.AsReadOnly();
    internal bool Complete => _refusals.Count == 0;
    internal int CellSections { get; private set; }
    internal IReadOnlyDictionary<(int, int), Dictionary<FormKey, PlacedRef>> References => _floor.RefsOf(_world);
    internal IReadOnlyDictionary<(int, int), float[,]> Landscape => _floor.LandOf(_world);
    internal IReadOnlySet<FormKey> NavmeshSeeds { get; }
    internal IReadOnlySet<FormKey> RecordCells { get; }
    internal IReadOnlyList<PlacedRef> InteriorReferences => _interiorRefs.AsReadOnly();
    internal IReadOnlyDictionary<(int X, int Y), string> UnreadableLand => _floor.UnreadableLandWhy
        .Where(kv => kv.Key.Ws == _world).ToDictionary(kv => (kv.Key.X, kv.Key.Y), kv => kv.Value);

    /// <summary>Authored floor candidates before model reads, for input coverage and dependency accounting.</summary>
    internal IReadOnlyList<PlacedRef> FloorReferencesAt((int X, int Y) grid)
    {
        if (!_squares.Contains(grid)) throw new StationSceneUnreadable("floor inventory requested outside the read station squares");
        return _floor.NeighbourhoodOf(_world, grid).Refs.AsReadOnly();
    }

    internal StationSceneFacts(StationSceneSource source, OcclusionSnapshot snapshot,
        FormKey world, IReadOnlySet<(int X, int Y)> stationSquares, CancellationToken cancel = default)
        : this(source, snapshot, world, stationSquares, null, cancel) { }

    internal static StationSceneFacts Interior(StationSceneSource source, OcclusionSnapshot snapshot,
        FormKey cell, CancellationToken cancel = default)
        => new(source, snapshot, FormKey.Null, new HashSet<(int, int)>(), cell, cancel);

    StationSceneFacts(StationSceneSource source, OcclusionSnapshot snapshot, FormKey world,
        IReadOnlySet<(int X, int Y)> stationSquares, FormKey? interior, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var mark = source.Costs.Start();
        var read = source.Read; var paths = source.Paths;
        if (interior is null && (world.IsNull || stationSquares.Count == 0))
            throw new ArgumentException("Station input needs a worldspace and at least one proposed square.");
        if (interior is { } room && (room.IsNull || !read.AllCells.Any(c => c.Cell == room && c.Interior)))
            throw new ArgumentException("Interior input needs a known interior cell in this plugin view.");
        if (snapshot.WorldReadIdentity != read.Identity)
            throw new ArgumentException("Station records and prepared cells belong to different input snapshots.");
        _world = world; _interior = interior; _snapshot = snapshot; _squares = stationSquares.ToHashSet();
        var floorSquares = FloorSquares(_squares);
        bool Anchor((int X, int Y) a) => _squares.Any(g => Math.Abs((long)a.X - g.X) <= RingReach.LargeRadius
            && Math.Abs((long)a.Y - g.Y) <= RingReach.LargeRadius);
        _floor = new((ws, g) => ws == world && floorSquares.Contains(g), (ws, a) => ws == world && Anchor(a));
        _population = EnablePopulation.Of(key => snapshot.Chains.Version(key, null) is { Deleted: false, FactsComplete: true } v
            ? new EnableFacts(v.InitiallyDisabled, v.EnableParent, v.Opposite) : null, EnablePopulation.BaselineStateName);
        var navs = new HashSet<FormKey>(); NavmeshSeeds = navs;
        var tables = Enumerable.Range(0, paths.Count).Select(read.PluginCells).ToArray();
        var selectedCells = interior is { } inside ? new HashSet<FormKey> { inside } : RequiredCells(read, world, _squares);
        RecordCells = selectedCells;
        var covered = snapshot.Cells.ToHashSet();
        foreach (var missing in selectedCells.Except(covered).OrderBy(k => k.ToString(), StringComparer.Ordinal))
            _refusals.Add($"record dependency snapshot does not cover station cell {missing}");
        // A nondeleted header without placement must not vanish from the floor's inventory. Inspect every
        // scene seed with a sighting in the selected cells, including a winner filed remotely.
        foreach (var key in snapshot.Inventory)
            if (snapshot.Locations.TryGetValue(key, out var locations) && locations.Any(l => selectedCells.Contains(l.Cell))
                && snapshot.Chains.Version(key, null) is not { FactsComplete: true })
                _refusals.Add($"station reference {key} has unread winning facts");
        if (!Complete) return; // Refused scope needs no cell decode or top-level metadata pass.

        var basesNeeded = new HashSet<FormKey>();
        var chosen = tables.Select(t => t.Select((c, row) => (Cell: c, Row: row))
            .Where(x => selectedCells.Contains(x.Cell.Cell)).ToArray()).ToArray();
        // Every copy of a relevant cell participates in body selection, including a later copy
        // filed outside the square. A full move removes the old water; a partial move does not.
        // In TestCWHoldStart the persistent cell and the exterior both store XCLC (0, 0).
        // Swapping their heights in game changed the water with the exterior in all four runs.
        // Keep the persistent row in chosen for its references. Only grid cells supply water.
        var waterCells = chosen.SelectMany(x => x).Where(x => !x.Cell.Interior && !x.Cell.IsPersistentCell && x.Cell.Worldspace == world
            && x.Cell.Grid is { } g && floorSquares.Contains(g)).Select(x => x.Cell.Cell).ToHashSet();
        source.Costs.Mark("floorSelection", ref mark);
        for (int p = 0; p < paths.Count; p++)
        {
            cancel.ThrowIfCancellationRequested();
            foreach (var duplicate in chosen[p].GroupBy(x => x.Cell.Cell).Where(g => g.Count() > 1))
                _refusals.Add($"{read.PluginNames[p]} contains duplicate station cell {duplicate.Key}");
            foreach (var (_, row) in chosen[p])
            {
                cancel.ThrowIfCancellationRequested();
                var cellMark = source.Costs.Start();
                var cp = read.PluginCellAt(p, row); CellSections++;
                source.Costs.Mark("cellDecode", ref cellMark);
                var winners = cp.Refs.Where(r => snapshot.Chains.Version(r.FormKey, null) is { Deleted: false, FactsComplete: true } v
                    && v.Plugin == p && snapshot.Locations.TryGetValue(r.FormKey, out var loc) && loc[^1].Cell == cp.Cell).ToArray();
                if (interior is { } interiorCell && cp.Interior && cp.Cell == interiorCell) _interiorRefs.AddRange(winners);
                foreach (var r in winners) if (r.Base is { } b) basesNeeded.Add(b);
                _floor.Observe(cp with { Refs = winners, DeletedRefs = Array.Empty<DeletedRef>() }, read.PluginNames[p]);
                if (interior is { } target ? cp.Interior && cp.Cell == target
                    : !cp.Interior && cp.Worldspace == world && cp.Grid is { } g && floorSquares.Contains(g))
                {
                    foreach (var mesh in cp.Navmeshes) navs.Add(mesh.FormKey);
                    if (cp.DeletedNavmeshes is { } gone) foreach (var mesh in gone) navs.Add(mesh.FormKey);
                }
            }
        }
        source.Costs.Mark("floorPopulation", ref mark);
        // One shared top-level read per record snapshot, not per station context or pair. Replay scalar
        // OBND/RNAM facts through the same floor/list owners; no disposed record getters are retained.
        var metadata = source.Metadata(snapshot, cancel);
        if (interior is null && !metadata.Worlds.ContainsKey(world.ToString())) _refusals.Add($"station worldspace {world} is unread or deleted");
        foreach (var (name, facts) in metadata.Worlds) _worlds[name] = facts;
        foreach (var list in metadata.Lists.Where(l => l.World == world))
            _floor.ReachOf(world).Lists.Observe(list.Plugin, list.References, list.HasParent);
        foreach (var key in basesNeeded)
            if (metadata.Bases.TryGetValue(key, out var facts))
            {
                _floor.NoteBase(key, facts.Bounds);
                _models[key] = facts.Model;
                if (facts.Unread)
                {
                    _unreadModels.Add(key);
                    _refusals.Add($"station base {key} has unread or deleted metadata");
                }
            }
            // Reach filtering precedes ModelOf. Without OBND/model facts an outside-neighbourhood reference
            // could disappear there before ModelOf has any opportunity to report the missing base.
            else _refusals.Add($"station base {key} is missing from the metadata inventory");
        source.Costs.Mark("floorMetadata", ref mark);
        if (interior is not null) return; // interiors have no exterior LAND/grid/water survey
        var waterWinners = new Dictionary<FormKey, (bool Partial, string Plugin, (int X, int Y)? Grid, bool Deleted, GridCellFacts Facts)>();
        for (int p = 0; p < paths.Count; p++)
        {
            cancel.ThrowIfCancellationRequested();
            var waterRows = chosen[p].Where(x => waterCells.Contains(x.Cell.Cell)).Select(x => x.Row).ToArray();
            if (waterRows.Length == 0) continue;
            using var mod = SkyrimMod.CreateFromBinaryOverlay(paths[p], SkyrimRelease.SkyrimSE);
            foreach (var (row, cell) in read.CellRecords(mod, p, waterRows))
            {
                cancel.ThrowIfCancellationRequested();
                bool partial = SkyWright.Core.PartialForms.InEffect(cell, mod.ModKey);
                if (waterWinners.TryGetValue(cell.FormKey, out var previous)
                    && !SkyWright.Core.PartialForms.LaterCopyWins(previous.Partial, partial)) continue;
                var where = tables[p][row];
                (int X, int Y)? grid = !where.Interior && !where.IsPersistentCell && where.Worldspace == world && cell.Grid?.Point is { } point
                    ? (point.X, point.Y) : null;
                var facts = new GridCellFacts(cell.FormKey.ToString(), where.Worldspace.ToString(), new DetectorModel.WaterTuple(
                    cell.Flags.HasFlag(Mutagen.Bethesda.Skyrim.Cell.Flag.HasWater), false,
                    cell.Water.FormKeyNullable is { IsNull: false } water ? water.ToString() : null,
                    cell.WaterHeight ?? float.MaxValue, null, null, null, null));
                waterWinners[cell.FormKey] = (partial, read.PluginNames[p], grid, cell.IsDeleted, facts);
            }
        }
        foreach (var winner in waterWinners.Values)
        {
            if (winner.Grid is not { } grid || !floorSquares.Contains(grid)) continue;
            if (winner.Deleted)
            {
                _refusals.Add($"station cell {winner.Facts.Cell} is deleted in {winner.Plugin}");
                continue;
            }
            if (_cells.TryGetValue(grid, out var previous) && previous.Cell != winner.Facts.Cell)
                _refusals.Add($"different winning cells occupy station grid {grid}");
            _cells[grid] = winner.Facts;
        }
        source.Costs.Mark("floorWater", ref mark);
        // Publication of any result still requires the caller's end-of-search plugin/asset checks. Do
        // not hash the entire order again for every station square or every proposed camera.
    }

    internal StationEnvironmentReader Reader(Func<(float X, float Y), IEnumerable<NavmeshGeometry>> navsNear,
        Func<string, StationFloorModel> model, int maxFields)
    {
        if (!Complete) throw new StationSceneUnreadable(string.Join("; ", _refusals));
        if (_interior is not null) throw new StationSceneUnreadable("an interior scene has no exterior station grid");
        (Aabb Box, TriangleSoup Soup)? Geometry(PlacedRef r)
        {
            string? path = ModelOf(r);
            if (string.IsNullOrEmpty(path)) return null;
            return model(path).Geometry;
        }
        (Aabb? Extent, string Why)? Unread(PlacedRef r)
        {
            string? path = ModelOf(r);
            return !string.IsNullOrEmpty(path) && model(path) is { Complete: false } open
                ? (open.Extent, $"floor model {path}: {open.Refusal}") : null;
        }
        IEnumerable<NavmeshGeometry> Navs((float X, float Y) xy)
        {
            if (!_squares.Contains(StationLookup.GridOf(xy.X, xy.Y)))
                throw new StationSceneUnreadable("the proposed eye lies outside the station squares that were read");
            return navsNear(xy);
        }
        var unreadLand = _floor.UnreadableLandWhy.Where(kv => kv.Key.Ws == _world)
            .ToDictionary(kv => (kv.Key.X, kv.Key.Y), kv => kv.Value);
        return new(Navs, _floor.RefsOf(_world), _floor.LandOf(_world), Geometry, Enabled,
            g => _cells.TryGetValue(g, out var cell) ? cell : null,
            name => _worlds.TryGetValue(name, out var ws) ? ws : null, _world.ToString(), unreadLand,
            _floor.ReachOf(_world), maxFields, (_, _, why) => new StationSceneUnreadable(why), Unread);
    }

    internal bool Enabled(FormKey key)
    {
        var answer = _population.Resolution(key);
        if (!answer.Resolved) throw new StationSceneUnreadable($"the enable chain of floor reference {key} is unread");
        return answer.Enabled;
    }

    internal string? ModelOf(PlacedRef reference)
    {
        if (reference.Base is not { } key) return null;
        if (!_models.TryGetValue(key, out var path) || _unreadModels.Contains(key))
            throw new StationSceneUnreadable($"the base of floor reference {reference.FormKey} is unread");
        return path;
    }
}

sealed class StationSceneUnreadable(string detail) : IOException(detail);

/// <summary>Current-thread inclusive allocation diagnostics. These do not alter admission or caching.</summary>
sealed class StationAcquisitionCosts
{
    internal sealed record Cost(long Calls, double Seconds, long Allocated);
    internal Dictionary<string, Cost> Totals { get; } = new(StringComparer.Ordinal);
    internal (long Time, long Bytes) Start() => (System.Diagnostics.Stopwatch.GetTimestamp(), GC.GetAllocatedBytesForCurrentThread());
    internal void Mark(string name, ref (long Time, long Bytes) start)
    {
        var end = Start(); var prior = Totals.GetValueOrDefault(name) ?? new(0, 0, 0);
        Totals[name] = new(prior.Calls + 1, prior.Seconds + (end.Time - start.Time) / (double)System.Diagnostics.Stopwatch.Frequency,
            prior.Allocated + end.Bytes - start.Bytes); start = end;
    }
}
