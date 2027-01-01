using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

enum OcclDirectedDisposition { CompositionRejected, StationUnassessed, StationRejected, AttributionUnassessed, NotCandidate, Candidate }

/// <summary>A separate proof of this exact eye's route constraints. Unknown dependency closure is not a rejection.</summary>
sealed record OcclStationValidation(bool Complete, StationRejection Reason, Vector3 Eye, string Detail);
sealed record OcclDirectedView(string Id, StationPose Pose, OcclDirectedDisposition Disposition, string Reason, Attribution? Attribution);
sealed record OcclDirectedPair(string Policy, string? FactsRefusal, IReadOnlyList<OcclDirectedView> Views)
{
    internal int Proposed => Views.Count;
    internal int Candidates => Views.Count(v => v.Disposition == OcclDirectedDisposition.Candidate);
}

/// <summary>Finite proposals for one pair, independent of a route survey. This supplies geometric render candidates,
/// not visibility findings or exhaustive negatives. One pair is bounded before looking at held-out cases.</summary>
static class OcclDirectedViews
{
    // /2: with two or more shapes the camera looks at the nearest shape in the shadow, not at the first listed.
    // /3: hidden shapes are not subjects, and a mesh read only in part is unassessed (OcclShapes.Subjects).
    // /4: a shape named EditorMarker is not a subject (ShapeDrawing.IsEditorMarker).
    // /5: a mesh read only in part nominates views from its rigid drawn shapes; its pair stays unassessed.
    // /6: a world's persistent cell can share XCLC with the origin square. Only the grid cell supplies water.
    internal const string Policy = "occlusion-directed-observing/7";
    internal const int MaximumProposals = 24;
    static readonly float[] K = { 0.5f, 1f }, Laterals = { 0f }, Bearings = { 0f, 45f, 135f, 180f, 225f, 315f };

    /// <summary>No navmesh answer, no physical floor found and unresolved water are instruments that did not answer:
    /// the eye is unassessed, never an ordinary rejection.</summary>
    static bool InstrumentUnknown(StationRejection reason)
        => reason is StationRejection.NoNavmeshAnswer or StationRejection.FloorUnknown or StationRejection.WaterUnknown;

    /// <summary>The one sentence filed, on both routes, for an eye an instrument could not judge; the app groups
    /// unassessed views by it. No step for the modder is offered: none of the three has one.</summary>
    internal static string UnknownSentence(StationRejection reason) => reason switch
    {
        StationRejection.WaterUnknown =>
            "the water level at this viewing place could not be read, so SkyWright cannot tell whether a player would stand in water there",
        StationRejection.FloorUnknown =>
            "no floor was found under the navmesh at this viewing place, so SkyWright cannot tell where a player would stand there",
        StationRejection.NoNavmeshAnswer =>
            "the navmesh gave no answer about a walkable spot at this viewing place, so SkyWright cannot tell whether a player can stand there",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "Only an instrument that did not answer has a sentence here."),
    };

    /// <summary>Why a pair whose object has no usable shape spheres is unassessed: its mesh was read only in part
    /// (<paramref name="partial"/>), or it could not be read.</summary>
    internal static string ModelRefusal(bool partial) => partial ? OcclShapes.PartialModel : OcclusionAttribution.ModelUnread;

    internal static PrimitiveGeometry Geometry(FormKey key, OcclusionPrimitive primitive, string worldspace, string cell)
        => new(key.ToString(), primitive.Kind == OcclusionPrimitiveKind.Box ? PrimitiveKind.Box : PrimitiveKind.PortalBox,
            primitive.Bounds * primitive.Scale, primitive.Position,
            new(primitive.Rotation.X, primitive.Rotation.Y, primitive.Rotation.Z), worldspace, cell);

    /// <summary>The composer's exact finite XY inventory, before any navmesh, floor or model read.
    /// Content changes the gaze and rejection, not these positions. This pass makes no station claim.</summary>
    internal static IReadOnlySet<(int X, int Y)> RequiredSquares(PrimitiveGeometry geometry)
    {
        var squares = new HashSet<(int X, int Y)>();
        StationRule.ComposeObserving(geometry, Policy, (x, y) =>
        {
            if (!float.IsFinite(x) || !float.IsFinite(y) || Math.Abs((double)x / 4096) >= int.MaxValue - 8
                || Math.Abs((double)y / 4096) >= int.MaxValue - 8)
                throw new StationSceneUnreadable("the primitive proposes coordinates outside the supported station grid");
            squares.Add(StationLookup.GridOf(x, y));
            return new(false, false, false, 0, new(0, 0, FloorSource.None, NoFloorReason.NoSurface, false, 0),
                geometry.Cell, geometry.Worldspace, WaterResolution.NotTested);
        }, Array.Empty<ContentBound>(), kValues: K, laterals: Laterals, bearingsDeg: Bearings);
        return squares;
    }

    internal static OcclDirectedPair Compose(FormKey plane, FormKey content, string worldspace, string cell,
        OcclusionRule rule, OcclusionChains chains, Func<OcclusionVersion, IReadOnlyList<SphereBound>?> shapes,
        Func<float, float, StationEnvironment> environment, Func<StationPose, OcclStationValidation> validate,
        string baseGame, Func<OcclusionVersion, bool>? partial = null)
    {
        var p = chains.Version(plane, null);
        var c = chains.Version(content, null);
        if (p is { Deleted: false, FactsComplete: false } || c is { Deleted: false, FactsComplete: false })
            return new(Policy, OcclusionAttribution.RecordUnread, Array.Empty<OcclDirectedView>());
        if (p?.Primitive is not { } primitive || c is null)
            return new(Policy, "the requested plane or content has no geometry facts", Array.Empty<OcclDirectedView>());
        var spheres = shapes(c);
        if (spheres is not { Count: > 0 } || spheres.Any(s => !float.IsFinite(s.Center.X) || !float.IsFinite(s.Center.Y)
            || !float.IsFinite(s.Center.Z) || !float.IsFinite(s.Radius) || s.Radius < 0))
            return new(Policy, ModelRefusal(partial?.Invoke(c) == true), Array.Empty<OcclDirectedView>());
        // A mesh read only in part nominates views but cannot prove absence: the pair stays unassessed whatever they show.
        string? refusal = partial?.Invoke(c) == true ? OcclShapes.PartialModel : null;
        var geometry = Geometry(plane, primitive, worldspace, cell);
        var bounds = spheres.Select(s => new ContentBound(content.ToString(), s)).ToArray();
        var unread = new Dictionary<int, string>();
        int environmentReads = 0;
        StationEnvironment Read(float x, float y)
        {
            int index = environmentReads++;
            try { return environment(x, y); }
            catch (Exception ex) when (ex is StationSceneUnreadable or StationFloorUnreadable)
            {
                unread[index] = ex.Message;
                // The composer still accounts for this proposal. This placeholder is never a legal eye:
                // its result is replaced by the explicit unassessed input outcome below.
                return new(false, false, false, 0, new(0, 0, FloorSource.None, NoFloorReason.NoSurface, false, 0),
                    "", worldspace, WaterResolution.NotTested);
            }
        }
        var composed = StationRule.ComposeObserving(geometry, Policy, Read, bounds,
            kValues: K, laterals: Laterals, bearingsDeg: Bearings,
            gazeAt: spheres.Count == 1 ? new Vector2(spheres[0].Center.X, spheres[0].Center.Y) : null, directedTarget: true);
        if (!composed.Closes || composed.Poses.Count != composed.Composed || environmentReads != composed.Composed)
            throw new InvalidDataException("The directed station accounting does not close; inspect the station rule before continuing.");
        var rows = new List<OcclDirectedView>(composed.Composed);
        var cameras = new Dictionary<(Vector3 Eye, Vector3 LookAt, float Fov), int>();
        // The attribution owner consults the shapes of one version right before it notes that test's outcome.
        OcclusionVersion? consulted = null; bool unproven = false;
        IReadOnlyList<SphereBound>? Consult(OcclusionVersion version) { consulted = version; return shapes(version); }
        void Observe(OcclusionAttributionStep step)
        {
            if (step.Outcome == "outside" && consulted is { } version && partial!(version)) unproven = true;
            consulted = null;
        }
        // Retain every proposal, including duplicates caused by the composer's clamped standoff. Stable index order
        // is independent of outcomes, so a continuation cannot renumber work after a negative or an unreadable pose.
        foreach (var pose in composed.Poses.OrderBy(pose => pose.StationIndex))
        {
            string id = $"{Policy}/{plane}/{content}/{pose.StationIndex}";
            if (unread.TryGetValue(pose.StationIndex, out var why))
            {
                rows.Add(new(id, pose, OcclDirectedDisposition.StationUnassessed, why, null));
                continue;
            }
            if (!pose.Accepted)
            {
                rows.Add(InstrumentUnknown(pose.RejectionReason)
                    ? new(id, pose, OcclDirectedDisposition.StationUnassessed, UnknownSentence(pose.RejectionReason), null)
                    : new(id, pose, OcclDirectedDisposition.CompositionRejected, pose.RejectionReason.ToString(), null));
                continue;
            }
            // The composer's clamped standoffs can propose one camera twice. Its first row carries the answer.
            if (!cameras.TryAdd((pose.Eye, pose.LookAt, pose.FovDeg), pose.StationIndex))
            {
                rows.Add(new(id, pose, OcclDirectedDisposition.NotCandidate,
                    $"the same camera as view {cameras[(pose.Eye, pose.LookAt, pose.FovDeg)]}", null));
                continue;
            }
            OcclStationValidation station;
            try { station = validate(pose); }
            catch (Exception ex) when (ex is StationSceneUnreadable or StationFloorUnreadable)
            { station = new(false, StationRejection.None, pose.Eye, ex.Message); }
            if (!station.Complete || station.Eye != pose.Eye)
            {
                rows.Add(new(id, pose, OcclDirectedDisposition.StationUnassessed,
                    station.Complete ? "the station proof describes a different eye" : station.Detail, null));
                continue;
            }
            if (station.Reason != StationRejection.None)
            {
                rows.Add(new(id, pose, OcclDirectedDisposition.StationRejected, station.Reason.ToString(), null));
                continue;
            }
            consulted = null; unproven = false;
            var answer = OcclusionAttribution.Attribute(plane, content, pose.Eye, rule, chains, Consult, baseGame,
                partial is null ? null : Observe);
            // An "outside" from a version whose mesh was read only in part is unproven: its unread or posed shapes may be
            // inside. A verdict that rests on one cannot stand.
            if (unproven && answer.Kind != AttributionKind.CannotTell)
                answer = answer with { Kind = AttributionKind.CannotTell, Reason = OcclShapes.PartialModel };
            var disposition = answer.Kind switch
            {
                AttributionKind.Candidate => OcclDirectedDisposition.Candidate,
                AttributionKind.CannotTell => OcclDirectedDisposition.AttributionUnassessed,
                _ => OcclDirectedDisposition.NotCandidate
            };
            rows.Add(new(id, pose, disposition, answer.Reason, answer));
        }
        return new(Policy, refusal, rows.AsReadOnly());
    }

    /// <summary>The route owner's per-point validator, without Sample, paths or fill coverage. The host must prove
    /// its graph, child footprint and loaded-primitive dependencies complete; a local cut is not that proof.</summary>
    internal static OcclStationValidation ValidateStation(StationPose pose, RouteArea? area,
        StationEnvironmentReader? reader, bool dependenciesComplete)
    {
        if (!dependenciesComplete || area is null || reader is null)
            return new(false, StationRejection.None, pose.Eye, "station reachability, clearance or worldspace dependencies are incomplete");
        if (!area.DoorConnectionRequired)
            return new(false, StationRejection.None, pose.Eye, "a survey exit is not a demonstrated connection to a door triangle");
        RouteEnv Read(float x, float y, float? z)
        {
            var (env, tri) = reader.Read(x, y, z);
            return new(env, tri);
        }
        var verdict = RouteStations.Test(area, Read, pose.Eye.X, pose.Eye.Y, pose.NavZ);
        if (InstrumentUnknown(verdict.Reason)) return new(false, verdict.Reason, pose.Eye, UnknownSentence(verdict.Reason));
        if (verdict.Reason == StationRejection.Unreachable)
            return new(false, verdict.Reason, pose.Eye, "the supplied graph does not demonstrate a connection to a door triangle");
        bool sameWorldspace = verdict.Env.Worldspace == pose.Worldspace;
        return new(sameWorldspace, verdict.Reason, new(pose.Eye.X, pose.Eye.Y, verdict.EyeZ),
            sameWorldspace ? verdict.Detail : "the station proof belongs to a different worldspace");
    }
}
