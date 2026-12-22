using System.Numerics;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Aspects;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using SkyWright.TestKit;

namespace SkyWright.Engine.Tests.Access.Oracle;

// THE INDEPENDENT GEOMETRY ORACLE (Codex's S0 review item 3): it shows that an acceptance fixture is the scene its case
// describes, by reading the written plugins back with Mutagen and answering simple questions by brute force: is a point
// inside a solid, is a segment clear, can a body of a given radius get from one place to another on the floor, are two
// navmesh triangles connected, do two boxes overlap. It places a box only through the engine's one REFR rotation
// (SpatialOverlap.RefrRotation) and the fixture's own table of synthetic meshes; it shares nothing with the access
// detectors, which never call it, and it never calls them.

/// <summary>One solid box of the scene: a collision box of a placed object's model, or a placed primitive (a marker), in the
/// model's frame, with the reference's placement.</summary>
public sealed record OracleBox(FormKey Ref, FormKey Base, string Layer, Vector3 Min, Vector3 Max, Vector3 Position, Vector3 Rotation, float Scale)
{
    readonly Matrix4x4 _r = SpatialOverlap.RefrRotation(new Vec3(Rotation.X, Rotation.Y, Rotation.Z));
    readonly Matrix4x4 _inverse = Matrix4x4.Transpose(SpatialOverlap.RefrRotation(new Vec3(Rotation.X, Rotation.Y, Rotation.Z)));

    /// <summary>A world point in the box's model frame (the inverse of the engine's placement: the rotation is orthonormal).</summary>
    public Vector3 ToLocal(Vector3 world) => Vector3.Transform(world - Position, _inverse) / Scale;

    public Vector3 ToWorld(Vector3 local) => Vector3.Transform(local * Scale, _r) + Position;

    public bool Contains(Vector3 world, float pad = 0)
    {
        var l = ToLocal(world); float p = pad / Scale;
        return l.X > Min.X - p && l.X < Max.X + p && l.Y > Min.Y - p && l.Y < Max.Y + p && l.Z > Min.Z - p && l.Z < Max.Z + p;
    }

    public IEnumerable<Vector3> WorldCorners() => Enumerable.Range(0, 8).Select(i => ToWorld(new Vector3(
        (i & 1) == 0 ? Min.X : Max.X, (i & 2) == 0 ? Min.Y : Max.Y, (i & 4) == 0 ? Min.Z : Max.Z)));

    public float WorldMinZ => WorldCorners().Min(c => c.Z);
    public float WorldMaxZ => WorldCorners().Max(c => c.Z);

    /// <summary>The horizontal distance from a world point to the box's footprint at the point's height (the box turned about
    /// z only, as every fixture box is), or +inf when the height misses the box.</summary>
    public float FootprintDistance(Vector3 world)
    {
        var l = ToLocal(world);
        if (l.Z < Min.Z || l.Z > Max.Z) return float.PositiveInfinity;
        float dx = MathF.Max(MathF.Max(Min.X - l.X, 0), l.X - Max.X), dy = MathF.Max(MathF.Max(Min.Y - l.Y, 0), l.Y - Max.Y);
        return MathF.Sqrt(dx * dx + dy * dy) * Scale;
    }
}

public sealed record OracleTriangle(int Index, Vector3 A, Vector3 B, Vector3 C, bool Deleted, int[] Links)
{
    public Vector3 Centroid => (A + B + C) / 3;
    public bool Covers(Vector2 p)
    {
        static float Cross(Vector2 o, Vector2 a, Vector2 b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
        Vector2 a = new(A.X, A.Y), b = new(B.X, B.Y), c = new(C.X, C.Y);
        float d1 = Cross(a, b, p), d2 = Cross(b, c, p), d3 = Cross(c, a, p);
        bool neg = d1 < 0 || d2 < 0 || d3 < 0, pos = d1 > 0 || d2 > 0 || d3 > 0;
        return !(neg && pos);
    }
}

public sealed record OracleNavmesh(FormKey Key, FormKey Cell, IReadOnlyList<OracleTriangle> Triangles, IReadOnlyDictionary<FormKey, int> DoorTriangles)
{
    /// <summary>The undeleted triangle under <paramref name="p"/>, or -1.</summary>
    public int At(Vector2 p) => Triangles.FirstOrDefault(t => !t.Deleted && t.Covers(p))?.Index ?? -1;

    /// <summary>Whether the stored links join <paramref name="from"/> to <paramref name="to"/> through undeleted triangles.</summary>
    public bool Connected(int from, int to)
    {
        if (from < 0 || to < 0 || Triangles[from].Deleted || Triangles[to].Deleted) return false;
        var seen = new bool[Triangles.Count]; var q = new Queue<int>(); q.Enqueue(from); seen[from] = true;
        while (q.Count > 0)
        {
            int i = q.Dequeue();
            if (i == to) return true;
            foreach (var j in Triangles[i].Links)
                if (j >= 0 && j < Triangles.Count && !seen[j] && !Triangles[j].Deleted) { seen[j] = true; q.Enqueue(j); }
        }
        return false;
    }
}

/// <summary>A placed load door as the plugins state it: where it is, its yaw, and where its destination puts the player.</summary>
public sealed record OracleDoor(FormKey Ref, FormKey Cell, Vector3 Position, Vector3 Rotation, FormKey Destination, Vector3 Arrival, Vector3 ArrivalRotation);

/// <summary>The scene the given plugins make, in load order: for each record the last plugin that states it wins; a deleted
/// or initially disabled reference is gone.</summary>
public sealed class OracleScene
{
    public IReadOnlyList<OracleBox> Boxes { get; }
    public IReadOnlyDictionary<FormKey, OracleNavmesh> Navmeshes { get; }
    public IReadOnlyList<OracleDoor> Doors { get; }
    readonly Dictionary<FormKey, FormKey> _cellOf;

    OracleScene(List<OracleBox> boxes, Dictionary<FormKey, OracleNavmesh> navs, List<OracleDoor> doors, Dictionary<FormKey, FormKey> cellOf)
    { Boxes = boxes; Navmeshes = navs; Doors = doors; _cellOf = cellOf; }

    public static OracleScene Read(AccessFixture f, FixtureOrder order, params FixturePlugin[] plugins)
    {
        var placed = new Dictionary<FormKey, (IPlacedObjectGetter R, FormKey Cell)>();
        var navs = new Dictionary<FormKey, (INavigationMeshGetter N, FormKey Cell)>();
        var models = new Dictionary<FormKey, string?>();
        var mods = new List<ISkyrimModDisposableGetter>();
        try
        {
            foreach (var p in plugins)
            {
                var m = SkyrimMod.CreateFromBinaryOverlay(order.Paths[p.Key], AccessFixture.Rel);
                mods.Add(m);
                foreach (var rec in m.EnumerateMajorRecords())
                    if (rec is IModeledGetter md && rec is not IPlacedGetter) models[rec.FormKey] = md.Model?.File.ToString();
                foreach (var cell in m.EnumerateMajorRecords<ICellGetter>())
                {
                    foreach (var r in cell.Temporary.Concat(cell.Persistent).OfType<IPlacedObjectGetter>()) placed[r.FormKey] = (r, cell.FormKey);
                    foreach (var n in cell.NavigationMeshes) navs[n.FormKey] = (n, cell.FormKey);
                }
            }
            var boxes = new List<OracleBox>(); var doors = new List<OracleDoor>(); var cellOf = new Dictionary<FormKey, FormKey>();
            foreach (var (key, (r, cell)) in placed)
            {
                if (r.IsDeleted || (r.SkyrimMajorRecordFlags & SkyrimMajorRecord.SkyrimMajorRecordFlag.InitiallyDisabled) != 0 || r.Placement is not { } pl) continue;
                cellOf[key] = cell;
                var pos = new Vector3(pl.Position.X, pl.Position.Y, pl.Position.Z);
                var rot = new Vector3(pl.Rotation.X, pl.Rotation.Y, pl.Rotation.Z);
                float scale = r.Scale ?? 1;
                if (r.Primitive is { } prim)
                {
                    // Mutagen exposes a primitive's bounds as full extents (it doubles the stored half extents)
                    var h = new Vector3(prim.Bounds.X, prim.Bounds.Y, prim.Bounds.Z) / 2;
                    boxes.Add(new OracleBox(key, r.Base.FormKey, "marker", -h, h, pos, rot, scale));
                }
                else if (models.GetValueOrDefault(r.Base.FormKey) is { } model && f.Lookup(model) is { } mesh)
                    foreach (var b in mesh.Collision) boxes.Add(new OracleBox(key, r.Base.FormKey, b.Layer, b.Min, b.Max, pos, rot, scale));
                if (r.TeleportDestination is { } td)
                    doors.Add(new OracleDoor(key, cell, pos, rot, td.Door.FormKey, new Vector3(td.Position.X, td.Position.Y, td.Position.Z),
                                             new Vector3(td.Rotation.X, td.Rotation.Y, td.Rotation.Z)));
            }
            var meshes = new Dictionary<FormKey, OracleNavmesh>();
            foreach (var (key, (n, cell)) in navs)
            {
                if (n.IsDeleted || n.Data is not { } d) continue;
                var verts = d.Vertices.Select(v => new Vector3(v.X, v.Y, v.Z)).ToList();
                var tris = d.Triangles.Select((t, i) => new OracleTriangle(i, verts[t.Vertices.X], verts[t.Vertices.Y], verts[t.Vertices.Z],
                                                                           t.Flags.HasFlag(NavmeshTriangle.Flag.Deleted), [t.EdgeLink_0_1, t.EdgeLink_1_2, t.EdgeLink_2_0])).ToList();
                var doorTris = d.DoorTriangles.ToDictionary(x => x.Door.FormKey, x => (int)x.TriangleBeforeDoor);
                meshes[key] = new OracleNavmesh(key, cell, tris, doorTris);
            }
            return new OracleScene(boxes, meshes, doors, cellOf);
        }
        finally { foreach (var m in mods) m.Dispose(); }
    }

    public IEnumerable<OracleBox> In(FixtureRoom room) => Boxes.Where(b => _cellOf.GetValueOrDefault(b.Ref) == room.Cell);
    public IEnumerable<OracleBox> Of(FixtureRef r) => Boxes.Where(b => b.Ref == r.Key);
    public OracleNavmesh Navmesh(FixtureRoom room) => Navmeshes.Values.Single(n => n.Cell == room.Cell);
    public OracleDoor Door(FixtureRef r) => Doors.Single(d => d.Ref == r.Key);

    /// <summary>The boxes of <paramref name="room"/> that a point lies inside.</summary>
    public List<OracleBox> Inside(FixtureRoom room, Vector3 p) => In(room).Where(b => b.Contains(p)).ToList();

    /// <summary>The boxes a segment passes through, sampled every quarter unit.</summary>
    public List<OracleBox> Crossed(FixtureRoom room, Vector3 a, Vector3 b, Func<OracleBox, bool>? which = null)
    {
        var list = In(room).Where(x => which?.Invoke(x) ?? true).ToList();
        var hit = new HashSet<OracleBox>();
        int n = Math.Max(1, (int)MathF.Ceiling(Vector3.Distance(a, b) * 4));
        for (int i = 0; i <= n; i++)
        {
            var p = Vector3.Lerp(a, b, i / (float)n);
            foreach (var x in list) if (x.Contains(p)) hit.Add(x);
        }
        return hit.ToList();
    }

    /// <summary>Whether a standing body (a vertical cylinder of <paramref name="radius"/> from <paramref name="feet"/> + 1 to
    /// <paramref name="feet"/> + <paramref name="height"/>) at the floor point <paramref name="p"/> touches any box of the room.</summary>
    public bool BodyBlocked(IReadOnlyList<OracleBox> boxes, Vector2 p, float radius, float feet, float height)
    {
        for (float z = feet + 1; z <= feet + height; z += 4)
            foreach (var b in boxes)
                if (b.FootprintDistance(new Vector3(p, z)) < radius) return true;
        return false;
    }

    /// <summary>Every floor point (on a grid of <paramref name="step"/>) a body can reach from <paramref name="start"/> inside
    /// the rectangle, moving between neighbouring grid points it fits at; a flood fill, so a body squeezes nowhere it does
    /// not fit. Boxes in <paramref name="ignore"/> are left out (the floor slab under the feet is never in reach of the body,
    /// whose lowest point is one unit above the floor).</summary>
    public BodyReach Reach(FixtureRoom room, Vector2 start, float radius, float height = 128, float feet = 0, float step = 4,
                           (float MinX, float MinY, float MaxX, float MaxY)? bounds = null, Func<OracleBox, bool>? ignore = null)
    {
        var boxes = In(room).Where(b => !(ignore?.Invoke(b) ?? false)).ToList();
        var (x0, y0, x1, y1) = bounds ?? (0, 0, 1024, 512);
        int nx = (int)((x1 - x0) / step) + 1, ny = (int)((y1 - y0) / step) + 1;
        var free = new bool?[nx, ny]; var reached = new bool[nx, ny];
        bool Free(int i, int j) => free[i, j] ??= !BodyBlocked(boxes, new Vector2(x0 + i * step, y0 + j * step), radius, feet, height);
        int si = (int)MathF.Round((start.X - x0) / step), sj = (int)MathF.Round((start.Y - y0) / step);
        var q = new Queue<(int, int)>();
        if (si >= 0 && sj >= 0 && si < nx && sj < ny && Free(si, sj)) { reached[si, sj] = true; q.Enqueue((si, sj)); }
        while (q.Count > 0)
        {
            var (i, j) = q.Dequeue();
            foreach (var (di, dj) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
            {
                int a = i + di, b = j + dj;
                if (a < 0 || b < 0 || a >= nx || b >= ny || reached[a, b] || !Free(a, b)) continue;
                reached[a, b] = true; q.Enqueue((a, b));
            }
        }
        return new BodyReach(x0, y0, step, reached);
    }

    /// <summary>Whether two boxes share volume: every point of a grid through the smaller box is tested in the larger one.</summary>
    public static bool Overlap(OracleBox a, OracleBox b)
    {
        var (s, l) = Volume(a) <= Volume(b) ? (a, b) : (b, a);
        var size = s.Max - s.Min;
        int Steps(float d) => Math.Clamp((int)MathF.Ceiling(d / 2), 2, 64);
        int nx = Steps(size.X), ny = Steps(size.Y), nz = Steps(size.Z);
        for (int i = 1; i < nx; i++)
            for (int j = 1; j < ny; j++)
                for (int k = 1; k < nz; k++)
                    if (l.Contains(s.ToWorld(s.Min + size * new Vector3(i / (float)nx, j / (float)ny, k / (float)nz)))) return true;
        return false;
        static float Volume(OracleBox x) { var d = x.Max - x.Min; return d.X * d.Y * d.Z * x.Scale * x.Scale * x.Scale; }
    }
}

public sealed class BodyReach(float x0, float y0, float step, bool[,] reached)
{
    /// <summary>Whether the body reached the grid point nearest <paramref name="p"/>.</summary>
    public bool Reached(Vector2 p)
    {
        int i = (int)MathF.Round((p.X - x0) / step), j = (int)MathF.Round((p.Y - y0) / step);
        return i >= 0 && j >= 0 && i < reached.GetLength(0) && j < reached.GetLength(1) && reached[i, j];
    }

    /// <summary>Whether the body reached any grid point within <paramref name="within"/> of <paramref name="p"/>.</summary>
    public bool ReachedNear(Vector2 p, float within)
    {
        for (float dx = -within; dx <= within; dx += step)
            for (float dy = -within; dy <= within; dy += step)
                if (dx * dx + dy * dy <= within * within && Reached(p + new Vector2(dx, dy))) return true;
        return false;
    }
}
