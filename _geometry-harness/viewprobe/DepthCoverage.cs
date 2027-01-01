using SkyRender;
using SkyWright.Engine;

namespace ViewProbe;

/// <summary>One reason a model's drawn depth cannot be relied on. <paramref name="Moves"/>: the shape is drawn but can
/// move or switch; otherwise some of its geometry is missing or wrong.</summary>
readonly record struct DepthIssue(string Text, bool Moves = false)
{
    public static implicit operator DepthIssue(string text) => new(text);
}

/// <summary>Completeness of the uploaded blocker geometry, separately from whether its stored sphere supports
/// a culling prediction. Uses the source reader and renderer's existing facts; never widens the population.</summary>
static class DepthCoverage
{
    internal const string Schema = "occlusion-depth-scene/2";
    internal const string Policy = "authored-static-loaded-grid/2";

    internal static IReadOnlyList<DepthIssue> Model(NifGeometryModel? source, IReadOnlyList<NifMeshBuilder.BuiltMesh>? built)
    {
        var issues = new List<DepthIssue>();
        if (source is null) return new DepthIssue[] { "source geometry unreadable" };
        if (!source.RenderComplete) issues.Add("source shape enumeration incomplete");
        if (built is null) return new DepthIssue[] { "renderer geometry unavailable" };
        var sourceNames = source.Shapes.ToLookup(s => s.Name, StringComparer.Ordinal);
        var renderedNames = built.ToLookup(s => s.ShapeName, StringComparer.Ordinal);
        foreach (var shape in source.Shapes)
        {
            // Static hidden shapes and effects are excluded by the existing depth projection. A controller
            // could change even a hidden shape, so retain its pose refusal before considering that exclusion.
            if (shape.PoseIssue is not null) issues.Add(new($"{shape.Name}: {shape.PoseIssue}", Moves: true));
            if (shape.Hidden || shape.Effect || EditorMarker(shape.Name)) continue;
            var uploads = renderedNames[shape.Name].ToArray();
            // Shapes that share a name (a tree's unnamed parts) are all drawn when their sizes pair off exactly.
            if (uploads.Length > 1 && SameSizes(sourceNames[shape.Name], uploads)) continue;
            if (sourceNames[shape.Name].Count() != 1 || uploads.Length != 1)
            { issues.Add($"{shape.Name}: required source shape absent or ambiguous in renderer"); continue; }
            var upload = uploads[0];
            if (upload.HasEffectShader) issues.Add($"{shape.Name}: source surface was excluded as a renderer effect");
            if (!shape.VerticesRead || shape.VertexCount != upload.Positions.Length || shape.TriangleCount != upload.Indices.Length / 3)
                issues.Add($"{shape.Name}: source and renderer geometry incomplete or counts disagree");
            // BoundIssue is intentionally not consulted: the uploaded vertices, not a culling sphere, write depth.
        }
        foreach (var upload in built)
        {
            if (upload.HasEffectShader || EditorMarker(upload.ShapeName)) continue;
            if (!sourceNames.Contains(upload.ShapeName)) issues.Add($"{upload.ShapeName}: rendered shape has no source");
            if (sourceNames[upload.ShapeName].Any(s => s.Hidden || s.Effect))
                issues.Add($"{upload.ShapeName}: excluded source geometry was uploaded as a surface");
            if (upload.Positions.Any(p => !float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z))
                || upload.Indices.Length % 3 != 0 || upload.Indices.Any(i => i < 0 || i >= upload.Positions.Length))
                issues.Add($"{upload.ShapeName}: invalid uploaded vertices or triangles");
            // heat haze only bends what is behind it, so leaving it out hides nothing
            if (upload.TexturePaths.TryGetValue(0, out var diffuse) && diffuse.EndsWith("_n.dds", StringComparison.OrdinalIgnoreCase)
                && !(sourceNames.Contains(upload.ShapeName) && sourceNames[upload.ShapeName].All(s => s.Refraction)))
                issues.Add($"{upload.ShapeName}: non-effect geometry omitted for an unrenderable material");
        }
        return issues.Distinct().ToArray();
    }

    static bool SameSizes(IEnumerable<NifShapeGeometry> source, NifMeshBuilder.BuiltMesh[] uploads)
        => source.All(s => s.VerticesRead && !s.Hidden && !s.Effect) && !uploads.Any(u => u.HasEffectShader)
           && source.Select(s => (s.VertexCount, s.TriangleCount)).Order()
               .SequenceEqual(uploads.Select(u => (u.Positions.Length, u.Indices.Length / 3)).Order());

    static bool EditorMarker(string name) => name.StartsWith("EditorMarker", StringComparison.OrdinalIgnoreCase);
}
