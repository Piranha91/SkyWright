using System.Diagnostics;
using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

sealed record DoorArrivalOptions(BodyExtent? BodyHypothesis = null, double AllowanceSeconds = 120)
{
    internal void Validate()
    {
        if (!double.IsFinite(AllowanceSeconds) || AllowanceSeconds <= 0 || AllowanceSeconds > 3600)
            throw new ArgumentException("Arrival facts need an allowance above zero and at most 3600 seconds.");
        if (BodyHypothesis is { } body && (!float.IsFinite(body.Bottom) || !float.IsFinite(body.Top) || !float.IsFinite(body.Radius)
            || !float.IsFinite(body.Top - body.Bottom) || !float.IsFinite(2 * body.Radius)
            || body.Radius <= 0 || body.Top - body.Bottom < 2 * body.Radius))
            throw new ArgumentException("The arrival body hypothesis needs finite bottom, top and positive radius, with height at least twice the radius.");
    }
}
sealed record DoorArrivalCost(int ViewsRead, int ScenesBuilt, int SceneSections, int MetadataPluginReads,
    int NavmeshLookups, int ModelDecodes, long ModelByteReads, int PartnerPreparations, double Seconds);
sealed record DoorArrivalReport(string Schema, string GeometryPolicy, bool SearchCompleted, string StopReason,
    IReadOnlyList<DoorArrivalFact> Facts, IReadOnlyList<AssetInputSnapshot.Identity> Assets, DoorArrivalCost Cost);

/// <summary>Batch selected arrivals by destination and plugin view. Record pairing does not call
/// this reader. The global read pins bytes once; one selected view and destination payload are
/// retained at a time. All completed and unvisited requests remain explicit in the result.</summary>
static class DoorArrivalRead
{
    internal const string Schema = "door-arrival-facts/1";
    internal const string Policy = "authored-actor-solid-models-and-land/1; load-time enable state; fixed authored transforms; no runtime pose or swap layer; exterior FloorFeed reach";
    sealed record Request(DoorRow Row, string View, ViewFacts Facts, int[] Plugins)
    {
        internal Vector3 Arrival => new(Row.Arrival.X, Row.Arrival.Y, Row.Arrival.Z);
        internal string Key => Row.Door + ";" + View;
    }
    readonly record struct SceneKey(FormKey Cell, FormKey World, bool Interior, int X, int Y);

    internal static DoorArrivalReport Run(DoorInput input, DoorResult doors, AssetInputSnapshot assets,
        DoorArrivalOptions options, CancellationToken cancel = default, Func<byte[], StationFloorModel>? decoder = null)
    {
        options.Validate();
        if (!input.Prepared || doors.ReadIdentity is null)
            throw new ArgumentException("Arrival facts require the prepared record view; use --world-read on.");
        var elapsed = Stopwatch.StartNew();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(TimeSpan.FromSeconds(options.AllowanceSeconds)); cancel = deadline.Token;
        var models = decoder is null ? new StationFloorModels(assets) : new StationFloorModels(assets, 256L * 1024 * 1024, 512, decoder);
        var requests = doors.Rows.SelectMany(row => new[] {
            new Request(row, "combined", row.Win, Enumerable.Range(0, input.Paths.Count).ToArray()),
            new Request(row, "own", row.Own, row.OwnPlugins?.ToArray() ?? Array.Empty<int>()) }).ToArray();
        var facts = new Dictionary<string, DoorArrivalFact>(StringComparer.Ordinal);
        StationSceneSource? full = null, active = null;
        int views = 0, scenes = 0, sections = 0, metadata = 0, navReads = 0, preparations = 0;
        bool completed = true; string stop = "all requested arrivals visited";
        DoorArrivalFact Refused(Request r, string reason) => new(r.Row.Door.ToString(), r.View, null, null, false, false, false,
            "unmeasured", options.BodyHypothesis, Array.Empty<DoorArrivalSurface>(), Array.Empty<DoorArrivalNav>(),
            Array.Empty<DoorArrivalCollision>(), new[] { reason }, null);
        try
        {
            cancel.ThrowIfCancellationRequested();
            full = StationSceneSource.Open(input.Paths, input.CacheFolder ?? WorldReadSwitch.CacheFolder);
            if (full.Read.Identity != doors.ReadIdentity)
                throw new IOException("Door records changed before arrival geometry was read; retry with stable inputs.");
            foreach (var group in requests.GroupBy(r => string.Join(",", r.Plugins)).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                cancel.ThrowIfCancellationRequested();
                var included = group.First().Plugins;
                if (included.Length == 0) { foreach (var r in group) facts[r.Key] = Refused(r, "the door's own plugin view was not supplied"); continue; }
                if (included.Any(i => i < 0 || i >= input.Paths.Count) || included.Distinct().Count() != included.Length
                    || !included.SequenceEqual(included.Order()))
                    throw new InvalidDataException("The arrival plugin view is invalid; rebuild the door records.");
                var source = included.SequenceEqual(Enumerable.Range(0, input.Paths.Count)) ? full
                    : StationSceneSource.Open(included.Select(i => input.Paths[i]), input.CacheFolder ?? WorldReadSwitch.CacheFolder);
                active = source;
                views++;
                var locations = source.Read.AllCells.ToDictionary(c => c.Cell);
                var plans = new Dictionary<SceneKey, List<Request>>();
                var recordCells = new HashSet<FormKey>();
                foreach (var r in group)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (!float.IsFinite(r.Arrival.X) || !float.IsFinite(r.Arrival.Y) || !float.IsFinite(r.Arrival.Z))
                    { facts[r.Key] = Refused(r, "the declared arrival position is not finite"); continue; }
                    if (r.Facts.Far is not { Deleted: false, Complete: true } far)
                    { facts[r.Key] = Refused(r, "the far door is deleted, missing or unread in this view"); continue; }
                    if (!locations.TryGetValue(far.Cell, out var location)
                        || (!location.Interior && location.Worldspace is not { IsNull: false }))
                    { facts[r.Key] = Refused(r, "the destination cell or worldspace is unread in this view"); continue; }
                    var grid = location.Interior ? (X: 0, Y: 0) : StationLookup.GridOf(r.Arrival.X, r.Arrival.Y);
                    var world = location.Worldspace ?? FormKey.Null;
                    var key = new SceneKey(location.Interior ? far.Cell : FormKey.Null, world, location.Interior, grid.X, grid.Y);
                    if (!plans.TryGetValue(key, out var planned)) plans[key] = planned = new();
                    planned.Add(r);
                    if (location.Interior) recordCells.Add(far.Cell);
                    else recordCells.UnionWith(StationSceneFacts.RequiredCells(source.Read, world, new HashSet<(int, int)> { grid }));
                }
                if (plans.Count == 0) { metadata += source.MetadataPluginReads; active = null; continue; }
                // Attribution is not reimplemented here. The snapshot supplies winning geometry
                // and enable chains only; plugin names are sufficient owner labels for this view.
                var names = source.Read.PluginNames;
                var snapshot = OcclusionSnapshot.Read(source.Read, recordCells, Array.Empty<FormKey>(), names,
                    names.Select(_ => (IReadOnlyCollection<string>)Array.Empty<string>()).ToArray(), cancel);
                foreach (var (key, planned) in plans)
                {
                    cancel.ThrowIfCancellationRequested();
                    var squares = new HashSet<(int, int)> { (key.X, key.Y) };
                    var scene = key.Interior ? StationSceneFacts.Interior(source, snapshot, key.Cell, cancel)
                        : new StationSceneFacts(source, snapshot, key.World, squares, cancel);
                    var refs = key.Interior ? scene.InteriorReferences : scene.FloorReferencesAt((key.X, key.Y));
                    var domain = new DoorArrivalDomain(key.Interior, planned[0].Facts.Far!.Cell.ToString(), key.Interior ? null : key.World.ToString(),
                        key.Interior ? null : new[] { key.X, key.Y }, scene.RecordCells.Select(c => c.ToString()).Order(StringComparer.Ordinal).ToArray(), Policy);
                    var closure = new OcclusionNavClosure(source.Read, scene.NavmeshSeeds, key.Interior ? null : key.World, key.Interior ? key.Cell : null);
                    sections += scene.CellSections;
                    DoorArrivalScene shared;
                    try { shared = new(source, scene, closure, models, refs, planned.Select(r => r.Arrival).ToArray(), domain, options.BodyHypothesis, cancel); }
                    finally { navReads += closure.Lookups; }
                    scenes++;
                    try
                    {
                        foreach (var request in planned)
                        {
                            cancel.ThrowIfCancellationRequested();
                            var fact = shared.Query(request.Row.Door.ToString(), request.View, request.Arrival, cancel);
                            // Two doors may share an exterior grid but name different far-door cells.
                            facts[request.Key] = fact with { Domain = domain with { DestinationCell = request.Facts.Far!.Cell.ToString() } };
                        }
                    }
                    finally { preparations += shared.PreparedPartners; }
                }
                metadata += source.MetadataPluginReads; active = null;
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        { completed = false; stop = "arrival allowance or cancellation ended the search"; }
        if (active is not null) metadata += active.MetadataPluginReads;
        foreach (var request in requests)
            if (!facts.ContainsKey(request.Key)) facts[request.Key] = Refused(request, "this arrival was not visited before the search stopped");
        // A cancelled search may publish completed facts only after checking the same bytes.
        // Mandatory freshness cleanup is reported in elapsed time and can extend the allowance.
        full?.Read.ConfirmUnchanged(); assets.ConfirmUnchanged();
        return new(Schema, Policy, completed, stop, requests.Select(r => facts[r.Key]).ToArray(), assets.Identities.ToArray(),
            new(views, scenes, sections, metadata, navReads, models.Decodes, assets.ByteReads, preparations, elapsed.Elapsed.TotalSeconds));
    }
}
