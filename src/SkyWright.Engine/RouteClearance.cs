using System.Numerics;

namespace SkyWright.Engine;

/// <summary>How wide a way is left past an object, measured on the geometry itself: the distance from a point to the object's
/// faces inside the actor band, and to the walkable ground's own edges. <see cref="RouteConnectivity"/> asks it for the
/// passage beside an object that cuts a path line. Until 2026-12-31 that figure was counted in 16 u raster cells, so it could
/// only be 32, 45, 64, 72...: a 46 u gap read 64, and turning a room by 45 degrees changed the verdict (Batch 1A, R1).
///
/// The passage is twice the largest clearance an actor can keep all the way from the path line before the object to the path
/// line after it. The search walks a grid laid along the path at the cut, so it turns with the scene; each point it uses is
/// moved off the nearest face by up to one grid step to the middle of its lane, so the width does not depend on where the
/// grid's points fell.</summary>
sealed class RouteClearance
{
    /// <summary>A way wider than this is reported as this.</summary>
    public const float WidestPassage = 160f;
    const float Reach = WidestPassage / 2f, Bucket = 64f;

    readonly NavmeshIndex _navs; readonly MeshColumnIndex _obj; readonly Aabb _window;
    readonly float _lo, _hi, _mid, _clearance, _height, _step; readonly int _deleted;
    readonly Func<float, float, float, float>? _floorAt;
    readonly Dictionary<(int, int), List<(Vector2 A, Vector2 B)>> _edges = new();

    /// <param name="window">The route window in plan; nothing outside it is walked, but edges just past it still count.</param>
    /// <param name="lo">The storey's ground heights, <paramref name="lo"/> to <paramref name="hi"/>; where two floors of one
    /// storey overlap the one nearest <paramref name="mid"/> is stood on, as the raster does.</param>
    /// <param name="step">The search grid's spacing.</param>
    public RouteClearance(NavmeshIndex navs, MeshColumnIndex obj, Aabb window, float lo, float hi, float mid, int deletedFlag,
                          float clearance, float height, Func<float, float, float, float>? floorAt, float step)
    {
        (_navs, _obj, _window, _lo, _hi, _mid, _deleted, _clearance, _height, _floorAt, _step) =
            (navs, obj, window, lo - 1e-3f, hi + 1e-3f, mid, deletedFlag, clearance, height, floorAt, step);
        FindEdges();
    }

    /// <summary>The storey's ground height at a point, or null where there is none.</summary>
    float? GroundAt(Vector2 p)
    {
        float? best = null;
        var probe = new Aabb(new Vec3(p.X - 0.5f, p.Y - 0.5f, _lo), new Vec3(p.X + 0.5f, p.Y + 0.5f, _hi), false);
        foreach (var hit in _navs.Query(probe))
        {
            if ((hit.Flags & _deleted) != 0) continue;
            var nav = _navs.NavAt(hit.NavIndex); var t = nav.Triangles[hit.TriangleIndex];
            if (RouteConnectivity.HeightAt(nav.Vertices[t.A], nav.Vertices[t.B], nav.Vertices[t.C], p.X, p.Y) is not { } z || z < _lo || z > _hi) continue;
            if (best is null || MathF.Abs(z - _mid) < MathF.Abs(best.Value - _mid)) best = z;
        }
        return best;
    }

    // The ground's edges: the parts of the triangles' sides with no ground just outside them. Asked of the ground itself and not
    // of the records' links, so two navmeshes that meet at a cell border have no edge between them.
    void FindEdges()
    {
        const float piece = 8f, outside = 0.75f;
        var area = new Aabb(new Vec3(_window.Min.X - Reach, _window.Min.Y - Reach, _lo), new Vec3(_window.Max.X + Reach, _window.Max.Y + Reach, _hi), false);
        foreach (var hit in _navs.Query(area))
        {
            if ((hit.Flags & _deleted) != 0) continue;
            var nav = _navs.NavAt(hit.NavIndex); var t = nav.Triangles[hit.TriangleIndex];
            Vector2 a = Plan(nav.Vertices[t.A]), b = Plan(nav.Vertices[t.B]), c = Plan(nav.Vertices[t.C]);
            Side(a, b, c); Side(b, c, a); Side(c, a, b);
        }

        void Side(Vector2 a, Vector2 b, Vector2 third)
        {
            float len = Vector2.Distance(a, b);
            if (len < 1e-3f) return;
            var dir = (b - a) / len; var n = new Vector2(dir.Y, -dir.X);
            if (Vector2.Dot(third - a, n) > 0f) n = -n;
            int pieces = Math.Max(1, (int)MathF.Ceiling(len / piece));
            float w = len / pieces;
            for (int k = 0; k < pieces; k++)
            {
                var p = a + dir * (w * k); var q = a + dir * (w * (k + 1));
                if (MathF.Max(p.X, q.X) < area.Min.X || MathF.Min(p.X, q.X) > area.Max.X || MathF.Max(p.Y, q.Y) < area.Min.Y || MathF.Min(p.Y, q.Y) > area.Max.Y) continue;
                if (GroundAt((p + q) * 0.5f + n * outside) is not null) continue;
                var at = BucketOf((p + q) * 0.5f);
                if (!_edges.TryGetValue(at, out var list)) _edges[at] = list = new();
                list.Add((p, q));
            }
        }
    }

    static Vector2 Plan(Vec3 v) => new(v.X, v.Y);
    static (int, int) BucketOf(Vector2 p) => ((int)MathF.Floor(p.X / Bucket), (int)MathF.Floor(p.Y / Bucket));

    /// <summary>How far a point is from the nearest edge of the ground or face of the object in the actor band, at most
    /// <see cref="Reach"/>; 0 off the ground.</summary>
    float ClearanceAt(Vector2 p)
    {
        if (p.X < _window.Min.X || p.X > _window.Max.X || p.Y < _window.Min.Y || p.Y > _window.Max.Y) return 0f;
        if (GroundAt(p) is not { } z) return 0f;
        float best = Reach;
        var (bx, by) = BucketOf(p);
        int r = (int)MathF.Ceiling((Reach + 4f) / Bucket);   // a piece is filed by its middle, at most 4 u from its ends
        for (int i = bx - r; i <= bx + r; i++)
            for (int j = by - r; j <= by + r; j++)
                if (_edges.TryGetValue((i, j), out var list))
                    foreach (var (a, b) in list)
                    {
                        var d = b - a;
                        float t = Math.Clamp(Vector2.Dot(p - a, d) / d.LengthSquared(), 0f, 1f);
                        best = MathF.Min(best, Vector2.Distance(p, a + d * t));
                    }
        // the floor matters only where the object is near enough to be the closest thing
        float ox = MathF.Max(0f, MathF.Max(_obj.Bounds.Min.X - p.X, p.X - _obj.Bounds.Max.X)), oy = MathF.Max(0f, MathF.Max(_obj.Bounds.Min.Y - p.Y, p.Y - _obj.Bounds.Max.Y));
        if (ox * ox + oy * oy >= best * best) return best;
        float floor = _floorAt is null ? z : _floorAt(p.X, p.Y, z);
        return _obj.PlanDistanceInSlab(p.X, p.Y, best, floor + _clearance, floor + _height);
    }

    // The clearance at the middle of the lane a grid point stands in: away from what is nearest, by up to one grid step.
    float LaneAt(Vector2 p, float c)
    {
        if (c <= 0f || c >= Reach) return c;
        const float e = 0.25f;
        var g = new Vector2(ClearanceAt(p + new Vector2(e, 0)) - ClearanceAt(p - new Vector2(e, 0)),
                            ClearanceAt(p + new Vector2(0, e)) - ClearanceAt(p - new Vector2(0, e)));
        if (g.LengthSquared() < 1e-8f) return c;
        g = Vector2.Normalize(g);
        float lo = 0f, hi = MathF.Min(_step, c * 0.9f), best = c;
        for (int k = 0; k < 6; k++)
        {
            float a = lo + (hi - lo) / 3f, b = hi - (hi - lo) / 3f;
            float ca = ClearanceAt(p + g * a), cb = ClearanceAt(p + g * b);
            best = MathF.Max(best, MathF.Max(ca, cb));
            if (ca < cb) lo = a; else hi = b;
        }
        return best;
    }

    /// <summary>The widest way from the path line before <paramref name="cutFrom"/> to the path line after
    /// <paramref name="cutTo"/> (distances along <paramref name="line"/>), at most <see cref="WidestPassage"/>; 0 when the
    /// object leaves none.</summary>
    public float Passage(Vector2[] line, float cutFrom, float cutTo)
    {
        var (origin, u) = At(line, (cutFrom + cutTo) * 0.5f);
        var v = new Vector2(-u.Y, u.X);
        // two neighbouring points this clear of everything cannot have a face or an edge between them
        float least = _step * 0.75f;
        Vector2 PointOf((int I, int J) n) => origin + u * (n.I * _step) + v * (n.J * _step);
        (int, int) NodeOf(Vector2 p) => ((int)MathF.Round(Vector2.Dot(p - origin, u) / _step), (int)MathF.Round(Vector2.Dot(p - origin, v) / _step));

        var goals = new HashSet<(int, int)>(); var starts = new List<(int, int)>();
        float total = 0f;
        for (int s = 0; s + 1 < line.Length; s++) total += Vector2.Distance(line[s], line[s + 1]);
        for (float t = cutTo; t <= total; t += _step * 0.5f) goals.Add(NodeOf(At(line, t).Point));
        for (float t = 0f; t <= cutFrom; t += _step * 0.5f) { var n = NodeOf(At(line, t).Point); goals.Remove(n); starts.Add(n); }

        var raw = new Dictionary<(int, int), float>();
        float Raw((int, int) n) => raw.TryGetValue(n, out var c) ? c : raw[n] = ClearanceAt(PointOf(n));

        // The way over the grid's own points first. Moving a point to the middle of its lane gains at most one step, so only
        // the points within a step of that answer need it.
        float rough = Search(Reach, 0f, Raw);
        if (rough <= 0f) return 0f;
        float cap = MathF.Min(Reach, rough + _step);
        return 2f * Search(cap, rough, n => { float c = Raw(n); return c >= cap || c + _step < rough ? c : LaneAt(PointOf(n), c); });

        // Best first: the first goal reached is reached the widest way.
        float Search(float widest, float floor, Func<(int, int), float> worth)
        {
            var queue = new PriorityQueue<((int I, int J) N, float Way), float>();
            var seen = new HashSet<(int, int)>();
            void Offer((int, int) n, float way)
            {
                if (!seen.Add(n) || Raw(n) < least) return;
                float w = MathF.Min(way, worth(n));
                if (w >= floor) queue.Enqueue((n, w), -w);
            }
            foreach (var n in starts) Offer(n, widest);
            while (queue.TryDequeue(out var q, out _))
            {
                if (goals.Contains(q.N)) return q.Way;
                for (int di = -1; di <= 1; di++)
                    for (int dj = -1; dj <= 1; dj++)
                        if (di != 0 || dj != 0) Offer((q.N.I + di, q.N.J + dj), q.Way);
            }
            return 0f;
        }
    }

    /// <summary>The widest lane straight out from <paramref name="p"/> on one side, over ground that runs on without a break:
    /// which side of the object has the room. A lane <paramref name="p"/> itself stands in belongs to the side its middle is on,
    /// so a side that only narrows from there has none. Beside the passage as a diagnostic; no verdict reads it.</summary>
    public float LaneBeside(Vector2 p, Vector2 outward)
    {
        float best = 0f, atStart = 0f;
        for (float t = 0f; ; t += _step)
        {
            var at = p + outward * t;
            if (GroundAt(at) is not { } z || at.X < _window.Min.X || at.X > _window.Max.X || at.Y < _window.Min.Y || at.Y > _window.Max.Y) break;
            float c = ClearanceAt(at);
            if (t == 0f) atStart = c;
            if (c <= best) continue;
            float floor = _floorAt is null ? z : _floorAt(at.X, at.Y, z);
            if (_obj.Classify(new Vector3(at.X, at.Y, floor + (_clearance + _height) * 0.5f)) != ColumnPosition.Inside) best = c;
        }
        return best > atStart ? 2f * best : 0f;
    }

    static (Vector2 Point, Vector2 Dir) At(Vector2[] line, float s)
    {
        var dir = Vector2.UnitX;
        for (int k = 0; k + 1 < line.Length; k++)
        {
            float len = Vector2.Distance(line[k], line[k + 1]);
            if (len < 1e-3f) continue;
            dir = (line[k + 1] - line[k]) / len;
            if (s <= len) return (line[k] + dir * s, dir);
            s -= len;
        }
        return (line[^1], dir);
    }
}
