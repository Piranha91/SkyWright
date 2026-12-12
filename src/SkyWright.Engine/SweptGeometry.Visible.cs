
namespace SkyWright.Engine;

// SWEPT CONTACT, VISIBLE PART (lane D, Stage D; Gate A D5 accepted as F4). SweptGeometry.Contact stops at the first sampled pose
// with any crossing, alpha included. This opt-in variant measures the visible crossing (SurfaceVisibility) at every unclear sampled
// pose: a visible crossing at any sample is a visible witness; none at any sample reads "no visible crossing at N sampled poses
// (spacing delta)", a labelled reading that is NOT never (the drawn texel region is not geometry, so the sweep's clearance test
// cannot certify between samples). The moving member's texture coordinates are its static soup's: a posed soup keeps the static
// triangle order (checked by the caller's alignment proof).
//
// STATUS: API frozen at the lane D Gate B red gate; implemented at Gate C.

/// <summary>Decision <c>visible_witness</c>, <c>no_visible_at_samples</c>, <c>never</c> (the unchanged swept never),
/// <c>cannot_tell</c> (where the swept never would rest on a solidity the samples cannot tell, with the sentence:
/// <see cref="SweptRegion.SolidUnknown"/>), <c>refused</c>. SampledPoses: how many unclear poses were measured; Spacing: the largest sample delta among them.</summary>
public sealed record SweptVisibleDecision(string Decision, string? Reason, string? AnimationId, float? Time, double? VisibleLower,
                                          int SampledPoses, double Spacing, IReadOnlyList<string> Labels);

public static partial class SweptGeometry
{
    public static SweptVisibleDecision ContactVisible(SweptRegion moving, MemberAlpha? movingAlpha, TriangleSoup partner, string[]? partnerTags,
                                                      MemberAlpha? partnerAlpha, bool partnerIsSolid, VisibilityOptions? options = null,
                                                      CancellationToken cancellationToken = default)
    {
        var none = Array.Empty<string>();
        if (moving.Status != "built") return new("refused", moving.Reason, null, null, null, 0, 0, none);
        if (partner is null || partner.TriangleCount == 0) return new("refused", "partner: empty_mesh", null, null, null, 0, 0, none);
        // the never-test reads the drawn view of both members (ShapeDrawing), as SweptGeometry.Contact does
        var (pd, partnerIsSolidDrawn) = DrawnPartner(partner, partnerTags, partnerIsSolid);
        if (pd.TriangleCount == 0) return new("never", null, null, null, null, 0, 0, none);
        partnerIsSolid = partnerIsSolidDrawn;
        var pBox = Box(pd);
        var pMesh = MeshIntersection.PrepareSurfaceMesh(pd, out var why);
        if (pMesh is null) return new("refused", "partner: " + why, null, null, null, 0, 0, none);
        // 1. the never-test per sample (SweptGeometry.Contact's): samples that are not clear are measured
        var unclear = new List<SweptSample>();
        var probes = new ComponentProbes();
        int[]? partnerProbes = null;
        foreach (var s in moving.Samples)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (sd, _) = MeshSurface.Drawn(s.Soup, s.Tags);
            if (sd.TriangleCount == 0) continue;
            var sBox = Box(sd);
            if (!Overlap(sBox, pBox, s.Delta)) continue;
            var sMesh = MeshIntersection.PrepareSurfaceMesh(sd, out _);
            if (sMesh is null || MeshIntersection.MeshesWithin(sMesh, pMesh, s.Delta)) { unclear.Add(s); continue; }
            // one probe per connected piece, both ways (SweptGeometry.Contact's containment step)
            bool contained = partnerIsSolid && sd.Vertices.Length > 0 && MayContain(pMesh, s.Soup.Vertices, probes.Of(s.Soup, s.Tags));
            if (!contained && moving.Solid && pd.Vertices.Length > 0 && sMesh is not null)
                contained = MayContain(sMesh, pd.Vertices, partnerProbes ??= PiecesOf(pd).For(pd.Vertices));
            if (contained) unclear.Add(s);
        }
        // parts swept apart that may close into a solid around the partner in a pose no sample holds (SolidUnknown): not a never
        if (unclear.Count == 0) return ApartAt(moving, pBox) is { } apart ? new("cannot_tell", apart, null, null, null, 0, moving.MaxDelta, none) : new("never", null, null, null, null, 0, 0, none);
        // 2. the visible crossing at every unclear pose whose box meets the partner's (the others cannot cross at the sample)
        var labels = new SortedSet<string>(StringComparer.Ordinal);
        int measured = 0;
        foreach (var s in unclear)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Overlap(Box(MeshSurface.Drawn(s.Soup, s.Tags).Soup), pBox, 0)) continue;
            // the moving member's texture coordinates are its static soup's: a sample with another triangle count cannot use them
            // (a sample that holds its own source's part only takes the coordinates of the triangles it holds: AlphaOf)
            var sampleAlpha = AlphaOf(s, movingAlpha);
            if (sampleAlpha?.Texcoords.Triangles is { } tc && tc.Count != s.Soup.TriangleCount)
                return new("refused", $"pose {s.AnimationId}@{s.Time}: the posed soup has {s.Soup.TriangleCount} triangles, the texture coordinates {tc.Count}",
                           s.AnimationId, s.Time, null, measured, unclear.Max(x => x.Delta), labels.ToList());
            var r =SurfaceVisibility.Measure(s.Soup, s.Tags, sampleAlpha, partner, partnerTags, partnerAlpha, options, cancellationToken: cancellationToken);
            if (r.Status != "measured" || r.VisibleCrossing is not { } vc)
                return new("refused", $"pose {s.AnimationId}@{s.Time}: {r.Reason ?? r.Status}", s.AnimationId, s.Time, null, measured, unclear.Max(x => x.Delta), labels.ToList());
            measured++;
            foreach (var l in r.Labels) labels.Add(l);
            if (r.ThresholdSensitive) labels.Add($"pose {s.AnimationId}@{s.Time}: threshold-sensitive");
            if (vc.Lower > (r.Contact?.RoundingBound ?? 0))
            {
                if (s.Label is not null) labels.Add(s.Label);   // a witness at the stored pose says so (SweptGeometry.Conditional)
                return new("visible_witness", null, s.AnimationId, s.Time, vc.Lower, measured, unclear.Max(x => x.Delta), labels.ToList());
            }
        }
        double spacing = unclear.Max(x => x.Delta);
        labels.Add($"no visible crossing at {measured} sampled pose(s) (spacing {spacing:0.###} u); not a never: the drawn texel region is not geometry");
        return new("no_visible_at_samples", null, null, null, null, measured, spacing, labels.ToList());
    }

    /// <summary>The member's texture coordinates as a sample's triangles need them (chunk B5b-5). The coordinates are listed
    /// one per triangle of the whole mesh; a sample that holds only some of the triangles (<see cref="SweptSample.Triangles"/>)
    /// takes theirs, in its own order. A whole sample, or a list that is not one row per triangle of the whole mesh, leaves
    /// them as they are (the caller's count check then refuses a list that does not fit).</summary>
    static MemberAlpha? AlphaOf(SweptSample s, MemberAlpha? alpha) =>
        alpha?.Texcoords.Triangles is { } tc && s.Triangles is { } held && tc.Count == held.Of
            ? alpha with { Texcoords = alpha.Texcoords with { Triangles = held.Numbers.Select(i => tc[i]).ToList() } }
            : alpha;
}
