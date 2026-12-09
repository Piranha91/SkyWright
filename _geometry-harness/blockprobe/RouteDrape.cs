using System.Numerics;
using SkyWright.Engine;
// one ground triangle of the navmesh, with the navmesh record it belongs to
using Tri = (System.Numerics.Vector3 A, System.Numerics.Vector3 B, System.Numerics.Vector3 C, Mutagen.Bethesda.Plugins.FormKey Nav);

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

    /// <summary>The farthest the ground may be from the line's last ground point across a gap, however wide (B16): the
    /// storey tolerance. Two floors are always farther apart than that (an actor stands between them), so across a gap the
    /// line cannot take the floor above or below. Farther than that only along one ramp from the last ground point, with no
    /// gap between (<see cref="OneRamp"/>): a long stair triangle rises more than a storey's tolerance from end to end.</summary>
    public const float GapReach = StoreyReach;

    /// <summary>What a row says when its tested path is not drawn because no point of it lies over walkable ground (B16).</summary>
    public const string NotDrawn = "The test path is not drawn: SkyWright found no walkable ground under it.";

    /// <summary>What a row says when the end of its tested path is left undrawn (B16): past a gap, the only ground under it
    /// is on another level, which may be another floor or the stairs the object stands on, so its height is not known.</summary>
    public const string PartlyDrawn = "Part of the test path is not drawn: past a gap, the only ground under it is on another level.";

    /// <summary>The line as laid on the ground (<see cref="OnGround"/>); <see cref="Partly"/> when an end of it was left out
    /// because the only ground under it is on another level (<see cref="PartlyDrawn"/>).</summary>
    public sealed class Draped : List<Vector3> { public bool Partly { get; init; } }

    /// <summary>The path line <paramref name="pts"/> on the navmesh of <paramref name="index"/>, from the storey at
    /// <paramref name="storeyZ"/>; a point over no ground reachable from the last grounded point (a gap, or only another
    /// floor) takes the height between its grounded neighbours. A removed triangle (cut away by a navcut box, or deleted in
    /// the record) is not ground. With no point over ground the line is empty: it is never drawn flat at the storey's
    /// height (B16); the row says <see cref="NotDrawn"/>. Points before the first or after the last grounded point take
    /// its height when there is no ground under them at all (the line runs past the navmesh's edge); when there is ground
    /// under them only on another level, that end of the line is left out (<see cref="Draped.Partly"/>): its height is not
    /// known, and a guessed one would float or sink. <paramref name="on"/>, when given, gathers the navmesh
    /// records whose triangles gave the line its ground (item 61 (a), B1: the navmeshes a blocked path's row is about).</summary>
    public static Draped OnGround(NavmeshIndex index, IReadOnlyList<Vector2> pts, float storeyZ, ISet<Mutagen.Bethesda.Plugins.FormKey>? on = null)
    {
        var res = new Draped();
        if (pts.Count < 2) return res;
        float length = 0f;
        for (int s = 0; s + 1 < pts.Count; s++) length += Vector2.Distance(pts[s], pts[s + 1]);
        float zReach = StoreyReach + StepSlack + length;   // the most the line can climb or fall from its storey
        // the line's points: its corners and every place it crosses a triangle edge, each with the ground triangles of its leg
        var xys = new List<Vector2>(); var legOf = new List<int>(); var legTris = new List<List<Tri>>();
        for (int s = 0; s + 1 < pts.Count; s++)
        {
            var p = pts[s]; var q = pts[s + 1];
            var box = new Aabb(new Vec3(MathF.Min(p.X, q.X) - 1, MathF.Min(p.Y, q.Y) - 1, storeyZ - zReach),
                               new Vec3(MathF.Max(p.X, q.X) + 1, MathF.Max(p.Y, q.Y) + 1, storeyZ + zReach), false);
            var tris = new List<Tri>();
            foreach (var h in index.Query(box))
            {
                var nav = index.NavAt(h.NavIndex); var t = nav.Triangles[h.TriangleIndex];
                if ((t.Flags & NavcutRule.Removed) != 0) continue;   // a removed triangle is not ground (B16)
                var a = nav.Vertices[t.A]; var b = nav.Vertices[t.B]; var c = nav.Vertices[t.C];
                tris.Add((new Vector3(a.X, a.Y, a.Z), new Vector3(b.X, b.Y, b.Z), new Vector3(c.X, c.Y, c.Z), nav.FormKey));
            }
            legTris.Add(tris);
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
                if (s > 0 && t == 0f) continue;   // the previous leg ended here
                xys.Add(Vector2.Lerp(p, q, t)); legOf.Add(s);
            }
        }
        var zs = new float?[xys.Count]; var navs = new Mutagen.Bethesda.Plugins.FormKey[xys.Count]; var elsewhere = new bool[xys.Count];
        // the line's anchor: its first point with ground near the storey
        int anchor = -1;
        for (int i = 0; i < xys.Count && anchor < 0; i++)
            if (HeightAt(legTris[legOf[i]], xys[i], storeyZ, StoreyReach) is { Z: { } z0 } g0) { zs[i] = z0; navs[i] = g0.Nav; anchor = i; }
        // with no point over ground there is nothing to lay the line on: none is drawn, and the row says so (B16)
        if (anchor < 0) return res;
        // from the anchor, along the line to its end and back to its start, each point takes only ground reachable from the
        // last ground point (Step)
        Walk(anchor + 1, xys.Count, +1);
        Walk(anchor - 1, -1, -1);
        void Walk(int from, int stop, int dir)
        {
            float lz = zs[anchor]!.Value; var lxy = xys[anchor]; bool gap = false;
            for (int i = from; i != stop; i += dir)
            {
                // a leg's triangles hold both its ends; between two points on different legs (a corner), the later leg's
                var tris = legTris[dir > 0 ? legOf[i] : legOf[i - dir]];
                var (z, nav, other) = Step(tris, xys[i], lz, lxy, gap);
                elsewhere[i] = other;
                if (z is { } found) { zs[i] = found; navs[i] = nav; lz = found; lxy = xys[i]; gap = false; }
                else gap = true;
            }
        }
        for (int i = 0; i < xys.Count; i++) if (zs[i] is not null) on?.Add(navs[i]);
        // an end of the line past its first or last ground point, over ground only on another level, is left out (B16)
        int first = Array.FindIndex(zs, z => z is not null), last = Array.FindLastIndex(zs, z => z is not null);
        bool dropHead = elsewhere.Take(first).Any(e => e), dropTail = elsewhere.Skip(last + 1).Any(e => e);
        int keepFrom = dropHead ? first : 0, keepTo = dropTail ? last : xys.Count - 1;
        if (keepFrom > 0 || keepTo < xys.Count - 1) res = new Draped { Partly = true };
        // a point over no reachable ground (a gap, or where the line crosses the object's own footprint) takes the height
        // between its nearest grounded neighbours along the line; one past the line's first or last ground point, with no
        // ground under it at all, that point's height
        var along = new float[xys.Count];
        for (int i = 1; i < xys.Count; i++) along[i] = along[i - 1] + Vector2.Distance(xys[i - 1], xys[i]);
        for (int i = keepFrom; i <= keepTo; i++)
        {
            float z;
            if (zs[i] is { } own) z = own;
            else
            {
                int lo = i - 1; while (lo >= 0 && zs[lo] is null) lo--;
                int hi = i + 1; while (hi < xys.Count && zs[hi] is null) hi++;
                if (lo >= 0 && hi < xys.Count) z = zs[lo]!.Value + (zs[hi]!.Value - zs[lo]!.Value) * (along[i] - along[lo]) / MathF.Max(1e-3f, along[hi] - along[lo]);
                else z = lo >= 0 ? zs[lo]!.Value : zs[hi]!.Value;
            }
            res.Add(new Vector3(xys[i], z));
        }
        return res.Count >= 2 ? res : new Draped();   // one grounded point is no line
    }

    /// <summary>The stretch of the drawn path <paramref name="ground"/> (<see cref="OnGround"/> of <paramref name="pts"/>) between
    /// plan distances <paramref name="from"/> and <paramref name="to"/> along <paramref name="pts"/>: where the check's sweep met
    /// the object (RouteLine.CutFrom, CutTo), so the app marks the place the check found the path closed, from the check (C5).
    /// The drawn path's points lie on <paramref name="pts"/> in plan, in order, so plan distance along one is plan distance along
    /// the other once its first point is placed (an end may have been left out, <see cref="Draped.Partly"/>). Clipped to the
    /// drawn path; null when the stretch lies wholly outside it or was not measured.</summary>
    public static List<Vector3>? Stretch(IReadOnlyList<Vector3> ground, IReadOnlyList<Vector2> pts, float from, float to)
    {
        if (ground.Count < 2 || pts.Count < 2 || !float.IsFinite(from) || !float.IsFinite(to) || to < from) return null;
        static Vector2 Xy(Vector3 p) => new(p.X, p.Y);
        var along = new float[ground.Count];
        along[0] = AlongLine(pts, Xy(ground[0]));
        for (int i = 1; i < ground.Count; i++) along[i] = along[i - 1] + Vector2.Distance(Xy(ground[i - 1]), Xy(ground[i]));
        if (to < along[0] || from > along[^1]) return null;
        from = MathF.Max(from, along[0]); to = MathF.Min(to, along[^1]);
        var res = new List<Vector3> { At(from) };
        for (int i = 0; i < ground.Count; i++) if (along[i] > from && along[i] < to) res.Add(ground[i]);
        res.Add(At(to));
        return res;

        Vector3 At(float a)
        {
            int i = 0;
            while (i + 2 < ground.Count && along[i + 1] < a) i++;
            float span = along[i + 1] - along[i];
            return Vector3.Lerp(ground[i], ground[i + 1], span > 1e-4f ? Math.Clamp((a - along[i]) / span, 0f, 1f) : 0f);
        }
    }

    /// <summary>The plan distance along the line <paramref name="pts"/> of its point nearest <paramref name="x"/>.</summary>
    static float AlongLine(IReadOnlyList<Vector2> pts, Vector2 x)
    {
        float best = float.MaxValue, at = 0f, run = 0f;
        for (int s = 0; s + 1 < pts.Count; s++)
        {
            var d = pts[s + 1] - pts[s]; float len = d.Length();
            float t = len > 1e-4f ? Math.Clamp(Vector2.Dot(x - pts[s], d) / (len * len), 0f, 1f) : 0f;
            float dist = Vector2.Distance(x, pts[s] + d * t);
            if (dist < best) { best = dist; at = run + t * len; }
            run += len;
        }
        return at;
    }

    /// <summary>One point's ground, walking from the last ground point (height <paramref name="lz"/> at <paramref name="lxy"/>):
    /// within a slope's rise of it, and never more than <see cref="GapReach"/> from it (B16: never another floor) unless the
    /// line walked there along one ramp with no gap between (<paramref name="gap"/> false). <c>Other</c>: no ground taken, but
    /// ground within a slope's rise lies under it, on another level.</summary>
    static (float? Z, Mutagen.Bethesda.Plugins.FormKey Nav, bool Other) Step(List<Tri> tris, Vector2 xy, float lz, Vector2 lxy, bool gap)
    {
        float slope = StepSlack + Vector2.Distance(lxy, xy);
        var g = HeightAt(tris, xy, lz, MathF.Min(GapReach, slope));
        if (g.Z is not null) return (g.Z, g.Nav, false);
        if (slope <= GapReach) return (null, default, false);
        var far = HeightAt(tris, xy, lz, slope);
        if (far.Z is { } fz && !gap && OneRamp(tris, lxy, lz, xy, fz)) return (fz, far.Nav, false);
        return (null, default, far.Z is not null);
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

    /// <summary>Whether the line from <paramref name="from"/> (height <paramref name="fromZ"/>) to <paramref name="to"/>
    /// (height <paramref name="toZ"/>) lies on one ramp: ground under its midpoint at the height halfway between (B16). The
    /// line's points are at every triangle edge, so two neighbouring points lie on one triangle when there is ground between;
    /// across a gap to another floor, nothing is under the midpoint at that height.</summary>
    static bool OneRamp(List<Tri> tris, Vector2 from, float fromZ, Vector2 to, float toZ) =>
        HeightAt(tris, (from + to) * 0.5f, (fromZ + toZ) * 0.5f, 2f).Z is not null;

    /// <summary>The height of the triangle under <paramref name="xy"/> nearest <paramref name="near"/> (the line's last
    /// height), among those within <paramref name="reach"/> of it, with the navmesh it belongs to; null when none holds the point.</summary>
    static (float? Z, Mutagen.Bethesda.Plugins.FormKey Nav) HeightAt(List<Tri> tris, Vector2 xy, float near, float reach)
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
