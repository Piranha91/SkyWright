using System.Numerics;
using System.Runtime.CompilerServices;
using NiflySharp;
using NiflySharp.Blocks;
using NiflySharp.Enums;
using NiflySharp.Structs;


namespace SkyWright.Engine;

// WHAT MOVES A MESH, AND WHERE IT GOES (animated-object swept volume). Reads a NIF's motion sources — tier 1: its own
// NiControllerSequences and active direct transform controllers; tier 2: the behaviour graph it names (HavokBehaviour) —
// and poses its visible render shapes or its solid collision at a named animation and time: rigid shapes through the
// node chain (root left out, rows act on a row vector, as NifGeometry), skinned shapes by linear-blend skinning
// (decision record D4). What cannot be derived from the files refuses with its reason (D2, D9); nothing is estimated
// from bounds or a stored pose.
//
// STATUS: API frozen at the Gate B red gate; implemented.

/// <summary>One animation the files can play. Id: <c>seq:&lt;name&gt;</c> (NIF sequence), <c>ctl:&lt;node&gt;</c> (direct
/// controller; <c>ctl:&lt;node&gt;+&lt;node&gt;</c> for direct controllers that overlap and share one clock, which are one
/// animation; a plus or a backslash inside a node's name has a backslash before it, <c>NifMotion.DirectId</c>; Name is the
/// plain join, for people), <c>clip:&lt;generator&gt;</c> (behaviour clip), <c>gseq:&lt;generator&gt;</c> (behaviour-selected NIF
/// sequence). Source: <c>nif-sequence</c>, <c>nif-controller</c>, <c>behaviour-clip</c>, <c>behaviour-sequence</c>. Start
/// and End are the span the animation covers in its own time; Trigger states what the files settle about playing it.</summary>
public sealed record MotionAnimation(string Id, string Source, string Name, string Cycle, float Start, float End,
                                     string? ClipPath, string Trigger)
{
    // Separate the samples that write this part from the question of
    // whether its raw file pose can ever be shown on its own.
    internal bool ExcludesStored { get; init; }
    internal IReadOnlySet<string>? StoredNodes { get; init; }
}

/// <summary>A named pose: the animation and time it is taken at, whether it is the rest pose, and its label.</summary>
public sealed record MotionPose(string Name, string AnimationId, float Time, bool Rest, string Label);

/// <summary>Per visible render shape (NifGeometry/GetShapes order): <c>static</c>, <c>rigid</c> (a driven node on its
/// chain), <c>skinned</c>; Refusal names why the shape cannot be posed.</summary>
public sealed record MotionShape(int ShapeIndex, string Name, string Mover, IReadOnlyList<string> DrivenBy, string? Refusal);

/// <summary>Skinning checks per skinned shape: the spread of the per-bone (bone ∘ skin) composites at the stored node
/// transforms (one rigid bind when small), the bind-vs-stored distance, the two weight sources' disagreement, and which
/// source is authoritative (<c>partition</c>, <c>skin-data</c>, or <c>refused</c>).</summary>
public sealed record MotionSkin(int ShapeIndex, double CompositeSpread, double BindVsStored, double? WeightSourceDifference,
                                string Authority, string? Reason);

/// <summary>Context from the placing record that the NIF cannot give: the base record type (DOOR, CONT, ACTI, MSTT…)
/// and the reference's open-by-default flag.</summary>
public sealed record MotionPlacement(string BaseRecordType, bool IsOpenByDefault);

/// <summary>Status <c>static</c> (nothing visible moves), <c>moving</c>, or <c>refused</c> (Reason names the cause).</summary>
public sealed record MotionModel(string Status, string? Reason, string Tier,
                                 IReadOnlyList<MotionAnimation> Animations, IReadOnlyList<MotionPose> Poses,
                                 IReadOnlyList<MotionShape> Shapes, IReadOnlyList<MotionSkin> Skins, HavokGraph? Graph,
                                 [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Labels = null)
{
    // A refused sampler can still exclude distant render partners. This box
    // never makes the underlying single-source poses available as witnesses.
    internal Aabb? ClockBox { get; init; }
    /// <summary>For skin weights this covers normalization and raw sums about any point in the
    /// model-space render envelope or the model origin. The allowance is the largest sum error
    /// times the diagonal including the model origin. A remote world origin is outside this guarantee.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasRenderClockBound => ClockBox.HasValue;
}

/// <summary>How the reach rules read a mesh's motion (null = the default reading, unchanged). <c>IgnorePhysics</c>: a
/// constraint in the file does not refuse (the physics rule bounds the bodies itself). <c>IgnoreAnimation</c>: no NIF
/// sequence, controller or behaviour graph is read (a placed book is read closed, at its stored pose). <c>SwitchUnion</c>:
/// a switch node's children are all read (their union holds whichever is active). <c>WindAsStatic</c>: a Tree_Anim shape is
/// read as file geometry (the caller labels it). <c>Graph</c>: the behaviour-graph options. <c>SkinUnion</c>: a skin whose two
/// weight sources (NiSkinData, the skin partition) disagree only on vertices no triangle draws is read; one whose sources
/// disagree on drawn vertices is posed under both sources (the caller labels it); a drawn vertex with no weight under one
/// source still refuses.</summary>
public sealed record MotionReadOptions(bool IgnorePhysics = false, bool IgnoreAnimation = false, bool SwitchUnion = false,
                                       bool WindAsStatic = false, GraphOptions? Graph = null, bool SkinUnion = false, ClipChoice? OnlyClip = null,
                                       bool PathHull = false);

/// <summary>A confirmed clip (Data-relative path) to read alone from the model's behaviour graph, swept over its whole span or the
/// given window [t0, t1]: the graph's other clips and its transitions are not read (they were not what the in-game look confirmed).</summary>
public sealed record ClipChoice(string ClipPath, float[]? Window = null);

/// <summary>A posed model-space soup (visible render, per-triangle material tags; or solid collision), or a refusal. Status
/// <c>posed</c>, <c>refused</c>, or <c>nothing</c> when the pose was asked for one source's own part (SweptGeometry.OwnParts)
/// and every triangle of the mesh is another source's: there is no sample to take, and nothing is refused. Triangles, when
/// set, says the soup holds only some of the mesh's triangles (the vertices are always the whole pose's, so vertex numbers
/// are the same in every pose).</summary>
public sealed record MotionPoseSoup(string Status, string? Reason, TriangleSoup? Soup, string[]? Tags, string AnimationId, float Time)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public HeldTriangles? Triangles { get; init; }
}

/// <summary>The triangles a posed soup holds when it holds only some of the mesh's: the number of each one in the whole
/// pose's list, in the soup's own order, and how many triangles the whole pose has.</summary>
public sealed record HeldTriangles(int[] Numbers, int Of);

/// <summary>A node's local transform: rows act on a row vector (NifGeometry's sense).</summary>
internal readonly record struct NodeXf(Matrix4x4 R, float S, Vector3 T)
{
    public static readonly NodeXf Identity = new(Matrix4x4.Identity, 1, Vector3.Zero);
    public Vector3 Apply(Vector3 p) => Vector3.Transform(p * S, R) + T;
    /// <summary>this ∘ child: apply child first, then this.</summary>
    public NodeXf Compose(NodeXf child) => new(child.R * R, S * child.S, Vector3.Transform(child.T * S, R) + T);
}

/// <summary>One animation's evaluator: the local transform of each node it drives at a time, and a certified bound on each
/// driven node's motion over an interval.</summary>
/// <summary>A source read only inside [t0, t1] (a confirmed clip's window): the same transforms, key times clipped to the window.</summary>
internal sealed class WindowSource(MotionSource inner, float t0, float t1) : MotionSource
{
    public override IReadOnlyCollection<string> Nodes => inner.Nodes;
    public override NodeXf Local(string node, NodeXf stored, float t) => inner.Local(node, stored, t);
    public override (float T, float A, float S) Bound(string node, NodeXf stored, float a, float b) => inner.Bound(node, stored, a, b);
    public override IEnumerable<float> KeyTimes() => inner.KeyTimes().Where(t => t >= t0 && t <= t1);
    public override bool HoldsExactly(string node, NodeXf stored) => inner.HoldsExactly(node, stored);
    public override bool HoldsRotationExactly(string node, NodeXf stored) => inner.HoldsRotationExactly(node, stored);
}

internal abstract class MotionSource
{
    public required MotionAnimation Animation { get; init; }
    public abstract IReadOnlyCollection<string> Nodes { get; }
    public abstract NodeXf Local(string node, NodeXf stored, float t);
    /// <summary>(translation change, rotation angle in radians, scale change) bound over [t0, t1] relative to t0.</summary>
    public abstract (float T, float A, float S) Bound(string node, NodeXf stored, float t0, float t1);
    /// <summary>Times a sampler must include (keys / knots) inside the animation's span.</summary>
    public abstract IEnumerable<float> KeyTimes();
    /// <summary>Whether the source's own data proves it keeps <paramref name="node"/> at exactly <paramref name="stored"/> (the same
    /// translation, scale and rotation matrix, number for number) at every time. Not a tolerance and not a sampled check: a source
    /// that cannot prove it answers false, and its node is then swept at its real pose. A local that is only near the stored one
    /// is a different pose: a small turn on a link is a large move at the end of a long arm below it (0.000008 rad is 0.033 u at
    /// 4,096 u).</summary>
    public virtual bool HoldsExactly(string node, NodeXf stored) => false;
    /// <summary>The rotation part of <see cref="HoldsExactly"/> alone (chunk B5-4): whether the source's own data proves it keeps
    /// <paramref name="node"/>'s rotation at exactly the stored rotation matrix, number for number, at every time, whatever it
    /// does to the translation and the scale. The same terms: not a tolerance, not a sampled check (a turn between two sample
    /// times shows in no sample), and a source that cannot prove it answers false.</summary>
    public virtual bool HoldsRotationExactly(string node, NodeXf stored) => false;
    protected static bool Same(NodeXf a, NodeXf b) => a.T == b.T && a.S == b.S && a.R == b.R;
}

/// <summary>NIF keyframe data driving nodes (a sequence's controlled blocks or one direct controller).</summary>
internal sealed class NifKeySource : MotionSource
{
    public readonly Dictionary<string, NiKeyframeData> Data = new(StringComparer.Ordinal);
    public override IReadOnlyCollection<string> Nodes => Data.Keys;
    // Keep the value for every kind of NIF key source. PosesWhole needs the set bits,
    // and a proof of fixed axes also needs the exact rotation on an unkeyed channel.
    public readonly Dictionary<string, NiQuatTransform> Own = new(StringComparer.Ordinal);
    (bool T, bool R, bool S) OwnSet(string node) => Own.TryGetValue(node, out var p) ? NifMotion.OwnSet(p) : default;

    // T1 measured named animations and load-time controllers. The graph
    // reader still checks its own tolerances and uses its original fallback.
    internal bool ApplyOwn { get; init; }

    internal static bool OwnHoldsRotation(NiQuatTransform p, NodeXf stored)
    {
        if (!NifMotion.OwnSet(p).R) return true;
        var q = NifMotionKeys.FromNifly(p.Rotation);
        return q.LengthSquared() > 0 && float.IsFinite(q.LengthSquared())
            && NifMotionKeys.QuaternionRows(Quaternion.Normalize(q)) == stored.R;
    }

    static bool Has<T>(KeyGroup<T> g) => g.Keys is { Count: > 0 };

    /// <summary>The three channels read from keys, in translation, rotation, scale order.</summary>
    public static (bool T, bool R, bool S) Keyed(NiKeyframeData kd) =>
        (Has(kd.Translations), (kd.RotationType == KeyType.XYZ_ROTATION_KEY && kd.XYZRotations is not null) || kd.QuaternionKeys is { Count: > 0 }, Has(kd.Scales));

    // One source may leave any value it reached on a channel the next
    // source does not write. Even an unkeyed own value is a write (T1).
    (bool T, bool R, bool S) Writes(string node)
    {
        var keys = Keyed(Data[node]);
        var own = OwnSet(node);
        return (keys.T || own.T, keys.R || own.R, keys.S || own.S);
    }

    internal bool WritesAll(string node) => Data.ContainsKey(node) && Writes(node) == (true, true, true);

    public bool PosesWhole(MotionSource other, string node) =>
        other is not NifKeySource o || !Data.ContainsKey(node) || !o.Data.ContainsKey(node) || Writes(node) == o.Writes(node);

    // Both no-graph readers feed this same evaluator. A key track takes
    // precedence over the block. Use stored for a channel left alone only
    // after SequenceClash has excluded another writer on that channel.
    NodeXf Fallback(string node, NiKeyframeData kd, NodeXf stored)
    {
        if (!ApplyOwn || !Own.TryGetValue(node, out var p)) return stored;
        var set = NifMotion.OwnSet(p);
        var r = set.R && !Keyed(kd).R
            ? NifMotionKeys.QuaternionRows(Quaternion.Normalize(NifMotionKeys.FromNifly(p.Rotation)))
            : stored.R;
        return new NodeXf(r, set.S ? p.Scale : stored.S, set.T ? p.Translation : stored.T);
    }

    public static NodeXf Eval(NiKeyframeData kd, NodeXf stored, float t)
    {
        var r = stored.R;
        if (kd.RotationType == KeyType.XYZ_ROTATION_KEY && kd.XYZRotations is { } xyz)
        {
            float Ax(int i) => xyz.Length > i && xyz[i] is KeyGroup<float> g && Has(g) ? NifMotionKeys.EvalFloat(g, t) : 0f;
            r = NifMotionKeys.XyzRows(Ax(0), Ax(1), Ax(2));
        }
        else if (kd.QuaternionKeys is { Count: > 0 } qk) r = NifMotionKeys.QuaternionRows(NifMotionKeys.EvalQuaternion(qk, kd.RotationType, t));
        var tr = Has(kd.Translations) ? NifMotionKeys.EvalVector(kd.Translations, t) : stored.T;
        var s = Has(kd.Scales) ? NifMotionKeys.EvalFloat(kd.Scales, t) : stored.S;
        return new NodeXf(r, s, tr);
    }

    public override NodeXf Local(string node, NodeXf stored, float t) => Data.TryGetValue(node, out var kd)
        ? Eval(kd, Fallback(node, kd, stored), t) : stored;

    // The two-endpoint test is restricted to continuous channels, split at every key.
    // Equal-time jumps and stepped channels retain ordinary one-sided displacement tests.
    internal bool CanBoundTravel()
    {
        static bool Increasing(IEnumerable<float> times)
        {
            float last = float.NegativeInfinity;
            foreach (var t in times)
            {
                if (!float.IsFinite(t) || t <= last) return false;
                last = t;
            }
            return true;
        }
        static bool Smooth(KeyGroup<float> g) => !Has(g) ||
            (g.Interpolation is KeyType.LINEAR_KEY or KeyType.QUADRATIC_KEY && Increasing(g.Keys!.Select(k => k.Time)));
        foreach (var kd in Data.Values)
        {
            if (!Smooth(kd.Scales)) return false;
            if (Has(kd.Translations) && (kd.Translations.Interpolation != KeyType.LINEAR_KEY ||
                !Increasing(kd.Translations.Keys!.Select(k => k.Time)))) return false;
            if (kd.RotationType == KeyType.XYZ_ROTATION_KEY && kd.XYZRotations is { } xyz)
            {
                foreach (var axis in xyz) if (axis is KeyGroup<float> g && !Smooth(g)) return false;
            }
            else if (kd.QuaternionKeys is { Count: > 0 } q &&
                     (kd.RotationType != KeyType.LINEAR_KEY || !Increasing(q.Select(k => k.Time)))) return false;
        }
        return true;
    }

    // Only on a single interval between successive keys of every channel. Translation is
    // straight, SLERP follows one shortest arc. A scalar Hermite cubic has at most two
    // turning points, hence total variation <= 3 times its range. Add Euler axes' travel.
    internal (float T, float A, float S) Travel(string node, NodeXf stored, float a, float b)
    {
        var kd = Data[node];
        var (t, angle, scale) = Bound(node, stored, a, b);
        float Variation(KeyGroup<float> g)
        {
            var range = NifMotionKeys.FloatRange(g, a, b);
            return (g.Interpolation == KeyType.QUADRATIC_KEY ? 3 : 1) * (range.Max - range.Min);
        }
        if (Has(kd.Scales) && kd.Scales.Interpolation == KeyType.QUADRATIC_KEY) scale = Variation(kd.Scales);
        if (kd.RotationType == KeyType.XYZ_ROTATION_KEY && kd.XYZRotations is { } xyz)
        {
            angle = 1e-6f;
            foreach (var axis in xyz) if (axis is KeyGroup<float> g && Has(g)) angle += Variation(g);
        }
        return (t, angle, scale);
    }

    /// <summary>All keyed and fallback channels stay exactly at their stored values.</summary>
    public override bool HoldsExactly(string node, NodeXf stored)
    {
        if (!Data.TryGetValue(node, out var kd)) return true;
        var fallback = Fallback(node, kd, stored);
        if (!Has(kd.Translations) && fallback.T != stored.T || !Has(kd.Scales) && fallback.S != stored.S || fallback.R != stored.R) return false;
        if (Keyed(kd).R && !HoldsRotationExactly(node, stored)) return false;
        if (Has(kd.Translations) && (!Flat(kd.Translations.Interpolation) || kd.Translations.Keys!.Any(k => k.Value != stored.T))) return false;
        if (Has(kd.Scales) && (!Flat(kd.Scales.Interpolation) || kd.Scales.Keys!.Any(k => k.Value != stored.S))) return false;
        return true;
    }

    static bool Flat(KeyType type) => type is KeyType.LINEAR_KEY or KeyType.CONST_KEY;

    /// <summary>The rotation channel of <see cref="HoldsExactly"/>, and its one owner: no rotation key and no conflicting
    /// interpolator rotation, or only keys of one value, interpolated LINEAR or CONST, whose rotation is the stored one.</summary>
    public override bool HoldsRotationExactly(string node, NodeXf stored)
    {
        if (!Data.TryGetValue(node, out var kd)) return true;
        if (kd.RotationType == KeyType.XYZ_ROTATION_KEY && kd.XYZRotations is { } xyz)
        {
            var ax = new float[3];
            for (int i = 0; i < 3; i++)
                if (xyz.Length > i && xyz[i] is KeyGroup<float> g && Has(g))
                {
                    ax[i] = g.Keys![0].Value;
                    if (!Flat(g.Interpolation) || g.Keys.Any(k => k.Value != ax[i])) return false;
                }
            if (NifMotionKeys.XyzRows(ax[0], ax[1], ax[2]) != stored.R) return false;
        }
        else if (kd.QuaternionKeys is { Count: > 0 } qk)
        {
            var q = qk[0].Value;
            if (kd.RotationType != KeyType.LINEAR_KEY || qk.Any(k => k.Value != q)) return false;
            if (NifMotionKeys.QuaternionRows(Quaternion.Normalize(NifMotionKeys.FromNifly(q))) != stored.R) return false;
        }
        else if (Own.TryGetValue(node, out var p)) return OwnHoldsRotation(p, stored);
        return true;
    }

    public override (float T, float A, float S) Bound(string node, NodeXf stored, float t0, float t1)
    {
        if (!Data.TryGetValue(node, out var kd)) return (0, 0, 0);
        float dA = 0, dT = 0, dS = 0;
        if (kd.RotationType == KeyType.XYZ_ROTATION_KEY && kd.XYZRotations is { } xyz)
        {
            for (int i = 0; i < Math.Min(3, xyz.Length); i++)
                if (xyz[i] is KeyGroup<float> g && Has(g))
                {
                    var rg = NifMotionKeys.FloatRange(g, t0, t1);
                    float v0 = NifMotionKeys.EvalFloat(g, t0);
                    dA += MathF.Max(MathF.Abs(rg.Max - v0), MathF.Abs(v0 - rg.Min));
                }
        }
        else if (kd.QuaternionKeys is { Count: > 0 } qk)
        {
            // The departure from q0, the pose at t0. The poses over [t0, t1] are the walk q0, every key shown inside, the pose at
            // t1. Between two walk entries a and b the evaluator (LINEAR only: slerp, or normalised lerp when close) moves along the
            // shortest arc from a to b, so for a pose x there d(q0, x) <= d(q0, a) + d(a, x) and d(q0, x) <= d(q0, b) + d(x, b),
            // which add to d(q0, a) + d(q0, b) + d(a, b): half of that bounds the segment, wherever the arc goes. Two keys at one
            // time are a jump: a key at t1 followed by another at t1 is the pose just before t1, so it is walked; a jump shows only
            // its two ends, each within the same half. The largest over the segments, capped at pi.
            var q0 = NifMotionKeys.EvalQuaternion(qk, kd.RotationType, t0);
            var previous = q0;
            double fromQ0 = 0, departure = 0;
            void Segment(Quaternion next)
            {
                double toNext = HavokClip.AngleBetween(q0, next);
                departure = Math.Max(departure, (fromQ0 + toNext + HavokClip.AngleBetween(previous, next)) / 2);
                previous = next; fromQ0 = toNext;
            }
            int first = NifMotionKeys.Piece(qk, k => k.Time, t0, out _) + 1;
            for (int i = first; i < qk.Count && (qk[i].Time < t1 || NifMotionKeys.BeforeJump(qk, k => k.Time, i, t1)) && departure < Math.PI; ++i)
                Segment(Quaternion.Normalize(NifMotionKeys.FromNifly(qk[i].Value)));
            Segment(NifMotionKeys.EvalQuaternion(qk, kd.RotationType, t1));
            dA = (float)Math.Min(Math.PI, departure);
        }
        if (Has(kd.Translations))
        {
            var (lo, hi) = NifMotionKeys.VectorRange(kd.Translations, t0, t1);
            var p0 = NifMotionKeys.EvalVector(kd.Translations, t0);
            dT = Vector3.Max(Vector3.Abs(hi - p0), Vector3.Abs(p0 - lo)).Length();
        }
        if (Has(kd.Scales))
        {
            var rg = NifMotionKeys.FloatRange(kd.Scales, t0, t1);
            float s0 = NifMotionKeys.EvalFloat(kd.Scales, t0);
            dS = MathF.Max(MathF.Abs(rg.Max - s0), MathF.Abs(s0 - rg.Min));
        }
        return (dT, dA + 1e-6f, dS);
    }

    public override IEnumerable<float> KeyTimes()
    {
        foreach (var kd in Data.Values)
        {
            if (kd.XYZRotations is { } xyz) foreach (var o in xyz) if (o is KeyGroup<float> g && g.Keys is { } k) foreach (var x in k) yield return x.Time;
            if (kd.QuaternionKeys is { } q) foreach (var x in q) yield return x.Time;
            if (kd.Translations.Keys is { } tk) foreach (var x in tk) yield return x.Time;
            if (kd.Scales.Keys is { } sk) foreach (var x in sk) yield return x.Time;
        }
    }
}

/// <summary>THE POSE OF A HAVOK-DRIVEN BONE, the one owner of the rule for clips, reference poses and every blend of them.
/// Measured in the running game (SkyrimSE 1.7.104, 2026-12-11, run folder 2026-12-11-bone-scale-rule):
/// the scale a skeleton's reference pose or a clip stores on a bone is not applied, even or uneven, positive or negative. The node
/// takes the pose's translation and rotation and keeps the NIF node's own scale; nodes then compose as ordinary NIF transforms, so
/// a parent's bone scale multiplies neither the child's offset nor its part, and collision on the node moves with it unscaled.
/// Shown for constant scales, on an animated activator's rigid parts and on one actor's bone nodes. Placed by the same rule and
/// not separately measured: a scale on the root bone, a negative z, a negative number inside a chain. Not shown, and refused
/// by the reader instead of placed: a bone scale that changes while a clip plays (HavokClip.ScaleChange) or while the graph blends
/// two sources that hold it at different scales (HavokClip.BlendScaleChange), and a driven node whose own scale in the NIF is not
/// 1 (OwnScaleRefusal). The record of the measurement is docs/architecture/havok-bone-pose.md.</summary>
internal static class HavokBonePose
{
    public static NodeXf Local(HavokTrackSample pose, NodeXf stored) => new(NifMotionKeys.QuaternionRows(pose.Rotation), stored.S, pose.Translation);

    /// <summary>How far a driven node's own scale may sit from 1 and still count as 1 for <see cref="OwnScaleRefusal"/>: float
    /// rounding of 1 (about 8 float steps; vanilla Dwemer lexicon stands store 1 to 4 steps from 1, which NifSkope shows as 1). At
    /// 100 units it moves a part 1e-4 units. A rounding allowance, not a measured threshold: no scale near 1 was tested in game.</summary>
    public const double OwnScaleRounding = 1e-6;

    /// <summary>A HAVOK-DRIVEN BONE WHOSE NIF NODE HAS ITS OWN SCALE: the one owner of the test and of its sentence. The rule above
    /// was measured on nodes whose own scale is 1; whether the game keeps another scale on a node its behaviour graph moves has not
    /// been checked, so the reader refuses such a mesh, with no placement and no bound. Null when the node's own scale is 1 within
    /// <see cref="OwnScaleRounding"/> (the node is then posed with the NIF's own number, unchanged), or the node is the NIF's root
    /// (its transform is the placement's and is left out of the model). A scale that is not a finite number is a malformed file,
    /// not this question: it is left to the checks that meet it (ParticleReach.ScaleUnknown).</summary>
    public static string? OwnScaleRefusal(MotionRig rig, string bone)
    {
        var node = rig.NodeByName[bone];
        if (!float.IsFinite(node.Scale) || Math.Abs(node.Scale - 1.0) <= OwnScaleRounding || rig.Nif.GetParentNode(node) is null) return null;
        return string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"Node '{bone}' has its own scale {node.Scale:R} in the mesh and the behaviour graph moves it as a bone, and whether Skyrim keeps a node's own scale on a bone its behaviour graph moves has not been checked in game, so SkyWright cannot tell where the parts on that node go; check the object in game, or set the node's scale to 1 in NifSkope and resize its shapes instead");
    }
}

/// <summary>A decoded Havok clip driving NIF nodes by the skeleton's bone names.</summary>
internal sealed class ClipSource : MotionSource
{
    public required HavokClip Clip { get; init; }
    public readonly Dictionary<string, int> Track = new(StringComparer.Ordinal);   // NIF node name -> track
    public override IReadOnlyCollection<string> Nodes => Track.Keys;

    public override NodeXf Local(string node, NodeXf stored, float t) =>
        Track.TryGetValue(node, out int k) ? HavokBonePose.Local(Clip.Sample(k, t), stored) : stored;

    public override (float T, float A, float S) Bound(string node, NodeXf stored, float t0, float t1)
    {
        if (!Track.TryGetValue(node, out int k)) return (0, 0, 0);
        var b = Clip.Bound(k, t0, t1);
        // The scale term is slack, not motion: the track's scale is not applied (HavokBonePose). For a constant scale it is the
        // track's evaluation margin alone (7.9e-6 at scale 1). It stays because the blend envelope picks its bound by it
        // (NifMotionBlend.Envelope takes the chord bound with a scale range for every node a clip drives); dropping it moves those
        // nodes to the other bound, which is a change of its own.
        return (b.Translation, b.Angle, b.Scale);
    }

    public override IEnumerable<float> KeyTimes() => Clip.KnotTimes();
}

/// <summary>A reference-pose generator: the skeleton's reference pose on every bone the NIF carries (one pose, no motion).</summary>
internal sealed class RefPoseSource : MotionSource
{
    public readonly Dictionary<string, HavokTrackSample> Pose = new(StringComparer.Ordinal);
    public override IReadOnlyCollection<string> Nodes => Pose.Keys;
    public override NodeXf Local(string node, NodeXf stored, float t) =>
        Pose.TryGetValue(node, out var s) ? HavokBonePose.Local(s, stored) : stored;
    public override (float T, float A, float S) Bound(string node, NodeXf stored, float t0, float t1) => (0, 0, 0);
    public override IEnumerable<float> KeyTimes() => new[] { 0f };
    /// <summary>One pose for all time: held exactly when that pose is the stored local, number for number.</summary>
    public override bool HoldsExactly(string node, NodeXf stored) => Same(Local(node, stored, 0), stored);
    public override bool HoldsRotationExactly(string node, NodeXf stored) => Local(node, stored, 0).R == stored.R;
}

/// <summary>Everything parsed once per mesh: shapes, vertices, triangles, materials, skins, and the animation sources.</summary>
internal sealed class MotionRig
{
    public required NifFile Nif { get; init; }
    public required byte[] Bytes { get; init; }
    public required List<RigShape> Shapes { get; init; }
    public required Dictionary<string, NiAVObject> NodeByName { get; init; }
    public required Dictionary<string, MotionSource> Sources { get; init; }
    public required List<MotionPose> Poses { get; init; }
    // S12c keeps graph pose-only blocks for the held-rotation proof.
    // Outside graphs the same blocks now belong to sampled sources.
    public List<(string Node, NiQuatTransform Own)> PoseOnly { get; } = new();
    public bool ClockClash { get; set; }
    public bool IncompleteTracks { get; set; }
    public HavokCollisionResult? Collision { get; set; }
    /// <summary>Part 3b blend rule: the graph blends generator outputs (transitions between states, or an hkbBlenderGenerator);
    /// the caller bounds the blends with <see cref="NifMotion.BlendBox"/>.</summary>
    public bool BlendActive { get; set; }
    /// <summary>Part 3b path rule: nodes a NiPathInterpolator drives (left at their stored pose by the sources; bounded by
    /// <see cref="NifMotion.PathBox"/>).</summary>
    public List<(NiAVObject Node, NiPathInterpolator Path)> PathNodes { get; } = new();

    public NodeXf Stored(NiAVObject n, bool collision) =>
        new(Rows(n.Rotation), collision && n.Scale == 0 ? 1 : n.Scale, n.Translation);

    public static Matrix4x4 Rows(Matrix33 m) => new(m.M11, m.M12, m.M13, 0, m.M21, m.M22, m.M23, 0, m.M31, m.M32, m.M33, 0, 0, 0, 0, 1);

    public List<NiAVObject> Chain(NiAVObject n)
    {
        var c = new List<NiAVObject>();
        var seen = new HashSet<NiAVObject>(ReferenceEqualityComparer.Instance);
        for (var cur = n; cur is not null; cur = Nif.GetParentNode(cur))
        {
            if (c.Count >= 256 || !seen.Add(cur)) throw new InvalidOperationException("a node chain is cyclic or exceeds 256 nodes");
            c.Add(cur);
        }
        return c;
    }

    /// <summary>Model transform of a node (root's own transform left out) with the source's locals substituted.</summary>
    public NodeXf Model(NiAVObject n, MotionSource? src, float t, bool collision)
    {
        var chain = Chain(n);
        var xf = NodeXf.Identity;
        for (int i = chain.Count - 2; i >= 0; i--)
        {
            var node = chain[i];
            var stored = Stored(node, collision);
            var local = src is not null && node.Name?.String is { } nm && src.Nodes.Contains(nm) ? src.Local(nm, stored, t) : stored;
            xf = xf.Compose(local);
        }
        return xf;
    }
}

/// <summary>WHETHER TWO NODES' MOTIONS OVERLAP, the one owner of the test (swept finding 4, chunk S8b). Two motions overlap when
/// some triangle's pose depends on both: one node is above the other in the node tree (the parts under the lower node are posed by
/// both), or both are on the chains of bones of one skinned shape (a vertex weighted to both bones is posed by both). The skin
/// test is by shape, not by vertex: two bones that weight separate parts of one shape still count. Motions that do not overlap
/// pose disjoint sets of points. A node with no parent (the NIF's root) overlaps nothing: its own transform is left out of the
/// model (<see cref="MotionRig.Model"/>), so a controller on it poses no triangle (review RS8-1-6).</summary>
internal sealed class MotionOverlap(MotionRig rig)
{
    List<(string Shape, HashSet<NiAVObject> Nodes)>? skins;

    /// <summary>Null when the two do not overlap; else the one of the two that is under the other (Skin null), or the name of a
    /// skinned shape both move bones of (Lower null).</summary>
    public (NiAVObject? Lower, string? Skin)? Between(NiAVObject a, NiAVObject b)
    {
        if (rig.Nif.GetParentNode(a) is null || rig.Nif.GetParentNode(b) is null) return null;   // the root's motion is not in the model
        if (rig.Chain(a).Any(n => ReferenceEquals(n, b))) return (a, null);
        if (rig.Chain(b).Any(n => ReferenceEquals(n, a))) return (b, null);
        skins ??= Skins();
        foreach (var (shape, nodes) in skins) if (nodes.Contains(a) && nodes.Contains(b)) return (null, shape);
        return null;
    }

    /// <summary>For each shape with a skin instance: the nodes on its bones' chains, the root left out.</summary>
    List<(string, HashSet<NiAVObject>)> Skins()
    {
        var list = new List<(string, HashSet<NiAVObject>)>();
        foreach (var rs in rig.Shapes)
        {
            if (NifMotion.SkinInstanceOf(rig.Nif, rs.Shape) is not { Bones.References: not null } si) continue;
            var nodes = new HashSet<NiAVObject>(ReferenceEqualityComparer.Instance);
            foreach (var bone in NifMotion.SkinBoneNodes(rig.Nif, si))
                if (bone is not null) { var chain = rig.Chain(bone); nodes.UnionWith(chain.Take(chain.Count - 1)); }
            list.Add((rs.Name, nodes));
        }
        return list;
    }
}

internal sealed class RigShape
{
    public int Index;
    public string Name = "";
    public INiShape Shape = null!;
    public bool Hidden, Particle;
    /// <summary>Drawn in game (ShapeDrawing, the one predicate); an undrawn shape's posed triangles are tagged not_drawn.</summary>
    public bool Drawn = true;
    public string MaterialClass = SurfaceMaterial.Opaque;
    /// <summary>The tag a posed triangle of this shape carries.</summary>
    public string Tag => Drawn ? MaterialClass : SurfaceMaterial.NotDrawn;
    public List<Vector3> Vertices = new();
    public List<Triangle> Triangles = new();
    public List<NiAVObject> Chain = new();
    public string? Refusal;
    // skinning
    public List<NiAVObject>? Bones;
    public List<NodeXf>? Skin;
    public List<(int Bone, float W)>[]? Weights;
    // skin rule (MotionReadOptions.SkinUnion): the second weight source, posed beside the first (null = one source), and
    // whether only the vertices a triangle references are posed
    public List<(int Bone, float W)>[]? WeightsAlt;
    public bool InvalidClockWeights;
    public bool DrawnOnly;
}

public static partial class NifMotion
{
    // nif_motion_v2 (2026-12-11): a quaternion key source's rotation bound reads angles in double precision and sums the
    // shortest arcs of every key segment in the interval (capped at pi); two keys at one time count as a full step at that time,
    // for rotation, translation and scale alike.
    // nif_motion_v3 (2026-12-11): that rotation bound is the departure from the interval's first pose (for each key segment, half
    // of the two angles from the first pose to its ends plus its length; the largest, capped at pi), not the summed path length.
    // nif_motion_v4 (2026-12-11): a behaviour-graph clip whose scale differs by axis at any constant or control point is refused
    // (the pose takes one scale per node; swept finding 6).
    // nif_motion_v5 (2026-12-11): a Havok spline is evaluated inside its knot domain only; a duration a few float steps past the
    // last knot (admitted as rounding) samples the last pose, not an extrapolation outside the bounded hull (CB1-2).
    // nif_motion_v6 (2026-12-11): the Havok reader admits a clip's duration at most 2 float steps past its last knot, not 4; a clip
    // 3 or 4 steps past is now refused (S4g-2, commit 316a6002, which narrowed the admission without bumping this string).
    // nif_motion_v7 (2026-12-11): a transform block a behaviour graph plays with an interpolator the reader does not read (a path or
    // B-spline interpolator), or with a key-less NiTransformInterpolator posed away from the node's stored local, is refused by name
    // instead of skipped (review RS12-1, RS6c-4; chunk S12b).
    // nif_motion_v8 (2026-12-11): a keyed NiTransformInterpolator a behaviour graph plays whose own value sets a channel it has no keys
    // for away from the node's stored local is refused by name (review RS12b-2, chunk S12c).
    // nif_motion_v9 (2026-12-11): a bone a behaviour graph drives (a clip or a skeleton's reference pose) is posed by the pose's
    // translation and rotation and keeps the NIF node's own scale: the game does not apply a Havok bone's scale (HavokBonePose,
    // measured in game). A clip whose scale differs by axis is posed, no longer refused (v4's refusal is gone).
    // nif_motion_v10 (2026-12-11): the two cases that measurement did not show are refused by name: a clip whose scale on a bone
    // changes while it plays, and a bone a clip or a reference pose drives whose NIF node has its own scale other than 1. A
    // constant scale on the root bone, a negative z and a negative number inside a chain are placed by v9's rule: not separately
    // measured.
    // nif_motion_v11 (2026-12-11): a driven node's own scale within float rounding of 1 (HavokBonePose.OwnScaleRounding, 1e-6) is
    // posed with the NIF's number, not refused; the vanilla Dwemer lexicon stands are answered again.
    // nif_motion_v12 (2026-12-11): two Havok scale values are one scale when they are within 1e-5 of the larger, on each axis
    // (HavokClip.SameScale, float rounding), so a clip whose scale only wobbles by rounding is no longer refused; and a graph that
    // can blend two sources holding one bone at different constant scales is refused, like a clip whose scale changes (Codex
    // batch 3, C18; chunk S15-3). The vanilla dwarven crossbow is refused by it.
    // nif_motion_v13 (2026-12-12): direct controllers whose motions overlap (one node under the other, or two bones of one skinned
    // shape) and that run on one clock are ONE source that poses their nodes at the same key time; each was swept alone with the
    // other at its stored pose, which missed the poses they reach together and kept poses that never occur (swept finding 4;
    // chunk S8-1).
    // nif_motion_v14 (2026-12-12): direct controllers whose motions overlap and that do NOT run on one clock are refused with a
    // sentence naming the two nodes; each was swept alone with the other at its stored pose, and a place the two reach together
    // read as never reached. No product of the two sweeps is taken. A controller on the NIF's root overlaps nothing, since the
    // root's transform is not in the model, so it is neither merged (v13 merged it) nor a cause to refuse (swept finding 4;
    // chunk S8-2, review RS8-1-6).
    // nif_motion_v15 (2026-12-12): two direct controllers are on one clock only when their time base (APP_TIME / APP_INIT) and
    // their "compute scaled time" flag also agree; a pair that differs only there is no longer merged, and is refused when it
    // overlaps (review RS8-1-1; chunk S8-1b).
    // nif_motion_v16 (2026-12-12): a direct source's id writes a plus or a backslash inside a node's name with a backslash before
    // it (DirectId), so a node named like a merged source ("A+B") no longer takes that source's place (the merged motion was
    // lost and a place it reaches read as never reached); and a mesh with two direct controllers on one node name (one node with
    // two, or two nodes of one name) is refused, where one's keys silently took the other's place (Codex batch 5, C41; chunk
    // B5-1).
    // nif_motion_v17 (2026-12-12): direct controllers on one clock are one source mesh-wide, whether or not their motions
    // overlap (they were merged only where they overlap), so a shape that is closed only with both of its halves where they
    // are is read closed, and a mesh's sources and samples change wherever two same-clock controllers sat on separate branches
    // (Codex batch 5, C45; chunk B5-2). Overlapping controllers on different clocks are refused as before.
    // nif_motion_v18 (2026-12-12): a sequence beside a direct controller whose nodes' motions overlap (one node under the
    // other, the same node, or bones of one skinned shape) is refused with rule 2's sentence; the two were swept apart and a
    // place they reach together read as never reached (review RB5b-1; chunk B5c-2).
    // nif_motion_v19 (2026-12-12): two sequences are refused with the same sentence when a node only one of them drives
    // overlaps a node the other drives (a stopped sequence's part is not put back, so the two poses stand together in no
    // sample); 8 vanilla meshes, two secret doors and the two Volunruud doors among them. Sequences on one node set stay
    // answered (review RB5b-1; chunk B5c-3; the owner's ruling: refuse for now).
    // nif_motion_v20 (2026-12-12): two sequences on one node are refused with rule 2's one-node sentence when one of them keys
    // a channel (rotation, position, scale) that the other neither keys nor sets by its interpolator's own value: the other
    // leaves that channel where the first put it, a pose in no sample. No vanilla mesh has the shape (review RB5c-1; chunk
    // B5e-2).
    // v21: retain an independent render bound for a clock clash, without a playable pose.
    // v22: independent clock boxes include raw and normalized skin weights.
    // v23: reject invalid skin weights in independent clock bounds.
    // v24: apply unkeyed interpolator values outside behaviour graphs.
    // v25: use measured load poses on doors and label other possible rest poses.
    // v26: exclude the one-frame file pose of running loops.
    // v27: keep door parts that either load state leaves unwritten.
    // v28: limit the door load rule to a clamped Open and Close pair.
    // v29: refuse duplicate animation names in meshes without a graph.
    // v30: cover raw skin sums about points throughout the mesh.
    public const string PolicyVersion = "nif_motion_v30";
    const string TriggerNotSettled = "trigger: not settled by the files";

    /// <summary>The extra-data name hdtSMP64 matches (hdtDefaultBBP.cpp, scanBBP) to attach SMP physics to a mesh.</summary>
    public const string SmpMarker = "HDT Skinned Mesh Physics Object";

    /// <summary>Skyrim shader flags 2 Tree_Anim (SLSF2): the vertex shader sways the shape with the wind. One test for
    /// the motion reader and the static wind label (<see cref="NifWind.IsTreeAnim"/>).</summary>
    static bool ShaderTreeAnim(INiShader shader) => NifWind.IsTreeAnim(shader);

    static readonly ConditionalWeakTable<MotionModel, MotionRig> Rigs = new();

    static NifFile Load(byte[] nif)
    {
        var f = new NifFile();
        using var ms = new MemoryStream(nif, writable: false);
        if (f.Load(ms) != 0) throw new InvalidDataException("NiflySharp could not parse this mesh");
        return f;
    }

    static string KeyTypeProblem(NiKeyframeData kd)
    {
        if (kd.RotationType == KeyType.XYZ_ROTATION_KEY && kd.XYZRotations is { } xyz)
        {
            foreach (var o in xyz)
                if (o is KeyGroup<float> g && g.Keys is { Count: > 0 } && g.Interpolation is not (KeyType.LINEAR_KEY or KeyType.QUADRATIC_KEY or KeyType.CONST_KEY))
                    return $"rotation key type {g.Interpolation}";
        }
        else if (kd.QuaternionKeys is { Count: > 0 } && kd.RotationType != KeyType.LINEAR_KEY)
            return $"quaternion key type {kd.RotationType}";
        if (kd.Translations.Keys is { Count: > 0 } && kd.Translations.Interpolation is not (KeyType.LINEAR_KEY or KeyType.CONST_KEY))
            return $"translation key type {kd.Translations.Interpolation}";
        if (kd.Scales.Keys is { Count: > 0 } && kd.Scales.Interpolation is not (KeyType.LINEAR_KEY or KeyType.QUADRATIC_KEY or KeyType.CONST_KEY))
            return $"scale key type {kd.Scales.Interpolation}";
        return "";
    }

    /// <summary>The first key the evaluator cannot interpret (the key named, then what is wrong with it), or null: a time that is
    /// not finite or earlier than the key before it, a value or Hermite tangent that is not finite, a quaternion whose length cannot
    /// be normalised. Two keys at one time are a jump, which the bound takes as a full step (<see cref="NifMotionKeys.BeforeJump"/>).
    /// Only the channels <see cref="NifKeySource.Eval"/> reads are checked.
    /// The key is named by its channel as NifSkope shows it (Rotation, Translation, Scale, X/Y/Z rotation), its index counted from
    /// 0 as NifSkope lists keys, and its time (null when the time itself is not a number).</summary>
    static (string What, int Index, float? Time, string Fault)? KeyValueProblem(NiKeyframeData kd)
    {
        static string T(float t) => t.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        static (string, int, float?, string)? Times<TKey>(string what, List<TKey> keys, Func<TKey, float> time)
        {
            for (int i = 0; i < keys.Count; i++)
                if (!NifMotionKeys.Finite(time(keys[i]))) return (what, i, null, "has a time that is not a finite number");
            int j = NifMotionKeys.FirstEarlier(keys, time);
            if (j > 0) return (what, j, time(keys[j]), $"is earlier than the key before it (time {T(time(keys[j - 1]))})");
            return null;
        }
        static (string, int, float?, string)? Floats(string what, KeyGroup<float> g)
        {
            if (g.Keys is not { Count: > 0 } k) return null;
            if (Times(what, k, x => x.Time) is { } bad) return bad;
            for (int i = 0; i < k.Count; i++)
            {
                if (!NifMotionKeys.Finite(k[i].Value)) return (what, i, k[i].Time, "is not a finite number");
                if (g.Interpolation == KeyType.QUADRATIC_KEY && !NifMotionKeys.Finite(k[i].Forward, k[i].Backward))
                    return (what, i, k[i].Time, "has a tangent that is not a finite number");
            }
            return null;
        }
        if (kd.RotationType == KeyType.XYZ_ROTATION_KEY && kd.XYZRotations is { } xyz)
        {
            for (int a = 0; a < Math.Min(3, xyz.Length); a++)
                if (xyz[a] is KeyGroup<float> g && Floats("XYZ"[a] + " rotation", g) is { } bad) return bad;
        }
        else if (kd.QuaternionKeys is { Count: > 0 } qk)
        {
            if (Times("Rotation", qk, x => x.Time) is { } bad) return bad;
            for (int i = 0; i < qk.Count; i++)
                if (NifMotionKeys.QuaternionFault(qk[i].Value) is { } fault) return ("Rotation", i, qk[i].Time, fault);
        }
        if (kd.Translations.Keys is { Count: > 0 } tk)
        {
            if (Times("Translation", tk, x => x.Time) is { } bad) return bad;
            for (int i = 0; i < tk.Count; i++)
                if (!NifMotionKeys.Finite(tk[i].Value.X, tk[i].Value.Y, tk[i].Value.Z))
                    return ("Translation", i, tk[i].Time, "is not a finite number");
        }
        return Floats("Scale", kd.Scales);
    }

    /// <summary>S12b (review RS12-1, RS6c-4): the refusal of a transform block a behaviour graph plays that the reader does not read.</summary>
    internal static string GraphUnread(string sequence, string node, string what) =>
        $"sequence '{sequence}' drives node '{node}' with {what}, which the behaviour-graph reader does not read, so SkyWright cannot tell where "
        + "the node moves; re-export that sequence with keyed transform interpolators";

    /// <summary>S12c (review RS12b-2): the refusal of a transform interpolator whose own value holds a node away from its stored local
    /// (a key-less interpolator, <paramref name="channels"/> null; or the named channels a keyed one has no keys for).</summary>
    internal static string GraphHeld(string sequence, string node, string? channels) => channels is null
        ? $"sequence '{sequence}' holds node '{node}' at one fixed place that is not where the mesh stores it, which SkyWright does not read yet, "
          + "so it cannot tell where that node sits; give that sequence keys for the node in NifSkope, or check the object in game"
        : $"sequence '{sequence}' holds the {channels} of node '{node}' at one fixed value that is not the one the mesh stores, which SkyWright "
          + $"does not read yet, so it cannot tell where that node sits; give that sequence {channels} keys for the node in NifSkope, or check the object in game";

    /// <summary>The channels ("position", "rotation", "scale"; only those asked for) a transform interpolator's own value sets away from
    /// the node's stored local. A channel the file leaves unset (its TRS flag false, or the float maximum NIF writes for "not set") keeps
    /// the stored value; a set channel must equal it (rotation rows to 1e-5 each, translation and scale to 1e-5 relative).</summary>
    static List<string> HeldOffStored(NiflySharp.Structs.NiQuatTransform p, NodeXf stored, bool t, bool r, bool s)
    {
        var off = new List<string>();
        var set = OwnSet(p);
        if (t && set.T)
            if (Vector3.Distance(p.Translation, stored.T) > 1e-5f * (1 + stored.T.Length())) off.Add("position");
        if (r && set.R)
        {
            // the same conversion keyed rotations take (FromNifly, QuaternionRows), compared entry by entry with the stored rows
            var q = NifMotionKeys.FromNifly(p.Rotation);
            bool differs = !(q.Length() > 0);
            if (!differs)
            {
                var m = NifMotionKeys.QuaternionRows(Quaternion.Normalize(q));
                float[] a = { m.M11, m.M12, m.M13, m.M21, m.M22, m.M23, m.M31, m.M32, m.M33 };
                float[] b = { stored.R.M11, stored.R.M12, stored.R.M13, stored.R.M21, stored.R.M22, stored.R.M23, stored.R.M31, stored.R.M32, stored.R.M33 };
                for (int i = 0; i < 9; i++) if (Math.Abs(a[i] - b[i]) > 1e-5f) { differs = true; break; }
            }
            if (differs) off.Add("rotation");
        }
        if (s && set.S && Math.Abs(p.Scale - stored.S) > 1e-5f * (1 + Math.Abs(stored.S))) off.Add("scale");
        return off;
    }

    /// <summary>The channels (translation, rotation, scale) a transform interpolator's own value SETS, the one owner of that
    /// test: a channel is unset when its TRS flag is false or one of its numbers is the float maximum NIF writes for "not
    /// set" (or is not finite).</summary>
    internal static (bool T, bool R, bool S) OwnSet(NiflySharp.Structs.NiQuatTransform p)
    {
        static bool Unset(float x) => !float.IsFinite(x) || Math.Abs(x) >= 3.0e38f;
        bool Valid(int i) => p.TRSValid is not { } v || v.Length <= i || v[i] != false;
        return (Valid(0) && !(Unset(p.Translation.X) || Unset(p.Translation.Y) || Unset(p.Translation.Z)),
                Valid(1) && !(Unset(p.Rotation.X) || Unset(p.Rotation.Y) || Unset(p.Rotation.Z) || Unset(p.Rotation.W)),
                Valid(2) && !Unset(p.Scale));
    }

    /// <summary>The refusal of a node's keyframe data (a key type the evaluator does not read, or a key it cannot interpret), one
    /// sentence naming the node and its owner (<c>sequence 'name'</c>, <c>direct controller</c>), or null. The one check every
    /// reader of NIF keys goes through. A bad key is named as NifSkope shows it: its channel, its index from 0, its time.</summary>
    static string? KeyRefusal(NiKeyframeData kd, string node, string owner)
    {
        var prob = KeyTypeProblem(kd);
        if (prob.Length > 0) return $"{prob} on '{node}' ({owner}) is not supported";
        if (KeyValueProblem(kd) is { } bad)
        {
            string time = bad.Time is { } t ? $"time {t.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}, " : "";
            string where = owner == "direct controller" ? "its direct controller" : owner;
            return $"{bad.What} key {bad.Index} of node '{node}' in {where} ({time}keys numbered from 0 as NifSkope lists them) {bad.Fault}, "
                 + "so SkyWright cannot tell where the node moves; fix or delete that key in NifSkope";
        }
        return null;
    }

    /// <summary>Read what moves a mesh. <paramref name="read"/> resolves behaviour-graph files by their path relative to
    /// Data (null when the mesh needs none or the caller has no asset access — a graph then refuses).</summary>
    public static MotionModel Read(byte[] nif, Func<string, byte[]?>? read, MotionPlacement? placement = null, MotionReadOptions? options = null)
    {
        NifFile f;
        var labels = new List<string>();
        try { f = Load(nif); }
        catch (Exception ex) { return new MotionModel("refused", "unreadable mesh: " + ex.Message, "none", [], [], [], [], null); }
        var blocks = f.Blocks;
        var nodeByName = new Dictionary<string, NiAVObject>(StringComparer.Ordinal);
        foreach (var n in blocks.OfType<NiAVObject>()) if (n.Name?.String is { } nm && !nodeByName.ContainsKey(nm)) nodeByName[nm] = n;
        var materials = MeshVolume.ShapeMaterials(nif);
        // SMP physics: the NiStringExtraData name hdtSMP64 looks for on a node (scanBBP); its value names the physics XML.
        // The skinned shapes' bones are then simulated at runtime, so those shapes refuse.
        var smp = blocks.OfType<NiStringExtraData>().FirstOrDefault(x => string.Equals(x.Name?.String, SmpMarker, StringComparison.OrdinalIgnoreCase));
        var shapes = new List<RigShape>();
        int idx = 0;
        foreach (var sh in f.GetShapes())
        {
            var av = (NiAVObject)sh;
            var rs = new RigShape { Index = idx, Name = sh.Name?.String ?? $"#{idx + 1}", Shape = sh };
            rs.Chain = new MotionRig { Nif = f, Bytes = nif, Shapes = new(), NodeByName = nodeByName, Sources = new(), Poses = new() }.Chain(av);
            rs.Hidden = rs.Chain.Any(n => ((n.Flags_ui | n.Flags_us) & 1) != 0);
            rs.Particle = sh is NiParticles || sh.GetType().Name.Contains("Particle", StringComparison.Ordinal);
            rs.Drawn = ShapeDrawing.Drawn(rs.Name, rs.Hidden, rs.Particle, unread: false);
            if (materials is not null && idx < materials.Count) rs.MaterialClass = materials[idx].Class;
            rs.Vertices = (sh as BSTriShape)?.VertexPositions
                          ?? (sh.GeometryData?.GetType().GetProperty("Vertices")?.GetValue(sh.GeometryData) as List<Vector3>) ?? new();
            try { rs.Triangles = sh.Triangles ?? new(); } catch { rs.Triangles = new(); }
            if (rs.Particle) rs.Refusal = "particles: a particle system's geometry is runtime state";
            else if (options?.SwitchUnion != true && rs.Chain.FirstOrDefault(n => n.GetType().Name.Contains("SwitchNode", StringComparison.OrdinalIgnoreCase)) is { } sw)
                rs.Refusal = $"switch node '{sw.Name?.String}': the active child is runtime state";
            else if (options?.WindAsStatic != true && f.GetShader(sh) is { } shader && ShaderTreeAnim(shader))
                rs.Refusal = $"wind: the {shader.GetType().Name}'s Tree_Anim flag sways its vertices in the vertex shader at runtime";
            else if (smp is not null && (sh.IsSkinned || sh.HasSkinInstance))
                rs.Refusal = $"SMP physics: NiStringExtraData '{SmpMarker}' ('{smp.StringData?.String}') simulates its bones at runtime";
            shapes.Add(rs);
            idx++;
        }
        var rig = new MotionRig { Nif = f, Bytes = nif, Shapes = shapes, NodeByName = nodeByName, Sources = new(StringComparer.Ordinal), Poses = new() };
        string? modelRefusal = null;
        string tier = "none";
        string trigger = placement is null ? TriggerNotSettled : $"base:{placement.BaseRecordType} {TriggerNotSettled}";
        HavokGraph? graph = null;

        // ---- model-level refusals: physics, cloth ----
        if (options?.IgnorePhysics != true && blocks.FirstOrDefault(b => b.GetType().Name.StartsWith("bhk", StringComparison.Ordinal) && b.GetType().Name.Contains("Constraint", StringComparison.Ordinal)) is { } cons)
            modelRefusal = $"physics: {cons.GetType().Name} in the file (constrained rigid bodies move these parts)";
        else if (blocks.Any(b => b.GetType().Name.Contains("Cloth", StringComparison.Ordinal)))
            modelRefusal = "cloth: BSClothExtraData in the file (cloth simulation is runtime state)";

        var graphFile = blocks.OfType<BSBehaviorGraphExtraData>().Select(b => b.BehaviourGraphFile?.ToString()).FirstOrDefault(x => !string.IsNullOrEmpty(x));
        if (options?.IgnoreAnimation == true) { }
        else if (modelRefusal is null && graphFile is not null)
        {
            tier = "tier2";
            if (read is null) modelRefusal = $"behaviour graph '{graphFile}': no asset access to read it";
            else
            {
                graph = options?.Graph is { } go ? HavokBehaviour.Resolve(graphFile, read, go) : HavokBehaviour.Resolve(graphFile, read);
                if (graph.Status != "read") modelRefusal = $"behaviour graph '{graphFile}': {graph.Reason}";
                else modelRefusal = ReadGraph(rig, graph, read, trigger, options?.Graph, labels);
            }
        }
        // a confirmed clip: only that clip's source is kept, swept over its span or the window; with one clip there are no blends
        bool singleClip = false;
        if (options?.OnlyClip is { } oc && modelRefusal is null && graph is not null)
        {
            static string N(string p) => p.Replace('/', '\\').TrimStart('\\').ToLowerInvariant();
            var keep = rig.Sources.Where(kv => kv.Value.Animation.ClipPath is { } cp && N(cp) == N(oc.ClipPath)).ToList();
            if (keep.Count == 0) modelRefusal = $"confirmed clip '{oc.ClipPath}' is not among the behaviour graph's clips";
            else
            {
                rig.Sources.Clear();
                foreach (var (k, s) in keep)
                    rig.Sources[k] = oc.Window is { Length: 2 } w
                        ? new WindowSource(s, w[0], w[1]) { Animation = s.Animation with { Start = Math.Max(w[0], s.Animation.Start), End = Math.Min(w[1], s.Animation.End) } }
                        : s;
                singleClip = true;
            }
        }
        else if (options?.OnlyClip is { } oc2 && modelRefusal is null && graph is null)
            modelRefusal = $"confirmed clip '{oc2.ClipPath}': the model has no behaviour graph to read it from";
        if (graphFile is null && options?.IgnoreAnimation != true && options?.OnlyClip is null)
        {
            // read even under a physics/cloth refusal, so the key evaluator stays inspectable (NodeLocal); the refusal stands
            var animRefusal = ReadNifAnimations(rig, blocks, nodeByName, placement, trigger, options?.PathHull == true);
            if (modelRefusal is not null) rig.ClockClash = false;
            modelRefusal ??= animRefusal;
            if (rig.Sources.Count > 0) tier = "tier1";
        }

        // ---- skins ----
        var skins = new List<MotionSkin>();
        if (modelRefusal is null || rig.ClockClash)
            // a shape already refused (switch node, wind, SMP) keeps its named refusal; its skin is not read
            foreach (var rs in shapes.Where(s => !s.Hidden && !s.Particle && s.Refusal is null && (s.Shape.IsSkinned || s.Shape.HasSkinInstance)))
            {
                var sk = ReadSkin(rig, rs, options?.SkinUnion == true);
                if (sk is not null) skins.Add(sk);
                if (rs.WeightsAlt is not null && !labels.Contains(MeshReach.SkinUnionLabel)) labels.Add(MeshReach.SkinUnionLabel);
            }

        // ---- shape movers ----
        var driven = new HashSet<string>(rig.Sources.Values.SelectMany(s => s.Nodes), StringComparer.Ordinal);
        var motionShapes = new List<MotionShape>();
        foreach (var rs in shapes)
        {
            var on = rs.Chain.Take(rs.Chain.Count).Select(n => n.Name?.String).Where(n => n is not null && driven.Contains(n)).Select(n => n!).ToList();
            if (rs.Bones is not null) on.AddRange(rs.Bones.SelectMany(b => rig.Chain(b)).Select(n => n.Name?.String).Where(n => n is not null && driven.Contains(n)).Select(n => n!));
            on = on.Distinct().ToList();
            string mover = rs.Bones is not null ? "skinned" : on.Count > 0 ? "rigid" : "static";
            if (rs.Refusal is null && (rs.Shape.IsSkinned || rs.Shape.HasSkinInstance) && rs.Bones is null && !rs.Particle)
                rs.Refusal = "skinned shape: skin could not be read";
            if (rs.Refusal is null && graph is not null && !singleClip && !rig.BlendActive && graph.States.Count > 1 && rs.Chain.Count(n => n.Name?.String is { } nm && driven.Contains(nm)) >= 2)
                rs.Refusal = "two or more animated nodes on the chain under behaviour-graph transitions: blends not bounded";
            motionShapes.Add(new MotionShape(rs.Index, rs.Name, mover, on, rs.Refusal));
        }
        // the model's status still counts an undrawn shape's motion and refusal (it is posed, tagged not_drawn, so the soup stays aligned)
        bool anyMoving = motionShapes.Any(s => !shapes[s.ShapeIndex].Hidden && s.Mover != "static");
        var shapeRefusal = motionShapes.FirstOrDefault(s => !shapes[s.ShapeIndex].Hidden && !shapes[s.ShapeIndex].Particle && s.Refusal is not null);
        string status = modelRefusal is not null ? "refused" : shapeRefusal is not null ? "refused" : anyMoving ? "moving" : "static";
        string? reason = modelRefusal ?? (shapeRefusal is not null ? $"shape '{shapeRefusal.Name}': {shapeRefusal.Refusal}" : null);
        var model = new MotionModel(status, reason, tier, rig.Sources.Values.Select(s => s.Animation).ToList(), rig.Poses, motionShapes, skins, graph,
                                    options is null ? null : labels);
        if (rig.ClockClash && shapeRefusal is null && !shapes.Any(s => !s.Hidden && !s.Particle && s.Vertices.Count == 0)
            && (options?.WindAsStatic != true || !NifWind.Shapes(nif).Any())
            && !blocks.Any(b => b.GetType().Name.Contains("Constraint", StringComparison.Ordinal)))
            model = model with { ClockBox = ClockProductBox(rig) };
        Rigs.AddOrUpdate(model, rig);
        return model;
    }

    // ---------------- tier 1 ----------------
    // A block without data is a constant pose. Empty XYZ groups have no
    // rotation keys. Normalise those two encodings only here, outside S12c.
    static string? ReadTrack(List<INiObject> blocks, NiTransformInterpolator ti, string node, string owner, out NiKeyframeData? track)
    {
        int di = ti.Data?.Index ?? -1;
        track = null;
        if (di >= 0 && (di >= blocks.Count || blocks[di] is not NiKeyframeData))
            return $"The animation data on '{node}' cannot be read, so check its data link in NifSkope";
        if (di < 0 && OwnSet(ti.Transform) == default) return null;
        var kd = di < 0 ? new NiTransformData() : (NiKeyframeData)blocks[di];
        if (kd.RotationType == KeyType.XYZ_ROTATION_KEY && kd.XYZRotations is { } xyz &&
            !xyz.Any(a => a is KeyGroup<float> g && g.Keys is { Count: > 0 }))
            kd = new NiTransformData { RotationType = KeyType.LINEAR_KEY, Translations = kd.Translations, Scales = kd.Scales };
        if (KeyRefusal(kd, node, owner) is { } bad) return bad;
        if (!NifKeySource.Keyed(kd).R && OwnSet(ti.Transform).R)
        {
            var q = NifMotionKeys.FromNifly(ti.Transform.Rotation);
            if (!(q.LengthSquared() > 0 && float.IsFinite(q.LengthSquared())))
                return $"The rotation on '{node}' cannot be read, so check its interpolator in NifSkope";
        }
        track = kd;
        return null;
    }

    static string? ReadNifAnimations(MotionRig rig, List<INiObject> blocks, Dictionary<string, NiAVObject> nodeByName, MotionPlacement? placement, string trigger, bool pathHull = false)
    {
        var sequences = blocks.OfType<NiControllerSequence>().ToArray();
        // A later dictionary entry would silently discard one possible
        // playback. Check names even when a sequence has no usable tracks.
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var seq in sequences)
        {
            string name = seq.Name?.String ?? "";
            if (!names.Add(name))
                return $"Two animations in this mesh are named '{name}', so give each a different name in NifSkope";
        }
        // Only this pair has measured load poses. Different names can
        // make the same mesh load at the first entry in manager order.
        bool door = string.Equals(placement?.BaseRecordType, "DOOR", StringComparison.OrdinalIgnoreCase)
            && sequences.Length == 2 && sequences.All(s => s.CycleType == CycleType.CYCLE_CLAMP)
            && sequences.Any(s => s.Name?.String == "Open") && sequences.Any(s => s.Name?.String == "Close");
        var storedNodes = door ? new HashSet<string>(StringComparer.Ordinal) : null;
        var seqNodes = new HashSet<NiTimeController>(ReferenceEqualityComparer.Instance);
        foreach (var seq in sequences)
        {
            var src = new NifKeySource
            {
                ApplyOwn = true,
                Animation = new MotionAnimation($"seq:{seq.Name?.String}", "nif-sequence", seq.Name?.String ?? "", seq.CycleType.ToString(),
                                                seq.StartTime, seq.StopTime, null, trigger) { ExcludesStored = door, StoredNodes = storedNodes },
            };
            foreach (var cb in seq.ControlledBlocks ?? new())
            {
                if (cb.Controller?.Index is int ci && ci >= 0 && ci < blocks.Count && blocks[ci] is NiTimeController tc) seqNodes.Add(tc);
                int ii = cb.Interpolator?.Index ?? -1;
                if (ii < 0 || ii >= blocks.Count) continue;
                var interp = blocks[ii];
                string ctype = cb.ControllerType?.ToString() ?? "";
                bool transform = ctype.Contains("Transform", StringComparison.Ordinal) || ctype.Contains("Keyframe", StringComparison.Ordinal) || interp is NiTransformInterpolator;
                if (!transform) continue;
                string node = cb.NodeName?.ToString() ?? "";
                if (pathHull && interp is NiPathInterpolator spi && nodeByName.TryGetValue(node, out var spn)) { if (!rig.PathNodes.Any(x => x.Node == spn)) rig.PathNodes.Add((spn, spi)); continue; }
                if (interp is not NiTransformInterpolator ti) return $"transform interpolator {interp.GetType().Name} on '{node}' is not supported";
                if (!nodeByName.ContainsKey(node)) return $"sequence '{seq.Name?.String}' drives a node '{node}' that is not in the file";
                if (ReadTrack(blocks, ti, node, $"sequence '{seq.Name?.String}'", out var kd) is { } bad) return bad;
                if (kd is null) continue;
                if (src.Data.ContainsKey(node))
                    return $"Sequence '{seq.Name?.String}' sets '{node}' twice, so check its controlled blocks in NifSkope";
                src.Data[node] = kd;
                src.Own[node] = ti.Transform;
            }
            if (src.Data.Count > 0) rig.Sources[src.Animation.Id] = src;
        }
        // the direct controllers, in file order; the ones read before a refusal still become sources, as they did
        var direct = new List<DirectController>();
        string? DirectControllers()
        {
            foreach (var n in blocks.OfType<NiAVObject>())
            {
                int ci = n.Controller?.Index ?? -1, guard = 0;
                while (ci >= 0 && ci < blocks.Count && guard++ < 64)
                {
                    var c = blocks[ci];
                    if (c is NiTransformController tc && !seqNodes.Contains(tc) && tc.Flags?.ManagerControlled != true)
                    {
                        string node = n.Name?.String ?? "";
                        int ii = tc.Interpolator?.Index ?? -1;
                        var interp = ii >= 0 && ii < blocks.Count ? blocks[ii] : null;
                        if (pathHull && interp is NiPathInterpolator dpi) { if (!rig.PathNodes.Any(x => x.Node == n)) rig.PathNodes.Add((n, dpi)); ci = tc.NextController?.Index ?? -1; continue; }
                        if (interp is not null && interp is not NiTransformInterpolator) return $"{interp.GetType().Name} on '{node}' is not supported";
                        if (interp is NiTransformInterpolator ti)
                        {
                            if (ReadTrack(blocks, ti, node, "direct controller", out var kd) is { } bad) return bad;
                            if (kd is not null)
                            {
                                if (tc.Flags?.Active != true) return $"controller inactive: the transform controller on '{node}' is started at runtime";
                                direct.Add(new(n, node, kd, tc, ti.Transform));
                            }
                        }
                    }
                    ci = c is NiTimeController t2 ? (t2.NextController?.Index ?? -1) : -1;
                }
                if (ci >= 0) rig.IncompleteTracks = true;
            }
            return null;
        }
        var directRefusal = DirectControllers();
        var clash = AddDirectSources(rig, direct, trigger);
        if (directRefusal is not null) { rig.ClockClash = false; return directRefusal; }
        if (clash is not null) return clash;
        if (SequenceClash(rig, direct) is { } mixed) { rig.ClockClash = true; return mixed; }
        // poses
        foreach (var s in rig.Sources.Values)
        {
            rig.Poses.Add(new MotionPose($"{s.Animation.Id}@start", s.Animation.Id, s.Animation.Start, false, "files"));
            rig.Poses.Add(new MotionPose($"{s.Animation.Id}@end", s.Animation.Id, s.Animation.End, false, "files"));
        }
        var open = rig.Sources.Values.FirstOrDefault(s => s.Animation.Source == "nif-sequence" && s.Animation.Name.Equals("Open", StringComparison.OrdinalIgnoreCase) && s.Animation.Cycle == "CYCLE_CLAMP");
        var close = rig.Sources.Values.FirstOrDefault(s => s.Animation.Source == "nif-sequence" && s.Animation.Name.Equals("Close", StringComparison.OrdinalIgnoreCase) && s.Animation.Cycle == "CYCLE_CLAMP");
        // T3 and D1. Either state can load. An untouched node or
        // channel can still be at its file value in one of those states.
        if (storedNodes is not null)
            foreach (var source in rig.Sources.Values.Where(s => s.Animation.Source == "nif-sequence"))
                foreach (string node in source.Nodes)
                    if (open is not NifKeySource opening || close is not NifKeySource closing
                        || !opening.WritesAll(node) || !closing.WritesAll(node)) storedNodes.Add(node);
        // T3. A door loads with the appropriate animation's first key.
        // Keep both ends independently, even where start and end disagree.
        bool loadedOpen = door && placement!.IsOpenByDefault;
        if (open is not null)
        {
            bool closed = door && !loadedOpen;
            rig.Poses.Add(new MotionPose("closed", open.Animation.Id, open.Animation.Start, closed,
                closed ? "rest: closed (Open at start) — a script can change it at load" : "closed (Open at start)"));
            if (!loadedOpen)
                rig.Poses.Add(new MotionPose("open", open.Animation.Id, open.Animation.End, false, "open (Open at end)"));
            if (close is not null && DiffersAtEnd(rig, open, close))
                rig.Poses.Add(new MotionPose("after-close", close.Animation.Id, close.Animation.End, false, "after Close (Close at end differs from Open at start)"));
        }
        if (loadedOpen && close is not null)
            rig.Poses.Add(new MotionPose("open", close.Animation.Id, close.Animation.Start, true,
                "rest: open (Close at start) — the reference sets IsOpenByDefault and a script can change it at load"));
        return null;
    }

    /// <summary>A direct controller the reader keeps: its node, the node's name, its key data and the controller block.</summary>
    internal sealed record DirectController(NiAVObject Node, string Name, NiKeyframeData Data, NiTransformController Controller, NiQuatTransform Own);

    /// <summary>Whether two direct controllers run on one clock: the same start, stop, frequency, phase, cycle type and direction,
    /// the same time base (the flags' APP_TIME or APP_INIT: the application's time, or time from the controller's own start) and
    /// the same "compute scaled time" flag (review RS8-1-1). Both run from load, so they then pose their nodes at the same key
    /// time at every moment.</summary>
    static bool SameClock(NiTransformController a, NiTransformController b) =>
        a.StartTime == b.StartTime && a.StopTime == b.StopTime && a.Frequency == b.Frequency && a.Phase == b.Phase
        && a.Flags.CycleType == b.Flags.CycleType && a.Flags.PlayBackwards == b.Flags.PlayBackwards
        && a.Flags.AnimType == b.Flags.AnimType && a.Flags.ComputeScaledTime == b.Flags.ComputeScaledTime;

    // T2. A running loop shows the stored pose for just one rebuild
    // frame. That frame does not count as contact. A positive start or
    // delayed phase cannot be resolved from the shared clock's unknown
    // origin. Keep the conditional pose for those controllers.
    static bool RunningFromLoad(NiTransformController tc) =>
        tc.Flags.Active && tc.Flags.CycleType == CycleType.CYCLE_LOOP &&
        tc.StartTime <= 0 && tc.StopTime > tc.StartTime && tc.Frequency > 0 && tc.Phase >= 0;

    /// <summary>DIRECT CONTROLLERS BECOME SOURCES (swept finding 4, chunk S8b; Codex batch 5, C45, chunk B5-2). A direct
    /// controller runs from load, so two on one clock (<see cref="SameClock"/>) pose their parts at the same key time at every
    /// moment, and sweeping each with the other held at its stored pose shows poses that never occur and misses the ones that
    /// do: a reach of two that overlap, a shape that is closed only with both halves where they are. All the controllers on one
    /// clock, mesh-wide, whether or not their motions overlap (<see cref="MotionOverlap"/>), are therefore ONE source,
    /// <c>ctl:&lt;node&gt;+&lt;node&gt;</c> in file order at its first node's place, that poses every one of its nodes at the
    /// same key time: exact. A controller alone on its clock is its own source, <c>ctl:&lt;node&gt;</c>. Two controllers on
    /// different clocks whose motions overlap are REFUSED: the phase between two clocks is free, the files do not say which
    /// pose of one occurs with which pose of the other, and no product of the two sweeps is taken. Returns the refusal of the
    /// first overlap group in file order that runs on more than one clock (<see cref="OverlapClash"/>), or null. Controllers on
    /// different clocks that do not overlap stay separate sources, swept apart: sound for where their surfaces go, and for a
    /// closed solid only as <see cref="SweptGeometry.SolidUnknown"/> allows. A source's id is
    /// <see cref="DirectId"/> of its nodes' names, which no other list of names gives; its Name is the plain join, for people. Two
    /// controllers on one node name are refused before any source is made (<see cref="SharedName"/>), so no source takes another's
    /// place in the table and no node's keys take another's; the table and each source's keys are filled by adding only, and an
    /// entry that is already there refuses the mesh.</summary>
    static string? AddDirectSources(MotionRig rig, List<DirectController> direct, string trigger)
    {
        if (SharedName(direct) is { } shared) return shared;
        string? clash = null;
        var overlap = new MotionOverlap(rig);
        var group = Enumerable.Range(0, direct.Count).ToArray();
        int Find(int i) { while (group[i] != i) i = group[i]; return i; }
        for (int i = 0; i < direct.Count; i++)
            for (int j = i + 1; j < direct.Count; j++)
                if (overlap.Between(direct[i].Node, direct[j].Node) is not null) group[Find(j)] = Find(i);
        var groups = Enumerable.Range(0, direct.Count).GroupBy(Find).ToDictionary(g => g.Key, g => g.Select(i => direct[i]).ToList());
        for (int i = 0; i < direct.Count; i++)
        {
            var members = groups[Find(i)];
            if (clash is null && !members.All(m => SameClock(m.Controller, members[0].Controller))) clash = OverlapClash(overlap, members);
            // every controller on this one's clock, mesh-wide, in file order (itself always among them)
            var part = direct.Where(m => ReferenceEquals(m, direct[i]) || SameClock(m.Controller, direct[i].Controller)).ToList();
            if (!ReferenceEquals(part[0], direct[i])) continue;   // posed by its clock's source, made at the clock's first node
            var tc = direct[i].Controller;
            string nodes = string.Join("+", part.Select(m => m.Name));
            var src = new NifKeySource
            {
                ApplyOwn = true,
                Animation = new MotionAnimation(DirectId(part.Select(m => m.Name)), "nif-controller", nodes, tc.Flags.CycleType.ToString(), tc.StartTime, tc.StopTime, null, trigger)
                    { ExcludesStored = RunningFromLoad(tc) },
            };
            // never one entry over another: with SharedName passed and DirectId as it is, each of these is new; were one not,
            // the mesh is refused, not read with a motion lost
            bool taken = false;
            foreach (var m in part)
            {
                taken |= !src.Data.TryAdd(m.Name, m.Data);
                taken |= !src.Own.TryAdd(m.Name, m.Own);
            }
            if (taken || !rig.Sources.TryAdd(src.Animation.Id, src))
                return $"Two of this mesh's animations would both be listed as '{src.Animation.Id}', so SkyWright cannot keep them apart; give each node with a transform controller its own name in NifSkope";
        }
        rig.ClockClash = clash is not null;
        return clash;
    }

    /// <summary>THE ID OF A DIRECT SOURCE, the one owner of its form (Codex batch 5, C41; chunk B5-1): <c>ctl:</c>, then its nodes'
    /// names in file order with a plus between them, each name written with a backslash before every backslash and every plus of
    /// its own. A plus without a backslash before it is therefore always a join, never part of a name, so the id reads back as
    /// one list of names only: a node named <c>A+B</c> is <c>ctl:A\+B</c> and can no longer take the id <c>ctl:A+B</c> of the
    /// merged controllers of A and B (it did, and the merged source was lost from the table). A name with neither character is
    /// written as it is, so every such id is what it was. No reader takes an id apart.</summary>
    internal static string DirectId(IEnumerable<string> names) =>
        "ctl:" + string.Join("+", names.Select(n => n.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("+", "\\+", StringComparison.Ordinal)));

    /// <summary>The refusal when two direct controllers sit on one node name, or null: the first such pair in file order. Sources
    /// hold their keys by node name and pose every node of that name (<see cref="MotionRig.Model"/>), so two controllers on one
    /// name cannot both be read: as two sources they would share one id, and inside one merged source one's keys would take the
    /// other's place. Either way a motion was silently lost; the mesh is refused instead. With no name on two controllers, two
    /// direct sources never share an id (<see cref="DirectId"/>).</summary>
    static string? SharedName(List<DirectController> direct)
    {
        for (int i = 0; i < direct.Count; i++)
            for (int j = i + 1; j < direct.Count; j++)
            {
                if (!string.Equals(direct[i].Name, direct[j].Name, StringComparison.Ordinal)) continue;
                return ReferenceEquals(direct[i].Node, direct[j].Node)
                    ? $"Node '{direct[i].Name}' has two transform controllers of its own, so SkyWright cannot tell which of them moves it; remove one of the two in NifSkope"
                    : $"Two nodes are both named '{direct[i].Name}' and each has a transform controller of its own, and SkyWright tells a node's animation "
                    + "by the node's name, so it cannot tell which animation moves which node; give one of the two another name in NifSkope";
            }
        return null;
    }

    /// <summary>The refusal for a group of overlapping direct controllers that runs on more than one clock: one sentence naming
    /// the first two of them, in file order, that overlap (<see cref="MotionOverlap.Between"/>) and are not on one clock
    /// (<see cref="SameClock"/>). A group joined by overlap that is not on one clock always holds such a pair.</summary>
    static string? OverlapClash(MotionOverlap overlap, List<DirectController> members)
    {
        for (int i = 0; i < members.Count; i++)
            for (int j = i + 1; j < members.Count; j++)
            {
                var (a, b) = (members[i], members[j]);
                if (SameClock(a.Controller, b.Controller) || overlap.Between(a.Node, b.Node) is not { } how) continue;
                return ClashSentence(how, a.Node, a.Name, b.Node, b.Name);
            }
        return null;
    }

    /// <summary>RULE 2'S SENTENCE, the one owner of its words: two nodes whose motions overlap (<paramref name="how"/>, from
    /// <see cref="MotionOverlap.Between"/>) are moved by animations that are not posed together. One node under the other, or
    /// bones of one skinned shape, read as they always did; one node with two animations of its own (a sequence and a direct
    /// controller on the same node, chunk B5c-2) has its own opening and the same ending.</summary>
    static string ClashSentence((NiAVObject? Lower, string? Skin) how, NiAVObject a, string aName, NiAVObject b, string bName)
    {
        const string each = " and each has its own animation";
        const string end = ", and the two animations do not keep step with each other, so SkyWright cannot tell which of their poses occur together; "
                         + "check the object in game";
        if (how.Skin is not null) return $"Nodes '{aName}' and '{bName}' both move the skinned shape '{how.Skin}'" + each + end;
        if (ReferenceEquals(a, b)) return $"Node '{aName}' has two animations of its own" + end;
        var (lower, upper) = ReferenceEquals(how.Lower, a) ? (aName, bName) : (bName, aName);
        return $"Node '{lower}' sits under node '{upper}' in the mesh" + each + end;
    }

    /// <summary>RULE 2 FOR A SEQUENCE BESIDE A DIRECT CONTROLLER (review RB5b-1; chunk B5c-2): the refusal, or null. A direct
    /// controller runs from load, so whenever a sequence plays both act. Each source is sampled alone, with every node it does
    /// not drive at its stored transform, so where a node the sequence drives overlaps the controller's node
    /// (<see cref="MotionOverlap.Between"/>: one under the other, the same node, or bones of one skinned shape) the poses the
    /// two give together are in no sample, and a place they reach together read as never reached. The files do not say which
    /// pose of one occurs with which pose of the other, so the mesh is refused with rule 2's sentence
    /// (<see cref="ClashSentence"/>): the first such pair, sequences in file order, each one's nodes in its own order, the
    /// controllers in file order. A sequence and a controller whose nodes do not overlap stay separate sources, swept apart.
    /// AND FOR TWO SEQUENCES (chunk B5c-3, the owner's ruling of 2026-12-12: refuse for now). A part a stopped sequence
    /// moved is not put back where the file stores it. So a node that only ONE of two sequences drives stays where that one
    /// left it while the other plays, and where it overlaps a node the other drives, the two poses stand together in no
    /// sample: refused with the same sentence, the first such pair of sequences in file order. Two sequences that drive the
    /// same nodes are alternatives and stay answered where each poses every one of those nodes whole, so that each pose the
    /// game shows is one sequence's own sample. A node both drive is posed whole by each only where every channel one of
    /// them writes is also written by the other (<see cref="NifKeySource.PosesWhole"/>;
    /// review RB5c-1, chunk B5e-2); where the other leaves that channel unset, the node keeps there what the first
    /// sequence left, a pose in no sample, and the mesh is refused with the sentence's one-node opening.
    /// So do two whose node sets differ only by nodes that overlap nothing the other drives: the points they pose are then
    /// disjoint, each point's place is in its own sequence's samples, and solidity across them is
    /// <see cref="SweptGeometry.SweptApart"/>'s guard.</summary>
    static string? SequenceClash(MotionRig rig, List<DirectController> direct)
    {
        var overlap = new MotionOverlap(rig);
        var seqs = rig.Sources.Values.Where(s => s.Animation.Source == "nif-sequence").ToList();
        foreach (var seq in seqs)
            foreach (var name in seq.Nodes)
            {
                if (!rig.NodeByName.TryGetValue(name, out var node)) continue;
                foreach (var d in direct)
                    if (overlap.Between(node, d.Node) is { } how) return ClashSentence(how, node, name, d.Node, d.Name);
            }
        for (int i = 0; i < seqs.Count; i++)
            for (int j = i + 1; j < seqs.Count; j++)
            {
                var (a, b) = (seqs[i], seqs[j]);
                // A retained channel needs all combinations, even if its previous value had no keys.
                foreach (var n in a.Nodes)
                    if (b.Nodes.Contains(n) && a is NifKeySource ka && !ka.PosesWhole(b, n) && rig.NodeByName.TryGetValue(n, out var shared)
                        && overlap.Between(shared, shared) is not null)
                        return $"Node '{n}' can keep part of an earlier animation's pose, so check the object in game";
                // A pose-only block places a part, but gives no timing
                // evidence for overlapping tracks. Preserve the independent
                // bound when the sequences key different links of a chain.
                static bool Track(MotionSource s, string n) =>
                    s is NifKeySource k && NifKeySource.Keyed(k.Data[n]) != default;
                bool both(string na, string nb) =>
                    b.Nodes.Contains(na) && a.Nodes.Contains(nb) &&
                    (!Track(a, na) || !Track(b, nb) || Track(b, na) && Track(a, nb));
                foreach (var na in a.Nodes)
                    foreach (var nb in b.Nodes)
                    {
                        if (both(na, nb) || !rig.NodeByName.TryGetValue(na, out var x) || !rig.NodeByName.TryGetValue(nb, out var y)) continue;
                        if (overlap.Between(x, y) is { } how) return ClashSentence(how, x, na, y, nb);
                    }
            }
        return null;
    }

    static bool DiffersAtEnd(MotionRig rig, MotionSource open, MotionSource close)
    {
        foreach (var node in open.Nodes.Union(close.Nodes))
        {
            if (!rig.NodeByName.TryGetValue(node, out var n)) continue;
            var st = rig.Stored(n, false);
            var a = open.Local(node, st, open.Animation.Start); var b = close.Local(node, st, close.Animation.End);
            if (Vector3.Distance(a.T, b.T) > 1e-4f || MathF.Abs(a.S - b.S) > 1e-5f) return true;
            for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) if (MathF.Abs(a.R[i, j] - b.R[i, j]) > 1e-5f) return true;
        }
        return false;
    }

    // ---------------- tier 2 ----------------
    static string Mode(HavokClipGenerator c) => c.Mode;

    static string? ReadGraph(MotionRig rig, HavokGraph g, Func<string, byte[]?> read, string trigger, GraphOptions? go = null, List<string>? labels = null)
    {
        // binding policy (reach rules): each binding's member path decides; an unknown member refuses by name
        var widen = new Dictionary<string, string>(StringComparer.Ordinal);   // clip generator name -> "span" | "clip"
        if (go?.BindingPolicy == true && g.Bindings is { } binds)
        {
            foreach (var b in binds)
            {
                var effect = HavokBehaviour.BindingEffect(b.OwnerClass, b.MemberPath);
                if (effect is null) return $"{b.OwnerClass} '{b.Owner}' binds '{b.MemberPath}' to variable {b.VariableIndex}: not settled by the files";
                if (effect != "none" && b.OwnerClass == "hkbClipGenerator")
                    widen[b.Owner] = effect == "clip" || widen.GetValueOrDefault(b.Owner) == "clip" ? "clip" : "span";
            }
        }
        else
        {
            var bound = g.Clips.FirstOrDefault(c => c.HasVariableBinding);
            if (bound is not null) return $"clip generator '{bound.Name}' has a variable binding: its time or weight is runtime state";
        }
        HavokSkeleton? sk = null;
        if (g.Clips.Count > 0 || g.ReferencePoses is { Count: > 0 })
        {
            if (g.SkeletonPath is null || read(g.SkeletonPath) is not { } skb) return $"behaviour graph skeleton missing: {g.SkeletonPath}";
            sk = HavokAnimation.ReadSkeleton(skb);
        }
        var clipCache = new Dictionary<string, HavokClip>(StringComparer.OrdinalIgnoreCase);
        // bone -> the constant Havok scale each source holds it at (a clip by its file; the reference pose, a null clip), for the
        // blend question below
        var heldScale = new Dictionary<string, List<(string? Clip, Vector3 Scale)>>(StringComparer.Ordinal);
        void Holds(string bone, string? clipPath, Vector3 scale)
        {
            if (!heldScale.TryGetValue(bone, out var l)) heldScale[bone] = l = new();
            l.Add((clipPath, scale));
        }
        if (labels is not null && g.ClipLabels is { } cl)
            foreach (var l in cl) { string lab = "uncertified: " + l; if (!labels.Contains(lab)) labels.Add(lab); }
        foreach (var c in g.Clips)
        {
            var path = HavokBehaviour.ClipPath(g, c);
            if (!clipCache.TryGetValue(path, out var clip))
            {
                var bytes = read(path);
                if (bytes is null) return $"behaviour graph file missing: {path}";
                clip = HavokAnimation.Decode(bytes);
                if (clip.Status != "decoded")
                    return clip.ClipFault is not null ? clip.ClipSentence(path)
                         : clip.Fault is { } bad && sk is not null && bad.Track < clip.TrackToBone.Count && clip.TrackToBone[bad.Track] is var bi && bi >= 0 && bi < sk.Bones.Count
                        ? bad.Sentence(path, sk.Bones[bi]) : $"clip '{path}': {clip.Reason}";
                clipCache[path] = clip;
            }
            float end = Math.Max(0, clip.Duration - c.CropEnd), start0 = Math.Clamp(c.CropStart, 0, end);
            float start, stop;
            switch (Mode(c))
            {
                case "SINGLE_PLAY": start = Math.Clamp(Math.Max(start0, c.StartTime), start0, end); stop = end; break;
                case "LOOPING": case "PING_PONG": start = start0; stop = end; break;
                case "USER_CONTROLLED": start = stop = start0 + Math.Clamp(c.UserControlledTimeFraction, 0, 1) * (end - start0); break;
                default: return $"clip generator '{c.Name}' mode {c.Mode} is not supported";
            }
            if (widen.TryGetValue(c.Name, out var w)) { if (w == "clip") { start = 0; stop = clip.Duration; } else { start = start0; stop = end; } }
            var src = new ClipSource
            {
                Clip = clip,
                Animation = new MotionAnimation($"clip:{c.Name}", "behaviour-clip", c.Name, c.Mode, start, stop, path, trigger),
            };
            for (int k = 0; k < clip.TransformTracks; k++)
            {
                int bi = clip.TrackToBone[k];
                if (sk is null || bi < 0 || bi >= sk.Bones.Count) return $"clip '{path}' track {k} maps to no skeleton bone";
                string bone = sk.Bones[bi];
                if (!rig.NodeByName.ContainsKey(bone)) return $"clip track bone '{bone}' has no NIF node";
                // the two cases the in-game measurement of a Havok bone's pose did not show: refused, not placed (HavokBonePose)
                if (clip.ScaleChange(k) is { } changing) return HavokClip.ScaleChangeSentence(path, bone, changing);
                if (HavokBonePose.OwnScaleRefusal(rig, bone) is { } own) return own;
                src.Track[bone] = k;
                Holds(bone, path, clip.ConstantScale(k));
            }
            rig.Sources[src.Animation.Id] = src;
        }
        foreach (var rp in g.ReferencePoses ?? Array.Empty<string>())
        {
            var src = new RefPoseSource
            {
                Animation = new MotionAnimation($"ref:{rp}", "behaviour-reference-pose", rp, "REFERENCE_POSE", 0, 0, g.SkeletonPath, trigger),
            };
            for (int k = 0; k < sk!.Bones.Count && k < sk.ReferencePose.Count; k++)
                if (rig.NodeByName.ContainsKey(sk.Bones[k]))
                {
                    // the pose enters every bound that composes with it: the shared finite and rotation checks (review RS4c-2)
                    var p = sk.ReferencePose[k];
                    var (channel, fault) = !NifMotionKeys.Finite(p.Translation.X, p.Translation.Y, p.Translation.Z) ? ("Translation", "is not a finite number")
                                         : NifMotionKeys.QuaternionFault(p.Rotation) is { } rf ? ("Rotation", rf)
                                         : !NifMotionKeys.Finite(p.Scale.X, p.Scale.Y, p.Scale.Z) ? ("Scale", "is not a finite number")
                                         : ((string?)null, (string?)null);
                    if (fault is not null)
                        return $"{channel} of the reference pose of bone '{sk.Bones[k]}' in skeleton '{g.SkeletonPath}' {fault}, "
                             + "so SkyWright cannot tell where the node moves; fix or re-export the skeleton";
                    if (HavokBonePose.OwnScaleRefusal(rig, sk.Bones[k]) is { } own) return own;
                    src.Pose[sk.Bones[k]] = p;
                    Holds(sk.Bones[k], null, p.Scale);
                }
            rig.Sources[src.Animation.Id] = src;
            if (labels is not null && !labels.Contains(MeshReach.ReferencePoseLabel)) labels.Add(MeshReach.ReferencePoseLabel);
        }
        bool noTransformSource = !rig.Nif.Blocks.OfType<NiControllerSequence>().Any() && !rig.Nif.Blocks.OfType<NiTransformController>().Any();
        foreach (var sq in g.Sequences)
        {
            var seq = rig.Nif.Blocks.OfType<NiControllerSequence>().FirstOrDefault(s => s.Name?.String == sq.Sequence);
            if (seq is null && go?.MissingSequenceStoredPose == true && noTransformSource)
            {
                // the file holds no NiControllerSequence and no transform controller at all: no node can move whatever the
                // graph asks for, so the sequence plays nothing (the stored pose)
                if (labels is not null && !labels.Contains(MeshReach.MissingSequenceLabel)) labels.Add(MeshReach.MissingSequenceLabel);
                continue;
            }
            if (seq is null && go?.MissingSequenceUnion == true)
            {
                // Part 3b missingseq rule: whatever the engine does with a missing name (plays nothing, or falls back to another
                // sequence), the node poses are the stored pose or one of the file's own sequences: read them all; the caller holds
                // the stored pose too (MissingSequenceUnionLabel)
                string lab = MeshReach.MissingSequenceUnionLabel + $" ('{sq.Sequence}')";
                if (labels is not null && !labels.Contains(lab)) labels.Add(lab);
                foreach (var any in rig.Nif.Blocks.OfType<NiControllerSequence>())
                {
                    string id = $"gseq-any:{any.Name?.String}";
                    if (rig.Sources.ContainsKey(id)) continue;
                    var why = AddSequence(id, any.Name?.String ?? "", any);
                    if (why is not null) return why;
                }
                continue;
            }
            if (seq is null) return $"sequence generator '{sq.Name}' names a sequence '{sq.Sequence}' that is not in the NIF";
            var why2 = AddSequence($"gseq:{sq.Name}", sq.Sequence, seq);
            if (why2 is not null) return why2;
        }
        string? AddSequence(string id, string seqName, NiControllerSequence seq)
        {
            var src = new NifKeySource
            {
                Animation = new MotionAnimation(id, "behaviour-sequence", seqName, seq.CycleType.ToString(), seq.StartTime, seq.StopTime, null, trigger),
            };
            foreach (var cb in seq.ControlledBlocks ?? new())
            {
                int ii = cb.Interpolator?.Index ?? -1;
                if (ii < 0 || ii >= rig.Nif.Blocks.Count) continue;
                var interp = rig.Nif.Blocks[ii];
                string ctype = cb.ControllerType?.ToString() ?? "";
                string node = cb.NodeName?.ToString() ?? "";
                // S12b (review RS12-1, RS6c-4): a transform block the graph plays is read, or refused by name; never skipped (a skipped
                // block left its node at the stored pose: a false never for the render shapes and the particle model alike)
                bool transform = ctype.Contains("Transform", StringComparison.Ordinal) || ctype.Contains("Keyframe", StringComparison.Ordinal) || interp is NiTransformInterpolator;
                if (!transform) continue;
                if (interp is not NiTransformInterpolator ti) return GraphUnread(seqName, node, $"a {interp.GetType().Name}");
                if (ti.Data?.Index is int di && di >= 0 && di < rig.Nif.Blocks.Count && rig.Nif.Blocks[di] is NiKeyframeData kd)
                {
                    if (KeyRefusal(kd, $"{cb.NodeName}", $"sequence '{seqName}'") is { } bad) return bad;
                    // S12c (review RS12b-2): a channel with no keys is posed by the interpolator's own value, not the stored local
                    // (NifKeySource.Eval poses it stored): allowed only where that value is unset or the stored one. Keyed channels are
                    // the ones Eval reads keys for.
                    var (tKeyed, rKeyed, sKeyed) = NifKeySource.Keyed(kd);
                    if (rig.NodeByName.TryGetValue(node, out var kn)
                        && HeldOffStored(ti.Transform, rig.Stored(kn, false), !tKeyed, !rKeyed, !sKeyed) is { Count: > 0 } held)
                        return GraphHeld(seqName, node, string.Join(" and ", held));
                    src.Data[node] = kd;
                    src.Own[node] = ti.Transform;
                }
                else if (rig.NodeByName.TryGetValue(node, out var pn))
                {
                    if (HeldOffStored(ti.Transform, rig.Stored(pn, false), true, true, true).Count > 0)
                        return GraphHeld(seqName, node, null);
                    rig.PoseOnly.Add((node, ti.Transform));
                }
            }
            if (src.Data.Count > 0) rig.Sources[src.Animation.Id] = src;
            return null;
        }
        // Part 3b blend rule: transitions and blender children are bounded by the blend envelope (NifMotion.BlendBox), not refused
        bool blends = g.States.Count > 1 || g.Classes.Contains("hkbBlenderGenerator");
        // a blend between sources that hold one bone at different constant Havok scales changes that scale while it plays: the
        // case the in-game measurement did not show, refused by its one owner (HavokClip), with or without the blend rule
        if (blends && sk is not null)
            foreach (var bone in sk.Bones)
                if (heldScale.TryGetValue(bone, out var held) && HavokClip.BlendScaleChange(bone, held) is { } mixed) return mixed;
        if (go?.Blend == true && blends) rig.BlendActive = true;
        // 1-DOF blend rule, per driven node, over the poses every animation reaches (key/knot times and span ends)
        else if (g.States.Count > 1)
            foreach (var node in BlendCheckNodes(rig, rig.Sources.Values.SelectMany(s => s.Nodes)))
            {
                if (!rig.NodeByName.TryGetValue(node, out var n)) continue;
                var st = rig.Stored(n, false);
                var poses = new List<(Quaternion, Vector3)>();
                foreach (var s in rig.Sources.Values.Where(s => s.Nodes.Contains(node)))
                    foreach (var t in s.KeyTimes().Where(x => x >= s.Animation.Start && x <= s.Animation.End).Append(s.Animation.Start).Append(s.Animation.End))
                    {
                        var l = s.Local(node, st, t);
                        poses.Add((Quaternion.CreateFromRotationMatrix(l.R), l.T));
                    }
                if (SweptGeometry.OneDofRefusal(poses) is { } why) return $"transition blends between clips not bounded on node '{node}': {why}";
            }
        // named poses: each state's pose; the graph start state is the rest pose
        foreach (var s in g.States)
        {
            string? id = s.GeneratorKind switch { "clip" => $"clip:{s.GeneratorName}", "sequence" => $"gseq:{s.GeneratorName}", _ => null };
            if (id is null || !rig.Sources.TryGetValue(id, out var src)) continue;
            float t = src.Animation.Cycle is "SINGLE_PLAY" or "CYCLE_CLAMP" ? src.Animation.End : src.Animation.Start;
            bool rest = s.Name == g.StartStateName;
            rig.Poses.Add(new MotionPose($"state:{s.Name}", id, t, rest,
                                         rest ? "rest: graph start state — a script can send events at load" : $"state {s.Name}"));
        }
        foreach (var s in rig.Sources.Values)
        {
            rig.Poses.Add(new MotionPose($"{s.Animation.Id}@start", s.Animation.Id, s.Animation.Start, false, "files"));
            rig.Poses.Add(new MotionPose($"{s.Animation.Id}@end", s.Animation.Id, s.Animation.End, false, "files"));
        }
        return null;
    }

    // ---------------- skinning ----------------
    /// <summary>A shape's NiSkinInstance, or null when it names none that can be read. The one lookup: the skin reader and the
    /// overlap test (<see cref="MotionOverlap"/>) both read a skin through it.</summary>
    internal static NiSkinInstance? SkinInstanceOf(NifFile f, INiShape shape)
    {
        int skRef = (shape.GetType().GetProperty("SkinInstanceRef")?.GetValue(shape) as INiRef)?.Index ?? -1;
        return skRef >= 0 && skRef < f.Blocks.Count ? f.Blocks[skRef] as NiSkinInstance : null;
    }

    /// <summary>The nodes a skin instance lists as its bones, in its order; null where a reference names no node.</summary>
    internal static List<NiAVObject?> SkinBoneNodes(NifFile f, NiSkinInstance si) =>
        si.Bones.References.Select(r => r.Index >= 0 && r.Index < f.Blocks.Count ? f.Blocks[r.Index] as NiAVObject : null).ToList();

    static MotionSkin? ReadSkin(MotionRig rig, RigShape rs, bool union = false)
    {
        var b = rig.Nif.Blocks;
        if (SkinInstanceOf(rig.Nif, rs.Shape) is not { } si) { rs.Refusal = "skinned shape without a readable NiSkinInstance"; return null; }
        if (si.Data?.Index is not int di || di < 0 || b[di] is not NiSkinData sd) { rs.Refusal = "skinned shape without NiSkinData"; return null; }
        var bones = SkinBoneNodes(rig.Nif, si);
        if (bones.Any(x => x is null) || bones.Count != sd.BoneList.Count) { rs.Refusal = "skin bone list does not match its data"; return null; }
        int n = rs.Vertices.Count;
        var skin = sd.BoneList.Select(x => new NodeXf(MotionRig.Rows(x.SkinTransform.Rotation), x.SkinTransform.Scale == 0 ? 1 : x.SkinTransform.Scale, x.SkinTransform.Translation)).ToList();
        // The ordinary skin readers discard nonpositive entries. Check the
        // stored values before filtering, including both kinds of partition.
        HashSet<int>? invalid = null;
        void CheckWeight(int index, float w)
        {
            if (!float.IsFinite(w) || w < 0) (invalid ??= new()).Add(index);
        }
        var wA = Enumerable.Range(0, n).Select(_ => new List<(int, float)>()).ToArray();
        for (int bi = 0; bi < sd.BoneList.Count; bi++)
            foreach (var vw in sd.BoneList[bi].VertexWeights ?? new())
            {
                if (vw.Index >= n) continue;
                CheckWeight(vw.Index, vw.Weight);
                if (vw.Weight > 0) wA[vw.Index].Add((bi, vw.Weight));
            }
        // a pre-SSE NiSkinData may carry no vertex weights at all (HasVertexWeights off): the partition is then the only source
        bool skinDataWeights = wA.Any(x => x.Count > 0);
        List<(int, float)>[]? wB = null;
        var part = si.SkinPartition?.Index is int pi && pi >= 0 && pi < b.Count ? b[pi] as NiSkinPartition : null;
        var vds = (rs.Shape as BSTriShape)?.VertexDataSSE;
        if (part is not null)
        {
            wB = new List<(int, float)>[n];
            for (int v = 0; v < n; v++) wB[v] = new();
            if (part.Partitions.Count == 1 && vds is { } && vds.Count == n)
            {
            var pb = part.Partitions[0].Bones;
            for (int v = 0; v < n; v++)
            {
                wB[v] = new();
                for (int j = 0; j < 4; j++)
                {
                    float w = (float)vds[v].BoneWeights[j];
                    CheckWeight(v, w);
                    if (w <= 0) continue;
                    int local = vds[v].BoneIndices[j];
                    if (local >= pb.Count) { rs.Refusal = "skin partition bone index out of range"; return null; }
                    wB[v].Add((pb[local], w));
                }
            }
            }
            else
            {
                // pre-SSE partitions: per partition, vertex map (local -> shape vertex), weights and partition-local bone
                // indices per vertex (NumWeightsPerVertex each), partition bones (local -> skin bone)
                foreach (var sp in part.Partitions)
                {
                    int nv = sp.NumVertices, nw = sp.NumWeightsPerVertex;
                    if (sp.VertexMap is null || sp.VertexWeights is null || sp.BoneIndices is null || sp.Bones is null
                        || sp.VertexMap.Count < nv || sp.VertexWeights.Count < nv * nw || sp.BoneIndices.Count < nv * nw)
                    { rs.Refusal = "skin partition without vertex map, weights or bone indices"; return null; }
                    for (int j = 0; j < nv; j++)
                    {
                        int v = sp.VertexMap[j];
                        if (v >= n) { rs.Refusal = "skin partition maps a vertex outside the shape"; return null; }
                        for (int k = 0; k < nw; k++)
                        {
                            float w = sp.VertexWeights[j * nw + k];
                            CheckWeight(v, w);
                            if (w <= 0) continue;
                            int local = sp.BoneIndices[j * nw + k];
                            if (local >= sp.Bones.Count) { rs.Refusal = "skin partition bone index out of range"; return null; }
                            wB[v].Add((sp.Bones[local], w));
                        }
                    }
                }
            }
        }
        // A product must cover either reading of a drawn vertex. Refuse it
        // when even one source lies outside the measured range and allowance.
        static bool BadSum(List<(int, float)> weights) => Math.Abs(weights.Sum(x => (double)x.Item2) - 1) > 1e-3;
        bool Invalid(int v) => (uint)v >= n || invalid?.Contains(v) == true || (skinDataWeights && BadSum(wA[v])) || (wB != null && BadSum(wB[v]));
        rs.InvalidClockWeights = rig.ClockClash && rs.Triangles.Any(t => Invalid(t.V1) || Invalid(t.V2) || Invalid(t.V3));
        string authority = wB is null ? "skin-data" : "partition";
        string? reason = null;
        int differing = 0;
        bool criterion = true;
        // skin rule: only vertices a triangle references are drawn (indexed triangles), so only they can disagree
        HashSet<int>? drawn = null;
        if (union)
        {
            drawn = new HashSet<int>();
            foreach (var t in rs.Triangles) { drawn.Add(t.V1); drawn.Add(t.V2); drawn.Add(t.V3); }
            rs.DrawnOnly = true;
        }
        if (wB is not null && !skinDataWeights) reason = "skin data carries no vertex weights: the partition is the only source";
        if (wB is not null && skinDataWeights)
        {
            int noWeight = 0;
            for (int v = 0; v < n; v++)
            {
                if (drawn is not null && !drawn.Contains(v)) continue;
                var a = wA[v].GroupBy(x => x.Item1).ToDictionary(x => x.Key, x => x.Sum(y => y.Item2));
                var p = wB[v].GroupBy(x => x.Item1).ToDictionary(x => x.Key, x => x.Sum(y => y.Item2));
                bool same = a.Count == p.Count && p.All(kv => a.TryGetValue(kv.Key, out var w) && MathF.Abs(w - kv.Value) <= 2e-3f);
                if (same) continue;
                differing++;
                if (!(a.Count > 4 && p.Keys.All(a.ContainsKey))) criterion = false;
                if (a.Values.Sum() <= 0 || p.Values.Sum() <= 0) noWeight++;
            }
            if (differing > 0 && !criterion)
            {
                if (union && noWeight == 0) { authority = "partition"; rs.WeightsAlt = wA; reason = $"skin weight sources disagree on {differing} drawn vertices: posed under both"; }
                else if (union) { authority = "refused"; reason = $"skin weight sources disagree on {differing} drawn vertices, {noWeight} with no weight under one source"; rs.Refusal = reason; }
                else { authority = "refused"; reason = $"skin weight sources disagree on {differing} vertices"; rs.Refusal = reason; }
            }
        }
        rs.Bones = bones!; rs.Skin = skin; rs.Weights = authority == "partition" ? wB : wA;
        int unweighted = Enumerable.Range(0, rs.Weights!.Length).Count(v => (drawn is null || drawn.Contains(v)) && (rs.Weights[v].Count == 0 || rs.Weights[v].Sum(y => y.Item2) <= 0));
        if (unweighted > 0 && authority != "refused") { authority = "refused"; reason = $"skin: {unweighted} vertices carry no bone weight"; rs.Refusal = reason; }
        // checks at the stored transforms
        var composites = bones.Select((bn, i) => rig.Model(bn!, null, 0, false).Compose(skin[i])).ToList();
        var lo = rs.Vertices.Count > 0 ? rs.Vertices.Aggregate(new Vector3(float.MaxValue), Vector3.Min) : Vector3.Zero;
        var hi = rs.Vertices.Count > 0 ? rs.Vertices.Aggregate(new Vector3(float.MinValue), Vector3.Max) : Vector3.Zero;
        var corners = Enumerable.Range(0, 8).Select(k => new Vector3((k & 1) == 0 ? lo.X : hi.X, (k & 2) == 0 ? lo.Y : hi.Y, (k & 4) == 0 ? lo.Z : hi.Z)).ToList();
        double spread = composites.Count == 0 ? 0 : composites.Max(c => corners.Max(p => (double)Vector3.Distance(c.Apply(p), composites[0].Apply(p))));
        var shapeModel = rig.Model((NiAVObject)rs.Shape, null, 0, false);
        double bind = 0;
        if (rs.Weights is not null)
            for (int v = 0; v < n; v++)
                if ((drawn is null || drawn.Contains(v)) && rs.Weights[v].Count > 0 && rs.Weights[v].Sum(y => y.Item2) > 0)
                    bind = Math.Max(bind, Vector3.Distance(Skinned(rig, rs, v, null, 0), shapeModel.Apply(rs.Vertices[v])));
        double? diff = wB is null || !skinDataWeights ? null : differing;
        return new MotionSkin(rs.Index, spread, bind, diff, authority, reason);
    }

    internal static Vector3 Skinned(MotionRig rig, RigShape rs, int v, MotionSource? src, float t,
                                    Dictionary<NiAVObject, NodeXf>? cache = null, List<(int Bone, float W)>[]? weights = null)
    {
        var acc = Vector3.Zero; float ws = 0;
        foreach (var (bi, w) in (weights ?? rs.Weights!)[v])
        {
            var bone = rs.Bones![bi];
            NodeXf bm;
            if (cache is null || !cache.TryGetValue(bone, out bm)) { bm = rig.Model(bone, src, t, false); cache?.Add(bone, bm); }
            acc += w * bm.Apply(rs.Skin![bi].Apply(rs.Vertices[v]));
            ws += w;
        }
        return ws > 0 ? acc / ws : new Vector3(float.NaN);
    }

    internal static MotionRig RigOf(byte[] nif, MotionModel model, Func<string, byte[]?>? read)
    {
        if (Rigs.TryGetValue(model, out var r)) return r;
        var again = Read(nif, read);
        return Rigs.TryGetValue(again, out r) ? r : throw new InvalidOperationException("motion rig unavailable");
    }

    /// <summary>Pose the mesh at an animation's time (animation-local seconds).</summary>
    public static MotionPoseSoup Pose(byte[] nif, MotionModel model, string animationId, float time, VolumeGeometry geometry,
                                      Func<string, byte[]?>? read = null)
    {
        MotionPoseSoup Refuse(string why) => new("refused", why, null, null, animationId, time);
        if (model.Status == "refused") return Refuse(model.Reason ?? "refused");
        var rig = RigOf(nif, model, read);
        MotionSource? src = null;
        if (animationId != "stored" && !rig.Sources.TryGetValue(animationId, out src)) return Refuse($"no animation '{animationId}'");
        return PoseWith(rig, src, animationId, time, geometry);
    }

    /// <summary>Whether a source moves a node: the node, or one above it, is one the source poses (the root left out, as
    /// <see cref="MotionRig.Model"/> leaves it out).</summary>
    internal static bool Moves(MotionRig rig, MotionSource src, NiAVObject n) => Moves(rig, src.Nodes, n);

    static bool Moves(MotionRig rig, IReadOnlyCollection<string> nodes, NiAVObject n)
    {
        var chain = rig.Chain(n);
        for (int i = 0; i + 1 < chain.Count; i++) if (chain[i].Name?.String is { } nm && nodes.Contains(nm)) return true;
        return false;
    }

    /// <summary>Whether a source moves a shape: a rigid shape by its own node chain, a skinned one by any of its bones' chains.</summary>
    static bool MovesShape(MotionRig rig, MotionSource src, RigShape rs) => MovesShape(rig, src.Nodes, rs);

    static bool MovesShape(MotionRig rig, IReadOnlyCollection<string> nodes, RigShape rs) =>
        rs.Bones is not null && (rs.Weights is not null || rs.WeightsAlt is not null) ? rs.Bones.Any(b => b is not null && Moves(rig, nodes, b))
                                                                                      : Moves(rig, nodes, (NiAVObject)rs.Shape);

    /// <summary>Whether the solid bodies of a mesh are attached to the parts its animations move: every visible part an animation carries has a solid body carried by one of the same nodes. Null: nothing visible moves.
    /// It is read from the file's node tree; whether the game moves such a body is not.</summary>
    internal static bool? SolidFollows(byte[] nif, MotionModel model, Func<string, byte[]?>? read = null)
    {
        var rig = RigOf(nif, model, read);
        rig.Collision ??= HavokCollision.Decode(rig.Nif, includeTriangles: true);
        var driven = rig.Sources.Values.SelectMany(s => s.Nodes).ToHashSet(StringComparer.Ordinal);
        List<string> On(NiAVObject n) { var chain = rig.Chain(n); return [.. chain.Take(Math.Max(0, chain.Count - 1)).Select(x => x.Name?.String).OfType<string>().Where(driven.Contains)]; }
        var solid = rig.Collision.Bodies.Where(b => b.Solid && b.Node is not null).SelectMany(b => On(b.Node!)).ToHashSet(StringComparer.Ordinal);
        bool any = false;
        foreach (var rs in rig.Shapes.Where(s => !s.Hidden && !s.Particle && s.Triangles.Count > 0))
        {
            var by = On((NiAVObject)rs.Shape); if (by.Count == 0) continue;
            any = true; if (!by.Any(solid.Contains)) return false;
        }
        return any ? true : null;
    }

    /// <summary>Whether two sources move the same part (<see cref="PoseWith"/>'s partOf): the same shapes, or in the collision
    /// geometry the same solid bodies. Two sources that move nothing move the same part.</summary>
    internal static bool SamePart(MotionRig rig, MotionSource a, MotionSource b, VolumeGeometry geometry)
    {
        if (geometry != VolumeGeometry.Collision)
            return rig.Shapes.Where(rs => !rs.Hidden && !rs.Particle).All(rs => MovesShape(rig, a, rs) == MovesShape(rig, b, rs));
        rig.Collision ??= HavokCollision.Decode(rig.Nif, includeTriangles: true);
        return rig.Collision.Bodies.Where(body => body.Solid)
                  .All(body => (body.Node is not null && Moves(rig, a, body.Node)) == (body.Node is not null && Moves(rig, b, body.Node)));
    }

    // A clip holds the parts it drives and the still parts. At conditional
    // rest, omit the parts whose raw file pose is ruled out by measurement.
    static bool LeftOut(MotionRig rig, MotionSource? src, IReadOnlyList<MotionSource>? own, RigShape? rs, NiAVObject? bodyNode)
    {
        if (own is null || own.Count == 0) return false;
        bool DrivenBy(IReadOnlyCollection<string> nodes) =>
            rs is not null ? MovesShape(rig, nodes, rs) : bodyNode is not null && Moves(rig, nodes, bodyNode);
        bool Moved(MotionSource s) => DrivenBy(s.Nodes);
        if (src is null) return own.Any(s => s.Animation.ExcludesStored && Moved(s)
            && !(s.Animation.StoredNodes is { Count: > 0 } kept && DrivenBy(kept)));
        return own.Contains(src) && !Moved(src) && own.Any(Moved);
    }

    /// <summary>The posed soup. With <paramref name="partOf"/>, only the part that source moves (<see cref="Moves"/>): the shapes,
    /// or collision bodies, it carries; the rest of the mesh is left out. With <paramref name="own"/> (SweptGeometry.OwnParts)
    /// the soup is the source's own sample: every vertex is posed as always, and the triangles of a shape or body that another
    /// of those sources moves and this one does not are left out (<see cref="LeftOut"/>); the result says which triangles it
    /// holds (<see cref="MotionPoseSoup.Triangles"/>), or has status <c>nothing</c> when it holds none.</summary>
    internal static MotionPoseSoup PoseWith(MotionRig rig, MotionSource? src, string animationId, float time, VolumeGeometry geometry, MotionSource? partOf = null,
                                            IReadOnlyList<MotionSource>? own = null)
    {
        if (geometry == VolumeGeometry.Collision) return PoseCollision(rig, src, animationId, time, partOf, own);
        var v = new List<Vector3>(); var idx = new List<int>(); var tags = new List<string>();
        var boneCache = new Dictionary<NiAVObject, NodeXf>(ReferenceEqualityComparer.Instance);
        var kept = own is { Count: > 0 } ? new List<int>() : null;   // the triangles kept, by their number in the whole pose
        int tri = 0; bool cut = false;
        foreach (var rs in rig.Shapes)
        {
            if (rs.Hidden || rs.Particle) continue;
            if (partOf is not null && !MovesShape(rig, partOf, rs)) continue;
            if (rs.Refusal is not null) return new("refused", $"shape '{rs.Name}': {rs.Refusal}", null, null, animationId, time);
            bool keep = !LeftOut(rig, src, own, rs, null);
            cut |= !keep;
            // Bounds use all vertices, even those missing from the index
            // list. An excluded file pose must not inflate another part.
            if (!keep && own!.Any(s => s.Animation.ExcludesStored))
            {
                tri += rs.Triangles.Count * (rs.DrawnOnly && rs.WeightsAlt is not null ? 2 : 1);
                continue;
            }
            if (rs.DrawnOnly)
            {
                // skin rule: only the vertices a triangle references, posed under every weight source the rule keeps
                foreach (var t in rs.Triangles)
                    if (t.V1 >= rs.Vertices.Count || t.V2 >= rs.Vertices.Count || t.V3 >= rs.Vertices.Count)
                        return new("refused", $"shape '{rs.Name}': a triangle indexes outside its vertices", null, null, animationId, time);
                // Triangle indices are bounded above. Zero means unseen. Keep the original
                // first-use order, without allocating an index array for each triangle or
                // temporarily replacing the shared rig's weight source.
                void Draw(List<(int Bone, float W)>[]? weights)
                {
                    var map = new int[rs.Vertices.Count];
                    var rigid = weights is null ? rig.Model((NiAVObject)rs.Shape, src, time, false) : default;
                    int Vertex(int vi)
                    {
                        if (map[vi] != 0) return map[vi] - 1;
                        v.Add(weights is null ? rigid.Apply(rs.Vertices[vi]) : Skinned(rig, rs, vi, src, time, boneCache, weights));
                        map[vi] = v.Count;
                        return v.Count - 1;
                    }
                    foreach (var t in rs.Triangles)
                    {
                        // All vertices still contribute to the bounds. Only triangles owned
                        // by this animation clock can contribute a crossing.
                        int a = Vertex(t.V1), b = Vertex(t.V2), c = Vertex(t.V3);
                        if (keep) { idx.Add(a); idx.Add(b); idx.Add(c); tags.Add(rs.Tag); kept?.Add(tri); }
                        tri++;
                    }
                }
                Draw(rs.Weights);
                if (rs.WeightsAlt is not null) Draw(rs.WeightsAlt);
                continue;
            }
            int baseIdx = v.Count;
            if (rs.Weights is not null)
                for (int k = 0; k < rs.Vertices.Count; k++) v.Add(Skinned(rig, rs, k, src, time, boneCache));
            else
            {
                var xf = rig.Model((NiAVObject)rs.Shape, src, time, false);
                foreach (var p in rs.Vertices) v.Add(xf.Apply(p));
            }
            foreach (var t in rs.Triangles)
            {
                if (t.V1 >= rs.Vertices.Count || t.V2 >= rs.Vertices.Count || t.V3 >= rs.Vertices.Count)
                    return new("refused", $"shape '{rs.Name}': a triangle indexes outside its vertices", null, null, animationId, time);
                if (keep) { idx.Add(baseIdx + t.V1); idx.Add(baseIdx + t.V2); idx.Add(baseIdx + t.V3); tags.Add(rs.Tag); kept?.Add(tri); }
                tri++;
            }
        }
        if (idx.Count == 0) return tri > 0 ? new("nothing", null, null, null, animationId, time) : new("refused", "render: no visible triangles", null, null, animationId, time);
        return new("posed", null, new TriangleSoup(v.ToArray(), idx.ToArray()), tags.ToArray(), animationId, time) { Triangles = cut && kept!.Count < tri ? new HeldTriangles(kept.ToArray(), tri) : null };
    }

    static MotionPoseSoup PoseCollision(MotionRig rig, MotionSource? src, string animationId, float time, MotionSource? partOf = null,
                                        IReadOnlyList<MotionSource>? own = null)
    {
        rig.Collision ??= HavokCollision.Decode(rig.Nif, includeTriangles: true);
        var c = rig.Collision;
        float unit = HavokCollision.UnitScaleFor(c.StreamVersion);
        var v = new List<Vector3>(); var idx = new List<int>();
        var kept = own is { Count: > 0 } ? new List<int>() : null;   // as PoseWith: the triangles kept, by their number in the whole pose
        int tri = 0; bool cut = false;
        foreach (var body in c.Bodies.Where(b => b.Solid))
        {
            if (partOf is not null && (body.Node is null || !Moves(rig, partOf, body.Node))) continue;
            if (body.Unread.Count > 0) return new("refused", "collision_incomplete: a solid body has an unread shape", null, null, animationId, time);
            bool keep = !LeftOut(rig, src, own, null, body.Node);
            cut |= !keep;
            if (!keep && own!.Any(s => s.Animation.ExcludesStored))
            {
                tri += body.Indices.Count() / 3;
                continue;
            }
            var xf = body.Node is null ? NodeXf.Identity : rig.Model(body.Node, src, time, true);
            int baseIdx = v.Count, corners = 0;
            foreach (var p in body.Vertices) v.Add(xf.Apply(p * unit));
            foreach (var k in body.Indices) { if (keep) idx.Add(baseIdx + k); corners++; }
            for (int t = 0; t < corners / 3; t++, tri++) if (keep) kept?.Add(tri);
        }
        if (idx.Count == 0) return tri > 0 ? new("nothing", null, null, null, animationId, time) : new("refused", "no_solid_collision", null, null, animationId, time);
        return new("posed", null, new TriangleSoup(v.ToArray(), idx.ToArray()), Enumerable.Repeat(SurfaceMaterial.Collision, idx.Count / 3).ToArray(), animationId, time)
               { Triangles = cut && kept!.Count < tri ? new HeldTriangles(kept.ToArray(), tri) : null };
    }

    /// <summary>Part 3b (reach rule `transfer`): a graph model's transfer facts - every graph file it reads (project, character,
    /// behaviour, skeleton, each clip as the reader resolves it) with its sha256, and the stored local transform of every NIF node a
    /// clip track drives. Null when the model names no behaviour graph or the graph cannot be resolved.</summary>
    public static (IReadOnlyDictionary<string, string> Files, IReadOnlyDictionary<string, NodeLocal> DrivenLocals)? GraphFacts(byte[] nif, Func<string, byte[]?> read, GraphOptions? options = null)
    {
        NifFile f;
        try { f = Load(nif); } catch { return null; }
        var graphFile = f.Blocks.OfType<BSBehaviorGraphExtraData>().Select(b => b.BehaviourGraphFile?.ToString()).FirstOrDefault(x => !string.IsNullOrEmpty(x));
        if (graphFile is null) return null;
        var g = HavokBehaviour.Resolve(graphFile, read, options ?? new GraphOptions(true, true, true));
        if (g.Status != "read") return null;
        string Sha(string p) => read(p) is { } b ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(b)).ToLowerInvariant() : "missing";
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in new[] { g.ProjectPath, g.CharacterPath, g.BehaviourPath, g.SkeletonPath }.Where(p => p is not null)) files[p!] = Sha(p!);
        foreach (var c in g.Clips) { var p = HavokBehaviour.ClipPath(g, c); files[p] = Sha(p); }
        var locals = new Dictionary<string, NodeLocal>(StringComparer.Ordinal);
        if (g.SkeletonPath is null || read(g.SkeletonPath) is not { } skb) return (files, locals);
        var sk = HavokAnimation.ReadSkeleton(skb);
        var byName = new Dictionary<string, NiAVObject>(StringComparer.Ordinal);
        foreach (var n in f.Blocks.OfType<NiAVObject>()) if (n.Name?.String is { } nm && !byName.ContainsKey(nm)) byName[nm] = n;
        foreach (var c in g.Clips)
        {
            if (read(HavokBehaviour.ClipPath(g, c)) is not { } cb) continue;
            var clip = HavokAnimation.Decode(cb);
            if (clip.Status != "decoded") continue;
            for (int k = 0; k < clip.TransformTracks; k++)
            {
                int bi = clip.TrackToBone[k];
                if (bi < 0 || bi >= sk.Bones.Count || !byName.TryGetValue(sk.Bones[bi], out var node)) continue;
                var r = MotionRig.Rows(node.Rotation);
                locals[sk.Bones[bi]] = new NodeLocal(node.Translation, Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(r)), node.Scale);
            }
        }
        return (files, locals);
    }

    /// <summary>Pose the mesh at a named pose.</summary>
    public static MotionPoseSoup Pose(byte[] nif, MotionModel model, string poseName, VolumeGeometry geometry,
                                      Func<string, byte[]?>? read = null)
    {
        var p = poseName == "rest" ? model.Poses.FirstOrDefault(x => x.Rest) : model.Poses.FirstOrDefault(x => x.Name == poseName);
        if (p is null) return new("refused", $"no pose '{poseName}'", null, null, "", 0);
        return Pose(nif, model, p.AnimationId, p.Time, geometry, read);
    }

    /// <summary>A node's local transform at an animation's time, in NifGeometry's row sense (diagnostic and test
    /// access to the evaluator). <paramref name="animationId"/> may also be <c>nifkeys:&lt;node&gt;</c>: the node's own
    /// embedded controller keys, evaluated even on a behaviour-graph mesh (never a swept animation).</summary>
    public static (Matrix4x4 Rotation, float Scale, Vector3 Translation) NodeLocal(byte[] nif, MotionModel model, string animationId,
                                                                                  string nodeName, float time, Func<string, byte[]?>? read = null)
    {
        if (animationId.StartsWith("nifkeys:", StringComparison.Ordinal))
        {
            // Use the ordinary direct source when available. Embedded keys on
            // a behaviour graph still have their original diagnostic reading.
            if (model.Tier == "tier1" && model.Graph is null)
            {
                var direct = RigOf(nif, model, read).Sources.Values.FirstOrDefault(s =>
                    s.Animation.Source == "nif-controller" && s.Nodes.Contains(animationId[8..]));
                if (direct is not null) return NodeLocal(nif, model, direct.Animation.Id, animationId[8..], time, read);
            }
            var f = Load(nif);
            var node = f.Blocks.OfType<NiAVObject>().FirstOrDefault(n => n.Name?.String == animationId[8..])
                       ?? throw new ArgumentException($"no node '{animationId[8..]}'");
            int ci = node.Controller?.Index ?? -1, guard = 0;
            while (ci >= 0 && ci < f.Blocks.Count && guard++ < 64)
            {
                if (f.Blocks[ci] is NiTransformController tc && tc.Interpolator?.Index is int ii && ii >= 0 && f.Blocks[ii] is NiTransformInterpolator ti
                    && ti.Data?.Index is int di && di >= 0 && f.Blocks[di] is NiKeyframeData kd)
                {
                    var st = new NodeXf(MotionRig.Rows(node.Rotation), node.Scale, node.Translation);
                    var l = NifKeySource.Eval(kd, st, time);
                    return (l.R, l.S, l.T);
                }
                ci = f.Blocks[ci] is NiTimeController t2 ? (t2.NextController?.Index ?? -1) : -1;
            }
            throw new ArgumentException($"node '{animationId[8..]}' has no transform controller with keys");
        }
        var rig = RigOf(nif, model, read);
        if (!rig.Sources.TryGetValue(animationId, out var src)) throw new ArgumentException($"no animation '{animationId}'");
        if (!rig.NodeByName.TryGetValue(nodeName, out var n)) throw new ArgumentException($"no node '{nodeName}'");
        // A refused mesh can still be inspected. Never present a single
        // local as the answer when a previous writer can change it.
        if (src is NifKeySource { ApplyOwn: true } keys && model.Status == "refused" &&
            rig.Sources.Values.Any(other => !keys.PosesWhole(other, nodeName)))
            throw new InvalidOperationException(model.Reason);
        var x = src.Local(nodeName, rig.Stored(n, false), time);
        return (x.R, x.S, x.T);
    }
}
