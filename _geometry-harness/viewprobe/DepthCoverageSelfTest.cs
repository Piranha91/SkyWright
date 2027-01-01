using System.Numerics;
using SkyRender;
using SkyWright.Engine;

namespace ViewProbe;

static class DepthCoverageSelfTest
{
    internal static void Run(Action<string, bool, bool> check)
    {
        var shape = new NifShapeGeometry("wall", "BSTriShape", 3, 1,
            Aabb.Empty.Add(Vector3.Zero).Add(Vector3.One), 1, true);
        NifGeometryModel Source(params NifShapeGeometry[] shapes) => new(shapes, shape.Bounds, 3, 1,
            false, Aabb.Empty, Array.Empty<string>(), Array.Empty<string>());
        NifMeshBuilder.BuiltMesh Upload(string name = "wall", Vector3[]? points = null, int[]? indices = null,
            bool effect = false, bool alphaTest = false, bool alphaBlend = false, bool depthWrite = true, string? diffuse = null) => new()
        {
            ShapeName = name, Positions = points ?? new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY },
            Normals = Array.Empty<Vector3>(), TextureCoordinates = Array.Empty<Vector2>(), Tangents = Array.Empty<Vector3>(),
            Bitangents = Array.Empty<Vector3>(), Indices = indices ?? new[] { 0, 1, 2 }, HasEffectShader = effect,
            HasAlphaTest = alphaTest, HasAlphaBlend = alphaBlend, ZBufferWrite = depthWrite,
            TexturePaths = diffuse is null ? new() : new() { [0] = diffuse }
        };
        bool Complete(NifGeometryModel? source, params NifMeshBuilder.BuiltMesh[] built) => DepthCoverage.Model(source, built).Count == 0;
        check("DC1 intact uploaded blocker is complete", Complete(Source(shape), Upload()), true);
        check("DC2 a bad stored culling sphere does not imply missing depth", Complete(Source(shape with { BoundIssue = "negative stored radius" }), Upload()), true);
        check("DC3 alpha and non-depth-writing flags do not imply missing uploads", Complete(Source(shape), Upload(alphaTest: true))
            && Complete(Source(shape), Upload(alphaBlend: true, depthWrite: false)), true);
        check("DC4 an absent source or renderer cannot certify coverage", Complete(null, Upload())
            || DepthCoverage.Model(Source(shape), null).Count == 0, false);
        check("DC5 omitted required source shape stays unknown", Complete(Source(shape)), false);
        check("DC6 unread source vertices or unequal counts stay unknown", Complete(Source(shape with { VerticesRead = false }), Upload())
            || Complete(Source(shape with { TriangleCount = 2 }), Upload()) || Complete(Source(shape with { VertexCount = 4 }), Upload()), false);
        check("DC7 unenumerated shapes and ambiguous joins stay unknown", Complete(Source(shape) with { RenderUnread = new[] { "unread block" } }, Upload())
            || Complete(Source(shape, shape), Upload()) || Complete(Source(shape), Upload(), Upload())
            || Complete(Source(shape, shape with { VertexCount = 4 }), Upload(), Upload()), false);
        check("DC13 shapes that share a name are drawn when their sizes pair off", Complete(Source(shape, shape), Upload(), Upload()), true);
        check("DC14 only a shape that can move is told apart from missing geometry",
            DepthCoverage.Model(Source(shape with { PoseIssue = "controller" }), new[] { Upload() }).All(i => i.Moves)
            && DepthCoverage.Model(Source(shape), Array.Empty<NifMeshBuilder.BuiltMesh>()).Any(i => !i.Moves), true);
        DoubtfulBlockersSelfTest.Run(check);
        check("DC8 runtime pose failures remain unknown even for a hidden source", Complete(Source(shape with { PoseIssue = "controller" }), Upload())
            || Complete(Source(shape with { Hidden = true, PoseIssue = "controller" })), false);
        check("DC9 static hidden shapes and effects need no depth upload", Complete(Source(shape with { Hidden = true }))
            && Complete(Source(shape with { Effect = true })) && Complete(Source(shape with { Name = "EditorMarker01" })), true);
        check("DC10 nonfinite vertices and invalid or truncated triangles refuse", Complete(Source(shape), Upload(points: new[] { new Vector3(float.NaN, 0, 0), Vector3.One, Vector3.Zero }))
            || Complete(Source(shape), Upload(indices: new[] { 0, 1, 3 })) || Complete(Source(shape), Upload(indices: new[] { 0, 1, -1 }))
            || Complete(Source(shape), Upload(indices: new[] { 0, 1, 2, 0 })), false);
        check("DC11 an omitted non-effect material stays unknown", Complete(Source(shape), Upload(diffuse: "effects/warp_n.dds")), false);
        check("DC15 heat haze left out of the picture hides nothing", Complete(Source(shape with { Refraction = true }), Upload(diffuse: "effects/warp_n.dds")), true);
        check("DC12 additional or wrongly excluded renderer geometry stays unknown", Complete(Source(shape), Upload(), Upload("extra"))
            || Complete(Source(shape), Upload(effect: true)) || Complete(Source(shape with { Hidden = true }), Upload())
            || Complete(Source(shape with { Effect = true }), Upload()), false);
    }
}
