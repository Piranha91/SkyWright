using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using ViewProbe;

namespace Workbench;

/// <summary>Item 45: a blocked-path row's test path drawn as wide as the walker the check measures with, and whatever stands
/// in that walker's way tinted. The width is the route rule's own walker, twice <see cref="RouteConnectivity.DefaultCapsuleRadius"/>;
/// the walker's body runs from <see cref="DetectorModel.PhysicalStep"/> above its feet (it steps over anything lower) to a
/// scale-1 humanoid's controller top, <see cref="DetectorModel.PhysicalControllerTop"/> of <see cref="DetectorModel.ScaleOneHeight"/>
/// (it walks under anything higher). The path's own points are its floor, as the check laid them on the navmesh.</summary>
internal static class RouteBand
{
    /// <summary>The band's width in units: the check's walker, side to side.</summary>
    internal static float Width => 2f * RouteConnectivity.DefaultCapsuleRadius;
    /// <summary>The walker's body above the path's floor, in units.</summary>
    internal static float BodyBottom => DetectorModel.PhysicalStep;
    internal static float BodyTop => DetectorModel.PhysicalControllerTop(DetectorModel.ScaleOneHeight);
    /// <summary>How far the band is lifted off the floor, so it does not flicker with it.</summary>
    internal const float Lift = 4f;

    /// <summary>The band's triangles (six floats a corner, Y-up, facing up) for a route of Skyrim-space points: each point
    /// offset sideways by half the width, mitred at a bend so neighbouring pieces neither overlap nor leave a gap.</summary>
    internal static List<float> Band(IReadOnlyList<Vector3> route)
    {
        var tris = new List<float>();
        if (route.Count < 2) return tris;
        float half = Width / 2f;
        Vector2 Side(int i)
        {
            Vector2 Dir(int a, int b) { var d = new Vector2(route[b].X - route[a].X, route[b].Y - route[a].Y); return d.LengthSquared() > 0 ? Vector2.Normalize(d) : Vector2.UnitX; }
            Vector2 Perp(Vector2 d) => new(-d.Y, d.X);
            if (i == 0) return Perp(Dir(0, 1)) * half;
            if (i == route.Count - 1) return Perp(Dir(i - 1, i)) * half;
            var n0 = Perp(Dir(i - 1, i)); var n1 = Perp(Dir(i, i + 1));
            var m = n0 + n1;
            if (m.LengthSquared() < 1e-6f) return n1 * half;                       // a full turn back: no mitre
            m = Vector2.Normalize(m);
            float cos = MathF.Max(Vector2.Dot(m, n1), 0.5f);                    // mitre at most twice the half-width
            return m * (half / cos);
        }
        Vector3 Y(Vector3 p, Vector2 s, float sign) => TexturedScene.YUp(new Vector3(p.X + s.X * sign, p.Y + s.Y * sign, p.Z + Lift));
        for (int i = 0; i + 1 < route.Count; i++)
        {
            var (s0, s1) = (Side(i), Side(i + 1));
            Vector3 l0 = Y(route[i], s0, 1), r0 = Y(route[i], s0, -1), l1 = Y(route[i + 1], s1, 1), r1 = Y(route[i + 1], s1, -1);
            Up(tris, l0, r0, r1); Up(tris, l0, r1, l1);
        }
        return tris;

        static void Up(List<float> into, Vector3 a, Vector3 b, Vector3 c)
        {
            if (Vector3.Cross(b - a, c - a).Y < 0) (b, c) = (c, b);
            ConflictMarks.AddTriangle(into, a, b, c);
        }
    }

    /// <summary>The triangles of the given shapes that stand in the walker's way along the route (within half the band's
    /// width of the path in plan, and reaching into the body's height above the path's floor there), tint-ready (Y-up), and
    /// the objects they belong to. Terrain is left out: the path is laid on the ground.</summary>
    internal static (List<float> Tris, List<FormKey> By) InTheWay(IReadOnlyList<Vector3> route, IEnumerable<PickShape> shapes)
    {
        var tris = new List<float>(); var by = new List<FormKey>();
        if (route.Count < 2) return (tris, by);
        float half = Width / 2f;
        var lo = route.Aggregate(Vector3.Min) - new Vector3(half, half, 0);
        var hi = route.Aggregate(Vector3.Max) + new Vector3(half, half, BodyTop);
        foreach (var s in shapes)
        {
            if (s.Kind != PickKind.Ref || s.Ref.RefKey.IsNull) continue;
            bool any = false;
            for (int t = 0; t + 2 < s.Tris.Length; t += 3)
            {
                var a = Sky(s.Verts[s.Tris[t]]); var b = Sky(s.Verts[s.Tris[t + 1]]); var c = Sky(s.Verts[s.Tris[t + 2]]);
                var tmin = Vector3.Min(a, Vector3.Min(b, c)); var tmax = Vector3.Max(a, Vector3.Max(b, c));
                if (tmax.X < lo.X || tmin.X > hi.X || tmax.Y < lo.Y || tmin.Y > hi.Y || tmax.Z < lo.Z + BodyBottom || tmin.Z > hi.Z) continue;
                if (!Blocks(route, a, b, c, tmin.Z, tmax.Z, half)) continue;
                ConflictMarks.AddTriangle(tris, s.Verts[s.Tris[t]], s.Verts[s.Tris[t + 1]], s.Verts[s.Tris[t + 2]]);
                any = true;
            }
            if (any && !by.Contains(s.Ref.RefKey)) by.Add(s.Ref.RefKey);
        }
        return (tris, by);
    }

    static Vector3 Sky(Vector3 y) => new(y.X, -y.Z, y.Y);

    /// <summary>Whether a triangle (Skyrim space) reaches into the walker's body along some piece of the route: within
    /// <paramref name="half"/> of it in plan, and its height range meeting the body's above that piece's floor.</summary>
    static bool Blocks(IReadOnlyList<Vector3> route, Vector3 a, Vector3 b, Vector3 c, float zmin, float zmax, float half)
    {
        for (int i = 0; i + 1 < route.Count; i++)
        {
            var (p, q) = (route[i], route[i + 1]);
            float floorLo = MathF.Min(p.Z, q.Z), floorHi = MathF.Max(p.Z, q.Z);
            if (zmax < floorLo + BodyBottom || zmin > floorHi + BodyTop) continue;
            if (PlanDistance(new(p.X, p.Y), new(q.X, q.Y), new(a.X, a.Y), new(b.X, b.Y), new(c.X, c.Y)) <= half) return true;
        }
        return false;
    }

    /// <summary>The plan distance between a segment and a triangle: zero when they overlap.</summary>
    internal static float PlanDistance(Vector2 p, Vector2 q, Vector2 a, Vector2 b, Vector2 c)
    {
        if (Inside(p, a, b, c) || Inside(q, a, b, c)) return 0f;
        float d = float.MaxValue;
        foreach (var (u, v) in new[] { (a, b), (b, c), (c, a) }) d = MathF.Min(d, SegSeg(p, q, u, v));
        return d;
    }

    static bool Inside(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
    {
        float Cross(Vector2 o, Vector2 x, Vector2 y) => (x.X - o.X) * (y.Y - o.Y) - (x.Y - o.Y) * (y.X - o.X);
        float d1 = Cross(a, b, p), d2 = Cross(b, c, p), d3 = Cross(c, a, p);
        bool neg = d1 < 0 || d2 < 0 || d3 < 0, pos = d1 > 0 || d2 > 0 || d3 > 0;
        return !(neg && pos);
    }

    static float SegSeg(Vector2 p, Vector2 q, Vector2 u, Vector2 v)
    {
        float Cross(Vector2 x, Vector2 y) => x.X * y.Y - x.Y * y.X;
        var r = q - p; var s = v - u; float den = Cross(r, s);
        if (MathF.Abs(den) > 1e-9f)
        {
            float t = Cross(u - p, s) / den, w = Cross(u - p, r) / den;
            if (t is >= 0 and <= 1 && w is >= 0 and <= 1) return 0f;            // they cross
        }
        return MathF.Min(MathF.Min(PointSeg(p, u, v), PointSeg(q, u, v)), MathF.Min(PointSeg(u, p, q), PointSeg(v, p, q)));
    }

    static float PointSeg(Vector2 x, Vector2 a, Vector2 b)
    {
        var ab = b - a; float l2 = ab.LengthSquared();
        float t = l2 > 0 ? Math.Clamp(Vector2.Dot(x - a, ab) / l2, 0f, 1f) : 0f;
        return Vector2.Distance(x, a + ab * t);
    }
}
