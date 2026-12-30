using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Mutagen.Bethesda.Plugins;

namespace SkyWright.Engine;

// THE ACCESS SCENE (plan 2026-12-21 interaction access, sections 2.1 to 2.4; stage S1 item 1). One interior cell as one order
// leaves it: the references there at load, each solid's collision in world space with its owner and layer, the floors, the
// navmesh view, the navcut boxes, the box markers and how the marker table settles them, the load doors with their arrival
// markers and lock records, the doors, the furniture with each allowed entry in the world, the idle markers, the placed actors,
// and every shape that could not be read, with why and what is known of its size. Each shape records the file it came from,
// the mod or archive that provides that file and the file's content hash (the configuration identity's inputs).
//
// The pattern is DoorArrivalScene's: the order walk (which plugin's record wins in a view, what is present at load) is the
// caller's (_geometry-harness/_shared/AccessOrderRead.cs, which calls the walk's owners); this file assembles the scene from
// the references it is handed and asks each rule of its owner: the REFR transform (SpatialOverlap), the box markers
// (PrimitiveSolidity), the navcut layers (CollisionLayerTable / NavcutLayers), the floor (FloorField). Which collision layers
// an actor's body meets is the caller's rule too (CollisionLayers.IsActorSolid), passed in as a predicate.
//
// The heading of a furniture entry in the world is the reference's yaw plus the entry's heading, both as compass angles
// (0 north, clockwise positive, the convention SpatialOverlap.RefrRotation reads a REFR angle in). Which way a marker's
// heading points in game has not been measured: it is carried as an assumption (AccessSeatEntry.HeadingAssumed).

/// <summary>The sides of a furniture entry, as the record's entry-point flags (and Mutagen's Furniture.Entry) number them.</summary>
[Flags]
public enum AccessEntrySides { None = 0, Front = 1, Behind = 2, Right = 4, Left = 8, Up = 16 }

/// <summary>One furniture marker as the base record states it: its index (the NIF marker position of the same index), whether
/// the record enables it, the animation type, the entry sides it lists and the sides it disables.</summary>
public sealed record AccessFurnitureMarkerRecord(int Index, bool Enabled, string Animation, AccessEntrySides Sides, AccessEntrySides Disabled)
{
    public AccessEntrySides Allowed => Enabled ? Sides & ~Disabled : AccessEntrySides.None;
}

/// <summary>A reference's lock record (XLOC) as stored: the level byte (255 needs a key), the key, the leveled flag. What a
/// level means for an NPC's route is the calibration's question, not this record's.</summary>
public sealed record AccessLockRecord(int Level, FormKey? Key, bool Leveled);

/// <summary>A base record as one view takes it: its record type, editor id, model path (null: none), whether its header marks
/// it an editor marker, the furniture markers it states (empty for other types) and its object bounds (null: none), with the
/// plugin whose version this is.</summary>
public sealed record AccessBaseRecord(FormKey Key, string RecordType, string? EditorId, string? Model, bool MarkerFlag,
                                      IReadOnlyList<AccessFurnitureMarkerRecord> Markers, (Vector3 Min, Vector3 Max)? Bounds, string Plugin)
{
    /// <summary>Of a door: the scripts on its base record.</summary>
    public IReadOnlyList<string> Scripts { get; init; } = [];
}

/// <summary>A placed reference handed to the scene: the winning record in the view, its plugin, its base as the view takes it
/// (null: no plugin of the view defines it), whether it is there at load, whether that answer is settled (an enable chain read
/// to the end) and the lock record.</summary>
public sealed record AccessSceneInputRef(PlacedRef Ref, string Plugin, AccessBaseRecord? Base, bool Present, bool PresenceSettled, AccessLockRecord? Lock)
{
    /// <summary>For a placed actor: its race's height times its own height setting, before its placed scale (null: either
    /// could not be read, or the reference is not an actor).</summary>
    public float? ActorHeightFactor { get; init; }

    /// <summary>For a placed actor: its heights as the load order gives them, each with its source, or why they were not read
    /// (null: the reference is not an actor, or the caller did not read heights).</summary>
    public AccessActorHeight? ActorHeight { get; init; }

    /// <summary>Where its presence is not settled: the switch it hangs on.</summary>
    public AccessUnreadSwitch? Switch { get; init; }

    /// <summary>Whom its own record names as its owner; null where it names nobody, and where <see cref="OwnerRead"/> says the caller did not read it.</summary>
    public FormKey? Owner { get; init; }
    public bool OwnerRead { get; init; }

    /// <summary>The scripts on it and on its base record, where the reader hands them on (it does for doors).</summary>
    public IReadOnlyList<string> Scripts { get; init; } = [];

    /// <summary>Its base is of a type that has no body and is no use's target (a sound, a decal).</summary>
    public bool NoBody { get; init; }
}

/// <summary>A placed actor's height as the load order gives it: the race's height for the NPC's sex and the NPC record's own
/// height setting, each with the record it was read from (plugin and record), and the placed reference's scale on its own,
/// never multiplied into <see cref="Factor"/>. Where the reader cannot tell (a levelled actor, a template it cannot follow, a
/// race or NPC no plugin defines), <see cref="NotReadWhy"/> says why in one sentence and both heights are null.</summary>
public sealed record AccessActorHeight(float? RaceHeight, string? RaceSource, float? OwnHeight, string? OwnSource, float PlacedScale, string? NotReadWhy)
{
    /// <summary>The race's record, its name, and the NPC's sex the heights were read for (null: not read).</summary>
    public FormKey? Race { get; init; }
    public string? RaceName { get; init; }
    public AccessNpcSex? Sex { get; init; }

    /// <summary>Where a levelled list picks the NPC: a digest of every body and creature it can put there, so that two setups whose lists differ differ here too.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public string? Possible { get; init; }

    /// <summary>The race's height times the own height setting, before the placed scale (null: not read).</summary>
    public float? Factor => NotReadWhy is null && RaceHeight is { } r && OwnHeight is { } o ? r * o : null;
}

/// <summary>What reading one model file gave: the path, the mod or archive providing it, the content hash of the bytes read
/// (sha-256, lower case hex; null when nothing was read), the facts, and why it could not be read (null when it was).</summary>
public sealed record AccessShapeRead(string Path, string? Provider, string? ContentSha256, AccessMeshFacts? Facts, string? UnreadWhy);

/// <summary>How the scene reads a model: the caller's archive and loose-file resolution, the mesh decoder and the provider.</summary>
public delegate AccessShapeRead AccessShapeSource(string modelPath);

public enum AccessRefRole { Solid, BoxMarker, LoadDoor, Door, Furniture, IdleMarker, Actor, NoShape }

public enum AccessShapeState { Read, Unread, NoModel, Primitive, NotAShape }

/// <summary>One reference of the scene.</summary>
public sealed record AccessSceneRef(int Index, FormKey Key, string Plugin, FormKey? Base, string? BasePlugin, string RecordType, string? BaseType,
                                    AccessRefRole Role, bool PresenceSettled, Vec3 Position, Vec3 Rotation, float Scale,
                                    AccessShapeState Shape, string? ModelPath, string? Provider, string? ContentSha256,
                                    IReadOnlyList<string> Layers);

/// <summary>A shape the scene could not read, with why and what is known of its extent (null: none, so it is unbounded).</summary>
public sealed record AccessUnreadShape(int Ref, string What, string Why, Aabb? KnownBounds)
{
    /// <summary>Why <see cref="KnownBounds"/> is null, in words: the record gives no size, or one of zero.</summary>
    public string? NoSize { get; init; }

    /// <summary>What a record's bounds say of an object whose model could not be read: nothing where it gives none, nothing where the two corners
    /// are the same point (all zero, as a record made without a size has them), else the span between them; a panel flat in one direction is a span.</summary>
    public static (Aabb? Span, string? NoSize) SizeOf((Vector3 Min, Vector3 Max)? bounds) => bounds switch
    {
        null => (null, "its record gives no size"),
        { } b when b.Min == b.Max => (null, "its record gives a size of zero"),
        { } b => (Aabb.Empty.Add(b.Min).Add(b.Max), null),
    };

    internal static AccessUnreadShape Of(int r, string what, string why, AccessBaseRecord b) =>
        SizeOf(b.Bounds) is var (span, none) ? new(r, what, why, span) { NoSize = none } : throw new InvalidOperationException();
}

/// <summary>A navcut box: a reference on a layer that cuts the navmesh, with its world box.</summary>
public sealed record AccessNavcut(int Ref, uint Layer, Aabb World);

/// <summary>A box marker and how the marker table settles it: Settled when the table measured this base and layer (solid or
/// not), with the decision (a certified region's box, or none) and its reason.</summary>
public sealed record AccessBoxMarker(int Ref, bool Settled, string Status, string? Reason, Aabb Box);

public sealed record AccessLoadDoorFacts(int Ref, FormKey OtherDoor, Vec3 Arrival, Vec3 ArrivalRotation, AccessLockRecord? Lock)
{
    /// <summary>What its record says that every door's does (null: not handed on).</summary>
    public AccessDoorFacts? Record { get; init; }
}

/// <summary>What the winning record of a door says: whether it starts open, its lock (null: none) and its owner.</summary>
public sealed record AccessDoorFacts(int Ref, bool OpenByDefault, AccessLockRecord? Lock)
{
    /// <summary>Whom the reference's own record names as its owner; null where it names nobody, and where <see cref="OwnerRead"/> says it was not read.</summary>
    public FormKey? Owner { get; init; }
    public bool OwnerRead { get; init; }

    /// <summary>The door was put where its record says it stands open after a load, or in one of the positions in question; false: it stands as its model stores it.</summary>
    public bool Moved { get; init; }
}

/// <summary>One allowed entry of a seat in the world: the marker's index, world point, world heading (compass radians), the
/// animation, the sides it allows, and where the sides came from ("record" when the base states this marker, "model" when
/// only the NIF does).</summary>
public sealed record AccessSeatEntry(int Index, Vector3 Point, float Heading, string Animation, AccessEntrySides Allowed, string SidesFrom, bool HeadingAssumed = true);

public sealed record AccessSeatFacts(int Ref, IReadOnlyList<AccessSeatEntry> Entries, IReadOnlyList<int> DisabledMarkers);
public sealed record AccessIdleFacts(int Ref, Vec3 Position, float Heading);
public sealed record AccessActorFacts(int Ref, FormKey? Npc)
{
    /// <summary>The actor's standing height in units (plan 13.38 (2)): 128 times its race's height, its own height setting and
    /// its placed scale; null when any of them could not be read.</summary>
    public float? StandingHeight { get; init; }

    /// <summary>The actor's heights as the reader gave them, each part on its own with its source (null: not given).</summary>
    public AccessActorHeight? Height { get; init; }
}

/// <summary>One navmesh record of the view as it will be walked (links already matched by the caller), with its plugin.</summary>
public sealed record AccessViewNavmesh(NavmeshGeometry Geometry, string Plugin);

public sealed class AccessScene
{
    public required FormKey Cell { get; init; }
    public required string View { get; init; }
    public required IReadOnlyList<AccessSceneRef> Refs { get; init; }
    public required AccessCollisionIndex Collision { get; init; }
    public required FloorField Floors { get; init; }
    public required IReadOnlyList<AccessViewNavmesh> Navmeshes { get; init; }
    /// <summary>Why the view's navmesh links could not be matched across records (empty when they were).</summary>
    public required IReadOnlyList<string> NavmeshBorderMismatch { get; init; }
    public required IReadOnlyList<AccessNavcut> Navcuts { get; init; }
    public required IReadOnlyList<AccessBoxMarker> Markers { get; init; }
    public required IReadOnlyList<AccessLoadDoorFacts> LoadDoors { get; init; }
    public required IReadOnlyList<AccessDoorFacts> Doors { get; init; }
    public required IReadOnlyList<AccessSeatFacts> Seats { get; init; }
    public required IReadOnlyList<AccessIdleFacts> Idles { get; init; }
    public required IReadOnlyList<AccessActorFacts> Actors { get; init; }
    public required IReadOnlyList<AccessUnreadShape> Unread { get; init; }
    /// <summary>The objects whose presence the records do not decide and that could change what an NPC can do here, those the scene holds and those it leaves out.</summary>
    public IReadOnlyList<AccessUndecidedRef> Undecided { get; init; } = [];
    /// <summary>The doors that start open and whose position is not settled. This scene has each in its first.</summary>
    public IReadOnlyList<AccessDoorQuestion> DoorsInQuestion { get; init; } = [];
    /// <summary>The doors that stand in all their positions at once here (<see cref="AccessDoorWorld.Every"/>): solids, and never a step or a floor.</summary>
    public IReadOnlySet<int> InEveryPosition { get; init; } = new HashSet<int>();
    /// <summary>The same room with those doors standing as a world has them.</summary>
    internal Func<AccessDoorWorld, AccessScene>? Standing { get; init; }
    /// <summary>Every shape read for this scene: path, provider, content hash (the configuration identity's inputs).</summary>
    public IEnumerable<(string Path, string? Provider, string? Sha256)> ShapesRead =>
        Refs.Where(r => r.Shape == AccessShapeState.Read).Select(r => (r.ModelPath!, r.Provider, r.ContentSha256)).Distinct();
}

/// <summary>Builds one scene from the references a view leaves in a cell.</summary>
public static class AccessSceneBuilder
{
    /// <summary>The record types that place a body the scene reads a model for; the rest (lights, sounds, markers with no
    /// model) are kept as references with no shape.</summary>
    static readonly HashSet<string> Bodied = new(StringComparer.Ordinal)
    {
        "Static", "MoveableStatic", "Furniture", "Door", "Container", "Activator", "Flora", "Tree", "MiscItem", "Book", "Ingestible",
        "Ingredient", "Weapon", "Armor", "Ammunition", "SoulGem", "Key", "Scroll", "Light", "TalkingActivator",
    };

    public sealed record Options(Func<string, bool> ActorSolidLayer, CollisionLayerTable Layers, IReadOnlyList<PrimitiveMeasurement>? MarkerTable,
                                 string MarkerRefusal = "no measurement");

    public static AccessScene Build(FormKey cell, string view, IReadOnlyList<AccessSceneInputRef> refs, IReadOnlyList<AccessViewNavmesh> navmeshes,
                                    IReadOnlyList<string> borderMismatch, AccessShapeSource shapes, Options o) => Build(cell, view, refs, navmeshes, borderMismatch, shapes, o, null);

    static AccessScene Build(FormKey cell, string view, IReadOnlyList<AccessSceneInputRef> refs, IReadOnlyList<AccessViewNavmesh> navmeshes,
                             IReadOnlyList<string> borderMismatch, AccessShapeSource shapes, Options o, AccessDoorWorld? world)
    {
        var questions = new List<AccessDoorQuestion>();
        var outRefs = new List<AccessSceneRef>();
        var tris = new List<AccessWorldTriangle>();
        var floors = new FloorField();
        var navcuts = new List<AccessNavcut>(); var markers = new List<AccessBoxMarker>();
        var loadDoors = new List<AccessLoadDoorFacts>(); var doors = new List<AccessDoorFacts>();
        var seats = new List<AccessSeatFacts>(); var idles = new List<AccessIdleFacts>(); var actors = new List<AccessActorFacts>();
        var unread = new List<AccessUnreadShape>();
        var cache = new Dictionary<string, AccessShapeRead>(StringComparer.OrdinalIgnoreCase);

        var undecided = new List<AccessUndecidedRef>();
        AccessShapeRead Shape(string model) => cache.TryGetValue(model, out var known) ? known : cache[model] = shapes(model);
        ReachRegion Region(PlacedRef r, AccessBaseRecord? b)
        {
            var p = r.Primitive!.Value;
            return PrimitiveSolidity.ForPlacement(new PrimitiveFacts(r.Base?.ToString(), b?.RecordType, null, p.Type, new Vector3(p.Bounds.X, p.Bounds.Y, p.Bounds.Z) / 2, r.Position, r.Rotation),
                                                  r.Scale, r.CollisionLayerIndex, o.Layers, o.MarkerTable, out _);
        }
        // an object that may or may not be there matters unless it is known to have nothing an NPC walks on, runs into, starts from or uses; in doubt it matters
        bool Matters(AccessSceneInputRef input, AccessRefRole role) => role switch
        {
            AccessRefRole.BoxMarker => Region(input.Ref, input.Base) is { Status: var status, Box: var box } && (status == "refused" || status == "certified" && !box.IsEmpty) || Cuts(input.Ref),
            AccessRefRole.Solid => Cuts(input.Ref) || (input.Base is { } b ? Bodied.Contains(b.RecordType) && b.Model is { } model
                && !(Shape(model) is { UnreadWhy: null, Facts: { CollisionComplete: true, Collision.Count: 0, Triangles.Count: 0 } }) : !input.NoBody),
            _ => true,
        };
        bool Cuts(PlacedRef r) => r.CollisionLayerIndex is { } l && (!o.Layers.TryGet(l, out var row) || row.NavmeshObstacle);

        foreach (var input in refs)
        {
            var r = input.Ref; var b = input.Base;
            string? baseType = b?.RecordType;
            var role = r.RecordType == "PlacedNpc" ? AccessRefRole.Actor
                : r.Primitive is not null ? AccessRefRole.BoxMarker
                : r.Teleport is not null ? AccessRefRole.LoadDoor
                : baseType switch { "Door" => AccessRefRole.Door, "Furniture" => AccessRefRole.Furniture, "IdleMarker" => AccessRefRole.IdleMarker, _ => AccessRefRole.Solid };
            if (!input.PresenceSettled && Matters(input, role)) undecided.Add(new AccessUndecidedRef(r.FormKey, input.Plugin, role, input.Switch));
            if (!input.Present) continue;
            int idx = outRefs.Count;
            var state = AccessShapeState.NotAShape; string? path = null, provider = null, sha = null; var layers = new List<string>();
            AccessMeshFacts? facts = null; bool moved = false;
            var rot = SpatialOverlap.RefrRotation(r.Rotation);
            var pos = new Vector3(r.Position.X, r.Position.Y, r.Position.Z);
            Vector3 W(Vector3 m) => Vector3.Transform(m * r.Scale, rot) + pos;

            if (role == AccessRefRole.BoxMarker)
            {
                state = AccessShapeState.Primitive;
                var region = Region(r, b);
                bool settled = region.Status != "refused";
                markers.Add(new AccessBoxMarker(idx, settled, region.Status, region.Reason, region.Box));
                // a box the table certifies as an obstacle is a solid in the index (its world box, as the marker rule states it)
                if (region.Status == "certified" && !region.Box.IsEmpty)
                {
                    string layer = r.CollisionLayerIndex is { } bl && o.Layers.TryGet(bl, out var brow) && !string.IsNullOrWhiteSpace(brow.EditorId) ? brow.EditorId! : "box marker";
                    layers.Add(layer);
                    AddBox(tris, idx, new AccessBox(V(region.Box.Min), V(region.Box.Max), layer), v => v);
                }
            }
            else if (role == AccessRefRole.Actor)
                actors.Add(new AccessActorFacts(idx, r.Base) { StandingHeight = input.ActorHeightFactor is { } f ? AccessNpcBody.StandingUnit * f * r.Scale : null, Height = input.ActorHeight });
            else if (b is not null && Bodied.Contains(b.RecordType))
            {
                if (b.Model is null) state = AccessShapeState.NoModel;
                else
                {
                    var read = Shape(b.Model);
                    path = read.Path; provider = read.Provider; sha = read.ContentSha256;
                    if (read.Facts is { } f && read.UnreadWhy is null)
                    {
                        state = AccessShapeState.Read; facts = f;
                        IReadOnlyList<IReadOnlyList<AccessTriangle>?> stands = [null];
                        if (role == AccessRefRole.Door && r.OpenByDefault)
                        {
                            var (poses, question) = AccessDoorStand.Of(idx, input, f);
                            if (question is not null) questions.Add(question);
                            stands = question is { Bounded: true } && world is { Every: true } ? poses : [poses[world is null ? 0 : Math.Min(world.Pick.GetValueOrDefault(r.FormKey), poses.Count - 1)]];
                            moved = stands is [not null];
                        }
                        foreach (var pose in stands)
                        {
                            if (pose is null) foreach (var box in f.Collision) { layers.Add(box.Layer); AddBox(tris, idx, box, W); }
                            foreach (var t in pose ?? f.Triangles) { layers.Add(t.Layer); tris.Add(new AccessWorldTriangle(W(t.A), W(t.B), W(t.C), idx, t.Layer)); }
                        }
                        if (!f.CollisionComplete)
                            unread.Add(AccessUnreadShape.Of(idx, read.Path, "part of its collision could not be read", b));
                    }
                    else
                    {
                        state = AccessShapeState.Unread;
                        unread.Add(AccessUnreadShape.Of(idx, read.Path, read.UnreadWhy ?? "the model could not be read", b));
                    }
                }
            }

            if (r.CollisionLayerIndex is { } li && o.Layers.TryGet(li, out var layerRow) && layerRow.NavmeshObstacle)
                navcuts.Add(new AccessNavcut(idx, li, WorldBox(tris, idx, r, b)));
            var says = new AccessDoorFacts(idx, r.OpenByDefault, input.Lock) { Owner = input.Owner, OwnerRead = input.OwnerRead, Moved = moved };
            if (role == AccessRefRole.LoadDoor && r.Teleport is { } tp)
                loadDoors.Add(new AccessLoadDoorFacts(idx, tp.Door, tp.Arrival, tp.Rotation, input.Lock) { Record = says });
            if (role == AccessRefRole.Door) doors.Add(says);
            if (role == AccessRefRole.IdleMarker) idles.Add(new AccessIdleFacts(idx, r.Position, r.Rotation.Z));
            if (role == AccessRefRole.Furniture) seats.Add(Seat(idx, r, b!, facts, W));

            outRefs.Add(new AccessSceneRef(idx, r.FormKey, input.Plugin, r.Base, b?.Plugin, r.RecordType, baseType, role, input.PresenceSettled,
                                           r.Position, r.Rotation, r.Scale, state, path, provider, sha, layers.Distinct(StringComparer.Ordinal).ToList()));
        }

        // floors: each reference's actor-solid triangles, as one column index per reference (FloorField's own form)
        // a door that stands in all its positions at once is no floor in any of them: what holds a body up must be there however the door stands
        var afloat = world is { Every: true } ? questions.Where(q => q.Bounded).Select(q => q.Ref).ToHashSet() : [];
        foreach (var g in tris.Select((t, i) => (t, i)).Where(x => o.ActorSolidLayer(x.t.Layer) && !afloat.Contains(x.t.Owner)).GroupBy(x => x.t.Owner))
        {
            var v = new List<Vector3>(); var ix = new List<int>(); var box = Aabb.Empty;
            foreach (var (t, _) in g) { foreach (var p in new[] { t.A, t.B, t.C }) { ix.Add(v.Count); v.Add(p); box = box.Add(p); } }
            var verts = v.ToArray(); var idx = ix.ToArray();
            floors.Add(outRefs[g.Key].Key, box, () => MeshColumnIndex.Build(verts, idx));
        }

        return new AccessScene
        {
            Cell = cell, View = view, Refs = outRefs, Collision = new AccessCollisionIndex(tris), Floors = floors, Navmeshes = navmeshes,
            NavmeshBorderMismatch = borderMismatch, Navcuts = navcuts, Markers = markers, LoadDoors = loadDoors, Doors = doors, Seats = seats,
            Idles = idles, Actors = actors, Unread = unread, Undecided = undecided, DoorsInQuestion = questions, InEveryPosition = afloat,
            Standing = questions.Any(q => q.Bounded) ? w => Build(cell, view, refs, navmeshes, borderMismatch, m => cache.TryGetValue(m, out var known) ? known : shapes(m), o, w) : null,
        };
    }

    static Vector3 V(Vec3 v) => new(v.X, v.Y, v.Z);

    static Aabb WorldBox(List<AccessWorldTriangle> tris, int idx, PlacedRef r, AccessBaseRecord? b)
    {
        var box = Aabb.Empty;
        foreach (var t in tris) if (t.Owner == idx) box = box.Add(t.A).Add(t.B).Add(t.C);
        if (box.IsEmpty && b?.Bounds is { } x) box = SpatialOverlap.ToWorld(Aabb.Empty.Add(x.Min).Add(x.Max), r.Position, r.Rotation, r.Scale);
        return box;
    }

    static void AddBox(List<AccessWorldTriangle> tris, int owner, AccessBox box, Func<Vector3, Vector3> w)
    {
        foreach (var t in BoxFaces(box)) tris.Add(new AccessWorldTriangle(w(t.A), w(t.B), w(t.C), owner, box.Layer));
    }

    /// <summary>A box's six faces as twelve triangles in its own space, each wound counter-clockwise seen from outside (its normal
    /// points out, so the top face reads as a floor facing up and the bottom face as an underside).</summary>
    public static IEnumerable<AccessTriangle> BoxFaces(AccessBox box)
    {
        var c = new Vector3[8];
        for (int i = 0; i < 8; i++)
            c[i] = new Vector3((i & 1) == 0 ? box.Min.X : box.Max.X, (i & 2) == 0 ? box.Min.Y : box.Max.Y, (i & 4) == 0 ? box.Min.Z : box.Max.Z);
        // corner i is (x bit 0, y bit 1, z bit 2)
        int[] f = [0, 2, 3, 0, 3, 1,   4, 5, 7, 4, 7, 6,   0, 1, 5, 0, 5, 4,   2, 6, 7, 2, 7, 3,   0, 4, 6, 0, 6, 2,   1, 3, 7, 1, 7, 5];
        for (int i = 0; i < f.Length; i += 3) yield return new AccessTriangle(c[f[i]], c[f[i + 1]], c[f[i + 2]], box.Layer);
    }

    /// <summary>A seat's entries: each NIF marker position under the reference's transform, its heading turned with the
    /// reference, and its sides from the base record's marker of the same index when the record states one (else from the NIF).
    /// A marker the record disables, or whose sides are all disabled, is listed as disabled and has no entry.</summary>
    static AccessSeatFacts Seat(int idx, PlacedRef r, AccessBaseRecord b, AccessMeshFacts? facts, Func<Vector3, Vector3> w)
    {
        var entries = new List<AccessSeatEntry>(); var disabled = new List<int>();
        var nif = facts?.Entries ?? [];
        for (int i = 0; i < nif.Count; i++)
        {
            var e = nif[i];
            var rec = b.Markers.FirstOrDefault(m => m.Index == i);
            var sides = rec is not null ? rec.Allowed : ParseSides(e.EntryPoints);
            if (sides == AccessEntrySides.None) { disabled.Add(i); continue; }
            entries.Add(new AccessSeatEntry(i, w(e.Offset), r.Rotation.Z + e.Heading, rec?.Animation ?? e.AnimationType, sides, rec is not null ? "record" : "model"));
        }
        // a marker the record states with no NIF position behind it: no point to stand at, listed as disabled
        foreach (var m in b.Markers) if (m.Index >= nif.Count && !disabled.Contains(m.Index)) disabled.Add(m.Index);
        return new AccessSeatFacts(idx, entries, disabled);
    }

    /// <summary>The sides a NIF marker lists, from Nifly's flag text ("Front, Left") or the fixture's ("Front,Left").</summary>
    public static AccessEntrySides ParseSides(string? text)
    {
        var s = AccessEntrySides.None;
        foreach (var part in (text ?? "").Split([',', '|', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (Enum.TryParse<AccessEntrySides>(part, ignoreCase: true, out var v)) s |= v;
        return s;
    }

    /// <summary>The configuration identity's content hash of a shape that comes as facts rather than bytes (a synthetic model):
    /// the sha-256 of the facts' canonical text.</summary>
    public static string FactsSha256(AccessMeshFacts f)
    {
        var sb = new StringBuilder();
        foreach (var b in f.Collision) sb.Append(FormattableString.Invariant($"B {b.Min} {b.Max} {b.Layer}\n"));
        foreach (var t in f.Triangles) sb.Append(FormattableString.Invariant($"T {t.A} {t.B} {t.C} {t.Layer}\n"));
        foreach (var e in f.Entries) sb.Append(FormattableString.Invariant($"E {e.Offset} {e.Heading} {e.AnimationType} {e.EntryPoints}\n"));
        sb.Append(f.CollisionComplete ? "complete\n" : "incomplete\n").Append(f.Provider).Append('\n');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant();
    }
}
