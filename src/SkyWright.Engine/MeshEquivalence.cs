using System.Numerics;
using NiflySharp;
using NiflySharp.Blocks;

namespace SkyWright.Engine;

/// <summary>Whether two copies of a mesh are the same object for a placement check: identical bytes, or identical collision
/// (shape, place, layer, material) and identical visible geometry (every triangle, its place, whether and how it is drawn).
/// Visible triangles are compared one by one and not part by part: a mod that only cuts a mesh into more parts, as is done for
/// the limit on lights per part, leaves the object as it was. It proves sameness or says why it could not; it never estimates. Texture and light differences do not count, since no placement check
/// reads them. Anything it does not compare (an animation, a marker, a light node, a collision joint) leaves the pair unproven
/// unless the bytes are equal.</summary>
public static class MeshEquivalence
{
    /// <summary>Two exports of one mesh differ by float rounding alone within this many units.</summary>
    public const float Rounding = 0.001f;

    // The block types whose content is compared below, or is appearance only. Any other type is not compared.
    static readonly HashSet<string> Compared = new(StringComparer.Ordinal)
    {
        "NiNode", "BSFadeNode", "BSTriShape", "NiTriShape", "NiTriShapeData", "NiTriStrips", "NiTriStripsData", "BSXFlags",
        "BSLightingShaderProperty", "BSEffectShaderProperty", "BSShaderTextureSet", "NiAlphaProperty",
        "bhkCollisionObject", "bhkRigidBody", "bhkRigidBodyT", "bhkBoxShape", "bhkSphereShape", "bhkCapsuleShape", "bhkCylinderShape",
        "bhkConvexVerticesShape", "bhkListShape", "bhkTransformShape", "bhkConvexTransformShape", "bhkMoppBvTreeShape",
        "bhkCompressedMeshShape", "bhkCompressedMeshShapeData", "bhkNiTriStripsShape", "bhkPackedNiTriStripsShape", "hkPackedNiTriStripsData",
    };

    /// <summary>Null when the two copies are proven the same; else the reason they are not.</summary>
    public static string? Difference(byte[] a, byte[] b)
    {
        if (a.AsSpan().SequenceEqual(b)) return null;
        var (ma, mb) = (NifGeometry.MeasurePointRays(a).Model, NifGeometry.MeasurePointRays(b).Model);
        if (ma is null || mb is null) return "a copy could not be read";
        if (Parts(a) is not { } pa || Parts(b) is not { } pb) return "a copy could not be read";
        if ((pa.Other ?? pb.Other) is { } other) return $"a copy holds a {other}, which is not compared";
        if (pa.Flags != pb.Flags) return "the object flags differ";
        if (!ma.RenderComplete || !mb.RenderComplete || ma.CollisionUnread.Count + mb.CollisionUnread.Count > 0) return "part of a copy could not be read";
        if (ma.HavokUnitScale != mb.HavokUnitScale) return "the collision scales differ";

        foreach (var x in ma.Shapes.Concat(mb.Shapes))
        {
            if (!x.VerticesRead || !x.TrianglesRead || x.InvalidTriangleCount > 0) return "a visible part could not be read";
            if (x.PoseIssue is not null) return "a visible part moves in game";
        }
        if (Triangles(ma) is not { } ta || Triangles(mb) is not { } tb) return "the see-through parts could not be read";
        if (ta.Count != tb.Count || !SameTriangles(ta, tb)) return "the visible surfaces differ";

        var (ca, cb) = (ma.CollisionBodies ?? [], mb.CollisionBodies ?? []);
        if (ca.Count != cb.Count) return "the collision bodies differ";
        foreach (var (x, y) in ca.Zip(cb))
        {
            if (x.Unread.Count + y.Unread.Count > 0) return "a collision body could not be read";
            if (x.Layer != y.Layer || x.Filter != y.Filter) return "the collision layers differ";
            if (x.Solid != y.Solid || x.MotionSystem != y.MotionSystem || x.QualityType != y.QualityType
                || x.IndexStart != y.IndexStart || x.IndexCount != y.IndexCount || x.VertexCount != y.VertexCount || !x.ShapeTypes.SequenceEqual(y.ShapeTypes))
                return "a collision body differs";
        }
        if (!SameSoup(ma.CollisionSoup, mb.CollisionSoup)
            || !(ma.CollisionSoup!.TriangleMaterials ?? []).SequenceEqual(mb.CollisionSoup!.TriangleMaterials ?? [])
            || !SameNumbers(ma.CollisionSoup.TriangleRadii, mb.CollisionSoup.TriangleRadii)) return "the collision surfaces differ";
        return null;
    }

    static bool SameSoup(TriangleSoup? a, TriangleSoup? b)
    {
        if (a is null || b is null || a.Vertices.Length != b.Vertices.Length || !a.Indices.AsSpan().SequenceEqual(b.Indices)) return false;
        for (int i = 0; i < a.Vertices.Length; i++) if (!Near(a.Vertices[i], b.Vertices[i])) return false;
        return true;
    }

    // Written so a value that is not a number is never near anything.
    static bool Near(Vector3 a, Vector3 b) => MathF.Abs(a.X - b.X) <= Rounding && MathF.Abs(a.Y - b.Y) <= Rounding && MathF.Abs(a.Z - b.Z) <= Rounding;

    static bool SameNumbers(IReadOnlyList<float>? a, IReadOnlyList<float>? b)
    {
        if ((a?.Count ?? 0) != (b?.Count ?? 0)) return false;
        for (int i = 0; i < (a?.Count ?? 0); i++) if (!(MathF.Abs(a![i] - b![i]) <= Rounding)) return false;
        return true;
    }

    // How a triangle's part draws it; the part's own name matters only where it marks an editor marker.
    readonly record struct Look(bool Hidden, bool Lod, bool DoubleSided, bool Mirrored, bool Effect, bool NoShader, bool Refraction, bool Marker, ShapeAlphaRule? Cutout);
    readonly record struct Corner(Vector3 At, Vector2 UV, float Alpha);
    readonly record struct Tri(Look Look, Corner A, Corner B, Corner C)
    {
        public Vector3 Middle => (A.At + B.At + C.At) / 3;
    }

    // Every visible triangle with the way it is drawn; null when a see-through part's holes cannot be read.
    static List<Tri>? Triangles(NifGeometryModel m)
    {
        var found = new List<Tri>();
        for (int t = 0; t < m.SoupShapeOfTriangle!.Count; t++)
        {
            int part = m.SoupShapeOfTriangle[t];
            var s = m.Shapes[part];
            var cutout = m.Cutouts?.GetValueOrDefault(part);
            if (cutout is not null && (cutout.Rule.Refusal is not null || cutout.UV is null || (cutout.Rule.UsesVertexAlpha && cutout.Alpha is null))) return null;
            Corner At(int k)
            {
                int v = m.Soup!.Indices[t * 3 + k], own = v - (cutout?.FirstVertex ?? 0);
                return new(m.Soup.Vertices[v], cutout is null ? default : cutout.UV![own], cutout is { Rule.UsesVertexAlpha: true } ? cutout.Alpha![own] : 1);
            }
            found.Add(new(new(s.Hidden, s.Lod, s.DoubleSided, s.Mirrored, s.Effect, s.NoShader, s.Refraction,
                              ShapeDrawing.OnlyEditorMarkers([s]), cutout is null ? null : cutout.Rule with { Shape = 0, Name = "" }), At(0), At(1), At(2)));
        }
        return found;
    }

    // Each triangle of one copy has its own equal in the other, wherever it is stored.
    static bool SameTriangles(List<Tri> a, List<Tri> b)
    {
        const float cell = 16 * Rounding;
        static (long, long, long) Key(Vector3 p, int x = 0, int y = 0, int z = 0) =>
            ((long)MathF.Floor(p.X / cell) + x, (long)MathF.Floor(p.Y / cell) + y, (long)MathF.Floor(p.Z / cell) + z);
        var left = new Dictionary<(long, long, long), List<Tri>>();
        foreach (var t in b)
        {
            if (!left.TryGetValue(Key(t.Middle), out var l)) left[Key(t.Middle)] = l = [];
            l.Add(t);
        }
        foreach (var t in a)
        {
            bool taken = false;
            for (int n = 0; n < 27 && !taken; n++)
                if (left.TryGetValue(Key(t.Middle, n % 3 - 1, n / 3 % 3 - 1, n / 9 - 1), out var near)
                    && near.FindIndex(o => Same(t, o)) is >= 0 and var i) { near.RemoveAt(i); taken = true; }
            if (!taken) return false;
        }
        return true;
    }

    // The same corners in the same turning order, from whichever corner each copy starts.
    static bool Same(Tri x, Tri y) => x.Look == y.Look
        && (Same(x.A, y.A) && Same(x.B, y.B) && Same(x.C, y.C) || Same(x.A, y.B) && Same(x.B, y.C) && Same(x.C, y.A) || Same(x.A, y.C) && Same(x.B, y.A) && Same(x.C, y.B));

    static bool Same(Corner x, Corner y) => Near(x.At, y.At) && MathF.Abs(x.UV.X - y.UV.X) <= Rounding && MathF.Abs(x.UV.Y - y.UV.Y) <= Rounding && MathF.Abs(x.Alpha - y.Alpha) <= Rounding;

    // The first block of a type that is not compared (an animation controller on any node counts too), and the object flags.
    static (string? Other, uint Flags)? Parts(byte[] bytes)
    {
        try
        {
            var nif = new NifFile();
            using var ms = new MemoryStream(bytes, writable: false);
            if (nif.Load(ms) != 0) return null;
            uint flags = 0;
            foreach (var block in nif.Blocks)
            {
                string type = block.GetType().Name;
                if (!Compared.Contains(type)) return (type, flags);
                if (block is NiObjectNET { Controller.Index: >= 0 }) return ("animation", flags);
                if (block is BSXFlags x) flags = (uint)x.IntegerData;
            }
            return (null, flags);
        }
        catch (Exception) { return null; }
    }
}
