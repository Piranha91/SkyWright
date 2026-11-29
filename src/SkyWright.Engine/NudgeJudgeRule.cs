using System.Numerics;
using System.Runtime.CompilerServices;

using HousecarlCore;

namespace SkyWright.Engine;

/// <summary>A model's shape summary for the nudge (Gate F), taken from its real mesh (the model-space render soup overlapprobe
/// judges on), never from the plugin's object bounds: its distinct vertices, from which a placement's top-down footprint and
/// height range follow, and that footprint per rotation and scale (a nudge moves an object without turning it, so its outline
/// is made once and only shifted). One per model soup, cached for the process (<see cref="Of"/>).</summary>
public sealed class ShapeSummary
{
    static readonly ConditionalWeakTable<TriangleSoup, ShapeSummary> Cache = new();
    readonly Dictionary<(Vec3 Rot, float Scale), (Vector2[] Outline, float Z0, float Z1)> _turned = new();

    /// <summary>The soup's distinct vertices in model space: every placed vertex comes from one of them, so the outline of
    /// these placed is the exact convex outline of the placed soup seen from above.</summary>
    public Vector3[] Points { get; }
    public TriangleSoup Model { get; }

    ShapeSummary(TriangleSoup model) { Model = model; Points = model.Vertices.Distinct().ToArray(); }

    /// <summary>The summary of <paramref name="model"/>, made once per soup.</summary>
    public static ShapeSummary Of(TriangleSoup model) => Cache.GetValue(model, m => new ShapeSummary(m));

    /// <summary>The outline and height range of the model turned and scaled as given, not yet moved: each vertex is
    /// <c>Vector3.Transform(v * scale, RefrRotation(rot))</c>, the first half of <see cref="SpatialOverlap.TransformSoup"/>'s own
    /// transform, so adding the position gives the placed soup's very vertices.</summary>
    internal (Vector2[] Outline, float Z0, float Z1) Turned(Vec3 rot, float scale)
    {
        lock (_turned)
        {
            if (_turned.TryGetValue((rot, scale), out var t)) return t;
            var r = SpatialOverlap.RefrRotation(rot);
            var pts = new Vector2[Points.Length];
            float z0 = float.MaxValue, z1 = float.MinValue;
            for (int i = 0; i < pts.Length; i++)
            {
                var w = Vector3.Transform(Points[i] * scale, r);
                pts[i] = new Vector2(w.X, w.Y); z0 = MathF.Min(z0, w.Z); z1 = MathF.Max(z1, w.Z);
            }
            return _turned[(rot, scale)] = (Footprint.Outline2D(pts), z0, z1);
        }
    }
}

/// <summary>One placed object's footprint seen from above: the convex outline of its placed shape (counter-clockwise) and the
/// height range it spans. Two footprints apart in plan are apart in 3D, so a footprint test can only rule a pair out, never
/// say two shapes cross.</summary>
public readonly record struct Footprint(Vector2[] Outline, float ZMin, float ZMax)
{
    /// <summary>The footprint of <paramref name="summary"/> placed as a reference is (<see cref="SpatialOverlap.TransformSoup"/>'s
    /// own transform).</summary>
    public static Footprint Of(ShapeSummary summary, Vec3 pos, Vec3 rot, float scale)
    {
        // the turned outline shifted by the position: each corner is a placed vertex's X and Y up to float rounding at the
        // world's coordinates (well inside the plan margin the judge asks for)
        var (o, z0, z1) = summary.Turned(rot, scale);
        var t = new Vector2(pos.X, pos.Y);
        var outline = new Vector2[o.Length];
        for (int i = 0; i < o.Length; i++) outline[i] = o[i] + t;
        return new Footprint(outline, z0 + pos.Z, z1 + pos.Z);
    }

    /// <summary>Andrew's monotone chain: the convex outline, counter-clockwise, no repeated end point; one or two points for a
    /// shape that is a point or a segment from above.</summary>
    public static Vector2[] Outline2D(IReadOnlyList<Vector2> points)
    {
        var s = points.Distinct().OrderBy(v => v.X).ThenBy(v => v.Y).ToArray();
        if (s.Length < 3) return s;
        var h = new Vector2[2 * s.Length];
        int k = 0;
        static float Cross(Vector2 o, Vector2 a, Vector2 b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
        for (int i = 0; i < s.Length; i++) { while (k >= 2 && Cross(h[k - 2], h[k - 1], s[i]) <= 0) k--; h[k++] = s[i]; }
        for (int i = s.Length - 2, lo = k + 1; i >= 0; i--) { while (k >= lo && Cross(h[k - 2], h[k - 1], s[i]) <= 0) k--; h[k++] = s[i]; }
        return h[..(k - 1)];
    }

    /// <summary>True only when some direction in plan separates the two outlines by more than <paramref name="margin"/>: then no
    /// point of one is within <paramref name="margin"/> of the other in plan, so the shapes cannot meet at any height. Any
    /// separating direction is a proof; one not found means "not shown apart", never "crossing".</summary>
    public static bool Apart(Footprint a, Footprint b, float margin)
    {
        var p = a.Outline; var q = b.Outline;
        if (p.Length == 0 || q.Length == 0) return false;
        bool Separates(Vector2 n)
        {
            float len = n.Length();
            if (!(len > 1e-9f)) return false;
            n /= len;
            float a0 = float.MaxValue, a1 = float.MinValue, b0 = float.MaxValue, b1 = float.MinValue;
            foreach (var v in p) { var d = Vector2.Dot(v, n); a0 = MathF.Min(a0, d); a1 = MathF.Max(a1, d); }
            foreach (var v in q) { var d = Vector2.Dot(v, n); b0 = MathF.Min(b0, d); b1 = MathF.Max(b1, d); }
            return a1 + margin < b0 || b1 + margin < a0;
        }
        if (Separates(Vector2.UnitX) || Separates(Vector2.UnitY)) return true;
        foreach (var poly in new[] { p, q })
            for (int i = 0; i < poly.Length; i++)
            {
                var e = poly[(i + 1) % poly.Length] - poly[i];
                if (Separates(new Vector2(-e.Y, e.X)) || Separates(e)) return true;
            }
        return false;
    }

    /// <summary>Every point of <paramref name="inner"/> lies inside this outline (a platform or a room shell whose footprint holds
    /// the object's): a plan-only nudge can never clear it.</summary>
    public bool Holds(Footprint inner)
    {
        if (Outline.Length < 3 || inner.Outline.Length == 0) return false;
        foreach (var pt in inner.Outline)
            for (int i = 0; i < Outline.Length; i++)
            {
                var a = Outline[i]; var b = Outline[(i + 1) % Outline.Length];
                if ((b.X - a.X) * (pt.Y - a.Y) - (b.Y - a.Y) * (pt.X - a.X) < 0) return false;
            }
        return true;
    }
}

/// <summary>One placed object as the nudge judge reads it: its key, its model's summary, its pose, and (made once) its world soup,
/// bounds and footprint. Built by overlapprobe from its own candidates and by the app from the neighbourhood overlapprobe wrote,
/// so both judge the same soup at the same pose.</summary>
public sealed class NudgeShape
{
    public string Key { get; }
    public ShapeSummary Summary { get; }
    public Vec3 Pos { get; }
    public Vec3 Rot { get; }
    public float Scale { get; }
    public TriangleSoup World { get; }
    public Aabb Bounds { get; }
    public Footprint Footprint { get; }

    public NudgeShape(string key, TriangleSoup model, Vec3 pos, Vec3 rot, float scale, TriangleSoup? world = null)
    {
        Key = key; Summary = ShapeSummary.Of(model); Pos = pos; Rot = rot; Scale = scale;
        World = world ?? SpatialOverlap.TransformSoup(model, pos, rot, scale);
        Bounds = SpatialOverlap.SoupBounds(World);
        Footprint = Footprint.Of(Summary, pos, rot, scale);
    }

    public SurfaceQueryOutcome.Placed Placed => new(Summary.Model, Pos, Rot, Scale);
}

/// <summary>What the subject crosses at one place: the conflict's other object or not, every other object it crosses (with the
/// query's relation), every pair the query could not decide; and how many pairs the exact test was asked and how many the
/// footprints ruled out.</summary>
public sealed record NudgePlace(bool OtherHit, IReadOnlyList<(string Key, string Relation)> Hits, IReadOnlyList<string> Unknown, int Exact, int RuledOut)
{
    /// <summary>Gate D: which of the conflict's others it crosses (a mover with several rows has several).</summary>
    public IReadOnlyList<string> OthersHit { get; init; } = Array.Empty<string>();
}

/// <summary>A candidate's word from the nudge's quick judge: clear, or why not; what it crosses that it did not cross at home,
/// what it newly cannot decide, and what it still crosses that it crossed at home (not held against it).</summary>
public sealed record NudgeWord(bool Clear, bool OtherHit, IReadOnlyList<(string Key, string Relation)> NewCrossings, IReadOnlyList<string> NewUnknown, IReadOnlyList<string> Inherited);

/// <summary>The nudge's quick judge (Gate C's rule, its one owner since Gate F; overlapprobe <c>--nudge</c> and the app call it).
/// A place is rejected when the object there still crosses the conflict's other object, or crosses any object it did not cross
/// where the load order places it (any mod's or the base game's), or meets a pair the query cannot decide that was decided at
/// home. The pair test is <see cref="SurfaceQueryOutcome.QueryPlaced"/>, the predicate overlapprobe pairs with, called, not
/// copied. Before it, the bounds apart rule a pair out (as overlapprobe has always done). The footprints apart in plan
/// (<see cref="Footprint.Apart"/>) prove two shapes cannot cross, but a pair the query cannot decide still counts (review round
/// 2), so they no longer skip the query; they are counted (<see cref="NudgePlace.RuledOut"/>). It only chooses: nothing here
/// says "resolved" or "clear of"; the proof is the probes'.</summary>
public static class NudgeJudgeRule
{
    /// <summary>The plan gap, in units, a footprint test must show before it rules a pair out (well above the pair query's
    /// tolerance and the hull's rounding).</summary>
    public const float PlanMargin = 0.01f;
    public const double Tolerance = 1e-5;
    public const long MaxTrianglePairs = 2_000_000;
    public static readonly TimeSpan PairTimeout = TimeSpan.FromSeconds(120);

    /// <summary>What <paramref name="subject"/> crosses at <paramref name="pos"/> (its rotation and scale kept) among
    /// <paramref name="near"/>. <paramref name="prefilter"/> false skips the footprint test (for the property test only).</summary>
    public static NudgePlace At(NudgeShape subject, Vec3 pos, IReadOnlyList<NudgeShape> near, string otherKey, bool prefilter = true,
                                CancellationToken ct = default, PreparedMeshCache? prepared = null)
        => At(subject, pos, near, k => k == otherKey, prefilter, ct, prepared);

    /// <summary>Gate D: the same rule for a mover with several rows: <see cref="NudgePlace.OtherHit"/> is "crosses any of
    /// <paramref name="others"/>", and <see cref="NudgePlace.OthersHit"/> says which.</summary>
    public static NudgePlace At(NudgeShape subject, Vec3 pos, IReadOnlyList<NudgeShape> near, IReadOnlySet<string> others, bool prefilter = true,
                                CancellationToken ct = default, PreparedMeshCache? prepared = null)
        => At(subject, pos, near, others.Contains, prefilter, ct, prepared);

    static NudgePlace At(NudgeShape subject, Vec3 pos, IReadOnlyList<NudgeShape> near, Func<string, bool> isOther, bool prefilter, CancellationToken ct, PreparedMeshCache? prepared)
    {
        var world = SpatialOverlap.TransformSoup(subject.Summary.Model, pos, subject.Rot, subject.Scale);
        var bounds = SpatialOverlap.SoupBounds(world);
        var placed = new SurfaceQueryOutcome.Placed(subject.Summary.Model, pos, subject.Rot, subject.Scale);
        var plan = prefilter ? Footprint.Of(subject.Summary, pos, subject.Rot, subject.Scale) : default;
        var hits = new List<(string, string)>(); var unknown = new List<string>(); var othersHit = new List<string>();
        bool otherHit = false; int exact = 0, ruledOut = 0;
        foreach (var c in near)
        {
            ct.ThrowIfCancellationRequested();
            if (c.Key == subject.Key) continue;
            if (SpatialOverlap.BoxDistance(bounds, c.Bounds) > 1e-3f) continue;
            // Review round 2 (F4): apart in plan proves the two cannot cross, but not that the probe can decide the pair: its
            // query refuses a pair when a model it needs as a solid is not one (for example "self_intersecting_or_self_touching_mesh",
            // from a validation the query runs only for some pairs), and a pair the probe cannot decide is held against the place,
            // as the probe's own differential refuses it. Whether a pair is decidable is not known without the query, so the
            // query runs for every pair the bounds let through; the footprint now only counts the pairs it shows apart.
            if (prefilter && Footprint.Apart(plan, c.Footprint, PlanMargin)) ruledOut++; else exact++;
            var q = SurfaceQueryOutcome.QueryPlaced(world, placed, c.World, c.Placed, Tolerance, MaxTrianglePairs, PairTimeout, ct, prepared: prepared);
            if (q.Intersects == true) { if (isOther(c.Key)) { otherHit = true; othersHit.Add(c.Key); } else hits.Add((c.Key, q.SurfaceRelation)); }
            else if (q.Intersects is null) unknown.Add(c.Key);
        }
        return new NudgePlace(otherHit, hits, unknown, exact, ruledOut) { OthersHit = othersHit };
    }

    /// <summary>The word for a place against the object's own load-order place.</summary>
    public static NudgeWord Word(NudgePlace home, NudgePlace at)
    {
        var homeKeys = home.Hits.Select(h => h.Key).ToHashSet(StringComparer.Ordinal);
        var homeUnknown = home.Unknown.ToHashSet(StringComparer.Ordinal);
        var fresh = at.Hits.Where(h => !homeKeys.Contains(h.Key)).ToList();
        var freshUnknown = at.Unknown.Where(u => !homeUnknown.Contains(u)).ToList();
        var inherited = at.Hits.Where(h => homeKeys.Contains(h.Key)).Select(h => h.Key).ToList();
        return new NudgeWord(!at.OtherHit && fresh.Count == 0 && freshUnknown.Count == 0, at.OtherHit, fresh, freshUnknown, inherited);
    }
}
