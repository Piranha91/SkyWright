using System.Numerics;
using Mutagen.Bethesda.Plugins;

namespace SkyWright.Engine;

/// <summary>The navmesh of one room as an NPC walks it: its triangles, and only the links its records give them. Two triangles that touch and are not linked are not joined: none was ever crossed in the lab.</summary>
public sealed class NpcNavGraph
{
    public readonly record struct Link(int To, bool Ledge);
    /// <summary>A place on the navmesh.</summary>
    public readonly record struct Place(int Tri, Vector3 P);
    /// <summary>A walked line: its points, each leg's triangle, and whether the leg is a drop off a ledge.</summary>
    public sealed record Route(IReadOnlyList<Vector3> Points, IReadOnlyList<int> Tris, IReadOnlyList<bool> Drops)
    {
        public float Length { get; } = Enumerable.Range(0, Points.Count - 1).Sum(i => Vector3.Distance(Points[i], Points[i + 1]));
    }

    const float Cell = 128;
    readonly List<Vector3[]> _tri = [];
    readonly List<Link[]> _links = [];
    readonly List<(FormKey Mesh, int Index)> _of = [];
    readonly List<float> _slope = [];
    readonly Dictionary<(int, int), List<int>> _grid = [];
    readonly Dictionary<FormKey, List<int>> _doors = [];
    /// <summary>The navmeshes outside this room that its links lead to, and how many of its links lead to no triangle at all.</summary>
    public IReadOnlySet<FormKey> LinksOut => _out;
    readonly HashSet<FormKey> _out = [];
    public int LinksBroken { get; }
    public int Count => _tri.Count;
    /// <summary>The navmesh and the triangle of it a triangle is, or is a part of.</summary>
    public (FormKey Mesh, int Index) Of(int tri) => _of[tri];
    public Vector3 Corner(int tri, int i) => _tri[tri][i];
    public Vector3 Middle(int tri) => (_tri[tri][0] + _tri[tri][1] + _tri[tri][2]) / 3;
    /// <summary>The triangles the navmesh marks as standing before a door.</summary>
    public IReadOnlyList<int> BeforeDoor(FormKey door) => _doors.GetValueOrDefault(door) ?? [];

    /// <param name="cuts">The navcuts that stand in the room: the ground under each, to its very edge, is there and no way leads over it.</param>
    public NpcNavGraph(IEnumerable<NavmeshGeometry> meshes, IReadOnlyList<AccessNavcut>? cuts = null)
    {
        var all = meshes.Where(m => !m.Deleted).ToList(); var at = new Dictionary<(FormKey, int), int>();
        foreach (var m in all)
            for (int i = 0; i < m.Triangles.Count; i++)
            {
                var t = m.Triangles[i];
                if (NavmeshReach.IsDeleted((ushort)t.Flags) || new[] { t.A, t.B, t.C }.Any(v => v < 0 || v >= m.Vertices.Count)) continue;
                Vector3 V(short v) => new(m.Vertices[v].X, m.Vertices[v].Y, m.Vertices[v].Z);
                Vector3[] c = [V(t.A), V(t.B), V(t.C)]; var n = Vector3.Cross(c[1] - c[0], c[2] - c[0]);
                at[(m.FormKey, i)] = _tri.Count; _of.Add((m.FormKey, i)); _tri.Add(c); _slope.Add(MathF.Abs(n.Z) < 1e-3f ? 10 : new Vector2(n.X, n.Y).Length() / MathF.Abs(n.Z));
            }
        foreach (var m in all)
        {
            for (int i = 0; i < m.Triangles.Count; i++)
            {
                if (!at.ContainsKey((m.FormKey, i))) continue;
                var t = m.Triangles[i]; short[] to = [t.EdgeLink01, t.EdgeLink12, t.EdgeLink20]; var mine = new Link[3];
                for (int e = 0; e < 3; e++)
                {
                    mine[e] = new(-1, false);
                    if (to[e] < 0) continue;
                    if ((t.Flags & (1 << e)) == 0) { if (at.TryGetValue((m.FormKey, to[e]), out int own)) mine[e] = new(own, false); continue; }
                    if (m.EdgeLinks is not { } table || to[e] >= table.Count) { LinksBroken++; continue; }
                    var x = table[to[e]];
                    if (!NavGraph.Traverses(NavGraph.LinkPolicy.Default, x.Type)) continue;
                    if (at.TryGetValue((x.Mesh, x.TriangleIndex), out int far)) mine[e] = new(far, x.Type == (int)NavGraph.EdgeLinkType.LedgeDown); else if (all.Any(o => o.FormKey == x.Mesh)) LinksBroken++; else _out.Add(x.Mesh);
                }
                _links.Add(mine);
            }
            foreach (var d in m.DoorTriangles ?? []) if (at.TryGetValue((m.FormKey, d.TriangleBeforeDoor), out int k)) (_doors.TryGetValue(d.Door, out var l) ? l : _doors[d.Door] = []).Add(k);
        }
        foreach (var c in cuts ?? []) CutAlong(c);
        var shut = Enumerable.Range(0, _tri.Count).Where(t => cuts?.Any(c => c.Holds(Middle(t), NpcPhysics.SamePlace)) == true).ToHashSet();
        if (shut.Count > 0) for (int t = 0; t < _tri.Count; t++) for (int e = 0; e < 3; e++) if (shut.Contains(t) || shut.Contains(_links[t][e].To)) _links[t][e] = new(-1, false);
        for (int i = 0; i < _tri.Count; i++)
        {
            if (shut.Contains(i)) continue;
            var c = _tri[i]; var (min, max) = (Vector3.Min(c[0], Vector3.Min(c[1], c[2])), Vector3.Max(c[0], Vector3.Max(c[1], c[2])));
            for (int x = F(min.X); x <= F(max.X); x++) for (int y = F(min.Y); y <= F(max.Y); y++) (_grid.TryGetValue((x, y), out var l) ? l : _grid[(x, y)] = []).Add(i);
        }
    }

    // ---- a navcut's edges -------------------------------------------------------------------------------------------------------

    /// <summary>Splits the triangles a navcut reaches along its four sides, so that each lies wholly under it or wholly beside it.</summary>
    void CutAlong(AccessNavcut cut)
    {
        if (cut.Box is null && cut.World.IsEmpty) return;
        Vector3 lo = new(cut.World.Min.X, cut.World.Min.Y, cut.World.Min.Z), hi = new(cut.World.Max.X, cut.World.Max.Y, cut.World.Max.Z);
        (Vector3 middle, Vector3 half, Matrix4x4 turn) = cut.Box ?? ((lo + hi) / 2, (hi - lo) / 2, Matrix4x4.Identity);
        Vector2 o = D(middle), x = D(Vector3.TransformNormal(Vector3.UnitX, turn)), y = D(Vector3.TransformNormal(Vector3.UnitY, turn)); if (x.LengthSquared() < 0.25f || y.LengthSquared() < 0.25f) return;
        x = Vector2.Normalize(x); y = Vector2.Normalize(y);
        foreach (var (axis, at) in new[] { (x, half.X), (x, -half.X), (y, half.Y), (y, -half.Y) })
            for (int t = 0; t < _tri.Count; t++)
                for (int e = 0; e < 3 && Near(t); e++)
                {
                    float a = Vector2.Dot(D(_tri[t][e]) - o, axis) - at, b = Vector2.Dot(D(_tri[t][(e + 1) % 3]) - o, axis) - at;
                    if (a * b < 0 && MathF.Abs(a) > 0.02f && MathF.Abs(b) > 0.02f) { Split(t, e, a / (a - b)); e = -1; }
                }

        bool Near(int t)
        {
            var c = _tri[t]; float z0 = MathF.Min(c[0].Z, MathF.Min(c[1].Z, c[2].Z)), z1 = MathF.Max(c[0].Z, MathF.Max(c[1].Z, c[2].Z)); float tall = half.Length();
            if (z1 < middle.Z - tall - NpcPhysics.SamePlace || z0 > middle.Z + tall) return false;
            foreach (var (axis, h) in new[] { (x, half.X), (y, half.Y) }) { var d = c.Select(v => Vector2.Dot(D(v) - o, axis)).ToArray(); if (d.Min() >= h || d.Max() <= -h) return false; }
            return true;
        }
    }

    /// <summary>Splits an edge at a place on it, and with it both triangles that share it.</summary>
    void Split(int tri, int edge, float at)
    {
        Vector3 a = _tri[tri][edge], b = _tri[tri][(edge + 1) % 3];
        var over = new List<(int Tri, int Edge)>(); for (int t = 0; t < _tri.Count; t++) for (int e = 0; e < 3; e++) if (_links[t][e].To == tri && t != tri && Same(t, e)) over.Add((t, e));
        int more = Halve(tri, edge, at);
        foreach (var (t, e) in over)
        {
            bool turned = Vector3.DistanceSquared(_tri[t][e], b) < 1; int far = Halve(t, e, turned ? 1 - at : at); var (byA, byB) = turned ? (far, t) : (t, far);
            _links[byA][0] = _links[byA][0] with { To = tri }; _links[byB][0] = _links[byB][0] with { To = more };
            if (_links[tri][0].To == t) { _links[tri][0] = _links[tri][0] with { To = byA }; _links[more][0] = _links[more][0] with { To = byB }; }
        }
        bool Same(int t, int e) { Vector3 p = _tri[t][e], q = _tri[t][(e + 1) % 3]; return Vector3.DistanceSquared(p, a) < 1 && Vector3.DistanceSquared(q, b) < 1 || Vector3.DistanceSquared(p, b) < 1 && Vector3.DistanceSquared(q, a) < 1; }
    }

    /// <summary>Splits one triangle from a place on an edge to the corner opposite. Its first edge, and the new triangle's, are then the two halves of that edge.</summary>
    int Halve(int tri, int edge, float at)
    {
        var c = _tri[tri]; var l = _links[tri]; Vector3 a = c[edge], b = c[(edge + 1) % 3], o = c[(edge + 2) % 3], p = Vector3.Lerp(a, b, at); int more = _tri.Count;
        // what leads in over the edge that goes to the new triangle leads there now
        for (int t = 0; t < _tri.Count; t++) for (int e = 0; e < 3; e++) if (t != tri && _links[t][e].To == tri && (_tri[t][e] + _tri[t][(e + 1) % 3]) / 2 is var m && Away(m, b, o) < MathF.Min(Away(m, o, a), Away(m, a, b))) _links[t][e] = _links[t][e] with { To = more };
        _tri[tri] = [a, p, o]; _links[tri] = [l[edge], new(more, false), l[(edge + 2) % 3]];
        _of.Add(_of[tri]); _tri.Add([p, b, o]); _links.Add([l[edge], l[(edge + 1) % 3], new(tri, false)]); _slope.Add(_slope[tri]);
        foreach (var d in _doors.Values) if (d.Contains(tri)) d.Add(more);
        return more;
        static float Away(Vector3 m, Vector3 p, Vector3 q) { var d = q - p; float t = d.LengthSquared() is var s and > 0 ? Math.Clamp(Vector3.Dot(m - p, d) / s, 0, 1) : 0; return Vector3.Distance(m, p + d * t); }
    }

    static int F(float v) => (int)MathF.Floor(v / Cell);
    static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
    static Vector2 D(Vector3 v) => new(v.X, v.Y);
    /// <summary>The highest ground one stands on or steps on to within <paramref name="reach"/> of a place: that of its triangle and of those linked to it. What rises no more than a step above it is no obstacle, on a stair or a steep ramp either.</summary>
    public float TopOf(int tri, Vector3 p, float reach)
    {
        float top = p.Z; if (reach <= 0) return top; _reached.Clear(); _reached.Add(tri);
        for (int i = 0; i < _reached.Count && i < 64; i++)
        {
            int t = _reached[i]; var c = _tri[t]; var q = Closest(t, D(p)); float away = Vector2.Distance(q, D(p)); if (away > reach) continue;
            top = MathF.Max(top, MathF.Min(HeightAt(t, q) + _slope[t] * (reach - away), MathF.Max(c[0].Z, MathF.Max(c[1].Z, c[2].Z))));
            foreach (var l in _links[t]) if (l.To >= 0 && !l.Ledge && !_reached.Contains(l.To)) _reached.Add(l.To);
        }
        return top;
    }
    readonly List<int> _reached = [];
    public Link LinkOf(int tri, int edge) => _links[tri][edge];

    public float HeightAt(int tri, Vector2 p)
    {
        var c = _tri[tri]; var n = Vector3.Cross(c[1] - c[0], c[2] - c[0]);
        return MathF.Abs(n.Z) < 1e-3f ? c[0].Z : c[0].Z - ((p.X - c[0].X) * n.X + (p.Y - c[0].Y) * n.Y) / n.Z;
    }
    bool Holds(int tri, Vector2 p, float slack = 1e-2f)
    {
        var c = _tri[tri]; float s = MathF.Sign(Cross(D(c[1] - c[0]), D(c[2] - c[0]))); if (s == 0) return false;
        for (int i = 0; i < 3; i++) { var e = D(c[(i + 1) % 3] - c[i]); if (s * Cross(e, p - D(c[i])) < -slack * e.Length()) return false; }
        return true;
    }
    Vector2 Closest(int tri, Vector2 p)
    {
        if (Holds(tri, p, 0)) return p;
        var c = _tri[tri]; Vector2 best = default; float d = float.MaxValue;
        for (int i = 0; i < 3; i++)
        {
            Vector2 a = D(c[i]), e = D(c[(i + 1) % 3]) - a; float t = e.LengthSquared() is var l and > 0 ? Math.Clamp(Vector2.Dot(p - a, e) / l, 0, 1) : 0; var q = a + e * t;
            if (Vector2.DistanceSquared(p, q) is var x && x < d) { d = x; best = q; }
        }
        return best;
    }

    /// <summary>The nearest place on the navmesh to a point, within <paramref name="reach"/> on the plan and <paramref name="height"/> up or down; of several storeys under the point, the one nearest in height.</summary>
    public Place? Nearest(Vector3 p, float reach, float height)
    {
        Place? best = null; float d = float.MaxValue; var at = D(p);
        for (int x = F(p.X - reach); x <= F(p.X + reach); x++)
            for (int y = F(p.Y - reach); y <= F(p.Y + reach); y++)
                foreach (int i in _grid.GetValueOrDefault((x, y)) ?? [])
                {
                    var q = Closest(i, at); float away = Vector2.Distance(q, at); if (away > reach) continue;
                    float z = HeightAt(i, q), dz = MathF.Abs(z - p.Z); if (dz > height) continue;
                    if (away + dz * 0.25f is var score && score < d) { d = score; best = new(i, new(q, z)); }
                }
        return best;
    }

    /// <summary>Walks straight from a place toward a point as long as linked triangles go on: where it ends, and whether it got there.</summary>
    public (Place End, bool Arrived) Straight(Place from, Vector2 to, List<(Vector3 P, int Tri)>? legs = null)
    {
        int tri = from.Tri, came = -1; Vector2 a = D(from.P), dir = to - a; float t = 0;
        for (int guard = 0; guard < 256; guard++)
        {
            var c = _tri[tri]; float s = MathF.Sign(Cross(D(c[1] - c[0]), D(c[2] - c[0]))), exit = float.MaxValue; int edge = -1;
            for (int i = 0; i < 3; i++)
            {
                var e = D(c[(i + 1) % 3] - c[i]); float toward = s * Cross(e, dir); if (toward >= -1e-6f) continue;   // the line does not leave by this edge
                float x = s * Cross(e, D(c[i]) - a) / toward; if (x < exit) { exit = x; edge = i; }
            }
            if (edge < 0 || exit >= 1) return (new(tri, new(to, HeightAt(tri, to))), true);
            t = MathF.Max(t, exit); var link = _links[tri][edge];
            if (link.To < 0 || link.Ledge || link.To == came) { var q = a + dir * Math.Clamp(t, 0, 1); return (new(tri, new(q, HeightAt(tri, q))), false); }
            if (legs is not null) { var x = a + dir * Math.Clamp(t, 0, 1); legs.Add((new(x, HeightAt(tri, x)), tri)); }
            came = tri; tri = link.To;
        }
        return (from, false);
    }

    /// <summary>The ways from one place to every triangle its links lead to.</summary>
    public sealed class Tree(Place from, int count)
    {
        public readonly Place From = from; internal readonly float[] Far = [.. Enumerable.Repeat(float.MaxValue, count)]; internal readonly (int Tri, int Edge)[] Came = new (int, int)[count]; internal readonly Vector3[] Entry = new Vector3[count];
        public bool Reaches(int tri) => Far[tri] < float.MaxValue;
        public float Distance(int tri) => Far[tri];
        /// <summary>How far a point of a triangle is from where the tree starts, by the navmesh alone.</summary>
        public float Distance(int tri, Vector3 p) => Far[tri] == float.MaxValue ? 1e6f : Far[tri] + Vector3.Distance(Entry[tri], p);
    }

    public Tree From(Place start)
    {
        var tree = new Tree(start, Count); var at = tree.Entry; var q = new PriorityQueue<int, float>(); var done = new bool[Count];
        tree.Far[start.Tri] = 0; tree.Came[start.Tri] = (-1, -1); at[start.Tri] = start.P; q.Enqueue(start.Tri, 0);
        while (q.TryDequeue(out int k, out _))
        {
            if (done[k]) continue; done[k] = true;
            for (int e = 0; e < 3; e++)
            {
                var l = _links[k][e]; if (l.To < 0 || done[l.To]) continue;
                // through the point of the edge nearest to where the way entered, kept off its ends
                Vector3 a = _tri[k][e], b = _tri[k][(e + 1) % 3]; float len = Vector3.Distance(a, b), keep = len > 0 ? MathF.Min(0.5f, NpcPhysics.Radius / len) : 0.5f;
                float t = len > 0 ? Math.Clamp(Vector3.Dot(at[k] - a, b - a) / (len * len), keep, 1 - keep) : 0; var p = Vector3.Lerp(a, b, t);
                float d = tree.Far[k] + Vector3.Distance(at[k], p);
                if (d < tree.Far[l.To]) { tree.Far[l.To] = d; tree.Came[l.To] = (k, e); at[l.To] = p; q.Enqueue(l.To, d); }
            }
        }
        return tree;
    }

    /// <summary>The line an NPC would take along the tree's way: pulled taut through the linked edges, a body's half width off their ends.</summary>
    public Route Taut(Tree tree, Place to)
    {
        var chain = new List<(int Tri, int Edge)>(); for (int k = to.Tri; tree.Came[k].Tri >= 0; k = tree.Came[k].Tri) chain.Add(tree.Came[k]); chain.Reverse();
        var points = new List<Vector3> { tree.From.P }; var tris = new List<int>(); var drops = new List<bool>(); int first = 0; int now = tree.From.Tri; var start = tree.From.P;
        for (int i = 0; i <= chain.Count; i++)
        {
            bool end = i == chain.Count, ledge = !end && _links[chain[i].Tri][chain[i].Edge].Ledge;
            if (!end && !ledge) continue;
            var target = to.P; if (ledge) { var (t, e) = chain[i]; target = (_tri[t][e] + _tri[t][(e + 1) % 3]) / 2; }
            Pull(start, chain.GetRange(first, i - first), target, end ? to.Tri : chain[i].Tri);
            if (ledge)
            {
                now = _links[chain[i].Tri][chain[i].Edge].To; var down = Closest(now, D(target)); start = new(down, HeightAt(now, down)); points.Add(start); tris.Add(now); drops.Add(true); first = i + 1;
            }
        }
        return Straighten(new(points, tris, drops), to.Tri);

        void Pull(Vector3 from, List<(int Tri, int Edge)> through, Vector3 goal, int last)
        {
            // the edges as left and right ends seen on the way out of each triangle
            var gates = new List<(Vector3 L, Vector3 R)>();
            foreach (var (t, e) in through)
            {
                var c = _tri[t]; Vector3 a = c[e], b = c[(e + 1) % 3]; if (Cross(D(c[1] - c[0]), D(c[2] - c[0])) < 0) (a, b) = (b, a);
                float len = Vector2.Distance(D(a), D(b)), k = len > 2 * (NpcPhysics.Radius + 1) ? (NpcPhysics.Radius + 1) / len : 0.5f; gates.Add((Vector3.Lerp(b, a, k), Vector3.Lerp(a, b, k)));
            }
            gates.Add((goal, goal));
            var corners = new List<(Vector2 P, int Gate)>(); Vector2 apex = D(from), left = apex, right = apex; int li = -1, ri = -1;
            for (int i = 0; i < gates.Count; i++)
            {
                Vector2 l = D(gates[i].L), r = D(gates[i].R);
                if (Cross(right - apex, r - apex) >= 0 || right == apex)
                {
                    if (right == apex || left == apex || Cross(left - apex, r - apex) < 0) { right = r; ri = i; }
                    else { corners.Add((left, li)); apex = left; i = li; right = apex; left = apex; ri = li; continue; }
                }
                if (Cross(left - apex, l - apex) <= 0 || left == apex)
                {
                    if (left == apex || right == apex || Cross(right - apex, l - apex) > 0) { left = l; li = i; }
                    else { corners.Add((right, ri)); apex = right; i = ri; right = apex; left = apex; li = ri; continue; }
                }
            }
            corners.Add((D(goal), gates.Count - 1));
            // the line's height where it crosses each edge, so that every leg lies in one triangle
            var p = D(from); int gate = 0;
            foreach (var (corner, at) in corners)
            {
                for (; gate <= at; gate++)
                {
                    Vector3 x;
                    if (gate == gates.Count - 1) x = goal;
                    else
                    {
                        Vector2 a = D(gates[gate].R), e = D(gates[gate].L) - a, d = corner - p; float over = Cross(d, e);
                        float t = e.LengthSquared() < 1e-6f ? 0 : MathF.Abs(over) < 1e-6f ? Vector2.Dot(corner - a, e) / e.LengthSquared() : Cross(p - a, d) / -over; x = Vector3.Lerp(gates[gate].R, gates[gate].L, Math.Clamp(t, 0, 1));
                    }
                    points.Add(x); tris.Add(gate < through.Count ? through[gate].Tri : last); drops.Add(false);
                }
                p = corner;
            }
        }
    }

    /// <summary>A way with every stretch made straight that the navmesh leaves room for on both sides. The pulled way keeps to the strip of
    /// triangles the search came through; this one does not, so how the ground is cut into triangles does not decide where a body walks.</summary>
    Route Straighten(Route way, int last)
    {
        var points = new List<Vector3> { way.Points[0] }; var tris = new List<int>(); var drops = new List<bool>(); int n = way.Points.Count;
        int TriAt(int i) => i < way.Tris.Count ? way.Tris[i] : last;
        for (int i = 0; i + 1 < n;)
        {
            // the furthest point a straight line leads to: further by twice each time, then back to where it stopped
            int good = i + 1; List<(Vector3 P, int Tri)>? legs = null;
            if (!way.Drops[i])
            {
                int bad = i + 1, end = i + 1; while (end < n - 1 && !way.Drops[end] && end - i < 128) end++;
                for (int step = 2; ; step *= 2)
                {
                    int j = Math.Min(i + step, end); if (j <= good) break;
                    if (Line(i, j) is { } l) { good = j; legs = l; if (j == end) break; } else { bad = j; break; }
                }
                while (bad - good > 1) { int j = (good + bad) / 2; if (Line(i, j) is { } l) { good = j; legs = l; } else bad = j; }
            }
            if (legs is null) { points.Add(way.Points[i + 1]); tris.Add(way.Tris[i]); drops.Add(way.Drops[i]); }
            else foreach (var (p, t) in legs) { points.Add(p); tris.Add(t); drops.Add(false); }
            i = good;
        }
        return new(points, tris, drops);

        List<(Vector3, int)>? Line(int i, int j)
        {
            Vector3 a = way.Points[i], b = way.Points[j]; Vector2 d = D(b - a); float len = d.Length(); if (len < 1) return null; d /= len; var side = new Vector2(-d.Y, d.X);
            var from = new Place(TriAt(i), a); float inset = MathF.Min(len / 3, 2 * NpcPhysics.Radius);
            // room beside it, but for its two ends: a start or a seat may lie by the navmesh's edge
            foreach (int s in new[] { 1, -1 })
            {
                var near = Straight(from, D(a) + d * inset); if (!near.Arrived) near = Straight(from, D(a) + d * inset + side * 0.05f); if (!near.Arrived) return null;
                var beside = Straight(near.End, D(near.End.P) + side * (s * NpcPhysics.Radius)); if (!beside.Arrived || !Straight(beside.End, D(b) - d * inset + side * (s * NpcPhysics.Radius)).Arrived) return null;
            }
            // a line that runs along edges and through corners is taken a hair to one side
            foreach (float off in new[] { 0f, 0.05f, -0.05f })
            {
                var legs = new List<(Vector3, int)>(); var (end, arrived) = Straight(off == 0 ? from : On(from.Tri, a + new Vector3(side * off, 0)), D(b) + side * off, legs);
                if (arrived && MathF.Abs(end.P.Z - b.Z) < 4) { legs.Add((b, end.Tri)); return legs; }
            }
            return null;
        }
    }

    // ---- crossing an edge, and the parts of the navmesh -------------------------------------------------------------------------

    /// <summary>A stretch of a triangle's edge as a stretch of the linked triangle's: which edge there, and from where to where along it. Null: the two do not lie along each other.</summary>
    public (int Tri, int Edge, double From, double To)? Across(int tri, int edge, double from, double to)
    {
        int far = _links[tri][edge].To; if (far < 0) return null;
        Vector3 a = _tri[tri][edge], b = _tri[tri][(edge + 1) % 3]; int best = 0; float off = float.MaxValue;
        for (int e = 0; e < 3; e++)
        {
            Vector3 p = _tri[far][e], q = _tri[far][(e + 1) % 3]; float d = MathF.Min(Vector3.Distance(a, p) + Vector3.Distance(b, q), Vector3.Distance(a, q) + Vector3.Distance(b, p));
            if (d < off) { off = d; best = e; }
        }
        Vector2 o = D(_tri[far][best]), dir = D(_tri[far][(best + 1) % 3]) - o; double l = dir.LengthSquared(); if (l < 1e-6) return null;
        double At(double t) { double x = a.X + (b.X - (double)a.X) * t - o.X, y = a.Y + (b.Y - (double)a.Y) * t - o.Y; return Math.Clamp((x * dir.X + y * dir.Y) / l, 0, 1); }
        double s = At(from), u = At(to); return Math.Abs(u - s) < 1e-6 ? null : (far, best, Math.Min(s, u), Math.Max(s, u));
    }
    /// <summary>Whether a link one can walk, and not only drop by, leads from one triangle to another.</summary>
    public bool Linked(int from, int to) { foreach (var l in _links[from]) if (l.To == to && !l.Ledge) return true; return false; }

    /// <summary>The edges of other triangles whose links lead into a triangle.</summary>
    public IReadOnlyList<(int Tri, int Edge)> Into(int tri)
    {
        if (_into is null)
        {
            _into = [.. Enumerable.Range(0, Count).Select(_ => new List<(int, int)>())];
            for (int t = 0; t < Count; t++) for (int e = 0; e < 3; e++) if (_links[t][e].To is >= 0 and var to) _into[to].Add((t, e));
        }
        return _into[tri];
    }
    List<(int Tri, int Edge)>[]? _into;
    /// <summary>The place on a triangle nearest to a point.</summary>
    public Place On(int tri, Vector3 p) { var q = Closest(tri, D(p)); return new(tri, new(q, HeightAt(tri, q))); }

    /// <summary>Which linked part of the navmesh a triangle is of, whatever way its links lead.</summary>
    public int PartOf(int tri) => (_part ??= Parts())[tri];
    /// <summary>Whether every link leads back, so that what one place of a part reaches every other does.</summary>
    public bool BothWays { get { _part ??= Parts(); return _both; } }
    int[]? _part; bool _both;
    int[] Parts()
    {
        var up = Enumerable.Range(0, Count).ToArray(); int Top(int i) { while (up[i] != i) i = up[i] = up[up[i]]; return i; }
        _both = true;
        for (int t = 0; t < Count; t++) foreach (var l in _links[t]) if (l.To >= 0) { up[Top(t)] = Top(l.To); _both &= !l.Ledge && _links[l.To].Any(b => b.To == t); }
        return [.. Enumerable.Range(0, Count).Select(Top)];
    }
}
