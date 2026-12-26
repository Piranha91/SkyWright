using System.Numerics;

namespace SkyWright.Engine;

// WHERE A REPLACED MODEL'S COLLISION DIFFERS, AND WHETHER AN NPC CAN MEET THE DIFFERENCE (plan 12.7 (2)).
//
// Two versions of a model are compared by the space they bound, not by their bytes or their outer bounds: a part of either
// version's surface is a difference when the other version has no surface of the same layer, facing the same way, within the
// tolerance of all of it. Two files whose triangles are cut or ordered differently have none; two files with equal outer bounds
// and another opening have one at the opening. A file that was not read in full, a missing file and other furniture markers are a
// change of the whole model: never taken as nothing.
//
// A difference is passed on when it touches the space an NPC's walk is measured in (AccessNpcSpace). That space is stated from the
// calibration, so an open row makes it larger, never smaller: while no height an NPC walks under is measured, every solid above
// walking ground counts, however high.

/// <summary>Where two versions of one model differ, in the model's own space. <paramref name="Whole"/>: why the whole model
/// counts as changed (null: only <paramref name="Pieces"/> do). <paramref name="Pieces"/>: the parts of either version's surface
/// the other has nothing within the tolerance of.</summary>
public sealed record AccessShapeChange(string? Whole, IReadOnlyList<AccessTriangle> Pieces)
{
    /// <summary>The two versions stop and carry a body in the same places: nothing to pass on.</summary>
    public bool None => Whole is null && Pieces.Count == 0;

    /// <summary>How far apart two surfaces may lie and still count as the same place (u, in the model's space): the rounding of a
    /// re-exported collision mesh, far below the distance between what surely works and what surely fails in any measured row.</summary>
    public const float Tolerance = 0.1f;

    public static AccessShapeChange Between(AccessMeshFacts? before, AccessMeshFacts? after, float tolerance = Tolerance)
    {
        if (before is null || after is null) return new("a version of the model could not be read", []);
        if (!before.CollisionComplete || !after.CollisionComplete) return new("a version's collision could not be read in full", []);
        if (Markers(before) != Markers(after)) return new("its furniture markers differ", []);
        if (!before.Collision.Select(b => (b.Layer, b.Filter)).ToHashSet().SetEquals(after.Collision.Select(b => (b.Layer, b.Filter)))
            && before.Collision.Concat(after.Collision).Any(b => b.Filter is not null)) return new("its collision filter differs", []);
        var a = Surface(before); var b2 = Surface(after);
        return new(null, Between(a, b2, tolerance));
    }

    /// <summary>The parts of either surface the other has nothing within the tolerance of (the layer word of a triangle is part of
    /// what it is).</summary>
    internal static List<AccessTriangle> Between(List<AccessTriangle> a, List<AccessTriangle> b, float tolerance = Tolerance)
    {
        var pieces = new List<AccessTriangle>();
        Uncovered(a, b, tolerance, pieces); Uncovered(b, a, tolerance, pieces);
        return pieces;
    }

    static string Markers(AccessMeshFacts f) => string.Join(";", f.Entries.Select(e =>
        FormattableString.Invariant($"{e.Offset.X:F2},{e.Offset.Y:F2},{e.Offset.Z:F2} {e.Heading:F4} {e.AnimationType} {e.EntryPoints}")));

    /// <summary>A version's collision surface as triangles, its boxes by the scene builder's own faces.</summary>
    static List<AccessTriangle> Surface(AccessMeshFacts f)
    {
        var res = new List<AccessTriangle>(f.Triangles);
        foreach (var box in f.Collision) res.AddRange(AccessSceneBuilder.BoxFaces(box));
        return res;
    }

    static Vector3 Lo(in AccessTriangle t) => Vector3.Min(t.A, Vector3.Min(t.B, t.C));
    static Vector3 Hi(in AccessTriangle t) => Vector3.Max(t.A, Vector3.Max(t.B, t.C));
    static Vector3 Normal(in AccessTriangle t) => Vector3.Cross(t.B - t.A, t.C - t.A) is var n && n.LengthSquared() > 1e-10f ? Vector3.Normalize(n) : Vector3.Zero;

    static void Uncovered(List<AccessTriangle> of, List<AccessTriangle> by, float tol, List<AccessTriangle> into)
    {
        var same = new HashSet<(string, Vector3, Vector3, Vector3)>();
        static Vector3 R(Vector3 v) => new(MathF.Round(v.X, 2), MathF.Round(v.Y, 2), MathF.Round(v.Z, 2));
        // the same three corners in the same turn, from whichever corner the list begins
        foreach (var t in by) { same.Add((t.Layer, R(t.A), R(t.B), R(t.C))); same.Add((t.Layer, R(t.B), R(t.C), R(t.A))); same.Add((t.Layer, R(t.C), R(t.A), R(t.B))); }
        // the other version's triangles by layer, filed in a grid over their bounds
        const float cell = 64;
        var grid = new Dictionary<(string, int, int, int), List<int>>(); var large = new List<int>();
        static int C(float v) => (int)MathF.Floor(v / cell);
        for (int i = 0; i < by.Count; i++)
        {
            Vector3 lo = Lo(by[i]) - new Vector3(tol), hi = Hi(by[i]) + new Vector3(tol);
            if ((long)(C(hi.X) - C(lo.X) + 1) * (C(hi.Y) - C(lo.Y) + 1) * (C(hi.Z) - C(lo.Z) + 1) > 512) { large.Add(i); continue; }
            for (int x = C(lo.X); x <= C(hi.X); x++) for (int y = C(lo.Y); y <= C(hi.Y); y++) for (int z = C(lo.Z); z <= C(hi.Z); z++)
                (grid.TryGetValue((by[i].Layer, x, y, z), out var l) ? l : grid[(by[i].Layer, x, y, z)] = new()).Add(i);
        }
        var normals = by.Select(t => Normal(t)).ToArray();
        foreach (var t in of)
        {
            if (same.Contains((t.Layer, R(t.A), R(t.B), R(t.C)))) continue;
            Vector3 lo = Lo(t), hi = Hi(t); var n = Normal(t);
            var near = new HashSet<int>();
            if ((long)(C(hi.X) - C(lo.X) + 1) * (C(hi.Y) - C(lo.Y) + 1) * (C(hi.Z) - C(lo.Z) + 1) > 4096)
                near.UnionWith(Enumerable.Range(0, by.Count).Where(i => by[i].Layer == t.Layer));
            else
            {
                foreach (int i in large) if (by[i].Layer == t.Layer) near.Add(i);
                for (int x = C(lo.X); x <= C(hi.X); x++) for (int y = C(lo.Y); y <= C(hi.Y); y++) for (int z = C(lo.Z); z <= C(hi.Z); z++)
                    if (grid.TryGetValue((t.Layer, x, y, z), out var l)) near.UnionWith(l);
            }
            // a face turned the other way is another surface (a floor is not an underside); a sliver has no facing and no area
            if (n == Vector3.Zero) continue;
            var left = new List<List<Vector3>> { new() { t.A, t.B, t.C } };
            foreach (int i in near.Order())
            {
                if (normals[i] == Vector3.Zero || Vector3.Dot(n, normals[i]) <= 0.98f) continue;
                var next = new List<List<Vector3>>();
                foreach (var part in left) Subtract(part, by[i], normals[i], tol, next);
                left = next;
                if (left.Count == 0) break;
            }
            foreach (var part in left)
                for (int k = 1; k + 1 < part.Count; k++) into.Add(new AccessTriangle(part[0], part[k], part[k + 1], t.Layer));
        }
    }

    /// <summary>The parts of a convex polygon that <paramref name="t"/> does not hold within the tolerance: the polygon cut along
    /// each edge of the triangle moved out by the tolerance, the outer sides kept, and what is left inside dropped only when all of it
    /// lies within the tolerance of the triangle's plane.</summary>
    static void Subtract(List<Vector3> polygon, AccessTriangle t, Vector3 normal, float tol, List<List<Vector3>> into)
    {
        Span<Vector3> v = [t.A, t.B, t.C];
        var outer = new List<List<Vector3>>(); var inside = polygon;
        for (int e = 0; e < 3; e++)
        {
            Vector3 p = v[e], way = Vector3.Normalize(Vector3.Cross(v[(e + 1) % 3] - p, normal));
            var (within, beyond) = Split(inside, x => Vector3.Dot(x - p, way) - tol);
            if (within.Count < 3) { into.Add(polygon); return; }        // beside the triangle: untouched, and not cut for nothing
            if (beyond.Count >= 3) outer.Add(beyond);
            inside = within;
        }
        if (inside.Any(x => MathF.Abs(Vector3.Dot(x - t.A, normal)) > tol)) { into.Add(polygon); return; }
        into.AddRange(outer);
    }

    /// <summary>A convex polygon cut by a plane: the part at or below zero, and the part above.</summary>
    static (List<Vector3> Within, List<Vector3> Beyond) Split(List<Vector3> polygon, Func<Vector3, float> height)
    {
        const float eps = 1e-3f;
        var h = polygon.Select(height).ToArray();
        if (h.All(x => x <= eps)) return (polygon, []);
        if (h.All(x => x >= -eps)) return ([], polygon);
        List<Vector3> a = [], b = [];
        for (int i = 0; i < h.Length; i++)
        {
            int j = (i + 1) % h.Length;
            if (h[i] <= eps) a.Add(polygon[i]);
            if (h[i] >= -eps) b.Add(polygon[i]);
            if (h[i] < -eps && h[j] > eps || h[i] > eps && h[j] < -eps)
            {
                var m = Vector3.Lerp(polygon[i], polygon[j], h[i] / (h[i] - h[j]));
                a.Add(m); b.Add(m);
            }
        }
        return (a, b);
    }
}

/// <summary>The space of one room in which a changed solid can make an NPC lose a use (plan 12.7 (2)): over and beside the
/// walking ground of the setups given, across the gaps in it, and round each seat.
///
/// Why this is enough for a loss. A loss needs the strict body to get to the use in the earlier setup and the generous body to
/// fail in the combined one. Whatever the strict body does, the generous body does too, so if a change leaves the generous
/// body's own answer as it was, no loss comes of it. The generous body meets a solid only over walking ground (or over a gap in it
/// that it steps across), from its feet to the top the calibration gives it, and a floor only within its step. The heights here
/// are that body's, so an open row makes the space larger, never smaller.</summary>
public sealed class AccessNpcSpace
{
    /// <summary>How far in plan beyond walking ground a solid still counts (u): more than the widest body, the step between two
    /// samples and an entry's band together.</summary>
    public const float Beside = 96f;
    /// <summary>How far in plan from a seat's own place a solid still counts (u).</summary>
    public const float RoundASeat = 256f;
    /// <summary>The least height above walking ground that counts, whatever the calibration says: an NPC's standing height (u).</summary>
    public const float LeastHeight = AccessNpcBody.StandingUnit;

    readonly List<(Vector3 Lo, Vector3 Hi)> _ground = new();
    readonly List<Vector3> _seats;
    readonly float _up, _down;

    /// <summary>How far above and below walking ground a solid counts under this calibration (infinite while the step or the
    /// floating-wall row has no end that is refused).</summary>
    public (float Up, float Down) Reach => (_up, _down);

    public AccessNpcSpace(AccessCalibration cal, IEnumerable<NavmeshGeometry> navmeshes, IEnumerable<Vector3> seats)
    {
        foreach (var g in navmeshes)
        {
            if (g.Deleted) continue;
            Vector3 P(int i) => new(g.Vertices[i].X, g.Vertices[i].Y, g.Vertices[i].Z);
            foreach (var t in g.Triangles)
            {
                Vector3 a = P(t.A), b = P(t.B), c = P(t.C);
                _ground.Add((Vector3.Min(a, Vector3.Min(b, c)), Vector3.Max(a, Vector3.Max(b, c))));
            }
        }
        _seats = seats.ToList();
        // the generous body for every NPC the head-room row speaks for, each measured body through the check's own scope test, and
        // for one it speaks for not at all: the screen reaches as high as the tallest of them
        var measured = cal.Entry(AccessBehaviours.NpcHeadRoom).AppliesTo is { Actors.Count: > 0 } scope ? scope.Actors
            : [new AccessActorScope(AccessNpcBodyKind.Adult, 1, 1, 1, AccessUnderside.Flat, AccessGait.Walk)];
        var bodies = measured.Select(m => (AccessBand?)AccessNpcBody.HeadRoomSpeaksFor(cal, [new AccessUseActor(default, "", m.RaceHeight, m.OwnHeight, m.PlacedScale, AccessActorTie.Placed) { Body = m.Body, Race = m.Race, RaceName = m.RaceName, Sex = m.Sex }]).Band.Band)
            .Prepend(null).Select(h => AccessNpcBody.Of(cal, AccessPass.Generous, h)).ToList();
        _up = MathF.Max(MathF.Max(LeastHeight, NavmeshFloor.DefaultUpReach), bodies.Max(b => MathF.Max(b.Top, b.StepUp)));
        _down = MathF.Max(NavmeshFloor.DefaultUpReach, bodies.Max(b => b.StepUp));
    }

    /// <summary>Whether a triangle in the world touches the space.</summary>
    public bool Touches(Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 lo = Vector3.Min(a, Vector3.Min(b, c)), hi = Vector3.Max(a, Vector3.Max(b, c));
        foreach (var s in _seats)
            if (lo.X <= s.X + RoundASeat && hi.X >= s.X - RoundASeat && lo.Y <= s.Y + RoundASeat && hi.Y >= s.Y - RoundASeat && lo.Z <= s.Z + _up && hi.Z >= s.Z - _down) return true;
        // walking ground on two opposite sides, at a height the triangle is within reach of: a gap a body may step across
        bool west = false, east = false, south = false, north = false;
        foreach (var (gl, gh) in _ground)
        {
            if (lo.Z > gh.Z + _up || hi.Z < gl.Z - _down) continue;
            bool x = lo.X <= gh.X + Beside && hi.X >= gl.X - Beside, y = lo.Y <= gh.Y + Beside && hi.Y >= gl.Y - Beside;
            if (x && y) return true;
            if (y) { west |= gl.X < lo.X; east |= gh.X > hi.X; }
            if (x) { south |= gl.Y < lo.Y; north |= gh.Y > hi.Y; }
        }
        return west && east || south && north;
    }
}
