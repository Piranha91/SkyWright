using HarnessShared;
using Mutagen.Bethesda.Plugins;
using SkyWright.Core;
using SkyWright.Engine;

/// <summary>Supplementary door movement leads. The box is a conservative outer bound,
/// never a surface, a confirmed crossing or evidence that a repair worked.</summary>
sealed class DoorReachScan
{
    readonly List<(FormKey Key, Snap Pose, GeometryRead Geometry)> pending = [];
    public CandidateSkips Skips { get; } = new();

    public void Add(FormKey key, Snap pose, GeometryRead geometry)
    {
        if (pose.Scale != 0 && geometry.Outcome?.Status is NifRenderGeometryStatus.UnsupportedPose or NifRenderGeometryStatus.PartialGeometry)
            pending.Add((key, pose, geometry));
    }

    public DoorReachReport Measure(List<SurfaceOverlapCandidate> strict, AssetResolver assets,
                                   Func<FormKey, string> cell, MotionDiskCache? disk, Func<int, string> plugin,
                                   Func<FormKey, string> type, Func<int, int, bool> independent,
                                   double tolerance, long maxPairs, TimeSpan timeout)
    {
        int bounded = 0, nearby = 0;
        int sampled = 0, incomplete = 0;
        var crossings = new List<DoorCrossing>();
        var bySpace = strict.ToLookup(c => c.Win.Space);
        var options = new ReachOptions { DiskCache = disk };
        byte[]? Read(string path)
        {
            try
            {
                var result = assets.ResolveForPlacement(path);
                if (result.Sources.Count == 0 || result.ReadIncomplete && result.Sources[0].Kind == AssetKind.Bsa) return null;
                return AssetResolver.ReadPlacementSource(result.Sources[0]).Bytes;
            }
            catch (ArgumentException) { return null; }
        }
        foreach (var (key, pose, geometry) in pending)
        {
            if (geometry.Source is not { } source || AssetResolver.ReadPlacementSource(source).Bytes is not { } bytes) continue;
            var region = MeshReach.OfModel(bytes, pose.Pos, pose.Rot, pose.Scale, Read, options);
            if (region.Status != "certified" || region.Box.IsEmpty || !SpatialOverlap.IsFinite(region.Box)) continue;
            bounded++;
            MotionModel? model = null;
            bool near = false;
            foreach (var other in bySpace[pose.Space])
            {
                if (other.Key == key || !MeshReach.Meets(region, other.WorldBounds)) continue;
                near = true; // retained as a diagnostic for comparison with older scans
                // An architectural static could be the door's own surround. Restrict the
                // supplementary question to distinct, independently placed props.
                if (pose.Plugin == other.Win.Plugin || !independent(pose.Plugin, other.Win.Plugin)
                    || type(other.Base) is not ("Container" or "Furniture" or "Tree" or "Flora")) continue;
                model ??= NifMotion.Read(bytes, Read);
                sampled++;
                var result = Sample(model, bytes, pose, other, Read, tolerance, maxPairs, timeout);
                if (result.Crossing is { } hit)
                    crossings.Add(new(key.ToString(), other.Key.ToString(), cell(pose.Cell),
                        plugin(pose.Plugin), plugin(other.Win.Plugin), hit.Id, hit.Start, hit.Time));
                else if (!result.Complete) incomplete++;
            }
            if (near) nearby++;
        }
        Console.WriteLine($"Door reach: {bounded}/{pending.Count} bounded, {nearby} near a strict shape, {crossings.Count} sampled crossings. Motion cache {MotionCacheReporting.Snapshot(disk)}");
        return new(MeshReach.PolicyVersion + "/door-samples-v1", pending.Count, bounded, nearby, [], crossings, sampled, incomplete);
    }

    // A positive needs two actual poses of one clip. A negative covers those samples
    // alone. Never replace a missing surface or a refused query with a box.
    static (bool Complete, (string Id, float Start, float Time)? Crossing) Sample(
        MotionModel model, byte[] bytes, Snap door, SurfaceOverlapCandidate other, Func<string, byte[]?> read,
        double tolerance, long maxPairs, TimeSpan timeout)
    {
        if (model.Status != "moving" || model.Animations.Count == 0) return (false, null);
        bool complete = true;
        foreach (var clip in model.Animations)
        {
            if (!(clip.End > clip.Start)) { complete = false; continue; }
            for (int i = 0; i <= 4; i++)
            {
                float t = i == 4 ? clip.End : clip.Start + (clip.End - clip.Start) * (i / 4f);
                var posed = NifMotion.Pose(bytes, model, clip.Id, t, VolumeGeometry.Render, read);
                if (posed.Soup is null) { complete = false; break; }
                var (soup, _) = MeshSurface.Drawn(posed.Soup, posed.Tags);
                var world = SpatialOverlap.TransformSoup(soup, door.Pos, door.Rot, door.Scale);
                var q = SurfaceQueryOutcome.QueryPlaced(world, new(soup, door.Pos, door.Rot, door.Scale),
                    other.WorldSoup, other.Placed, tolerance, maxPairs, timeout);
                if (q.Unknown) { complete = false; break; }
                if (i == 0 && q.Intersects != false) break;
                if (i > 0 && q.SurfaceRelation == "crossing" && q.Intersects == true)
                    return (true, (clip.Id, clip.Start, t));
            }
        }
        return (complete, null);
    }
}
