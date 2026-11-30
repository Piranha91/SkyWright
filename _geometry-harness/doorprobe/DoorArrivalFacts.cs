using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

sealed record DoorArrivalSurface(string? Reference, int[]? TerrainGrid, float Height, bool Up, float Error);
sealed record DoorArrivalLink(string Mesh, int Triangle, int? Type);
sealed record DoorArrivalNav(string Mesh, int Triangle, float Height, float ArrivalAbove, int Component, int ComponentSize,
    IReadOnlyList<DoorArrivalLink> Links);
sealed record DoorArrivalCollision(string Reference, string Model, string GeometrySource, bool Complete, string BodyRelation, AnchorResult? Reading);
sealed record DoorArrivalDomain(bool Interior, string DestinationCell, string? Worldspace, int[]? ArrivalGrid,
    IReadOnlyList<string> RecordCells, string GeometryPolicy);
sealed record DoorArrivalComponent(int Size, float[] Centroid);
sealed record DoorArrivalGraph(int Triangles, int Components, IReadOnlyList<DoorArrivalComponent> ComponentSizes,
    int IntraLinks, int CrossLinks, int ExternalLinks, int DanglingLinks, int DoorTriangles, bool LinkTablesPresent,
    int HeldLinks, int UnknownTypeLinks, int PendingRecords, NavGraph.LinkPolicy? LinkPolicy);
sealed record DoorArrivalFact(string Door, string View, string? ReadIdentity, DoorArrivalDomain? Domain,
    bool GeometryComplete, bool LocalNavComplete, bool GraphClosed, string BodyStatus, BodyExtent? BodyHypothesis,
    IReadOnlyList<DoorArrivalSurface> Surfaces, IReadOnlyList<DoorArrivalNav> NavmeshCandidates,
    IReadOnlyList<DoorArrivalCollision> Collision, IReadOnlyList<string> Unassessed, DoorArrivalGraph? Graph);

/// <summary>One selected destination scene, shared by its arrivals. All geometry/containment/graph
/// predicates stay with their existing owners. These are authored static facts, never a snapped landing.</summary>
sealed class DoorArrivalScene
{
    sealed record Partner(PlacedRef Reference, string Path, StationFloorModel Model, Aabb Bounds, Lazy<MeshAnchor.Prepared> Prepared);
    readonly FloorField _floors = new();
    readonly List<Partner> _partners = new();
    readonly List<string> _unassessed = new();
    readonly List<string> _navUnassessed = new();
    readonly NavmeshIndex _index;
    readonly Dictionary<NavGraph.TriRef, NavGraph.Node> _nodes;
    readonly IReadOnlyDictionary<NavGraph.TriRef, int> _components;
    readonly IReadOnlyDictionary<int, int> _sizes;
    readonly BodyExtent? _body;
    readonly DoorArrivalDomain _domain;
    readonly string _identity;
    readonly NavGraph.BuildReport _graph;
    readonly bool _localNavComplete, _graphClosed;
    readonly int _pendingNav;
    internal int PreparedPartners { get; private set; }
    internal int ReferenceCount { get; private set; }
    internal int NavmeshLookups { get; }

    internal DoorArrivalScene(StationSceneSource source, StationSceneFacts scene, OcclusionNavClosure closure,
        StationFloorModels models, IReadOnlyList<PlacedRef> references, IReadOnlyList<Vector3> arrivals,
        DoorArrivalDomain domain, BodyExtent? body, CancellationToken cancel)
    {
        _body = body; _domain = domain; _identity = source.Read.Identity;
        _unassessed.AddRange(scene.Refusals);
        foreach (var (grid, why) in scene.UnreadableLand) _unassessed.Add($"terrain {grid.X},{grid.Y}: {why}");
        foreach (var (grid, heights) in scene.Landscape) _floors.AddLand(grid, heights);
        while (closure.PendingRequested > 0) closure.Expand(16, cancel, preferRequested: true);
        NavmeshLookups = closure.Lookups;
        _localNavComplete = closure.Facts.Values.All(f => f.Status is OcclusionNavStatus.Known or OcclusionNavStatus.Deleted or OcclusionNavStatus.OtherWorld);
        foreach (var fact in closure.Facts.Values.Where(f => f.Status is OcclusionNavStatus.Missing or OcclusionNavStatus.Unread or OcclusionNavStatus.Duplicate))
            _navUnassessed.Add($"navmesh {fact.Key}: {fact.Detail}");
        var meshes = closure.Facts.Values.Where(f => f.Status == OcclusionNavStatus.Known).Select(f => f.Mesh!).Where(mesh =>
        {
            bool finite = mesh.Vertices.All(v => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z));
            if (!finite) _navUnassessed.Add($"navmesh {mesh.FormKey}: non-finite vertices");
            return finite;
        }).ToArray();
        if (_navUnassessed.Count > 0) _localNavComplete = false;
        _index = NavmeshIndex.Build(meshes, out int malformed);
        (_nodes, _graph) = NavGraph.Build(_index);
        _components = NavGraph.WeakComponents(_nodes); _sizes = _components.Values.GroupBy(c => c).ToDictionary(g => g.Key, g => g.Count());
        if (malformed > 0) { _localNavComplete = false; _navUnassessed.Add($"{malformed} malformed navigation triangles were not indexed"); }
        _graphClosed = _localNavComplete && closure.Pending == 0 && _graph.ExternalLinks == 0 && _graph.DanglingLinks == 0;
        _pendingNav = closure.Pending;
        foreach (var reference in references.DistinctBy(r => r.FormKey))
        {
            cancel.ThrowIfCancellationRequested(); ReferenceCount++;
            try
            {
                if (reference.Deleted || !scene.Enabled(reference.FormKey)) continue;
                string? path = scene.ModelOf(reference);
                if (string.IsNullOrEmpty(path)) continue; // known model-less record, not a failed asset lookup
                var model = models.Read(path, cancel);
                if (!model.Complete) _unassessed.Add($"reference {reference.FormKey}, model {path}: {model.Refusal}");
                if (model.Geometry is not { } geometry) continue;
                var bounds = SpatialOverlap.PlaceBounds(geometry.Box, reference.Position, reference.Rotation, reference.Scale);
                // Planar collision can support an actor even though it has no volume.
                // PlaceBounds still refuses invalid transforms; the surface and solid
                // query owners decide what finite degenerate geometry establishes.
                if (bounds.Bounds is not { } world)
                { _unassessed.Add($"reference {reference.FormKey}: {bounds.Reason}"); continue; }
                // Retain only placements that can affect a requested vertical support column or
                // body footprint. Decoded model residency is bounded separately by the shared cache.
                if (!arrivals.Any(a => InXY(world, a, body?.Radius ?? 0))) continue;
                _floors.Add(reference.FormKey, world, () => FloorFeed.Columns(geometry.Soup, reference.Position, reference.Rotation, reference.Scale));
                _partners.Add(new(reference, path, model, world, new Lazy<MeshAnchor.Prepared>(() =>
                {
                    cancel.ThrowIfCancellationRequested(); PreparedPartners++;
                    return MeshAnchor.PreparePlaced(geometry.Soup, null, reference.Position, reference.Rotation, reference.Scale, cancel);
                })));
            }
            catch (StationSceneUnreadable ex) { _unassessed.Add(ex.Message); }
        }
    }

    static bool InXY(Aabb box, Vector3 at, float radius) => at.X + radius >= box.Min.X && at.X - radius <= box.Max.X
        && at.Y + radius >= box.Min.Y && at.Y - radius <= box.Max.Y;

    internal DoorArrivalFact Query(string door, string view, Vector3 arrival, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var surfaces = _floors.SurfacesAt(arrival.X, arrival.Y).Select(s => new DoorArrivalSurface(s.Reference?.ToString(),
            s.TerrainGrid is { } grid ? new[] { grid.X, grid.Y } : null, s.Z, s.Up, s.Error)).ToArray();
        var navs = NavGraph.TrianglesAt(_index, _nodes, arrival.X, arrival.Y).Select(hit =>
        {
            var node = _nodes[hit.Tri]; int component = _components[hit.Tri];
            return new DoorArrivalNav(hit.Tri.Mesh.ToString(), hit.Tri.Index, hit.Z, arrival.Z - hit.Z, component, _sizes[component],
                node.Links.Select(l => new DoorArrivalLink(l.To.Mesh.ToString(), l.To.Index,
                    node.LinkTypes.TryGetValue(l.To, out int type) ? type : null)).ToArray());
        }).OrderBy(n => n.Height).ThenBy(n => n.Mesh, StringComparer.Ordinal).ThenBy(n => n.Triangle).ToArray();
        var collision = new List<DoorArrivalCollision>();
        foreach (var partner in _partners)
        {
            cancel.ThrowIfCancellationRequested();
            if (!InXY(partner.Bounds, arrival, _body?.Radius ?? 0)) continue;
            AnchorResult? reading = null;
            if (_body is { } body && arrival.Z + body.Top >= partner.Bounds.Min.Z && arrival.Z + body.Bottom <= partner.Bounds.Max.Z)
                reading = partner.Prepared.Value.Test(arrival, body);
            collision.Add(new(partner.Reference.FormKey.ToString(), partner.Path, partner.Model.Source, partner.Model.Complete,
                _body is null ? "not requested" : reading is null ? "outside the body bounds" : "measured", reading));
        }
        bool complete = _unassessed.Count == 0;
        string bodyStatus = _body is null ? "unmeasured: no body hypothesis supplied" : !complete ? "unmeasured: incomplete scene inputs"
            : collision.Any(c => c.Reading?.Decision == "meets") ? "meets authored geometry"
            : collision.Any(c => c.Reading?.Decision == "undecided") ? "undecided" : "clear of the authored geometry searched";
        return new(door, view, _identity, _domain, complete, _localNavComplete, _graphClosed, bodyStatus, _body,
            surfaces, navs, collision, _unassessed.Concat(_navUnassessed).ToArray(),
            new(_graph.Triangles, _graph.Components, _graph.ComponentSizes.Select(c => new DoorArrivalComponent(c.Size,
                new[] { c.Where.X, c.Where.Y, c.Where.Z })).ToArray(), _graph.IntraLinks, _graph.CrossLinks, _graph.ExternalLinks,
                _graph.DanglingLinks, _graph.DoorTriangles, _graph.LinkTablesPresent, _graph.HeldLinks, _graph.UnknownTypeLinks, _pendingNav, _graph.Policy));
    }
}
