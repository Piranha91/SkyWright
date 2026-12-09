using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using ViewProbe;

namespace Workbench;

/// <summary>Item 45: a blocked-path row's test path drawn as wide as the walker the check measures with (the route rule's
/// own walker, twice <see cref="RouteConnectivity.DefaultCapsuleRadius"/>), laid on the points the check laid on the navmesh.
/// What it says stands in the way is the check's own answer for the row (C5): the row's object tinted, and the stretch of the
/// path where the check's sweep met it marked; the app keeps no second rule of what is in the way.</summary>
internal static class RouteBand
{
    /// <summary>The band's width in units: the check's walker, side to side.</summary>
    internal static float Width => 2f * RouteConnectivity.DefaultCapsuleRadius;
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

    /// <summary>The shortest closed place marked, in units along the path: a sweep that met the object at one sample only
    /// still reads on screen.</summary>
    internal const float ClosedAtLeast = 8f;

    /// <summary>The band's triangles over the stretch where the check found the path closed (the row's <c>Closed</c>, C5),
    /// lifted a little above the band so it reads over it; at least <see cref="ClosedAtLeast"/> long, widened about its
    /// middle along the path when shorter. Empty when the row records no such place.</summary>
    internal static List<float> Closed(IReadOnlyList<Vector3>? stretch)
    {
        if (stretch is not { Count: >= 2 }) return new();
        float len = 0f;
        for (int i = 0; i + 1 < stretch.Count; i++) len += Vector2.Distance(new(stretch[i].X, stretch[i].Y), new(stretch[i + 1].X, stretch[i + 1].Y));
        var pts = stretch.ToList();
        if (len < ClosedAtLeast)
        {
            // too short to see: the same place, stretched about its middle along the path's direction there
            var (a, b) = (stretch[0], stretch[^1]);
            var d = new Vector2(b.X - a.X, b.Y - a.Y);
            if (d.LengthSquared() < 1e-6f) d = stretch.Count > 2 ? new(stretch[1].X - a.X, stretch[1].Y - a.Y) : Vector2.UnitX;
            if (d.LengthSquared() < 1e-6f) d = Vector2.UnitX;
            d = Vector2.Normalize(d) * (ClosedAtLeast / 2f);
            var mid = (a + b) / 2f;
            pts = [mid - new Vector3(d, 0), mid + new Vector3(d, 0)];
        }
        return Band(pts.Select(p => p + new Vector3(0, 0, Lift)).ToList());
    }

    /// <summary>The triangles of the object the check found in the path's way, the row's own (C5): what it reported, never a
    /// second rule of the app's. Tint-ready (Y-up); empty when the view does not draw it.</summary>
    internal static List<float> Blocker(FormKey key, IEnumerable<PickShape> shapes)
    {
        var tris = new List<float>();
        foreach (var s in shapes)
        {
            if (s.Kind != PickKind.Ref || s.Ref.RefKey != key) continue;
            for (int t = 0; t + 2 < s.Tris.Length; t += 3)
                ConflictMarks.AddTriangle(tris, s.Verts[s.Tris[t]], s.Verts[s.Tris[t + 1]], s.Verts[s.Tris[t + 2]]);
        }
        return tris;
    }
}
