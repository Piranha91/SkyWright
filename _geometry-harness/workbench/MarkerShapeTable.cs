namespace Workbench;

/// <summary>How the Markers layer draws a place: a mesh's own shapes, the reference's own primitive as a volume, or,
/// where neither exists, the stem (an editor marker) or the diamond (anything else).</summary>
internal enum MarkerDraw { Mesh, Volume, Stem, Diamond }

/// <summary>One place's shape: how it is drawn and, for <see cref="MarkerDraw.Mesh"/>, which mesh (a path under the
/// game's Data folder, read through the bound game's archives and loose files).</summary>
internal readonly record struct MarkerShape(MarkerDraw Draw, string? Mesh = null)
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
/// </list></summary>
internal static class MarkerShapeTable
{
    internal const string IdleMesh = @"meshes\marker_idle.nif", SoundMesh = @"meshes\marker_sound.nif", DecalMesh = @"meshes\marker_decal.nif";

    internal static MarkerShape For(MarkerPlace p)
    {
        if (p.Marker)
            return p.Model is { Length: > 0 } m ? new(MarkerDraw.Mesh, MeshPath(m)) : new(MarkerDraw.Stem);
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

    /// <summary>A base's model as a path under Data: the record names it under meshes\.</summary>
    internal static string MeshPath(string model)
    {
        var m = model.Replace('/', '\\').TrimStart('\\');
        return m.StartsWith(@"meshes\", StringComparison.OrdinalIgnoreCase) ? m : @"meshes\" + m;
    }
}
