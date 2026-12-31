using System.Numerics;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using SkCell = Mutagen.Bethesda.Skyrim.Cell;

namespace SkyWright.TestKit;

// ACCESS FIXTURES: synthetic cells for the player and NPC access checks' acceptance cases (plan 2026-12-21 interaction access,
// sections 5 and 9), written with Mutagen into a temp folder in the manner of strandprobe's self-test: rooms with navmesh,
// floors and box solids on chosen collision layers, furniture with entry markers, doors and load doors with arrival markers,
// placed actors with a package naming a target, and plugins with masters that add, move, remove, disable or override any of
// them. Models are not written as NIF files: every model path a record names is entered in Meshes (its collision boxes and
// layers, its furniture entries, its provider), and a test hands the access checks a reader over that table. A model left out
// of the table cannot be read, which is how a fixture makes an unread shape.
//
// Units are game units; a room's floor is at z 0 unless a case says otherwise. Yaw is the record's z angle in radians, as the
// engine reads it (SpatialOverlap.RefrRotation: clockwise-positive, a compass heading, so yaw pi/2 turns a model's +y to world
// +x); a wall's yaw is derived from its two ends through the engine's own inverse (FixturePlugin.YawAlong).

/// <summary>One collision box of a synthetic model, in model space, on a collision layer (its editor id).</summary>
public sealed record FixtureBox(Vector3 Min, Vector3 Max, string Layer)
{
    /// <summary>The rest of the collision filter word beyond the layer (null: not stated).</summary>
    public uint? Filter { get; init; }
}

/// <summary>One furniture entry of a synthetic model: the marker's offset in model space, its heading (radians), its animation
/// type and the entry sides it allows ("Front", "Left", "Right", "Behind", "Up", comma-separated).</summary>
public sealed record FixtureEntry(Vector3 Offset, float Heading, string Animation, string EntryPoints);

/// <summary>One collision triangle of a synthetic model (a ramp, a slope, a stair helper), in model space, on a layer.</summary>
public sealed record FixtureTriangle(Vector3 A, Vector3 B, Vector3 C, string Layer);

/// <summary>A synthetic model: collision boxes and triangles (empty when it has none), furniture entries, whether the
/// collision is complete, and the mod or archive that provides the file (the configuration identity names it).</summary>
public sealed record FixtureMesh(IReadOnlyList<FixtureBox> Collision, IReadOnlyList<FixtureEntry> Entries, bool Complete = true,
                                 string Provider = "AxMeshes.bsa")
{
    public IReadOnlyList<FixtureTriangle> Triangles { get; init; } = [];
    /// <summary>For a door: where its solid parts stand at the ends of its animations (null: not told).</summary>
    public Func<SkyWright.Engine.AccessDoorPoses>? DoorPoses { get; init; }
}

/// <summary>A navmesh's triangles before writing: three vertices each, a deleted flag, and which shared edges keep no stored
/// link. Links between triangles that share an edge are written automatically, except across <see cref="Unlinked"/>.</summary>
public sealed class NavShape
{
    public readonly List<(Vector3 A, Vector3 B, Vector3 C, bool Deleted)> Triangles = new();
    /// <summary>Pairs of triangle indexes whose shared edge has no stored link (both directions removed).</summary>
    public readonly HashSet<(int, int)> Unlinked = new();
    /// <summary>Ordered pairs (from, to) of triangles sharing an edge where only <c>from</c> stores the link to <c>to</c>: a
    /// one-way link (as a ledge down is stored), the reverse link left out.</summary>
    public readonly HashSet<(int From, int To)> OneWay = new();
    /// <summary>Triangle index -> the door reference whose door triangle it is.</summary>
    public readonly Dictionary<int, FormKey> DoorTriangles = new();

    /// <summary>A flat rectangle of squares of <paramref name="cell"/> units, two triangles each, at height <paramref name="z"/>;
    /// a square whose centre <paramref name="omit"/> accepts is left out (a hole or a missing strip).</summary>
    public static NavShape Grid(float minX, float minY, float maxX, float maxY, float z, float cell = 64, Func<float, float, bool>? omit = null)
    {
        var s = new NavShape();
        s.AddGrid(minX, minY, maxX, maxY, z, cell, omit);
        return s;
    }

    public NavShape AddGrid(float minX, float minY, float maxX, float maxY, float z, float cell = 64, Func<float, float, bool>? omit = null)
    {
        for (float y = minY; y < maxY - 0.01f; y += cell)
            for (float x = minX; x < maxX - 0.01f; x += cell)
            {
                float x1 = MathF.Min(x + cell, maxX), y1 = MathF.Min(y + cell, maxY);
                if (omit?.Invoke((x + x1) / 2, (y + y1) / 2) == true) continue;
                Vector3 a = new(x, y, z), b = new(x1, y, z), c = new(x1, y1, z), d = new(x, y1, z);
                Triangles.Add((a, b, c, false));
                Triangles.Add((a, c, d, false));
            }
        return this;
    }

    /// <summary>A strip one triangle pair wide from <paramref name="from"/> to <paramref name="to"/>, <paramref name="width"/>
    /// units across: the diagonal walkable sliver of plan 9.2 when it runs off the grid's axes.</summary>
    public NavShape AddStrip(Vector2 from, Vector2 to, float width, float z)
    {
        var along = Vector2.Normalize(to - from);
        var side = new Vector2(-along.Y, along.X) * (width / 2);
        Vector3 V(Vector2 p) => new(p.X, p.Y, z);
        Vector3 a = V(from - side), b = V(to - side), c = V(to + side), d = V(from + side);
        Triangles.Add((a, b, c, false));
        Triangles.Add((a, c, d, false));
        return this;
    }

    /// <summary>Flag deleted every triangle whose centroid <paramref name="where"/> accepts (the record keeps them).</summary>
    public NavShape Delete(Func<float, float, bool> where)
    {
        for (int i = 0; i < Triangles.Count; i++)
        {
            var t = Triangles[i]; var c = (t.A + t.B + t.C) / 3;
            if (where(c.X, c.Y)) Triangles[i] = t with { Deleted = true };
        }
        return this;
    }

    /// <summary>Remove the stored links across every shared edge lying on the line x = <paramref name="at"/> (when
    /// <paramref name="vertical"/>) or y = <paramref name="at"/>: the triangles still share the edge (case 1b).</summary>
    public NavShape UnlinkAt(float at, bool vertical)
    {
        var edges = SharedEdges();
        foreach (var ((i, j), (p, q)) in edges)
            if (vertical ? MathF.Abs(p.X - at) < 0.01f && MathF.Abs(q.X - at) < 0.01f : MathF.Abs(p.Y - at) < 0.01f && MathF.Abs(q.Y - at) < 0.01f)
                Unlinked.Add((Math.Min(i, j), Math.Max(i, j)));
        return this;
    }

    /// <summary>Make the links across the line x = <paramref name="at"/> one-way: only a triangle west of it stores its link to the
    /// triangle east of it (<paramref name="eastward"/>), or only the east one to the west one.</summary>
    public NavShape OneWayAtX(float at, bool eastward)
    {
        foreach (var ((i, j), (p, q)) in SharedEdges())
            if (MathF.Abs(p.X - at) < 0.01f && MathF.Abs(q.X - at) < 0.01f)
            {
                bool iWest = (Triangles[i].A.X + Triangles[i].B.X + Triangles[i].C.X) / 3 < at;
                var (west, east) = iWest ? (i, j) : (j, i);
                OneWay.Add(eastward ? (west, east) : (east, west));
            }
        return this;
    }

    /// <summary>Make the triangle nearest <paramref name="at"/> (by centroid, on the plane) the door triangle of
    /// <paramref name="door"/>.</summary>
    public NavShape DoorAt(Vector2 at, FormKey door)
    {
        int best = -1; float bd = float.MaxValue;
        for (int i = 0; i < Triangles.Count; i++)
        {
            var t = Triangles[i]; var c = (t.A + t.B + t.C) / 3;
            float d = Vector2.DistanceSquared(new(c.X, c.Y), at);
            if (!t.Deleted && d < bd) { bd = d; best = i; }
        }
        if (best < 0) throw new InvalidOperationException("a door triangle needs a navmesh with triangles");
        DoorTriangles[best] = door;
        return this;
    }

    readonly List<(Vector3 P, Vector3 Q, FormKey Navmesh, int Triangle, int Type)> _links = new();

    /// <summary>A link over the outer edge p to q to a triangle of another navmesh, stored by this one alone. <paramref name="type"/>: 0 a portal, 1 a ledge up, 2 a ledge down.</summary>
    public NavShape LinkTo(Vector3 p, Vector3 q, FormKey navmesh, int triangle, int type = 0) { _links.Add((p, q, navmesh, triangle, type)); return this; }

    /// <summary>The triangle that holds the edge p to q, in this shape's own numbering.</summary>
    public int TriangleAt(Vector3 p, Vector3 q) => Triangles.FindIndex(t => new[] { (t.A, t.B), (t.B, t.C), (t.C, t.A) }.Any(e => Key(e.Item1, e.Item2) == Key(p, q)));

    internal List<((int, int) Pair, (Vector3, Vector3) Edge)> SharedEdges()
    {
        var byEdge = new Dictionary<(Vector3, Vector3), int>();
        var res = new List<((int, int), (Vector3, Vector3))>();
        for (int i = 0; i < Triangles.Count; i++)
        {
            var t = Triangles[i];
            foreach (var (p, q) in new[] { (t.A, t.B), (t.B, t.C), (t.C, t.A) })
            {
                var key = Key(p, q);
                if (byEdge.TryGetValue(key, out int j)) res.Add(((j, i), (p, q))); else byEdge[key] = i;
            }
        }
        return res;
    }

    static Vector3 Snap(Vector3 v) => new(MathF.Round(v.X, 2), MathF.Round(v.Y, 2), MathF.Round(v.Z, 2));
    static (Vector3, Vector3) Key(Vector3 p, Vector3 q)
    {
        p = Snap(p); q = Snap(q);
        return (p.X, p.Y, p.Z).CompareTo((q.X, q.Y, q.Z)) <= 0 ? (p, q) : (q, p);
    }

    internal NavigationMeshData Data(FormKey cell, SkyrimRelease rel)
    {
        var verts = new List<Vector3>(); var index = new Dictionary<Vector3, short>();
        short V(Vector3 v) { v = Snap(v); if (!index.TryGetValue(v, out var k)) { k = (short)verts.Count; index[v] = k; verts.Add(v); } return k; }
        var tris = Triangles.Select(t => (V(t.A), V(t.B), V(t.C), t.Deleted)).ToList();
        var d = new NavigationMeshData { NavmeshVersion = 12, CrcHash = 0xA5E9A03C, Parent = new CellNavmeshParent { Parent = new FormLink<ICellGetter>(cell) } };
        if (verts.Count == 0) throw new InvalidOperationException("a navmesh needs at least one triangle");
        d.Min = new P3Float(verts.Min(v => v.X), verts.Min(v => v.Y), verts.Min(v => v.Z));
        d.Max = new P3Float(verts.Max(v => v.X), verts.Max(v => v.Y), verts.Max(v => v.Z));
        foreach (var v in verts) d.Vertices.Add(new P3Float(v.X, v.Y, v.Z));
        // edge slot of a triangle (0: 0-1, 1: 1-2, 2: 2-0) -> neighbour, from the shared edges
        var link = new Dictionary<(int Tri, int Slot), short>();
        foreach (var ((i, j), (p, q)) in SharedEdges())
        {
            if (Unlinked.Contains((Math.Min(i, j), Math.Max(i, j)))) continue;
            if (!OneWay.Contains((j, i))) link[(i, Slot(tris[i], p, q))] = (short)j;
            if (!OneWay.Contains((i, j))) link[(j, Slot(tris[j], p, q))] = (short)i;
        }
        for (int i = 0; i < tris.Count; i++)
        {
            var (a, b, c, del) = tris[i];
            var t = new NavmeshTriangle
            {
                Vertices = new P3Int16(a, b, c),
                EdgeLink_0_1 = link.GetValueOrDefault((i, 0), (short)-1),
                EdgeLink_1_2 = link.GetValueOrDefault((i, 1), (short)-1),
                EdgeLink_2_0 = link.GetValueOrDefault((i, 2), (short)-1),
            };
            if (del) t.Flags |= NavmeshTriangle.Flag.Deleted;
            d.Triangles.Add(t);
        }
        foreach (var (p, q, navmesh, target, type) in _links)
        {
            int at = TriangleAt(p, q), slot = Slot(tris[at], p, q);
            short entry = (short)d.EdgeLinks.Count;
            d.EdgeLinks.Add(new EdgeLink { Mesh = new FormLink<INavigationMeshGetter>(navmesh), TriangleIndex = (short)target, Unknown = type });
            var t = d.Triangles[at];
            if (slot == 0) t.EdgeLink_0_1 = entry; else if (slot == 1) t.EdgeLink_1_2 = entry; else t.EdgeLink_2_0 = entry;
            t.Flags |= (NavmeshTriangle.Flag)(1 << slot);
        }
        foreach (var (tri, door) in DoorTriangles.OrderBy(p => p.Key))
            d.DoorTriangles.Add(new DoorTriangle { Door = new FormLink<IPlacedObjectGetter>(door), TriangleBeforeDoor = (short)tri });
        return d;

        int Slot((short A, short B, short C, bool) t, Vector3 p, Vector3 q)
        {
            short ip = index[Snap(p)], iq = index[Snap(q)];
            bool Has(short x, short y) => x == ip && y == iq || x == iq && y == ip;
            return Has(t.A, t.B) ? 0 : Has(t.B, t.C) ? 1 : 2;
        }
    }
}

/// <summary>An interior room of the fixture: a cell the master defines, which any plugin can override or add to.</summary>
public sealed record FixtureRoom(FormKey Cell, FormKey Navmesh, string EditorId);

/// <summary>A placed reference the fixture made: its key, base, room and placement (so a later plugin can move it).</summary>
public sealed record FixtureRef(FormKey Key, FormKey Base, FixtureRoom? Room, Vector3 Position, float Yaw, bool IsActor = false);

/// <summary>One plugin of the fixture and the records it adds or overrides.</summary>
public sealed partial class FixturePlugin
{
    public readonly SkyrimMod Mod;
    public readonly IReadOnlyList<FixturePlugin> Masters;
    readonly AccessFixture _f;
    readonly Dictionary<FormKey, SkCell> _cells = new();
    uint _next = 0x4000;

    internal FixturePlugin(AccessFixture f, ModKey key, IReadOnlyList<FixturePlugin> masters) { _f = f; Mod = new SkyrimMod(key, AccessFixture.Rel); Masters = masters; }

    public ModKey Key => Mod.ModKey;
    public string FileName => Mod.ModKey.FileName.String;
    public FormKey NewKey() => new(Mod.ModKey, _next++);
    public override string ToString() => FileName;

    /// <summary>This plugin's record of the room (created on first use, with the master's editor id).</summary>
    public SkCell Cell(FixtureRoom room) => _cells.TryGetValue(room.Cell, out var c) ? c
        : _cells[room.Cell] = new SkCell(room.Cell, AccessFixture.Rel) { EditorID = room.EditorId, Flags = SkCell.Flag.IsInteriorCell };

    /// <summary>The room's navmesh as this plugin states it (the room's own navmesh FormKey: an override unless this is the
    /// master; pass <paramref name="key"/> for a second record in the room).</summary>
    public FormKey Navmesh(FixtureRoom room, NavShape shape, FormKey? key = null)
    {
        var k = key ?? room.Navmesh;
        Cell(room).NavigationMeshes.Add(new NavigationMesh(k, AccessFixture.Rel) { Data = shape.Data(room.Cell, AccessFixture.Rel) });
        return k;
    }

    /// <summary>Delete the room's navmesh record outright.</summary>
    public void DeleteNavmesh(FixtureRoom room, FormKey? key = null) =>
        Cell(room).NavigationMeshes.Add(new NavigationMesh(key ?? room.Navmesh, AccessFixture.Rel) { IsDeleted = true });

    /// <summary>Place a reference of <paramref name="baseKey"/>.</summary>
    public FixtureRef Place(FixtureRoom room, FormKey baseKey, Vector3 at, float yaw = 0, float scale = 1, bool persistent = false)
    {
        var r = Ref(NewKey(), baseKey, at, yaw, scale);
        (persistent ? Cell(room).Persistent : Cell(room).Temporary).Add(r);
        return new FixtureRef(r.FormKey, baseKey, room, at, yaw);
    }

    /// <summary>A solid box standing on <paramref name="bottomCentre"/>, <paramref name="size"/> across, on a collision layer
    /// (a static whose synthetic model is that one box).</summary>
    public FixtureRef Solid(FixtureRoom room, Vector3 bottomCentre, Vector3 size, float yaw = 0, string layer = AccessFixture.Static) =>
        Place(room, _f.BoxStatic(size, layer), bottomCentre, yaw);

    /// <summary>A floor slab whose top is at <paramref name="topZ"/>, covering the rectangle.</summary>
    public FixtureRef Floor(FixtureRoom room, float minX, float minY, float maxX, float maxY, float topZ = 0, float thickness = 16) =>
        Solid(room, new Vector3((minX + maxX) / 2, (minY + maxY) / 2, topZ - thickness), new Vector3(maxX - minX, maxY - minY, thickness));

    /// <summary>A wall from <paramref name="from"/> to <paramref name="to"/> (on the floor plane), standing on
    /// <paramref name="z"/>, <paramref name="height"/> high and <paramref name="thickness"/> thick.</summary>
    public FixtureRef Wall(FixtureRoom room, Vector2 from, Vector2 to, float z = 0, float height = 256, float thickness = 16, string layer = AccessFixture.Static)
    {
        var mid = (from + to) / 2; var d = to - from;
        return Solid(room, new Vector3(mid, z), new Vector3(d.Length(), thickness, height), YawAlong(d), layer);
    }

    /// <summary>The record yaw that turns a model's +x axis onto <paramref name="direction"/> in the world: the rotation is
    /// stated as a matrix and turned into the record's angles by the engine's own inverse (SpatialOverlap.RefrAngles), so
    /// the fixture never restates the sign or order of the REFR rotation.</summary>
    public static float YawAlong(Vector2 direction) =>
        SkyWright.Engine.SpatialOverlap.RefrAngles(Matrix4x4.CreateRotationZ(MathF.Atan2(direction.Y, direction.X))).Z;

    /// <summary>A box marker: a primitive box (XPRM) on a base whose solidity the marker table settles, with an XTRI layer index
    /// (null: none stated), turned by the record angles <paramref name="rotation"/> about its centre.</summary>
    public FixtureRef Marker(FixtureRoom room, FormKey markerBase, Vector3 centre, Vector3 size, uint? layerIndex = null, Vector3 rotation = default, float scale = 1, bool sphere = false)
    {
        var r = Ref(NewKey(), markerBase, centre, rotation.Z, scale);
        r.Placement!.Rotation = new P3Float(rotation.X, rotation.Y, rotation.Z);
        r.Primitive = new PlacedPrimitive { Type = sphere ? PlacedPrimitive.TypeEnum.Sphere : PlacedPrimitive.TypeEnum.Box, Bounds = new P3Float(size.X, size.Y, size.Z) };
        r.CollisionLayer = layerIndex;
        Cell(room).Temporary.Add(r);
        return new FixtureRef(r.FormKey, markerBase, room, centre, rotation.Z);
    }

    /// <summary>A pair of load doors: one in <paramref name="room"/>, one in <paramref name="other"/>, each arriving at the
    /// other's marker (<paramref name="arrivalHere"/> is where a player coming the other way arrives in this room).</summary>
    public (FixtureRef Here, FixtureRef There) LoadDoors(FixtureRoom room, Vector3 at, float yaw, Vector3 arrivalHere,
                                                         FixtureRoom other, Vector3 otherAt, float otherYaw, Vector3 arrivalThere)
    {
        var here = Ref(NewKey(), _f.DoorBase, at, yaw, 1); var there = Ref(NewKey(), _f.DoorBase, otherAt, otherYaw, 1);
        here.TeleportDestination = Teleport(there.FormKey, arrivalThere, otherYaw);
        there.TeleportDestination = Teleport(here.FormKey, arrivalHere, yaw);
        Cell(room).Persistent.Add(here); Cell(other).Persistent.Add(there);
        return (new FixtureRef(here.FormKey, _f.DoorBase, room, at, yaw), new FixtureRef(there.FormKey, _f.DoorBase, other, otherAt, otherYaw));
    }

    /// <summary>A load door in <paramref name="room"/> to a door in an exterior cell of the fixture's worldspace (the outdoor
    /// root of plan 2.6 step 5).</summary>
    public (FixtureRef Inside, FixtureRef Outside) LoadDoorOutside(FixtureRoom room, Vector3 at, float yaw, Vector3 arrivalInside,
                                                                   Vector3 outsideAt, float outsideYaw, Vector3 arrivalOutside)
    {
        var inside = Ref(NewKey(), _f.DoorBase, at, yaw, 1); var outside = Ref(NewKey(), _f.DoorBase, outsideAt, outsideYaw, 1);
        inside.TeleportDestination = Teleport(outside.FormKey, arrivalOutside, outsideYaw);
        outside.TeleportDestination = Teleport(inside.FormKey, arrivalInside, yaw);
        Cell(room).Persistent.Add(inside); Exterior().Persistent.Add(outside);
        return (new FixtureRef(inside.FormKey, _f.DoorBase, room, at, yaw), new FixtureRef(outside.FormKey, _f.DoorBase, null, outsideAt, outsideYaw));
    }

    /// <summary>One of this plugin's own load doors made to lead to <paramref name="far"/> (null: nowhere, so the door that leads to it
    /// is a way in one direction alone).</summary>
    public void LeadTo(FixtureRef door, FormKey? far)
    {
        var o = (door.Room is { } room ? Cell(room) : Exterior()).Persistent.OfType<PlacedObject>().Single(x => x.FormKey == door.Key);
        o.TeleportDestination = far is { } key ? Teleport(key, Vector3.Zero, 0) : null;
    }

    /// <summary>A load door in <paramref name="room"/> whose record names a door no plugin places: where it leads is not known.</summary>
    public FixtureRef LoadDoorNowhere(FixtureRoom room, Vector3 at, float yaw)
    {
        var here = Ref(NewKey(), _f.DoorBase, at, yaw, 1);
        here.TeleportDestination = Teleport(NewKey(), at, yaw);
        Cell(room).Persistent.Add(here);
        return new FixtureRef(here.FormKey, _f.DoorBase, room, at, yaw);
    }

    /// <summary>Something placed in the fixture's one exterior cell (walls of a compound, the ground outside a door).</summary>
    public FixtureRef PlaceOutside(FormKey baseKey, Vector3 at, float yaw = 0)
    {
        var r = Ref(NewKey(), baseKey, at, yaw, 1);
        Exterior().Temporary.Add(r);
        return new FixtureRef(r.FormKey, baseKey, null, at, yaw);
    }

    public FixtureRef SolidOutside(Vector3 bottomCentre, Vector3 size, float yaw = 0, string layer = AccessFixture.Static) =>
        PlaceOutside(_f.BoxStatic(size, layer), bottomCentre, yaw);

    SkCell? _exterior;
    internal SkCell? ExteriorCell => _exterior;
    internal SkCell Exterior() => _exterior ??= new SkCell(_f.ExteriorCellKey, AccessFixture.Rel) { EditorID = "AxOutside", Grid = new CellGrid { Point = new P2Int(0, 0) } };

    /// <summary>A placed actor of <paramref name="npc"/> (from <see cref="AccessFixture.Npc"/>), at placed scale <paramref name="scale"/>.</summary>
    public FixtureRef Actor(FixtureRoom room, FormKey npc, Vector3 at, float yaw = 0, float scale = 1, bool switchedOff = false, bool startsDead = false)
    {
        var r = new PlacedNpc(NewKey(), AccessFixture.Rel) { Placement = new Placement { Position = P(at), Rotation = new P3Float(0, 0, yaw) } };
        if (scale != 1) r.Scale = scale;
        if (switchedOff) r.SkyrimMajorRecordFlags |= SkyrimMajorRecord.SkyrimMajorRecordFlag.InitiallyDisabled;
        if (startsDead) r.MajorRecordFlagsRaw |= 0x200;
        r.Base.SetTo(npc);
        Cell(room).Persistent.Add(r);
        return new FixtureRef(r.FormKey, npc, room, at, yaw, IsActor: true);
    }

    /// <summary>Override a placed actor of a room with another place to stand (an override in this plugin).</summary>
    public void MoveActor(FixtureRef actor, Vector3 to)
    {
        var o = new PlacedNpc(actor.Key, AccessFixture.Rel) { Placement = new Placement { Position = P(to), Rotation = new P3Float(0, 0, actor.Yaw) } };
        o.Base.SetTo(actor.Base);
        Cell(actor.Room!).Persistent.Add(o);
    }

    /// <summary>Override a load door so that who goes through it arrives elsewhere at the other one (an override in this plugin).</summary>
    public void MoveArrival(FixtureRef door, FixtureRef other, Vector3 arrival)
    {
        var o = Ref(door.Key, door.Base, door.Position, door.Yaw, 1);
        o.TeleportDestination = Teleport(other.Key, arrival, other.Yaw);
        Cell(door.Room!).Persistent.Add(o);
    }

    /// <summary>Override a placed actor with another placed scale (an override in this plugin).</summary>
    public void Rescale(FixtureRef actor, float scale, bool startsDead = false)
    {
        if (!actor.IsActor || actor.Room is null) throw new InvalidOperationException("the fixture rescales placed actors in rooms only");
        var o = new PlacedNpc(actor.Key, AccessFixture.Rel) { Placement = new Placement { Position = P(actor.Position), Rotation = new P3Float(0, 0, actor.Yaw) }, Scale = scale };
        if (startsDead) o.MajorRecordFlagsRaw |= 0x200;
        o.Base.SetTo(actor.Base);
        Cell(actor.Room).Persistent.Add(o);
    }

    /// <summary>Override a placed object (made by any plugin) with a new position or yaw, in <paramref name="into"/> where that is another room.</summary>
    public FixtureRef Move(FixtureRef r, Vector3 to, float? yaw = null, FixtureRoom? into = null)
    {
        if (r.IsActor || r.Room is null) throw new InvalidOperationException("the fixture moves placed objects in rooms only");
        var o = Ref(r.Key, r.Base, to, yaw ?? r.Yaw, 1);
        Cell(into ?? r.Room).Temporary.Add(o);
        return r with { Room = into ?? r.Room, Position = to, Yaw = yaw ?? r.Yaw };
    }

    /// <summary>Override a load door in a room so that it brings whoever goes through it to <paramref name="arrival"/> beyond it.</summary>
    public void Redirect(FixtureRef door, FixtureRef far, Vector3 arrival)
    {
        var o = Ref(door.Key, door.Base, door.Position, door.Yaw, 1);
        o.TeleportDestination = Teleport(far.Key, arrival, far.Yaw);
        Cell(door.Room!).Persistent.Add(o);
    }

    /// <summary>Override a placed actor (made by any plugin) so that it stands in the fixture's exterior cell at
    /// <paramref name="to"/>.</summary>
    public FixtureRef MoveActorOutside(FixtureRef r, Vector3 to)
    {
        if (!r.IsActor) throw new InvalidOperationException("the fixture moves placed actors outdoors only");
        var o = new PlacedNpc(r.Key, AccessFixture.Rel) { Placement = new Placement { Position = P(to), Rotation = new P3Float(0, 0, r.Yaw) } };
        o.Base.SetTo(r.Base);
        Exterior().Persistent.Add(o);
        return r with { Room = null, Position = to };
    }

    /// <summary>Override a placed object with a different base (the same placement).</summary>
    public FixtureRef Rebase(FixtureRef r, FormKey newBase)
    {
        if (r.IsActor || r.Room is null) throw new InvalidOperationException("the fixture rebases placed objects in rooms only");
        Cell(r.Room).Temporary.Add(Ref(r.Key, newBase, r.Position, r.Yaw, 1));
        return r with { Base = newBase };
    }

    /// <summary>Delete a placed object (an override flagged deleted).</summary>
    public void Remove(FixtureRef r)
    {
        if (r.IsActor || r.Room is null) throw new InvalidOperationException("the fixture removes placed objects in rooms only");
        Cell(r.Room).Temporary.Add(new PlacedObject(r.Key, AccessFixture.Rel) { IsDeleted = true });
    }

    /// <summary>Override a placed object as initially disabled, or give it an enable parent (an override in this plugin).</summary>
    /// <param name="door">for a load door, its far door, the arrival there and the far door's yaw, which the override keeps.</param>
    public void Disable(FixtureRef r, FixtureRef? enableParent = null, bool opposite = false, (FixtureRef Far, Vector3 Arrival, float Yaw)? door = null)
    {
        if (r.IsActor) throw new InvalidOperationException("the fixture disables placed objects only");
        var o = Ref(r.Key, r.Base, r.Position, r.Yaw, 1);
        if (door is { } d) o.TeleportDestination = Teleport(d.Far.Key, d.Arrival, d.Yaw);
        if (enableParent is null) o.SkyrimMajorRecordFlags |= SkyrimMajorRecord.SkyrimMajorRecordFlag.InitiallyDisabled;
        else
        {
            o.EnableParent = new EnableParent { Flags = opposite ? EnableParent.Flag.SetEnableStateToOppositeOfParent : 0 };
            o.EnableParent.Reference.SetTo(enableParent.Key);
        }
        // an object outdoors (a door from outdoors) is overridden in the exterior cell it stands in
        if (r.Room is null) Exterior().Persistent.Add(o);
        else Cell(r.Room).Temporary.Add(o);
    }

    internal void File()
    {
        foreach (var c in _cells.Values)
        {
            uint id = c.FormKey.ID; int blockN = (int)(id % 10), subN = (int)((id / 10) % 10);
            var block = Mod.Cells.Records.FirstOrDefault(b => b.BlockNumber == blockN);
            if (block is null) { block = new CellBlock { BlockNumber = blockN, GroupType = GroupTypeEnum.InteriorCellBlock }; Mod.Cells.Records.Add(block); }
            var sub = block.SubBlocks.FirstOrDefault(s => s.BlockNumber == subN);
            if (sub is null) { sub = new CellSubBlock { BlockNumber = subN, GroupType = GroupTypeEnum.InteriorCellSubBlock }; block.SubBlocks.Add(sub); }
            sub.Cells.Add(c);
        }
        if (_exterior is not null)
        {
            var ws = new Worldspace(_f.WorldKey, AccessFixture.Rel) { EditorID = "AxWorld" };
            var blk = new WorldspaceBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellBlock };
            var sbk = new WorldspaceSubBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = GroupTypeEnum.ExteriorCellSubBlock };
            sbk.Items.Add(_exterior); blk.Items.Add(sbk); ws.SubCells.Add(blk); Mod.Worldspaces.Add(ws);
        }
    }

    static P3Float P(Vector3 v) => new(v.X, v.Y, v.Z);

    static PlacedObject Ref(FormKey key, FormKey baseKey, Vector3 at, float yaw, float scale)
    {
        var r = new PlacedObject(key, AccessFixture.Rel) { Placement = new Placement { Position = P(at), Rotation = new P3Float(0, 0, yaw) } };
        r.Base.SetTo(baseKey);
        if (scale != 1) r.Scale = scale;
        return r;
    }

    static TeleportDestination Teleport(FormKey door, Vector3 arrival, float yaw)
    {
        var td = new TeleportDestination { Position = P(arrival), Rotation = new P3Float(0, 0, yaw) };
        td.Door.SetTo(door);
        return td;
    }
}

/// <summary>The written order: every plugin's path, and the paths of any sub-order in load order. Deletes its folder.</summary>
public sealed class FixtureOrder : IDisposable
{
    public string Folder { get; }
    public IReadOnlyDictionary<ModKey, string> Paths { get; private set; }
    internal FixtureOrder(string folder, IReadOnlyDictionary<ModKey, string> paths) { Folder = folder; Paths = paths; }

    /// <summary>The paths of <paramref name="plugins"/>, in the order given (a load order).</summary>
    public IReadOnlyList<string> Of(params FixturePlugin[] plugins) => plugins.Select(p => Paths[p.Key]).ToList();

    /// <summary>The same plugin edited after the order was written: a file of the same name beside the first, which the order names from here on.</summary>
    public void Rewrite(FixturePlugin plugin)
    {
        string path = Path.Combine(Directory.CreateDirectory(Path.Combine(Folder, "edited")).FullName, plugin.FileName);
        plugin.Mod.BeginWrite.ToPath(path).WithLoadOrder(plugin.Masters.Select(m => (ISkyrimModGetter)m.Mod).ToArray()).WithExtraIncludedMasters(plugin.Masters.Select(m => m.Key).ToArray()).Write();
        Paths = new Dictionary<ModKey, string>(Paths) { [plugin.Key] = path };
    }

    public void Dispose() { try { Directory.Delete(Folder, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
}

/// <summary>A synthetic order for the access checks. The master (<see cref="Master"/>, "&lt;prefix&gt;Master.esm") holds the
/// bases, the rooms and their first navmesh; other plugins are made with <see cref="Plugin"/>.</summary>
public sealed partial class AccessFixture
{
    public const SkyrimRelease Rel = SkyrimRelease.SkyrimSE;
    public const string Static = "SKYL_STATIC", Clutter = "SKYL_CLUTTER", NonCollidable = "SKYL_NONCOLLIDABLE";

    public readonly FixturePlugin Master;
    readonly List<FixturePlugin> _plugins = new();
    readonly Dictionary<string, FixtureMesh> _meshes = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<(Vector3, string), FormKey> _boxStatics = new();
    readonly string _prefix;
    bool _written;
    uint _base = 0x1000, _cell = 0x2000, _nav = 0x3000, _pack = 0x5000;

    public readonly FormKey DoorBase, InteriorDoorBase, CollisionMarker, ChestBase, ItemBase, WorldKey, ExteriorCellKey;

    /// <summary>Every model path a record names, with its synthetic facts. A path absent here cannot be read.</summary>
    public IReadOnlyDictionary<string, FixtureMesh> Meshes => _meshes;

    /// <summary><paramref name="masterName"/>: the master's file name without extension (default "&lt;prefix&gt;Master"); name
    /// it "Skyrim" for a base-game target (BaseGamePlugins.IsBaseGame goes by name).</summary>
    public AccessFixture(string prefix = "Ax", string? masterName = null)
    {
        _prefix = prefix;
        Master = new FixturePlugin(this, new ModKey(masterName ?? prefix + "Master", ModType.Master), []);
        _plugins.Add(Master);
        MeshContacts();
        WorldKey = BaseKey(); ExteriorCellKey = BaseKey();
        DoorBase = AddBase(new Door(BaseKey(), Rel) { EditorID = prefix + "LoadDoor", Model = new Model { File = Mesh("door", new FixtureMesh([new FixtureBox(new(-64, -8, 0), new(64, 8, 192), Static)], [])) } });
        InteriorDoorBase = AddBase(new Door(BaseKey(), Rel) { EditorID = prefix + "Door", Model = new Model { File = Mesh("innerdoor", new FixtureMesh([new FixtureBox(new(-48, -4, 0), new(48, 4, 160), Static)], [])) } });
        // CollisionMarker keeps the game's own FormKey (000021) when the master is Skyrim.esm, so the marker table's rows for it apply
        CollisionMarker = AddBase(new Static(Master.Key.Name == "Skyrim" ? new FormKey(Master.Key, 0x21) : BaseKey(), Rel) { EditorID = prefix + "CollisionMarker" });
        ChestBase = AddBase(new Mutagen.Bethesda.Skyrim.Container(BaseKey(), Rel) { EditorID = prefix + "Chest", Model = new Model { File = Mesh("chest", new FixtureMesh([new FixtureBox(new(-40, -24, 0), new(40, 24, 48), Static)], [])) } });
        ItemBase = AddBase(new MiscItem(BaseKey(), Rel) { EditorID = prefix + "Bowl", Model = new Model { File = Mesh("bowl", new FixtureMesh([new FixtureBox(new(-8, -8, 0), new(8, 8, 6), Clutter)], [])) } });
    }

    // The ordinary fixture gives its mesh layers reciprocal contact with the NPC controller.
    // Cases testing missing or conflicting records replace these. Keep the fixture's other keys stable.
    void MeshContacts()
    {
        CollisionLayer Add(uint index)
        {
            string name = _prefix + "Layer" + index;
            var record = new CollisionLayer(new FormKey(Master.Key, 0xF20 + index), Rel)
                { Index = index, EditorID = name, Name = name, CollidesWith = new() };
            Master.Mod.CollisionLayers.Add(record);
            return record;
        }
        var walker = Add(30);
        foreach (uint index in new uint[] { 1, 2, 4, 5 })
        {
            var layer = Add(index);
            layer.CollidesWith!.Add(new FormLink<ICollisionLayerGetter>(walker.FormKey));
            walker.CollidesWith!.Add(new FormLink<ICollisionLayerGetter>(layer.FormKey));
        }
    }

    FormKey BaseKey() => new(Master.Key, _base++);
    readonly Dictionary<FormKey, string> _edids = new();

    /// <summary>A base record's editor id, as the fixture made it.</summary>
    public string EditorId(FormKey baseKey) => _edids[baseKey];

    /// <summary>How the access sentences name a placed object: "&lt;base editor id&gt; (&lt;reference&gt;)".</summary>
    public string Name(FixtureRef r) => $"{EditorId(r.Base)} ({r.Key})";

    FormKey AddBase<T>(T record) where T : SkyrimMajorRecord
    {
        _edids[record.FormKey] = record.EditorID ?? record.FormKey.ToString();
        switch (record)
        {
            case Door d: Master.Mod.Doors.Add(d); break;
            case Static s: Master.Mod.Statics.Add(s); break;
            case Mutagen.Bethesda.Skyrim.Container c: Master.Mod.Containers.Add(c); break;
            case MiscItem m: Master.Mod.MiscItems.Add(m); break;
            case Furniture f: Master.Mod.Furniture.Add(f); break;
            default: throw new ArgumentException($"the fixture does not file {record.GetType().Name} bases");
        }
        return record.FormKey;
    }

    /// <summary>The synthetic model a record names, or null when it cannot be read. Accepts the path as a record states it or
    /// as Mutagen reads it back ("Meshes\" prefixed), in either slash and any case.</summary>
    public FixtureMesh? Lookup(string modelPath)
    {
        var p = modelPath.Replace('/', '\\');
        if (p.StartsWith("meshes\\", StringComparison.OrdinalIgnoreCase)) p = p["meshes\\".Length..];
        return _meshes.GetValueOrDefault(p);
    }

    /// <summary>Enter a synthetic model; returns its path ("ax\&lt;name&gt;.nif").</summary>
    public string Mesh(string name, FixtureMesh mesh)
    {
        string path = $"{_prefix.ToLowerInvariant()}\\{name}.nif";
        _meshes[path] = mesh;
        return path;
    }

    /// <summary>Replace a model as a mesh replacer with no plugin would: the same path, other facts, another provider.</summary>
    public void ReplaceMesh(string path, FixtureMesh mesh)
    {
        if (!_meshes.ContainsKey(path)) throw new ArgumentException($"no model {path} to replace");
        _meshes[path] = mesh;
    }

    /// <summary>Forget a model, so it cannot be read (an unread shape).</summary>
    public void Unreadable(string path) => _meshes.Remove(path);

    /// <summary>A new plugin with these masters ("&lt;prefix&gt;&lt;name&gt;.esp"; ".esm" when <paramref name="master"/>).</summary>
    public FixturePlugin Plugin(string name, params FixturePlugin[] masters) => Plugin(name, false, masters);

    public FixturePlugin Plugin(string name, bool master, params FixturePlugin[] masters)
    {
        if (masters.Length == 0) masters = [Master];
        foreach (var m in masters) if (!_plugins.Contains(m)) throw new ArgumentException($"{m} is not a plugin of this fixture");
        var p = new FixturePlugin(this, new ModKey(_prefix + name, master ? ModType.Master : ModType.Plugin), masters);
        _plugins.Add(p);
        return p;
    }

    /// <summary>A new room in the master.</summary>
    public FixtureRoom Room(string name)
    {
        var room = new FixtureRoom(new FormKey(Master.Key, _cell++), new FormKey(Master.Key, _nav++), _prefix + name);
        Master.Cell(room);
        return room;
    }

    /// <summary>A static base whose model is one box of <paramref name="size"/> on <paramref name="layer"/>, standing on its
    /// origin (shared by every solid of that size and layer).</summary>
    public FormKey BoxStatic(Vector3 size, string layer = Static)
    {
        if (_boxStatics.TryGetValue((size, layer), out var k)) return k;
        string name = $"box_{size.X:0.##}x{size.Y:0.##}x{size.Z:0.##}_{layer.ToLowerInvariant()}";
        var path = Mesh(name, new FixtureMesh([new FixtureBox(new(-size.X / 2, -size.Y / 2, 0), new(size.X / 2, size.Y / 2, size.Z), layer)], []));
        return _boxStatics[(size, layer)] = AddBase(new Static(BaseKey(), Rel) { EditorID = $"{_prefix}Box{_boxStatics.Count}", Model = new Model { File = path } });
    }

    /// <summary>A static whose model is not in <see cref="Meshes"/> (its shape cannot be read); with
    /// <paramref name="bounds"/> its record states object bounds (min, max); without them its record states a size of zero, as the library writes it.</summary>
    public FormKey UnreadStatic(string name, (Vector3 Min, Vector3 Max)? bounds)
    {
        var s = new Static(BaseKey(), Rel) { EditorID = _prefix + name, Model = new Model { File = $"{_prefix.ToLowerInvariant()}\\unread_{name.ToLowerInvariant()}.nif" } };
        if (bounds is { } b)
            s.ObjectBounds = BoundsOf(b);
        return AddBase(s);
    }

    /// <summary>A door that leads nowhere, whose model the table holds as given, with <paramref name="script"/> on its base record.</summary>
    public FormKey DoorWith(string name, FixtureMesh mesh, string? script = null)
    {
        var d = new Door(BaseKey(), Rel) { EditorID = _prefix + name, Model = new Model { File = Mesh(name.ToLowerInvariant(), mesh) } };
        if (script is not null) { d.VirtualMachineAdapter = new VirtualMachineAdapter(); d.VirtualMachineAdapter.Scripts.Add(new ScriptEntry { Name = script }); }
        return AddBase(d);
    }
    /// <summary>A static whose record names no model, as the bases of invisible boxes are.</summary>
    public FormKey BareStatic(string name) => AddBase(new Static(BaseKey(), Rel) { EditorID = _prefix + name });

    /// <summary>A static whose model the table holds as given (a bridge, a ledge, a shutter of any shape).</summary>
    public FormKey StaticOf(string name, FixtureMesh mesh, (Vector3 Min, Vector3 Max)? bounds = null)
    {
        var s = new Static(BaseKey(), Rel) { EditorID = _prefix + name, Model = new Model { File = Mesh(name.ToLowerInvariant(), mesh) } };
        if (bounds is { } b) s.ObjectBounds = BoundsOf(b);
        return AddBase(s);
    }

    static ObjectBounds BoundsOf((Vector3 Min, Vector3 Max) b) =>
        new() { First = new P3Int16((short)b.Min.X, (short)b.Min.Y, (short)b.Min.Z), Second = new P3Int16((short)b.Max.X, (short)b.Max.Y, (short)b.Max.Z) };

    /// <summary>A seat: a furniture base whose model has a 48 x 48 x 40 u body (on <paramref name="layer"/>) and the given
    /// entries; by default one front entry at the seat point with heading 0, in the form of NobleChair02.nif's marker
    /// (entry &lt;0.52, -1.56, 34.0&gt;, heading 0, Sit, front).</summary>
    public FormKey Chair(string name = "Chair", IReadOnlyList<FixtureEntry>? entries = null, string layer = Static)
    {
        entries ??= [new FixtureEntry(new Vector3(0, -2, 34), 0, "Sit", "Front")];
        var path = Mesh(name.ToLowerInvariant(), new FixtureMesh([new FixtureBox(new(-24, -24, 0), new(24, 24, 40), layer)], entries));
        return AddBase(new Furniture(BaseKey(), Rel) { EditorID = _prefix + name, Model = new Model { File = path } });
    }

    /// <summary>A plugin's override of a furniture base with a different model (its entry sides changed, plan 2.1's base
    /// record override).</summary>
    public void OverrideChair(FixturePlugin plugin, FormKey chairBase, string newName, IReadOnlyList<FixtureEntry> entries, string layer = Static)
    {
        var path = Mesh(newName.ToLowerInvariant(), new FixtureMesh([new FixtureBox(new(-24, -24, 0), new(24, 24, 40), layer)], entries));
        plugin.Mod.Furniture.Add(new Furniture(chairBase, Rel) { EditorID = _prefix + newName, Model = new Model { File = path } });
    }

    FormKey? _adultRace;
    /// <summary>The race this fixture's NPCs have unless a test says otherwise: an adult's, as tall as the game's own standard race, with the
    /// keyword that makes its actors NPCs. Written into the master with the first NPC, under keys of their own.</summary>
    public FormKey AdultRace()
    {
        if (_adultRace is { } known) return known;
        var human = new Keyword(new FormKey(Master.Key, 0xF00), Rel) { EditorID = "ActorTypeNPC" };
        var race = new Race(new FormKey(Master.Key, 0xF01), Rel)
        { EditorID = _prefix + "AdultRace", Height = new Mutagen.Bethesda.Plugins.Records.GenderedItem<float>(1.03f, 1.03f), Keywords = [new FormLink<IKeywordGetter>(human.FormKey)] };
        Master.Mod.Keywords.Add(human); Master.Mod.Races.Add(race);
        return (_adultRace = race.FormKey).Value;
    }

    /// <summary>An NPC base with packages, each naming a placed target (a package record with one target datum, as the
    /// game's use-furniture packages carry). Its race is <see cref="AdultRace"/>, written into the master, so every reader finds it in the
    /// records; a test of another body changes the record. Returns the NPC base and the package keys in priority order.</summary>
    public (FormKey Npc, IReadOnlyList<FormKey> Packages) Npc(string name, params FixtureRef[] targets)
    {
        var npc = new Mutagen.Bethesda.Skyrim.Npc(BaseKey(), Rel) { EditorID = _prefix + name, Height = 1 };
        npc.Race.SetTo(AdultRace());
        var packs = new List<FormKey>();
        for (int i = 0; i < targets.Length; i++)
        {
            var pk = new Package(new FormKey(Master.Key, _pack++), Rel) { EditorID = $"{_prefix}{name}Use{i}", ScheduleHour = -1 };
            var ts = new PackageTargetSpecificReference(); ts.Reference.SetTo(targets[i].Key);
            pk.Data[0] = new PackageDataTarget { Name = "Target", Target = ts };
            Master.Mod.Packages.Add(pk);
            npc.Packages.Add(new FormLink<IPackageGetter>(pk.FormKey));
            packs.Add(pk.FormKey);
        }
        Master.Mod.Npcs.Add(npc);
        _edids[npc.FormKey] = npc.EditorID!;
        return (npc.FormKey, packs);
    }

    /// <summary>Write every plugin into a new temp folder, masters first.</summary>
    public FixtureOrder Write()
    {
        if (_written) throw new InvalidOperationException("an access fixture is written once; build a new one for another order");
        _written = true;
        string dir = Path.Combine(Path.GetTempPath(), "access-fixture-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var written = new Dictionary<ModKey, string>();
        var opened = new Dictionary<ModKey, ISkyrimModGetter>();
        try
        {
            // a plugin that adds to the exterior overrides the master's worldspace and cell, so the master defines them
            if (_plugins.Any(q => q.ExteriorCell is not null)) Master.Exterior();
            foreach (var p in _plugins)
            {
                p.File();
                var path = Path.Combine(dir, p.FileName);
                var closure = Closure(p).ToList();
                var ms = closure.Select(k => opened[k]).ToArray();
                // the master may hold game FormKeys below 0x800 (CollisionMarker 000021 when it is Skyrim.esm), as occlprobe's
                // self-tests write theirs
                if (p.Masters.Count == 0) p.Mod.BeginWrite.ToPath(path).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).NoCheckIfLowerRangeDisallowed().Write();
                else p.Mod.BeginWrite.ToPath(path).WithLoadOrder(ms).WithExtraIncludedMasters(p.Masters.Select(m => m.Key).ToArray()).Write();
                opened[p.Key] = SkyrimMod.CreateFromBinaryOverlay(path, Rel);
                written[p.Key] = path;
            }
        }
        finally { foreach (var o in opened.Values) (o as IDisposable)?.Dispose(); }
        return new FixtureOrder(dir, written);
    }

    /// <summary>A plugin's masters and theirs, in the fixture's order (the load order Mutagen writes against).</summary>
    IEnumerable<ModKey> Closure(FixturePlugin p)
    {
        var all = new HashSet<ModKey>();
        void Walk(FixturePlugin q) { foreach (var m in q.Masters) if (all.Add(m.Key)) Walk(m); }
        Walk(p);
        return _plugins.Where(q => all.Contains(q.Key)).Select(q => q.Key);
    }
}
