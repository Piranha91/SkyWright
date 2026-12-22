using System.Numerics;
using Mutagen.Bethesda.Plugins;
using SkyWright.Core;

namespace SkyWright.Engine;

// THE NPC GROUND OF ONE CELL (plan 2.5.1, 2.4): the order's navmesh sampled on the walkable raster of RouteConnectivity, with
// every present solid cut in, per pass. Every limit is read from the calibration by row id; the raster spacing is the plan's.

/// <summary>The limits one pass applies to an NPC's body, each from its calibration row (plan 2.4). <see cref="Radius"/> is the
/// strict path-line model radius (0 in the generous pass: only a full-width cut stops it). An object blocks the body where it
/// stands higher than <see cref="StepUp"/> above the feet or floats higher than <see cref="FloatWall"/>, and its underside is
/// below <see cref="Top"/>. An open end gives the strict pass the end that blocks most and the generous pass the one that
/// blocks least.</summary>
public sealed record AccessNpcBody(AccessPass Pass, float Radius, float StepUp, float FloatWall, float Top)
{
    public static AccessNpcBody Of(AccessCalibration cal, AccessPass pass)
    {
        bool strict = pass == AccessPass.Strict;
        var step = cal.Band(AccessBehaviours.NpcStepUp);
        var flt = cal.Band(AccessBehaviours.NpcFloatWall);
        float stepUp = (strict ? step.Strict : step.Generous) ?? (strict ? 0 : float.PositiveInfinity);
        float floatWall = (strict ? flt.Strict : flt.Generous) ?? (strict ? 0 : float.PositiveInfinity);
        // no row states the NPC's height: the strict pass takes every object above the step band as a wall; the generous pass
        // ignores anything whose underside floats above the step it gets up (a body reaches at least that high)
        float top = strict ? float.PositiveInfinity : stepUp;
        float radius = strict ? cal.ModelValue(AccessBehaviours.NpcPathLineModelRadius, StrictPathLineRule) ?? 0 : 0;
        return new AccessNpcBody(pass, radius, stepUp, floatWall, top);
    }

    /// <summary>The one rule the path-line model radius may be used by (its row's scope).</summary>
    public const string StrictPathLineRule = "strict path-line test";

    /// <summary>Whether an object spanning <paramref name="underside"/>..<paramref name="top"/> stops this body standing at
    /// <paramref name="feet"/>.</summary>
    public bool Stops(float underside, float top, float feet) =>
        top > feet && underside - feet < Top && (top - feet > StepUp || underside - feet > FloatWall);
}

/// <summary>One sample of walking ground: its raster square, its point on the navmesh and the triangle it lies in.</summary>
public readonly record struct AccessGroundSample(int I, int J, Vector3 P, NavGraph.TriRef Tri);

/// <summary>The walking ground of one scene and the solids on it, read once; each pass's passability and reach is computed from
/// it on demand. A reached place keeps which starts reached it (plan 13.3).</summary>
public sealed class AccessNpcGround
{
    /// <summary>The walkable raster of plan 2.5.1 (RouteConnectivity's 16 u).</summary>
    public const float Step = 16f;

    public AccessScene Scene { get; }
    public IReadOnlyList<AccessGroundSample> Samples => _samples;
    readonly List<AccessGroundSample> _samples = new();
    readonly Dictionary<(int, int), List<int>> _at = new();
    readonly float _minX, _minY;
    readonly Dictionary<NavGraph.TriRef, NavGraph.Node> _stored, _all;
    readonly Dictionary<int, (Vector3 Min, Vector3 Max, string[] Layers)> _owners = new();
    readonly AccessCalibration _cal;
    readonly Dictionary<AccessPass, AccessNpcBody> _body = new();
    readonly Dictionary<(AccessPass, bool), bool[]> _passable = new();
    readonly HashSet<int> _portals;

    public AccessNpcGround(AccessScene scene, AccessCalibration cal)
    {
        Scene = scene; _cal = cal;
        var navs = scene.Navmeshes.Where(n => !n.Geometry.Deleted).ToDictionary(n => n.Geometry.FormKey, n => n.Geometry);
        _stored = NavGraph.Build(navs, NavGraph.LinkPolicy.Default).Nodes;
        _all = NavGraph.Build(navs, NavGraph.LinkPolicy.AllLinks).Nodes;
        _minX = _stored.Count == 0 ? 0 : _stored.Values.Min(n => MathF.Min(n.A.X, MathF.Min(n.B.X, n.C.X)));
        _minY = _stored.Count == 0 ? 0 : _stored.Values.Min(n => MathF.Min(n.A.Y, MathF.Min(n.B.Y, n.C.Y)));
        foreach (var (tri, n) in _stored.OrderBy(x => x.Key.Mesh.ToString(), StringComparer.Ordinal).ThenBy(x => x.Key.Index))
        {
            float lx = MathF.Min(n.A.X, MathF.Min(n.B.X, n.C.X)), hx = MathF.Max(n.A.X, MathF.Max(n.B.X, n.C.X));
            float ly = MathF.Min(n.A.Y, MathF.Min(n.B.Y, n.C.Y)), hy = MathF.Max(n.A.Y, MathF.Max(n.B.Y, n.C.Y));
            for (int i = (int)MathF.Floor((lx - _minX) / Step); _minX + (i + 0.5f) * Step <= hx; i++)
                for (int j = (int)MathF.Floor((ly - _minY) / Step); _minY + (j + 0.5f) * Step <= hy; j++)
                {
                    float x = _minX + (i + 0.5f) * Step, y = _minY + (j + 0.5f) * Step;
                    if (!Inside(n, x, y)) continue;
                    float z = RouteConnectivity.HeightAt(V(n.A), V(n.B), V(n.C), x, y) ?? n.Centroid.Z;
                    var list = _at.TryGetValue((i, j), out var l) ? l : _at[(i, j)] = new();
                    // a point on the edge two triangles share is one sample
                    if (list.Any(k => MathF.Abs(_samples[k].P.Z - z) < 0.5f)) continue;
                    list.Add(_samples.Count);
                    _samples.Add(new AccessGroundSample(i, j, new Vector3(x, y, z), tri));
                }
        }
        foreach (var t in scene.Collision.Triangles)
        {
            var lo = Vector3.Min(t.A, Vector3.Min(t.B, t.C)); var hi = Vector3.Max(t.A, Vector3.Max(t.B, t.C));
            _owners[t.Owner] = _owners.TryGetValue(t.Owner, out var o)
                ? (Vector3.Min(o.Min, lo), Vector3.Max(o.Max, hi), o.Layers.Contains(t.Layer) ? o.Layers : [.. o.Layers, t.Layer])
                : (lo, hi, [t.Layer]);
        }
        // a load door is where an NPC goes through, not a wall in its way
        _portals = scene.LoadDoors.Select(d => d.Ref).ToHashSet();
    }

    static Vec3 V(Vector3 v) => new(v.X, v.Y, v.Z);

    static bool Inside(NavGraph.Node n, float x, float y)
    {
        static float Cross(Vector3 a, Vector3 b, float x, float y) => (b.X - a.X) * (y - a.Y) - (b.Y - a.Y) * (x - a.X);
        float d1 = Cross(n.A, n.B, x, y), d2 = Cross(n.B, n.C, x, y), d3 = Cross(n.C, n.A, x, y);
        const float e = 1e-3f;
        bool neg = d1 < -e || d2 < -e || d3 < -e, pos = d1 > e || d2 > e || d3 > e;
        return !(neg && pos);
    }

    /// <summary>Whether the calibration settles that a solid standing on intact walking ground stops an NPC
    /// (npc.wall-on-walking-ground). While it is open the generous pass lets every solid stand aside (plan 2.4: unknowns
    /// resolve for access) and the strict pass keeps them.</summary>
    public bool WallsStop => _cal.IsSettled(AccessBehaviours.NpcWallOnWalkingGround) && _cal.Entry(AccessBehaviours.NpcWallOnWalkingGround).Answer == "yes";

    /// <summary>Whether a point lies over an undeleted navmesh triangle (in plan).</summary>
    public bool OnNavmesh(Vector2 p) => _stored.Values.Any(n => Inside(n, p.X, p.Y));

    /// <summary>How many units of walking ground a solid stands across (the width a NpcWallUnmeasured reason states): its
    /// footprint's centre line along its longer side, sampled every unit, counted where a navmesh triangle lies under it.</summary>
    public int WalkingGroundSpan(int owner)
    {
        var pts = Scene.Collision.Triangles.Where(t => t.Owner == owner).SelectMany(t => new[] { t.A, t.B, t.C }).Select(v => new Vector2(v.X, v.Y)).Distinct().ToList();
        if (pts.Count < 2) return 0;
        // the footprint's smallest enclosing rectangle over the directions of its own edges
        (Vector2 U, float Lo, float Hi, float Lo2, float Hi2)? best = null; float area = float.MaxValue;
        foreach (var a in pts) foreach (var b in pts)
        {
            var d = b - a; if (d.LengthSquared() < 1e-6f) continue;
            var u = Vector2.Normalize(d); var v = new Vector2(-u.Y, u.X);
            float lo = pts.Min(p => Vector2.Dot(p, u)), hi = pts.Max(p => Vector2.Dot(p, u)), lo2 = pts.Min(p => Vector2.Dot(p, v)), hi2 = pts.Max(p => Vector2.Dot(p, v));
            if ((hi - lo) * (hi2 - lo2) < area - 1e-3f) { area = (hi - lo) * (hi2 - lo2); best = (u, lo, hi, lo2, hi2); }
        }
        var (bu, blo, bhi, blo2, bhi2) = best!.Value;
        var bv = new Vector2(-bu.Y, bu.X);
        if (bhi2 - blo2 > bhi - blo) { (bu, bv) = (bv, -bu); (blo, bhi, blo2, bhi2) = (blo2, bhi2, -bhi, -blo); }
        float mid = (blo2 + bhi2) / 2; int covered = 0;
        for (float t = blo + 0.5f; t < bhi; t += 1) if (OnNavmesh(bu * t + bv * mid)) covered++;
        return covered;
    }

    public AccessNpcBody Body(AccessPass pass) => _body.TryGetValue(pass, out var b) ? b : _body[pass] = AccessNpcBody.Of(_cal, pass);

    /// <summary>Whether a reference's collision stops an NPC in this pass by its layers: a layer the calibration says blocks
    /// the body does in both passes; an open one only in the strict pass.</summary>
    public bool LayerStops(int owner, AccessPass pass)
    {
        if (_portals.Contains(owner) || !_owners.TryGetValue(owner, out var o)) return false;
        if (pass == AccessPass.Generous && !WallsStop) return false;
        foreach (var layer in o.Layers)
        {
            var a = _cal.LayerEffect(layer, AccessActorField.Npc, AccessLayerEffect.BlocksBody);
            if (a == LayerAnswer.Yes || a == LayerAnswer.Open && pass == AccessPass.Strict) return true;
        }
        return false;
    }

    /// <summary>Whether <paramref name="owner"/> stops this pass's body standing at <paramref name="feet"/>.</summary>
    public bool Stops(int owner, AccessPass pass, float feet, int? except = null) =>
        owner != except && LayerStops(owner, pass) && Body(pass).Stops(_owners[owner].Min.Z, _owners[owner].Max.Z, feet);

    /// <summary>The references that stop a body of this pass at <paramref name="p"/> (feet at p.Z): the strict body's column
    /// of the model radius, or the generous body's point.</summary>
    public IEnumerable<int> StoppersAt(Vector3 p, AccessPass pass, int? except = null, bool unread = true)
    {
        var b = Body(pass);
        float high = float.IsPositiveInfinity(b.Top) ? p.Z + 1e5f : p.Z + b.Top;
        var hits = Scene.Collision.Column(p.X, p.Y, MathF.Max(b.Radius, 1e-3f), p.Z, high).Select(h => h.Owner).Distinct();
        foreach (var o in hits) if (Stops(o, pass, p.Z, except)) yield return o;
        if (pass == AccessPass.Strict && unread)
            foreach (var u in UnreadAt(p, b.Radius)) yield return u;
    }

    /// <summary>Unread shapes whose known bounds the strict body at <paramref name="p"/> meets (plan 2.4: the strict pass blocks
    /// an unread shape's whole bounds).</summary>
    public IEnumerable<int> UnreadAt(Vector3 p, float radius)
    {
        foreach (var u in Scene.Unread)
        {
            if (u.KnownBounds is not { } kb) continue;
            var r = Scene.Refs[u.Ref];
            var w = SpatialOverlap.ToWorld(kb, r.Position, r.Rotation, r.Scale);
            if (w.Max.Z <= p.Z || p.X < w.Min.X - radius || p.X > w.Max.X + radius || p.Y < w.Min.Y - radius || p.Y > w.Max.Y + radius) continue;
            yield return u.Ref;
        }
    }

    /// <summary>The references a body of this pass meets moving from <paramref name="a"/> to <paramref name="b"/>: the line
    /// between them at heights through the body's band (a full-width cut), plus, in the strict pass, the body's column at
    /// both ends.</summary>
    public IEnumerable<int> StoppersOn(Vector3 a, Vector3 b, AccessPass pass, int? except = null, bool unread = true)
    {
        var body = Body(pass);
        float band = float.IsPositiveInfinity(body.StepUp) ? Step : body.StepUp;
        var seen = new HashSet<int>();
        for (int k = 1; k <= 7; k++)
        {
            var up = new Vector3(0, 0, band * k / 8f);
            foreach (var h in Scene.Collision.Segment(a + up, b + up))
                if (seen.Add(h.Owner) && Stops(h.Owner, pass, MathF.Min(a.Z, b.Z), except)) yield return h.Owner;
        }
        if (pass == AccessPass.Strict)
            foreach (var o in StoppersAt(a, pass, except, unread).Concat(StoppersAt(b, pass, except, unread))) if (seen.Add(o)) yield return o;
    }

    bool[] Passable(AccessPass pass, bool unread)
    {
        if (_passable.TryGetValue((pass, unread), out var p)) return p;
        p = new bool[_samples.Count];
        for (int k = 0; k < p.Length; k++) p[k] = !StoppersAt(_samples[k].P, pass, null, unread).Any();
        return _passable[(pass, unread)] = p;
    }

    /// <summary>Whether two triangles are joined for this pass (plan 2.4): the same triangle, or a link the record stores (the
    /// strict pass); any link, ledge links included, or a shared edge with no stored link (the generous pass).</summary>
    public bool Joined(NavGraph.TriRef a, NavGraph.TriRef b, AccessPass pass)
    {
        if (a == b) return true;
        if (_stored.TryGetValue(a, out var na) && na.Links.Any(l => l.To == b)) return true;
        if (pass == AccessPass.Strict) return false;
        if (_all.TryGetValue(a, out var aa) && aa.Links.Any(l => l.To == b)) return true;
        if (!_stored.TryGetValue(b, out var nb) || na is null) return false;
        int shared = 0;
        foreach (var p in new[] { na.A, na.B, na.C })
            if (Vector3.DistanceSquared(p, nb.A) < 1e-4f || Vector3.DistanceSquared(p, nb.B) < 1e-4f || Vector3.DistanceSquared(p, nb.C) < 1e-4f) shared++;
        return shared >= 2;
    }

    IEnumerable<int> Neighbours(int k)
    {
        var s = _samples[k];
        foreach (var (di, dj) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
            if (_at.TryGetValue((s.I + di, s.J + dj), out var l)) foreach (var n in l) yield return n;
    }

    /// <summary>Every sample a body of this pass reaches from <paramref name="from"/>, moving between neighbouring samples on
    /// joined triangles without being stopped. With <paramref name="unread"/> false the strict pass ignores unread shapes
    /// (used only to name what stopped it).</summary>
    public HashSet<int> Reach(IEnumerable<int> from, AccessPass pass, bool unread = true)
    {
        var ok = Passable(pass, unread);
        var body = Body(pass);
        var seen = new HashSet<int>(); var q = new Queue<int>();
        foreach (var f in from) if (ok[f] && seen.Add(f)) q.Enqueue(f);
        while (q.Count > 0)
        {
            int k = q.Dequeue(); var s = _samples[k];
            foreach (var n in Neighbours(k))
            {
                if (seen.Contains(n) || !ok[n]) continue;
                var t = _samples[n];
                if (MathF.Abs(t.P.Z - s.P.Z) > body.StepUp) continue;
                if (!Joined(s.Tri, t.Tri, pass) && !Joined(t.Tri, s.Tri, pass)) continue;
                if (StoppersOn(s.P, t.P, pass, null, unread).Any()) continue;
                seen.Add(n); q.Enqueue(n);
            }
        }
        return seen;
    }

    /// <summary>The samples a start at <paramref name="p"/> stands on: those in the navmesh triangle under it (nearest in
    /// height), else the nearest sample within one raster square.</summary>
    public IReadOnlyList<int> StartAt(Vector3 p)
    {
        var under = _samples.Select((s, k) => (s, k)).Where(x => _stored.TryGetValue(x.s.Tri, out var n) && Inside(n, p.X, p.Y)
                                                               && MathF.Abs(x.s.P.Z - p.Z) <= Step * 4).ToList();
        if (under.Count > 0)
        {
            var tri = under.OrderBy(x => MathF.Abs(x.s.P.Z - p.Z)).First().s.Tri;
            return under.Where(x => x.s.Tri == tri).Select(x => x.k).ToList();
        }
        return _samples.Select((s, k) => (s, k)).Where(x => Vector2.Distance(new(x.s.P.X, x.s.P.Y), new(p.X, p.Y)) <= Step && MathF.Abs(x.s.P.Z - p.Z) <= Step * 4)
                       .Select(x => x.k).ToList();
    }

    /// <summary>The samples in the triangles the navmesh's door table puts before <paramref name="door"/>.</summary>
    public IReadOnlyList<int> BeforeDoor(FormKey door)
    {
        var tris = new HashSet<NavGraph.TriRef>();
        foreach (var n in Scene.Navmeshes)
            foreach (var d in n.Geometry.DoorTriangles ?? [])
                if (d.Door == door) tris.Add(new NavGraph.TriRef(n.Geometry.FormKey, d.TriangleBeforeDoor));
        return _samples.Select((s, k) => (s, k)).Where(x => tris.Contains(x.s.Tri)).Select(x => x.k).ToList();
    }
}
