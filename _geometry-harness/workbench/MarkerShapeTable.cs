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
internal readonly record struct MarkerShape(MarkerDraw Draw, string? Mesh = null, Vector4? Tint = null, string? Instead = null)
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
    internal static readonly Vector4 DragonTint = new(0.77f, 0.23f, 0.17f, 0.4f);

    internal static MarkerShape For(MarkerPlace p) => For(p, DragonLanding.Pad);

    internal static MarkerShape For(MarkerPlace p, DragonLanding dragon)
    {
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
