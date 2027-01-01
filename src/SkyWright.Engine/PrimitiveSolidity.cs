using System.Numerics;
using System.Text.Json;


namespace SkyWright.Engine;

// PRIMITIVE SOLIDITY (reach rule `primitive`, Part 3b). Whether a model-less reference's primitive (XPRM) is a body, and what it
// stops, is decided by the reference's BASE (Part 3 station T: a model-less activator box stating L_STATIC was not solid, a
// CollisionMarker box stating L_STATIC was) and its stated collision layer (XTRI; COLL says what a layer collides with, not
// whether a body exists). Nothing here is inferred: every verdict comes from a measurement entry (base or base type, stated
// layer or "none") written from an in-game station. A base/layer pair with no entry keeps the caller's refusal, by name.
//
// STATUS: implemented (red at fb6de1ba).

/// <summary>One measured (base, layer) verdict. <c>Kind</c>: <c>base</c> (Value = the base FormKey, e.g. "000017:Skyrim.esm") or
/// <c>baseType</c> (Value = the base record type, e.g. "AcousticSpace"). <c>Layer</c>: the stated XTRI layer's editor id, or
/// <c>none</c>. <c>Verdict</c>: <c>solid</c> (the box is geometry; <c>Stops</c> names what it was measured to stop) or
/// <c>not_solid</c>.</summary>
public sealed record PrimitiveMeasurement(string Kind, string Value, string Layer, string Verdict, IReadOnlyList<string> Stops, string Evidence)
{
    // A placement-specific measurement can narrow the search for support without
    // certifying a path obstacle or changing other objects with the same base.
    public ItemSurfaceMeasurement? ItemSurface { get; init; }
}

public sealed record ItemSurfaceMeasurement(string Shape, float[] Size, float[] Rotation, string Use)
{
    internal bool Valid => Size is { Length: 3 } && Size.All(x => float.IsFinite(x) && x > 0)
        && Rotation is { Length: 3 } && Rotation.All(float.IsFinite)
        && (Use switch
        {
            "level-top" => Shape is "Box" or "PortalBox" && Rotation[0] == 0 && Rotation[1] == 0,
            "extent" => Shape == "PortalBox" || Shape == "Sphere" && Size[0] == Size[1] && Size[1] == Size[2],
            _ => false
        });

    internal bool Matches(PrimitiveFacts f) => Valid && Shape == f.Shape
        && Size[0] == 2 * f.HalfExtents.X && Size[1] == 2 * f.HalfExtents.Y && Size[2] == 2 * f.HalfExtents.Z
        && Rotation[0] == f.Rotation.X && Rotation[1] == f.Rotation.Y && Rotation[2] == f.Rotation.Z;
}

/// <summary>A reference's primitive as the rule reads it: base FormKey and record type, stated layer editor id (null = none
/// stated), the primitive's shape (XPRM type: Box, Sphere, PortalBox), the box's half extents (XPRM bounds / 2) and the reference placement (radians).</summary>
public sealed record PrimitiveFacts(string? BaseKey, string? BaseType, string? LayerName, string Shape, Vector3 HalfExtents, Vec3 Position, Vec3 Rotation)
{
    /// <summary>The base record that wins was read and is deleted: the kind of record it was decides nothing. False too when the caller did not look; a caller that has no type for a live base passes a null type instead.</summary>
    public bool BaseDeleted { get; init; }
}

public static class PrimitiveSolidity
{
    public const string FileName = "primitive-solidity.json";
    public const string ShippedHash = "352c93a48433215ab603cae711f1402c0310006b303a26f89517fdf3287cc644";

    // A failed COLL lookup is not evidence that XTRI was absent. Station Q used unit scale.
    public static ReachRegion ForPlacement(PrimitiveFacts facts, float scale, uint? layerIndex,
        CollisionLayerTable layers, IReadOnlyList<PrimitiveMeasurement>? table, out PrimitiveMeasurement? measured)
    {
        measured = null;
        ReachRegion Refused(string reason) => new("refused", reason, Aabb.Empty, MeshReach.PolicyVersion, [], []);
        if (PlacementLimit(scale, layerIndex, layers, out string? layer) is { } why) return Refused(why);
        if (table is null) return Refused("this scan received no measurements for invisible boxes");
        return Decide(facts with { LayerName = layer }, table, "no measurement", out measured);
    }

    static string? PlacementLimit(float scale, uint? layerIndex, CollisionLayerTable layers, out string? layer)
    {
        layer = null;
        if (!(MathF.Abs(scale - 1f) <= 1e-4f)) return "the box scale was outside the measured range";
        if (LayerLimit(layerIndex, layers) is { } unread) return unread;
        if (layerIndex is { } index && layers.TryGet(index, out var row)) layer = row.EditorId;
        return null;
    }

    /// <summary>Why a placement's own collision layer cannot be matched against the measurements, or null when it has
    /// none or its layer was read. The one sentence for it, for every check that withholds a result over it.</summary>
    public static string? LayerLimit(uint? layerIndex, CollisionLayerTable layers) =>
        layerIndex is { } index && (!layers.TryGet(index, out var row) || string.IsNullOrWhiteSpace(row.EditorId))
            ? $"collision layer {index} could not be read" : null;

    public static PrimitiveMeasurement? ForItemSurface(PrimitiveFacts facts, float scale, uint? layerIndex,
        CollisionLayerTable layers, IReadOnlyList<PrimitiveMeasurement> table)
    {
        if (facts.BaseDeleted || PlacementLimit(scale, layerIndex, layers, out string? layer) != null || scale != 1) return null;
        return table.FirstOrDefault(m => m.ItemSurface is { } geometry && m.Kind == "base"
            && string.Equals(m.Value, facts.BaseKey, StringComparison.OrdinalIgnoreCase)
            && LayerMatches(m.Layer, layer) && geometry.Matches(facts));
    }

    /// <summary>Whether an entry's layer answers for a reference stating <paramref name="stated"/> (null: it states none). An entry measured with no layer
    /// answers only for a reference that states none, never for one whose stated layer happens to be named "None".</summary>
    static bool LayerMatches(string measured, string? stated)
    {
        bool none = string.Equals(measured, "none", StringComparison.OrdinalIgnoreCase);
        return stated is null ? none : !none && string.Equals(measured, stated, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Validate and fingerprint the same bytes, including when an earlier scan might be reused.</summary>
    public static (IReadOnlyList<PrimitiveMeasurement> Table, string Sha256) ReadFile(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var table = Read(System.Text.Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'));
        return (table, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)));
    }

    /// <summary>Read a measurement list (JSON array of PrimitiveMeasurement, camelCase). An unknown kind or verdict, or an entry
    /// without evidence, refuses the whole list with an ArgumentException naming it.</summary>
    public static IReadOnlyList<PrimitiveMeasurement> Read(string json)
    {
        var list = JsonSerializer.Deserialize<List<PrimitiveMeasurement>>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                   ?? throw new ArgumentException("primitive measurement list: empty document");
        foreach (var m in list)
        {
            if (m == null) throw new ArgumentException("primitive measurement list contains a null entry");
            if (m.ItemSurface != null && (!m.ItemSurface.Valid || m.Kind != "base" || m.Verdict != "solid"
                || m.Stops is null || !m.Stops.Contains("items")))
                throw new ArgumentException("invalid item support measurement");
            if (m.Kind is not ("base" or "baseType")) throw new ArgumentException($"primitive measurement list: unknown kind '{m.Kind}'");
            if (m.Verdict is not ("solid" or "not_solid")) throw new ArgumentException($"primitive measurement list: unknown verdict '{m.Verdict}'");
            if (string.IsNullOrWhiteSpace(m.Value) || string.IsNullOrWhiteSpace(m.Layer)) throw new ArgumentException("primitive measurement list: an entry without value or layer");
            if (string.IsNullOrWhiteSpace(m.Evidence)) throw new ArgumentException($"primitive measurement list: entry {m.Kind} {m.Value} {m.Layer} has no evidence");
            if (m.Verdict == "solid" && (m.Stops is null || m.Stops.Count == 0)) throw new ArgumentException($"primitive measurement list: solid entry {m.Value} {m.Layer} names nothing it stops");
        }
        return list;
    }

    /// <summary>The marker forms the Creation Kit draws its boxes and planes with, by the game's own records: the base forms of <see cref="FileName"/> that are no acoustic space. The evidence is in the table's own rows (Part 3b
    /// station Q, a player dropped on to a lab copy of each). Collision marker 000021: solid with no layer, on L_STATIC and on L_TRANSPARENT_SMALL, not solid on L_NAVCUT. Plane marker 000017, room marker 00001F and
    /// portal marker 000020: not solid with no layer. No other layer of any of the four was measured, and no other base is taken to be like them. The table alone decides; this set says whose rows it holds.</summary>
    public static readonly IReadOnlySet<string> ReservedMarkers = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "000021:Skyrim.esm", "000017:Skyrim.esm", "00001F:Skyrim.esm", "000020:Skyrim.esm" };

    /// <summary>The shapes station Q measured (both per base, and they agreed); any other shape is outside the table.</summary>
    public static readonly IReadOnlySet<string> MeasuredShapes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Box", "PortalBox" };

    /// <summary>The verdict for one reference: a primitive shape other than Box or PortalBox → refused with
    /// <paramref name="refusal"/> plus the shape named; then a <c>base</c> entry for its base and layer wins over a <c>baseType</c> entry; solid
    /// → certified, the exact world box, reason "primitive box (...): stops {stops} (measured: {evidence})" (labels stay empty); not_solid → no_geometry,
    /// reason naming base, layer and evidence; no entry → refused with <paramref name="refusal"/> plus "; no measurement for this
    /// base and layer".</summary>
    public static ReachRegion Decide(PrimitiveFacts facts, IReadOnlyList<PrimitiveMeasurement> table, string refusal)
        => Decide(facts, table, refusal, out _);

    /// <summary>Return the matching evidence for callers that distinguish player and item collision.</summary>
    public static ReachRegion Decide(PrimitiveFacts facts, IReadOnlyList<PrimitiveMeasurement> table, string refusal,
                                     out PrimitiveMeasurement? measured)
    {
        measured = null;
        string layer = facts.LayerName ?? "none";
        // A deleted base decides nothing, whichever kind of entry names it. The record-type entry shipped, for acoustic spaces, is an inference: two bases were measured at one station (its evidence names them and what would disprove it), and it is read as holding for the rest.
        // It says a box is no body; it says nothing of how an NPC travels there.
        bool LayerIs(PrimitiveMeasurement m) => m.ItemSurface is null && LayerMatches(m.Layer, facts.LayerName);
        var hit = facts.BaseDeleted ? null : table.FirstOrDefault(m => m.Kind == "base" && facts.BaseKey is not null && string.Equals(m.Value, facts.BaseKey, StringComparison.OrdinalIgnoreCase) && LayerIs(m))
               ?? table.FirstOrDefault(m => m.Kind == "baseType" && facts.BaseType is not null && string.Equals(m.Value, facts.BaseType, StringComparison.OrdinalIgnoreCase) && LayerIs(m));
        string who = $"{facts.BaseType ?? "?"} {facts.BaseKey ?? "?"}, layer {layer}";
        if (!MeasuredShapes.Contains(facts.Shape))
            return new("refused", refusal + $"; primitive shape {facts.Shape} was not measured (station Q measured Box and PortalBox)", Aabb.Empty, MeshReach.PolicyVersion, Array.Empty<string>(), Array.Empty<ReachPart>());
        if (hit is null)
            return new("refused", refusal + "; no measurement for this base and layer" + (facts.BaseDeleted ? "; the base record is deleted" : ""), Aabb.Empty, MeshReach.PolicyVersion, Array.Empty<string>(), Array.Empty<ReachPart>());
        measured = hit;
        if (hit.Verdict == "not_solid")
            return new("no_geometry", $"primitive ({who}): not solid (measured: {hit.Evidence})", Aabb.Empty, MeshReach.PolicyVersion, Array.Empty<string>(), Array.Empty<ReachPart>());
        var h = facts.HalfExtents;
        var model = new Aabb(new Vec3(-h.X, -h.Y, -h.Z), new Vec3(h.X, h.Y, h.Z), false);
        // certified: the extent is exact from the record; the label says what the body was measured to stop
        // (Labels stay empty on a certified region by the record's contract; the reason carries the basis)
        return new("certified", $"primitive box ({who}): stops {string.Join(", ", hit.Stops)} (measured: {hit.Evidence})",
                   MeshReach.BoxWorld(model, facts.Position, facts.Rotation, 1f), MeshReach.PolicyVersion, Array.Empty<string>(), Array.Empty<ReachPart>());
    }
}
