using System.Numerics;


namespace SkyWright.Engine;

// BLEND ENVELOPE (reach rule `blend`, Part 3b). Behaviour-graph transitions blend the poses of two (or more) generators. For a
// node chain that is a nonlinear set; two sound outer bounds:
//  * PRODUCT: when every driven node's poses lie on one 1-DOF family (rotation about one fixed axis with a fixed translation, or
//    translation along one line with a fixed rotation), a blend of any of them stays inside that node's family between the
//    family's extreme parameters while they span less than pi (a rotation span of pi or more is taken as the full turn, see
//    RotationFamily), so the reachable set lies in the product of the per-node intervals. The box is swept over a
//    grid of that product, each grid pose's box grown by a certified delta (the largest move any point can make between grid
//    neighbours, from the chord of the half step times the distance to the node's pivot, summed down the chain).
//  * CHORD: otherwise each node's local transform stays within angle theta and distance tau of a reference pose (a geodesic ball
//    of rotation angle below pi/2 is convex, so normalized blends stay inside it, and NifMotionBlend passes a larger cap as the
//    whole sphere; a translation ball is convex); a point's deviation
//    from its reference world position is bounded by the triangle inequality down the chain. theta >= pi uses the full sphere.
// Conventions (both functions): local transform x -> R x + T (System.Numerics Vector3.Transform with the quaternion); the
// chain is listed root first; the point is in the last link's frame; the result is in the first link's parent frame.
//
// NO REACHABLE POINT LOST TO ROUNDING (Codex batch 3, C18; chunk S15-2a, 2026-12-12). The float code rounded a growth to the
// nearest float, took differences and lengths in float and evaluated the reference point and the grid as a float chain; each
// could leave a reachable point outside the box. Every bound is now also evaluated in double from the float inputs, with the
// centre's own evaluation error added, and rounded outward once (Outward). NEVER SMALLER: each box is the union of that box
// and the float box the code returned before (the *Float functions, their bodies unchanged), so no figure shrinks.
//
// POSES ONLY NEAR A FAMILY (C18 (a); chunk S15-2b, 2026-12-12). Family accepts poses within 1e-4 rad and 1e-3 u of a family, and
// motion between samples is bounded, not on the family. Each family carries its SLACK, measured in double against the family
// member at the pose's own parameter (Measured), and the product box in double grows per link by the translation slack plus
// a chord of the angle slack times the distance to the link's pivot (SlackChord gives the chord under blends).
//
// STATUS: implemented (red at fb6de1ba).

/// <summary>A node's 1-DOF family. <c>rotation</c>: R(a) = CreateFromAxisAngle(Axis, a) * Q0, T = T0, a in [Min, Max] radians;
/// <c>translation</c>: R = Q0, T = T0 + s·Axis, s in [Min, Max]; <c>fixed</c>: R = Q0, T = T0. <c>AngleSlack</c> (radians) and
/// <c>TranslationSlack</c>: every pose of the node is within that rotation angle and that distance of a family member whose
/// parameter is inside [Min, Max] (0: the poses are on the family exactly).</summary>
public sealed record BlendFamily(string Kind, Quaternion Q0, Vector3 T0, Vector3 Axis, float Min, float Max, double AngleSlack = 0, double TranslationSlack = 0);

/// <summary>A node's reference local transform and the largest rotation angle (radians) and translation distance of any pose
/// from it.</summary>
public sealed record ChordLink(Quaternion QRef, Vector3 TRef, float MaxAngle, float MaxTranslation);

/// <summary>A chord link for the bound in double: the reference local x -> QRef (Scale x) + TRef, every pose within MaxAngle and
/// MaxTranslation of it, its scale in [ScaleLo, ScaleHi] (a constant scale: both = Scale).</summary>
internal readonly record struct ChordStep(Quaternion QRef, Vector3 TRef, double MaxAngle, double MaxTranslation, float Scale, double ScaleLo, double ScaleHi);

/// <summary>OUTWARD ROUNDING, the one owner for the blend bounds: a bound computed in double is converted to float once, away
/// from the set it bounds. A radius is a sum of non-negative terms, each double operation within 2^-53 relative, so a finished
/// radius times <see cref="Inflate"/> is an upper bound (it covers some thousands of operations).</summary>
internal static class Outward
{
    public const double Eps = 1.0 / (1L << 53);
    public const double Inflate = 1 + 1.0 / (1L << 40);
    /// <summary>The largest float at most <paramref name="v"/>.</summary>
    public static float Down(double v) { float f = (float)v; return f > v ? MathF.BitDecrement(f) : f; }
    /// <summary>The smallest float at least <paramref name="v"/>.</summary>
    public static float Up(double v) { float f = (float)v; return f < v ? MathF.BitIncrement(f) : f; }
    /// <summary>The float box holding [lo - radius, hi + radius] on every axis: the double sum is stepped outward before it is
    /// converted, so neither rounding can move a face inward.</summary>
    public static Aabb Box(V3d lo, V3d hi, double radius) => new(
        new Vec3(Down(Math.BitDecrement(lo.X - radius)), Down(Math.BitDecrement(lo.Y - radius)), Down(Math.BitDecrement(lo.Z - radius))),
        new Vec3(Up(Math.BitIncrement(hi.X + radius)), Up(Math.BitIncrement(hi.Y + radius)), Up(Math.BitIncrement(hi.Z + radius))), false);
    /// <summary>An upper bound of a rotation angle computed in double by <see cref="Qd.Angle"/> (its cancellation is about 1e-15);
    /// 0 stays 0.</summary>
    public static double PadAngle(double a) => a == 0 ? 0 : a * (1 + 1e-12) + 1e-14;
    /// <summary>An upper bound of a length or a sum of lengths computed in double.</summary>
    public static double PadLength(double l) => l * (1 + 1e-12);
}

/// <summary>A 3-vector in double (a float promotes exactly).</summary>
internal readonly record struct V3d(double X, double Y, double Z)
{
    public V3d(Vector3 v) : this(v.X, v.Y, v.Z) { }
    public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);
    public double Dot(V3d o) => X * o.X + Y * o.Y + Z * o.Z;
    public V3d Unit() { double l = Length; return new(X / l, Y / l, Z / l); }
    public static V3d operator +(V3d a, V3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static V3d operator -(V3d a, V3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static V3d operator *(V3d a, double s) => new(a.X * s, a.Y * s, a.Z * s);
    public static V3d Min(V3d a, V3d b) => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z));
    public static V3d Max(V3d a, V3d b) => new(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z));
}

/// <summary>A quaternion in double, in System.Numerics' sense: (X, Y, Z) the vector part, a * b the Hamilton product (b acts
/// first), a unit quaternion turning v to q v q*.</summary>
internal readonly record struct Qd(double X, double Y, double Z, double W)
{
    /// <summary>The float quaternion promoted and brought to unit length in double.</summary>
    public static Qd Unit(Quaternion q)
    {
        double x = q.X, y = q.Y, z = q.Z, w = q.W, l = Math.Sqrt(x * x + y * y + z * z + w * w);
        return new(x / l, y / l, z / l, w / l);
    }
    public static Qd AxisAngle(V3d unitAxis, double angle)
    {
        double s = Math.Sin(angle / 2);
        return new(unitAxis.X * s, unitAxis.Y * s, unitAxis.Z * s, Math.Cos(angle / 2));
    }
    public Qd Conjugate() => new(-X, -Y, -Z, W);
    public static Qd operator *(Qd a, Qd b) => new(
        a.W * b.X + a.X * b.W + a.Y * b.Z - a.Z * b.Y,
        a.W * b.Y - a.X * b.Z + a.Y * b.W + a.Z * b.X,
        a.W * b.Z + a.X * b.Y - a.Y * b.X + a.Z * b.W,
        a.W * b.W - a.X * b.X - a.Y * b.Y - a.Z * b.Z);
    /// <summary>v turned by this unit quaternion: v + 2 (W (u x v) + u x (u x v)), u the vector part.</summary>
    public V3d Rotate(V3d v)
    {
        double cx = Y * v.Z - Z * v.Y, cy = Z * v.X - X * v.Z, cz = X * v.Y - Y * v.X;
        double dx = Y * cz - Z * cy, dy = Z * cx - X * cz, dz = X * cy - Y * cx;
        return new(v.X + 2 * (W * cx + dx), v.Y + 2 * (W * cy + dy), v.Z + 2 * (W * cz + dz));
    }
    /// <summary>The rotation angle between two unit quaternions, 2 atan2(|vector part of a b*|, |scalar part|).</summary>
    public static double Angle(Qd a, Qd b)
    {
        var r = a * b.Conjugate();
        return 2 * Math.Atan2(Math.Sqrt(r.X * r.X + r.Y * r.Y + r.Z * r.Z), Math.Abs(r.W));
    }
}

public static class BlendEnvelope
{
    /// <summary>The 1-DOF family of a node's poses, or null (with <paramref name="why"/>) when they do not lie on one; the
    /// parameter interval spans every pose (tolerances as SweptGeometry.OneDofRefusal).</summary>
    public static BlendFamily? Family(IReadOnlyList<(Quaternion Rotation, Vector3 Translation)> poses, out string? why)
    {
        why = null;
        if (poses.Count == 0) { why = "no poses"; return null; }
        var q0 = Quaternion.Normalize(poses[0].Rotation); var t0 = poses[0].Translation;
        bool sameRot = poses.All(p => HavokClip.AngleBetween(Quaternion.Normalize(p.Rotation), q0) < 1e-4f);
        bool sameT = poses.All(p => Vector3.Distance(p.Translation, t0) < 1e-3f);
        if (sameRot && sameT) return Measured(new BlendFamily("fixed", q0, t0, Vector3.UnitZ, 0, 0), poses);
        if (sameRot)
        {
            var far = poses.OrderByDescending(p => Vector3.Distance(p.Translation, t0)).First().Translation;
            var dir = Vector3.Normalize(far - t0);
            float lo = 0, hi = 0;
            foreach (var p in poses)
            {
                var d = p.Translation - t0; float sv = Vector3.Dot(d, dir);
                if ((d - sv * dir).Length() > 1e-3f) { why = "translations do not lie on one line"; return null; }
                lo = MathF.Min(lo, sv); hi = MathF.Max(hi, sv);
            }
            return Measured(new BlendFamily("translation", q0, t0, dir, lo, hi), poses);
        }
        if (sameT)
        {
            Vector3? axis = null; var rels = new List<Quaternion>();
            foreach (var p in poses)
            {
                var rel = Quaternion.Normalize(Quaternion.Normalize(p.Rotation) * Quaternion.Conjugate(q0));
                if (rel.W < 0) rel = Quaternion.Negate(rel);
                rels.Add(rel);
                var v = new Vector3(rel.X, rel.Y, rel.Z);
                if (v.Length() < 1e-5f) continue;
                v = Vector3.Normalize(v);
                if (axis is null) { axis = v; continue; }
                if (Vector3.Cross(axis.Value, v).Length() > 1e-3f) { why = "rotations about more than one axis"; return null; }
            }
            var ax = axis!.Value; float lo = 0, hi = 0;
            foreach (var rel in rels)
            {
                float a = 2 * MathF.Atan2(Vector3.Dot(new Vector3(rel.X, rel.Y, rel.Z), ax), rel.W);
                lo = MathF.Min(lo, a); hi = MathF.Max(hi, a);
            }
            return Measured(RotationFamily(q0, t0, ax, lo, hi), poses);
        }
        why = "both rotation and translation change between poses";
        return null;
    }

    /// <summary>The family with its slack measured from the poses it was made from, in double: the largest rotation angle and the
    /// largest distance between a pose and the family member at that pose's own parameter, clamped to [Min, Max] (a fixed family:
    /// from Q0 and T0). Measured against the family as <see cref="ProductBoxSound"/> reads it (Q0 and a rotation axis brought to
    /// unit length in double). A wider interval of the same family keeps these figures.</summary>
    internal static BlendFamily Measured(BlendFamily f, IReadOnlyList<(Quaternion Rotation, Vector3 Translation)> poses)
    {
        var q0 = Qd.Unit(f.Q0); var t0 = new V3d(f.T0);
        double angle = 0, distance = 0;
        foreach (var p in poses)
        {
            var q = Qd.Unit(p.Rotation); var t = new V3d(p.Translation);
            var member = q0; var at = t0; double atError = 0;
            if (f.Kind == "rotation")
            {
                var ax = new V3d(f.Axis).Unit();
                var rel = q * q0.Conjugate();
                if (rel.W < 0) rel = new(-rel.X, -rel.Y, -rel.Z, -rel.W);
                double a = 2 * Math.Atan2(rel.X * ax.X + rel.Y * ax.Y + rel.Z * ax.Z, rel.W);
                member = Qd.AxisAngle(ax, Math.Min(Math.Max(a, f.Min), f.Max)) * q0;
            }
            else if (f.Kind == "translation")
            {
                var ax = new V3d(f.Axis);
                double s = Math.Min(Math.Max((t - t0).Dot(ax) / ax.Dot(ax), f.Min), f.Max);
                at = t0 + ax * s;
                atError = 8 * Outward.Eps * (t.Length + t0.Length + Math.Abs(s) * ax.Length);   // the member's own rounding
            }
            angle = Math.Max(angle, Qd.Angle(q, member));
            distance = Math.Max(distance, (t - at).Length + atError);
        }
        return f with { AngleSlack = Outward.PadAngle(angle), TranslationSlack = Outward.PadLength(distance) };
    }

    /// <summary>The chord a link's angle slack is worth under blends, and whether the link's rotation is then "any rotation".
    /// A fixed rotation (fixed and translation families): 2 sin(slack / 2) while the slack is under a quarter turn (a ball of
    /// rotations that small is closed under blends), else 2. A rotation family whose span plus twice the slack is under pi:
    /// 2 tan(slack / 2) / cos(span / 4) (the tube around an arc of a sphere is not convex: a blend of two poses off the arc
    /// the same way bulges further off it). Any other rotation family, a full turn with any slack included: "any rotation",
    /// chord 2 (the two-pose shortest-arc premise that would give sqrt 2 there is not proven in the code: a blend of three
    /// poses under one sign reference can cancel).</summary>
    static (double Chord, bool AnyRotation) SlackChord(BlendFamily f)
    {
        double d = Math.Abs(f.AngleSlack);
        if (d == 0) return (0, false);
        if (f.Kind == "rotation")   // a slack that is not a number fails both comparisons below and is "any rotation"
        {
            double span = (double)f.Max - f.Min;
            return span + 2 * d < Math.PI ? (Math.Min(2, 2 * Math.Tan(d / 2) / Math.Cos(span / 4)), false) : (2, true);
        }
        return (d < Math.PI / 2 ? 2 * Math.Sin(d / 2) : 2, false);
    }

    /// <summary>A rotation family over [lo, hi], or the full turn [-pi, pi] when the span is pi or more: a blend follows the shortest
    /// arc between its poses, which leaves a signed interval of pi or more across its +-pi cut (poses at +120 and -120 degrees blend
    /// through 180). An interval shorter than pi holds every shortest arc between its points.</summary>
    internal static BlendFamily RotationFamily(Quaternion q, Vector3 t, Vector3 axis, float lo, float hi) =>
        hi - lo >= MathF.PI ? new("rotation", q, t, axis, -MathF.PI, MathF.PI) : new("rotation", q, t, axis, lo, hi);

    static (Quaternion R, Vector3 T) At(BlendFamily f, float p) => f.Kind switch
    {
        "rotation" => (Quaternion.CreateFromAxisAngle(f.Axis, p) * f.Q0, f.T0),
        "translation" => (f.Q0, f.T0 + p * f.Axis),
        _ => (f.Q0, f.T0),
    };

    static float MaxTranslation(BlendFamily f) => f.Kind == "translation"
        ? MathF.Max((f.T0 + f.Min * f.Axis).Length(), (f.T0 + f.Max * f.Axis).Length()) : f.T0.Length();

    /// <summary>A box containing every position of <paramref name="point"/> over the product of the chain's family intervals,
    /// sound to within <paramref name="delta"/> (the grid is refined until the certified growth is at most delta). The union of
    /// the box evaluated in double and the float box (never smaller than before).</summary>
    public static Aabb ProductBox(IReadOnlyList<BlendFamily> chain, Vector3 point, float delta) =>
        chain.Count == 0 ? Aabb.Empty.Add(point) : ProductBoxFloat(chain, point, delta).Union(ProductBoxSound(chain, null, point, delta));

    /// <summary>The product box as it was computed before S15-2, in float: kept so that no box shrinks. Not a sound bound on its
    /// own (the top of the file says why).</summary>
    internal static Aabb ProductBoxFloat(IReadOnlyList<BlendFamily> chain, Vector3 point, float delta)
    {
        int n = chain.Count;
        if (n == 0) return Aabb.Empty.Add(point);
        // rho[i]: bound on the point's distance from link i's pivot (its position in link i's own frame)
        var rho = new double[n];
        rho[n - 1] = point.Length();
        for (int i = n - 2; i >= 0; i--) rho[i] = MaxTranslation(chain[i + 1]) + rho[i + 1];
        var steps = chain.Select(f => f.Max > f.Min ? 1 : 0).ToArray();   // a zero-range link is evaluated once
        double Move(int i)   // the largest move of the point when link i's parameter is off a grid node by half a step
        {
            var f = chain[i]; if (steps[i] == 0) return 0; double h = (f.Max - f.Min) / steps[i];
            return f.Kind switch { "rotation" => 2 * Math.Sin(Math.Min(h / 4, Math.PI / 2)) * rho[i], "translation" => h / 2 * f.Axis.Length(), _ => 0 };
        }
        double total = Enumerable.Range(0, n).Sum(Move);
        long cells = 1;
        while (total > delta)
        {
            int worst = Enumerable.Range(0, n).OrderByDescending(Move).First();
            if (cells * 2 > 4_000_000) break;   // the grid cap: the box is still sound, grown by the larger certified move
            steps[worst] *= 2; cells = steps.Aggregate(1L, (a, b) => a * (b + 1));
            total = Enumerable.Range(0, n).Sum(Move);
        }
        var box = Aabb.Empty; var idx = new int[n];
        while (true)
        {
            var x = point;
            for (int i = n - 1; i >= 0; i--)
            {
                var f = chain[i]; float p = steps[i] == 0 ? f.Min : f.Min + (f.Max - f.Min) * idx[i] / steps[i];
                var (r, t) = At(f, p); x = Vector3.Transform(x, r) + t;
            }
            box = box.Add(x);
            int k = 0;
            while (k < n && ++idx[k] > steps[k]) { idx[k] = 0; k++; }
            if (k == n) break;
        }
        float g = (float)total;
        return new Aabb(new Vec3(Dn(box.Min.X - g), Dn(box.Min.Y - g), Dn(box.Min.Z - g)), new Vec3(Upf(box.Max.X + g), Upf(box.Max.Y + g), Upf(box.Max.Z + g)), false);
    }

    /// <summary>THE PRODUCT BOX IN DOUBLE. Link i (root first) maps x -> R (s_i x) + T with s_i its constant scale
    /// (<paramref name="scales"/>, null: every scale 1) and (R, T) within the family's slack of a family member. Constant scales
    /// are folded exactly (T' = (product of the scales above) T, point' = (product of every scale) point), in double. The grid over
    /// the family intervals is evaluated in double; the box of its points grows by the grid's certified half-step move, by each
    /// link's translation slack and slack chord times rho (the family position's largest distance from the link's pivot), and by
    /// the evaluation error of a grid point; then it is rounded outward once. A rotation family that is "any rotation"
    /// (SlackChord) is held at one pose with chord 2: that is the chord bound for that link.</summary>
    internal static Aabb ProductBoxSound(IReadOnlyList<BlendFamily> chain, IReadOnlyList<float>? scales, Vector3 point, float delta)
    {
        int n = chain.Count;
        // an empty chain (the leaf is the NIF root) moves nothing: the point's own box, as the float box gives (S15-2d)
        if (n == 0) return Aabb.Empty.Add(point);
        var q0 = new Qd[n]; var t0 = new V3d[n]; var axis = new V3d[n]; var lo = new double[n]; var hi = new double[n];
        var kind = new int[n]; var slack = new double[n]; var chord = new double[n];   // kind: 0 fixed, 1 rotation, 2 translation
        double c = 1;
        for (int i = 0; i < n; i++)
        {
            var f = chain[i];
            kind[i] = f.Kind == "rotation" ? 1 : f.Kind == "translation" ? 2 : 0;
            q0[i] = Qd.Unit(f.Q0); t0[i] = new V3d(f.T0) * c;
            axis[i] = kind[i] == 2 ? new V3d(f.Axis) * c : kind[i] == 1 ? new V3d(f.Axis).Unit() : default;
            lo[i] = f.Min; hi[i] = f.Max;
            slack[i] = Math.Abs(f.TranslationSlack * c);
            (chord[i], bool any) = SlackChord(f);
            if (kind[i] == 1 && any) lo[i] = hi[i] = Math.Min(Math.Max(0, lo[i]), hi[i]);
            if (scales is not null) c *= scales[i];
        }
        var p = new V3d(point) * c;
        double MaxT(int i) => kind[i] == 2 ? Math.Max((t0[i] + axis[i] * lo[i]).Length, (t0[i] + axis[i] * hi[i]).Length) : t0[i].Length;
        // rho[i]: bound on the point's distance from link i's pivot (its position in link i's own frame)
        var rho = new double[n];
        rho[n - 1] = p.Length;
        for (int i = n - 2; i >= 0; i--) rho[i] = MaxT(i + 1) + rho[i + 1];
        var steps = Enumerable.Range(0, n).Select(i => hi[i] > lo[i] ? 1 : 0).ToArray();   // a zero-range link is evaluated once
        double Move(int i)   // the largest move of the point when link i's parameter is off a grid node by half a step
        {
            if (steps[i] == 0) return 0; double h = (hi[i] - lo[i]) / steps[i];
            return kind[i] == 1 ? 2 * Math.Sin(Math.Min(h / 4, Math.PI / 2)) * rho[i] : kind[i] == 2 ? h / 2 * axis[i].Length : 0;
        }
        double total = Enumerable.Range(0, n).Sum(Move);
        long cells = 1;
        while (total > delta)
        {
            int worst = Enumerable.Range(0, n).OrderByDescending(Move).First();
            if (cells * 2 > 4_000_000) break;   // the grid cap: the box is still sound, grown by the larger certified move
            steps[worst] *= 2; cells = steps.Aggregate(1L, (a, b) => a * (b + 1));
            total = Enumerable.Range(0, n).Sum(Move);
        }
        // a link that is not stepped has one rotation; a stepped rotation link builds its own at each grid node
        var held = new Qd[n];
        for (int i = 0; i < n; i++) held[i] = kind[i] == 1 ? Qd.AxisAngle(axis[i], lo[i]) * q0[i] : q0[i];
        var min = new V3d(double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity);
        var max = new V3d(double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity);
        var idx = new int[n];
        while (true)
        {
            var x = p;
            for (int i = n - 1; i >= 0; i--)
            {
                double a = steps[i] == 0 ? lo[i] : lo[i] + (hi[i] - lo[i]) * idx[i] / steps[i];
                var r = kind[i] == 1 && steps[i] != 0 ? Qd.AxisAngle(axis[i], a) * q0[i] : held[i];
                x = r.Rotate(x) + t0[i];
                if (kind[i] == 2) x += axis[i] * a;
            }
            min = V3d.Min(min, x); max = V3d.Max(max, x);
            int k = 0;
            while (k < n && ++idx[k] > steps[k]) { idx[k] = 0; k++; }
            if (k == n) break;
        }
        // growth: the grid's certified move, each link's slack, and the grid point's own evaluation error (each link's rotation,
        // translation and parameter are within a few 2^-53 relative; the count per link is generous, not tight)
        double growth = total, levers = 0;
        for (int i = 0; i < n; i++)
        {
            growth += slack[i] + chord[i] * rho[i];
            levers += (rho[i] + MaxT(i) + t0[i].Length) * (1 + Math.Max(Math.Abs(lo[i]), Math.Abs(hi[i])));
        }
        return Outward.Box(min, max, (growth + (256 + 8 * n) * Outward.Eps * levers) * Outward.Inflate);
    }

    static float Dn(float x) => MathF.BitDecrement(x);
    static float Upf(float x) => MathF.BitIncrement(x);

    /// <summary>A box containing every position of <paramref name="point"/> when each link deviates from its reference by at
    /// most its MaxAngle and MaxTranslation (the reference world position grown by the chord bound on every axis). The union of
    /// the box evaluated in double and the float box (never smaller than before).</summary>
    public static Aabb ChordBox(IReadOnlyList<ChordLink> chain, Vector3 point) =>
        chain.Count == 0 ? Aabb.Empty.Add(point)
        : ChordBoxFloat(chain, point).Union(ChordBoxSound(chain.Select(l => new ChordStep(l.QRef, l.TRef, l.MaxAngle, l.MaxTranslation, 1, 1, 1)).ToList(), point));

    /// <summary>The chord box as it was computed before S15-2, in float: kept so that no box shrinks. Not a sound bound on its own
    /// (its growth is rounded to nearest and its reference point is a float chain).</summary>
    internal static Aabb ChordBoxFloat(IReadOnlyList<ChordLink> chain, Vector3 point)
    {
        int n = chain.Count;
        if (n == 0) return Aabb.Empty.Add(point);
        var x = point;
        for (int i = n - 1; i >= 0; i--) x = Vector3.Transform(x, Quaternion.Normalize(chain[i].QRef)) + chain[i].TRef;
        double rho = point.Length(), dev = 0;
        for (int i = n - 1; i >= 0; i--)
        {
            if (i < n - 1) rho += chain[i + 1].TRef.Length() + chain[i + 1].MaxTranslation;
            double c = 2 * Math.Sin(Math.Min(Math.Abs(chain[i].MaxAngle), Math.PI) / 2);
            dev += chain[i].MaxTranslation + c * rho;
        }
        float g = (float)dev;
        return new Aabb(new Vec3(Dn(x.X - g), Dn(x.Y - g), Dn(x.Z - g)), new Vec3(Upf(x.X + g), Upf(x.Y + g), Upf(x.Z + g)), false);
    }

    /// <summary>THE CHORD BOX IN DOUBLE, with or without scale. With x_ref the reference position of the point in link i's frame
    /// before link i acts and d the deviation of an actual position from it, from the leaf up:
    /// d_i &lt;= tau_i + S_i d_(i+1) + (max |s - s0_i| + |s0_i| 2 sin(theta_i / 2)) |x_ref|, S_i the largest |s| (the magnitude:
    /// a range through zero is sound). The reference point is evaluated in double and its own evaluation error (a generous count
    /// per link, carried up the chain) is added to the lever arms and to the radius; the box is the reference point grown by d_0,
    /// rounded outward once.</summary>
    internal static Aabb ChordBoxSound(IReadOnlyList<ChordStep> chain, Vector3 point)
    {
        var x = new V3d(point); double d = 0, err = 0;
        for (int i = chain.Count - 1; i >= 0; i--)
        {
            var e = chain[i]; double s0 = e.Scale;
            double length = x.Length, lever = length + err;
            double sMaxAbs = Math.Max(Math.Abs(e.ScaleLo), Math.Abs(e.ScaleHi)), sDev = Math.Max(Math.Abs(e.ScaleHi - s0), Math.Abs(e.ScaleLo - s0));
            double c = 2 * Math.Sin(Math.Min(Math.Abs(e.MaxAngle), Math.PI) / 2);
            d = e.MaxTranslation + sMaxAbs * d + (sDev + Math.Abs(s0) * c) * lever;
            var next = Qd.Unit(e.QRef).Rotate(x * s0) + new V3d(e.TRef);
            err = Math.Abs(s0) * err + 128 * Outward.Eps * (Math.Abs(s0) * length + next.Length);
            x = next;
        }
        return Outward.Box(x, x, (d + err) * Outward.Inflate);
    }
}
