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
    readonly (float Lo, float Hi) _z = ZRange(Min, Max, Position, Rotation, Scale);

    static (float, float) ZRange(Vector3 min, Vector3 max, Vector3 pos, Vector3 rot, float scale)
    {
        var r = SpatialOverlap.RefrRotation(new Vec3(rot.X, rot.Y, rot.Z));
        var zs = Enumerable.Range(0, 8).Select(i => (Vector3.Transform(new Vector3((i & 1) == 0 ? min.X : max.X, (i & 2) == 0 ? min.Y : max.Y,
                                                                                  (i & 4) == 0 ? min.Z : max.Z) * scale, r) + pos).Z).ToList();
        return (zs.Min(), zs.Max());
    }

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

    public float WorldMinZ => _z.Lo;
    public float WorldMaxZ => _z.Hi;

    /// <summary>Whether the segment from <paramref name="a"/> to <paramref name="b"/> enters the box's open interior (an exact
    /// slab test in the box's frame; a segment along a face does not enter).</summary>
    public bool SegmentHits(Vector3 a, Vector3 b)
    {
        var la = ToLocal(a); var d = ToLocal(b) - la;
        float t0 = 0, t1 = 1;
        for (int k = 0; k < 3; k++)
        {
            float o = k == 0 ? la.X : k == 1 ? la.Y : la.Z, dd = k == 0 ? d.X : k == 1 ? d.Y : d.Z;
            float lo = k == 0 ? Min.X : k == 1 ? Min.Y : Min.Z, hi = k == 0 ? Max.X : k == 1 ? Max.Y : Max.Z;
            if (MathF.Abs(dd) < 1e-7f) { if (o <= lo || o >= hi) return false; continue; }
            float ta = (lo - o) / dd, tb = (hi - o) / dd;
            if (ta > tb) (ta, tb) = (tb, ta);
            t0 = MathF.Max(t0, ta); t1 = MathF.Min(t1, tb);
            if (t0 >= t1) return false;
        }
        return true;
    }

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
    public bool Connected(int from, int to, IReadOnlySet<int>? without = null)
    {
        bool Out(int i) => Triangles[i].Deleted || (without?.Contains(i) ?? false);
        if (from < 0 || to < 0 || Out(from) || Out(to)) return false;
        var seen = new bool[Triangles.Count]; var q = new Queue<int>(); q.Enqueue(from); seen[from] = true;
        while (q.Count > 0)
        {
            int i = q.Dequeue();
            if (i == to) return true;
            foreach (var j in Triangles[i].Links)
                if (j >= 0 && j < Triangles.Count && !seen[j] && !Out(j)) { seen[j] = true; q.Enqueue(j); }
        }
        return false;
    }

    /// <summary>Whether two triangles share an edge on the plane (two vertices in common), whatever their stored links say.</summary>
    public bool Touch(int a, int b)
    {
        var va = new[] { Triangles[a].A, Triangles[a].B, Triangles[a].C };
        var vb = new[] { Triangles[b].A, Triangles[b].B, Triangles[b].C };
        return va.Count(p => vb.Any(q => Vector3.Distance(p, q) < 0.01f)) >= 2;
    }

    /// <summary>Whether <paramref name="a"/>'s stored links name <paramref name="b"/>.</summary>
    public bool Linked(int a, int b) => Triangles[a].Links.Contains(b);

    /// <summary>The undeleted triangles whose centroid <paramref name="where"/> accepts.</summary>
    public HashSet<int> Where(Func<Vector3, bool> where) =>
        Triangles.Where(t => !t.Deleted && where(t.Centroid)).Select(t => t.Index).ToHashSet();
}

/// <summary>A placed seat: its reference, placement and its model's entries (offset in model space, heading, flags), read
/// back from the written plugin and the fixture's mesh table.</summary>
public sealed record OracleSeat(FormKey Ref, Vector3 Position, Vector3 Rotation, IReadOnlyList<FixtureEntry> Entries)
{
    /// <summary>The world point of an entry's marker, placed by the engine's rotation.</summary>
    public Vector3 Marker(FixtureEntry e) => Vector3.Transform(e.Offset, SpatialOverlap.RefrRotation(new Vec3(Rotation.X, Rotation.Y, Rotation.Z))) + Position;

    /// <summary>Every (entry, flag, world direction from the seat towards where an actor stands for it), each direction from
    /// the engine's one owner of an entry's sense (<see cref="FurnitureEntrySides"/>): a Front flag at heading 0 needs no
    /// declared sense; every other flag needs <paramref name="sense"/> and throws without it.</summary>
    public IEnumerable<(FixtureEntry Entry, string Flag, Vector2 Direction)> Approaches(string? sense)
    {
        foreach (var e in Entries)
            foreach (var flag in e.EntryPoints.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                yield return (e, flag, flag == "Front" && e.Heading == 0 ? FurnitureEntrySides.Front(Rotation.Z)
                    : FurnitureEntrySides.ApproachFrom(sense, Rotation.Z, e.Heading, flag)
                      ?? throw new InvalidOperationException($"the {flag} entry of {Ref} needs a declared entry sense"));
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
    public IReadOnlyList<OracleSeat> Seats { get; }
    /// <summary>Each plugin read, with the masters its header names (the plugin's actual master list).</summary>
    public IReadOnlyDictionary<ModKey, IReadOnlyList<ModKey>> MastersOf { get; }
    readonly Dictionary<FormKey, FormKey> _cellOf;

    OracleScene(List<OracleBox> boxes, Dictionary<FormKey, OracleNavmesh> navs, List<OracleDoor> doors, List<OracleSeat> seats,
                Dictionary<FormKey, FormKey> cellOf, Dictionary<ModKey, IReadOnlyList<ModKey>> masters)
    { Boxes = boxes; Navmeshes = navs; Doors = doors; Seats = seats; _cellOf = cellOf; MastersOf = masters; }

    public static OracleScene Read(AccessFixture f, FixtureOrder order, params FixturePlugin[] plugins)
    {
        var placed = new Dictionary<FormKey, (IPlacedObjectGetter R, FormKey Cell)>();
        var navs = new Dictionary<FormKey, (INavigationMeshGetter N, FormKey Cell)>();
        var models = new Dictionary<FormKey, string?>();
        var furniture = new HashSet<FormKey>();
        var masters = new Dictionary<ModKey, IReadOnlyList<ModKey>>();
        var mods = new List<ISkyrimModDisposableGetter>();
        try
        {
            foreach (var p in plugins)
            {
                var m = SkyrimMod.CreateFromBinaryOverlay(order.Paths[p.Key], AccessFixture.Rel);
                mods.Add(m);
                masters[p.Key] = m.ModHeader.MasterReferences.Select(x => x.Master).ToList();
                foreach (var rec in m.EnumerateMajorRecords())
                {
                    if (rec is IModeledGetter md && rec is not IPlacedGetter) models[rec.FormKey] = md.Model?.File.ToString();
                    if (rec is IFurnitureGetter) furniture.Add(rec.FormKey);
                }
                foreach (var cell in m.EnumerateMajorRecords<ICellGetter>())
                {
                    foreach (var r in cell.Temporary.Concat(cell.Persistent).OfType<IPlacedObjectGetter>()) placed[r.FormKey] = (r, cell.FormKey);
                    foreach (var n in cell.NavigationMeshes) navs[n.FormKey] = (n, cell.FormKey);
                }
            }
            var boxes = new List<OracleBox>(); var doors = new List<OracleDoor>(); var seats = new List<OracleSeat>(); var cellOf = new Dictionary<FormKey, FormKey>();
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
                if (furniture.Contains(r.Base.FormKey) && models.GetValueOrDefault(r.Base.FormKey) is { } fm && f.Lookup(fm) is { } fmesh)
                    seats.Add(new OracleSeat(key, pos, rot, fmesh.Entries));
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
            return new OracleScene(boxes, meshes, doors, seats, cellOf, masters);
        }
        finally { foreach (var m in mods) m.Dispose(); }
    }

    public IEnumerable<OracleBox> In(FixtureRoom room) => InCell(room.Cell);
    public IEnumerable<OracleBox> InCell(FormKey cell) => Boxes.Where(b => _cellOf.GetValueOrDefault(b.Ref) == cell);
    public IEnumerable<OracleBox> Of(FixtureRef r) => Boxes.Where(b => b.Ref == r.Key);
    public OracleSeat Seat(FixtureRef r) => Seats.Single(x => x.Ref == r.Key);
    public OracleNavmesh Navmesh(FixtureRoom room) => Navmeshes.Values.Single(n => n.Cell == room.Cell);
    public OracleDoor Door(FixtureRef r) => Doors.Single(d => d.Ref == r.Key);

    /// <summary>The boxes of <paramref name="room"/> that a point lies inside.</summary>
    public List<OracleBox> Inside(FixtureRoom room, Vector3 p) => In(room).Where(b => b.Contains(p)).ToList();

    /// <summary>The boxes a segment enters (exactly, <see cref="OracleBox.SegmentHits"/>).</summary>
    public List<OracleBox> Crossed(FixtureRoom room, Vector3 a, Vector3 b, Func<OracleBox, bool>? which = null) =>
        In(room).Where(x => (which?.Invoke(x) ?? true) && x.SegmentHits(a, b)).ToList();

    /// <summary>Whether a standing body (a vertical cylinder of <paramref name="radius"/> from <paramref name="feet"/> + 1 to
    /// <paramref name="feet"/> + <paramref name="height"/>) at the floor point <paramref name="p"/> touches any box (every
    /// fixture box is turned about z only, so its footprint is the same at every height it spans).</summary>
    public static bool BodyBlocked(IReadOnlyList<OracleBox> boxes, Vector2 p, float radius, float feet, float height)
    {
        foreach (var b in boxes)
        {
            float lo = MathF.Max(feet + 1, b.WorldMinZ), hi = MathF.Min(feet + height, b.WorldMaxZ);
            if (lo > hi) continue;
            if (b.FootprintDistance(new Vector3(p, (lo + hi) / 2)) < radius) return true;
        }
        return false;
    }

    /// <summary>Whether a box of <paramref name="boxes"/> has its top within half a unit of <paramref name="feet"/> under the
    /// point (the floor holds a foot placed exactly there). A point on the seam where two slabs abut is held: containment is
    /// padded by a hundredth of a unit, far below any gap a case is about.</summary>
    public static bool Supported(IReadOnlyList<OracleBox> boxes, Vector2 p, float feet = 0) =>
        boxes.Any(b => b.WorldMaxZ >= feet - 0.5f && b.WorldMaxZ <= feet + 0.5f && b.Contains(new Vector3(p, feet - 0.25f), 0.01f));

    /// <summary>Every floor point (on a grid of <paramref name="step"/>) a body can reach from <paramref name="start"/> inside
    /// the rectangle, moving between neighbouring grid points it fits at; a flood fill, so a body squeezes nowhere it does
    /// not fit. Boxes in <paramref name="ignore"/> are left out (the floor slab under the feet is never in reach of the body,
    /// whose lowest point is one unit above the floor).</summary>
    /// <remarks><paramref name="support"/>: every point the body's centre passes must stand on a box top at the feet (strict
    /// continuous support; a slot narrower than the grid step is still found, since the flood moves one grid step at a time
    /// and each step is checked at its end point and its middle). <paramref name="stepUp"/>: a box whose top is at most this
    /// far above the feet is stepped onto and does not block the body (a scene with nothing overhead).</remarks>
    public BodyReach Reach(FixtureRoom room, Vector2 start, float radius, float height = 128, float feet = 0, float step = 4,
                           (float MinX, float MinY, float MaxX, float MaxY)? bounds = null, Func<OracleBox, bool>? ignore = null,
                           bool support = false, float stepUp = 0) =>
        Reach(In(room), start, radius, height, feet, step, bounds, ignore, support, stepUp);

    public static BodyReach Reach(IEnumerable<OracleBox> inCell, Vector2 start, float radius, float height = 128, float feet = 0, float step = 4,
                                  (float MinX, float MinY, float MaxX, float MaxY)? bounds = null, Func<OracleBox, bool>? ignore = null,
                                  bool support = false, float stepUp = 0)
    {
        var all = inCell.Where(b => !(ignore?.Invoke(b) ?? false)).ToList();
        var boxes = all.Where(b => b.WorldMaxZ > feet + stepUp).ToList();
        var (x0, y0, x1, y1) = bounds ?? (0, 0, 1024, 512);
        int nx = (int)((x1 - x0) / step) + 1, ny = (int)((y1 - y0) / step) + 1;
        var free = new bool?[nx, ny]; var reached = new bool[nx, ny];
        bool Free(int i, int j) => free[i, j] ??= !BodyBlocked(boxes, new Vector2(x0 + i * step, y0 + j * step), radius, feet, height)
                                                  && (!support || Supported(all, new Vector2(x0 + i * step, y0 + j * step), feet));
        bool Between(int i, int j, int a, int b) => !support || Supported(all, new Vector2(x0 + (i + a) * step / 2, y0 + (j + b) * step / 2), feet);
        int si = (int)MathF.Round((start.X - x0) / step), sj = (int)MathF.Round((start.Y - y0) / step);
        var q = new Queue<(int, int)>();
        if (si >= 0 && sj >= 0 && si < nx && sj < ny && Free(si, sj)) { reached[si, sj] = true; q.Enqueue((si, sj)); }
        while (q.Count > 0)
        {
            var (i, j) = q.Dequeue();
            foreach (var (di, dj) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
            {
                int a = i + di, b = j + dj;
                if (a < 0 || b < 0 || a >= nx || b >= ny || reached[a, b] || !Free(a, b) || !Between(i, j, a, b)) continue;
                reached[a, b] = true; q.Enqueue((a, b));
            }
        }
        return new BodyReach(x0, y0, step, reached);
    }

    /// <summary>A straight line from the eye over a reached stance to a point inside <paramref name="target"/>'s boxes that no
    /// other box of the room stops, within <paramref name="pick"/> of the eye; null when none exists. Brute force: every reached
    /// grid point within reach (every <paramref name="stanceStep"/> units), eyes from <paramref name="eyeLow"/> to
    /// <paramref name="eyeHigh"/> above the feet, and a 5 x 5 x 5 grid of points half a unit inside each target box.</summary>
    public (Vector3 Eye, Vector3 Point)? ClearLine(FixtureRoom room, BodyReach reach, FixtureRef target, float pick, float feet = 0,
                                                    float eyeLow = 120.5f, float eyeHigh = 120.5f, float stanceStep = 8, Func<OracleBox, bool>? ignore = null)
    {
        var mine = Of(target).ToList();
        var others = In(room).Where(b => b.Ref != target.Key && !(ignore?.Invoke(b) ?? false)).ToList();
        var points = new List<Vector3>();
        foreach (var b in mine)
            for (int i = 0; i <= 4; i++) for (int j = 0; j <= 4; j++) for (int k = 0; k <= 4; k++)
            {
                var inner = new Vector3(0.5f, 0.5f, 0.5f) / b.Scale;
                var size = b.Max - b.Min - 2 * inner;
                points.Add(b.ToWorld(b.Min + inner + size * new Vector3(i / 4f, j / 4f, k / 4f)));
            }
        var centre = points.Aggregate(Vector3.Zero, (a, p) => a + p) / points.Count;
        float spread = points.Max(p => Vector2.Distance(new(p.X, p.Y), new(centre.X, centre.Y)));
        foreach (var st in reach.Points(stanceStep))
        {
            if (Vector2.Distance(st, new(centre.X, centre.Y)) > pick + spread) continue;
            for (float e = eyeLow; e <= eyeHigh + 0.01f; e += 4)
            {
                var eye = new Vector3(st, feet + e);
                foreach (var p in points)
                    if (Vector3.Distance(eye, p) <= pick && !others.Any(o => o.SegmentHits(eye, p))) return (eye, p);
            }
        }
        return null;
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

    /// <summary>Every reached grid point, thinned to every <paramref name="every"/> units.</summary>
    public IEnumerable<Vector2> Points(float every)
    {
        int k = Math.Max(1, (int)MathF.Round(every / step));
        for (int i = 0; i < reached.GetLength(0); i += k)
            for (int j = 0; j < reached.GetLength(1); j += k)
                if (reached[i, j]) yield return new Vector2(x0 + i * step, y0 + j * step);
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
