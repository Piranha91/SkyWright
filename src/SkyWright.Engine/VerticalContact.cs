using System.Numerics;

namespace SkyWright.Engine;

/// <summary>The one owner of how far a set of triangles can be lowered straight down before another stops it. The workbench's
/// Drop (viewprobe's DropGap), the nudge's settle (through Drop) and the physics drop (<see cref="PhysicsReach.FirstContact"/>)
/// all call <see cref="Least"/>; none of them casts on its own.
/// <para>Two triangle sets moved apart along Z can first meet in three ways: a corner of the lowered set over a triangle
/// below, a corner below under a triangle of the lowered set, or an edge over an edge where the two meet seen from above
/// (crossing, or lying along one another). Every such meeting within reach is a candidate; a grid over the lowered set's
/// footprint keeps the work to the triangles under it.</para>
/// <para>The rule (decided 2026-12-08 on the owner's behalf, as amended the same night): a contact stops the drop when the
/// lowered set comes down onto the other there and going further would put part of it into or through the other.</para>
/// <list type="number">
/// <item>Read on the vertical line through the contact, never from winding or normals (models are not reliably wound). A
/// contact can stop the drop only where the lowered set comes down ONTO the other. Asked of every contact, it is discarded
/// when, on that line, any of these holds (<see cref="ComesDownOnto"/>; corrected 2026-12-09 after review, R86 and R87):
/// the two are apart there (the lowered set has no surface above the contact and the other none below it, and one of them
/// has more surface on the line: a table lowered from under a plate, the lower of two stacked boxes, a shelf leaving the
/// box that stands on it, case 12); the other's underside is beside the lowered set (the other has no surface below, and
/// has surface above within the lowered set's own height above the contact on that line: a hall piece lowered over a box
/// standing in it passes the box with its floor and stops with its ceiling); or the mirror, the lowered set's top is beside
/// the other (the lowered set has no surface above, and has surface below within the other's own depth below the contact: a
/// box touching a room's ceiling from below). What is NOT discarded is a floor with the same model's ceiling, shelf top or
/// lid somewhere above what stands on it: that surface is beyond the lowered set's own top, so the floor is a floor.
/// Surface at the contact's own height, within the slack, counts as neither above nor below; a vertical face along the
/// line counts over its whole span. A contact already touching, and every boundary contact, is also discarded when both
/// have a vertical surface running on from it the same way: they slide along a shared wall (a box flush against a wall, at
/// the wall's own inner edges; a chest leaving a lid whose skirt hangs beside it).</item>
/// <item>An ordinary contact (a corner over the inside of a triangle, two edges crossing inside both, seen from above) that is
/// left stops.</item>
/// <item>A boundary contact (at a triangle's edge, at an edge's end, edges along one another, anything in one vertical plane;
/// "at" is within <see cref="Slack"/> in plan) that is left stops unless, seen from above, the parts of the two that meet
/// there lie on opposite sides of a line through the contact: kit pieces snapped side by side pass one another. A part lying on
/// that line itself (a panel with no thickness) is on no side, so it stops. That is the cautious answer on purpose: a panel
/// lowered flush against a box's side lands on the box's top edge rather than pass through a drawn object.</item>
/// </list>
/// <para>What gives a candidate at a vertical feature: an edge that is one point seen from above (a vertical edge) has no
/// height of its own to meet at, so it gives no edge candidate; only its two end vertices are candidates, as corners. A
/// triangle seen edge-on gives a corner above it only its top there, and a corner below it only its bottom. So a box sliding
/// down flush beside a panel does not read as touching the panel's side edge all the way along it (case 13: it lands on the
/// floor, 10 down).</para>
/// <para>Five limits, known and accepted. (a) Two objects already through one another whose faces lie at one height (two
/// tables overlapping seen from above, tops level): on the line through such a contact they are the same picture as a
/// pillar whose top touches a ceiling, so the rule reads them as resting (R98). When both are closed solids, Drop answers
/// for them before this rule is asked, by the volume inside both (R92, viewprobe's CaptureViews.Drop): "X already passes
/// through Y"; for other models see (e). (b) The line is the whole vertical line, so an object shaped like a C whose lower
/// jaw carries a sheet with no thickness reads as already resting where it would in truth move away from the sheet: the
/// cautious answer. (c) A panel with no thickness standing on a one-sided floor exactly in the plane of the same model's
/// wall: the wall rises beside the panel from every contact with the floor, so each reads as the wall's foot beside the
/// panel and the panel is lowered through that floor to what lies under it. (d) A hollow object lowered over a sheet with
/// no thickness of another object that has nothing else on any contact line (a hall piece over a sheet floating inside it):
/// the hall's ceiling and the sheet read as apart, each with nothing on the far side, so the hall passes through the sheet.
/// (e) Two models that are not closed solids, already through one another with faces lying in one another (the tables of
/// (a) as open models): nothing has an inside to read, so Drop says the lowered one already rests on the other; nothing is
/// staged. Sunk into such a model with their sides in one another, though, the lowered one can be lowered through it, and
/// the move is staged: a closed crate sunk 0.03 into a chest the validator refuses (two boxes stacked in one model) is
/// lowered 19.97 through the chest's top onto its middle face, for no edge of either pierces a face of the other. The modder
/// sees "Lowered TestCrate 19.97 units onto TestChest." with the crate ending inside the chest; Undo takes the move back.
/// It needs sides exactly in one another and a model the validator refuses. Likewise open, unvalidated or over-budget models are read by their edges only (R106): the volume read is skipped,
/// with nothing said on screen, for a model that is not a closed solid or that the validator refuses or cannot finish within
/// its work, and a measure that reaches its cell budget before it settles answers by its certified lower bound alone. A
/// closed shell is a solid whatever its material: the validator sees triangles, not glass or alpha, so a closed object
/// inside a case drawn as one closed shell reads as already through the case and Drop refuses it (the cautious answer:
/// nothing is staged).</para></summary>
public static class VerticalContact
{
    /// <summary>The one slack, in height and in plan: 0.005 units plus 1e-7 of the coordinate's size (about two float steps, so
    /// a world coordinate read in floats far from the origin is taken neither for a gap nor for an overlap). A contact up to
    /// this far past touching is a touch at zero; one further past is a surface above, not a contact.</summary>
    public static double Slack(double size) => 0.005 + 1e-7 * Math.Abs(size);

    public readonly record struct P3(double X, double Y, double Z)
    {
        public static implicit operator P3(Vector3 v) => new(v.X, v.Y, v.Z);
    }

    public readonly record struct Tri(P3 A, P3 B, P3 C);

    const double CellSize = 32;
    const int MaxCells = 128;

    /// <summary>A candidate: the gap, where on the lowered set (at its own height, before lowering), and whether it is at a boundary.</summary>
    readonly record struct Hit(int Group, double Gap, double X, double Y, double Z, bool Boundary);

    /// <summary>Triangles by plan cell over the lowered set's footprint.</summary>
    sealed class Grid
    {
        readonly double _x0, _y0, _cw, _ch;
        readonly int _nx, _ny;
        readonly List<int>?[] _cells;
        int[] _seen = Array.Empty<int>();
        int _stamp;

        public Grid(double x0, double y0, double w, double h)
        {
            _x0 = x0; _y0 = y0;
            _nx = Math.Clamp((int)Math.Ceiling(w / CellSize), 1, MaxCells);
            _ny = Math.Clamp((int)Math.Ceiling(h / CellSize), 1, MaxCells);
            _cw = w / _nx; _ch = h / _ny;
            _cells = new List<int>?[_nx * _ny];
        }

        (int, int, int, int) Span(double ax, double bx, double ay, double by) =>
            (Math.Clamp((int)((ax - _x0) / _cw), 0, _nx - 1), Math.Clamp((int)((bx - _x0) / _cw), 0, _nx - 1),
             Math.Clamp((int)((ay - _y0) / _ch), 0, _ny - 1), Math.Clamp((int)((by - _y0) / _ch), 0, _ny - 1));

        public void Put(int id, in Tri t, double pad)
        {
            var (i0, i1, j0, j1) = Span(Min3(t.A.X, t.B.X, t.C.X) - pad, Max3(t.A.X, t.B.X, t.C.X) + pad, Min3(t.A.Y, t.B.Y, t.C.Y) - pad, Max3(t.A.Y, t.B.Y, t.C.Y) + pad);
            for (int j = j0; j <= j1; j++)
                for (int i = i0; i <= i1; i++) (_cells[j * _nx + i] ??= new List<int>()).Add(id);
            if (id >= _seen.Length) Array.Resize(ref _seen, Math.Max(16, 2 * (id + 1)));
        }

        /// <summary>The triangles in the cells the padded plan box meets, each once.</summary>
        public void Near(double ax, double ay, double bx, double by, double pad, List<int> into)
        {
            into.Clear();
            _stamp++;
            var (i0, i1, j0, j1) = Span(Math.Min(ax, bx) - pad, Math.Max(ax, bx) + pad, Math.Min(ay, by) - pad, Math.Max(ay, by) + pad);
            for (int j = j0; j <= j1; j++)
                for (int i = i0; i <= i1; i++)
                    if (_cells[j * _nx + i] is { } l)
                        foreach (var id in l)
                            if (_seen[id] != _stamp) { _seen[id] = _stamp; into.Add(id); }
        }
    }

    /// <summary>For each support group that stops the lowered set within <paramref name="reach"/> below it, how far the set can
    /// be lowered before that group stops it (0: it already rests on it). A group that never stops it is absent.
    /// <paramref name="group"/> names the group of each support triangle.</summary>
    public static Dictionary<int, double> Least(IReadOnlyList<Tri> moving, IReadOnlyList<Tri> support, IReadOnlyList<int> group, double reach)
    {
        var result = new Dictionary<int, double>();
        if (moving.Count == 0 || support.Count == 0) return result;
        var mt = moving as Tri[] ?? moving.ToArray();
        double x0 = double.PositiveInfinity, x1 = double.NegativeInfinity, y0 = double.PositiveInfinity, y1 = double.NegativeInfinity;
        foreach (var t in mt)
            foreach (var p in new[] { t.A, t.B, t.C })
            { x0 = Math.Min(x0, p.X); x1 = Math.Max(x1, p.X); y0 = Math.Min(y0, p.Y); y1 = Math.Max(y1, p.Y); }
        double pad = Slack(Math.Max(Math.Max(Math.Abs(x0), Math.Abs(x1)), Math.Max(Math.Abs(y0), Math.Abs(y1)))) + 1e-3;
        x0 -= 1 + pad; y0 -= 1 + pad; x1 += 1 + pad; y1 += 1 + pad;
        // the other set's triangles under the footprint, at any height: one above or far below gives no candidate, but it is
        // part of what the other set has above or below a contact
        var st = new List<Tri>(); var sg = new List<int>();
        var sGrid = new Grid(x0, y0, x1 - x0, y1 - y0);
        for (int k = 0; k < support.Count; k++)
        {
            var t = support[k];
            if (Max3(t.A.X, t.B.X, t.C.X) < x0 || Min3(t.A.X, t.B.X, t.C.X) > x1 || Max3(t.A.Y, t.B.Y, t.C.Y) < y0 || Min3(t.A.Y, t.B.Y, t.C.Y) > y1) continue;
            sGrid.Put(st.Count, t, pad); st.Add(t); sg.Add(group[k]);
        }
        if (st.Count == 0) return result;
        var mGrid = new Grid(x0, y0, x1 - x0, y1 - y0);
        for (int k = 0; k < mt.Length; k++) mGrid.Put(k, mt[k], pad);

        var hits = new List<Hit>();
        void Note(int g, double gap, double x, double y, double z, bool boundary)
        {
            double slack = Slack(z);
            if (double.IsNaN(gap) || gap < -slack || gap > reach) return;   // further past touching than the slack: a surface above
            hits.Add(new Hit(g, gap <= slack ? 0 : gap, x, y, z, boundary));   // within the slack either way: a touch, at 0
        }
        var near = new List<int>();
        // a corner of the lowered set over a triangle below; in a triangle seen edge-on it can only land on the top
        var corners = new HashSet<P3>();
        foreach (var t in mt) { corners.Add(t.A); corners.Add(t.B); corners.Add(t.C); }
        foreach (var p in corners)
        {
            sGrid.Near(p.X, p.Y, p.X, p.Y, pad, near);
            foreach (var id in near)
                if (Column(st[id], p.X, p.Y, out _, out double hi, out bool edge) != 0) Note(sg[id], p.Z - hi, p.X, p.Y, p.Z, edge);
        }
        // a corner below under a triangle of the lowered set; a triangle seen edge-on comes down on it bottom first
        var under = new HashSet<(P3, int)>();
        for (int id = 0; id < st.Count; id++)
            foreach (var q in new[] { st[id].A, st[id].B, st[id].C })
            {
                if (q.X < x0 || q.X > x1 || q.Y < y0 || q.Y > y1 || !under.Add((q, sg[id]))) continue;
                mGrid.Near(q.X, q.Y, q.X, q.Y, pad, near);
                foreach (var m in near)
                    if (Column(mt[m], q.X, q.Y, out double lo, out _, out bool edge) != 0) Note(sg[id], lo - q.Z, q.X, q.Y, lo, edge);
            }
        // an edge over an edge where the two meet seen from above
        var edges = new HashSet<(P3, P3)>();
        Span<(double Gap, P3 On, bool Boundary)> meet = stackalloc (double, P3, bool)[3];
        foreach (var t in mt)
            foreach (var (a, b) in new[] { (t.A, t.B), (t.B, t.C), (t.C, t.A) })
            {
                if (!edges.Add(Before(a, b) ? (a, b) : (b, a))) continue;
                sGrid.Near(a.X, a.Y, b.X, b.Y, pad, near);
                foreach (var id in near)
                {
                    var s = st[id];
                    foreach (var (c, d) in new[] { (s.A, s.B), (s.B, s.C), (s.C, s.A) })
                    {
                        int n = EdgeMeet(a, b, c, d, meet);
                        for (int i = 0; i < n; i++) Note(sg[id], meet[i].Gap, meet[i].On.X, meet[i].On.Y, meet[i].On.Z, meet[i].Boundary);
                    }
                }
            }

        // each group's first candidate that stops the lowered set
        var scratch = new List<int>();
        foreach (var byGroup in hits.GroupBy(h => h.Group))
            foreach (var h in byGroup.OrderBy(h => h.Gap))
            {
                if (!Stops(h, mt, mGrid, st, sg, sGrid, pad, scratch)) continue;
                result[h.Group] = h.Gap;
                break;
            }
        return result;
    }

    /// <summary>What a set has on the vertical line through a contact: surface anywhere above or below the contact's height, and
    /// a vertical surface (a triangle seen edge-on) running on from the contact upward or downward.</summary>
    record struct OnLine(bool Above, bool Below, bool RunsUp, bool RunsDown);

    /// <summary>What a set has on the vertical line through a contact; <paramref name="spans"/> receives every stretch of it
    /// there (one height for a triangle with area seen from above, bottom to top for one seen edge-on, which counts over its
    /// whole span).</summary>
    static OnLine Line(IReadOnlyList<Tri> tris, IReadOnlyList<int>? groupOf, int g, List<int> ids, double x, double y, double z, double zt,
                       List<(double Lo, double Hi)> spans)
    {
        var r = new OnLine();
        spans.Clear();
        foreach (var id in ids)
        {
            if (groupOf is not null && groupOf[id] != g) continue;
            int kind = Column(tris[id], x, y, out double lo, out double hi, out _);
            if (kind == 0) continue;
            spans.Add((lo, hi));
            r.Above |= hi > z + zt;
            r.Below |= lo < z - zt;
            if (kind == 2)
            {
                r.RunsUp |= lo <= z + zt && hi > z + zt;
                r.RunsDown |= hi >= z - zt && lo < z - zt;
            }
        }
        return r;
    }

    /// <summary>The rule on one candidate (the three numbered tests of the class summary).</summary>
    static bool Stops(Hit h, Tri[] mt, Grid mGrid, List<Tri> st, List<int> sg, Grid sGrid, double pad, List<int> ids)
    {
        double tol = Slack(Math.Max(Math.Abs(h.X), Math.Abs(h.Y))), zt = Slack(h.Z);
        double zs = h.Z - h.Gap;   // the contact's height on the other set
        // 1. the lowered set does not come down onto the other here: asked of every contact (R87), so the answer does not
        // turn on whether a gap is under the slack
        var ms = new List<(double Lo, double Hi)>(); var ss = new List<(double Lo, double Hi)>();
        mGrid.Near(h.X, h.Y, h.X, h.Y, pad, ids);
        var m = Line(mt, null, 0, ids, h.X, h.Y, h.Z, zt, ms);
        sGrid.Near(h.X, h.Y, h.X, h.Y, pad, ids);
        var s = Line(st, sg, h.Group, ids, h.X, h.Y, zs, zt, ss);
        if (!ComesDownOnto(m, ms, h.Z, s, ss, zs, zt)) return false;
        // ... or the two slide along a shared vertical surface (a contact already touching, and every boundary contact)
        if ((h.Boundary || h.Gap == 0) && ((m.RunsUp && s.RunsUp) || (m.RunsDown && s.RunsDown))) return false;
        // 2. an ordinary contact stops
        if (!h.Boundary) return true;
        // 3. a boundary contact stops unless, seen from above, the parts of the two that meet there lie on opposite sides of a
        // line through it. Each part with area seen from above is a wedge at the contact; a neighbour can wrap round a corner
        // (the inside corner of a bin's walls), so the wedges are asked pair by pair. A set with no such part there (a panel
        // with no thickness, all of it on the line) is on no side: it stops.
        var mw = new List<List<(double X, double Y)>>(); var sw = new List<List<(double X, double Y)>>();
        mGrid.Near(h.X, h.Y, h.X, h.Y, pad, ids);
        foreach (var id in ids)
            if (Reaches(mt[id], new P3(h.X, h.Y, h.Z), tol, zt) && Wedge(mt[id], h.X, h.Y, tol, mw)) return true;
        sGrid.Near(h.X, h.Y, h.X, h.Y, pad, ids);
        foreach (var id in ids)
            if (sg[id] == h.Group && Reaches(st[id], new P3(h.X, h.Y, zs), tol, zt) && Wedge(st[id], h.X, h.Y, tol, sw)) return true;
        if (mw.Count == 0 || sw.Count == 0) return true;
        foreach (var a in mw)
            foreach (var b in sw)
                if (!Separated(a, b, tol)) return true;
        return false;
    }

    /// <summary>Test 1's first half, in one place (R86): false when, on the vertical line through the contact (the lowered set's
    /// point at <paramref name="zm"/>, the other's at <paramref name="zo"/>; above and below are strict, past the slack),
    /// <list type="bullet">
    /// <item>the two are apart: the lowered set has no surface above and the other none below, and one of them has more
    /// surface there (the lowered set below, or the other above); two bare sheets still meet;</item>
    /// <item>the other's underside is beside the lowered set: the other has no surface below, and has surface above within
    /// the lowered set's own height above the contact (up to its highest surface on the line; that far end is strict and
    /// inside the slack, R98, so a ceiling a pillar only touches with its top is not beside the pillar). A ceiling far above a
    /// box standing on the same model's floor is not beside the box, so the floor stops it;</item>
    /// <item>the mirror, the lowered set's top beside the other: the lowered set has no surface above, and has surface below
    /// within the other's own depth below the contact.</item>
    /// </list></summary>
    static bool ComesDownOnto(OnLine moving, List<(double Lo, double Hi)> movingSpans, double zm,
                              OnLine other, List<(double Lo, double Hi)> otherSpans, double zo, double zt)
    {
        if (!moving.Above && !other.Below && (moving.Below || other.Above)) return false;
        if (!other.Below && other.Above)
        {
            double height = 0;   // the lowered set's own height above the contact on this line
            foreach (var (_, hi) in movingSpans) height = Math.Max(height, hi - zm);
            foreach (var (lo, hi) in otherSpans)
                if (hi > zo + zt && lo < zo + height - zt) return false;   // R98: beside it over some of its height, not at its top
        }
        if (!moving.Above && moving.Below)
        {
            double depth = 0;   // the other's own depth below the contact on this line
            foreach (var (lo, _) in otherSpans) depth = Math.Max(depth, zo - lo);
            foreach (var (lo, hi) in movingSpans)
                if (lo < zm - zt && hi > zm - depth + zt) return false;   // R98: strict at the far end, as above
        }
        return true;
    }

    /// <summary>Whether some line through the contact has one wedge on one side of it and the other wedge on the other (corners
    /// on the line itself count for neither side).</summary>
    static bool Separated(List<(double X, double Y)> a, List<(double X, double Y)> b, double tol)
    {
        var angles = a.Concat(b).Select(v => Math.Atan2(v.Y, v.X)).SelectMany(t => new[] { t, t + Math.PI }).Select(Norm).OrderBy(t => t).ToList();
        if (angles.Count == 0) return false;
        var tries = new List<double>(angles);
        for (int i = 0; i < angles.Count; i++) tries.Add((angles[i] + (i + 1 < angles.Count ? angles[i + 1] : angles[0] + 2 * Math.PI)) / 2);
        foreach (var th in tries)
        {
            double ux = Math.Cos(th), uy = Math.Sin(th);
            int Side(List<(double X, double Y)> vs)
            {
                int s = 0;
                foreach (var v in vs)
                {
                    double d = ux * v.Y - uy * v.X;   // the corner's distance from the line
                    s |= d > tol ? 1 : d < -tol ? 2 : 0;
                }
                return s;
            }
            int sa = Side(a), sb = Side(b);
            if ((sa == 1 && sb == 2) || (sa == 2 && sb == 1)) return true;
        }
        return false;
    }

    static double Norm(double t) { t %= 2 * Math.PI; return t < 0 ? t + 2 * Math.PI : t; }

    /// <summary>Whether the triangle comes within the slack of the point.</summary>
    static bool Reaches(in Tri t, P3 p, double tol, double zt)
    {
        var q = Closest(p, t.A, t.B, t.C);
        double dx = q.X - p.X, dy = q.Y - p.Y, dz = q.Z - p.Z;
        return dx * dx + dy * dy <= tol * tol && Math.Abs(dz) <= zt;
    }

    /// <summary>For a triangle with area seen from above, adds its wedge at the contact: the plan directions from the contact
    /// to its corners. True when the contact lies inside the triangle's plan, away from its edges: that triangle reaches round
    /// the contact on every side, and nothing passes it. A triangle seen edge-on has no wedge.</summary>
    static bool Wedge(in Tri t, double x, double y, double tol, List<List<(double X, double Y)>> into)
    {
        if (!Flat(t, tol)) return false;
        var w = new List<(double X, double Y)>(3);
        foreach (var v in new[] { t.A, t.B, t.C })
        {
            double dx = v.X - x, dy = v.Y - y;
            if (dx * dx + dy * dy > tol * tol) w.Add((dx, dy));
        }
        into.Add(w);
        return Inside(t, x, y, tol) is (true, false);
    }

    /// <summary>The closest point of triangle abc to p (Ericson, Real-Time Collision Detection 5.1.5), in doubles.</summary>
    static P3 Closest(P3 p, P3 a, P3 b, P3 c)
    {
        static P3 Sub(P3 u, P3 v) => new(u.X - v.X, u.Y - v.Y, u.Z - v.Z);
        static double Dot(P3 u, P3 v) => u.X * v.X + u.Y * v.Y + u.Z * v.Z;
        static P3 At(P3 o, P3 u, double s, P3 v, double t) => new(o.X + u.X * s + v.X * t, o.Y + u.Y * s + v.Y * t, o.Z + u.Z * s + v.Z * t);
        P3 ab = Sub(b, a), ac = Sub(c, a), ap = Sub(p, a);
        double d1 = Dot(ab, ap), d2 = Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0) return a;
        var bp = Sub(p, b);
        double d3 = Dot(ab, bp), d4 = Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3) return b;
        double vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0) return At(a, ab, d1 / (d1 - d3), ac, 0);
        var cp = Sub(p, c);
        double d5 = Dot(ab, cp), d6 = Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6) return c;
        double vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0) return At(a, ab, 0, ac, d2 / (d2 - d6));
        double va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) { double w = (d4 - d3) / ((d4 - d3) + (d5 - d6)); return At(b, Sub(c, b), w, ac, 0); }
        double den = 1 / (va + vb + vc);
        return At(a, ab, vb * den, ac, vc * den);
    }

    /// <summary>Where the vertical line through (x, y) meets a triangle: 0 when it does not; 1 with one height (lo = hi) for a
    /// triangle that has area seen from above; 2 with the bottom and top of the stretch for a triangle seen edge-on (in one
    /// vertical plane). <paramref name="edge"/>: the point is at the triangle's boundary seen from above; an edge-on triangle
    /// is all boundary.</summary>
    static int Column(in Tri t, double x, double y, out double lo, out double hi, out bool edge)
    {
        lo = hi = 0; edge = false;
        double tol = Slack(Math.Max(Math.Abs(x), Math.Abs(y)));
        if (Flat(t, tol))
        {
            var (inside, onEdge) = Inside(t, x, y, tol);
            if (!inside) return 0;
            double d = (t.B.X - t.A.X) * (t.C.Y - t.A.Y) - (t.C.X - t.A.X) * (t.B.Y - t.A.Y);
            double u = ((x - t.A.X) * (t.C.Y - t.A.Y) - (t.C.X - t.A.X) * (y - t.A.Y)) / d;
            double v = ((t.B.X - t.A.X) * (y - t.A.Y) - (x - t.A.X) * (t.B.Y - t.A.Y)) / d;
            lo = hi = t.A.Z + u * (t.B.Z - t.A.Z) + v * (t.C.Z - t.A.Z);
            edge = onEdge;
            return 1;
        }
        // edge-on: where the line meets each edge
        lo = double.PositiveInfinity; hi = double.NegativeInfinity;
        Span<(P3, P3)> es = stackalloc (P3, P3)[] { (t.A, t.B), (t.B, t.C), (t.C, t.A) };
        foreach (var (a, b) in es)
        {
            double ex = b.X - a.X, ey = b.Y - a.Y, len2 = ex * ex + ey * ey;
            if (len2 <= tol * tol)
            {
                if (Sq(a.X - x, a.Y - y) <= tol * tol) { lo = Math.Min(lo, Math.Min(a.Z, b.Z)); hi = Math.Max(hi, Math.Max(a.Z, b.Z)); }
                continue;
            }
            double len = Math.Sqrt(len2), s = ((x - a.X) * ex + (y - a.Y) * ey) / len2;
            if (s < -tol / len || s > 1 + tol / len || Sq(a.X + s * ex - x, a.Y + s * ey - y) > tol * tol) continue;
            double z = a.Z + Math.Clamp(s, 0, 1) * (b.Z - a.Z);
            lo = Math.Min(lo, z); hi = Math.Max(hi, z);
        }
        if (double.IsInfinity(lo)) { lo = hi = 0; return 0; }
        edge = true;
        return 2;
    }

    /// <summary>Whether the triangle has a plan wider than the slack (it is not seen edge-on from above).</summary>
    static bool Flat(in Tri t, double tol)
    {
        double d = Math.Abs((t.B.X - t.A.X) * (t.C.Y - t.A.Y) - (t.C.X - t.A.X) * (t.B.Y - t.A.Y));
        double longest = Math.Sqrt(Math.Max(Sq(t.B.X - t.A.X, t.B.Y - t.A.Y), Math.Max(Sq(t.C.X - t.B.X, t.C.Y - t.B.Y), Sq(t.A.X - t.C.X, t.A.Y - t.C.Y))));
        return longest > 0 && d / longest > tol;   // d / longest is the plan triangle's least height
    }

    /// <summary>Whether (x, y) lies in the triangle's plan within the slack, and whether it lies within the slack of an edge.</summary>
    static (bool Inside, bool Edge) Inside(in Tri t, double x, double y, double tol)
    {
        double d = (t.B.X - t.A.X) * (t.C.Y - t.A.Y) - (t.C.X - t.A.X) * (t.B.Y - t.A.Y);
        if (d == 0) return (false, false);
        double sgn = Math.Sign(d), least = double.PositiveInfinity;
        Span<(P3, P3)> es = stackalloc (P3, P3)[] { (t.A, t.B), (t.B, t.C), (t.C, t.A) };
        foreach (var (a, b) in es)
        {
            double ex = b.X - a.X, ey = b.Y - a.Y, len = Math.Sqrt(ex * ex + ey * ey);
            if (len == 0) continue;
            least = Math.Min(least, sgn * (ex * (y - a.Y) - ey * (x - a.X)) / len);   // signed plan distance inside this edge
        }
        return (least >= -tol, least < tol);
    }

    /// <summary>Where two segments meet seen from above: for each meeting, the gap (the first's height less the second's) and
    /// the point on the first, and whether it is a boundary contact. Crossing segments give one meeting, a boundary one when it
    /// is at an end of either. Segments lying along one another give the two ends of the stretch they share (the gap is least at
    /// one of them) and its middle (so the stretch is also judged away from its ends), all boundary. A segment that is one point
    /// seen from above gives none: its ends meet as corners do. Returns the count written to <paramref name="into"/> (3 at most).</summary>
    static int EdgeMeet(P3 p0, P3 p1, P3 q0, P3 q1, Span<(double Gap, P3 On, bool Boundary)> into)
    {
        double tol = Slack(Math.Max(Math.Max(Math.Abs(p0.X), Math.Abs(p0.Y)), Math.Max(Math.Abs(q0.X), Math.Abs(q0.Y))));
        double dpx = p1.X - p0.X, dpy = p1.Y - p0.Y, dqx = q1.X - q0.X, dqy = q1.Y - q0.Y;
        double lp = Math.Sqrt(dpx * dpx + dpy * dpy), lq = Math.Sqrt(dqx * dqx + dqy * dqy);
        if (lp <= tol || lq <= tol) return 0;
        double den = dpx * dqy - dpy * dqx, rx = q0.X - p0.X, ry = q0.Y - p0.Y;
        if (Math.Abs(den) / Math.Max(lp, lq) <= tol)   // along one another: over the shorter one's length they part by less than the slack
        {
            if (Math.Abs(dpx * ry - dpy * rx) / lp > tol) return 0;   // side by side, not on one line
            double ta = (rx * dpx + ry * dpy) / (lp * lp), tb = ((q1.X - p0.X) * dpx + (q1.Y - p0.Y) * dpy) / (lp * lp);
            double lo = Math.Max(0, Math.Min(ta, tb)), hi = Math.Min(1, Math.Max(ta, tb));
            if ((hi - lo) * lp < -tol) return 0;
            int n = 0;
            Span<double> at = stackalloc double[3];
            if ((hi - lo) * lp <= tol) at[n++] = Math.Clamp((lo + hi) / 2, 0, 1);
            else { at[n++] = lo; at[n++] = hi; at[n++] = (lo + hi) / 2; }
            for (int i = 0; i < n; i++)
            {
                var on = new P3(p0.X + at[i] * dpx, p0.Y + at[i] * dpy, p0.Z + at[i] * (p1.Z - p0.Z));
                double u = Math.Clamp(((on.X - q0.X) * dqx + (on.Y - q0.Y) * dqy) / (lq * lq), 0, 1);
                into[i] = (on.Z - (q0.Z + u * (q1.Z - q0.Z)), on, true);
            }
            return n;
        }
        double sp = (rx * dqy - ry * dqx) / den, uq = (rx * dpy - ry * dpx) / den;
        double ep = tol / lp, eq = tol / lq;
        if (sp < -ep || sp > 1 + ep || uq < -eq || uq > 1 + eq) return 0;
        bool boundary = sp < ep || sp > 1 - ep || uq < eq || uq > 1 - eq;
        sp = Math.Clamp(sp, 0, 1); uq = Math.Clamp(uq, 0, 1);
        var x = new P3(p0.X + sp * dpx, p0.Y + sp * dpy, p0.Z + sp * (p1.Z - p0.Z));
        into[0] = (x.Z - (q0.Z + uq * (q1.Z - q0.Z)), x, boundary);
        return 1;
    }

    /// <summary>Whether a surface of the triangles lies straight above <paramref name="p"/>, more than the slack above it (a ref
    /// buried under the terrain has the terrain above its highest point).</summary>
    public static bool Above(P3 p, IEnumerable<Tri> tris)
    {
        foreach (var t in tris)
            if (Column(t, p.X, p.Y, out _, out double hi, out _) != 0 && hi > p.Z + Slack(p.Z)) return true;
        return false;
    }

    static bool Before(P3 u, P3 v) => u.X != v.X ? u.X < v.X : u.Y != v.Y ? u.Y < v.Y : u.Z <= v.Z;
    static double Sq(double x, double y) => x * x + y * y;
    static double Min3(double a, double b, double c) => Math.Min(a, Math.Min(b, c));
    static double Max3(double a, double b, double c) => Math.Max(a, Math.Max(b, c));
}
