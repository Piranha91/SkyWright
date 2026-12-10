using System.Numerics;
using Mutagen.Bethesda.Plugins;

namespace SkyWright.Engine.Tests;

/// <summary>Small made-up scenes for the route measurement, from a seed: a few navmesh quads and triangles at several
/// heights (some stacked within one storey, some sloped), one box-shaped object, a floor read and a band top. Each
/// triangle is one of: ground everywhere; taken away by a cut and back in the kept ground (over-cut); taken away by the
/// cut and the kept ground alike (held whole by a box); or deleted by the record itself, so no ground anywhere. The three
/// grounds therefore differ only in the delete flag on the same triangles, as a navcut's cut and its kept ground do.
/// Every figure comes from <see cref="Random"/> and plain arithmetic, so a seed gives the same scene on any machine.</summary>
static class RouteScenes
{
    public const float Margin = 256f, Step = 16f, Clearance = 58.4f;
    public static readonly float[] Ladder = { 0f, 32f, 64f, 96f, 128f };
    const int Deleted = 0x08;

    public sealed record Scene(int Seed, NavmeshIndex Whole, NavmeshIndex Cut, NavmeshIndex Kept, MeshColumnIndex Object, Aabb Box,
                               Func<float, float, float, float>? Floor, float Top, bool Large);

    enum Ground { Everywhere, OverCut, HeldWhole, RecordDeleted }

    public static Scene Make(int seed)
    {
        var rng = new Random(seed);
        float U(float lo, float hi) => lo + (float)rng.NextDouble() * (hi - lo);
        bool large = rng.Next(12) == 0;
        float ox = U(200, 400), oy = U(200, 400);
        float hx = large ? U(1050, 1100) : U(5, 60), hy = large ? U(800, 850) : U(5, 60);
        float top = rng.Next(3) switch { 0 => 112f, 1 => 127.7f, _ => 96f };

        // the ground: 2 to 6 pieces; the first is wide so most windows have ground at their boundary
        int pieces = rng.Next(2, 7);
        var heights = new List<float>();
        var whole = new List<NavmeshGeometry>(); var cut = new List<NavmeshGeometry>(); var kept = new List<NavmeshGeometry>();
        var mod = ModKey.FromNameAndExtension("Scene.esp");
        for (int p = 0; p < pieces; p++)
        {
            // a height of its own, or one within a storey (128 u) of an earlier piece's, so floors stack under one cell
            float z = heights.Count > 0 && rng.Next(2) == 0 ? heights[rng.Next(heights.Count)] + (rng.Next(2) == 0 ? 1 : -1) * U(40, 127) : U(-200, 200);
            heights.Add(z);
            bool wide = p == 0 || rng.Next(3) == 0;
            float x0, y0, x1, y1;
            if (wide) { x0 = ox - hx - U(100, 600); x1 = ox + hx + U(100, 600); y0 = oy - hy - U(100, 600); y1 = oy + hy + U(100, 600); }
            else { x0 = ox + U(-150, 110); y0 = oy + U(-150, 110); x1 = x0 + U(40, 200); y1 = y0 + U(40, 200); }
            float tilt = rng.Next(3) == 0 ? U(-30, 30) : 0f;   // sloped along x
            bool triangle = !wide && rng.Next(3) == 0;
            var verts = triangle
                ? new[] { new Vec3(x0, y0, z), new Vec3(x1, y0, z + tilt), new Vec3(x0, y1, z) }
                : new[] { new Vec3(x0, y0, z), new Vec3(x1, y0, z + tilt), new Vec3(x1, y1, z + tilt), new Vec3(x0, y1, z) };
            var shape = triangle ? new[] { (0, 1, 2, -1, -1, -1) } : new[] { (0, 1, 2, -1, -1, 1), (0, 2, 3, 0, -1, -1) };
            var kinds = shape.Select(_ => p == 0 && rng.Next(4) != 0 ? Ground.Everywhere : (Ground)rng.Next(4)).ToArray();
            NavmeshGeometry With(Func<Ground, bool> deleted) => new(new FormKey(mod, (uint)(0x800 + p)), verts,
                shape.Select((t, i) => new NavTri((short)t.Item1, (short)t.Item2, (short)t.Item3, deleted(kinds[i]) ? Deleted : 0, (short)t.Item4, (short)t.Item5, (short)t.Item6)).ToList(),
                new Vec3(x0, y0, MathF.Min(z, z + tilt)), new Vec3(x1, y1, MathF.Max(z, z + tilt)), Array.Empty<NavEdgeLink>(), Array.Empty<NavDoorTriangle>());
            whole.Add(With(k => k == Ground.RecordDeleted));
            cut.Add(With(k => k != Ground.Everywhere));
            kept.Add(With(k => k is Ground.HeldWhole or Ground.RecordDeleted));
        }

        // the object: a box standing somewhere between below one of the floors and well above it
        float zMin = heights[rng.Next(heights.Count)] + U(-30, 150), zMax = zMin + U(2, 130);
        var v = new Vector3[8];
        for (int i = 0; i < 8; i++) v[i] = new((i & 1) == 0 ? ox - hx : ox + hx, (i & 2) == 0 ? oy - hy : oy + hy, (i & 4) == 0 ? zMin : zMax);
        var obj = MeshColumnIndex.Build(v, new[] { 0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5 });
        var box = new Aabb(new Vec3(ox - hx, oy - hy, zMin), new Vec3(ox + hx, oy + hy, zMax), false);

        // the floor under the navmesh: none (the navmesh is the floor); 20 u under to 30 u over it, varying in plan; or the
        // same with a fixed fallback (8 u under the navmesh) west of the object
        static float Frac(float t) => t - MathF.Floor(t);
        float phase = seed * 0.37f;
        float Offset(float x, float y) => -20f + 50f * Frac(x * 0.013f + y * 0.017f + phase);
        Func<float, float, float, float>? floor = (seed % 4) switch
        {
            0 => null,
            3 => (x, y, navZ) => x < ox ? navZ - 8f : navZ + Offset(x, y),
            _ => (x, y, navZ) => navZ + Offset(x, y),
        };
        return new Scene(seed, NavmeshIndex.Build(whole, out _), NavmeshIndex.Build(cut, out _), NavmeshIndex.Build(kept, out _), obj, box, floor, top, large);
    }

    /// <summary>The measurement as both probes' steps call it: their margin, raster step and clearance, the scene's top,
    /// ladder and floor, every other argument at its default.</summary>
    public static RouteFacts Measure(Scene s, NavmeshIndex ground) =>
        RouteConnectivity.Measure(ground, s.Object, s.Box, Margin, Step, Clearance, s.Top, Ladder, floorAt: s.Floor);
}
