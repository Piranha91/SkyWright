using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Mutagen.Bethesda.Plugins;
using NiflySharp.Enums;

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

/// <summary>The record may omit a marker's entry field (Sides null). A field that names no side has Sides None.</summary>
public sealed record AccessFurnitureMarkerRecord(int Index, bool Enabled, string Animation, AccessEntrySides? Sides, AccessEntrySides Disabled)
{
    public AccessEntrySides Allowed => Enabled ? (Sides ?? AccessEntrySides.None) & ~Disabled : AccessEntrySides.None;
}

public enum AccessSidesFrom { None, Record, Model }

/// <summary>The evidence for one furniture use, shared by the room and its named users. No model read
/// (a null position count) differs from a model read with no positions.</summary>
public sealed record AccessSeatRead(
    [property: JsonRequired] int RecordCount,
    [property: JsonRequired] int? PositionCount,
    [property: JsonRequired] IReadOnlyList<AccessSeatMarker> Markers)
{
    public static AccessSeatRead Of(AccessBaseRecord basis, AccessMeshFacts? model) =>
        new(basis.Markers.Count, model?.Entries.Count, AccessSceneBuilder.SeatMarkers(basis, model?.Entries ?? []).ToList());

    /// <summary>A numbered entry belongs to the lists the scan actually read. Its switch and mask apply once,
    /// and the action is the one that the same entries, in the same order, give the walk.</summary>
    public bool Holds(string action)
    {
        if (RecordCount < 0 || PositionCount is < 0 || Markers is null || Markers.Count != Math.Max(RecordCount, PositionCount ?? 0)) return false;
        for (int i = 0; i < Markers.Count; i++)
            if (Markers[i] is not { } m || m.Index != i || m.InRecord != (i < RecordCount)
                || m.Model.HasValue != (i < (PositionCount ?? 0)) || !m.Holds()) return false;
        return AccessActions.For(AccessTargetKind.Furniture, FirstAnimation) == action;
    }

    /// <summary>Unknown bits in the original fields are input evidence. Keep them separate
    /// from a disagreement between a saved marker and the fields it was built from.</summary>
    internal static string? UnreadFlags(IReadOnlyList<AccessSeatMarker> markers)
    {
        const AccessEntrySides known = AccessEntrySides.Front | AccessEntrySides.Behind | AccessEntrySides.Right | AccessEntrySides.Left | AccessEntrySides.Up;
        List<string>? issues = null;
        foreach (var m in markers)
        {
            void Check(AccessEntrySides? value, string field)
            {
                var bits = (value ?? 0) & ~known;
                if (bits != 0) (issues ??= []).Add(FormattableString.Invariant($"marker {m.Index + 1} has unknown flags 0x{(uint)bits:X} in the {field}"));
            }
            Check(m.Record, "entry field in the record");
            Check(m.Model, "entry field in the model");
            Check(m.Disabled, "disabled sides in the record");
        }
        return issues is null ? null : string.Join(", and ", issues);
    }

    [JsonIgnore]
    public string? FirstAnimation => Markers.FirstOrDefault(m => m.Allowed != AccessEntrySides.None)?.Animation;
}

/// <summary>One numbered position on a piece of furniture. Keep the two descriptions even where they disagree.
/// The check uses the record's entry field when present, otherwise the model's. This choice has not been
/// measured in game. A record without a matching model position gives no point to approach.</summary>
public sealed record AccessSeatMarker(
    [property: JsonRequired] int Index,
    [property: JsonRequired] bool InRecord,
    [property: JsonRequired] bool Enabled,
    [property: JsonRequired] AccessEntrySides? Record,
    [property: JsonRequired] string? RecordAnimation,
    [property: JsonRequired] AccessEntrySides? Model,
    [property: JsonRequired] string? ModelAnimation,
    [property: JsonRequired] AccessEntrySides Disabled,
    [property: JsonRequired] AccessSidesFrom From,
    [property: JsonRequired] AccessEntrySides Allowed)
{
    public static AccessSeatMarker Of(int index, AccessFurnitureMarkerRecord? record, FurnitureEntry? point)
    {
        var model = point is null ? (AccessEntrySides?)null : AccessSceneBuilder.ParseSides(point.EntryPoints);
        bool enabled = record?.Enabled ?? true;
        var disabled = record?.Disabled ?? AccessEntrySides.None;
        var source = Source(record?.Sides, model);
        var allowed = Sides(enabled, record?.Sides, model, disabled);
        return new(index, record is not null, enabled, record?.Sides, record?.Sides is null ? null : record.Animation,
                   model, point?.AnimationType, disabled, source, allowed);
    }

    internal bool Holds()
    {
        if (!InRecord && (!Enabled || Record is not null || Disabled != AccessEntrySides.None)) return false;
        if (Record.HasValue != (RecordAnimation is not null) || Model.HasValue != (ModelAnimation is not null)) return false;
        return From == Source(Record, Model) && Allowed == Sides(Enabled, Record, Model, Disabled);
    }

    static AccessSidesFrom Source(AccessEntrySides? record, AccessEntrySides? model) =>
        model is null ? AccessSidesFrom.None : record is null ? AccessSidesFrom.Model : AccessSidesFrom.Record;

    static AccessEntrySides Sides(bool enabled, AccessEntrySides? record, AccessEntrySides? model, AccessEntrySides disabled) =>
        enabled && model is { } sides ? (record ?? sides) & ~disabled : AccessEntrySides.None;

    [JsonIgnore]
    public string? Animation => From switch { AccessSidesFrom.Record => RecordAnimation, AccessSidesFrom.Model => ModelAnimation, _ => null };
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
    /// <summary>The record is marked deleted: what it leaves out, a model above all, says nothing of what it was.</summary>
    public bool Deleted { get; init; }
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

    /// <summary>Its base is of a type that has no body and is no use's target (a sound, a decal). UNMEASURED ASSUMPTION for a sound whose reference holds a box or a sphere (the range it is heard in): that it stops
    /// nobody was never tried in the game. It is taken from the record type alone.</summary>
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
public sealed record AccessNavcut(int Ref, uint Layer, Aabb World)
{
    /// <summary>The box itself for one placed as a bare box, which has no faces and so an empty <see cref="World"/>: its middle, half its size and its turn.</summary>
    public (Vector3 Middle, Vector3 Half, Matrix4x4 Turn)? Box { get; init; }

    /// <summary>Whether a place on the ground lies in it, or no more than <paramref name="under"/> below it.</summary>
    public bool Holds(Vector3 p, float under)
    {
        if (Box is not var (middle, half, turn)) return p.X > World.Min.X && p.X < World.Max.X && p.Y > World.Min.Y && p.Y < World.Max.Y && p.Z > World.Min.Z - under && p.Z < World.Max.Z;
        bool In(float up) => Vector3.Abs(Vector3.Transform(p + new Vector3(0, 0, up) - middle, Matrix4x4.Transpose(turn))) is var q && q.X < half.X && q.Y < half.Y && q.Z < half.Z;
        return In(0) || In(under / 2) || In(under);
    }
}

/// <summary>A box marker and how the marker table settles it: Settled when the table measured this base and layer (solid or
/// not), with the decision (a certified region's box, or none) and its reason.</summary>
public sealed record AccessBoxMarker(int Ref, bool Settled, string Status, string? Reason, Aabb Box);

/// <summary>What keeps an invisible box from being settled as a body or as none.</summary>
public enum AccessBoxUnknown
{
    /// <summary>No measured rule speaks of a box of this base on this layer (or with none).</summary>
    NotMeasured,
    BaseNotFound, BaseDeleted,
    /// <summary>The base names a model as well, read or not.</summary>
    BaseHasModel, BaseModelUnread,
    /// <summary>A sphere, or another shape that is neither: of that one only the box round it is known here.</summary>
    Shape,
    /// <summary>The reference states a layer by a number no plugin read explains; a reference that states none is another matter.</summary>
    LayerUnread,
    /// <summary>Placed at a scale nothing was measured at, so that whether the game scales the box is open too.</summary>
    Scale,
}

/// <summary>An invisible box that is there and that no measured rule settles. <see cref="Faces"/> are those of the largest volume it may have, turned and moved by its reference; <see cref="Sizes"/>
/// are the faces of each size it may have (its own, and the one its reference's scale gives it).</summary>
public sealed record AccessUnsettledBox(int Ref, AccessBoxUnknown Why, string Shape, string? Layer, uint? LayerIndex, float Scale,
                                        IReadOnlyList<AccessWorldTriangle> Faces, IReadOnlyList<IReadOnlyList<AccessWorldTriangle>> Sizes)
{
    /// <summary>What the object is called wherever it is spoken of: one word for one object.</summary>
    public string Word => Shape is "Box" or "PortalBox" ? "box" : Shape == "Sphere" ? "sphere" : "shape";
    public required Vector3 Middle { get; init; }
    public required Vector3 Half { get; init; }
    public required Matrix4x4 Turn { get; init; }

    /// <summary>Whether a point is inside the largest volume.</summary>
    public bool Holds(Vector3 p)
    {
        if (Shape == "Sphere") return Vector3.Distance(p, Middle) < Half.X;
        var v = Vector3.Abs(Vector3.TransformNormal(p - Middle, Matrix4x4.Transpose(Turn)));
        return v.X < Half.X && v.Y < Half.Y && v.Z < Half.Z;
    }
}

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
/// animation, the sides it allows, and where the sides came from ("record" when the base states the entry field,
/// "model" when the model supplies it).</summary>
public sealed record AccessSeatEntry(int Index, Vector3 Point, float Heading, string Animation, AccessEntrySides Allowed, string SidesFrom, bool HeadingAssumed = true);

public sealed record AccessSeatFacts(int Ref, IReadOnlyList<AccessSeatEntry> Entries, IReadOnlyList<int> DisabledMarkers)
{
    public IReadOnlyList<AccessSeatMarker> Markers { get; init; } = [];
    public bool ModelRead { get; init; }

    public string Action => AccessActions.For(AccessTargetKind.Furniture, Entries.FirstOrDefault()?.Animation);

    /// <summary>An approach to a different action at the other end of the same object cannot complete this one.</summary>
    public AccessSeatFacts ForAction(string action)
    {
        bool Matches(AccessSeatEntry e) => AccessActions.For(AccessTargetKind.Furniture, e.Animation) == action;
        return Entries.All(Matches) ? this : this with { Entries = Entries.Where(Matches).ToList() };
    }
}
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
    // Only mesh bodies use the NIF layer index. A placed box has its own rules and evidence.
    internal IReadOnlySet<string>? ExcludedForNpcs { get; init; }
    internal bool ExcludesNpc(AccessWorldTriangle t) => ExcludedForNpcs is { } excluded
        && excluded.Contains(t.Layer) && Refs[t.Owner].Shape == AccessShapeState.Read;
    internal IReadOnlySet<string>? OpenNpcLayers { get; init; }
    internal bool ContactOpen(int owner, string layer) => OpenNpcLayers is { } missing
        && missing.Contains(layer) && Refs[owner].Shape == AccessShapeState.Read;
    internal FloorField? NpcFloorOverride { get; init; }
    internal FloorField NpcFloors => NpcFloorOverride ?? Floors;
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
    /// <summary>The invisible boxes no measured rule settles. <see cref="Collision"/> leaves them out.</summary>
    public IReadOnlyList<AccessUnsettledBox> UnsettledBoxes { get; init; } = [];
    /// <summary>The unsettled boxes that are in <see cref="Collision"/>, by reference: none but in <see cref="WithBoxesStanding"/>. They stop the strict body alone and are never floor.</summary>
    public IReadOnlySet<int> BoxesStanding { get; init; } = new HashSet<int>();

    /// <summary>The same room with every unsettled box standing in it, but those of <paramref name="without"/>.</summary>
    public AccessScene WithBoxesStanding(IReadOnlySet<FormKey>? without = null) => UnsettledBoxes.Where(b => without?.Contains(Refs[b.Ref].Key) != true).ToList() is { Count: > 0 } standing ? With(standing) : this;

    AccessScene With(IReadOnlyList<AccessUnsettledBox> standing) => new()
    {
        Cell = Cell, View = View, Refs = Refs, Collision = new AccessCollisionIndex(Collision, [.. standing.SelectMany(b => b.Faces)]), Floors = Floors, Navmeshes = Navmeshes,
        ExcludedForNpcs = ExcludedForNpcs, OpenNpcLayers = OpenNpcLayers, NpcFloorOverride = NpcFloorOverride,
        NavmeshBorderMismatch = NavmeshBorderMismatch, Navcuts = Navcuts, Markers = Markers, LoadDoors = LoadDoors, Doors = Doors, Seats = Seats, Idles = Idles, Actors = Actors, Unread = Unread,
        Undecided = Undecided, DoorsInQuestion = DoorsInQuestion, InEveryPosition = InEveryPosition, UnsettledBoxes = standing, BoxesStanding = standing.Select(b => b.Ref).ToHashSet(),
    };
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
                                 string MarkerRefusal = "no measurement")
    {
        // A mesh layer is a SkyrimLayer index. Its winning COLL record names other records by
        // form key. Only a mutual exclusion rules contact out. A missing record or a one-sided
        // link supplies no such answer. A possible contact does not prove an in-game stop.
        internal sealed class Contacts
        {
            public HashSet<string> Excluded { get; } = new(StringComparer.Ordinal);
            public HashSet<string> Admitted { get; } = new(StringComparer.Ordinal);
            public string Key { get; }

            public Contacts(CollisionLayerTable layers)
            {
                if (layers.TryGet((uint)SkyrimLayer.SKYL_CHARCONTROLLER, out var actor))
                    foreach (var (index, layer) in layers.Layers)
                    {
                        bool to = actor.CollidesWith.Contains(layer.FormKey);
                        bool back = layer.CollidesWith.Contains(actor.FormKey);
                        if (to == back) (to ? Admitted : Excluded).Add(((SkyrimLayer)index).ToString());
                    }
                Key = "included " + string.Join(",", Admitted.Order(StringComparer.Ordinal))
                    + " excluded " + string.Join(",", Excluded.Order(StringComparer.Ordinal));
            }
        }

        internal Contacts Npc { get; } = new(Layers);

        /// <summary>Part of the room identity even before its models are opened for a saved run.</summary>
        public string NpcLayerKey => Npc.Key;
    }

    public static AccessScene Build(FormKey cell, string view, IReadOnlyList<AccessSceneInputRef> refs, IReadOnlyList<AccessViewNavmesh> navmeshes,
                                    IReadOnlyList<string> borderMismatch, AccessShapeSource shapes, Options o) => Build(cell, view, refs, navmeshes, borderMismatch, shapes, o, null);

    static AccessScene Build(FormKey cell, string view, IReadOnlyList<AccessSceneInputRef> refs, IReadOnlyList<AccessViewNavmesh> navmeshes,
                             IReadOnlyList<string> borderMismatch, AccessShapeSource shapes, Options o, AccessDoorWorld? world)
    {
        var questions = new List<AccessDoorQuestion>();
        var outRefs = new List<AccessSceneRef>();
        var tris = new List<AccessWorldTriangle>();
        var navcuts = new List<AccessNavcut>(); var markers = new List<AccessBoxMarker>();
        var loadDoors = new List<AccessLoadDoorFacts>(); var doors = new List<AccessDoorFacts>();
        var seats = new List<AccessSeatFacts>(); var idles = new List<AccessIdleFacts>(); var actors = new List<AccessActorFacts>();
        var unread = new List<AccessUnreadShape>();
        var cache = new Dictionary<string, AccessShapeRead>(StringComparer.OrdinalIgnoreCase);

        var undecided = new List<AccessUndecidedRef>(); var boxes = new List<AccessUnsettledBox>();
        AccessShapeRead Shape(string model) => cache.TryGetValue(model, out var known) ? known : cache[model] = shapes(model);
        ReachRegion Region(PlacedRef r, AccessBaseRecord? b)
        {
            // the box of an activator with no model is no body, whatever its shape, layer or scale: the reach rules' own measured rule, asked first as strandprobe asks it.
            // A deleted base may only have lost its model, so it is not decided by that
            if (b is { Deleted: false } && MeshReach.OfPrimitiveRule(b.RecordType, b.Model is not null, r.CollisionLayerIndex, o.MarkerRefusal) is { Status: "no_geometry" } none) return none;
            var p = r.Primitive!.Value;
            return PrimitiveSolidity.ForPlacement(new PrimitiveFacts(r.Base?.ToString(), b?.RecordType, null, p.Type, new Vector3(p.Bounds.X, p.Bounds.Y, p.Bounds.Z) / 2, r.Position, r.Rotation) { BaseDeleted = b?.Deleted == true },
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
        // where an object would stand: its collision as it was read, else the size its record gives, else a crate's
        Aabb RoomOf(PlacedRef r, AccessBaseRecord? b)
        {
            var own = Aabb.Empty;
            if (r.Primitive is { } p) own = own.Add(-Vector3.Abs(V(p.Bounds)) / 2).Add(Vector3.Abs(V(p.Bounds)) / 2);
            else if (b?.Model is { } model && Shape(model) is { UnreadWhy: null, Facts: { CollisionComplete: true } f })
            {
                foreach (var box in f.Collision) own = own.Add(box.Min).Add(box.Max);
                foreach (var t in f.Triangles) own = own.Add(t.A).Add(t.B).Add(t.C);
            }
            if (own.IsEmpty) own = AccessUnreadShape.SizeOf(b?.Bounds).Span ?? own.Add(new Vector3(-64)).Add(new Vector3(64));
            return SpatialOverlap.ToWorld(own, r.Position, r.Rotation, r.Scale);
        }
        bool Cuts(PlacedRef r) => r.CollisionLayerIndex is { } l && (!o.Layers.TryGet(l, out var row) || row.NavmeshObstacle);

        // what is not known of a box is read from its records alone. Its reference's scale is taken once: the corners are those of its own size, the scaled ones are those times the scale
        AccessUnsettledBox Unsettled(int idx, PlacedRef r, AccessBaseRecord? b, Matrix4x4 rot, Vector3 pos)
        {
            var p = r.Primitive!.Value; var half = Vector3.Abs(V(p.Bounds)) / 2; string? layer = null; bool sphere = p.Type == "Sphere";
            if (sphere) half = new Vector3(MathF.Max(half.X, MathF.Max(half.Y, half.Z)));
            if (r.CollisionLayerIndex is { } l && o.Layers.TryGet(l, out var row) && !string.IsNullOrWhiteSpace(row.EditorId)) layer = row.EditorId;
            var why = b is null ? AccessBoxUnknown.BaseNotFound : b.Deleted ? AccessBoxUnknown.BaseDeleted
                : b.Model is { } model ? Shape(model).UnreadWhy is null ? AccessBoxUnknown.BaseHasModel : AccessBoxUnknown.BaseModelUnread
                : !PrimitiveSolidity.MeasuredShapes.Contains(p.Type) ? AccessBoxUnknown.Shape
                : r.CollisionLayerIndex is not null && layer is null ? AccessBoxUnknown.LayerUnread
                : !(MathF.Abs(r.Scale - 1) <= 1e-4f) ? AccessBoxUnknown.Scale : AccessBoxUnknown.NotMeasured;
            IReadOnlyList<AccessWorldTriangle> Sized(float by)
            {
                var t = new List<AccessWorldTriangle>();
                if (sphere) AddSphere(t, idx, pos, half.X * by); else AddBox(t, idx, new AccessBox(-half * by, half * by, "unsettled box"), m => Vector3.Transform(m, rot) + pos);
                return t;
            }
            float scale = r.Scale > 0 ? r.Scale : 1, most = MathF.Max(1, scale);
            return new(idx, why, p.Type, layer, r.CollisionLayerIndex, r.Scale, Sized(most), scale == 1 ? [Sized(1)] : [Sized(1), Sized(scale)]) { Middle = pos, Half = half * most, Turn = rot };
        }

        foreach (var input in refs)
        {
            var r = input.Ref; var b = input.Base;
            string? baseType = b?.RecordType;
            var role = r.RecordType == "PlacedNpc" ? AccessRefRole.Actor
                : r.Primitive is not null ? AccessRefRole.BoxMarker
                : r.Teleport is not null ? AccessRefRole.LoadDoor
                : baseType switch { "Door" => AccessRefRole.Door, "Furniture" => AccessRefRole.Furniture, "IdleMarker" => AccessRefRole.IdleMarker, _ => AccessRefRole.Solid };
            if (!input.PresenceSettled && Matters(input, role)) undecided.Add(new AccessUndecidedRef(r.FormKey, input.Plugin, role, input.Switch) { Room = RoomOf(r, b) });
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
                if (!settled && !input.NoBody) boxes.Add(Unsettled(idx, r, b, rot, pos));
                // a box the table certifies as an obstacle is a solid in the index: its own size, turned and moved by its reference as a model's box is
                // (the region's box is the upright one round it, for those who ask only where it may reach)
                if (region.Status == "certified" && !region.Box.IsEmpty)
                {
                    string layer = r.CollisionLayerIndex is { } bl && o.Layers.TryGet(bl, out var brow) && !string.IsNullOrWhiteSpace(brow.EditorId) ? brow.EditorId! : "box marker";
                    layers.Add(layer);
                    var half = V(r.Primitive!.Value.Bounds) / 2;
                    AddBox(tris, idx, new AccessBox(-half, half, layer), W);
                }
            }
            else if (role == AccessRefRole.Actor)
                actors.Add(new AccessActorFacts(idx, r.Base) { StandingHeight = input.ActorHeightFactor is { } f ? AccessActorUnits.Standing * f * r.Scale : null, Height = input.ActorHeight });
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
                navcuts.Add(new AccessNavcut(idx, li, WorldBox(tris, idx, r, b)) { Box = r.Primitive is { } cut ? (pos, Vector3.Abs(V(cut.Bounds)) / 2 * r.Scale, rot) : null });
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
        var meshLayers = outRefs.Where(r => r.Shape == AccessShapeState.Read).SelectMany(r => r.Layers).ToHashSet(StringComparer.Ordinal);
        var excluded = meshLayers.Overlaps(o.Npc.Excluded) ? o.Npc.Excluded : null;
        // A layer neither confirmed nor excluded is a possible obstacle but cannot establish a stop or support.
        meshLayers.ExceptWith(o.Npc.Admitted);
        bool changesFloor = meshLayers.Any(o.ActorSolidLayer);
        meshLayers.ExceptWith(o.Npc.Excluded);
        FloorField Floors(bool npc)
        {
            var floors = new FloorField();
            bool Supports(AccessWorldTriangle t) => o.ActorSolidLayer(t.Layer) && !afloat.Contains(t.Owner)
                && !(npc && outRefs[t.Owner].Shape == AccessShapeState.Read && !o.Npc.Admitted.Contains(t.Layer));
            foreach (var g in tris.Where(Supports).GroupBy(t => t.Owner))
            {
                var v = new List<Vector3>(); var ix = new List<int>(); var box = Aabb.Empty;
                foreach (var t in g) { foreach (var p in new[] { t.A, t.B, t.C }) { ix.Add(v.Count); v.Add(p); box = box.Add(p); } }
                var verts = v.ToArray(); var idx = ix.ToArray();
                floors.Add(outRefs[g.Key].Key, box, () => MeshColumnIndex.Build(verts, idx));
            }
            return floors;
        }

        return new AccessScene
        {
            Cell = cell, View = view, Refs = outRefs, Collision = new AccessCollisionIndex(tris), Floors = Floors(false), Navmeshes = navmeshes,
            ExcludedForNpcs = excluded, OpenNpcLayers = meshLayers.Count > 0 ? meshLayers : null,
            NpcFloorOverride = changesFloor ? Floors(true) : null,
            NavmeshBorderMismatch = borderMismatch, Navcuts = navcuts, Markers = markers, LoadDoors = loadDoors, Doors = doors, Seats = seats,
            Idles = idles, Actors = actors, Unread = unread, Undecided = undecided, DoorsInQuestion = questions, InEveryPosition = afloat,
            Standing = questions.Any(q => q.Bounded) ? w => Build(cell, view, refs, navmeshes, borderMismatch, m => cache.TryGetValue(m, out var known) ? known : shapes(m), o, w) : null,
            UnsettledBoxes = boxes,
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

    /// <summary>A sphere as flat faces that all lie on or outside it, by less than 3 % of its radius.</summary>
    static void AddSphere(List<AccessWorldTriangle> into, int owner, Vector3 middle, float radius)
    {
        const int Round = 24, Down = 12;
        float r = radius / (MathF.Cos(MathF.PI / Round) * MathF.Cos(MathF.PI / (2 * Down)));
        Vector3 At(int i, int j) { float a = i % Round * MathF.Tau / Round, b = j * MathF.PI / Down; return middle + r * new Vector3(MathF.Sin(b) * MathF.Cos(a), MathF.Sin(b) * MathF.Sin(a), MathF.Cos(b)); }
        for (int j = 0; j < Down; j++)
            for (int i = 0; i < Round; i++)
            {
                if (j > 0) into.Add(new AccessWorldTriangle(At(i, j), At(i, j + 1), At(i + 1, j), owner, "unsettled sphere"));
                if (j < Down - 1) into.Add(new AccessWorldTriangle(At(i + 1, j), At(i, j + 1), At(i + 1, j + 1), owner, "unsettled sphere"));
            }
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

    /// <summary>Match by number, including a position with no record and a record with no position.
    /// Both the use's action and the positions to approach come from this sequence.</summary>
    public static IEnumerable<AccessSeatMarker> SeatMarkers(AccessBaseRecord b, IReadOnlyList<FurnitureEntry> points)
    {
        for (int i = 0; i < points.Count; i++)
            yield return AccessSeatMarker.Of(i, b.Markers.FirstOrDefault(m => m.Index == i), points[i]);
        foreach (var marker in b.Markers.Where(m => m.Index >= points.Count).OrderBy(m => m.Index))
            yield return AccessSeatMarker.Of(marker.Index, marker, null);
    }

    /// <summary>Place only markers that have a point, are switched on and name at least one unmasked side.
    /// Keep the others alongside the entries so that an omitted field is distinguishable from an explicit zero.</summary>
    static AccessSeatFacts Seat(int idx, PlacedRef r, AccessBaseRecord b, AccessMeshFacts? facts, Func<Vector3, Vector3> w)
    {
        var entries = new List<AccessSeatEntry>();
        var disabled = new List<int>();
        var points = facts?.Entries ?? [];
        var markers = SeatMarkers(b, points).ToList();
        foreach (var marker in markers)
        {
            if (marker.Allowed == AccessEntrySides.None) { disabled.Add(marker.Index); continue; }
            var e = points[marker.Index];
            entries.Add(new AccessSeatEntry(marker.Index, w(e.Offset), r.Rotation.Z + e.Heading, marker.Animation!, marker.Allowed,
                                            marker.From == AccessSidesFrom.Record ? "record" : "model"));
        }
        return new AccessSeatFacts(idx, entries, disabled) { Markers = markers, ModelRead = facts is not null };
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
        foreach (var b in f.Collision) sb.Append(FormattableString.Invariant($"B {b.Min} {b.Max} {b.Layer}{(b.Filter is > 0 ? $" {b.Filter:X8}" : "")}\n"));
        foreach (var t in f.Triangles) sb.Append(FormattableString.Invariant($"T {t.A} {t.B} {t.C} {t.Layer}\n"));
        foreach (var w in f.BodyFilters ?? []) sb.Append("F ").Append(w).Append('\n');
        foreach (var e in f.Entries) sb.Append(FormattableString.Invariant($"E {e.Offset} {e.Heading} {e.AnimationType} {e.EntryPoints}\n"));
        sb.Append(f.CollisionComplete ? "complete\n" : "incomplete\n").Append(f.Provider).Append('\n');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant();
    }
}
