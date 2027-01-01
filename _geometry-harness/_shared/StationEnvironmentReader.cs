using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

namespace HarnessShared;

/// <summary>What the load order answers at one station XY: the navmesh (<see cref="NavCover.At"/>
/// over the navmeshes <c>navsNear</c> hands it for that XY), the station's own cell and water
/// (<see cref="StationLookup.At"/>, through the one resolver), and the physical floor
/// (<see cref="StationGround"/> over <see cref="FloorFeed"/>). The face-on and observing modes
/// hand it the target cell's navmeshes; the route mode hands it every winning navmesh of the
/// worldspace near the XY. The counters are the run's summary lines.</summary>
internal sealed class StationEnvironmentReader
{
    readonly Func<(float X, float Y), IEnumerable<NavmeshGeometry>> _navsNear;
    readonly Dictionary<(int, int), Dictionary<FormKey, PlacedRef>> _refs;
    readonly Dictionary<(int, int), float[,]> _land;
    readonly FloorFeed.GeometryOf _geometry;
    readonly Func<FormKey, bool> _enabled;
    readonly Func<(int X, int Y), GridCellFacts?> _cellAt;
    readonly Func<string, WorldFacts?> _worldAt;
    readonly string _worldspace;
    public readonly Dictionary<(int, int), FloorField> Fields = new();
    public int MultiCovered, OffGrid, Buried;
    readonly int? _maxFields;
    readonly Func<int, int, string, Exception>? _floorRefusal;
    readonly Queue<(int, int)> _fieldOrder = new();
    public int FieldsBuilt { get; private set; }
    public int FieldsEvicted { get; private set; }

    public StationEnvironmentReader(Func<(float X, float Y), IEnumerable<NavmeshGeometry>> navsNear,
                             Dictionary<(int, int), Dictionary<FormKey, PlacedRef>> refsByGrid,
                             Dictionary<(int, int), float[,]> landByGrid, FloorFeed.GeometryOf geometry,
                             Func<FormKey, bool> enabled, Func<(int X, int Y), GridCellFacts?> cellAt,
                             Func<string, WorldFacts?> worldAt, string worldspace,
                             IReadOnlyDictionary<(int, int), string>? unreadableLand = null,
                             FloorFeed.FloorReach? reach = null, int? maxFields = null,
                             Func<int, int, string, Exception>? floorRefusal = null,
                             Func<PlacedRef, (Aabb? Extent, string Why)?>? unreadFloor = null)
    {
        if (maxFields is <= 0) throw new ArgumentOutOfRangeException(nameof(maxFields), "The station floor cache must retain at least one field.");
        _navsNear = navsNear; _refs = refsByGrid; _land = landByGrid; _geometry = geometry;
        _enabled = enabled; _cellAt = cellAt; _worldAt = worldAt; _worldspace = worldspace;
        _unreadableLand = unreadableLand; _reach = reach;
        _maxFields = maxFields;
        _floorRefusal = floorRefusal; _unreadFloor = unreadFloor;
    }
    readonly IReadOnlyDictionary<(int, int), string>? _unreadableLand;
    readonly FloorFeed.FloorReach? _reach;
    // A floor model that was not fully read: left out of the field, and refused only where it stands. Kept per field, so
    // an answer never depends on which other squares were read before.
    readonly Func<PlacedRef, (Aabb? Extent, string Why)?>? _unreadFloor;
    readonly Dictionary<(int, int), List<(Aabb? Box, string Why)>> _unread = new();

    /// <summary>The floor field per grid square: FloorFeed reads the 3x3 neighbourhood because neighbouring
    /// meshes can reach under it. A bounded reader evicts the oldest resident field before building another.
    /// Create a new reader when any input dependency changes; this is a per-snapshot cache, not a global one.</summary>
    public FloorField FieldFor((int X, int Y) g)
    {
        if (Fields.TryGetValue(g, out var f)) return f;
        if (_unreadableLand is { Count: > 0 })
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                    if (_unreadableLand.TryGetValue((g.X + dx, g.Y + dy), out var why))
                        throw _floorRefusal?.Invoke(g.X + dx, g.Y + dy, why) ?? new StationFloorUnreadable(g.X + dx, g.Y + dy, why);
        var (refs, land) = FloorFeed.Neighbourhood(g, _refs, _land);
        _reach?.Admit(g, refs);   // the reach beyond the 3x3 (FloorFeed.FloorReach)
        if (_maxFields is { } limit)
            while (Fields.Count >= limit && _fieldOrder.TryDequeue(out var oldest))
                if (Fields.Remove(oldest)) { FieldsEvicted++; _unread.Remove(oldest); }
        var unread = new List<(Aabb? Box, string Why)>();
        f = FloorFeed.Build(refs, _unreadFloor is null ? _geometry : r =>
        {
            if (_unreadFloor(r) is not { } open) return _geometry(r);
            unread.Add((open.Extent is { } box ? SpatialOverlap.ToWorld(box, r.Position, r.Rotation, r.Scale) : null, open.Why));
            return null;
        }, land, enabled: _enabled);
        if (unread.Count > 0) _unread[g] = unread;
        FieldsBuilt++;
        Fields[g] = f;
        if (_maxFields is not null) _fieldOrder.Enqueue(g);
        return f;
    }

    /// <summary>The environment at one XY, read on the highest drawn cover, or with <paramref name="storeyZ"/> on the
    /// drawn cover nearest that height (a candidate that knows the storey it stands on).</summary>
    public (StationEnvironment Env, NavGraph.TriRef? Tri) Read(float x, float y, float? storeyZ = null)
    {
        var (answered, covered, drawn, navZ, covers, tri) = NavCover.At(_navsNear((x, y)), x, y, storeyZ);
        if (covers > 1) MultiCovered++;
        var place = StationLookup.At(x, y, _cellAt, _worldAt, _worldspace);
        if (!_refs.ContainsKey(place.Grid) && !_land.ContainsKey(place.Grid))
            OffGrid++;
        // No floor is READ where there is no navmesh height to read it against: the floor rule
        // is a band around a height, and asking it about NaN answers nothing. The station is
        // already refused for the navmesh, and the precedence counts it there.
        if (!(answered && covered && drawn))
            return (new StationEnvironment(answered, covered, drawn, navZ,
                new FloorReading(navZ, 0f, FloorSource.None, NoFloorReason.NoSurface, false, 0),
                place.Cell, place.Worldspace, place.Water), tri);
        // WHERE the read is anchored is StationGround's; the landscape height is read with the
        // same function the field reads it with, from the same filed heightmaps.
        float? terrainZ = null;
        if (_land.TryGetValue(place.Grid, out var heights))
            terrainZ = NavmeshFloor.LandHeightAt(heights, place.Grid.X, place.Grid.Y, x, y, out _);
        var field = FieldFor(place.Grid);
        if (_unread.TryGetValue(place.Grid, out var unread))
            foreach (var (box, why) in unread)
                if (box is not { } b || x >= b.Min.X && x <= b.Max.X && y >= b.Min.Y && y <= b.Max.Y)
                    throw _floorRefusal?.Invoke(place.Grid.X, place.Grid.Y, why) ?? new StationFloorUnreadable(place.Grid.X, place.Grid.Y, why);
        var ground = StationGround.Read(z => field.Read(x, y, z), navZ, terrainZ);
        if (ground.TerrainIsAnotherStorey) Buried++;
        return (new StationEnvironment(answered, covered, drawn, navZ, ground.Floor,
                                       place.Cell, place.Worldspace, place.Water,
                                       ground.Anchor, ground.NavmeshBurial,
                                       ground.TerrainIsAnotherStorey), tri);
    }
}

/// <summary>Shared refusal facts; a host may adapt the exception to its existing error boundary.</summary>
internal sealed class StationFloorUnreadable : IOException
{
    internal static string Describe(int gx, int gy, string why)
        => $"the station floor needs the LAND of grid square {gx},{gy}, which gives no heights ({why}). Refusing: an "
           + "earlier plugin's heights, or none, would be read in its place.";
    internal StationFloorUnreadable(int gx, int gy, string why) : base(Describe(gx, gy, why)) { }
}
