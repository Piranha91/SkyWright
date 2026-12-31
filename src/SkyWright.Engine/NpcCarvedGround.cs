using System.Numerics;

namespace SkyWright.Engine;

/// <summary>The navmesh of a room with everything a body has no room at cut away, by cutting and not by sampling: a triangle is halved until each piece is open as a whole (a body fits at every place of it), closed as a whole,
/// or smaller than <see cref="Finest"/>. So "no way" holds for every way, up to that size, and does not rest on where a grid was laid. A piece is halved only where a search has come up to it.</summary>
sealed class NpcCarvedGround(NpcNavGraph nav, NpcObstacles solids, IReadOnlySet<int> inside, Vector3 start)
{
    /// <summary>The half size of the smallest pieces. Gaps from 48 were walked and those to 44 not, so what is said of a gap is right to well within what was measured.</summary>
    public const float Finest = 1;
    /// <summary>How far from where a person starts inside of something that thing is not in the way.</summary>
    const float Leaving = 72;

    enum Mark : byte { Unknown, Open, Closed, Mixed }
    /// <summary>A place in a triangle, by its shares of the second and third corner. Halving keeps them exact.</summary>
    readonly record struct At(double U, double V);
    sealed class Piece(int tri, At a, At b, At c) { public readonly int Tri = tri; public readonly At A = a, B = b, C = c; public Mark Mark; public int Owner = -1; public float Size; public Vector3 Middle; public Piece? One, Two; public Piece? Up; }

    readonly Piece?[] _whole = new Piece?[nav.Count];
    Piece Whole(int tri) => _whole[tri] ??= new(tri, new(0, 0), new(1, 0), new(0, 1));

    Vector3 Point(int tri, At p) { Vector3 a = nav.Corner(tri, 0), b = nav.Corner(tri, 1), c = nav.Corner(tri, 2); return a + (b - a) * (float)p.U + (c - a) * (float)p.V; }
    static float Plan(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Y), new(b.X, b.Y));

    Mark MarkOf(Piece p)
    {
        if (p.Mark != Mark.Unknown) return p.Mark;
        Vector3 a = Point(p.Tri, p.A), b = Point(p.Tri, p.B), c = Point(p.Tri, p.C), m = (a + b + c) / 3; p.Middle = m;
        p.Size = MathF.Max(Plan(m, a), MathF.Max(Plan(m, b), Plan(m, c))); float dz = MathF.Max(MathF.Abs(a.Z - m.Z), MathF.Max(MathF.Abs(b.Z - m.Z), MathF.Abs(c.Z - m.Z)));
        float away = Plan(m, start); bool leaving = inside.Count > 0 && away <= Leaving; Func<int, bool>? ignore = leaving ? inside.Contains : null;
        if (p.Size <= Finest) { var at = solids.At(m, m, nav.TopOf(p.Tri, m, NpcPhysics.Radius), NpcPhysics.Radius, -1, ignore); p.Owner = at.Owner; return p.Mark = at.Room == NpcRoom.Stopped ? Mark.Closed : Mark.Open; }
        // a piece that is only partly near the start is asked as if it were not; what that closes is cut further
        bool partly = inside.Count > 0 && MathF.Abs(away - Leaving) < p.Size; if (partly) ignore = null;
        var (stopped, owner) = solids.Over(m, p.Size, dz, MathF.Max(m.Z - dz, nav.TopOf(p.Tri, m, NpcPhysics.Radius - p.Size)), MathF.Max(m.Z + dz, nav.TopOf(p.Tri, m, NpcPhysics.Radius + p.Size)), ignore); p.Owner = owner;
        return p.Mark = stopped switch { false => Mark.Open, true when !partly => Mark.Closed, _ => Mark.Mixed };
    }

    void Halve(Piece p)
    {
        if (p.One is not null) return;
        float ab = Plan(Point(p.Tri, p.A), Point(p.Tri, p.B)), bc = Plan(Point(p.Tri, p.B), Point(p.Tri, p.C)), ca = Plan(Point(p.Tri, p.C), Point(p.Tri, p.A));
        var (x, y, z) = ab >= bc && ab >= ca ? (p.A, p.B, p.C) : bc >= ca ? (p.B, p.C, p.A) : (p.C, p.A, p.B); At m = new((x.U + y.U) / 2, (x.V + y.V) / 2);
        p.One = new(p.Tri, x, m, z); p.Two = new(p.Tri, m, y, z);
    }

    static double Cross(At a, At b, At p) => (b.U - a.U) * (p.V - a.V) - (b.V - a.V) * (p.U - a.U);

    /// <summary>The part of a stretch that lies in a piece or along its rim; null where they meet in a point or not at all.</summary>
    static (At, At)? Shared(Piece p, At s, At t)
    {
        double from = 0, to = 1;
        foreach (var (a, b) in new[] { (p.A, p.B), (p.B, p.C), (p.C, p.A) })
        {
            double x = Cross(a, b, s), y = Cross(a, b, t); const double none = 1e-11;
            if (x < -none && y < -none) return null;
            if (x < -none) from = Math.Max(from, x / (x - y)); else if (y < -none) to = Math.Min(to, x / (x - y));
        }
        double du = t.U - s.U, dv = t.V - s.V; if ((to - from) * Math.Sqrt(du * du + dv * dv) < 1e-6) return null;
        return (new(s.U + du * from, s.V + dv * from), new(s.U + du * to, s.V + dv * to));
    }

    static void Along(Piece p, At s, At t, List<(Piece, At, At)> into)
    {
        if (Shared(p, s, t) is not var (a, b)) return;
        if (p.One is null) { into.Add((p, a, b)); return; }
        Along(p.One, s, t, into); Along(p.Two!, s, t, into);
    }

    Piece PieceAt(NpcNavGraph.Place at)
    {
        Vector3 a = nav.Corner(at.Tri, 0), b = nav.Corner(at.Tri, 1) - a, c = nav.Corner(at.Tri, 2) - a, p = at.P - a; double over = (double)b.X * c.Y - (double)b.Y * c.X;
        At w = Math.Abs(over) < 1e-9 ? new(1 / 3.0, 1 / 3.0) : new(((double)p.X * c.Y - (double)p.Y * c.X) / over, ((double)b.X * p.Y - (double)b.Y * p.X) / over);
        var piece = Whole(at.Tri);
        while (MarkOf(piece) == Mark.Mixed || piece.One is not null)
        {
            Halve(piece); double Least(Piece q) => Math.Min(Cross(q.A, q.B, w), Math.Min(Cross(q.B, q.C, w), Cross(q.C, q.A, w)));
            piece = Least(piece.One!) >= Least(piece.Two!) ? piece.One! : piece.Two!;
        }
        return piece;
    }

    // two open pieces with a way both ways between them are joined, whatever search found it
    static Piece Top(Piece p) { while (p.Up is { } up) { if (up.Up is { } over) p.Up = over; p = up; } return p; }
    static void Join(Piece a, Piece b) { a = Top(a); b = Top(b); if (a != b) b.Up = a; }

    /// <summary>One search, from a start on or from the goals back. It takes the piece nearest its aim first, by the navmesh alone, and a doubtful one the later the smaller it is.</summary>
    sealed class Search(NpcNavGraph.Tree aim, bool back)
    {
        public readonly bool Back = back; public readonly HashSet<Piece> Seen = []; public readonly Dictionary<Piece, List<(At, At)>> Doubtful = []; public readonly PriorityQueue<Piece, float> Next = new(); public readonly Dictionary<int, double> Edge = [];
        public void Put(Piece p, bool open) => Next.Enqueue(p, aim.Distance(p.Tri, p.Middle) + (open ? 0 : 200 / MathF.Max(p.Size, 0.5f)));
    }

    static int EdgeOf(At a, At b) => a.V == 0 && b.V == 0 ? 0 : a.U == 0 && b.U == 0 ? 2 : Math.Abs(a.U + a.V - 1) < 1e-12 && Math.Abs(b.U + b.V - 1) < 1e-12 ? 1 : -1;
    static double On(int edge, At x) => edge switch { 0 => x.U, 1 => x.V, _ => 1 - x.V };
    static At Of(int edge, double t) => edge switch { 0 => new(t, 0), 1 => new(1 - t, t), _ => new(0, 1 - t) };

    /// <summary>Takes a search one piece further; false: there is nothing left to take.</summary>
    bool Step(Search s, List<(Piece To, At, At)> met)
    {
        if (!s.Next.TryDequeue(out var p, out _)) return false;
        met.Clear(); bool open = p.Mark == Mark.Open;
        if (!open) { Halve(p); s.Doubtful.Remove(p, out var by); foreach (var (a, b) in by!) Along(p, a, b, met); }
        else
            foreach (var (a, b) in new[] { (p.A, p.B), (p.B, p.C), (p.C, p.A) })
            {
                Along(Whole(p.Tri), a, b, met); int edge = EdgeOf(a, b); if (edge < 0) continue;
                if (!s.Back)
                {
                    var link = nav.LinkOf(p.Tri, edge);
                    if (link.To >= 0 && !link.Ledge && nav.Across(p.Tri, edge, On(edge, a), On(edge, b)) is var (far, e, x, y)) Along(Whole(far), Of(e, x), Of(e, y), met);
                    else if (link.To >= 0 && link.Ledge)
                        foreach (var d in Drops(p.Tri, edge))
                            if (d.At >= Math.Min(On(edge, a), On(edge, b)) && d.At <= Math.Max(On(edge, a), On(edge, b))) { if (d.Down is { } down) met.Add((down, down.A, down.B)); else s.Edge[d.Owner] = s.Edge.GetValueOrDefault(d.Owner) + DropsApart; }
                }
                else
                    foreach (var (from, e) in nav.Into(p.Tri))
                        if (!nav.LinkOf(from, e).Ledge && nav.Across(from, e, 0, 1) is var (_, mine, x0, x1) && mine == edge)
                        {
                            // the same stretch on the edge the link comes from
                            Vector3 o = Point(from, Of(e, 0)), d = Point(from, Of(e, 1)) - o; float l = d.X * d.X + d.Y * d.Y; if (l < 1e-6f) continue;
                            double T(At at) { var q = Point(p.Tri, at) - o; return Math.Clamp(((double)q.X * d.X + (double)q.Y * d.Y) / l, 0, 1); }
                            double x = T(a), y = T(b); if (Math.Abs(x - y) >= 1e-6) Along(Whole(from), Of(e, Math.Min(x, y)), Of(e, Math.Max(x, y)), met);
                        }
            }
        // back over a drop: from those places of the edge above from which one comes down on this very piece
        if (open && s.Back)
            foreach (var (from, e) in Above(p.Tri))
                foreach (var d in Drops(from, e))
                    if (d.Down == p) Along(Whole(from), Of(e, Math.Max(0, d.At - 1e-3)), Of(e, Math.Min(1, d.At + 1e-3)), met);
                    else if (d.Down is null) s.Edge.TryAdd(d.Owner, DropsApart);
        foreach (var (q, a, b) in met)
            switch (MarkOf(q))
            {
                case Mark.Open:
                    if (open && (q.Tri == p.Tri || nav.Linked(p.Tri, q.Tri) && nav.Linked(q.Tri, p.Tri))) Join(p, q);
                    if (s.Seen.Add(q)) s.Put(q, true);
                    break;
                case Mark.Closed: s.Edge[q.Owner] = s.Edge.GetValueOrDefault(q.Owner) + Plan(Point(q.Tri, a), Point(q.Tri, b)); break;
                default: if (s.Doubtful.TryGetValue(q, out var l2)) l2.Add((a, b)); else { s.Doubtful[q] = [(a, b)]; s.Put(q, false); } break;
            }
        return true;
    }

    // ---- drops ----------------------------------------------------------------------------------------------------------------------

    /// <summary>How far apart the places of a ledge are from which a drop is tried.</summary>
    const float DropsApart = 11;
    readonly Dictionary<(int, int), List<(double At, Piece? Down, int Owner)>> _drops = [];
    readonly Dictionary<int, List<(int Tri, int Edge)>> _above = [];
    /// <summary>The ledges of other triangles, or of others' neighbours, from which one may come down on a triangle: a body may land a little past the one the link names.</summary>
    List<(int, int)> Above(int tri)
    {
        if (_above.Count == 0)
        {
            _above[-1] = [];
            for (int t = 0; t < nav.Count; t++) for (int e = 0; e < 3; e++) if (nav.LinkOf(t, e) is { To: >= 0 and var to, Ledge: true })
                        foreach (int on in Drops(t, e).Select(d => d.Down?.Tri ?? to).Distinct()) (_above.TryGetValue(on, out var l) ? l : _above[on] = []).Add((t, e));
        }
        return _above.GetValueOrDefault(tri) ?? [];
    }
    /// <summary>The drops from an edge that is a ledge: from where along it, and the piece one comes down on (null: something stops it, <c>Owner</c>).</summary>
    List<(double At, Piece? Down, int Owner)> Drops(int tri, int edge)
    {
        if (_drops.TryGetValue((tri, edge), out var known)) return known;
        var res = _drops[(tri, edge)] = []; int to = nav.LinkOf(tri, edge).To; Vector3 a = Point(tri, Of(edge, 0)), b = Point(tri, Of(edge, 1)); int n = Math.Max(1, (int)MathF.Ceiling(Plan(a, b) / DropsApart));
        for (int i = 0; i < n; i++)
        {
            double t = (i + 0.5) / n; var from = Vector3.Lerp(a, b, (float)t); var (land, met) = solids.Landing(nav, from, to, -1, inside.Count > 0 && Plan(from, start) <= Leaving ? inside.Contains : null);
            var down = met.Room == NpcRoom.Stopped ? null : PieceAt(land); if (down is { Mark: not Mark.Open }) { met = new(NpcRoom.Stopped, down.Owner, NpcContactWhy.Solid); down = null; }
            res.Add((t, down, met.Owner));
        }
        return res;
    }

    readonly List<Search> _round = [];

    /// <summary>Whether a body gets from one place to any of others. Both ends are searched in turn: where there is no way, the smaller of the two grounds is gone round and the other need not be.</summary>
    public bool Reaches(NpcNavGraph.Place from, IReadOnlyList<NpcNavGraph.Place> goals)
    {
        var at = PieceAt(from); var ends = goals.Select(g => (Place: g, Piece: PieceAt(g))).Where(g => g.Piece.Mark == Mark.Open).ToList(); if (at.Mark == Mark.Closed) return false;
        if (ends.Any(e => Top(e.Piece) == Top(at))) return true;
        // ground that was gone all round before: nobody leaves it (searched on), or nobody comes to it (searched back)
        foreach (var s in _round)
        {
            if (!s.Back && s.Seen.Contains(at)) { if (ends.Any(e => s.Seen.Contains(e.Piece))) return true; return false; }
            if (s.Back && !s.Seen.Contains(at)) ends.RemoveAll(e => s.Seen.Contains(e.Piece));
        }
        if (ends.Count == 0) return false;
        var on = new Search(nav.From(ends[0].Place), false); var back = new Search(nav.From(from), true); var met = new List<(Piece, At, At)>();
        on.Seen.Add(at); on.Put(at, true); foreach (var e in ends) if (back.Seen.Add(e.Piece)) back.Put(e.Piece, true);
        var goal = ends.Select(e => e.Piece).ToHashSet();
        while (true)
        {
            foreach (var s in new[] { on, back }) if (!Step(s, met)) { _round.Add(s); return false; }
            if (on.Seen.Overlaps(goal) || goal.Any(g => Top(g) == Top(at))) return true;
        }
    }

    /// <summary>The objects that close both the ground a place leads to and the ground that leads to the goals, those that close most first. One whose removal alone opens a way is among them: the way would leave the one and come to
    /// the other over ground which that object alone had closed.</summary>
    public IReadOnlyList<int> Between(NpcNavGraph.Place from, IReadOnlyList<NpcNavGraph.Place> goals)
    {
        var at = PieceAt(from); var ends = goals.Select(PieceAt).Where(p => p.Mark == Mark.Open).Distinct().ToList(); if (at.Mark == Mark.Closed || ends.Count == 0) return [];
        var on = Round(false, [at], from); var closes = new Dictionary<int, double>();
        foreach (var end in ends) foreach (var (owner, length) in Round(true, [end], from).Edge) if (owner >= 0 && on.Edge.TryGetValue(owner, out double l)) closes[owner] = Math.Max(closes.GetValueOrDefault(owner), Math.Min(l, length));
        return [.. closes.OrderByDescending(c => c.Value).ThenBy(c => c.Key).Select(c => c.Key)];

        Search Round(bool back, Piece[] of, NpcNavGraph.Place aim)
        {
            if (_round.FirstOrDefault(s => s.Back == back && of.All(s.Seen.Contains)) is { } known) return known;
            // where every link leads back, the one search is as good as the other
            if (nav.BothWays && _round.FirstOrDefault(s => of.All(s.Seen.Contains)) is { } other) return other;
            var s = new Search(nav.From(aim), back); foreach (var p in of) { s.Seen.Add(p); s.Put(p, true); }
            var met = new List<(Piece, At, At)>(); while (Step(s, met)) { }
            _round.Add(s); return s;
        }
    }
}
