using System.Numerics;
using SkyRender;
using SkyRender.Character;
using SkyWright.Engine;

namespace ViewProbe;

/// <summary>The objects of one measured view that cannot be relied on to hide what is behind them: those that can move
/// or be switched off, and those not fully drawn. One more depth draw without them (<see cref="Hidden"/>) shows what
/// the fixed objects hide on their own. The measured subject itself always stays.</summary>
sealed class DoubtfulBlockers
{
    readonly List<(RefOcclusion Ref, SphereBound? Extent)> missing = new();
    readonly List<RefOcclusion> doubtful = new();
    readonly HashSet<RefOcclusion> unreadSubjects = new(ReferenceEqualityComparer.Instance);

    /// <summary>The meshes to leave out of the fixed-objects draw.</summary>
    internal HashSet<GlMesh> Hidden { get; } = new(ReferenceEqualityComparer.Instance);

    internal DoubtfulBlockers(OcclusionState scene, IReadOnlySet<ShapeOcclusion>? selected)
    {
        foreach (var r in scene.Refs)
        {
            bool read = !scene.DepthDoubts.TryGetValue(r.Ref.MeshRelPath, out var lacking);
            if (selected is not null && r.Parts.Any(selected.Contains)) { if (!read) unreadSubjects.Add(r); continue; }
            if (read && !r.Ref.Movable && !r.Ref.BosRandom) continue;
            doubtful.Add(r); Hidden.UnionWith(r.Meshes);
            if (lacking || r.Ref.BosRandom) missing.Add((r, ExtentOf(r)));
        }
    }

    /// <summary>What these objects could do to one shape's pixels, or null when the shape's own model is in doubt.</summary>
    internal BlockerCheck? Check(RefOcclusion subject, ShapeOcclusion part, Vector3 eye, float[] own, float[] scene,
        float[] fixedOnly, int width, int height, Func<int, int, float, Vector3> world)
    {
        if (unreadSubjects.Contains(subject)) return null;
        var past = OcclusionPixelScore.FromDepth(own, fixedOnly, width, height, ShapeVisibility.Compare(own, fixedOnly));
        string? moving = past.InBandPixels > 0 ? MovingOver(own, scene, fixedOnly, width, height, world) : null;
        RefOcclusion? covers = missing.Where(m => !ReferenceEquals(m.Ref, subject)
            && BlockerCheck.MayCover(eye, part.World, m.Extent)).Select(m => m.Ref).FirstOrDefault();
        return new(past.InBandPixels, moving, covers is null ? null : Name(covers));
    }

    /// <summary>The object that hides the shape at the first pixel only a doubtful object covers: the smallest one
    /// whose box holds the point the scene's depth shows there.</summary>
    string? MovingOver(float[] own, float[] scene, float[] fixedOnly, int width, int height, Func<int, int, float, Vector3> world)
    {
        const float pad = 16f;
        for (int i = (height - OcclusionPixelScore.EndRow) * width; i < (height - OcclusionPixelScore.FirstRow) * width; i++)
        {
            if (own[i] >= 1 || own[i] <= scene[i] || own[i] > fixedOnly[i]) continue;
            var p = world(i % width, i / width, scene[i]);
            return doubtful.Where(r => r.Meshes.Count > 0
                    && p.X >= r.Min.X - pad && p.Y >= r.Min.Y - pad && p.Z >= r.Min.Z - pad
                    && p.X <= r.Max.X + pad && p.Y <= r.Max.Y + pad && p.Z <= r.Max.Z + pad)
                .OrderBy(r => r.Volume).Select(Name).FirstOrDefault();
        }
        return null;
    }

    static string Name(RefOcclusion r) => $"{(string.IsNullOrWhiteSpace(r.Ref.BaseEditorId) ? "An object" : r.Ref.BaseEditorId)} ({r.Ref.RefKey})";

    /// <summary>A sphere round everything known of the object: its shapes' stored bounds, what was drawn of it, and its
    /// record's bounds. Null when a shape's size is unknown and the record gives none.</summary>
    internal static SphereBound? ExtentOf(RefOcclusion r)
    {
        var (min, max, any) = (new Vector3(float.MaxValue), new Vector3(float.MinValue), false);
        void Add(Vector3 lo, Vector3 hi) { min = Vector3.Min(min, lo); max = Vector3.Max(max, hi); any = true; }
        bool sized = r.Parts.Count > 0;
        foreach (var part in r.Parts)
            if ((part.World ?? (part.Stored is { } s ? SphereBound.Place(s, r.Ref.Rotation, r.Ref.Scale, r.Ref.Position) : null)) is { Valid: true } ball)
                Add(ball.Center - new Vector3(ball.Radius), ball.Center + new Vector3(ball.Radius));
            else sized = false;
        if (r.Min.X <= r.Max.X) Add(r.Min, r.Max);
        if (r.Ref.RecordBounds is { } b && (b.Min != b.Max))
        {
            Vector3 lo = new(b.Min.X, b.Min.Y, b.Min.Z), hi = new(b.Max.X, b.Max.Y, b.Max.Z);
            var turn = SpatialOverlap.RefrRotation(r.Ref.Rotation);
            var at = Vector3.Transform((lo + hi) / 2 * r.Ref.Scale, turn) + new Vector3(r.Ref.Position.X, r.Ref.Position.Y, r.Ref.Position.Z);
            var reach = new Vector3((hi - lo).Length() / 2 * MathF.Abs(r.Ref.Scale));
            Add(at - reach, at + reach); sized = true;
        }
        return any && sized ? new SphereBound((min + max) / 2, (max - min).Length() / 2) : null;
    }
}
