using System.Numerics;
using NiflySharp;
using NiflySharp.Blocks;

namespace SkyWright.Engine;

/// <summary>One triangle of a mesh in model space, with its colour (the mean of its three vertex colours, RGBA 0..1).</summary>
public readonly record struct ColouredTriangle(Vector3 A, Vector3 B, Vector3 C, Vector4 Colour, bool EditorMarker = false);

/// <summary>A mesh's triangles as an editor draws them (<see cref="MarkerShapes.Read"/>), or why there are none, worded to
/// follow "its shape (the mesh's path)".</summary>
public sealed record MarkerShapesRead(IReadOnlyList<ColouredTriangle> Triangles, int Shapes, string? Why);

/// <summary>
/// Every shape of a mesh with its vertex colours: the editor marker shapes the game and the renderer leave out
/// (untextured, vertex-coloured) included. Model space as <see cref="NifGeometry"/> places a shape (its node chain
/// applied, the root's own transform left out). A shape with no vertex colours takes <paramref name="fallback"/>.
/// Skin is not applied: a skinned shape is read at its stored (bind) positions.
/// </summary>
public static class MarkerShapes
{
    public static MarkerShapesRead Read(byte[] nif, Vector4? fallback = null)
    {
        var f = new NifFile();
        try
        {
            using var ms = new MemoryStream(nif, writable: false);
            if (f.Load(ms) != 0) return new(Array.Empty<ColouredTriangle>(), 0, "is not a mesh this reader can open");
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or ArgumentException or IndexOutOfRangeException or NullReferenceException)
        {
            return new(Array.Empty<ColouredTriangle>(), 0, "is not a mesh this reader can open");
        }
        var grey = fallback ?? new Vector4(0.7f, 0.7f, 0.7f, 0.5f);
        var tris = new List<ColouredTriangle>();
        int shapes = 0;
        foreach (var sh in f.GetShapes())
        {
            var pos = NifGeometry.TryGetVertexPositions(f, sh);
            List<NiflySharp.Structs.Triangle>? t = null;
            try { t = sh.Triangles; } catch (Exception) { }
            if (pos is not { Count: > 0 } || t is not { Count: > 0 }) continue;
            NifTransform xf;
            try { xf = NifGeometry.WorldTransform(f, sh as NiAVObject); }
            catch (NifTransformException) { continue; }
            List<NiflySharp.Structs.Color4>? colours = sh switch
            {
                BSTriShape bt when bt.HasVertexColors => bt.VertexColors,
                NiGeometry g when g.GeometryData is { HasVertexColors: true } gd => gd.VertexColors,
                _ => null,
            };
            if (colours is not null && colours.Count < pos.Count) colours = null;
            shapes++;
            foreach (var tri in t)
            {
                if (tri.V1 >= pos.Count || tri.V2 >= pos.Count || tri.V3 >= pos.Count) continue;
                var c = colours is null ? grey : (C(colours[tri.V1]) + C(colours[tri.V2]) + C(colours[tri.V3])) / 3f;
                tris.Add(new(xf.Apply(pos[tri.V1]), xf.Apply(pos[tri.V2]), xf.Apply(pos[tri.V3]), c,
                    (sh.Name?.String ?? "").StartsWith("EditorMarker", StringComparison.OrdinalIgnoreCase)));
            }
        }
        return new(tris, shapes, tris.Count > 0 ? null : "holds nothing to draw");
    }

    static Vector4 C(NiflySharp.Structs.Color4 c) => new(c.R, c.G, c.B, c.A);
}
