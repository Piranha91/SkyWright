using System.Numerics;
using NiflySharp.Blocks;

namespace SkyWright.Engine;

/// <summary>The identified surfaces of the stock fire dragon and Whiterun shack. Both
/// annotations are tied to inspected mesh bytes by DragonWingRoof before this reader runs.</summary>
internal static class DragonWingRoofGeometry
{
    internal static (TriangleSoup Primary, TriangleSoup Alternate) Wings(byte[] body, byte[] skeleton, byte[] animationRig, byte[] idle)
    {
        var skinModel = NifMotion.Read(body, null, options: new(IgnoreAnimation: true, SkinUnion: true));
        var skin = NifMotion.RigOf(body, skinModel, null);
        var externalModel = NifMotion.Read(skeleton, null, options: new(IgnorePhysics: true, IgnoreAnimation: true));
        var external = NifMotion.RigOf(skeleton, externalModel, null);
        var havok = HavokAnimation.ReadSkeleton(animationRig);
        var clip = HavokAnimation.Decode(idle);
        if (clip.Status != "decoded" || clip.OriginalSkeletonName != havok.Name)
            throw new InvalidDataException(clip.Reason ?? "The combat idle does not bind to the dragon skeleton.");
        var pose = new RefPoseSource { Animation = new("ground", "clip", "Ground combat idle", "sample", 0, 0, null, "preview") };
        for (int i = 0; i < havok.Bones.Count; i++) pose.Pose.Add(havok.Bones[i], havok.ReferencePose[i]);
        for (int i = 0; i < clip.TransformTracks; i++) pose.Pose[havok.Bones[clip.TrackToBone[i]]] = clip.Sample(i, 0);
        int WingSide(NiAVObject node)
        {
            foreach (var parent in external.Chain(node))
            {
                if (parent.Name?.String == "NPC LUpArm1") return 1;
                if (parent.Name?.String == "NPC RUpArm1") return -1;
            }
            return 0;
        }

        var vertices = new List<Vector3>();
        var alternate = new List<Vector3>();
        var indices = new List<int>();
        foreach (var shape in skin.Shapes.Where(s => s.Drawn))
        {
            if (shape.Refusal is not null || shape.Bones is null || shape.Weights is null)
                throw new InvalidDataException(shape.Refusal ?? "The dragon skin weights are unavailable.");
            var bones = new Dictionary<NiAVObject, NodeXf>(ReferenceEqualityComparer.Instance);
            var boneSide = new Dictionary<NiAVObject, int>(ReferenceEqualityComparer.Instance);
            foreach (var bone in shape.Bones)
            {
                if (bone.Name?.String is not { } name || !external.NodeByName.TryGetValue(name, out var node))
                    throw new InvalidDataException("A skin bone is missing from the external skeleton.");
                bones[bone] = external.Model(node, pose, 0, false);
                boneSide[bone] = WingSide(node);
            }
            // Only triangles weighted entirely to the same wing in both skin sources.
            int Side(List<(int Bone, float W)> weights)
            {
                if (weights.Count == 0) return 0;
                int side = 0;
                foreach (var (b, _) in weights)
                {
                    var current = boneSide[shape.Bones[b]];
                    if (current == 0 || side != 0 && side != current) return 0;
                    side = current;
                }
                return side;
            }
            var sides = shape.Weights.Select(Side).ToArray();
            var offset = vertices.Count;
            for (int v = 0; v < sides.Length; v++) vertices.Add(NifMotion.Skinned(skin, shape, v, null, 0, bones));
            if (shape.WeightsAlt is { } alt)
            {
                var original = shape.Weights;
                try
                {
                    shape.Weights = alt;
                    for (int v = 0; v < sides.Length; v++)
                    {
                        alternate.Add(NifMotion.Skinned(skin, shape, v, null, 0, bones));
                        if (Side(alt[v]) != sides[v]) sides[v] = 0;
                    }
                }
                finally { shape.Weights = original; }
            }
            else alternate.AddRange(vertices.GetRange(offset, sides.Length));
            foreach (var t in shape.Triangles)
                if (sides[t.V1] != 0 && sides[t.V1] == sides[t.V2] && sides[t.V1] == sides[t.V3])
                    indices.AddRange([offset + t.V1, offset + t.V2, offset + t.V3]);
        }
        return (Clean(vertices.ToArray(), indices), Clean(alternate.ToArray(), indices));
    }

    internal static TriangleSoup Roof(byte[] mesh)
    {
        var surface = MeshSurface.ModelSurface(mesh, VolumeGeometry.Render);
        if (surface.Soup is not { } soup) throw new InvalidDataException(surface.Reason ?? "The shack surface is unavailable.");
        var faces = SurfaceTexcoords.Read(mesh, soup);
        if (faces.Triangles is null || faces.Shapes is null) throw new InvalidDataException(faces.Reason);
        var indices = new List<int>();
        // Both gables of WRHouseShack02 share this opaque lattice under the shingles.
        // Its upward pitched faces were registered against the empty roof on film.
        for (int t = 0; t < soup.TriangleCount; t++)
        {
            var shape = faces.Shapes[faces.Triangles[t].Shape];
            if (shape.Class != SurfaceMaterial.Opaque || shape.Name != "WRHouseShack02:6") continue;
            int a = soup.Indices[3*t], b = soup.Indices[3*t+1], c = soup.Indices[3*t+2];
            var p = soup.Vertices[a]; var q = soup.Vertices[b]; var r = soup.Vertices[c];
            var n = Vector3.Normalize(Vector3.Cross(q - p, r - p));
            if (n.Z is > 0.5f and < 0.88f)
                indices.AddRange([a, b, c]);
        }
        return Clean(soup.Vertices, indices);
    }

    static TriangleSoup Clean(Vector3[] vertices, List<int> indices)
    {
        var result = new List<int>(); var compact = new List<Vector3>(); var map = new Dictionary<int, int>();
        for (int i = 0; i < indices.Count; i += 3)
        {
            var a = vertices[indices[i]]; var b = vertices[indices[i+1]]; var c = vertices[indices[i+2]];
            if (Vector3.Cross(b-a,c-a).LengthSquared() == 0) continue;
            for (int k = i; k < i+3; k++)
            {
                var v = indices[k];
                if (!map.TryGetValue(v, out var j)) { map.Add(v, j = compact.Count); compact.Add(vertices[v]); }
                result.Add(j);
            }
        }
        var soup = new TriangleSoup(compact.ToArray(), result.ToArray());
        if (!DragonLandingFit.Valid(soup)) throw new InvalidDataException("The selected surface is empty or has invalid triangles.");
        return soup;
    }
}
