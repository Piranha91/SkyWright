using SkyWright.Engine;

/// <summary>overlapprobe --motion swept, after Program.SweptProxy's pose-only filter: the outer bound of a moving mesh's swept
/// region as a soup of closed boxes, one per sampled pose, each grown by that sample's certified delta. A motion the files do not
/// settle keeps the original unsupported_pose outcome. Its own file so proofprobe can link it and reach it with a fixture mesh.</summary>
static class SweptProxyMotion
{
    public static NifRenderGeometryOutcome Of(byte[] bytes, NifRenderGeometryOutcome original, Func<string, byte[]?> read, double motionDelta)
    {
        // lane M: the shared reader (a clip-only member's region is exactly SweptGeometry.Build's; the base record is not known here)
        var model = MemberMotion.Read(bytes, read, null);
        // a refused motion (a bad key, an unread graph) keeps the original outcome, and says why (review RS4-4)
        if (model.Status == "refused" && model.Reason is { } refusal) return original with { Reason = $"{original.Reason}; motion: {refusal}" };
        if (model.Status != "moving") return original;
        // review ruling (Gate C): only a region that converged in its budget is a proxy; otherwise today's refusal stands, named
        var region = MemberMotion.DiscoveryProxy(bytes, model, VolumeGeometry.Render, new MemberSweep(DeltaTarget: motionDelta), read);
        if (region.Status != "built")
            return region.Reason is { } why && why.StartsWith("motion region did not converge", StringComparison.Ordinal)
                ? original with { Reason = $"{original.Reason}; {why}" } : original;
        // lane K: a pinned body whose controllers are left out is swept over its hinge swing, not over those controllers
        string anims = model.Labels.Contains(MemberMotion.AnimatedPinnedLabel)
            ? "the hinge swing (the stored pose and every angle within the file's limits); " + MemberMotion.AnimatedPinnedLabel
            : string.Join(", ", region.Animations.Select(a => $"{a.Id} {a.Cycle}"));
        return new NifRenderGeometryOutcome(NifRenderGeometryStatus.Measured,
            $"swept proxy: {region.SampleCount} sampled poses' boxes grown by their certified delta (max {region.MaxDelta:0.###} u, {(region.Converged ? "converged" : "not converged")}) over {anims}; an outer bound for discovery only",
            region.Box, region.Soup!, original.Model, original.ContentSha256, original.CacheKey + "|swept:" + MemberMotion.PolicyVersion + ":" + motionDelta.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
}
