using System.Collections.Frozen;
using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

sealed record OcclDirectedStationPlan(string SourceIdentity, FormKey Plane, FormKey Worldspace, string Cell,
    RouteWorld AreaInputs, IReadOnlySet<(int X, int Y)> Squares, Lazy<IReadOnlySet<FormKey>> Cells)
{
    // The full-world snapshot already closes these records. Only a caller planning a narrower
    // snapshot needs to enumerate file sections; bounds scheduling needs station squares alone.
    internal IReadOnlySet<FormKey> RecordCells => Cells.Value;
}

/// <summary>Connects the prepared input owners to exact directed station proof. No route survey runs here.
/// Child-worldspace policy is an explicit input, as in RouteStationMode, not inferred from WRLD inheritance.
/// The caller owns that policy's identity, asset reading and the final plugin/asset freshness check.</summary>
sealed class OcclDirectedStationContext
{
    readonly RouteWorld _world;
    RouteArea _area;
    internal OcclDirectedStationPlan Plan { get; }
    internal StationSceneFacts Floors { get; }
    internal OcclNavScope Navmeshes { get; }
    internal IReadOnlyList<OcclNavScope> ChildScopes { get; }
    internal StationEnvironmentReader Reader { get; }
    internal int GraphExpansionReads { get; private set; }

    /// <summary>Plan the record dependency scope before floor metadata or geometry is read. A later,
    /// expanded record snapshot may reuse the plan only under the same prepared-read identity.</summary>
    internal static OcclDirectedStationPlan PlanFor(WorldRead read, OcclusionSnapshot snapshot, FormKey plane)
    {
        if (snapshot.WorldReadIdentity != read.Identity) throw new ArgumentException("Station planning belongs to another prepared read.");
        var versions = snapshot.Chains.Of(plane);
        if (versions is not { Count: > 0 } || versions.Any(v => !v.FactsComplete))
            throw new StationSceneUnreadable("the plane's version facts are incomplete");
        var win = versions[^1];
        if (win.Deleted || win.Primitive is not { } primitive || !snapshot.Locations.TryGetValue(plane, out var locations)
            || locations.Count == 0 || locations[^1] is not { Interior: false } location || location.Worldspace.IsNull)
            throw new StationSceneUnreadable("the requested plane has no winning exterior primitive");
        var world = new RouteWorld
        {
            Worldspace = location.Worldspace, WorldspaceEditorId = location.Worldspace.ToString(),
            ArmPlugins = Array.AsReadOnly(read.PluginNames.ToArray()), CityPlugin = read.PluginNames[win.Plugin],
            CityPlaced = new[] { new RoutePlaced(plane, win.Base, false, versions.Select(v => new RoutePlacedVersion(
                read.PluginNames[v.Plugin], v.Deleted ? null : new Vector3(v.Position.X, v.Position.Y, v.Position.Z),
                (v.Deleted ? RouteStations.FlagDeleted : 0) | (v.InitiallyDisabled ? RouteStations.FlagInitiallyDisabled : 0))).ToArray()) },
            CityNavmeshes = Array.Empty<FormKey>(), Navmeshes = Array.Empty<RouteNavmesh>()
        };
        var geometry = OcclDirectedViews.Geometry(plane, primitive, location.Worldspace.ToString(), location.Cell.ToString());
        var squares = OcclDirectedViews.RequiredSquares(geometry).ToHashSet();
        squares.UnionWith(RouteStations.Classify(world, requireDoorConnection: true).LoadedSquares);
        return new(read.Identity, plane, location.Worldspace, location.Cell.ToString(), world, squares.ToFrozenSet(),
            new(() => StationSceneFacts.RequiredCells(read, location.Worldspace, squares).ToFrozenSet()));
    }

    internal OcclDirectedStationContext(StationSceneSource source, OcclusionSnapshot snapshot,
        OcclDirectedStationPlan plan, IReadOnlyCollection<FormKey> childWorldspaces,
        Func<string, StationFloorModel> model, int maxFields, CancellationToken cancel = default)
    {
        if (plan.SourceIdentity != source.Read.Identity || snapshot.WorldReadIdentity != plan.SourceIdentity)
            throw new ArgumentException("The directed station plan and inputs belong to different prepared reads.");
        if (maxFields <= 0) throw new ArgumentOutOfRangeException(nameof(maxFields));
        if (childWorldspaces.Any(k => k.IsNull || k == plan.Worldspace) || childWorldspaces.Distinct().Count() != childWorldspaces.Count)
            throw new ArgumentException("Child footprint worlds must be distinct and different from the station world.");
        cancel.ThrowIfCancellationRequested();
        var mark = source.Costs.Start();
        Plan = plan;
        Floors = new(source, snapshot, plan.Worldspace, plan.Squares, cancel);
        if (!Floors.Complete) throw new StationSceneUnreadable(string.Join("; ", Floors.Refusals));
        source.Costs.Mark("contextFloors", ref mark);
        var metadata = source.Metadata(snapshot, cancel);
        OcclNavScope ReadLocal(FormKey world)
        {
            if (!metadata.Worlds.ContainsKey(world.ToString()))
                throw new StationSceneUnreadable($"footprint worldspace {world} is unread or deleted");
            var scope = System.Environment.GetEnvironmentVariable("WB_OCCL_NAV_DIRECTORY") == "0"
                ? new OcclNavScope(source.Read, world, plan.Squares)
                : new OcclNavScope(source.Navigation, world, plan.Squares);
            while (scope.PendingSections > 0) scope.ReadSections(1, cancel);
            while (scope.Closure.PendingRequested > 0) scope.ResolveLocal(16, cancel);
            if (scope.LocalRefusal is { } why) throw new StationSceneUnreadable(why);
            return scope;
        }
        Navmeshes = ReadLocal(plan.Worldspace);
        ChildScopes = Array.AsReadOnly(childWorldspaces.OrderBy(k => k.ToString(), StringComparer.Ordinal).Select(ReadLocal).ToArray());
        source.Costs.Mark("contextNav", ref mark);
        var primitives = new List<PrimitiveGeometry>();
        foreach (var key in snapshot.Inventory)
        {
            cancel.ThrowIfCancellationRequested();
            if (snapshot.Chains.Version(key, null) is not { Deleted: false, FactsComplete: true, Primitive: { } p }) continue;
            if (!snapshot.Locations.TryGetValue(key, out var history) || history[^1] is not { Interior: false } at
                || at.Worldspace != plan.Worldspace) continue;
            primitives.Add(OcclDirectedViews.Geometry(key, p, at.Worldspace.ToString(), at.Cell.ToString()));
        }
        // Preserve RouteStationMode's winning undeleted primitive population and RouteStations' loaded-origin
        // criterion. The planned record scope includes every loaded square and its displaced/persistent facts.
        _world = plan.AreaInputs with { Primitives = primitives.AsReadOnly(),
            ChildFootprint = ChildScopes.SelectMany(s => s.KnownMeshes()).Select(n => n.Mesh).ToArray() };
        source.Costs.Mark("contextPrimitives", ref mark);
        _area = Classify();
        source.Costs.Mark("contextClassify", ref mark);
        Reader = Floors.Reader(xy => _area.MeshesNear(xy.X, xy.Y, 1), model, maxFields);
        source.Costs.Mark("contextReader", ref mark);
    }

    RouteArea Classify() => RouteStations.Classify(_world with { Navmeshes = Navmeshes.KnownMeshes() },
        requireDoorConnection: true, localNavmeshes: Navmeshes.KnownLocalKeys());

    /// <summary>The references the game has loaded around a player in this grid square (the floor reader's own rule:
    /// the 3x3 cells, and edge or listed large objects that reach into them).</summary>
    internal IReadOnlySet<FormKey> LoadedAt((int X, int Y) grid)
        => Floors.FloorReferencesAt(grid).Select(r => r.FormKey).ToHashSet();

    internal StationEnvironment Environment(float x, float y, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        return Reader.Read(x, y).Env;
    }

    internal OcclStationValidation Validate(StationPose pose, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        return OcclDirectedViews.ValidateStation(pose, _area, Reader, dependenciesComplete: true);
    }

    /// <summary>The search driver chooses bounded batches and a total allowance. A failed/uncompleted connection
    /// remains unassessed; already-built floor fields are reused because local covering geometry was closed first.</summary>
    internal int ExpandGraph(int maximum, CancellationToken cancel = default)
    {
        int read = Navmeshes.Closure.Expand(maximum, cancel);
        GraphExpansionReads += read;
        if (read > 0) { cancel.ThrowIfCancellationRequested(); _area = Classify(); }
        return read;
    }
}
