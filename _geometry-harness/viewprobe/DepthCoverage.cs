using SkyRender;
using SkyWright.Engine;

namespace ViewProbe;

/// <summary>Completeness of the uploaded blocker geometry, separately from whether its stored sphere supports
/// a culling prediction. Uses the source reader and renderer's existing facts; never widens the population.</summary>
static class DepthCoverage
{
    internal const string Schema = "occlusion-depth-scene/2";
    internal const string Policy = "authored-static-loaded-grid/2";

    internal static IReadOnlyList<string> Model(NifGeometryModel? source, IReadOnlyList<NifMeshBuilder.BuiltMesh>? built)
    {
        var issues = new List<string>();
        if (source is null) return new[] { "source geometry unreadable" };
        if (!source.RenderComplete) issues.Add("source shape enumeration incomplete");
        if (built is null) return new[] { "renderer geometry unavailable" };
        var sourceNames = source.Shapes.ToLookup(s => s.Name, StringComparer.Ordinal);
        var renderedNames = built.ToLookup(s => s.ShapeName, StringComparer.Ordinal);
        foreach (var shape in source.Shapes)
        {
            // Static hidden shapes and effects are excluded by the existing depth projection. A controller
            // could change even a hidden shape, so retain its pose refusal before considering that exclusion.
            if (shape.PoseIssue is not null) issues.Add($"{shape.Name}: {shape.PoseIssue}");
            if (shape.Hidden || shape.Effect || EditorMarker(shape.Name)) continue;
            var uploads = renderedNames[shape.Name].ToArray();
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
            if (upload.TexturePaths.TryGetValue(0, out var diffuse) && diffuse.EndsWith("_n.dds", StringComparison.OrdinalIgnoreCase))
                issues.Add($"{upload.ShapeName}: non-effect geometry omitted for an unrenderable material");
        }
        return issues.Distinct(StringComparer.Ordinal).ToArray();
    }

    static bool EditorMarker(string name) => name.StartsWith("EditorMarker", StringComparison.OrdinalIgnoreCase);
}
