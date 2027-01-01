using HarnessShared;
using SkyWright.Engine;
using Mutagen.Bethesda.Plugins;

// THE PHYSICAL PREDICATE of an overlap row under this run's order (Program.cs): does the pair's actual-surface intersection
// still hold, is it gone, or can it not be measured, and why. Every emitted row carries it, and --base re-measures every row
// of an earlier emit with it. Held in its own class so --self-test runs exactly the predicate a real run computes.
sealed record OverlapCredit(OverlapIndex Index, PopulationMode Mode, EnableArms? Arms,
                            Func<FormKey, (TriangleSoup? Soup, char Source, string? Reason)> Geometry,
                            double Tolerance, long MaxTrianglePairs, double PairSeconds, PairTimer? Timer = null,
                            PairResultCache? Results = null)
{
    // An actual placement in the plugin's own namespace proves origin even if a later override moved it.
    public PlacementOrigin? Origin(FormKey key, IReadOnlyList<ConfigPlugin> plugins)
    {
        if (!Index.Touchers.TryGetValue(key, out var ids) || ids.Count == 0 ||
            Index.History.Of(key) is not { Count: > 0 } history ||
            ids[0] != history[0].Plugin || history[0].Deleted || (uint)ids[0] >= (uint)plugins.Count) return null;
        var plugin = plugins[ids[0]];
        return plugin.Name.Equals(key.ModKey.FileName.String, StringComparison.OrdinalIgnoreCase)
            ? new PlacementOrigin(key.ToString(), plugin.Name, plugin.Sha256) : null;
    }

    // Retain separate reasons even if the pair test stopped at the first missing placement.
    public OverlapEndpoint Endpoint(FormKey key, ISet<string> declarable)
    {
        OverlapEndpoint Result(string reason) => new(key.ToString(), reason);
        if (Index.WinningGeometryPose(key) is not { } pose)
            return Result(!declarable.Contains(key.ModKey.FileName.String) && !Index.Touchers.ContainsKey(key)
                ? "owner-absent" : "placement-unknown");
        if (pose.Deleted || Index.IsDeletedNow(key)) return Result("deleted");
        if (Mode != PopulationMode.Flags && !Arms!.Winner(key).Resolved) return Result("enable-unknown");
        if (Mode == PopulationMode.Flags ? pose.Disabled : !Arms!.Winner(key).Enabled) return Result("disabled");
        if (AmbiguousSwap(key)) return Result("swap-unknown");
        if (!Index.RefBase.TryGetValue(key, out var b)) return Result("base-unknown");
        var (model, source, _) = Geometry(b);
        if (Index.StartsOpen(key, source)) return Result("geometry-unavailable");
        if (source == '-' || model is not { TriangleCount: > 0 }) return Result("geometry-unavailable");
        var bounds = SpatialOverlap.SoupBounds(SpatialOverlap.TransformSoup(model, pose.Pos, pose.Rot, pose.Scale));
        return Result(pose.Scale == 0 || bounds.IsEmpty || !SpatialOverlap.IsFinite(bounds)
            ? "transform-unknown" : "present");
    }

    bool AmbiguousSwap(FormKey key) => Index.BosSwaps.TryGetValue(key, out var s)
        && (s.Random || s.PerSession || s.PropertiesRandom || s.Alternatives.Count != 1);

    /// <param name="depthBefore">for a pair that crossed before the later plugin pushed it deeper: how deep it was then. Back to within
    /// <see cref="OverlapDepth.Thin"/> of that, the plugin's part is gone.</param>
    public (PhysicalState State, string Detail) Predicate(FormKey laterKey, FormKey otherKey, float? depthBefore = null)
    {
        var sl = Index.WinningGeometryPose(laterKey); var so = Index.WinningGeometryPose(otherKey);
        if (sl is null || so is null) return (PhysicalState.Unmeasured, "a ref is not placed in this order");
        if (sl.Value.Deleted || Index.IsDeletedNow(laterKey) || so.Value.Deleted || Index.IsDeletedNow(otherKey)) return (PhysicalState.Gone, "a ref is deleted under this order");
        if (Mode != PopulationMode.Flags)
        {
            var el = Arms!.Winner(laterKey); var eo = Arms.Winner(otherKey);
            if (!el.Resolved || !eo.Resolved) return (PhysicalState.Unmeasured, "a ref's enable-parent chain is unresolved");
            if (!el.Enabled || !eo.Enabled) return (PhysicalState.Gone, "a ref is disabled at runtime under this state");
        }
        else if (sl.Value.Disabled || so.Value.Disabled) return (PhysicalState.Gone, "a ref is initially disabled under this order");
        if (AmbiguousSwap(laterKey) || AmbiguousSwap(otherKey))
            return (PhysicalState.Unmeasured, "a ref has more than one possible BOS runtime outcome");
        if (sl.Value.Space != so.Value.Space) return (PhysicalState.Gone, "the refs are no longer in the same space");
        if (!Index.RefBase.TryGetValue(laterKey, out var bl) || !Index.RefBase.TryGetValue(otherKey, out var bo)) return (PhysicalState.Unmeasured, "a ref has no base record");
        var (modelL, srcL, whyL) = Geometry(bl); var (modelO, srcO, whyO) = Geometry(bo);
        if (modelL is not { TriangleCount: > 0 } || modelO is not { TriangleCount: > 0 })
            return (PhysicalState.Unmeasured, "a ref's strict decoded render geometry is unavailable");
        if (Index.StartsOpen(laterKey, srcL) || Index.StartsOpen(otherKey, srcO))
            return (PhysicalState.Unmeasured, "a ref starts open, and its model is measured shut");
        var worldL = SpatialOverlap.TransformSoup(modelL, sl.Value.Pos, sl.Value.Rot, sl.Value.Scale);
        var worldO = SpatialOverlap.TransformSoup(modelO, so.Value.Pos, so.Value.Rot, so.Value.Scale);
        var q = SurfaceQueryOutcome.QueryPlaced(worldL, new(modelL, sl.Value.Pos, sl.Value.Rot, sl.Value.Scale),
            worldO, new(modelO, so.Value.Pos, so.Value.Rot, so.Value.Scale), Tolerance, MaxTrianglePairs, TimeSpan.FromSeconds(PairSeconds), default, Timer, null, Results);
        if (q.Intersects == true && depthBefore is { } before && OverlapDepth.Of(worldL, worldO) is { } depth && depth - before <= OverlapDepth.Thin)
            return (PhysicalState.Gone, $"back to {depth:0.#} u deep, and it was {before:0.#} u deep before the later plugin changed it");
        if (q.Intersects == true)
            return (PhysicalState.Holds, $"actual render surfaces: {q.SurfaceRelation}; containment {q.Containment}; {q.TrianglePairsTested:N0} triangle pairs [{srcL}{srcO}]");
        if (q.Intersects == false)
            return (PhysicalState.Gone, $"actual render surfaces are separated; containment {q.Containment}; {q.TrianglePairsTested:N0} triangle pairs [{srcL}{srcO}]");
        return (PhysicalState.Unmeasured, q.Reason ?? whyL ?? whyO ?? "actual render-surface query is unknown");
    }
}
