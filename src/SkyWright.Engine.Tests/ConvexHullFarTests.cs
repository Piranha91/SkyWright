using System.Numerics;
using SkyWright.Engine;
using Xunit;
using Xunit.Abstractions;

namespace SkyWright.Engine.Tests;

/// <summary>A2-1: <see cref="ConvexHull.FromVertices"/> gives the same hull wherever the point set sits. Every case calls
/// FromVertices itself (the production entry HavokCollision uses); nothing stands in. Every far set is an EXACT float
/// translation of its origin set (coordinates are multiples of the far position's float spacing), so the true hulls are
/// the same and any difference is the hull's own.</summary>
[Trait("tier", "unit")]
public class ConvexHullFarTests(ITestOutputHelper output)
{
    /// <summary>The hull's volume in double, about the points' mean (an independent sum over the faces).</summary>
    static double Volume(IReadOnlyList<Vector3> p, IReadOnlyList<int> idx)
    {
        double cx = 0, cy = 0, cz = 0;
        foreach (var q in p) { cx += q.X; cy += q.Y; cz += q.Z; }
        cx /= p.Count; cy /= p.Count; cz /= p.Count;
        double v = 0;
        for (int k = 0; k < idx.Count; k += 3)
        {
            Vector3 a = p[idx[k]], b = p[idx[k + 1]], c = p[idx[k + 2]];
            double ax = a.X - cx, ay = a.Y - cy, az = a.Z - cz, bx = b.X - cx, by = b.Y - cy, bz = b.Z - cz, qx = c.X - cx, qy = c.Y - cy, qz = c.Z - cz;
            v += ax * (by * qz - bz * qy) + ay * (bz * qx - bx * qz) + az * (bx * qy - by * qx);
        }
        return v / 6;
    }

    /// <summary>The faces as a set of vertex triples, each rotated to start at its smallest index (winding kept).</summary>
    static HashSet<(int, int, int)> Faces(IReadOnlyList<int> idx)
    {
        var s = new HashSet<(int, int, int)>();
        for (int k = 0; k < idx.Count; k += 3)
        {
            int a = idx[k], b = idx[k + 1], c = idx[k + 2];
            s.Add(a < b && a < c ? (a, b, c) : b < c ? (b, c, a) : (c, a, b));
        }
        return s;
    }

    static List<Vector3> Moved(IReadOnlyList<Vector3> p, Vector3 by) => p.Select(q => q + by).ToList();

    /// <summary>The manhole plate: a 24-sided disc of radius about 20, 0.00127 thick (the review's proportions), its x
    /// coordinates on multiples of 2^-9 so that adding 20,800 is exact in float.</summary>
    static List<Vector3> Plate(out double trueVolume)
    {
        const int Sides = 24; const float T = 0.00127f;
        var ring = new List<(float X, float Y)>();
        for (int k = 0; k < Sides; k++)
        {
            double a = 2 * Math.PI * k / Sides;
            ring.Add(((float)(Math.Round(20 * Math.Cos(a) * 512) / 512), (float)(20 * Math.Sin(a))));
        }
        var p = new List<Vector3>();
        foreach (var (x, y) in ring) p.Add(new Vector3(x, y, 0));
        foreach (var (x, y) in ring) p.Add(new Vector3(x, y, T));
        double area = 0;                                          // shoelace over the ring, in double
        for (int k = 0; k < Sides; k++) { var (x0, y0) = ring[k]; var (x1, y1) = ring[(k + 1) % Sides]; area += (double)x0 * y1 - (double)x1 * y0; }
        trueVolume = Math.Abs(area) / 2 * T;
        return p;
    }

    /// <summary>A2-1 (red before): the plate hulled at the origin and moved by (20800, 0, 0) gives the same faces, a volume
    /// equal to the origin hull's within 1e-6 of it, and not above the true prism volume (area by shoelace x thickness)
    /// by more than that.</summary>
    [Fact]
    public void A2_1_a_thin_plate_far_from_its_origin_hulls_as_it_does_at_the_origin()
    {
        var near = Plate(out double truth);
        var far = Moved(near, new Vector3(20800, 0, 0));
        for (int k = 0; k < near.Count; k++) Assert.Equal((double)near[k].X + 20800, (double)far[k].X);   // exact translation
        var (ni, nd) = ConvexHull.FromVertices(near);
        var (fi, fd) = ConvexHull.FromVertices(far);
        double vn = Volume(near, ni), vf = Volume(far, fi);
        output.WriteLine($"true prism volume {truth:G10}; origin hull {ni.Count / 3} faces, volume {vn:G10}; far hull {fi.Count / 3} faces, volume {vf:G10}");
        Assert.False(nd || fd);
        Assert.True(Math.Abs(vf - vn) <= 1e-6 * vn, $"far volume {vf:G10} against origin volume {vn:G10}");
        Assert.True(vf <= truth * (1 + 1e-6), $"far volume {vf:G10} is above the true hull's {truth:G10}");
        Assert.True(Faces(ni).SetEquals(Faces(fi)), $"origin faces {ni.Count / 3}, far faces {fi.Count / 3}, shared {Faces(ni).Intersect(Faces(fi)).Count()}");
    }

    /// <summary>A2-1 sweep (red before): 200 seeded convex point sets (points on ellipsoids of radius 0.5 to 60, a third of
    /// them flattened to 0.002 thick, plus interior points), on multiples of 2^-6 so that every offset below is exact in
    /// float, each hulled at the origin and at three far offsets: the same face count and the volume within 1e-6 of it.</summary>
    [Fact]
    public void A2_1_a_sweep_of_200_convex_sets_hulls_the_same_at_three_far_offsets()
    {
        var offsets = new[] { new Vector3(20800, 0, 0), new Vector3(-61440, 47104, 0), new Vector3(100352, -100352, 30720) };
        var rng = new Random(20261211);
        static float Q(double v) => (float)(Math.Round(v * 64) / 64);
        var bad = new List<string>();
        for (int s = 0; s < 200; s++)
        {
            double r = 0.5 + rng.NextDouble() * 59.5;
            double ax = r, ay = r * (0.3 + rng.NextDouble()), az = s % 3 == 0 ? 0.002 : r * (0.3 + rng.NextDouble());
            int n = 8 + rng.Next(60);
            var p = new List<Vector3>();
            for (int k = 0; k < n; k++)
            {
                double u = rng.NextDouble() * 2 - 1, phi = rng.NextDouble() * 2 * Math.PI, w = Math.Sqrt(1 - u * u);
                double scale = k % 5 == 4 ? 0.5 : 1;                 // every fifth point inside
                p.Add(new Vector3(Q(ax * w * Math.Cos(phi) * scale), Q(ay * w * Math.Sin(phi) * scale), az < 0.01 ? (k % 2 == 0 ? 0 : 0.125f / 64) : Q(az * u * scale)));
            }
            var (ni, nd) = ConvexHull.FromVertices(p);
            double vn = Volume(p, ni);
            foreach (var o in offsets)
            {
                var far = Moved(p, o);
                var (fi, fd) = ConvexHull.FromVertices(far);
                double vf = Volume(far, fi);
                if (nd != fd || ni.Count != fi.Count || Math.Abs(vf - vn) > 1e-6 * Math.Max(Math.Abs(vn), 1e-12))
                    bad.Add($"set {s} ({n} points, r {r:0.0}{(s % 3 == 0 ? ", flat" : "")}) at {o}: origin {ni.Count / 3} faces volume {vn:G8}, far {fi.Count / 3} faces volume {vf:G8}");
            }
        }
        foreach (var b in bad.Take(20)) output.WriteLine(b);
        Assert.True(bad.Count == 0, $"{bad.Count} of 600 far hulls differ from their origin hull; first: {bad.FirstOrDefault()}");
    }
}
