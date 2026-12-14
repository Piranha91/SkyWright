using System.Numerics;


namespace SkyWright.Engine;

// ANCHOR AGAINST A MOVING PARTNER (contactprobe pair-measure gaps, lane 3b, gap b). contactprobe --anchor tested the actor's body only
// against a partner's stored pose and refused a partner whose live pose is not its stored pose. With --motion swept the body is tested
// against every sample of the partner's swept region (SweptGeometry.Build, placed): witness when a sampled pose's opaque surface meets
// the body (MeshAnchor's body reading, at that animation and time); never when every sample is clear by more than the sample's
// certified displacement bound (a point that moves at most delta cannot close a clearance larger than delta); cannot_tell otherwise.
//
// STATUS: implemented (red at 7bbbe518).

/// <summary>Decision <c>witness</c>, <c>never</c>, <c>cannot_tell</c> or <c>refused</c>. A witness names the animation and time;
/// Margin is the smallest (clearance - delta) over the samples when never, and the remaining width when cannot_tell.</summary>
public sealed record AnchorMotionResult(string Decision, string? Reason, string? AnimationId, float? Time, double? Margin, bool Converged,
                                        int Samples);

public static class AnchorMotion
{
    // anchor_body_swept_v2 (2026-12-12, review RB5-1; chunk B5b-2): where every sample is clear but the region's solidity
    // cannot be told (parts swept apart, SweptGeometry.SolidUnknown) and the body's box meets the box of all the poses, the
    // answer is cannot_tell with the region's sentence, not never: the parts may close around the body in a pose no sample
    // holds. Both anchor routes (TestSwept, and MemberMotion.Decide with MemberPredicates.Anchor).
    // v3: apply unkeyed interpolator values outside behaviour graphs.
    // v4: use measured load poses on doors and label other possible rest poses.
    // v5: exclude the one-frame file pose of running loops.
    // v6: keep door parts that either load state leaves unwritten.
    // v7: limit the door load rule to a clamped Open and Close pair.
    // v8: refuse duplicate animation names in meshes without a graph.
    public const string PolicyVersion = "anchor_body_swept_v8";

    /// <summary>The body's box when standing inside a closed shape counts as meeting it (MeshAnchor's rule: the middle of the
    /// body's axis inside a closed component, and no half-space excluded): anchor ± radius in x and y, bottom to top in z.
    /// Null when a half-space is excluded: MeshAnchor then never counts the body as inside, so no closed shape, in any
    /// pose, changes the answer.</summary>
    internal static MeshIntersection.SweptBox? InsideBox(Vector3 anchor, BodyExtent body, HalfSpace? exclude) =>
        exclude is not null ? null
        : new MeshIntersection.SweptBox((double)anchor.X - body.Radius, (double)anchor.Y - body.Radius, (double)anchor.Z + body.Bottom,
              (double)anchor.X + body.Radius, (double)anchor.Y + body.Radius, (double)anchor.Z + body.Top);

    /// <summary>Test an anchor's body against a placed swept region.</summary>
    public static AnchorMotionResult TestSwept(SweptRegion placed, Vector3 anchor, BodyExtent body, HalfSpace? exclude = null)
    {
        if (placed.Status != "built") return new("refused", placed.Reason ?? "swept region not built", null, null, null, false, 0);
        if (placed.Samples.Count == 0) return new("refused", "swept region has no sample", null, null, null, false, 0);
        // rounding allowance on the clearance comparison, scaled to the coordinates involved
        double tol = 1e-6 * (1 + Math.Abs(anchor.X) + Math.Abs(anchor.Y) + Math.Abs(anchor.Z));
        double minMargin = double.MaxValue;
        string? openWhy = null;
        foreach (var s in placed.Samples)
        {
            var r = MeshAnchor.Test(s.Soup, s.Tags, anchor, body, exclude);
            if (r.Decision == "meets")   // a witness at a pose that is not established says so (SweptGeometry.WitnessNote)
                return new("witness", SweptGeometry.WitnessNote(s, r.Reason), s.AnimationId, s.Time, null, placed.Converged, placed.Samples.Count);
            if (r.Decision == "undecided") { openWhy ??= $"{s.AnimationId}@{s.Time}: {r.Reason}"; continue; }
            // clear: the sample is clear of every opaque surface by r.BodyClearance (null = no opaque surface at all)
            double margin = (r.BodyClearance ?? double.MaxValue) - s.Delta - tol;
            if (margin <= 0) openWhy ??= $"{s.AnimationId}@{s.Time}: clearance {r.BodyClearance} not above the sample's displacement bound {s.Delta}";
            minMargin = Math.Min(minMargin, margin);
        }
        // every sample is clear by its surfaces; but parts swept apart whose solidity cannot be told may close around the body
        // in a pose no sample holds (SweptGeometry.SolidUnknown, ApartAt's box test): not a never
        if (openWhy is null && InsideBox(anchor, body, exclude) is { } box && SweptGeometry.ApartAt(placed, box) is { } apart)
            return new("cannot_tell", apart, null, null, minMargin == double.MaxValue ? null : minMargin, placed.Converged, placed.Samples.Count);
        if (openWhy is null)
            return new("never", null, null, null, minMargin == double.MaxValue ? null : minMargin, placed.Converged, placed.Samples.Count);
        return new("cannot_tell", openWhy, null, null, minMargin == double.MaxValue ? null : minMargin, placed.Converged, placed.Samples.Count);
    }
}
