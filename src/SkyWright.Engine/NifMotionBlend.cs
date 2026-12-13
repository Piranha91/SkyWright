using System.Numerics;
using NiflySharp.Blocks;
using NiflySharp.Structs;


namespace SkyWright.Engine;

// BLEND ENVELOPE OF A MODEL (reach rule `blend`, Part 3b). A behaviour graph blends generator outputs per bone (transitions between
// states, hkbBlenderGenerator children); the swept region holds each animation's own poses, not the blends between them. This adds
// the blends: per driven node, the poses every animation reaches (key/knot times, span ends, and uniform samples, plus the stored
// local, which a source that does not drive the node leaves) give either a 1-DOF family (BlendEnvelope.Family), whose interval is
// widened by the certified per-subinterval motion bound so motion between samples stays inside, or a chord link (angle and distance
// from the stored local, each widened the same way). Every visible shape's vertex box corners (rigid: in the shape's frame; skinned:
// per bone, the skin-transformed vertices it weights, in the bone's frame) are bounded over the chain: the product box when every
// driven node on the chain has a family, else the chord box. The image of a box's corners bounds the image of everything inside it
// (each pose is an affine map), and a skinned vertex is a convex combination of its bones' images, inside the union of their boxes.
// Constant node scales are folded into the translations and the point (product or chord box); a node whose scale changes between
// poses takes the chord bound extended by its scale range (|s - s_ref| |x_ref| added, lower links' deviation scaled by the largest
// s), composed down the chain by the triangle inequality.
//
// NO REACHABLE POINT LOST TO ROUNDING (Codex batch 3, C18; chunk S15-2a, 2026-12-12; the bounds and their rounding are
// BlendEnvelope's). A node's angle, distance and scale range are also taken in double and rounded outward, and every box is the
// union of the bound evaluated in double (which folds the constant scales itself) and the box computed as before, so none shrinks.
// POSES ONLY NEAR A FAMILY (chunk S15-2b): a family carries how far the node's poses are from it, the poses between samples
// included (the per-subinterval motion bound goes to the slack for every kind of family, besides widening the interval), and
// only a scale that is exactly one number at every sample, with no change between samples, is folded as constant in double.

public static partial class NifMotion
{
    public const string BlendProductLabel = "uncertified: blend envelope (product of per-node 1-DOF intervals over the graph's blended poses)";
    public const string BlendChordLabel = "uncertified: blend envelope (chord bound: each blended node within its poses' angle and distance of its stored local; an outer bound)";

    /// <summary>One node's envelope. The positional fields are the float figures the boxes were computed from before S15-2 (kept:
    /// the box computed as before is part of every result); <c>Angle</c>, <c>Translation</c>, <c>ScaleLo</c> and <c>ScaleHi</c> are
    /// the same bounds taken in double and rounded outward, for the bound in double (null: the float fields as given).</summary>
    internal sealed record NodeEnvelope(BlendFamily? Family, ChordLink Chord, float Scale, string? Why, float ScaleMin = float.NaN, float ScaleMax = float.NaN)
    {
        public double? Angle { get; init; }
        public double? Translation { get; init; }
        public double? ScaleLo { get; init; }
        public double? ScaleHi { get; init; }
        /// <summary>The link as the chord bound in double reads it.</summary>
        public ChordStep Step => new(Chord.QRef, Chord.TRef, Angle ?? Chord.MaxAngle, Translation ?? Chord.MaxTranslation, Scale,
                                     ScaleLo ?? (float.IsFinite(ScaleMin) ? ScaleMin : Scale), ScaleHi ?? (float.IsFinite(ScaleMax) ? ScaleMax : Scale));
        /// <summary>Whether the node's scale is exactly one number (only then may the bound in double fold it as a constant).</summary>
        public bool ScaleExact { get { var s = Step; return s.ScaleLo == Scale && s.ScaleHi == Scale; } }
    }

    /// <summary>The model-space box of every blend the graph can produce over the model's visible shapes (null box = nothing to add),
    /// the label naming the bound used, or a refusal naming the cause.</summary>
    public static (Aabb Box, string? Label, string? Refusal) BlendBox(byte[] nif, MotionModel model, Func<string, byte[]?>? read, float delta)
    {
        if (model.Status != "moving") return (Aabb.Empty, null, null);
        var rig = RigOf(nif, model, read);
        if (!rig.BlendActive) return (Aabb.Empty, null, null);
        var env = new Dictionary<string, NodeEnvelope>(StringComparer.Ordinal);
        foreach (var node in rig.Sources.Values.SelectMany(s => s.Nodes).Distinct(StringComparer.Ordinal))
        {
            if (!rig.NodeByName.TryGetValue(node, out var n)) continue;
            var e = Envelope(rig, n, node);
            if (e.Why is not null) return (Aabb.Empty, null, $"blend: node '{node}': {e.Why}");
            env[node] = e;
        }
        return ShapesBox(rig, env, delta);
    }

    // Distinct clocks need no guessed phase for clearance. Each link can take
    // any of its source values independently, including the stored pose. A box
    // over that larger set can exclude contact but cannot name a witness.
    static Aabb? ClockProductBox(MotionRig rig)
    {
        if (rig.IncompleteTracks || rig.PathNodes.Count != 0) return null;
        var sources = rig.Sources.Values.OfType<NifKeySource>().ToList();
        if (sources.Count != rig.Sources.Count) return null;
        if (sources.Any(s => !float.IsFinite(s.Animation.Start) || !float.IsFinite(s.Animation.End)
            || s.Animation.Start > s.Animation.End)) return null;
        var names = sources.SelectMany(s => s.Nodes).Concat(rig.PoseOnly.Select(p => p.Node)).ToHashSet(StringComparer.Ordinal);
        // A camera-facing node can turn even when no controller keys it.
        // Give it all rotations without assuming a camera orientation.
        var billboards = rig.Nif.Blocks.OfType<NiAVObject>().Where(n => n.GetType().Name == "NiBillboardNode").ToList();
        foreach (var b in billboards)
            if (b.Name?.String is { Length: > 0 } id) names.Add(id);
            else return null;
        // A name must identify exactly one link. The root's own transform
        // is not on the reader's chain. A keyed root has no such proof.
        if (rig.Nif.Blocks.OfType<NiAVObject>().Count(n => n.Name?.String is { } name && names.Contains(name)) != names.Count
            || rig.Nif.GetRootNodes().Any(n => names.Contains(n.Name?.String ?? ""))) return null;
        var env = new Dictionary<string, NodeEnvelope>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            if (!rig.NodeByName.TryGetValue(name, out var node)) return null;
            var st = rig.Stored(node, false);
            var e = Envelope(rig, node, name);
            if (e.Why is not null) return null;
            // Envelope already widens the sampled scale and translation by
            // each key interval's bound. Include unkeyed file values as well,
            // whichever of the two readings the game uses. Allow any rotation
            // unless fixed axes are proved for every source on this node.
            var step = e.Step;
            double lo = step.ScaleLo, hi = step.ScaleHi, distance = step.MaxTranslation;
            bool turns = billboards.Contains(node);
            void Include(NiQuatTransform own, (bool T, bool R, bool S) keyed)
            {
                var set = OwnSet(own);
                if (!keyed.T && set.T)
                    distance = Math.Max(distance, Outward.PadLength((new V3d(own.Translation) - new V3d(st.T)).Length));
                if (!keyed.S && set.S) { lo = Math.Min(lo, own.Scale); hi = Math.Max(hi, own.Scale); }
                if (!keyed.R && !NifKeySource.OwnHoldsRotation(own, st)) turns = true;
            }
            foreach (var src in sources)
                if (src.Data.TryGetValue(name, out var kd))
                {
                    turns |= !src.HoldsRotationExactly(name, st);
                    Include(src.Own[name], NifKeySource.Keyed(kd));
                }
            foreach (var pose in rig.PoseOnly)
                if (pose.Node == name) Include(pose.Own, default);
            if (!double.IsFinite(distance) || !float.IsFinite(Outward.Down(lo)) || !float.IsFinite(Outward.Up(hi))) return null;
            // Explicit scale endpoints select the scaled chord proof even for
            // a fixed scale. No common clock or common blend weight is used.
            env.Add(name, e with { Family = null, ScaleMin = Outward.Down(lo), ScaleMax = Outward.Up(hi),
                ScaleLo = lo, ScaleHi = hi, Translation = distance, Angle = turns ? Math.PI : step.MaxAngle });
        }
        var (box, _, why) = ShapesBox(rig, env, 0.5f, clockProduct: true);
        return why is null && !box.IsEmpty && MeshReach.Finite(box) ? box : null;
    }

    // Bound |k - 1| for either weight source, rounding sums outward.
    static double SkinSumError(List<(int Bone, float W)>[] weights)
    {
        double lo = 1, hi = 1;
        foreach (var vertex in weights)
        {
            if (vertex.Count == 0) continue; // ReadSkin already checks drawn vertices
            double lower = 0, upper = 0;
            foreach (var (_, w) in vertex)
            {
                lower = Math.BitDecrement(lower + w);
                upper = Math.BitIncrement(upper + w);
            }
            lo = Math.Min(lo, lower);
            hi = Math.Max(hi, upper);
        }
        return Math.BitIncrement(Math.Max(hi - 1, 1 - lo));
    }

    static (Aabb Box, string? Label, string? Refusal) ShapesBox(MotionRig rig, Dictionary<string, NodeEnvelope> env, float delta, bool clockProduct = false)
    {
        var box = Aabb.Empty; bool chordUsed = false;
        double weightError = 0;
        foreach (var rs in rig.Shapes)
        {
            if (rs.Hidden || rs.Particle || rs.Vertices.Count == 0) continue;
            if (rs.Refusal is not null) return (Aabb.Empty, null, $"blend: shape '{rs.Name}': {rs.Refusal}");
            if (clockProduct && rs.InvalidClockWeights)
                return (Aabb.Empty, null, "Skin weights are invalid or differ in total from 1 by more than 0.001, so check the mesh in game");
            if (rs.Weights is null)
            {
                var (b, chord, why) = ChainBox(rig, env, (NiAVObject)rs.Shape, Corners(rs.Vertices), delta);
                if (why is not null) return (Aabb.Empty, null, $"blend: shape '{rs.Name}': {why}");
                box = box.Union(b); chordUsed |= chord;
            }
            else
            {
                var sources = rs.WeightsAlt is null ? new[] { rs.Weights } : new[] { rs.Weights, rs.WeightsAlt };
                foreach (var w in sources)
                {
                    var skin = Aabb.Empty;
                    for (int bi = 0; bi < rs.Bones!.Count; bi++)
                    {
                        var pts = new List<Vector3>();
                        for (int v = 0; v < rs.Vertices.Count; v++)
                            if (w[v].Any(x => x.Bone == bi && x.W > 0)) pts.Add(rs.Skin![bi].Apply(rs.Vertices[v]));
                        if (pts.Count == 0) continue;
                        var (b, chord, why) = ChainBox(rig, env, rs.Bones[bi], Corners(pts), delta);
                        if (why is not null) return (Aabb.Empty, null, $"blend: shape '{rs.Name}' bone '{rs.Bones[bi].Name?.String}': {why}");
                        skin = skin.Union(b); chordUsed |= chord;
                    }
                    box = box.Union(skin);
                    if (clockProduct) weightError = Math.Max(weightError, SkinSumError(w));
                }
            }
        }
        if (weightError != 0 && !box.IsEmpty)
        {
            // For normalized p, weights summing to k and frame origin f,
            // the raw point is p + (k - 1)(p - f). R is the diagonal of
            // the whole render envelope extended to the model origin.
            // This bounds |p - f| even for a frame in a different shape.
            // A world origin outside the mesh is not bounded by its size.
            var lo = new V3d(box.Min.X, box.Min.Y, box.Min.Z);
            var hi = new V3d(box.Max.X, box.Max.Y, box.Max.Z);
            double radius = Outward.PadLength((V3d.Max(hi, default) - V3d.Min(lo, default)).Length);
            box = Outward.Box(lo, hi, Math.BitIncrement(weightError * radius));
        }
        return (box, box.IsEmpty ? null : chordUsed ? BlendChordLabel : BlendProductLabel, null);
    }

    /// <summary>The blend envelope (model space) of points given in <paramref name="leaf"/>'s frame, over every blend the graph can
    /// produce; a refusal names a node whose envelope cannot be formed.</summary>
    internal static (Aabb Box, string? Why) BlendPointBox(MotionRig rig, NiAVObject leaf, List<Vector3> points, float delta)
    {
        var env = new Dictionary<string, NodeEnvelope>(StringComparer.Ordinal);
        foreach (var node in rig.Sources.Values.SelectMany(s => s.Nodes).Distinct(StringComparer.Ordinal))
        {
            if (!rig.NodeByName.TryGetValue(node, out var n)) continue;
            var e = Envelope(rig, n, node);
            if (e.Why is not null) return (Aabb.Empty, $"blend: node '{node}': {e.Why}");
            env[node] = e;
        }
        var (b, _, why) = ChainBox(rig, env, leaf, points, delta);
        return (b, why);
    }

    static List<Vector3> Corners(IReadOnlyList<Vector3> pts)
    {
        var lo = pts.Aggregate(new Vector3(float.MaxValue), Vector3.Min); var hi = pts.Aggregate(new Vector3(float.MinValue), Vector3.Max);
        return Enumerable.Range(0, 8).Select(k => new Vector3((k & 1) == 0 ? lo.X : hi.X, (k & 2) == 0 ? lo.Y : hi.Y, (k & 4) == 0 ? lo.Z : hi.Z)).Distinct().ToList();
    }

    /// <summary>One driven node's envelope over every source that drives it (and the stored local).</summary>
    static NodeEnvelope Envelope(MotionRig rig, NiAVObject n, string node)
    {
        var st = rig.Stored(n, false);
        var poses = new List<(Quaternion R, Vector3 T)>();
        var qs = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(st.R));
        poses.Add((qs, st.T));
        float widenA = 0, widenT = 0, widenS = 0, maxAng = 0, maxTr = 0, sMin = st.S, sMax = st.S;
        // the largest angle and distance from the stored local again, in double (a float angle or distance is rounded to nearest)
        var storedQ = Qd.Unit(qs); var storedT = new V3d(st.T); double angle = 0, distance = 0;
        foreach (var s in rig.Sources.Values.Where(s => s.Nodes.Contains(node)))
        {
            float a = s.Animation.Start, b = s.Animation.End;
            var times = s.KeyTimes().Where(t => t >= a && t <= b).Append(a).Append(b);
            if (b > a) times = times.Concat(Enumerable.Range(1, 63).Select(k => a + (b - a) * k / 64f));
            var ts = times.Distinct().OrderBy(t => t).ToList();
            for (int k = 0; k < ts.Count; k++)
            {
                var l = s.Local(node, st, ts[k]);
                if (!float.IsFinite(l.S)) return new(null, new ChordLink(qs, st.T, 0, 0), 1, "a non-finite scale");
                sMin = MathF.Min(sMin, l.S); sMax = MathF.Max(sMax, l.S);
                var q = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(l.R));
                poses.Add((q, l.T));
                maxAng = MathF.Max(maxAng, HavokClip.AngleBetween(q, qs)); maxTr = MathF.Max(maxTr, Vector3.Distance(l.T, st.T));
                angle = Math.Max(angle, Qd.Angle(Qd.Unit(q), storedQ)); distance = Math.Max(distance, (new V3d(l.T) - storedT).Length);
                if (k + 1 < ts.Count)
                {
                    var bd = s.Bound(node, st, ts[k], ts[k + 1]);
                    widenA = MathF.Max(widenA, bd.A); widenT = MathF.Max(widenT, bd.T); widenS = MathF.Max(widenS, MathF.Abs(bd.S));
                }
            }
        }
        // the chord bound holds a blend only while the ball of rotations around the reference is convex, below a quarter turn: past
        // it the shortest arc between two poses can leave the ball (poses at +120 and -120 degrees blend through 180), so the cap
        // is then the whole sphere
        float cap = maxAng + widenA;
        var chord = new ChordLink(qs, st.T, cap >= MathF.PI / 2 ? MathF.PI : cap, maxTr + widenT);
        // the same figures for the bound in double (S15-2a): the cap and the distance summed in double and rounded up, the cap
        // tested against a quarter turn after that. The scale is one exact number there only when every sample holds the stored
        // scale and no source reports a change between samples (S15-2b: a scale within 1e-4 was folded as constant with no
        // residual); any other scale is its range rounded outward, and the chain then takes the chord bound with that range.
        double capUp = Outward.PadLength(Outward.PadAngle(angle) + widenA);
        bool changes = sMax - sMin > 1e-4f * MathF.Max(1, MathF.Abs(st.S)) || widenS > 1e-6f;
        bool exact = sMin == st.S && sMax == st.S && widenS == 0;
        NodeEnvelope InDouble(NodeEnvelope e) => e with
        {
            Angle = capUp >= Math.PI / 2 ? Math.PI : capUp, Translation = Outward.PadLength(Outward.PadLength(distance) + widenT),
            ScaleLo = exact ? st.S : Math.BitDecrement((double)sMin - widenS), ScaleHi = exact ? st.S : Math.BitIncrement((double)sMax + widenS),
        };
        if (changes)
            return InDouble(new(null, chord, st.S, null, sMin - widenS, sMax + widenS));   // the scale changes: chord bound with the scale range
        var fam = BlendEnvelope.Family(poses, out _);
        // how far the samples are from the family (Family measured it), and the motion between samples on top, whatever the
        // family's kind: a source's Bound says "within this angle and distance of the sample", not "on the family" (S15-2b)
        double slackA = (fam?.AngleSlack ?? 0) + widenA, slackT = (fam?.TranslationSlack ?? 0) + widenT;
        if (fam is { Kind: "rotation" }) fam = BlendEnvelope.RotationFamily(fam.Q0, fam.T0, fam.Axis, fam.Min - widenA, fam.Max + widenA);
        else if (fam is { Kind: "translation" }) fam = fam with { Min = fam.Min - widenT, Max = fam.Max + widenT };
        else if (fam is { Kind: "fixed" } && (widenA > 1e-6f || widenT > 1e-6f)) fam = null;   // motion between samples: not provably fixed
        if (fam is not null) fam = fam with { AngleSlack = Outward.PadLength(slackA), TranslationSlack = Outward.PadLength(slackT) };
        return InDouble(new(fam, chord, st.S, null));
    }

    /// <summary>Chord bound with scale: link i (root first) deviates from its reference (QRef, TRef, Scale) by angle <= MaxAngle,
    /// translation <= MaxTranslation, and its scale lies in [ScaleMin, ScaleMax] (a constant-scale link: both = Scale). From the
    /// leaf up: d_i <= tau_i + S_i d_(i+1) + |s - s_i|max |x_ref| + s_i 2 sin(theta_i / 2) |x_ref|, x_ref the reference position of
    /// the point in link i's frame before link i acts. The box is the reference world position grown by d_0: the union of the
    /// same recursion in double, rounded outward (BlendEnvelope.ChordBoxSound), and the float box (never smaller than before).</summary>
    internal static Aabb ScaledChordBox(IReadOnlyList<NodeEnvelope> chain, Vector3 point) =>
        ScaledChordBoxFloat(chain, point).Union(BlendEnvelope.ChordBoxSound(chain.Select(e => e.Step).ToList(), point));

    /// <summary>The scaled chord box as it was computed before S15-2, in float: kept so that no box shrinks. Not a sound bound on
    /// its own (a float subtraction rounds the scale's departure before it is promoted, and the reference point is a float chain).</summary>
    static Aabb ScaledChordBoxFloat(IReadOnlyList<NodeEnvelope> chain, Vector3 point)
    {
        int n = chain.Count; var x = point; double d = 0;
        for (int i = n - 1; i >= 0; i--)
        {
            var e = chain[i]; float s0 = e.Scale;
            float lo = float.IsFinite(e.ScaleMin) ? e.ScaleMin : s0, hi = float.IsFinite(e.ScaleMax) ? e.ScaleMax : s0;
            double rho = x.Length();
            double sMaxAbs = Math.Max(Math.Abs(lo), Math.Abs(hi)), sDev = Math.Max(Math.Abs(hi - s0), Math.Abs(lo - s0));
            double c = 2 * Math.Sin(Math.Min(Math.Abs(e.Chord.MaxAngle), Math.PI) / 2);
            d = e.Chord.MaxTranslation + sMaxAbs * d + sDev * rho + Math.Abs(s0) * c * rho;
            x = Vector3.Transform(x * s0, Quaternion.Normalize(e.Chord.QRef)) + e.Chord.TRef;
        }
        float g = (float)d; g = g < d ? MathF.BitIncrement(g) : g;
        return new Aabb(new Vec3(MathF.BitDecrement(x.X - g), MathF.BitDecrement(x.Y - g), MathF.BitDecrement(x.Z - g)),
                        new Vec3(MathF.BitIncrement(x.X + g), MathF.BitIncrement(x.Y + g), MathF.BitIncrement(x.Z + g)), false);
    }

    /// <summary>The box of the points (in <paramref name="leaf"/>'s frame) over every blend, through the chain from the root's child
    /// down to <paramref name="leaf"/> (the root's own transform left out, as the motion reader).</summary>
    static (Aabb Box, bool Chord, string? Why) ChainBox(MotionRig rig, Dictionary<string, NodeEnvelope> env, NiAVObject leaf, List<Vector3> points, float delta)
    {
        var chain = rig.Chain(leaf);
        var links = new List<(NodeEnvelope E, NodeXf Stored)>();
        for (int i = chain.Count - 2; i >= 0; i--)
        {
            var node = chain[i]; var st = rig.Stored(node, false);
            if (node.Name?.String is { } nm && env.TryGetValue(nm, out var e)) links.Add((e, st));
            else
            {
                var q = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(st.R));
                links.Add((new NodeEnvelope(new BlendFamily("fixed", q, st.T, Vector3.UnitZ, 0, 0), new ChordLink(q, st.T, 0, 0), st.S, null), st));
            }
        }
        if (links.Any(l => float.IsFinite(l.E.ScaleMin)))
        {
            var sbox = Aabb.Empty;
            foreach (var p in points) sbox = sbox.Union(ScaledChordBox(links.Select(l => l.E).ToList(), p));
            return (sbox, true, null);
        }
        // fold constant scales: T_i' = (product of the scales above i) T_i, point' = (product of every scale) point
        float c = 1; var fams = new List<BlendFamily?>(); var chords = new List<ChordLink>();
        foreach (var (e, _) in links)
        {
            fams.Add(e.Family is { } f ? f with { T0 = f.T0 * c, Axis = f.Kind == "translation" ? f.Axis * c : f.Axis } : null);
            // a length: the scale's size, not its sign (a negative parent scale made a negative length that shrank the box)
            chords.Add(e.Chord with { TRef = e.Chord.TRef * c, MaxTranslation = e.Chord.MaxTranslation * MathF.Abs(c) });
            c *= e.Scale;
        }
        var box = Aabb.Empty;
        bool product = fams.All(f => f is not null);
        // each point's box is the box as before S15-2 (the float fold above, the float functions) united with the bound in
        // double (S15-2a), which folds the scales itself from the links as they are. That bound is the product only when every
        // link has a family and a scale that is exactly one number; any other chain takes the chord recursion with each link's
        // scale range (S15-2b), and is labelled as the chord bound.
        var folded = product ? fams.Select(f => f!).ToList() : null;
        var families = product && links.All(l => l.E.ScaleExact) ? links.Select(l => l.E.Family!).ToList() : null;
        var scales = links.Select(l => l.E.Scale).ToList();
        var steps = links.Select(l => l.E.Step).ToList();
        foreach (var p in points)
        {
            var pp = p * c;
            box = box.Union(folded is not null ? BlendEnvelope.ProductBoxFloat(folded, pp, delta) : BlendEnvelope.ChordBoxFloat(chords, pp))
                     .Union(families is not null ? BlendEnvelope.ProductBoxSound(families, scales, p, delta) : BlendEnvelope.ChordBoxSound(steps, p));
        }
        return (box, families is null, null);
    }
}
