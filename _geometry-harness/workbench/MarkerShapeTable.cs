using System.Numerics;

namespace Workbench;

/// <summary>How the Markers layer draws a place: a mesh's own shapes, the reference's own primitive as a volume, or,
/// where neither exists, the stem (an editor marker) or the diamond (anything else).</summary>
internal enum MarkerDraw { Mesh, Volume, Stem, Diamond }

/// <summary>What the dragon landing markers are drawn as (item 39, a choice on the Settings tab): the Creation Kit's
/// landing pad, the default, or the posed dragon model standing on the place.</summary>
internal enum DragonLanding { Pad, Dragon }

/// <summary>One place's shape: how it is drawn and, for <see cref="MarkerDraw.Mesh"/>, which mesh (a path under the
/// game's Data folder, read through the bound game's archives and loose files). <paramref name="Tint"/>, when given, is
/// the colour and alpha the mesh is drawn in instead of its own (a model with no editor colours); <paramref name="Instead"/>
/// is the mesh drawn when <paramref name="Mesh"/> cannot be read, before the stem or diamond.</summary>
internal readonly record struct MarkerShape(MarkerDraw Draw, string? Mesh = null, Vector4? Tint = null, string? Instead = null, bool EditorOnly = false)
{
    /// <summary>What a place falls back to when its mesh cannot be read: an editor marker its stem, anything else the diamond.</summary>
    internal MarkerShape Fallback(bool marker) => new(marker ? MarkerDraw.Stem : MarkerDraw.Diamond);
}

/// <summary>The one owner of which shape each place takes (item 38), read by <see cref="MarkerGizmos"/> and nothing
/// else. The editor's own marker meshes, as the Creation Kit draws them:
/// <list type="bullet">
/// <item>An editor marker whose base has a model (XMarker, XMarkerHeading, COCMarkerHeading, MapMarker, the civil war
/// and dragon landing markers, furniture, activator and door markers) is drawn as that model.</item>
/// <item>A base with no model takes the Creation Kit's shape for its record type: an idle marker, a sound marker, a
/// decal (a texture set placed on its own), and a light by its kind (<see cref="LightMesh"/>).</item>
/// <item>An activator with no model and a box or sphere primitive of its own (a trigger) is drawn as that volume.</item>
/// <item>A collision box (the Creation Kit's CollisionMarker with a box primitive, item 47) is drawn as its box at real
/// size, in its primitive's own colour; a navcut box (one on a navmesh-obstacle collision layer, <see cref="SkyWright.Engine.NavcutLayers"/>)
/// in <see cref="NavcutBoxColour"/>, so the two are told apart. Each is its own kind in the Markers menu and the key.</item>
/// <item>Anything else keeps the stem or diamond: no shape is invented for it.</item>
/// <item>A dragon landing marker is its landing pad, or, when the Settings tab chooses <see cref="DragonLanding.Dragon"/>,
/// the posed dragon model tinted in the pad's own colour, with the pad drawn instead if the model cannot be read.</item>
/// </list></summary>
internal static class MarkerShapeTable
{
    internal const string IdleMesh = @"meshes\marker_idle.nif", SoundMesh = @"meshes\marker_sound.nif", DecalMesh = @"meshes\marker_decal.nif";

    /// <summary>The posed dragon the Creation Kit shows for a dragon actor, at the skeleton's own size.</summary>
    internal const string DragonMesh = @"meshes\actors\dragon\dragonmarker.nif";
    /// <summary>The landing pad's own vertex colour (Marker_DragonLanding.nif: 0.77, 0.23, 0.17), drawn a little more solid
    /// than the pad so the dragon's form reads.</summary>
    internal static Vector4 DragonTint => new(Palette.Num(Palette.Role.DragonLanding), 0.4f);   // item 64: the palette's role

    internal static MarkerShape For(MarkerPlace p) => For(p, DragonLanding.Pad);

    /// <summary>The Creation Kit's collision box base (Skyrim.esm 000021): a collision box and a navcut box are both one.</summary>
    internal const string CollisionMarker = "CollisionMarker";
    internal const string CollisionBoxKind = "Collision box", NavcutBoxKind = "Navcut box";
    /// <summary>A navcut box's colour: teal, apart from the collision box's own yellow (both carry yellow in their
    /// primitive, so the record's colour cannot tell them apart), the trigger's orange and the markers' violet. A named
    /// choice; the Creation Kit's own colour for navcut boxes was not established.</summary>
    internal static Vector3 NavcutBoxColour => Palette.Num(Palette.Role.Navcut);
    /// <summary>The key's swatch for a collision box: the yellow its primitive carries in the game's files (each box is drawn
    /// in its own primitive's colour).</summary>
    internal static Vector3 CollisionBoxColour => Palette.Num(Palette.Role.CollisionBox);
    /// <summary>A volume whose primitive names no colour.</summary>
    internal static Vector3 VolumeColour => Palette.Num(Palette.Role.TriggerVolume);

    /// <summary>A box of its own: a box primitive with a size.</summary>
    static bool HasBox(SkyWright.Engine.PlacedPrimitiveInfo? prim) => prim is { Type: "Box" } b && b.Bounds.X > 0 && b.Bounds.Y > 0 && b.Bounds.Z > 0;

    /// <summary>Whether a place is a collision box: the collision marker base with a box of its own.</summary>
    internal static bool IsCollisionBox(string? baseEditorId, SkyWright.Engine.PlacedPrimitiveInfo? prim) =>
        string.Equals(baseEditorId, CollisionMarker, StringComparison.OrdinalIgnoreCase) && HasBox(prim);

    /// <summary>Whether a place is a navcut box: one on a navmesh-obstacle layer (<paramref name="navcut"/>, the record's
    /// collision layer) with a box of its own, whatever its base (C12: the probes take any such reference as one).</summary>
    internal static bool IsNavcutBox(SkyWright.Engine.PlacedPrimitiveInfo? prim, bool navcut) => navcut && HasBox(prim);

    /// <summary>The kind a box place is listed as (the Markers menu, the tip, the key), or null for any other place.</summary>
    internal static string? BoxKind(string? baseEditorId, SkyWright.Engine.PlacedPrimitiveInfo? prim, bool navcut) =>
        IsNavcutBox(prim, navcut) ? NavcutBoxKind : IsCollisionBox(baseEditorId, prim) ? CollisionBoxKind : null;

    /// <summary>The colour a volume is drawn in, by its kind (item 64): a navcut box's, a collision box's, else a trigger
    /// volume's; the record's own primitive colour is not used, so one kind is always one colour.</summary>
    internal static Vector3 VolumeColourOf(MarkerPlace p) =>
        IsNavcutBox(p.Primitive, p.Navcut) ? NavcutBoxColour : IsCollisionBox(p.BaseEditorId, p.Primitive) ? CollisionBoxColour : VolumeColour;

    internal static MarkerShape For(MarkerPlace p, DragonLanding dragon)
    {
        if (p.DragonInteraction is not null)
            return p.Model is { Length: > 0 } perch ? new(MarkerDraw.Mesh, MeshPath(perch), EditorOnly: true) : new(MarkerDraw.Diamond);
        if (IsNavcutBox(p.Primitive, p.Navcut)) return new(MarkerDraw.Volume);   // by its layer, whatever its base (C12)
        if (p.Marker)
        {
            if (p.Model is not { Length: > 0 } m) return new(MarkerDraw.Stem);
            var model = MeshPath(m);
            return dragon == DragonLanding.Dragon && IsDragonLanding(model) ? new(MarkerDraw.Mesh, DragonMesh, DragonTint, Instead: model) : new(MarkerDraw.Mesh, model);
        }
        string? mesh = p.BaseType switch
        {
            "Light" => LightMesh(p.Light),
            "IdleMarker" => IdleMesh,
            "SoundMarker" => SoundMesh,
            "TextureSet" => DecalMesh,
            _ => null,
        };
        if (mesh is not null) return new(MarkerDraw.Mesh, mesh);
        if (IsCollisionBox(p.BaseEditorId, p.Primitive)) return new(MarkerDraw.Volume);
        if (p.BaseType == "Activator" && p.Primitive is { Type: "Box" or "Sphere" } prim && prim.Bounds.X > 0 && prim.Bounds.Y > 0 && prim.Bounds.Z > 0)
            return new(MarkerDraw.Volume);
        return new(MarkerDraw.Diamond);
    }

    /// <summary>A light's marker by its kind (viewprobe's <c>RenderBaseFacts.LightKind</c>): the Creation Kit's five light
    /// markers, a spot with or without shadows, a shadowed hemisphere, a shadowed omni; a plain omni, or a kind not read,
    /// takes the plain light marker.</summary>
    internal static string LightMesh(string? kind) => kind switch
    {
        "shadow spot" => @"meshes\marker_spotlight.nif",
        "spot" => @"meshes\marker_spotlightnoshadow.nif",
        "shadow hemisphere" => @"meshes\marker_halfomni.nif",
        "shadow omni" => @"meshes\marker_lightshadow.nif",
        _ => @"meshes\marker_light.nif",
    };

    /// <summary>Whether a mesh is the dragon landing pad, by its file name (a mod may keep it in another folder).</summary>
    internal static bool IsDragonLanding(string mesh) => Path.GetFileName(mesh).Equals("marker_dragonlanding.nif", StringComparison.OrdinalIgnoreCase);

    /// <summary>A base's model as a path under Data: the record names it under meshes\.</summary>
    internal static string MeshPath(string model)
    {
        var m = model.Replace('/', '\\').TrimStart('\\');
        return m.StartsWith(@"meshes\", StringComparison.OrdinalIgnoreCase) ? m : @"meshes\" + m;
    }
}
