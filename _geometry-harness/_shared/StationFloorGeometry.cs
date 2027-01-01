using SkyWright.Engine;

namespace HarnessShared;

/// <summary>The station reader's existing actor-solid selection. Diagnostic consumers may use
/// Geometry even when Complete is false; a station proof must retain that uncertainty.</summary>
internal sealed record StationFloorModel((Aabb Box, TriangleSoup Soup)? Geometry,
    bool Complete, string Source, string? Refusal)
{
    /// <summary>For an incomplete model, the box round everything the mesh holds, in the model's space: its solid cannot
    /// matter outside it. Null when the mesh itself was not fully read.</summary>
    internal Aabb? Extent { get; init; }
}

internal static class StationFloorGeometry
{
    internal static string PathOf(string mesh)
    {
        string path = SkyWright.Core.AssetResolver.ValidateRelPath(mesh);
        return (path.StartsWith("meshes\\", StringComparison.OrdinalIgnoreCase) ? path : "meshes\\" + path).ToLowerInvariant();
    }

    /// <summary>Preserves viewprobe's collision / render fallback / no-floor projection. The
    /// fallback limit belongs to that diagnostic projection, never to a proof of empty space.</summary>
    internal static StationFloorModel Select(NifGeometryModel? model)
        => Choose(model) is { Complete: false } open ? open with { Extent = ExtentOf(model) } : Choose(model);

    static Aabb? ExtentOf(NifGeometryModel? model)
    {
        if (model is not { RenderComplete: true } m || m.Bounds.IsEmpty) return null;
        var box = m.Bounds;
        if (m.HasCollision && m.CollisionSoupFor(_ => true) is { } read)
            foreach (var v in read.Vertices) box = box.Add(v);
        bool finite = float.IsFinite(box.Min.X + box.Min.Y + box.Min.Z + box.Max.X + box.Max.Y + box.Max.Z);
        return finite ? box : null;
    }

    static StationFloorModel Choose(NifGeometryModel? model)
    {
        if (model is not { } m) return new(null, false, "unread", "model was not decoded");
        bool anySolid = m.CollisionBodies is not null
            && m.CollisionBodies.Any(b => b.Solid && CollisionLayers.IsActorSolid(b.Layer));
        var solid = m.HasCollision && anySolid
            ? m.CollisionSoupFor(b => b.Solid && CollisionLayers.IsActorSolid(b.Layer)) : null;
        if (m.HasCollision && anySolid && m.CollisionComplete && solid is { TriangleCount: > 0 })
        {
            var box = Aabb.Empty;
            foreach (var v in solid.Vertices) box = box.Add(v);
            if (!box.IsEmpty)
            {
                bool finite = solid.Vertices.All(v => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z));
                return new((box, solid), finite, "collision", finite ? null : "collision vertices are not finite");
            }
        }
        else if (m.HasCollision && anySolid && m.Soup is { TriangleCount: > 0 and <= 300_000 } render
                 && !m.Bounds.IsEmpty)
            return new((m.Bounds, render), false, "fallback", "actor collision was incomplete or had no triangles");

        bool none = !m.HasCollision || (m.CollisionBodies is not null && m.CollisionComplete && !anySolid);
        return none ? new(null, true, "none", null)
            : new(null, false, "unread", "actor collision could not establish a complete floor solid");
    }
}
