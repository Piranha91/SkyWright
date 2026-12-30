using System.Numerics;

namespace SkyWright.Engine;

// THE ACCESS SCENE'S COLLISION INDEX (plan 2026-12-21 interaction access, stage S1 item 2): every solid triangle of one scene in
// world space, each naming the reference that owns it and its collision layer, filed in a 2D grid of columns so the three
// questions the access checks ask touch only the triangles near them:
//
//   Segment(a, b)                 the triangles the closed segment a..b meets (an eye line, a short step);
//   Capsule(a, b, r)              the triangles within r of the segment (a body moved along a line);
//   Column(x, y, r, zLow, zHigh)  the triangles with a point within r of the vertical line through (x, y) between zLow
//                                 and zHigh (a standing body's cylinder).
//
// Each answer is the same set a brute-force pass over every triangle gives with the same predicate (AccessCollisionIndex
// .BruteForce, which the tests compare on random scenes). The index is immutable once built; queries allocate their own
// lists, so any number of threads may query one index at once.

/// <summary>One world-space collision triangle: its corners, the scene reference that owns it (an index into the scene's
/// reference list) and its collision layer by the game's name.</summary>
public readonly record struct AccessWorldTriangle(Vector3 A, Vector3 B, Vector3 C, int Owner, string Layer);

/// <summary>One answer of a query: the triangle's index in the index's list and its owner.</summary>
public readonly record struct AccessHit(int Triangle, int Owner);

public sealed class AccessCollisionIndex
{
    public const float DefaultCell = 64f;
    /// <summary>A triangle whose plan box covers more columns than this is kept in a short list every query scans, so one
    /// huge floor slab does not fill thousands of columns.</summary>
    const int MaxColumnsPerTriangle = 1024;

    readonly AccessWorldTriangle[] _t;
    readonly float _cell;
    readonly Dictionary<(int, int), int[]> _grid;
    readonly int[] _large;

    public IReadOnlyList<AccessWorldTriangle> Triangles => _t;
    public int Count => _t.Length;

    public AccessCollisionIndex(IReadOnlyList<AccessWorldTriangle> triangles, float cell = DefaultCell)
    {
        if (!(cell > 0)) throw new ArgumentOutOfRangeException(nameof(cell), "the column size must be positive");
        _t = triangles.ToArray(); _cell = cell;
        var grid = new Dictionary<(int, int), List<int>>();
        var large = new List<int>();
        for (int i = 0; i < _t.Length; i++)
        {
            var (x0, y0, x1, y1) = Columns(Min(_t[i]), Max(_t[i]), 0);
            if ((long)(x1 - x0 + 1) * (y1 - y0 + 1) > MaxColumnsPerTriangle) { large.Add(i); continue; }
            for (int x = x0; x <= x1; x++)
                for (int y = y0; y <= y1; y++)
                    (grid.TryGetValue((x, y), out var l) ? l : grid[(x, y)] = new()).Add(i);
        }
        _grid = grid.ToDictionary(p => p.Key, p => p.Value.ToArray());
        _large = large.ToArray();
    }

    /// <summary>The triangles of <paramref name="of"/> and some more after them, each under the index it would have in one list. The filing of the first is used as it is; the few more are looked at in every query.</summary>
    public AccessCollisionIndex(AccessCollisionIndex of, IReadOnlyList<AccessWorldTriangle> more)
    {
        _t = [.. of._t, .. more]; _cell = of._cell; _grid = of._grid;
        _large = [.. of._large, .. Enumerable.Range(of._t.Length, more.Count)];
    }

    static Vector3 Min(in AccessWorldTriangle t) => Vector3.Min(t.A, Vector3.Min(t.B, t.C));
    static Vector3 Max(in AccessWorldTriangle t) => Vector3.Max(t.A, Vector3.Max(t.B, t.C));

    (int, int, int, int) Columns(Vector3 min, Vector3 max, float pad) =>
        ((int)MathF.Floor((min.X - pad) / _cell), (int)MathF.Floor((min.Y - pad) / _cell),
         (int)MathF.Floor((max.X + pad) / _cell), (int)MathF.Floor((max.Y + pad) / _cell));

    /// <summary>Every triangle that could meet a query whose plan box is min..max grown by pad: each once.</summary>
    IEnumerable<int> Candidates(Vector3 min, Vector3 max, float pad)
    {
        var (x0, y0, x1, y1) = Columns(min, max, pad);
        var seen = new HashSet<int>();
        foreach (var i in _large) if (seen.Add(i)) yield return i;
        if ((long)(x1 - x0 + 1) * (y1 - y0 + 1) > 4L * _grid.Count + 16)
        {
            // a query wider than the whole filing: scan the filing instead of the empty columns
            foreach (var l in _grid.Values) foreach (var i in l) if (seen.Add(i)) yield return i;
            yield break;
        }
        for (int x = x0; x <= x1; x++)
            for (int y = y0; y <= y1; y++)
                if (_grid.TryGetValue((x, y), out var l))
                    foreach (var i in l) if (seen.Add(i)) yield return i;
    }

    public List<AccessHit> Segment(Vector3 a, Vector3 b) =>
        Collect(Vector3.Min(a, b), Vector3.Max(a, b), 0, t => SegmentMeets(a, b, t));

    public List<AccessHit> Capsule(Vector3 a, Vector3 b, float radius)
    {
        if (!(radius >= 0)) throw new ArgumentOutOfRangeException(nameof(radius), "a capsule radius cannot be negative");
        return Collect(Vector3.Min(a, b), Vector3.Max(a, b), radius, t => SegmentTriangleDistanceSq(a, b, t) <= radius * radius);
    }

    public List<AccessHit> Column(float x, float y, float radius, float zLow, float zHigh)
    {
        if (!(radius >= 0) || !(zHigh >= zLow)) throw new ArgumentOutOfRangeException(nameof(radius), "a column needs a radius of zero or more and zLow at or below zHigh");
        return Collect(new Vector3(x, y, zLow), new Vector3(x, y, zHigh), radius, t => ColumnMeets(x, y, radius, zLow, zHigh, t));
    }

    /// <summary>The triangles with a point with z in zLow..zHigh within <paramref name="radius"/> on the plan of the segment
    /// <paramref name="a"/>..<paramref name="b"/>: the vertical sheet a body passes through moving along a line (a column when
    /// a and b are one point).</summary>
    public List<AccessHit> Sheet(Vector2 a, Vector2 b, float radius, float zLow, float zHigh)
    {
        if (!(radius >= 0) || !(zHigh >= zLow)) throw new ArgumentOutOfRangeException(nameof(radius), "a sheet needs a radius of zero or more and zLow at or below zHigh");
        return Collect(new Vector3(Vector2.Min(a, b), zLow), new Vector3(Vector2.Max(a, b), zHigh), radius, t => SheetMeets(a, b, radius, zLow, zHigh, t));
    }

    List<AccessHit> Collect(Vector3 min, Vector3 max, float pad, Func<AccessWorldTriangle, bool> test)
    {
        var hits = new List<AccessHit>();
        foreach (var i in Candidates(min, max, pad))
        {
            var t = _t[i];
            var tmin = Min(t); var tmax = Max(t);
            if (tmax.X < min.X - pad || tmin.X > max.X + pad || tmax.Y < min.Y - pad || tmin.Y > max.Y + pad || tmax.Z < min.Z - pad || tmin.Z > max.Z + pad) continue;
            if (test(t)) hits.Add(new AccessHit(i, t.Owner));
        }
        hits.Sort((p, q) => p.Triangle.CompareTo(q.Triangle));
        return hits;
    }

    /// <summary>The same three questions answered over every triangle with no filing: the oracle the tests hold the index to.</summary>
    public static class BruteForce
    {
        public static List<AccessHit> Segment(IReadOnlyList<AccessWorldTriangle> t, Vector3 a, Vector3 b) =>
            All(t, x => SegmentMeets(a, b, x));
        public static List<AccessHit> Capsule(IReadOnlyList<AccessWorldTriangle> t, Vector3 a, Vector3 b, float r) =>
            All(t, x => SegmentTriangleDistanceSq(a, b, x) <= r * r);
        public static List<AccessHit> Column(IReadOnlyList<AccessWorldTriangle> t, float x, float y, float r, float zLow, float zHigh) =>
            All(t, tri => ColumnMeets(x, y, r, zLow, zHigh, tri));
        public static List<AccessHit> Sheet(IReadOnlyList<AccessWorldTriangle> t, Vector2 a, Vector2 b, float r, float zLow, float zHigh) =>
            All(t, tri => SheetMeets(a, b, r, zLow, zHigh, tri));
        static List<AccessHit> All(IReadOnlyList<AccessWorldTriangle> t, Func<AccessWorldTriangle, bool> test)
        {
            var hits = new List<AccessHit>();
            for (int i = 0; i < t.Count; i++) if (test(t[i])) hits.Add(new AccessHit(i, t[i].Owner));
            return hits;
        }
    }

    // ---- geometry (shared by the index and the brute force, so they answer the same predicate) ----------------------------

    /// <summary>Does the closed segment meet the closed triangle? Coplanar contact counts (as a distance of zero).</summary>
    public static bool SegmentMeets(Vector3 a, Vector3 b, in AccessWorldTriangle t) => SegmentTriangleDistanceSq(a, b, t) <= 1e-8f;

    /// <summary>Squared distance between a segment and a triangle: zero when the segment crosses the triangle, else the least
    /// of the segment's ends to the triangle and the triangle's edges to the segment.</summary>
    public static float SegmentTriangleDistanceSq(Vector3 a, Vector3 b, in AccessWorldTriangle t)
    {
        if (Crosses(a, b, t.A, t.B, t.C)) return 0;
        float d = MathF.Min(PointTriangleDistanceSq(a, t.A, t.B, t.C), PointTriangleDistanceSq(b, t.A, t.B, t.C));
        d = MathF.Min(d, SegmentSegmentDistanceSq(a, b, t.A, t.B));
        d = MathF.Min(d, SegmentSegmentDistanceSq(a, b, t.B, t.C));
        return MathF.Min(d, SegmentSegmentDistanceSq(a, b, t.C, t.A));
    }

    /// <summary>Does the segment pass through the triangle's interior (Möller–Trumbore, closed segment)?</summary>
    static bool Crosses(Vector3 a, Vector3 b, Vector3 p0, Vector3 p1, Vector3 p2)
    {
        var d = b - a; var e1 = p1 - p0; var e2 = p2 - p0;
        var h = Vector3.Cross(d, e2); float det = Vector3.Dot(e1, h);
        if (MathF.Abs(det) < 1e-12f) return false;               // parallel: the distance terms decide
        float inv = 1 / det; var s = a - p0;
        float u = Vector3.Dot(s, h) * inv; if (u < 0 || u > 1) return false;
        var q = Vector3.Cross(s, e1);
        float v = Vector3.Dot(d, q) * inv; if (v < 0 || u + v > 1) return false;
        float tt = Vector3.Dot(e2, q) * inv;
        return tt >= 0 && tt <= 1;
    }

    /// <summary>Squared distance from a point to a triangle (Ericson, Real-Time Collision Detection 5.1.5).</summary>
    public static float PointTriangleDistanceSq(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        var ab = b - a; var ac = c - a; var ap = p - a;
        float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0) return ap.LengthSquared();
        var bp = p - b; float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3) return bp.LengthSquared();
        float vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0) { float v = d1 / (d1 - d3); return (p - (a + v * ab)).LengthSquared(); }
        var cp = p - c; float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6) return cp.LengthSquared();
        float vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0) { float w = d2 / (d2 - d6); return (p - (a + w * ac)).LengthSquared(); }
        float va = d3 * d6 - d5 * d4;
        if (va <= 0 && (d4 - d3) >= 0 && (d5 - d6) >= 0) { float w = (d4 - d3) / ((d4 - d3) + (d5 - d6)); return (p - (b + w * (c - b))).LengthSquared(); }
        float denom = 1 / (va + vb + vc); float vv = vb * denom, ww = vc * denom;
        return (p - (a + ab * vv + ac * ww)).LengthSquared();
    }

    /// <summary>Squared distance between two segments (Ericson 5.1.9).</summary>
    public static float SegmentSegmentDistanceSq(Vector3 p1, Vector3 q1, Vector3 p2, Vector3 q2)
    {
        var d1 = q1 - p1; var d2 = q2 - p2; var r = p1 - p2;
        float a = d1.LengthSquared(), e = d2.LengthSquared(), f = Vector3.Dot(d2, r);
        float s, t;
        if (a <= 1e-12f && e <= 1e-12f) return r.LengthSquared();
        if (a <= 1e-12f) { s = 0; t = Math.Clamp(f / e, 0, 1); }
        else
        {
            float c = Vector3.Dot(d1, r);
            if (e <= 1e-12f) { t = 0; s = Math.Clamp(-c / a, 0, 1); }
            else
            {
                float b = Vector3.Dot(d1, d2), denom = a * e - b * b;
                s = denom > 1e-12f ? Math.Clamp((b * f - c * e) / denom, 0, 1) : 0;
                t = (b * s + f) / e;
                if (t < 0) { t = 0; s = Math.Clamp(-c / a, 0, 1); }
                else if (t > 1) { t = 1; s = Math.Clamp((b - c) / a, 0, 1); }
            }
        }
        return (p1 + d1 * s - (p2 + d2 * t)).LengthSquared();
    }

    /// <summary>Does the triangle have a point with z in zLow..zHigh within <paramref name="r"/> of (x, y) on the plan? The
    /// triangle is clipped to the height band and the plan distance taken to what is left.</summary>
    public static bool ColumnMeets(float x, float y, float r, float zLow, float zHigh, in AccessWorldTriangle t)
    {
        Span<Vector3> buf1 = stackalloc Vector3[8], buf2 = stackalloc Vector3[8];
        buf1[0] = t.A; buf1[1] = t.B; buf1[2] = t.C;
        int n = Clip(buf1, 3, buf2, zLow, keepAbove: true);
        n = Clip(buf2, n, buf1, zHigh, keepAbove: false);
        if (n == 0) return false;
        var p = new Vector2(x, y);
        if (n >= 3 && InsidePlan(buf1[..n], p)) return true;
        float best = float.MaxValue;
        for (int i = 0; i < n; i++)
        {
            var a = new Vector2(buf1[i].X, buf1[i].Y); var b = new Vector2(buf1[(i + 1) % n].X, buf1[(i + 1) % n].Y);
            best = MathF.Min(best, PointSegmentDistanceSq2(p, a, b));
        }
        return best <= r * r;
    }

    /// <summary>Does the triangle have a point with z in zLow..zHigh within <paramref name="r"/> on the plan of the segment
    /// a..b? The triangle is clipped to the height band and the plan distance taken from what is left to the segment.</summary>
    public static bool SheetMeets(Vector2 a, Vector2 b, float r, float zLow, float zHigh, in AccessWorldTriangle t)
    {
        Span<Vector3> buf1 = stackalloc Vector3[8], buf2 = stackalloc Vector3[8];
        buf1[0] = t.A; buf1[1] = t.B; buf1[2] = t.C;
        int n = Clip(buf1, 3, buf2, zLow, keepAbove: true);
        n = Clip(buf2, n, buf1, zHigh, keepAbove: false);
        if (n == 0) return false;
        if (n >= 3 && (InsidePlan(buf1[..n], a) || InsidePlan(buf1[..n], b))) return true;
        var a3 = new Vector3(a, 0); var b3 = new Vector3(b, 0);
        float best = float.MaxValue;
        for (int i = 0; i < n; i++)
        {
            var p = buf1[i] with { Z = 0 }; var q = buf1[(i + 1) % n] with { Z = 0 };
            best = MathF.Min(best, SegmentSegmentDistanceSq(a3, b3, p, q));
        }
        return best <= r * r;
    }

    static int Clip(ReadOnlySpan<Vector3> src, int n, Span<Vector3> dst, float z, bool keepAbove)
    {
        int m = 0;
        for (int i = 0; i < n; i++)
        {
            var a = src[i]; var b = src[(i + 1) % n];
            bool ina = keepAbove ? a.Z >= z : a.Z <= z, inb = keepAbove ? b.Z >= z : b.Z <= z;
            if (ina) dst[m++] = a;
            if (ina != inb) { float f = (z - a.Z) / (b.Z - a.Z); dst[m++] = a + (b - a) * f; }
        }
        return m;
    }

    static bool InsidePlan(ReadOnlySpan<Vector3> poly, Vector2 p)
    {
        bool pos = false, neg = false;
        for (int i = 0; i < poly.Length; i++)
        {
            var a = poly[i]; var b = poly[(i + 1) % poly.Length];
            float s = (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);
            if (s > 1e-6f) pos = true; else if (s < -1e-6f) neg = true;
        }
        // a polygon seen edge-on (a vertical wall) has no plan interior: only its edges' distance counts
        float area = 0;
        for (int i = 0; i < poly.Length; i++) { var a = poly[i]; var b = poly[(i + 1) % poly.Length]; area += a.X * b.Y - b.X * a.Y; }
        return MathF.Abs(area) > 1e-6f && !(pos && neg);
    }

    static float PointSegmentDistanceSq2(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a; float l = ab.LengthSquared();
        float t = l <= 1e-12f ? 0 : Math.Clamp(Vector2.Dot(p - a, ab) / l, 0, 1);
        return (p - (a + ab * t)).LengthSquared();
    }
}
