using System.Numerics;
using SkyWright.Engine;

namespace ViewProbe;

/// <summary>Item 51 (C1): how far a ref can be lowered straight down before any part of it first touches another ref's
/// surface. Two triangle sets moved apart along Z first meet at one of three contacts: a vertex of the lowered ref above a
/// triangle below, a vertex below under a triangle of the lowered ref, or an edge of the lowered ref above an edge below,
/// where the two cross seen from above. All three are measured, from the whole ref (every part, not its lowest band), so the
/// least gap is exact for the triangles drawn; nothing is sampled. A grid over the ref's own footprint keeps the work to
/// the triangles under it.</summary>
public static class DropGap
{
    /// <summary>A contact up to this far past touching still counts as a touch at zero (a ref resting on a surface, read in
    /// floats), so a surface it already rests on is not passed through.</summary>
    public const float TouchSlack = 0.05f;
    const float CellSize = 32f;
    const int MaxCells = 128;

    /// <summary>For each other ref with a surface within <paramref name="reach"/> under any part of <paramref name="me"/>,
    /// how far <paramref name="me"/> can be lowered before it touches that ref first.</summary>
    public static Dictionary<string, float> Below(CaptureViews.Geometry.Ref me, IEnumerable<CaptureViews.Geometry.Ref> others, float reach)
    {
        var gaps = new Dictionary<string, float>(StringComparer.Ordinal);
        if (me.I.Count < 3 || me.Box.IsEmpty) return gaps;
        var box = me.Box;
        float x0 = box.Min.X - 1f, y0 = box.Min.Y - 1f, w = box.Max.X - box.Min.X + 2f, h = box.Max.Y - box.Min.Y + 2f;
        int nx = Math.Clamp((int)MathF.Ceiling(w / CellSize), 1, MaxCells), ny = Math.Clamp((int)MathF.Ceiling(h / CellSize), 1, MaxCells);
        float cw = w / nx, ch = h / ny;
        var below = new List<List<int>?>(new List<int>?[nx * ny]);
        var mine = new List<List<int>?>(new List<int>?[nx * ny]);

        void Put(List<List<int>?> cells, int id, float minX, float maxX, float minY, float maxY)
        {
            int i0 = Math.Clamp((int)((minX - x0) / cw), 0, nx - 1), i1 = Math.Clamp((int)((maxX - x0) / cw), 0, nx - 1);
            int j0 = Math.Clamp((int)((minY - y0) / ch), 0, ny - 1), j1 = Math.Clamp((int)((maxY - y0) / ch), 0, ny - 1);
            for (int j = j0; j <= j1; j++)
                for (int i = i0; i <= i1; i++) (cells[j * nx + i] ??= new List<int>()).Add(id);
        }
        int CellOf(Vector3 p)
        {
            if (p.X < x0 || p.X > x0 + w || p.Y < y0 || p.Y > y0 + h) return -1;
            return Math.Clamp((int)((p.Y - y0) / ch), 0, ny - 1) * nx + Math.Clamp((int)((p.X - x0) / cw), 0, nx - 1);
        }

        // the other refs' triangles under the ref's footprint, between its top and the reach below its bottom
        var corners = new List<Vector3>();
        var keys = new List<string>();
        foreach (var r in others)
        {
            if (r.Key == me.Key || r.I.Count < 3 || r.Box.IsEmpty) continue;
            if (r.Box.Max.X < x0 || r.Box.Min.X > x0 + w || r.Box.Max.Y < y0 || r.Box.Min.Y > y0 + h) continue;
            if (r.Box.Min.Z > box.Max.Z + TouchSlack || r.Box.Max.Z < box.Min.Z - reach) continue;
            for (int t = 0; t + 2 < r.I.Count; t += 3)
            {
                Vector3 a = r.V[r.I[t]], b = r.V[r.I[t + 1]], c = r.V[r.I[t + 2]];
                if (Min3(a.Z, b.Z, c.Z) > box.Max.Z + TouchSlack || Max3(a.Z, b.Z, c.Z) < box.Min.Z - reach) continue;
                float minX = Min3(a.X, b.X, c.X), maxX = Max3(a.X, b.X, c.X), minY = Min3(a.Y, b.Y, c.Y), maxY = Max3(a.Y, b.Y, c.Y);
                if (maxX < x0 || minX > x0 + w || maxY < y0 || minY > y0 + h) continue;
                int id = keys.Count;
                corners.Add(a); corners.Add(b); corners.Add(c); keys.Add(r.Key);
                Put(below, id, minX, maxX, minY, maxY);
            }
        }
        if (keys.Count == 0) return gaps;
        var mv = me.V; var mi = me.I;
        for (int t = 0; t + 2 < mi.Count; t += 3)
        {
            Vector3 a = mv[mi[t]], b = mv[mi[t + 1]], c = mv[mi[t + 2]];
            Put(mine, t / 3, Min3(a.X, b.X, c.X), Max3(a.X, b.X, c.X), Min3(a.Y, b.Y, c.Y), Max3(a.Y, b.Y, c.Y));
        }

        void Note(string key, float gap)
        {
            if (float.IsNaN(gap) || gap < -TouchSlack || gap > reach) return;
            gap = MathF.Max(gap, 0f);
            if (!gaps.TryGetValue(key, out var had) || gap < had) gaps[key] = gap;
        }

        // a vertex of the ref above a triangle below
        foreach (var v in mv)
        {
            int cell = CellOf(v);
            if (cell < 0 || below[cell] is not { } l) continue;
            foreach (var id in l) Note(keys[id], v.Z - ZAt(v, corners[3 * id], corners[3 * id + 1], corners[3 * id + 2]));
        }
        // a vertex below under a triangle of the ref
        for (int id = 0; id < keys.Count; id++)
            for (int k = 0; k < 3; k++)
            {
                var q = corners[3 * id + k];
                int cell = CellOf(q);
                if (cell < 0 || mine[cell] is not { } l) continue;
                foreach (var t in l) Note(keys[id], ZAt(q, mv[mi[3 * t]], mv[mi[3 * t + 1]], mv[mi[3 * t + 2]]) - q.Z);
            }
        // an edge of the ref above an edge below, where they cross seen from above
        var seen = new int[keys.Count];
        int stamp = 0;
        for (int t = 0; t + 2 < mi.Count; t += 3)
            for (int e = 0; e < 3; e++)
            {
                Vector3 p0 = mv[mi[t + e]], p1 = mv[mi[t + (e + 1) % 3]];
                stamp++;
                int i0 = Math.Clamp((int)((MathF.Min(p0.X, p1.X) - x0) / cw), 0, nx - 1), i1 = Math.Clamp((int)((MathF.Max(p0.X, p1.X) - x0) / cw), 0, nx - 1);
                int j0 = Math.Clamp((int)((MathF.Min(p0.Y, p1.Y) - y0) / ch), 0, ny - 1), j1 = Math.Clamp((int)((MathF.Max(p0.Y, p1.Y) - y0) / ch), 0, ny - 1);
                for (int j = j0; j <= j1; j++)
                    for (int i = i0; i <= i1; i++)
                    {
                        if (below[j * nx + i] is not { } l) continue;
                        foreach (var id in l)
                        {
                            if (seen[id] == stamp) continue;
                            seen[id] = stamp;
                            for (int k = 0; k < 3; k++)
                                Note(keys[id], EdgeGap(p0, p1, corners[3 * id + k], corners[3 * id + (k + 1) % 3]));
                        }
                    }
            }
        return gaps;
    }

    /// <summary>Whether a surface of <paramref name="refs"/> lies straight above <paramref name="p"/> (a ref buried under the
    /// terrain has the terrain above its highest point).</summary>
    public static bool Above(Vector3 p, IEnumerable<CaptureViews.Geometry.Ref> refs)
    {
        foreach (var r in refs)
        {
            if (r.I.Count < 3 || r.Box.IsEmpty || p.X < r.Box.Min.X || p.X > r.Box.Max.X || p.Y < r.Box.Min.Y || p.Y > r.Box.Max.Y || r.Box.Max.Z < p.Z) continue;
            for (int t = 0; t + 2 < r.I.Count; t += 3)
                if (ZAt(p, r.V[r.I[t]], r.V[r.I[t + 1]], r.V[r.I[t + 2]]) is var z && !float.IsNaN(z) && z > p.Z + TouchSlack) return true;
        }
        return false;
    }

    /// <summary>The height of triangle abc straight above or below <paramref name="p"/>, or NaN when p is outside it seen
    /// from above (or the triangle is edge-on from above).</summary>
    internal static float ZAt(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        float d = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
        if (MathF.Abs(d) < 1e-6f) return float.NaN;
        float u = ((p.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (p.Y - a.Y)) / d;
        float v = ((b.X - a.X) * (p.Y - a.Y) - (p.X - a.X) * (b.Y - a.Y)) / d;
        const float e = -1e-5f;
        if (u < e || v < e || u + v > 1f - e) return float.NaN;
        return a.Z + u * (b.Z - a.Z) + v * (c.Z - a.Z);
    }

    /// <summary>Where segments p and q cross seen from above: p's height there less q's; NaN when they do not cross.</summary>
    internal static float EdgeGap(Vector3 p0, Vector3 p1, Vector3 q0, Vector3 q1)
    {
        float dpx = p1.X - p0.X, dpy = p1.Y - p0.Y, dqx = q1.X - q0.X, dqy = q1.Y - q0.Y;
        float den = dpx * dqy - dpy * dqx;
        if (MathF.Abs(den) < 1e-6f) return float.NaN;
        float rx = q0.X - p0.X, ry = q0.Y - p0.Y;
        float s = (rx * dqy - ry * dqx) / den, u = (rx * dpy - ry * dpx) / den;
        if (s < 0f || s > 1f || u < 0f || u > 1f) return float.NaN;
        return p0.Z + s * (p1.Z - p0.Z) - (q0.Z + u * (q1.Z - q0.Z));
    }

    static float Min3(float a, float b, float c) => MathF.Min(a, MathF.Min(b, c));
    static float Max3(float a, float b, float c) => MathF.Max(a, MathF.Max(b, c));
}
