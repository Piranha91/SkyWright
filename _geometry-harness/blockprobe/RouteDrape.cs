using System.Numerics;
using SkyWright.Engine;

// Item 46 (2026-12-08): the test path a route-cut row draws, laid on the navmesh. The route rule finds its path line in
// plan (RouteLine.Points) on one storey; the rows file used to give every point that storey's one height, so on a slope or
// stairs the drawn line floated or sank. Here each point takes the navmesh's height under it, and a point is added wherever
// the line crosses a triangle edge, so between two points the line lies on one triangle: it follows the ground exactly.
static class RouteDrape
{
    /// <summary>How far from the storey's height the line's first point may take its ground: the route rule's own storey
    /// tolerance (RouteConnectivity.Measure's storeyTolerance).</summary>
    public const float StoreyReach = 128f;

    /// <summary>The most the ground may rise or fall from one point of the line to the next, beyond one unit per unit of
    /// plan (a 45 degree slope): one step (DetectorModel.StepHeight). A storey is a chain of heights each within 128 u of
    /// the next, so a floor above or below can share it; this keeps the line on the ground it walks.</summary>
    public const float StepSlack = 48f;

    /// <summary>The path line <paramref name="pts"/> on the navmesh of <paramref name="index"/>, from the storey at
    /// <paramref name="storeyZ"/>; a point over no ground reachable from the last grounded point (a gap, or only another
    /// floor) takes the height between its grounded neighbours. <paramref name="on"/>, when given, gathers the navmesh
    /// records whose triangles gave the line its ground (item 61 (a), B1: the navmeshes a blocked path's row is about).</summary>
    public static List<Vector3> OnGround(NavmeshIndex index, IReadOnlyList<Vector2> pts, float storeyZ, ISet<Mutagen.Bethesda.Plugins.FormKey>? on = null)
    {
        var res = new List<Vector3>();
        if (pts.Count < 2) return res;
        float length = 0f;
        for (int s = 0; s + 1 < pts.Count; s++) length += Vector2.Distance(pts[s], pts[s + 1]);
        float zReach = StoreyReach + StepSlack + length;   // the most the line can climb or fall from its storey
        var xys = new List<Vector2>(); var zs = new List<float?>();
        float? lastZ = null; Vector2 lastXY = default;
        for (int s = 0; s + 1 < pts.Count; s++)
        {
            var p = pts[s]; var q = pts[s + 1];
            var box = new Aabb(new Vec3(MathF.Min(p.X, q.X) - 1, MathF.Min(p.Y, q.Y) - 1, storeyZ - zReach),
                               new Vec3(MathF.Max(p.X, q.X) + 1, MathF.Max(p.Y, q.Y) + 1, storeyZ + zReach), false);
            var tris = new List<(Vector3 A, Vector3 B, Vector3 C, Mutagen.Bethesda.Plugins.FormKey Nav)>();
            foreach (var h in index.Query(box))
            {
                var nav = index.NavAt(h.NavIndex); var t = nav.Triangles[h.TriangleIndex];
                var a = nav.Vertices[t.A]; var b = nav.Vertices[t.B]; var c = nav.Vertices[t.C];
                tris.Add((new Vector3(a.X, a.Y, a.Z), new Vector3(b.X, b.Y, b.Z), new Vector3(c.X, c.Y, c.Z), nav.FormKey));
            }
            var ts = new List<float> { 0f, 1f };
            foreach (var (a, b, c, _) in tris)
                foreach (var (u, v) in new[] { (a, b), (b, c), (c, a) })
                    if (Cross(p, q, new Vector2(u.X, u.Y), new Vector2(v.X, v.Y)) is { } t && t > 0f && t < 1f) ts.Add(t);
            ts.Sort();
            float prev = -1f;
            foreach (var t in ts)
            {
                if (t - prev < 1e-4f) continue;
                prev = t;
                if (s > 0 && t == 0f) continue;   // the previous segment ended here
                var xy = Vector2.Lerp(p, q, t);
                // the first ground is taken near the storey; after it, only ground reachable from the last ground point
                var (z, navOf) = lastZ is { } lz ? HeightAt(tris, xy, lz, StepSlack + Vector2.Distance(lastXY, xy)) : HeightAt(tris, xy, storeyZ, StoreyReach);
                if (z is { } found) { lastZ = found; lastXY = xy; on?.Add(navOf); }
                xys.Add(xy); zs.Add(z);
            }
        }
        // a point over no reachable ground (a gap, or where the line crosses the object's own footprint) takes the height
        // between its nearest grounded neighbours along the line; with none grounded, the storey's
        var along = new float[xys.Count];
        for (int i = 1; i < xys.Count; i++) along[i] = along[i - 1] + Vector2.Distance(xys[i - 1], xys[i]);
        for (int i = 0; i < xys.Count; i++)
        {
            float z = storeyZ;
            if (zs[i] is { } own) z = own;
            else
            {
                int lo = i - 1; while (lo >= 0 && zs[lo] is null) lo--;
                int hi = i + 1; while (hi < xys.Count && zs[hi] is null) hi++;
                if (lo >= 0 && hi < xys.Count) z = zs[lo]!.Value + (zs[hi]!.Value - zs[lo]!.Value) * (along[i] - along[lo]) / MathF.Max(1e-3f, along[hi] - along[lo]);
                else if (lo >= 0) z = zs[lo]!.Value;
                else if (hi < xys.Count) z = zs[hi]!.Value;
            }
            res.Add(new Vector3(xys[i], z));
        }
        return res;
    }

    /// <summary>The parameter along p→q where it crosses the segment u→v in plan, or null when it does not.</summary>
    static float? Cross(Vector2 p, Vector2 q, Vector2 u, Vector2 v)
    {
        var r = q - p; var s = v - u;
        float den = r.X * s.Y - r.Y * s.X;
        if (MathF.Abs(den) < 1e-9f) return null;
        var w = u - p;
        float t = (w.X * s.Y - w.Y * s.X) / den, k = (w.X * r.Y - w.Y * r.X) / den;
        return k >= 0f && k <= 1f ? t : null;
    }

    /// <summary>The height of the triangle under <paramref name="xy"/> nearest <paramref name="near"/> (the line's last
    /// height), among those within <paramref name="reach"/> of it, with the navmesh it belongs to; null when none holds the point.</summary>
    static (float? Z, Mutagen.Bethesda.Plugins.FormKey Nav) HeightAt(List<(Vector3 A, Vector3 B, Vector3 C, Mutagen.Bethesda.Plugins.FormKey Nav)> tris, Vector2 xy, float near, float reach)
    {
        float? best = null; var bestNav = Mutagen.Bethesda.Plugins.FormKey.Null;
        foreach (var (a, b, c, n) in tris)
        {
            float d = (b.Y - c.Y) * (a.X - c.X) + (c.X - b.X) * (a.Y - c.Y);
            if (MathF.Abs(d) < 1e-6f) continue;
            float l1 = ((b.Y - c.Y) * (xy.X - c.X) + (c.X - b.X) * (xy.Y - c.Y)) / d;
            float l2 = ((c.Y - a.Y) * (xy.X - c.X) + (a.X - c.X) * (xy.Y - c.Y)) / d;
            float l3 = 1f - l1 - l2;
            const float e = -1e-3f;
            if (l1 < e || l2 < e || l3 < e) continue;
            float z = l1 * a.Z + l2 * b.Z + l3 * c.Z;
            if (MathF.Abs(z - near) > reach) continue;
            if (best is null || MathF.Abs(z - near) < MathF.Abs(best.Value - near)) { best = z; bestNav = n; }
        }
        return (best, bestNav);
    }
}
